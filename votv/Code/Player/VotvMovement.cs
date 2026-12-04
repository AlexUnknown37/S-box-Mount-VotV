using System;
using Sandbox.Movement;

namespace Votv;

/// <summary>
/// The VotV feel on top of the engine PlayerController: mainPlayer's speeds, body, gravity, headbob, zoom, mantle, kick
/// and fall rules, a personal flashlight, and putting Sandbox's weapon and input handlers away. Everything it changes is
/// saved on Enter and restored on Exit.
/// </summary>
sealed class VotvMovement( VotvPlayerSystem system )
{
	// mainPlayer at agility 0, converted from cm. VotV has no stamina bar: StaminaFactor only ever blocks running.
	const float Walk = 157.5f, Run = 315, Crouch = 59.1f, Jump = 118.1f;
	// s&box PlayerController physical capsule radius is BodyRadius * 0.5, so BodyRadius = 16 matches VotV's 7.9 in radius.
	const float BodyHeight = 67, BodyRadius = 16, CrouchHeight = 24, EyeDrop = 6, CrouchEyeDrop = 2.3f, Gravity = 385.8f;
	/// <summary>mainPlayer calls lib.step each 150 cm of foot travel.</summary>
	const float Stride = 150 * UnrealSpace.Scale;
	/// <summary>event_landed's impact (cm/s) above which a landing hurts, and above which it knocks you down.</summary>
	const float HurtImpact = 800, TumbleImpact = 1000;
	/// <summary>kick: the sphere's radius and how far above the feet its sweep starts.</summary>
	const float KickRadius = 7.9f, KickHeight = 33.5f;
	const float ZoomSeconds = .5f;

	public PlayerController Player { get; private set; }
	public bool Seated { get; private set; }
	/// <summary>Mid-mantle: the body is carried up the ledge and takes no input.</summary>
	public bool Climbing { get; private set; }
	/// <summary>True just after standing up, so the E that left a seat doesn't also act on what we're looking at.</summary>
	public bool JustStood => sinceSeated < .3f;

	(float Walk, float Run, float Duck, float Jump, float DuckHeight, float Accelerate, float Decelerate, bool Pressing,
		float Height, float Radius, float Eye, float? DuckedEye, float GravityScale) saved;
	readonly List<Component> disabled = new();
	BaseInventoryComponent weapons;
	BaseInventoryItem weaponBefore;
	TimeSince sinceSeated = 10, sinceHolster = 10, sinceKick = 10, sinceClimb = 10;
	TimeUntil blipEnds;
	bool wasGrounded, wasOnLadder, climbMotion, duckHeld;
	float bobTime, zoom, peakFall, strideLeft = Stride, ladderStride = 26;
	Angles bob;
	Vector3 lastRun, climbFrom, climbTo, climbAt;
	string duckButton;
	GameObject torch;

	public void Enter( PlayerController player )
	{
		Exit();
		Player = player;
		saved = (player.WalkSpeed, player.RunSpeed, player.DuckedSpeed, player.JumpSpeed, player.DuckedHeight,
			player.AccelerationTime, player.DeaccelerationTime, player.EnablePressing,
			player.BodyHeight, player.BodyRadius, player.EyeDistanceFromTop, player.DuckedEyeDistanceFromTop, player.Body.GravityScale);
		player.AccelerationTime = player.DeaccelerationTime = .1f;
		player.BodyHeight = BodyHeight;
		player.BodyRadius = BodyRadius;
		player.DuckedHeight = CrouchHeight;
		player.EyeDistanceFromTop = EyeDrop;
		player.DuckedEyeDistanceFromTop = CrouchEyeDrop;
		AssertGravity();
		StopPressing( player );
		Seated = false;
		wasGrounded = true;
		ForgetMotion();

		weapons = player.GetComponent<BaseInventoryComponent>();
		weaponBefore = weapons.IsValid() ? weapons.ActiveItem : null;
		Holster();
		SuppressSandbox();
	}

	/// <summary>Only this player's gravity: world gravity, and so every prop, is untouched.</summary>
	void AssertGravity() => Player.Body.GravityScale = Gravity / MathF.Max( 1, Scene.PhysicsWorld.Gravity.Length );

