using System;
using System.Collections.Generic;

namespace Votv;

#if VOTV_TRUSTED
// The standalone DLL build doesn't run s&box's source generator, so tick subscription is declared by hand.
public sealed partial class VotvDoor : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's door_C: an automatic sliding double door. While unlocked (door.@active) a player in its sensor box opens it;
/// it closes again once the sensor is clear (VotV: RetriggerableDelay 5 s). Leaves slide by <see cref="Slide"/> (left)
/// and -<see cref="Slide"/> (right) in this object's space. Keypads (<see cref="VotvKeypad"/>) lock and unlock it.
/// The host owns the state and senses every connected player (proxies included); every machine animates the leaves
/// and plays the open/close/pry sounds from the synced state, so nothing is sent twice.
/// </summary>
[Title( "VotV Door" ), Category( "Voices of the Void" ), Icon( "sensor_door" )]
public sealed partial class VotvDoor : Component
{
	public const int PriesToOpen = 3;

	/// <summary>VotV trigger key, e.g. "basedoor_security"; keypads find their door by it.</summary>
	[Property] public string Key { get; set; }
	[Property] public List<GameObject> LeftLeaves { get; set; } = new();
	[Property] public List<GameObject> RightLeaves { get; set; } = new();
	/// <summary>Open offset of the left leaves, local to this object (inches).</summary>
	[Property] public Vector3 Slide { get; set; }
	/// <summary>The sensor box's centre and half size in this object's space (inches).</summary>
	[Property] public Vector3 SensorCenter { get; set; }
	[Property] public Vector3 SensorExtents { get; set; }
	[Property] public bool Autoclose { get; set; } = true;
	/// <summary>door_pryable_C: stuck shut until pried open with a crowbar (<see cref="TryPry"/>).</summary>
#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Property, Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Jammed { get; set; }
	/// <summary>O1 pryingCrowbar: pry progress (0..1) and snap stress (0..1; warns at 0.75, snaps crowbar at 1.0).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int Pries { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float PryAlpha { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float SnapStress { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int SnapSerial { get; set; }
#pragma warning restore CS0618
	/// <summary>VotV keycard that opens it (door.@keycardName), or empty.</summary>
	[Property] public string Keycard { get; set; }

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Property, Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Unlocked { get; set; } = true;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool IsOpen { get; set; }
#pragma warning restore CS0618

	/// <summary>
	/// The door's own Blueprint runs in the Kismet VM (a <see cref="VotvBlueprintActor"/> on this object): this component is
	/// then a facade for the hand-port readers (keypads, Arirals, Kerfurs, the event director, saves, the crowbar). The host
	/// mirrors door_C's @isOpened, @active and @jammed into <see cref="IsOpen"/>, <see cref="Unlocked"/> and
	/// <see cref="Jammed"/>, and forwards lock changes, opens, uses and pries to runTrigger, doorOpen, actionOptionIndex and
	/// crowbarOpen. The Blueprint moves the leaves and plays the door sounds; no sensing or sliding happens here.
	/// </summary>
	[Property] public bool Translated { get; set; }

	VotvBlueprintActor Blueprint => GetComponent<VotvBlueprintActor>();
	/// <summary>Host, translated: the last @active seen, so a write to <see cref="Unlocked"/> by a hand-port reader is told apart.</summary>
	bool _vmActive, _pryable, _pried;

	/// <summary>Seconds the leaves take to slide fully (VotV's move timeline is about this long).</summary>
	const float SlideTime = 0.7f;

	readonly List<Vector3> _rest = new();
	float _amount;
	bool _shownOpen;
	int _shownPries, _shownSnaps;
	TimeUntil _holdOpen, _nextSense, _nextPry;
	TimeSince _sinceLocalPry = 10;
	/// <summary>A late joiner's synced state can land after OnStart: snap to it silently instead of replaying it.</summary>
	TimeSince _born;

