using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvPowerCord : Sandbox.Internal.IUpdateSubscriber, Sandbox.Internal.IFixedUpdateSubscriber { }
#endif

/// <summary>
/// VotV's cordSocket_C wall outlet (docs/brains-and-power.md §1.1): one slot, its plug head snapping to the "dir" arrow.
/// A base socket is live while the breaker panel's light switch is on and no transformer has tripped; the four outside
/// sockets are always live; a portable generator's two child sockets stay dead (the generator isn't translated).
/// </summary>
[Title( "VotV Power Socket" ), Category( "Voices of the Void" ), Icon( "power" )]
public sealed class VotvPowerSocket : Component, Component.IPressable
{
	/// <summary>The "dir" arrow, socket-local in Unreal cm: where the plug head sits.</summary>
	static readonly Vector3 Dir = new( 3.8f, 0, -6.2f );
	internal static readonly List<VotvPowerSocket> All = new();

	/// <summary>Not a baseSocket: live regardless of the breaker panel.</summary>
	[Property] public bool AlwaysPowered { get; set; }
	/// <summary>A portable generator's child socket: dead until that generator runs.</summary>
	[Property] public bool Generator { get; set; }

	public Vector3 SocketPosition => WorldTransform.PointToWorld( Dir * UnrealSpace.Scale );
	public Vector3 SocketForward => WorldRotation.Forward;
	public bool HasPower => !Generator && (AlwaysPowered || VotvDeskControls.AreSocketsPowered( Scene ));
	/// <summary>The cord plugged in here, or null.</summary>
	public VotvPowerCord PluggedCord => VotvPowerCord.In( this );
	public bool Occupied => PluggedCord is not null;

	protected override void OnEnabled() => All.Add( this );
	protected override void OnDisabled() => All.Remove( this );

	/// <summary>The socket named <paramref name="name"/> (its map actor name) in <paramref name="scene"/>, or null.</summary>
	public static VotvPowerSocket Find( Scene scene, string name )
	{
		if ( string.IsNullOrEmpty( name ) ) return null;
		foreach ( var s in All )
			if ( s.Scene == scene && s.GameObject.Name == name ) return s;
		return null;
	}

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) => PluggedCord is { } cord
		? new( $"Unplug {cord.ApplianceName}", "power_off", HasPower ? "Power Outlet (Powered)" : "Power Outlet (No Power)" )
		: new( HasPower ? "Power Outlet (Powered)" : "Power Outlet (No Power)", "power", "Grab a plug (RMB) and bring it here" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		if ( PluggedCord is { } cord ) cord.RequestUnplug();
		else VotvShared.ShowToast( "Grab an appliance's plug (RMB) and bring it to the outlet." );
		return true;
	}
}

/// <summary>
/// VotV's cord_C (§1.2, objects/cord bytecode): an appliance's plug on a cable.
/// <list type="bullet">
/// <item>At rest the head sits reeled in on the appliance (disconnect(): attached to the cord root, pitch -20).</item>
/// <item>A player takes it and carries it; within <see cref="SnapRadius"/> of a free <see cref="VotvPowerSocket"/> (or let
/// go there) it plugs in. Let go anywhere else, it reels back.</item>
/// <item>Plugged in, the appliance is held to the socket by a soft limit at cordMaxLength (stiffness 100, damping 10) and
/// may still move inside it. Once the cable is stretched to cordMaxLength · 1.2 + 100 cm (460 cm for the stock 300) the
/// plug pops out and reels back. The same pull-out ends a carry.</item>
/// </list>
/// The host decides plugging and unplugging; the plug's transform comes from whoever holds it. Appliances and the
/// wheeled Kerfur read <see cref="IsPowered"/>. Kerfur-Omega has no cord (kerfurOmega_C is a Character with no battery).
/// </summary>
[Title( "VotV Power Cord" ), Category( "Voices of the Void" ), Icon( "electrical_services" )]
public sealed partial class VotvPowerCord : Component, Component.IPressable
{
	const string HeadMesh = "/Game/meshes/elecCord/elecCord_socketHead";
	/// <summary>VotV snaps within 5 cm on release; generous here so carrying the plug to an outlet is easy.</summary>
	public const float SnapRadius = 9;
	internal static readonly List<VotvPowerCord> All = new();