	public void Exit()
	{
		CancelClimb();
		ReleaseDuck();
		zoom = bobTime = 0;
		bob = default;
		if ( torch.IsValid() ) torch.Destroy();
		torch = null;
		foreach ( var component in disabled )
			if ( component.IsValid() ) component.Enabled = true;
		disabled.Clear();
		if ( Player.IsValid() )
		{
			StopPressing( Player );
			(Player.WalkSpeed, Player.RunSpeed, Player.DuckedSpeed, Player.JumpSpeed, Player.DuckedHeight,
				Player.AccelerationTime, Player.DeaccelerationTime, Player.EnablePressing,
				Player.BodyHeight, Player.BodyRadius, Player.EyeDistanceFromTop, Player.DuckedEyeDistanceFromTop, var gravity) = saved;
			if ( Player.Body.IsValid() )
			{
				Player.Body.GravityScale = gravity;
				Unembed();
			}
			if ( weapons.IsValid() && weaponBefore.IsValid() && weaponBefore.Inventory == weapons && !weapons.ActiveItem.IsValid() )
				weapons.Switch( weaponBefore );
		}
		Player = null;
		weapons = null;
		weaponBefore = null;
	}

	/// <summary>
	/// Nudges the player clear when growing back or stepping out of a tucked-in chair overlaps nearby geometry,
	/// or ducks if only crouched height fits.
	/// </summary>
	internal void Unembed( PlayerController player = null )
	{
		player ??= Player;
		// Seats place the player themselves, and a tumble has its own StandSpot.
		if ( !player.IsValid() || !player.Body.IsValid() || system.Ragdoll.Active || player.GetComponentInParent<ISitTarget>() != null ) return;
		var origin = player.WorldPosition;
		bool Fits( Vector3 at, float heightScale = 1 ) => !player.TraceBody( at + Vector3.Up, at + Vector3.Up, 1, heightScale ).StartedSolid;
		if ( Fits( origin ) ) return;
		foreach ( var ring in new[] { 0f, 4, 8, 16, 24, 40 } )
			foreach ( var lift in new[] { 0f, 8, 18 } )
				for ( var i = 0; i < (ring == 0 ? 1 : 8); i++ )
				{
					var at = origin + Rotation.FromYaw( i * 45 ).Forward * ring + Vector3.Up * lift;
					// Never through a wall.
					if ( ring > 0 && Scene.Trace.Ray( origin + Vector3.Up * 12, at + Vector3.Up * 12 ).IgnoreGameObjectHierarchy( player.GameObject ).Run().Hit ) continue;
					if ( !Fits( at ) ) continue;
					player.WorldPosition = at;
					player.Transform.ClearInterpolation();
					return;
				}
		// Under a desk or in a crawlspace: stay down, and the engine stands us up once there's headroom.
		if ( Fits( origin, player.DuckedHeight / player.CurrentHeight ) ) player.UpdateDucking( true );
	}

	static void StopPressing( PlayerController player )
	{
		player.StopPressing();
		if ( player.Hovered is Component.IPressable hovered )
			hovered.Blur( new Component.IPressable.Event { Source = player, Ray = player.EyeTransform.ForwardRay } );
		player.Hovered = null;
		player.Tooltips.Clear();
	}

	void Holster()
	{
		if ( !weapons.IsValid() || !weapons.ActiveItem.IsValid() || sinceHolster < .2f ) return;
		sinceHolster = 0;
		weapons.Switch( null, true );
	}

	/// <summary>
	/// Sandbox's carry, flashlight and hotbar share our keys. They live in the Sandbox package, which this DLL can't
	/// reference, so they're found by type name. Disabled ones are skipped by Sandbox's own GetComponent calls.
	/// </summary>
	void SuppressSandbox()
	{
		foreach ( var component in Player.GameObject.Components.GetAll<Component>( FindMode.EnabledInSelfAndDescendants ).ToArray() )
		{
			var name = component.GetType().Name;
			if ( name == "PlayerCarry" ) Disable( component );
			if ( name != "PlayerFlashlight" ) continue;
			// Its lights stay lit on their own when the component stops updating.
			if ( component.GameObject != Player.GameObject )
				foreach ( var light in component.GameObject.Components.GetAll<Light>( FindMode.EnabledInSelfAndDescendants ).ToArray() ) Disable( light );
			Disable( component );
		}
		foreach ( var hotbar in Scene.GetAllComponents<PanelComponent>().Where( c => c.GetType().Name == "Inventory" ).ToArray() )
			Disable( hotbar );
	}