	protected override void OnStart()
	{
		_rest.Clear();
		foreach ( var leaf in LeftLeaves.Concat( RightLeaves ) ) _rest.Add( leaf.IsValid() ? leaf.LocalPosition : Vector3.Zero );
		_shownOpen = IsOpen;
		_shownPries = Pries;
		_shownSnaps = SnapSerial;
		_amount = IsOpen ? 1 : 0;
		_born = 0;
		// translated: a lock the map gave the hand-port keypad's door (the entrance) reaches door_C through the first SyncFromBlueprint
		(_vmActive, _pryable) = (Translated || Unlocked, Translated && Jammed); // door_pryable_C: the hand port's jam is the crowbar's job
	}

	protected override void OnUpdate()
	{
		// O1: Snap stress eases down while resting between strains (translated pryable doors too: the crowbar stays the facade's)
		if ( Networking.IsHost && Jammed && SnapStress > 0 ) SnapStress = MathF.Max( 0f, SnapStress - Time.Delta * .12f );
		if ( Translated ) { if ( Networking.IsHost ) SyncFromBlueprint(); }
		else if ( Networking.IsHost )
		{
			var usable = Unlocked && !Jammed;
			// ~10 Hz is plenty against a 1.5 s hold, and spares a PlayerController scan per door per frame
			if ( usable && _nextSense <= 0 )
			{
				_nextSense = 0.1f;
				if ( PlayerInSensor() ) _holdOpen = Autoclose ? 1.5f : 1e9f;
			}
			var open = usable && _holdOpen > 0;
			if ( open != IsOpen ) IsOpen = open;
		}

		if ( _born < 1f && !Networking.IsHost )
		{
			(_shownPries, _shownOpen, _shownSnaps) = (Pries, IsOpen, SnapSerial);
			if ( _amount != (IsOpen ? 1f : 0f) ) _amount = IsOpen ? 0.999f : 0.001f;
		}

		if ( SnapSerial != _shownSnaps )
		{
			_shownSnaps = SnapSerial;
			VotvShared.Play( "panel_clink", WorldPosition, 1f, 1.4f );
			if ( _sinceLocalPry < 1.2f && VotvShared.HeldItemKind?.Invoke() == VotvItemKind.Crowbar )
			{
				VotvShared.ConsumeHeldItem?.Invoke();
				VotvShared.ShowToast( "Your crowbar snapped!" );
			}
		}

		if ( Pries != _shownPries )
		{
			// Metal strains with every pry; the last one tears the jam loose.
			_shownPries = Pries;
			VotvShared.Play( "pry", WorldPosition );
			if ( !Jammed ) VotvShared.Play( "panel_clink", WorldPosition );
			else if ( SnapStress >= .75f && _sinceLocalPry < 1.2f )
			{
				VotvShared.Play( "/Game/audio/effects/physics/scrape/metal_scrape", WorldPosition, .8f, 1.3f );
				VotvShared.ShowToast( "Sparks! The crowbar is about to snap — ease off for a moment!" );
			}
		}

		if ( Translated ) return; // the Blueprint moves the leaves and plays the door's own sounds

		if ( IsOpen != _shownOpen )
		{
			_shownOpen = IsOpen;
			VotvShared.Play( IsOpen ? "door_open" : "door_close", WorldPosition );
		}

		var target = IsOpen ? 1f : 0f;
		if ( _amount == target || _rest.Count != LeftLeaves.Count + RightLeaves.Count ) return;
		var step = Time.Delta / SlideTime;
		_amount = target > _amount ? MathF.Min( target, _amount + step ) : MathF.Max( target, _amount - step );
		var eased = _amount * _amount * (3 - 2 * _amount);
		var i = 0;
		foreach ( var leaf in LeftLeaves ) Place( leaf, _rest[i++], Slide * eased );
		foreach ( var leaf in RightLeaves ) Place( leaf, _rest[i++], -Slide * eased );
	}

	static void Place( GameObject leaf, Vector3 rest, Vector3 offset )
	{
		if ( leaf.IsValid() ) leaf.LocalPosition = rest + offset;
	}

