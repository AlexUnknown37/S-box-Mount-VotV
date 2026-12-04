using System;
using Sandbox.Movement;

namespace Votv;

/// <summary>
/// VotV's trip and tumble: a local sphere body is thrown, the player follows it and the first-person camera rolls with
/// it. Works in both modes. shortcut: other players see the avatar slide upright; network a real ragdoll when VotV
/// gameplay is networked.
/// </summary>
sealed class VotvRagdoll( VotvPlayerSystem system )
{
	const float Radius = 14, ChestHeight = 36;

	public bool Active { get; private set; }
	/// <summary>True once the tumble body exists; until then we're waiting for a seat to let go.</summary>
	public bool Tumbling => Active && ball.IsValid();
	/// <summary>True just after getting up, so a landing or bump can't trip us again at once.</summary>
	public bool JustStood => sinceUp < 1f;
	public string Hint => $"{reason} Press SPACE or C to get up";
	public Vector3 CameraPosition => ball.WorldPosition + Vector3.Up * 4;
	public Rotation CameraRotation => look;

	PlayerController player;
	GameObject ball;
	Rigidbody body;
	string reason;
	bool motion;
	Vector3 origin, launch, lastVelocity;
	Rotation look, offset;
	float yaw;
	TimeSince since, sinceThud = 10, sinceUp = 10;
	(float Walk, float Run, float Duck, float Jump, bool Pressing) saved;

	Scene Scene => system.Scene;

	/// <summary>Down until Space or C gets us up: VotV never stands you up by itself.</summary>
	public void Begin( PlayerController target, Vector3 velocity, string why )
	{
		if ( Active || !target.IsValid() || target.IsProxy || !target.Body.IsValid() ) return;
		// First, so the motion and duck state remembered below aren't the mantle's.
		system.Movement.CancelClimb();
		system.CloseModal();
		// mainPlayer ragdollMode (@672 simulateDrop(false, false, true), @689 dropGrabObject): a fall, trip or knock-down lets
		// go of the grabbed body and puts the item in hand down in the world, through the host so everyone sees it land.
		system.Interact.Reset();
		if ( system.Inventory.Equipped is { } inHand ) system.Inventory.Drop( inHand );
		system.Tools.Unequip();

		Active = true;
		player = target;
		reason = why;
		launch = velocity.ClampLength( 900 );
		// Remembered now: leaving a seat may move the player before the body can be thrown.
		origin = target.WorldPosition;
		look = target.EyeTransform.Rotation;
		yaw = look.Yaw();
		since = 0;
		saved = (target.WalkSpeed, target.RunSpeed, target.DuckedSpeed, target.JumpSpeed, target.EnablePressing);
		target.StopPressing();
		Freeze();
		TrySpawn();
	}

	void Freeze()
	{
		player.WalkSpeed = player.RunSpeed = player.DuckedSpeed = player.JumpSpeed = 0;
		player.EnablePressing = false;
	}

	void TrySpawn()
	{
		// The engine's sit mode turns the player's collision back on as it ends, so let it finish first.
		if ( player.GetComponentInParent<ISitTarget>() != null || player.Mode is SitMoveMode ) return;

		// Motion off rather than a disabled Rigidbody: the walk mode reads Body.PhysicsBody whenever motion is on.
		motion = player.Body.MotionEnabled;
		player.Body.Velocity = Vector3.Zero;
		player.Body.MotionEnabled = false;
		player.ColliderObject.Enabled = false;

		var center = origin + Vector3.Up * ChestHeight;
		center = Clear( origin + Vector3.Up * (Radius + 2), center );
		// Running into a wall leaves the chest closer to it than the ball is wide; back it out.
		var flat = launch.WithZ( 0 );
		if ( flat.Length > 1 ) center = Clear( center - flat.Normal * 24, center );

		ball = new GameObject( false, "VotV tumble" ) { NetworkMode = NetworkMode.Never };
		ball.WorldPosition = center;
		ball.AddComponent<SphereCollider>().Radius = Radius;
		body = ball.AddComponent<Rigidbody>();
		body.MassOverride = 75;
		body.LinearDamping = .35f;
		body.AngularDamping = .45f;
		body.EnhancedCcd = true;
		ball.Enabled = true;
		body.Velocity = lastVelocity = launch;
		// Rolling forward along the launch, with a little chaos.
		var forward = flat.Length > 20 ? flat.Normal : Rotation.FromYaw( yaw ).Forward;
		body.AngularVelocity = Vector3.Cross( Vector3.Up, forward ) * Math.Clamp( launch.Length / 35f, 4f, 9f ) + Vector3.Random * 1.5f;
		offset = ball.WorldRotation.Inverse * look;
		since = 0;
		Follow();
	}