	[Property] public GameObject Appliance { get; set; }
	/// <summary>Where the cable leaves the appliance, in its local space.</summary>
	[Property] public Vector3 AnchorLocal { get; set; }
	/// <summary>cordMaxLength in inches (VotV 300 cm).</summary>
	[Property] public float MaxLength { get; set; } = 300 * UnrealSpace.Scale;
	/// <summary>The cord actor's rotation in the appliance's space: which way the reeled-in head points.</summary>
	[Property] public Rotation RestLocal { get; set; } = Rotation.Identity;

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	/// <summary>The socket's object name (map actor names are the same on every machine), empty when unplugged.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string SocketName { get; set; }
#pragma warning restore CS0618

	public VotvPowerSocket PluggedSocket => Resolve();
	public bool IsPluggedIn => PluggedSocket is not null;
	public bool IsPowered => PluggedSocket is { HasPower: true };
	public Vector3 Anchor => Appliance.IsValid() ? Appliance.WorldTransform.PointToWorld( AnchorLocal ) : WorldPosition;
	/// <summary>Neither plugged in nor in a hand: the head is on the appliance.</summary>
	public bool IsReeledIn => !IsPluggedIn && !Held && !Pending;
	Rotation RestRotation => (Appliance.IsValid() ? Appliance.WorldRotation : WorldRotation) * RestLocal * Rotation.FromPitch( 20 );
	/// <summary>The reeled-in head: 5 cm out along the cord (cord_C's head sits at relative X 5), where it can be taken hold of.</summary>
	Vector3 RestPosition => Anchor + ((Appliance.IsValid() ? Appliance.WorldRotation : WorldRotation) * RestLocal).Forward * (5 * UnrealSpace.Scale);
	// Only the machine carrying the plug knows these; everyone else just gets its transform.
	bool Held => RealTime.Now < _heldUntil;
	bool Pending => RealTime.Now < _pendingUntil;
	/// <summary>VotV's pull-out distance: cordMaxLength · 1.2 + 100 cm.</summary>
	public float PullOut => MaxLength * 1.2f + 100 * UnrealSpace.Scale;
	internal string ApplianceName => Appliance.IsValid() ? VotvInventory.Name( Appliance ) : "plug";

	VotvPowerSocket _socket;
	string _resolved, _shownSocket, _ignore;
	GameObject _cable;
	float _heldUntil, _pendingUntil;

	VotvPowerSocket Resolve()
	{
		if ( string.IsNullOrEmpty( SocketName ) ) return null;
		if ( _resolved != SocketName || !_socket.IsValid() ) (_resolved, _socket) = (SocketName, VotvPowerSocket.Find( Scene, SocketName ));
		return _socket;
	}

	// ---------------------------------------------------------------- public API

	/// <summary>The cord plugged into <paramref name="socket"/>, or null.</summary>
	public static VotvPowerCord In( VotvPowerSocket socket )
	{
		foreach ( var c in All )
			if ( c.PluggedSocket == socket ) return c;
		return null;
	}

	/// <summary>The cord whose cable leaves <paramref name="appliance"/>, or null.</summary>
	public static VotvPowerCord ForAppliance( GameObject appliance )
	{
		foreach ( var c in All )
			if ( c.Appliance == appliance ) return c;
		return null;
	}

	public static VotvPowerSocket FindNearestFreeSocket( Scene scene, Vector3 pos, float maxDist )
	{
		VotvPowerSocket best = null;
		foreach ( var s in VotvPowerSocket.All )
		{
			if ( s.Scene != scene || s.Occupied ) continue;
			var d = s.SocketPosition.Distance( pos );
			if ( d > maxDist ) continue;
			(best, maxDist) = (s, d);
		}
		return best;
	}