	bool PlayerInSensor()
	{
		// Grown by a player's half width, so standing at the sensor's edge counts as VotV's capsule overlap does.
		var reach = SensorExtents + Vector3.One * 16;
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			var d = WorldTransform.PointToLocal( player.WorldPosition + Vector3.Up * 32 ) - SensorCenter;
			if ( MathF.Abs( d.x ) <= reach.x && MathF.Abs( d.y ) <= reach.y && MathF.Abs( d.z ) <= reach.z ) return true;
		}
		return false;
	}

	/// <summary>Host, translated: door_C's state into the synced properties; a lock change a hand-port reader wrote goes to runTrigger (3 unlocks, 2 locks).</summary>
	void SyncFromBlueprint()
	{
		if ( Blueprint?.Instance is not { } inst ) return;
		if ( Unlocked != _vmActive ) VotvKismet.Call( Blueprint, "runTrigger", null, Unlocked ? 3 : 2 );
		_vmActive = Unreal.KismetVm.B( inst.Vars.GetValueOrDefault( "active" ) );
		if ( Unlocked != _vmActive ) Unlocked = _vmActive;
		var open = Unreal.KismetVm.B( inst.Vars.GetValueOrDefault( "isOpened" ) );
		if ( IsOpen != open ) IsOpen = open;
		var jammed = Unreal.KismetVm.B( inst.Vars.GetValueOrDefault( "jammed" ) ) || (_pryable && !_pried);
		if ( Jammed != jammed ) Jammed = jammed;
	}

	/// <summary>Host: unlock (open for a few seconds) or lock it, as passwordLock.setActive does.</summary>
	internal void HostSetUnlocked( bool unlocked )
	{
		if ( !Networking.IsHost ) return;
		if ( Translated )
		{
			// door_C.runTrigger 3/2 sets @active; the readers' "open for a moment" is VotV's doorOpen(false) (it checks lock and motion itself)
			VotvKismet.Call( Blueprint, "runTrigger", null, unlocked ? 3 : 2 );
			if ( unlocked ) VotvKismet.Call( Blueprint, "doorOpen", false );
			(_vmActive, Unlocked) = (unlocked, unlocked);
			return;
		}
		Unlocked = unlocked;
		_holdOpen = unlocked ? 5f : 0f;
	}

	/// <summary>A player used a leaf: open it for a moment if it's unlocked.</summary>
	[Rpc.Host]
	public void RequestOpen()
	{
#if VOTV_TRUSTED
		// No RPC source rewriter in the standalone DLL: route through Rpc like VotvComputer.SendCommand does.
		var method = Game.TypeLibrary.GetType<VotvDoor>()?.GetMethod( nameof( RequestOpen ) );
		if ( method == null ) { WarnNoRpc( nameof( RequestOpen ) ); if ( Networking.IsHost ) HostOpen(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestOpen ), TypeName = typeof( VotvDoor ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostOpen
		};
		__rpc_Wrapper( in wrapped );
#else
		HostOpen();
#endif
	}

#if VOTV_TRUSTED
	static bool rpcWarned;

	/// <summary>A client's request is dropped when TypeLibrary can't see the method: say so once rather than silently.</summary>
	static void WarnNoRpc( string method )
	{
		if ( !rpcWarned ) Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"VotV door: TypeLibrary can't see {nameof( VotvDoor )}.{method}; client door requests are dropped" );
		rpcWarned = true;
	}
