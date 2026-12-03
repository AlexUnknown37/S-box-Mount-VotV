using System;

namespace Votv;

/// <summary>
/// A VotV machine with named use hotspots (cremator handle/valve/info, lift buttons, microwave box). The hotspot
/// (<see cref="VotvActivationPoint"/>) calls this on the pressing machine; implementations forward to the host.
/// </summary>
public interface IVotvActivatable
{
	string ActivationLabel( string pointName );
	bool CanActivate( string pointName );
	void Activate( string pointName, PlayerController player );
}

/// <summary>
/// One of a VotV actor's use boxes: a BoxComponent on the custom ECC_GameTraceChannel2 "usable" channel (or a named
/// machine box), kept at the pak box's world transform and extent as a trigger, so the VotV crosshair menu and
/// Sandbox's use trace (both hit triggers) find it without it blocking anything.
/// </summary>
[Title( "VotV Activation Point" ), Category( "Voices of the Void" ), Icon( "touch_app" )]
public sealed class VotvActivationPoint : Component, Component.IPressable
{
	/// <summary>The pak component name, e.g. "handle", "gasValve", "buttonsElev1".</summary>
	[Property] public string PointName { get; set; }
	/// <summary>The machine's name, shown as the menu heading.</summary>
	[Property] public string Label { get; set; }
	/// <summary>Object holding the <see cref="IVotvActivatable"/> (it or a parent); this object when unset.</summary>
	[Property] public GameObject Target { get; set; }

	IVotvActivatable Machine => (Target.IsValid() ? Target : GameObject).Components
		.GetAll<IVotvActivatable>( FindMode.EverythingInSelfAndAncestors ).FirstOrDefault();

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		Machine is { } m ? new( m.ActivationLabel( PointName ), "touch_app", Label ) : null;

	public bool CanPress( Component.IPressable.Event e ) => Machine?.CanActivate( PointName ) == true;

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } player || Machine is not { } machine ) return false;
		machine.Activate( PointName, player );
		return true;
	}
}

#if VOTV_TRUSTED
public sealed partial class VotvHingeDoor : Sandbox.Internal.IFixedUpdateSubscriber, Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// A VotV door hung on a PhysicsConstraintComponent (prop_swinger: cremator and microwave doors) or a locker door,
/// as a real Rigidbody on a <see cref="HingeJoint"/> to its frame: grab and swing it, or use it to push it open/shut.
/// The joint limits the swing to ±<see cref="OpenAngle"/>; the closed side and the use "motor" are applied here as
/// angular velocity about the hinge on whichever machine simulates the door, so no joint sign convention is assumed.
/// </summary>
/// <remarks>
/// Angles follow <see cref="Rotation.FromAxis"/> about <see cref="Axis"/> (door space at the closed pose).
/// <see cref="ClosedRotation"/> is the door's rotation relative to <see cref="Frame"/> when closed, set by the map
/// builder, so a late joiner reads the angle right even if the door is open.
/// </remarks>
[Title( "VotV Hinge Door" ), Category( "Voices of the Void" ), Icon( "door_front" )]
public sealed partial class VotvHingeDoor : Component, Component.IPressable
{
	[Property] public string Title { get; set; } = "Door";
	/// <summary>The body it hangs on (cremator body, microwave, locker), or null for the world.</summary>
	[Property] public GameObject Frame { get; set; }
	[Property] public Vector3 Axis { get; set; } = Vector3.Up;
	/// <summary>Degrees from closed to fully open, signed by the swing direction.</summary>
	[Property] public float OpenAngle { get; set; } = 90;
	[Property] public Rotation ClosedRotation { get; set; } = Rotation.Identity;
	/// <summary>The shut door relative to <see cref="Frame"/> (world space without one), where it latches.</summary>
	[Property] public Transform ClosedLocal { get; set; }
	[Property] public string OpenSound { get; set; }
	[Property] public string CloseSound { get; set; }
	/// <summary>prop_swinger @isLockable: starts latched at the closed pose and re-latches on close() until used or grabbed.</summary>
	[Property] public bool Lockable { get; set; }

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Open { get; set; }
	/// <summary>Held shut (the cremator locks its door while burning: setClosed).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Locked { get; set; }
	/// <summary>Bumped by each use, so whichever machine simulates the door drives it even when Open didn't change.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int Uses { get; set; }
#pragma warning restore CS0618

	/// <summary>Within this of closed counts as shut (cremator: dot(closeArrow, door forward) >= 0.995).</summary>
	public const float ClosedDegrees = 5.7f;
	/// <summary>prop_swinger's tick latches a swung door back within dot(mirrorAxis, forward) >= 0.999 of shut.</summary>
	const float LatchDegrees = 2.56f;

	/// <summary>Current opening in degrees, positive towards <see cref="OpenAngle"/>.</summary>
	public float Angle { get; private set; }
	public bool IsClosed => Angle < ClosedDegrees;
	public bool IsLatched => _latched;

	int _seenUses;
	bool _shownOpen, _swung, _latched;
	TimeUntil _drive;
	Rigidbody _body;
	HingeJoint _joint;

	protected override void OnStart()
	{
		_body = GetComponent<Rigidbody>();
		_joint = GetComponent<HingeJoint>();
		_seenUses = Uses;
		Angle = Measure();
		_shownOpen = !IsClosed;
		_latched = Lockable && !Open && IsClosed;
		ApplyLatch();
	}