	/// <summary>
	/// Host: gives <paramref name="owner"/> a networked plug whose cable leaves at <paramref name="localAnchor"/> (its
	/// local space). Returns the existing cord if it has one.
	/// </summary>
	public static VotvPowerCord Attach( GameObject owner, Vector3 localAnchor, float maxLengthInches = 180f, float yaw = 0 )
	{
		if ( !owner.IsValid() || (Networking.IsActive && !Networking.IsHost) ) return null;
		if ( ForAppliance( owner ) is { } existing ) return existing;
		var cord = Create( owner, owner.WorldTransform.PointToWorld( localAnchor ), owner.WorldRotation * Rotation.FromYaw( yaw ), maxLengthInches );
		if ( cord is not null && Networking.IsActive ) cord.GameObject.NetworkSpawn();
		return cord;
	}

	/// <summary>The plug object (not network-spawned): head model, small body, the cord component.</summary>
	internal static VotvPowerCord Create( GameObject appliance, Vector3 anchor, Rotation rotation, float maxLengthInches )
	{
		var go = new GameObject( true, $"Plug ({appliance.Name})" ) { WorldPosition = anchor, WorldRotation = rotation, NetworkMode = NetworkMode.Object };
		// Whoever grabs it simulates it, so carrying it is smooth for clients too.
		go.Network.SetOwnerTransfer( OwnerTransfer.Takeover );
		go.Network.SetOrphanedMode( NetworkOrphaned.Host );
		var url = (Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount)?.MountUrl( HeadMesh, ".vmdl" );
		var model = url is null ? null : Model.Load( url );
		if ( model is null || model.IsError )
		{
			model = Model.Load( "models/dev/box.vmdl" );
			go.WorldScale = 1.6f / MathF.Max( 1, model.Bounds.Size.x );
		}
		go.AddComponent<ModelRenderer>().Model = model;
		var box = go.AddComponent<BoxCollider>();
		// Never under 1.5 in, so it stays easy to aim at.
		(box.Center, box.Scale, box.IsTrigger) = (model.Bounds.Center, Vector3.Max( model.Bounds.Size, 1.5f / MathF.Max( go.WorldScale.x, 0.01f ) ), true);
		var body = go.AddComponent<Rigidbody>();
		(body.MassOverride, body.StartAsleep, body.LinearDamping, body.AngularDamping) = (1, true, .5f, 2);
		var meta = go.AddComponent<VotvPropMeta>();
		(meta.DisplayName, meta.CanCollect, meta.Weight, meta.ActorName) = ($"{VotvInventory.Name( appliance )} plug", false, 1, go.Name);
		var cord = go.AddComponent<VotvPowerCord>();
		(cord.Appliance, cord.AnchorLocal, cord.MaxLength) = (appliance, appliance.WorldTransform.PointToLocal( anchor ), maxLengthInches);
		cord.RestLocal = appliance.WorldRotation.Inverse * rotation;
		// Reeled in until someone takes it.
		body.MotionEnabled = false;
		return cord;
	}

	// ---------------------------------------------------------------- use

	public bool CanPress( Component.IPressable.Event e ) => IsPluggedIn;

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		new( $"Unplug {ApplianceName}", "power_off", IsPowered ? "Powered" : "No power" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		RequestUnplug();
		return true;
	}

	/// <summary>
	/// VotvInteract, every tick this machine carries the plug: plugs into a free socket in reach (not the one it just
	/// came out of) and says whether the carry ends (plugged, or pulled past <see cref="PullOut"/> back to the appliance).
	/// </summary>
	internal bool WhileHeld()
	{
		if ( IsPluggedIn ) return true;
		_heldUntil = RealTime.Now + .3f;
		if ( Anchor.Distance( WorldPosition ) > PullOut ) { ReturnHome(); return true; }
		var socket = FindNearestFreeSocket( Scene, WorldPosition, SnapRadius );
		if ( socket is null || socket.GameObject.Name == _ignore ) return false;
		RequestPlug( socket.GameObject.Name );
		return true;
	}