	Scene Scene => system.Scene;

	void Disable( Component component )
	{
		component.Enabled = false;
		disabled.Add( component );
	}

	public void Update( bool free, bool frozen )
	{
		if ( !Player.IsValid() ) return;
		Holster();
		AssertGravity();

		var seated = Player.GetComponentInParent<ISitTarget>() != null;
		if ( seated || Seated ) sinceSeated = 0;
		Seated = seated;
		if ( seated || system.Ragdoll.Active ) CancelClimb();
		if ( !Climbing && blipEnds ) ReleaseDuck();
		// VotvPlayerSystem.UpdateSeatExit leaves chairs/ATV directly via BaseChair.AskToLeave, so keep engine pressing off
		// here — otherwise engine pressing intercepts E on desk controls/adjacent seats instead of letting you stand up.
		Player.EnablePressing = false;

		var speed = Player.Velocity.WithZ( 0 ).Length;
		var grounded = Player.IsOnGround;
		var sprinting = !seated && grounded && !Player.IsDucking && speed > Walk * 1.15f;
		var able = free && !frozen && !seated && !system.Ragdoll.Active;
		// Airborne last frame too, so the press that jumps off the ground can't also mantle.
		if ( able && !Climbing && !grounded && !wasGrounded && Player.Mode is MoveModeWalk && Input.Pressed( "jump" ) ) TryClimb();
		wasGrounded = grounded;

		CheckFall( seated, grounded );
		frozen |= system.Ragdoll.Active || Climbing;

		// mainPlayer.updateSpeed: no running when starving, sleepless or hurt, and a heavy drag (grabsHeavy) is a flat crawl.
		var drag = system.Interact.DragMass > 0;
		var walk = drag ? Crouch : Walk;
		// Set speeds rather than UseInputControls to freeze: Sandbox's Player rewrites that flag every frame.
		Player.WalkSpeed = frozen ? 0 : walk;
		Player.RunSpeed = frozen ? 0 : drag || (VotvShared.StaminaFactor?.Invoke() ?? 1) < .35f ? walk : Run;
		Player.DuckedSpeed = frozen ? 0 : Crouch;
		Player.JumpSpeed = frozen ? 0 : Jump;

		var moving = !seated && !Climbing && grounded && speed > 20;
		if ( moving && !system.Ragdoll.Active && Player.Mode is MoveModeWalk )
		{
			// mainPlayer's footDistance: a run strides 79 in, a crouch 30, and water doubles either.
			strideLeft -= speed * Time.Delta * (sprinting ? .75f : Player.IsDucking ? 2 : 1) * (InWater( Player.WorldPosition + Vector3.Up * 4 ) ? .5f : 1);
			if ( strideLeft <= 0 )
			{
				strideLeft = Stride;
				Step( sprinting ? .8f : Player.IsDucking ? .25f : .5f, sprinting ? 1.05f : 1 );
			}
		}
		UpdateBob( seated, grounded );
		zoom = zoom.Approach( able && Input.Keyboard.Down( "x" ) ? 1 : 0, Time.Delta / ZoomSeconds );

		if ( free && Input.Keyboard.Pressed( "f" ) ) ToggleFlashlight();
	}

	/// <summary>The mantle's motion and the kick, which need the physics tick.</summary>
	public void FixedUpdate()
	{
		if ( !Player.IsValid() ) return;
		if ( Climbing ) ClimbStep();
		else Kick();
	}

	static float EaseInOut( float a, float exponent )
		=> a < .5f ? .5f * MathF.Pow( 2 * a, exponent ) : 1 - .5f * MathF.Pow( 2 - 2 * a, exponent );

	/// <summary>
	/// Crouches and keeps us down: with a duck button the engine's input would stand us up again on its next tick, so it's
	/// taken away until <see cref="ReleaseDuck"/>.
	/// </summary>
	void HoldDuck()
	{
		if ( !duckHeld )
		{
			duckHeld = true;
			duckButton = Player.DuckButton;
			Player.DuckButton = "";
		}
		Player.UpdateDucking( true );
	}

	void ReleaseDuck()
	{
		if ( !duckHeld ) return;
		duckHeld = false;
		if ( Player.IsValid() ) Player.DuckButton = duckButton;
	}

	// ---------------------------------------------------------------- mantle

