using System;

namespace Votv;

/// <summary>
/// VotV's thrown, dual-ended hook (hook_C: throwSpeed, a cable and a limited soft constraint). LMB is held to charge and
/// released to throw; the head flies under gravity and latches where it lands. While latched the cable runs to the player
/// and the wheel reels it; RMB puts the second end on something else, which leaves a tether (a synced rope in
/// <see cref="VotvTools"/>) and frees the hand. Ticked by VotvTools.
/// shortcut: the flying head and the hand cable are drawn on the thrower's machine only; finished tethers are synced.
/// </summary>
sealed class VotvHook( VotvPlayerSystem system )
{
	public const float Reach = 900, MinLength = 30;
	const float TieReach = 300, MinSpeed = 400, MaxSpeed = 1500, TapTime = .2f, ChargeTime = 1f, FlightTime = 4;
	/// <summary>Small enough to slip between the bars of a grate.</summary>
	const float HeadRadius = .75f;
	/// <summary>Heavier bodies hold the player like a wall instead of being dragged in.</summary>
	const float DragMass = 150;
	/// <summary>hook_single hangs along -Z: its tip is 12.2 cm under the pivot.</summary>
	const float TipLength = 12.2f / 2.54f;
	const string HeadMesh = "mount://votv/meshes/hook/hook_single.vmdl";
	public static readonly Color CableColor = new( .22f, .2f, .17f );

	bool charging, flying;
	TimeSince sinceCharge, sinceThrow;
	Vector3 position, velocity;
	VotvTools.Pin? latched;
	/// <summary>The direction the head struck in, in the latched object's space.</summary>
	Vector3 struck;
	float length;
	GameObject head, line;

	PlayerController Player => system.Player;
	Scene Scene => system.Scene;

	float Power => sinceCharge < TapTime ? .5f : .2f + .8f * Math.Clamp( (sinceCharge - TapTime) / ChargeTime, 0, 1 );

	/// <summary>The HUD reading while charging or latched, else null.</summary>
	public string Status => charging && sinceCharge >= TapTime ? $"Throw power {VotvTools.Bar( Power )}  ·  release LMB"
		: latched != null ? $"Cable {length * .0254f:0.0} m  ·  wheel reel  ·  RMB tie 2nd end  ·  R retract"
		: null;

	public void BeginCharge()
	{
		Retract( false );
		charging = true;
		sinceCharge = 0;
	}

	/// <summary>Called every frame in VotV mode; <paramref name="free"/> is false while the hand can't act.</summary>
	public void HandInput( bool free )
	{
		if ( !charging ) return;
		if ( !free ) charging = false;
		else if ( !Input.Down( "attack1" ) ) Throw( Power );
	}

	void Throw( float power )
	{
		charging = false;
		if ( !Player.IsValid() ) return;
		var eye = Player.EyeTransform;
		position = eye.Position;
		velocity = eye.Forward * MathX.Lerp( MinSpeed, MaxSpeed, power ) + Player.Velocity;
		flying = true;
		sinceThrow = 0;
		head = Head();
		PlaceHead( head, position, eye.Forward );
		line = VotvTools.Line( CableColor, 1.1f );
		VotvAudio.PlayNetworked( "hook", eye.Position );
	}

	/// <summary>RMB. False if the hook is idle, so the button can grab instead.</summary>
	public bool Secondary()
	{
		if ( charging || flying ) { Retract( true ); return true; }
		if ( latched is not { } first ) return false;
		var hit = Scene.Trace.Ray( Player.EyePosition, Player.EyePosition + Player.EyeTransform.Forward * TieReach )
			.IgnoreGameObjectHierarchy( Player.GameObject ).Run();
		if ( !hit.Hit || !first.Alive ) { Retract( true ); return true; }
		var second = Attach( hit );
		if ( first.Object != null && first.Object == second.Object ) { system.Toast( "Hook the second end onto something else." ); return true; }
		var span = first.World.Distance( second.World );
		if ( span > Reach ) { system.Toast( "The cable isn't long enough." ); return true; }
		Retract( false );
		VotvWorldSync.HookTie( Scene, Guid.NewGuid(), first.Object, first.Point, second.Object, second.Point, MathF.Max( 4, span ) );
		VotvAudio.PlayNetworked( "hook_latch", hit.HitPosition );
		system.Toast( "Both ends hooked. Aim at an end: wheel reels, R takes it back." );
		return true;
	}

	/// <summary>The wheel while latched.</summary>
	public bool Wheel( float delta )
	{
		if ( latched == null ) return false;
		length = Math.Clamp( length - MathF.Sign( delta ) * 30, MinLength, Reach );
		return true;
	}

	/// <summary>Puts the hook back in hand. False if there was nothing out.</summary>
	public bool Retract( bool sound )
	{
		if ( !charging && !flying && latched == null ) return false;
		if ( sound && (flying || latched != null) && Player.IsValid() ) VotvShared.Play( "hook", Player.EyePosition, 1, .8f );
		charging = flying = false;
		latched = null;
		if ( head.IsValid() ) head.Destroy();
		if ( line.IsValid() ) line.Destroy();
		head = line = null;
		return true;
	}