	/// <summary>VotV's tryToConnect on letting go: the outlet aimed at, else the nearest within twice the snap radius.</summary>
	internal void Released( Ray aim )
	{
		_heldUntil = 0;
		if ( IsPluggedIn ) return;
		var hit = Scene.Trace.Ray( aim, 110 ).HitTriggers().WithTag( "votv-socket" ).Run();
		var aimed = hit.Hit ? hit.GameObject?.GetComponentInParent<VotvPowerSocket>() : null;
		var socket = aimed is { Occupied: false } && aimed.SocketPosition.Distance( WorldPosition ) < 60 ? aimed
			: FindNearestFreeSocket( Scene, WorldPosition, SnapRadius * 2 );
		if ( socket is null ) return;
		// Stays put at the outlet until the host answers, instead of reeling in and jumping back.
		_pendingUntil = RealTime.Now + .6f;
		RequestPlug( socket.GameObject.Name );
	}

	/// <summary>VotvInteract, on taking the plug in hand: its body wakes so it can be carried.</summary>
	internal void BeginHold()
	{
		_heldUntil = RealTime.Now + .5f;
		if ( GetComponent<Rigidbody>() is { } body ) (body.MotionEnabled, body.Sleeping) = (true, false);
	}

	void ReturnHome()
	{
		_heldUntil = _pendingUntil = 0;
		if ( IsProxy ) return;
		WorldPosition = RestPosition;
		WorldRotation = RestRotation;
		Transform.ClearInterpolation();
		if ( GetComponent<Rigidbody>() is { } body ) (body.Velocity, body.AngularVelocity) = (Vector3.Zero, Vector3.Zero);
	}

	// ---------------------------------------------------------------- host

	[Rpc.Host]
	public void RequestPlug( string socket )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvPowerCord>()?.GetMethod( nameof( RequestPlug ) );
		if ( method == null ) { if ( Networking.IsHost ) HostPlug( socket ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestPlug ), TypeName = typeof( VotvPowerCord ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostPlug( socket )
		};
		__rpc_Wrapper( in wrapped, socket );
#else
		HostPlug( socket );
#endif
	}

	[Rpc.Host]
	public void RequestUnplug()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvPowerCord>()?.GetMethod( nameof( RequestUnplug ) );
		if ( method == null ) { if ( Networking.IsHost ) HostUnplug( true ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestUnplug ), TypeName = typeof( VotvPowerCord ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostUnplug( true )
		};
		__rpc_Wrapper( in wrapped );
#else
		HostUnplug( true );
#endif
	}

	void HostPlug( string name )
	{
		if ( !Networking.IsHost || IsPluggedIn || string.IsNullOrEmpty( name ) ) return;
		var socket = VotvPowerSocket.Find( Scene, name );
		// Capacity 1; the plug must be at it (with room for lag), and the cable must reach.
		if ( socket is null || socket.Occupied || socket.SocketPosition.Distance( WorldPosition ) > 60
			|| socket.SocketPosition.Distance( Anchor ) >= PullOut || !VotvRpcGuard.CallerNear( Scene, socket.SocketPosition, 300 ) ) return;
		SocketName = name;
		// connect: the spark (and cordPlugged) only from a live socket.
		if ( socket.HasPower ) Spark( socket.SocketPosition );
		else VotvAudio.PlayNetworked( "click", socket.SocketPosition, .4f );
	}

	void HostUnplug( bool byHand )
	{
		if ( !Networking.IsHost || PluggedSocket is not { } socket ) return;
		if ( byHand && !VotvRpcGuard.CallerNear( Scene, socket.SocketPosition, 300 ) ) return;
		SocketName = null;
		if ( socket.HasPower ) Spark( socket.SocketPosition );
	}

	static void Spark( Vector3 at ) => VotvAudio.PlayNetworked( "/Game/audio/effects/sparkSh-0" + Random.Shared.Next( 1, 5 ), at, .6f );

	// ---------------------------------------------------------------- ticking

	protected override void OnEnabled() => All.Add( this );

	protected override void OnDisabled()
	{
		All.Remove( this );
		if ( _cable.IsValid() ) _cable.Destroy();
		_cable = null;
	}