	SceneTraceResult Sweep( float radius, Vector3 from, Vector3 to ) => Scene.Trace.Sphere( radius, from, to )
		.IgnoreGameObjectHierarchy( Player.GameObject ).WithCollisionRules( Player.Tags ).Run();

	/// <summary>mainPlayer.processClimb's sphere traces: headroom above, a reach forward, then down onto the ledge.</summary>
	void TryClimb()
	{
		if ( MathF.Abs( Player.Velocity.z ) > 394 || system.Survival.Sleep <= 15 ) return;
		var feet = Player.WorldPosition;
		var half = Player.CurrentHeight * .5f;
		var centre = feet + Vector3.Up * half;
		var floor = Sweep( 5.9f, centre, centre - Vector3.Up * (half + 9.8f) );
		var from = floor.Hit ? floor.EndPosition + Vector3.Up * half : centre;
		var top = from + Vector3.Up * 53.1f;
		if ( Sweep( 5.9f, from, top ).Hit ) return;
		var forward = Rotation.FromYaw( Player.EyeAngles.yaw ).Forward;
		var reach = Sweep( 5.9f, top, top + forward * 13.8f );
		if ( reach.StartedSolid ) return;
		var over = reach.Hit ? reach.EndPosition : top + forward * 13.8f;
		var ledge = Sweep( 3.9f, over, over - Vector3.Up * (Player.IsDucking ? 49 : 59) );
		// Walkable, and really above us.
		if ( !ledge.Hit || ledge.StartedSolid || ledge.Normal.z < .7f || ledge.HitPosition.z < feet.z + 8 ) return;
		var target = ledge.HitPosition + Vector3.Up * .5f;
		if ( Player.TraceBody( target + Vector3.Up, target + Vector3.Up, 1, Player.DuckedHeight / Player.CurrentHeight ).StartedSolid ) return;

		system.Survival.Refresh( 0, -.5f );
		system.Interact.Release();
		// In the air this tucks the feet up and leaves the head where it was.
		HoldDuck();
		// Motion off, as the tumble does: the walk mode then leaves the body to us.
		climbMotion = Player.Body.MotionEnabled;
		Player.Body.Velocity = Vector3.Zero;
		Player.Body.MotionEnabled = false;
		climbFrom = climbAt = Player.WorldPosition;
		climbTo = target;
		sinceClimb = 0;
		Climbing = true;
		Input.Clear( "jump" );
		VotvAudio.PlayNetworked( "pickup", feet + Vector3.Up * 40, .6f, .85f );
	}

	/// <summary>Over a second: up first (ease in/out), then over the lip (a late ease in).</summary>
	void ClimbStep()
	{
		// Something else moved us (a teleport, a respawn): leave it at that.
		if ( system.Ragdoll.Active || Player.WorldPosition.Distance( climbAt ) > 48 ) { CancelClimb(); return; }
		var a = MathF.Min( 1, sinceClimb );
		climbAt = Vector3.Lerp( climbFrom, climbTo, a * a * a * a * a ).WithZ( climbFrom.z.LerpTo( climbTo.z, EaseInOut( a, 1.5f ) ) );
		Player.WorldPosition = climbAt;
		Player.Body.MotionEnabled = false;
		Player.Body.Velocity = Vector3.Zero;
		if ( a >= 1 ) CancelClimb();
	}

	/// <summary>Ends a mantle, finished or not, and gives the body back. Safe to call at any time.</summary>
	public void CancelClimb()
	{
		if ( !Climbing ) return;
		Climbing = false;
		ReleaseDuck();
		if ( !Player.IsValid() || !Player.Body.IsValid() ) return;
		Player.Body.MotionEnabled = climbMotion;
		Player.Body.Velocity = Vector3.Zero;
	}

	/// <summary>Plays VotV's ladder_0..3 rung clanks while climbing any ladder, in both VotV mode and Sandbox mode.</summary>
	public void UpdateLadderAudio( PlayerController player )
	{
		var onLadder = player.IsValid() && !Seated && !system.Ragdoll.Active && player.Mode is MoveModeLadder;
		if ( !onLadder )
		{
			wasOnLadder = false;
			return;
		}
		if ( !wasOnLadder )
		{
			wasOnLadder = true;
			ladderStride = 26f;
			VotvAudio.PlayNetworked( $"/Game/audio/effects/ladder_{Random.Shared.Next( 4 )}", player.WorldPosition + Vector3.Up * 32, .65f, Random.Shared.Float( .94f, 1.06f ), 550 );
			return;
		}
		var climb = player.Velocity.Length;
		if ( climb > 8f )
		{
			ladderStride -= climb * Time.Delta;
			if ( ladderStride <= 0 )
			{
				ladderStride = 30f;
				VotvAudio.PlayNetworked( $"/Game/audio/effects/ladder_{Random.Shared.Next( 4 )}", player.WorldPosition + Vector3.Up * 32, .7f, Random.Shared.Float( .92f, 1.08f ), 550 );
			}
		}
	}