	Vector3 Clear( Vector3 from, Vector3 to )
	{
		var trace = Scene.Trace.Sphere( Radius, from, to ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
		return trace.Hit && !trace.StartedSolid ? trace.EndPosition : to;
	}

	void Follow()
	{
		Freeze();
		player.ColliderObject.Enabled = false;
		player.Body.MotionEnabled = false;
		player.WorldPosition = ball.WorldPosition - Vector3.Up * (Radius - 1);
		player.Body.Velocity = Vector3.Zero;
	}

	public void Update( bool free )
	{
		if ( !Active ) return;
		if ( !player.IsValid() || player != system.Player ) { Stop(); return; }
		if ( !ball.IsValid() )
		{
			// A seat that never let go: give up.
			if ( since > 1 ) Stop();
			else TrySpawn();
			if ( !Tumbling ) return;
		}
		// Fell out of the world.
		if ( ball.WorldPosition.z < origin.z - 20000 )
		{
			ball.WorldPosition = origin + Vector3.Up * ChestHeight;
			body.Velocity = Vector3.Zero;
		}
		Follow();
		look = Rotation.Slerp( look, ball.WorldRotation * offset, MathF.Min( 1, Time.Delta * 14 ) );

		var key = free && since > .2f
			&& (Input.Keyboard.Pressed( "space" ) || Input.Keyboard.Pressed( "c" ) || Input.Pressed( "jump" ));
		// Only once settled. The 6 s way out is for a ball that never settles (a steep hillside, a moving platform).
		if ( key && (body.Velocity.Length < 15 || since > 6) )
		{
			Stop();
			// Or the same press jumps.
			Input.Clear( "jump" );
		}
	}

	public void FixedUpdate()
	{
		if ( !Tumbling || !player.IsValid() ) return;
		var velocity = body.Velocity;
		// A sudden change of velocity is a bounce off something hard.
		if ( (velocity - lastVelocity).Length > 140 && sinceThud > .35f && since > .05f )
		{
			sinceThud = 0;
			VotvShared.Play( "atv_bump", ball.WorldPosition, .55f, 1.25f );
		}
		// A ball would roll for ever; a body drags on the ground.
		var ground = Scene.Trace.Ray( ball.WorldPosition, ball.WorldPosition + Vector3.Down * (Radius + 3) )
			.IgnoreGameObjectHierarchy( player.GameObject ).IgnoreGameObjectHierarchy( ball ).Run();
		if ( ground.Hit )
		{
			var keep = MathF.Max( 0, 1 - 2.2f * Time.Delta );
			velocity = new Vector3( velocity.x * keep, velocity.y * keep, velocity.z );
			body.Velocity = velocity;
			body.AngularVelocity *= keep;
		}
		lastVelocity = velocity;
		// mainPlayer's WASD shove on the head while down: a gentle wriggle. Not out cold or dead.
		var wish = Input.AnalogMove.WithZ( 0 ).ClampLength( 1 );
		if ( !system.Survival.Down && !system.ModalOpen && wish.Length > .1f )
			body.ApplyForce( Rotation.FromYaw( look.Yaw() ) * wish * body.Mass * 120 );
		Follow();
	}

	/// <summary>Gets up on safe ground and gives the player back. Safe to call at any time.</summary>
	public void Stop()
	{
		if ( !Active ) return;
		Active = false;
		sinceUp = 0;
		var thrown = ball.IsValid();
		var center = thrown ? ball.WorldPosition : origin + Vector3.Up * ChestHeight;
		if ( thrown )
		{
			// Disabled first, so the standing traces don't hit it.
			ball.Enabled = false;
			ball.Destroy();
		}
		ball = null;
		body = null;
		if ( !player.IsValid() ) return;
		(player.WalkSpeed, player.RunSpeed, player.DuckedSpeed, player.JumpSpeed, player.EnablePressing) = saved;
		var facing = look.Forward.WithZ( 0 );
		if ( facing.Length > .3f ) yaw = Rotation.LookAt( facing.Normal ).Yaw();
		player.EyeAngles = new Angles( 0, yaw, 0 );
		if ( !thrown ) return;
		player.WorldPosition = StandSpot( center );
		player.Transform.ClearInterpolation();
		if ( player.ColliderObject.IsValid() ) player.ColliderObject.Enabled = true;
		if ( !player.Body.IsValid() ) return;
		player.Body.MotionEnabled = motion;
		player.Body.Velocity = Vector3.Zero;
	}

	/// <summary>Where the standing body fits near the settled ball without going through a floor or wall.</summary>
	Vector3 StandSpot( Vector3 center )
	{
		for ( var ring = 0; ring <= 2; ring++ )
			for ( var i = 0; i < (ring == 0 ? 1 : 8); i++ )
			{
				var at = center + Rotation.FromYaw( i * 45 ).Forward * (ring * 24);
				if ( ring > 0 && Ray( center, at ).Hit ) continue;
				var floor = Ray( at + Vector3.Up * 4, at + Vector3.Down * 96 );
				// Got up in mid-air: stay where we are and fall.
				var feet = floor.Hit ? floor.HitPosition : at + Vector3.Down * (Radius - 1);
				var fit = player.TraceBody( feet + Vector3.Up * 10, feet + Vector3.Up, 1.5f );
				if ( !fit.StartedSolid ) return fit.EndPosition;
			}
		for ( var up = 24; up <= 72; up += 24 )
		{
			var at = center + Vector3.Up * up;
			if ( !Ray( center, at ).Hit && !player.TraceBody( at, at, 1.5f ).StartedSolid ) return at;
		}
		// Nothing fits: where the fall began did.
		return origin;
	}

	SceneTraceResult Ray( Vector3 from, Vector3 to ) => Scene.Trace.Ray( from, to ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
}
