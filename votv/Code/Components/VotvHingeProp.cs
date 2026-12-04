using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvHingeProp : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// A VotV prop_swinger_C (bin lids, cabinet, oven and locker doors, gates): use swings it about its hinge between its
/// closed and open angles (docs/swinger-doors.md). VotV hangs these on a physics constraint the player drags; here the
/// host flips <see cref="Open"/> and every machine eases the part there, clicking (<see cref="CloseSound"/>) when it
/// lands shut as a lockable VotV door latches.
/// </summary>
/// <remarks>
/// <see cref="Pivot"/>, <see cref="Axis"/> and the angles are in the object's own frame relative to its placed pose.
/// </remarks>
[Title( "VotV Hinge Prop" ), Category( "Voices of the Void" ), Icon( "door_front" )]
public sealed partial class VotvHingeProp : Component, Component.IPressable
{
	[Property] public string Title { get; set; } = "Door";
	[Property] public Vector3 Pivot { get; set; }
	[Property] public Vector3 Axis { get; set; } = Vector3.Up;
	/// <summary>Degrees about <see cref="Axis"/> from the placed pose to shut and to fully open.</summary>
	[Property] public float ClosedAngle { get; set; }
	[Property] public float OpenAngle { get; set; } = 90;
	[Property] public float Speed { get; set; } = 180;
	[Property] public string OpenSound { get; set; }
	[Property] public string CloseSound { get; set; }
	/// <summary>
	/// prop_safeDoor_C: its safe. While that is locked (updLock: door @locked = safe @locked) the door doesn't swing and use
	/// is getActionOptions' only option, 4, which actionOptionIndex turns into ui_safe.enter.
	/// </summary>
	[Property] public VotvSafe Safe { get; set; }
	bool SafeLocked => Safe.IsValid() && Safe.Locked;

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Open { get; set; }
#pragma warning restore CS0618

	Transform _placed;
	float _angle;
	bool _started;

	protected override void OnStart()
	{
		_placed = LocalTransform;
		_started = true;
		// Straight to its rest (VotV's constraint snaps a door placed outside its swing, e.g. transformer doors, to the stop)
		_angle = Open ? OpenAngle : ClosedAngle;
		Turn();
	}

	// prop_safeDoor_C.lookAt @64-@203: SelectString("Use mouse wheel to unlock the safe", swinger text, safe.locked)
	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		SafeLocked ? new( Title, "lock", "Use mouse wheel to unlock the safe" ) : new( Title, "door_front", Open ? "Close" : "Open" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		if ( SafeLocked ) return Safe.Enter();
		RequestToggle();
		return true;
	}

	protected override void OnUpdate()
	{
		if ( !_started ) return;
		var target = Open ? OpenAngle : ClosedAngle;
		if ( _angle == target ) return;
		_angle = _angle.Approach( target, Speed * Time.Delta );
		// prop_swinger close(): it locks flush with a click once back
		if ( _angle == ClosedAngle && !string.IsNullOrEmpty( CloseSound ) ) VotvAudio.Play( CloseSound, WorldPosition, 0.5f );
		Turn();
	}

	void Turn()
	{
		// Turn rigidly about the pivot relative to the placed pose: p' = pivot + R (p - pivot), the pivot scaled with the part
		var turn = Rotation.FromAxis( Axis, _angle );
		var pivot = Pivot * _placed.Scale;
		LocalTransform = new Transform( _placed.Position + _placed.Rotation * (pivot - turn * pivot), _placed.Rotation * turn, _placed.Scale );
	}

	[Rpc.Host]
	public void RequestToggle()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvHingeProp>()?.GetMethod( nameof( RequestToggle ) );
		if ( method == null ) { if ( Networking.IsHost ) HostToggle(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestToggle ), TypeName = typeof( VotvHingeProp ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostToggle
		};
		__rpc_Wrapper( in wrapped );
#else
		HostToggle();
#endif
	}

	void HostToggle()
	{
		if ( !Networking.IsHost || SafeLocked || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 250 ) ) return;
		Open = !Open;
		if ( Open && !string.IsNullOrEmpty( OpenSound ) ) VotvAudio.PlayNetworked( OpenSound, WorldPosition, 0.5f );
	}
}