	void ForgetMotion()
	{
		peakFall = 0;
		lastRun = Vector3.Zero;
	}

	/// <summary>event_landed: a hard landing hurts, and a harder one knocks you over.</summary>
	void CheckFall( bool seated, bool grounded )
	{
		var ragdoll = system.Ragdoll;
		// Only walking falls: swimming, ladders, noclip and mantling start the count over.
		if ( seated || Climbing || ragdoll.Active || Player.Mode is not MoveModeWalk )
		{
			ForgetMotion();
			return;
		}

		var velocity = Player.Velocity;
		var before = lastRun;
		lastRun = velocity.WithZ( 0 );

		if ( !grounded )
		{
			// Rising again (a jump, the hook) breaks the fall.
			peakFall = velocity.z > 0 ? 0 : MathF.Max( peakFall, -velocity.z );
			return;
		}

		var fall = peakFall;
		peakFall = 0;
		if ( fall > 100 )
		{
			strideLeft = Stride;
			Step( Math.Clamp( fall / 400, .5f, 1 ), .95f );
		}
		if ( fall <= 0 || ragdoll.JustStood ) return;
		var impact = (fall + (MathF.Abs( before.x ) + MathF.Abs( before.y )) / 4) / UnrealSpace.Scale;
		if ( impact <= HurtImpact || InWater( Player.WorldPosition + Vector3.Up * 4 ) ) return;
		var tumble = impact > TumbleImpact;
		var damage = tumble ? MathF.Pow( impact / 200, 1.5f ) : impact / 200;
		VotvShared.DamagePlayer?.Invoke( damage, "Fall" );
		VotvShared.Play( tumble ? "/Game/audio/effects/pl_fallDeath" : $"/Game/audio/falldamage_{Random.Shared.Next( 1, 3 )}", Player.WorldPosition );
		if ( !tumble )
		{
			// The knees buckle for a moment; the engine then stands us up unless crouch is held.
			HoldDuck();
			blipEnds = .3f;
			return;
		}
		var forward = before.Length > 20 ? before.Normal : Rotation.FromYaw( Player.EyeAngles.yaw ).Forward;
		VotvShared.Play( "atv_bump", Player.WorldPosition, .55f, 1.25f );
		ragdoll.Begin( Player, before.ClampLength( 300 ) + forward * 100 + Vector3.Up * 60, "Hard landing!" );
	}