	/// <summary>
	/// The pin for a hit. A collectible prop that translation left static gets a body, and a client takes over the body
	/// it hooked, so the cable can move it.
	/// </summary>
	VotvTools.Pin Attach( SceneTraceResult hit )
	{
		var pin = VotvTools.Pin.At( hit );
		var go = hit.Collider?.GameObject ?? hit.GameObject;
		if ( pin.Object is null && Networking.IsHost && go.IsValid() && go.GetComponentInParent<VotvPropMeta>() is { } meta
			&& meta.Kind != VotvItemKind.Poster && VotvInventory.CanCollect( meta.GameObject ) )
		{
			var made = VotvInventory.MakeDynamic( meta.GameObject, meta.Weight );
			made.Sleeping = false;
			return new VotvTools.Pin( made.GameObject, made.WorldTransform.PointToLocal( hit.HitPosition ) );
		}
		var body = pin.Object?.GetComponent<Rigidbody>();
		// Never another player's body or the host-driven ATV: those just hold the cable.
		if ( body.IsValid() && body.IsProxy && !body.GameObject.GetComponent<PlayerController>().IsValid() && !body.GameObject.GetComponent<VotvAtv>().IsValid() )
			body.Network.TakeOwnership();
		return pin;
	}

	void Latch( SceneTraceResult hit )
	{
		var direction = velocity.Normal;
		var pin = Attach( hit );
		flying = false;
		latched = pin;
		struck = pin.Object is null ? direction : pin.Object.WorldRotation.Inverse * direction;
		length = Math.Clamp( From( pin.Body ).Distance( pin.World ), MinLength, Reach );
		VotvAudio.PlayNetworked( "hook_latch", hit.HitPosition );
	}

	static bool Drags( Rigidbody body ) => body.IsValid() && body.Mass <= DragMass;

	/// <summary>Where the cable's player end pulls from: the eye to reel a prop in, the middle of the body to swing.</summary>
	Vector3 From( Rigidbody body ) => Drags( body ) ? Player.EyePosition : Player.WorldPosition + Vector3.Up * 36;

	public void FixedUpdate()
	{
		if ( !flying && latched == null ) return;
		if ( !system.IsVotvMode || !Player.IsValid() || system.Movement.Seated || !Player.Body.IsValid() || latched is { Alive: false } )
		{
			Retract( false );
			return;
		}
		if ( flying ) Fly();
		else Pull( latched.Value );
	}

	void Fly()
	{
		velocity += Scene.PhysicsWorld.Gravity * Time.Delta;
		var next = position + velocity * Time.Delta;
		var hit = Scene.Trace.Ray( position, next ).Radius( HeadRadius ).IgnoreGameObjectHierarchy( Player.GameObject ).Run();
		if ( hit.Hit ) { Latch( hit ); return; }
		position = next;
		if ( sinceThrow > FlightTime || position.Distance( Player.EyePosition ) > Reach ) Retract( true );
	}

	void Pull( VotvTools.Pin pin )
	{
		var anchor = pin.World;
		var body = pin.Body;
		var drags = Drags( body );
		var end = From( body );
		var distance = end.Distance( anchor );
		if ( distance > Reach * 1.5f ) { Retract( true ); return; }
		var stretch = distance - length;
		if ( stretch <= 0 ) return;

		if ( drags )
		{
			// Pulling what we stand on would launch us both.
			if ( Player.GroundObject == body.GameObject ) return;
			// A damped spring on the hooked point, capped so it can't fling or explode.
			var toward = (end - anchor).Normal;
			var closing = Vector3.Dot( body.GetVelocityAtPoint( anchor ) - Player.Velocity, toward );
			var pull = Math.Clamp( stretch * 20 - closing * 5, 0, 1400 );
			body.Sleeping = false;
			body.ApplyForceAt( anchor, toward * pull * body.Mass );
			return;
		}

		var inward = (anchor - end).Normal;
		var moving = Player.Body.Velocity;
		var radial = Vector3.Dot( moving, inward );
		// The taut cable stops outward motion (that is what swings us), then springs back in.
		if ( radial < 0 ) moving -= inward * radial;
		moving += inward * Math.Clamp( stretch * 30 - MathF.Max( radial, 0 ) * 6, 0, 1800 ) * Time.Delta;
		if ( inward.z > .3f && stretch > 2 ) Player.PreventGrounding( .1f );
		Player.Body.Velocity = moving;
	}

	/// <summary>Draws the head and its cable.</summary>
	public void Update()
	{
		if ( !Player.IsValid() ) return;
		var hand = system.Tools.HandPoint;
		if ( flying )
		{
			PlaceHead( head, position, velocity.Normal );
			VotvTools.Draw( line, hand, position, hand.Distance( position ) );
		}
		else if ( latched is { Alive: true } pin )
		{
			var anchor = pin.World;
			PlaceHead( head, anchor, pin.Object is null ? struck : pin.Object.WorldRotation * struck );
			// Slack hangs: the cable is as long as it has been reeled, measured like the pull.
			var slack = MathF.Max( 0, length - From( pin.Body ).Distance( anchor ) );
			VotvTools.Draw( line, hand, anchor, hand.Distance( anchor ) + slack );
		}
	}

	public static GameObject Head()
	{
		var go = new GameObject( true, "VotV hook end" ) { NetworkMode = NetworkMode.Never };
		go.AddComponent<ModelRenderer>().Model = Model.Load( HeadMesh );
		return go;
	}

	/// <summary>Puts the head's tip at <paramref name="tip"/>, pointing along <paramref name="into"/>.</summary>
	public static void PlaceHead( GameObject go, Vector3 tip, Vector3 into )
	{
		if ( !go.IsValid() || into.IsNearZeroLength ) return;
		go.WorldRotation = Rotation.LookAt( into.Normal ) * Rotation.FromPitch( -90 );
		go.WorldPosition = tip - into.Normal * TipLength;
		go.Transform.ClearInterpolation();
	}
}