	protected override void OnFixedUpdate()
	{
		if ( Networking.IsHost )
		{
			if ( !Appliance.IsValid() ) { GameObject.Destroy(); return; }
			// Pull-out: the appliance dragged too far from its socket, or the socket gone.
			if ( !string.IsNullOrEmpty( SocketName ) && (PluggedSocket is not { } s || s.SocketPosition.Distance( Anchor ) >= PullOut) ) HostUnplug( false );
		}
		// connect(): the appliance is constrained to the socket with a soft linear limit at cordMaxLength (stiffness 100,
		// damping 10, per cm and per cm/s, so the same numbers per inch). It only matters for a body that can move.
		if ( PluggedSocket is { } plug && Appliance.IsValid() && Appliance.GetComponent<Rigidbody>() is { IsProxy: false, MotionEnabled: true } tethered )
		{
			var pull = plug.SocketPosition - Anchor;
			var stretch = pull.Length - MaxLength;
			if ( stretch > 0 )
			{
				var toSocket = pull.Normal;
				tethered.Sleeping = false;
				tethered.Velocity += toSocket * ((100 * stretch - 10 * Vector3.Dot( tethered.Velocity, toSocket )) / MathF.Max( tethered.Mass, 1 ) * Time.Delta);
			}
		}
		if ( IsProxy || IsPluggedIn || GetComponent<Rigidbody>() is not { MotionEnabled: true } body ) return;
		// The cable: past cordMaxLength the plug is drawn back toward the appliance, like VotV's soft constraint.
		var offset = Anchor - WorldPosition;
		var distance = offset.Length;
		if ( distance <= MaxLength ) return;
		if ( distance > PullOut ) { ReturnHome(); return; }
		var dir = offset / distance;
		body.Sleeping = false;
		body.Velocity += dir * (MathF.Max( 0, -Vector3.Dot( body.Velocity, dir ) ) + (distance - MaxLength) * 4);
	}

	protected override void OnUpdate()
	{
		var socket = PluggedSocket;
		// Unplugged here: don't snap straight back into it until the plug has been carried away.
		if ( _shownSocket != SocketName )
		{
			if ( socket is null && !string.IsNullOrEmpty( _shownSocket ) ) _ignore = _shownSocket;
			_shownSocket = SocketName;
		}
		if ( _ignore is not null && (VotvPowerSocket.Find( Scene, _ignore ) is not { } ignored || ignored.SocketPosition.Distance( WorldPosition ) > SnapRadius * 1.5f) ) _ignore = null;

		if ( socket is not null ) _pendingUntil = 0;
		// A body only while this machine carries it; plugged in or reeled in it is placed, not simulated.
		var carried = socket is null && Held && !IsProxy;
		var body = GetComponent<Rigidbody>();
		if ( body.IsValid() && body.MotionEnabled != carried ) body.MotionEnabled = carried;
		if ( GetComponent<BoxCollider>() is { } box )
		{
			// VotV's reeled-in/plugged head is QueryOnly (cord_C disconnect): a trigger here, still aimed at (VotvInteract traces
			// triggers), solid only once carried clear of its own appliance's body, which it would otherwise shove.
			var solid = carried && !(Appliance.IsValid() && Appliance.GetComponentInParent<Rigidbody>()?.PhysicsBody is { } own
				&& own.GetBounds().Overlaps( box.GetWorldBounds() ));
			if ( box.IsTrigger == solid ) box.IsTrigger = !solid;
		}
		if ( !IsProxy )
		{
			if ( socket is not null ) (WorldPosition, WorldRotation) = (socket.SocketPosition, socket.WorldRotation);
			else if ( !Held && !Pending ) (WorldPosition, WorldRotation) = (RestPosition, RestRotation);
		}

		if ( !_cable.IsValid() ) _cable = VotvTools.Line( new Color( .08f, .08f, .08f ), 1.5f * UnrealSpace.Scale );
		var from = Anchor;
		var to = WorldPosition;
		// VotV's CableComponent is one straight segment; here it hangs with a little slack, never the whole
		// cordMaxLength (that would drop the loop through the floor), and is taut by the time it is fully paid out.
		var span = from.Distance( to );
		VotvTools.Draw( _cable, from, to, MathF.Max( span, MathF.Min( MaxLength, span * 1.12f + 2 ) ) );
	}
}