	/// <summary>
	/// mainPlayer's kick: a loose prop at the legs is punted, and sprinting into one of about 12 kg or more trips you.
	/// </summary>
	void Kick()
	{
		if ( sinceKick < 1 || Seated || system.Ragdoll.Active || system.Ragdoll.JustStood || Player.Mode is not MoveModeWalk ) return;
		var velocity = Player.Velocity / UnrealSpace.Scale; // cm/s, as in the graph
		var speed = velocity.Length;
		if ( speed < 20 ) return;
		var feet = Player.WorldPosition;
		var hits = Scene.Trace.Sphere( KickRadius, feet + Vector3.Up * KickHeight, feet )
			.IgnoreGameObjectHierarchy( Player.GameObject ).WithCollisionRules( Player.Tags ).RunAll();
		foreach ( var hit in hits )
		{
			var go = hit.Collider?.GameObject ?? hit.GameObject;
			var body = go.IsValid() ? go.GetComponentInParent<Rigidbody>() : null;
			if ( !body.IsValid() || !body.MotionEnabled || !body.PhysicsBody.IsValid() || body == system.Interact.Held ) continue;
			if ( Player.GroundObject == go || Player.GroundObject == body.GameObject || VotvInventory.IsHinged( body.GameObject ) ) continue;
			if ( body.GameObject.GetComponentInParent<PlayerController>() != null || body.GameObject.GetComponentInParent<VotvAtv>() != null ) continue;

			var kg = MathF.Max( .1f, VotvInventory.VotvMass( body.GameObject ) );
			var f = MathF.Pow( speed / 800, 5 ) * 800;
			var push = (body.PhysicsBody.MassCenter - feet).WithZ( 0 ).Normal * (.25f * f) + velocity * .75f + Vector3.Up * (.5f * f);
			sinceKick = 0;
			if ( VotvInteract.Own( body ) )
			{
				VotvPhysicsAudio.Attach( body );
				body.Sleeping = false;
				// shortcut: VotV divides by the body's massScale, which the mount doesn't read; massMultiply_ or kg/10 stands
				// in so heavy props don't fly. Read the real scale if kicks feel wrong.
				var massScale = MathF.Max( 1, MathF.Max( kg / 10, VotvInventory.CatalogProp( body.GameObject )?.MassMultiply ?? 1 ) );
				body.Velocity += push * UnrealSpace.Scale / massScale;
				// The graph's small extra knock at the contact, which spins it.
				body.ApplyImpulseAt( hit.HitPosition, Vector3.Up * (.5f * f * UnrealSpace.Scale * body.Mass / 10 / massScale) );
			}
			if ( f / 1600 > .25f ) VotvAudio.PlayNetworked( "atv_bump", hit.HitPosition, .4f, 1.5f );
			if ( speed > 750 && push.Length / kg < 75 )
			{
				VotvShared.Play( "atv_bump", feet, .55f, 1.25f );
				system.Ragdoll.Begin( Player, Player.Velocity.WithZ( 0 ) + Vector3.Up * 110, "Tripped!" );
			}
			return;
		}
	}

	/// <summary>
	/// lib.step: the footstep of what's underfoot, heard by everyone. Water is a trigger, so it's found by overlap: a
	/// splash in the shallows, wading once it's past the knees.
	/// </summary>
	void Step( float volume, float pitch )
	{
		var feet = Player.WorldPosition;
		string[] sounds;
		if ( InWater( feet + Vector3.Up * 4 ) ) sounds = InWater( feet + Vector3.Up * 28 ) ? VotvFootsteps.Wade : VotvFootsteps.Water;
		else
		{
			var hit = Scene.Trace.Ray( feet + Vector3.Up * 8, feet - Vector3.Up * 24 ).IgnoreGameObjectHierarchy( Player.GameObject ).Run();
			var go = hit.Collider?.GameObject ?? hit.GameObject;
			if ( !hit.Hit || !go.IsValid() ) return;
			var meta = go.GetComponentInParent<VotvPropMeta>();
			var model = VotvInventory.ModelOf( go );
			// A mount-built mesh with a list_physSound physical material steps on its row's step cue; anything else guesses by name.
			sounds = VotvModel.PhysSound( model ) is var row && row != Votv.Unreal.VotvCatalog.DefaultPhysSound && row.Step is { } step ? new[] { step }
				: VotvFootsteps.Pick( go.Name, go.Parent?.Name, model?.ResourcePath, meta?.PropId, meta?.ActorClass, hit.Surface?.ResourceName );
		}
		VotvAudio.PlayNetworked( sounds[Random.Shared.Next( sounds.Length )], feet, volume * Random.Shared.Float( .85f, 1 ),
			pitch * Random.Shared.Float( .93f, 1.07f ), 900 );
	}

	bool InWater( Vector3 point ) => Scene.FindInPhysics( new Sphere( point, 4 ) ).Any( g => g.Tags.Has( "water" ) );

	/// <summary>mainPlayer's headbob: the camera only turns, and banks into a strafe; it never moves.</summary>
	void UpdateBob( bool seated, bool grounded )
	{
		var velocity = seated || Climbing ? Vector3.Zero : Player.Velocity / UnrealSpace.Scale;
		var v = velocity.Length / 400;
		var falling = !grounded && Player.Mode is MoveModeWalk;
		// Unclamped lerps, as in the graph. The time wraps at 2, the period of both waves.
		bobTime = (bobTime + Time.Delta * (.2f + 1.3f * v) * (falling ? .1f : 1)) % 2;
		var amplitude = (.2f + .3f * v) * (Player.IsDucking ? 5 : 1) * VotvSettings.Headbob;
		var sway = amplitude * MathF.Cos( bobTime * MathF.PI );
		var bank = 3 * Vector3.Dot( velocity, Rotation.FromYaw( Player.EyeAngles.yaw ).Right ) / 400 * VotvSettings.StrafeTilt;
		// UE pitch (+ is up). VotV leaves the fall tilt unclamped, which is about 50 degrees at terminal speed.
		var pitch = amplitude * MathF.Sin( bobTime * MathF.PI * 2 ) + Math.Clamp( -5 * velocity.z / 400, -15, 15 ) * MathF.Min( 1f, VotvSettings.Headbob );
		var blend = 1 - MathF.Exp( -15 * Time.Delta );
		bob = new Angles( bob.pitch.LerpTo( -pitch, blend ), bob.yaw.LerpTo( -sway, blend ), bob.roll.LerpTo( sway + bank, blend ) );
	}