#endif

	void HostOpen()
	{
		if ( !Networking.IsHost || !Unlocked || Jammed || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 200 ) ) return;
		_holdOpen = 5f;
	}

	/// <summary>O1 pryingCrowbar: 0.5 s strain cadence, alpha += 0.016667*6, snapStress rises with alpha, warns at 0.75, snaps at 1.0.</summary>
	public bool TryPry( PlayerController player )
	{
		if ( !Jammed || player is { IsProxy: true } ) return false;
		if ( VotvShared.HeldItemKind?.Invoke() != VotvItemKind.Crowbar )
		{
			VotvAudio.PlayNetworked( "door_locked", WorldPosition );
			VotvShared.ShowToast( "It's jammed. Pry it open with a crowbar" );
			return true;
		}
		if ( _nextPry > 0 ) return true;
		_nextPry = .5f;
		_sinceLocalPry = 0;
		RequestPry();
		return true;
	}

	[Rpc.Host]
	public void RequestPry()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvDoor>()?.GetMethod( nameof( RequestPry ) );
		if ( method == null ) { WarnNoRpc( nameof( RequestPry ) ); if ( Networking.IsHost ) HostPry(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestPry ), TypeName = typeof( VotvDoor ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostPry
		};
		__rpc_Wrapper( in wrapped );
#else
		HostPry();
#endif
	}

	void HostPry()
	{
		if ( !Networking.IsHost || !Jammed || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 200 ) ) return;
		PryAlpha = MathF.Min( 1f, PryAlpha + .016667f * 6f );
		SnapStress += .22f * PryAlpha;
		Pries++;
		if ( SnapStress >= 1f )
		{
			SnapStress = 0;
			SnapSerial++;
			return;
		}
		if ( PryAlpha < 1f ) return;
		if ( Translated )
		{
			// the crowbar's work is done: door_pryable_C.crowbarOpen forces the leaves (addDamage) and opens the door
			(_pried, Jammed, SnapStress) = (true, false, 0);
			if ( !VotvKismet.Call( Blueprint, "crowbarOpen", (object)null ) ) VotvKismet.Call( Blueprint, "doorOpen", true );
			return;
		}
		Jammed = false;
		Unlocked = true;
		SnapStress = 0;
		_holdOpen = 5f;
	}

	internal Component.IPressable.Tooltip Tooltip => Jammed
		? new( "Jammed door", "door_front", $"Stuck shut. Pry with crowbar ({PryAlpha * 100:0}%{(SnapStress >= .75f ? " · STRESS HIGH!" : "")})" )
		: Translated ? Blueprint?.GetTooltip( default ) ?? new( "Door", "sensor_door", null )
		: !Unlocked ? new( "Locked door", "lock", Keycard is { Length: > 0 } and not "None" ? $"Needs the keypad code or the {Keycard} keycard." : "Unlock it at the keypad beside it." )
		: new( IsOpen ? "Door" : "Open door", "sensor_door", null );

	internal bool Use( PlayerController player = null )
	{
		if ( Jammed ) return TryPry( player );
		if ( Translated ) { Blueprint?.RequestUse( 0, Vector3.Zero ); return true; } // door_C's lookAt and actionOptionIndex decide (the host traces the player's view for the hit)
		if ( !Unlocked ) { VotvAudio.PlayNetworked( "door_locked", WorldPosition ); return true; }
		RequestOpen();
		return true;
	}
}

/// <summary>On each door leaf (the object with its collider): pressing it uses the <see cref="VotvDoor"/> above it.</summary>
[Title( "VotV Door Leaf" ), Category( "Voices of the Void" ), Icon( "door_sliding" )]
public sealed class VotvDoorLeaf : Component, Component.IPressable
{
	VotvDoor Door => GetComponentInParent<VotvDoor>();

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) => Door?.Tooltip;

	public bool Press( Component.IPressable.Event e ) => e.Source is PlayerController { IsProxy: false } player && Door is { } door && door.Use( player );
}

/// <summary>Shared host-side checks for interaction RPCs.</summary>
static class VotvRpcGuard
{
	/// <summary>The calling player (the local one offline), or null.</summary>
	public static PlayerController Caller( Scene scene )
	{
		var caller = Rpc.Caller;
		var players = scene.GetAllComponents<PlayerController>().ToArray();
		return players.FirstOrDefault( p => caller != null && p.Network.Owner == caller )
			?? (caller == null || caller == Connection.Local ? players.FirstOrDefault( p => !p.IsProxy ) : null);
	}

	/// <summary>Whether the RPC's caller stands within <paramref name="range"/> inches of <paramref name="position"/>.</summary>
	public static bool CallerNear( Scene scene, Vector3 position, float range ) =>
		Caller( scene ) is { } player && player.IsValid() && player.WorldPosition.Distance( position ) <= range;
}