	void ApplyLatch()
	{
		if ( !_joint.IsValid() ) return;
		_joint.LimitEnabled = true;
		var half = MathF.Abs( OpenAngle ) / 2;
		(_joint.MinAngle, _joint.MaxAngle) = _latched ? (OpenAngle / 2, OpenAngle / 2) : (-half, half);
	}

	void SetLatched( bool latched )
	{
		if ( _latched == latched ) return;
		_latched = latched;
		ApplyLatch();
	}

	/// <summary>VotvInteract, on grabbing a door leaf: unlatches a lockable door so it can be swung by hand.</summary>
	internal void BeginGrab()
	{
		if ( Locked ) return;
		SetLatched( false );
		_swung = Angle > LatchDegrees;
	}

	Rotation FrameRotation => Frame.IsValid() ? Frame.WorldRotation : Rotation.Identity;

	/// <summary>Signed opening from the transforms (every machine sees the synced door, so no state is sent).</summary>
	float Measure()
	{
		var delta = FrameRotation.Inverse * WorldRotation * ClosedRotation.Inverse;
		var axis = ClosedRotation * Axis.Normal;
		var radians = 2 * MathF.Atan2( delta.x * axis.x + delta.y * axis.y + delta.z * axis.z, delta.w );
		if ( radians > MathF.PI ) radians -= 2 * MathF.PI;
		if ( radians < -MathF.PI ) radians += 2 * MathF.PI;
		return radians.RadianToDegree() * MathF.Sign( OpenAngle );
	}

	protected override void OnUpdate()
	{
		Angle = Measure();
		// Open/close sounds follow the swing itself, so grabbing it plays them too.
		if ( !_shownOpen && Angle > LatchDegrees ) { _shownOpen = true; Play( OpenSound ); }
		else if ( _shownOpen && Angle < 1 ) { _shownOpen = false; Play( CloseSound ); }
	}

	void Play( string sound )
	{
		if ( !string.IsNullOrEmpty( sound ) ) VotvAudio.Play( sound, WorldPosition, 0.6f );
	}

	protected override void OnFixedUpdate()
	{
		if ( !_body.IsValid() || _body.IsProxy || !_body.MotionEnabled ) return;
		var angle = Measure();
		if ( _latched && angle > ClosedDegrees ) SetLatched( false );
		if ( _seenUses != Uses )
		{
			_seenUses = Uses;
			if ( Open && !Locked ) SetLatched( false );
			_drive = 2f;
		}
		if ( _latched ) return;
		var axis = FrameRotation * ClosedRotation * Axis.Normal * MathF.Sign( OpenAngle );
		var spin = Vector3.Dot( _body.AngularVelocity, axis );
		// prop_swinger close(): swung out and back within the latch it locks flush (every machine hears it land). Checked a
		// step ahead too, since a slam covers more than the latch between ticks and bounces off the stop.
		var frameBody = Frame.IsValid() ? Frame.GetComponent<Rigidbody>() : null;
		var step = (spin - (frameBody.IsValid() ? Vector3.Dot( frameBody.AngularVelocity, axis ) : 0)).RadianToDegree() * Time.Delta;
		var held = VotvShared.IsHeldBody?.Invoke( _body ) == true;
		if ( angle > LatchDegrees && angle + step > LatchDegrees ) _swung = true;
		else if ( (_swung || (Lockable && !held && angle <= LatchDegrees)) && !(Open && _drive > 0) ) { Latch(); return; }
		var target = spin;
		// Swung past closed: spring back and never further (the frame doesn't collide with it, as in VotV).
		if ( angle < 0 ) target = MathF.Max( spin, -angle.DegreeToRadian() * 10 );
		var goal = Locked ? 0 : _drive > 0 ? (Open ? MathF.Abs( OpenAngle ) : 0) : float.NaN;
		if ( Locked && angle > 1 ) _drive = 0.5f;
		if ( !float.IsNaN( goal ) && (_drive > 0 || Locked) )
		{
			if ( MathF.Abs( goal - angle ) < 2 ) _drive = 0;
			else target = Math.Clamp( (goal - angle).DegreeToRadian() * 4, -3, 3 );
		}
		if ( target == spin ) return;
		_body.Sleeping = false;
		_body.AngularVelocity += axis * (target - spin);
	}

	void Latch()
	{
		_swung = false;
		_drive = 0;
		WorldTransform = Frame.IsValid() ? Frame.WorldTransform.ToWorld( ClosedLocal ) : ClosedLocal;
		var frame = Frame.IsValid() ? Frame.GetComponent<Rigidbody>() : null;
		(_body.Velocity, _body.AngularVelocity) = frame.IsValid() ? (frame.Velocity, frame.AngularVelocity) : (Vector3.Zero, Vector3.Zero);
		if ( Lockable ) SetLatched( true );
	}

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		new( Title, "door_front", Locked ? "Locked" : IsClosed ? "Open" : "Close" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		RequestToggle();
		return true;
	}

	[Rpc.Host]
	public void RequestToggle()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvHingeDoor>()?.GetMethod( nameof( RequestToggle ) );
		if ( method == null ) { if ( Networking.IsHost ) HostToggle(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestToggle ), TypeName = typeof( VotvHingeDoor ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostToggle
		};
		__rpc_Wrapper( in wrapped );
#else
		HostToggle();
#endif
	}

	void HostToggle()
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 250 ) ) return;
		if ( Locked ) { VotvAudio.PlayNetworked( "/Game/audio/effects/door1_locked", WorldPosition, 0.5f ); return; }
		// Toggle from where it actually is, so a door swung open by hand closes on the next use.
		Open = IsClosed;
		Uses++;
	}
}