	public void Bob( ref CameraView view )
	{
		if ( Player.IsValid() && !Player.ThirdPerson ) view.Rotation *= bob.ToRotation();
	}

	/// <summary>VotV's configurable FOV (default 110°), halved while X is held.</summary>
	public void Zoom( ref CameraView view )
	{
		if ( !Player.IsValid() || Player.ThirdPerson ) return;
		var fov = VotvSettings.Fov;
		view.FieldOfView = fov.LerpTo( fov * .5f, EaseInOut( zoom, 3 ) );
	}

	void ToggleFlashlight()
	{
		if ( torch.IsValid() )
		{
			torch.Destroy();
			torch = null;
		}
		else
		{
			// VotV's 50 degree cone; its 1969 in reach is cut short.
			torch = Spot( "VotV flashlight", new Color( 1f, .95f, .85f ) * (3f * VotvSettings.FlashlightBrightness), 1500, 50 );
			torch.GetComponent<SpotLight>().ConeInner = 20;
		}
		VotvShared.Play( "light_switch", Player.EyePosition );
	}

	internal void ExtinguishFlashlight()
	{
		if ( !torch.IsValid() ) return;
		torch.Destroy();
		torch = null;
	}

	internal void RefreshFlashlight()
	{
		if ( torch.IsValid() && torch.GetComponent<SpotLight>() is { } light )
			light.LightColor = new Color( 1f, .95f, .85f ) * (3f * VotvSettings.FlashlightBrightness);
	}

	/// <summary>A local-only spot light, positioned each frame by whoever owns it.</summary>
	public static GameObject Spot( string name, Color color, float range, float cone )
	{
		var go = new GameObject( true, name ) { NetworkMode = NetworkMode.Never };
		var light = go.AddComponent<SpotLight>();
		light.LightColor = color;
		light.Radius = range;
		light.ConeOuter = cone;
		light.ConeInner = cone * .5f;
		return go;
	}

	public void PlaceFlashlight( in CameraView view )
	{
		if ( !torch.IsValid() ) return;
		torch.WorldPosition = FlashlightOrigin( Scene, Player, view, 6f, -4f );
		torch.WorldRotation = view.Rotation;
	}

	/// <summary>
	/// Places a player flashlight ahead of the player's torso cylinder (even when looking straight down at a desk or floor)
	/// so the local player's shadow-only body mesh never projects a silhouette into its own beam, clamped against walls.
	/// </summary>
	internal static Vector3 FlashlightOrigin( Scene scene, PlayerController player, in CameraView view, float rightOffset, float upOffset )
	{
		var flatFwd = view.Rotation.Forward.WithZ( 0 );
		flatFwd = flatFwd.LengthSquared > 0.001f ? flatFwd.Normal : (player.IsValid() ? player.WorldRotation.Forward.WithZ( 0 ).Normal : Vector3.Forward);
		var target = view.Position + flatFwd * 18f + view.Rotation.Forward * 6f + view.Rotation.Right * rightOffset + view.Rotation.Up * upOffset;
		if ( scene.IsValid() )
		{
			var tr = scene.Trace.Ray( view.Position, target ).Radius( 2f );
			if ( player.IsValid() ) tr = tr.IgnoreGameObjectHierarchy( player.GameObject );
			var hit = tr.WithoutTags( "trigger", "water" ).Run();
			if ( hit.Hit ) target = hit.EndPosition;
		}
		return target;
	}
}

/// <summary>
/// Footstep SoundWaves per surface, from the step_ column of VotV's list_physSound (each cue's waves, verified in the v11
/// pak). Engine-free. The fallback for surfaces whose model has no list_physSound physical material (merged scenery,
/// landscape, BSP): the surface is guessed from names.
/// shortcut: the landscape is all grass and merged static scenery (base floors, BSP) is foot_def (the concrete row); sample
/// landscape layers or keep per-mesh phys materials in the cells if dirt roads or wooden floors must sound right.
/// </summary>
internal static class VotvFootsteps
{
	const string Old = "/Game/audio/effects/physics/footsteps/", New = "/Game/audio/newsounds/effects/physics/footsteps/";

	static string[] Set( string prefix, int first, int last ) => Enumerable.Range( first, last - first + 1 ).Select( i => prefix + i ).ToArray();

	public static readonly string[] Water = Set( Old + "foot_water_", 1, 4 ), Wade = Set( Old + "wade_", 1, 8 ),
		// concrete, plastic, food, devices... (foot_def_Cue)
		Default = Set( Old + "foot_def_000", 1, 4 );

	/// <summary>The first row with a word in any name wins, so specific words come before the ones they contain.</summary>
	static readonly (string[] Words, string[] Sounds)[] Rows =
	{
		(W( "landscape" ), Set( Old + "foot_grass_000", 1, 4 )),
		// metal_grate → footstepVent_Cue
		(W( "grate", "catwalk", "ventbig", "vent_", "_vent" ), Set( Old + "footstepVent_", 0, 3 )),
		(W( "chainlink", "fence" ), Set( Old + "footstep_chainlink-0", 1, 4 )),
		(W( "glass", "window", "bottle" ), Set( Old + "foot_glass_000", 1, 4 )),
		// carpet → footstepSand_Cue
		(W( "carpet", "rug", "mattress" ), Set( Old + "footstepSand_000", 1, 4 )),
		(W( "tile", "bathroom", "toilet", "shower" ), Set( Old + "footstep_tile-0", 1, 4 )),
		// paper, cardboard, drywall → footstep_drywall_Cue
		(W( "drywall", "cardboard", "cbox", "orderbox", "paper" ), Set( Old + "footstep_drywall-0", 1, 4 )),
		(W( "snow" ), Set( New + "ns_footstep_snow-0", 1, 6 )),
		(W( "sand", "beach" ), Set( New + "ns_footstep_sand-0", 1, 6 )),
		(W( "gravel" ), Set( New + "ns_footstep_gravel-0", 1, 6 )),
		(W( "dirt", "soil", "mud", "trash pile", "garbage" ), Set( New + "ns_footstep_dirt-0", 1, 6 )),
		// flesh, fruit, goop → footstepGoop_Cue
		(W( "flesh", "goop", "meat" ), Set( "/Game/audio/effects/footstepGoop_", 1, 4 )),
		// rock, concrete_massive → ns_footstep_default_Cue
		(W( "rock", "boulder", "stone", "cliff", "cave" ), Set( New + "ns_footstep_default-0", 1, 6 )),
		// vehicle, metal_hollow/sheet/barrel → ns_footstep_metal_Cue
		(W( "atv", "jeep", "truck", "vehicle", "carbody", "barrel", "fueltank", "locker", "container" ), Set( New + "ns_footstep_metal-0", 1, 6 )),
		// wood_crate, wood_log, slide → ns_footstep_wood_Cue
		(W( "crate", "wbox", "palete", "pallet", "plank", "wood_log" ), Set( New + "ns_footstep_wood-0", 1, 6 )),
		(W( "wood", "table", "desk", "shelf", "bench", "bridge", "chair", "porch" ), Set( Old + "foot_wood_000", 1, 4 )),
		(W( "metal", "steel", "iron", "cremator", "door", "generator", "transformer", "pipe", "lift", "server" ), Set( Old + "foot_metal_000", 1, 4 )),
	};

	static string[] W( params string[] words ) => words;

	public static string[] Pick( params string[] names )
	{
		foreach ( var (words, sounds) in Rows )
			if ( names.Any( n => n != null && words.Any( w => n.Contains( w, StringComparison.OrdinalIgnoreCase ) ) ) ) return sounds;
		return Default;
	}

	/// <summary>Every path the table can play, for checking against the pak.</summary>
	public static IEnumerable<string> All() => Rows.SelectMany( r => r.Sounds ).Concat( Water ).Concat( Wade ).Concat( Default );
}
