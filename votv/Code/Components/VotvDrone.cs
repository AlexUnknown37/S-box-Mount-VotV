using System;
using System.Collections.Generic;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvDrone : Sandbox.Internal.IUpdateSubscriber, Sandbox.Internal.IFixedUpdateSubscriber { }
#endif

/// <summary>
/// VotV's delivery drone (drone_C, drone_2 in untitled_1), from ExecuteUbergraph_drone. beginFly runs it along
/// droneSpline (spline_2) point by point (@direction false) to droneSellLocation.loc (@pickupLoc), where it hovers
/// (@flyingType 1): soundAlarm plays, compileOrder drops the order and, with @leaveAfter5min, it takes off again after
/// five minutes (or when called from the console: @canTakeoff → @direction true, @pickedup). Back at the spline start
/// droneSellLocation.sell pays for what it carried (lib.addPoints and the "Package recieved" email), then checkOrders
/// sends it out again for the next queued order or it goes idle (@flyingType -1).
/// </summary>
/// <remarks>
/// Host-authoritative: the host moves this networked object and the pose syncs; phase, cargo and notices are synced so
/// every machine draws the carried box, loops the blade sounds and shows the same toasts.
/// shortcut: the drone follows the sampled spline kinematically (VotV pushes a physics sphere with AddForce and damping);
/// the rotor model is drawn rigid in its bind pose (newdroneBlades_spinning1 isn't played); the hanging sack is left out.
/// </remarks>
[Title( "VotV Delivery Drone" ), Category( "Voices of the Void" ), Icon( "flight" )]
public sealed partial class VotvDrone : Component
{
	public enum Phase { Idle, Inbound, Hovering, Outbound }

	/// <summary>World points (inches): spline_2 sampled from its far end, then the pickup point above the pad.</summary>
	[Property] public List<Vector3> Path { get; set; } = new();
	/// <summary>droneSellLocation's root on the pad: cargo is searched for in <see cref="PadExtents"/> around it.</summary>
	[Property] public Vector3 Pad { get; set; }
	[Property] public Vector3 PadExtents { get; set; } = new( 60, 60, 50 );
	/// <summary>Where the carried box hangs (the "grab" billboard), local to the drone.</summary>
	[Property] public Vector3 Grab { get; set; } = new( 0, 0, -54 * UnrealSpace.Scale );
	/// <summary>Carried-cargo visuals: the order box (box, deliveryBox2) and the sale box (dbox, drivebox2_full).</summary>
	[Property] public GameObject OrderVisual { get; set; }
	[Property] public GameObject SaleVisual { get; set; }
	/// <summary>light_alarm's object (toggled whole: VotvLightCuller owns the Light component's own Enabled).</summary>
	[Property] public GameObject AlarmLight { get; set; }
	[Property] public string BladesSound { get; set; } = "/Game/audio/newsounds/effects/newdroneLoop";
	[Property] public string DistantSound { get; set; } = "/Game/audio/newsounds/effects/newdroneLoop_distant";
	[Property] public string AlarmSound { get; set; } = "/Game/audio/effects/smokealarm";

	/// <summary>Cruise speed (inches/s, 40 m/s) and the slowest approach; it slows within <see cref="SlowRadius"/> of the pad.</summary>
	public const float Cruise = 1575, MinSpeed = 60, SlowRadius = 2400, LeaveAfter = 300, MaxCrateItems = 40;
	const string OrderBox = "orderBox";

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public Phase State { get; set; }
	/// <summary>Path distance (inches) to the pad and the estimated seconds until it gets there (or leaves the map).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Distance { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Eta { get; set; }
	/// <summary>drone.leaveAfter5min, toggled by the console's timer button.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool LeaveAfter5Min { get; set; } = true;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int Queued { get; set; }
	/// <summary>0 nothing, 1 an order box under it, 2 sold cargo under it.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int Cargo { get; set; }
	/// <summary>"serial|text": the latest status line, shown as a toast on every machine.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string Notice { get; set; }
#pragma warning restore CS0618

	public static VotvDrone Of( Scene scene ) => scene?.GetAllComponents<VotvDrone>().FirstOrDefault();

	public bool Flying => State is Phase.Inbound or Phase.Outbound;
	public string Status => State switch
	{
		Phase.Idle => "Drone docked",
		Phase.Inbound => $"Drone inbound: {Distance * .0254f:0} m, ~{Eta:0}s",
		Phase.Hovering => LeaveAfter5Min ? "Drone at the pad" : "Drone waiting at the pad",
		_ => $"Drone leaving: {Distance * .0254f:0} m out",
	};

	float[] cumulative;
	float length, along, leaveIn, yaw;
	readonly Queue<List<string>> orders = new();
	List<string> order;
	int notices;
	/// <summary>Host: what it lifted off the pad, paid when it reaches the map edge.</summary>
	Signals.SignalReceiver.SaleCargo cargo = new();
	/// <summary>drone.calledError: one "Cannot determine location" email per radio tower outage.</summary>
	bool calledError;

	// Every machine: sounds, lights, visuals.
	SoundHandle blades, distant;
	Phase shownPhase = (Phase)(-1);
	string shownNotice;
	TimeSince arrived;

	protected override void OnStart()
	{
		Measure();
		shownNotice = Notice;
		if ( Networking.IsHost ) Place( 0, 1 );
	}

	void Measure()
	{
		cumulative = new float[Path.Count];
		for ( var i = 1; i < Path.Count; i++ ) cumulative[i] = cumulative[i - 1] + Path[i].Distance( Path[i - 1] );
		length = Path.Count > 0 ? cumulative[^1] : 0;
	}

	Vector3 Sample( float s )
	{
		if ( Path.Count == 0 ) return WorldPosition;
		s = Math.Clamp( s, 0, length );
		var i = Array.BinarySearch( cumulative, s );
		if ( i >= 0 ) return Path[i];
		i = ~i;
		var span = cumulative[i] - cumulative[i - 1];
		return Vector3.Lerp( Path[i - 1], Path[i], span <= 0 ? 0 : (s - cumulative[i - 1]) / span );
	}

	static float SpeedAt( float toPad ) => MinSpeed + (Cruise - MinSpeed) * Math.Clamp( toPad / SlowRadius, 0, 1 );

	/// <summary>Seconds to cover <paramref name="toPad"/> inbound: cruise, then the linear slow-down near the pad.</summary>
	static float TimeToPad( float toPad )
	{
		var slow = MathF.Min( toPad, SlowRadius );
		var k = (Cruise - MinSpeed) / SlowRadius;
		return MathF.Max( 0, toPad - SlowRadius ) / Cruise + MathF.Log( SpeedAt( slow ) / MinSpeed ) / k;
	}

	// ---------------------------------------------------------------- host API

	/// <summary>Host: queues a store order (list_props ids) and sends the drone if it is docked.</summary>
	public void EnqueueOrder( IEnumerable<string> propIds )
	{
		if ( !Networking.IsHost ) return;
		var items = propIds?.Where( id => !string.IsNullOrWhiteSpace( id ) ).ToList();
		if ( items is not { Count: > 0 } ) return;
		orders.Enqueue( items );
		Queued = orders.Count;
		if ( State != Phase.Idle ) Tell( $"Order queued: the drone brings it on its next trip ({orders.Count} waiting)" );
		else TryLaunch();
	}

	Signals.SignalReceiver Sim => VotvReceiver.Of( Scene )?.Simulation;

	/// <summary>The drone can't fly while the radio tower is down (drone @13464): the order waits, one email per outage.</summary>
	bool TowerDown()
	{
		if ( Sim is not { RadioOnline: false } sim ) { calledError = false; return false; }
		if ( !calledError )
		{
			calledError = true;
			sim.Mail( Signals.MailSender.Dr_Bao, "Cannot determine location", "We cannot triangulate your location Dr.Kel, please check that all the systems are working properly: servers, consoles, radio tower\nThe drone will be sent out eventually when we determine your location." );
			Tell( "The drone cannot determine the base location: check the radio tower" );
		}
		return true;
	}

	bool TryLaunch()
	{
		if ( TowerDown() ) return false;
		Launch();
		return true;
	}

	/// <summary>Host: the console's call button (drone.triggerFly): send it out when docked, release it when hovering.</summary>
	public bool RequestCall()
	{
		if ( !Networking.IsHost ) return false;
		if ( State == Phase.Idle ) return TryLaunch();
		if ( State == Phase.Hovering && !TowerDown() ) { Depart(); return true; }
		return false;
	}

	public void ToggleLeave()
	{
		if ( Networking.IsHost ) LeaveAfter5Min = !LeaveAfter5Min;
	}

	void Tell( string text )
	{
		Notice = $"{++notices}|{text}";
		if ( Sim is { } sim ) sim.DroneMessage = text;
	}

	void Launch()
	{
		order = orders.Count > 0 ? orders.Dequeue() : null;
		Queued = orders.Count;
		Cargo = order != null ? 1 : 0;
		along = 0;
		State = Phase.Inbound;
		GameObject.Tags.Add( "votv-npc" );
		Place( 0, 1 );
		Transform.ClearInterpolation();
		Tell( order != null ? $"Drone dispatched with your order ({order.Count} items), ETA ~{TimeToPad( length ):0}s" : "Drone dispatched to the pad" );
	}

	void Arrive()
	{
		State = Phase.Hovering;
		leaveIn = LeaveAfter;
		VotvAudio.PlayNetworked( AlarmSound, WorldPosition + Vector3.Down * 30, 1f, .9f, 6000 );
		if ( order != null ) DropOrder( order );
		order = null;
		Cargo = 0;
		Tell( LeaveAfter5Min ? "The drone is at the pad. It leaves in 5 minutes, or call it from the console" : "The drone is at the pad. Call it from the console to send it off" );
	}

	/// <summary>compileOrder: the ordered items in unlocked orderBox crates (prop_container_orderbox_C is unlocked; VotvBreakable spills on smash too).</summary>
	void DropOrder( List<string> items )
	{
		var at = WorldTransform.PointToWorld( Grab );
		var crates = 0;
		foreach ( var chunk in items.Chunk( (int)MaxCrateItems ) )
		{
			var go = VotvPropCatalog.Build( OrderBox, new Transform( at + Vector3.Up * 30 * crates, Rotation.FromYaw( yaw ) ), awake: true );
			if ( go is null ) continue;
			var meta = go.GetComponent<VotvPropMeta>();
			meta.ContainerItems = chunk.GroupBy( id => id, StringComparer.OrdinalIgnoreCase ).Select( g => g.Count() > 1 ? $"{g.Key} x{g.Count()}" : g.Key ).ToList();
			meta.ContainerLocked = false;
			meta.Kind = VotvItemKind.Container;
			meta.DisplayName = "Delivery crate";
			meta.Weight = 15;
			go.AddComponent<VotvPropUse>();
			if ( go.GetComponent<Rigidbody>() is { } body )
			{
				body.MassOverride = 15;
				VotvPhysicsAudio.Attach( body );
			}
			if ( Networking.IsActive ) go.NetworkSpawn();
			crates++;
		}
		if ( crates > 0 ) VotvAudio.PlayNetworked( "throw", at );
	}

	/// <summary>Lifts what lies on the pad (droneSellLocation.sell's prop_box / itemBox), valued now, paid at the map edge.</summary>
	void Depart()
	{
		var sync = VotvWorldSync.Find( Scene );
		var box = BBox.FromPositionAndSize( Pad + Vector3.Up * 20, PadExtents * 2 );
		var taken = new HashSet<GameObject>();
		foreach ( var hit in Scene.FindInPhysics( box ) )
		{
			var go = hit.GetComponentInParent<VotvComputer>()?.GameObject ?? hit.GetComponentInParent<Rigidbody>()?.GameObject;
			if ( !go.IsValid() || !go.Active || !taken.Add( go ) || go.IsDescendant( GameObject ) || GameObject.IsDescendant( go ) ) continue;
			if ( !Take( go ) ) continue;
			if ( sync is not null ) sync.SetHidden( go.Id, true ); else go.Destroy();
		}
		Cargo = cargo.Empty ? 0 : 2;
		State = Phase.Outbound;
		Tell( !cargo.Empty ? "Drone picked up the cargo from the pad" : "The drone is leaving" );
	}

	/// <summary>
	/// Takes pad cargo the drone buys (droneSellLocation.sell / lib.sellObject):
	/// - Drive box ("box"): must be closed (!Opened) and at rest (|v|+|ω| <= 10 cm/s); an open drive box is refused with buttonlong8.
	/// - Item box ("itemBox" / prop_container_itemBox): always accepted, contents sold via lib.sellObject.
	/// - Loose drives, ZIP discs, log tapes, and valued props (list_store half-price * condition multiplier, else list_props.Price).
	/// </summary>
	bool Take( GameObject go )
	{
		if ( go.GetComponent<VotvComputer>() is { Station: "Drive" } drive )
		{
			if ( drive.Carrier.IsValid() || drive.Dock.IsValid() ) return false;
			if ( drive.Media.Content is { } rec ) cargo.Drives.Add( rec );
			else cargo.Props.Add( ("Blank drive", 1) );
			drive.Media.Content = null;
			return true;
		}
		if ( VotvReceiver.ReadFloppy( go ) is { } floppy )
		{
			if ( floppy.Zip ) cargo.Zips.Add( floppy.Blocks );
			else cargo.OtherFloppies++;
			return true;
		}
		if ( go.GetComponent<VotvPropMeta>() is not { } meta || go.GetComponent<PlayerController>() is not null
			|| string.Equals( meta.PropId, OrderBox, StringComparison.OrdinalIgnoreCase ) ) return false;
		// E1: prop_box (drive box) must be closed and at rest; open drive box is refused with buttonlong8.
		if ( string.Equals( meta.PropId, "box", StringComparison.OrdinalIgnoreCase ) )
		{
			if ( meta.Opened )
			{
				VotvAudio.PlayNetworked( "/Game/audio/effects/buttonlong8", go.WorldPosition, .8f, 1, 800 );
				Tell( "Cannot pick up open drive box: close the lid first" );
				return false;
			}
			if ( go.GetComponent<Rigidbody>() is { } rb && (rb.Velocity.Length + rb.AngularVelocity.Length) > 10f ) return false;
		}
		// prop_container_itemBox: freeze physics for pickup.
		var isItemBox = meta.ActorClass?.Contains( "itemBox", StringComparison.OrdinalIgnoreCase ) == true
			|| string.Equals( meta.PropId, "itemBox", StringComparison.OrdinalIgnoreCase );
		if ( isItemBox && go.GetComponent<Rigidbody>() is { } boxRb ) boxRb.MotionEnabled = false;
		if ( meta.Kind == VotvItemKind.LogTape )
		{
			// Tape A is the big reel (reel_1), B the small one (reel_0); the fill (0..100 %) rides on UsesLeft.
			var fill = Math.Clamp( meta.UsesLeft, 0, 100 );
			if ( string.Equals( meta.PropId, "reel_1", StringComparison.OrdinalIgnoreCase ) ) cargo.ReelBig = Math.Max( cargo.ReelBig, fill );
			else if ( string.Equals( meta.PropId, "reel_0", StringComparison.OrdinalIgnoreCase ) ) cargo.ReelSmall = Math.Max( cargo.ReelSmall, fill );
			else return false;
			return true;
		}
		var value = Resale( meta.PropId, meta );
		foreach ( var entry in meta.ContainerItems ?? new() )
		{
			var (id, n) = VotvCatalog.ParseItem( entry );
			value += Resale( id ) * n;
		}
		if ( value <= 0 ) return false;
		cargo.Props.Add( (meta.DisplayName ?? meta.PropId ?? go.Name, value) );
		return true;
	}

	/// <summary>E2 lib.sellObject: store items pay round(trunc(price/2) * conditionMultiplier); non-store items pay list_props.Price.</summary>
	static int Resale( string id, VotvPropMeta meta = null )
	{
		if ( string.IsNullOrEmpty( id ) ) return 0;
		if ( id.StartsWith( "garbBag", StringComparison.OrdinalIgnoreCase ) && !id.EndsWith( "_r", StringComparison.OrdinalIgnoreCase ) ) return 2;
		float mult = 1f;
		if ( meta != null )
		{
			if ( meta.Kind == VotvItemKind.GasCan || id.Contains( "gascan", StringComparison.OrdinalIgnoreCase ) )
			{
				var fuel = meta.UsesLeft > 0 ? Math.Clamp( meta.UsesLeft, 0, 100 ) : (meta.Opened ? 0 : 100);
				mult = .1f + .9f * (fuel / 100f);
			}
			else if ( id.Contains( "atvbat", StringComparison.OrdinalIgnoreCase ) || id.Contains( "battery", StringComparison.OrdinalIgnoreCase ) )
			{
				var bat = meta.UsesLeft > 0 ? Math.Clamp( meta.UsesLeft, 0, 100 ) : (meta.Opened ? 0 : 100);
				mult = .5f + .5f * (bat / 100f);
			}
		}
		if ( VotvPropCatalog.Store?.Items.Values.FirstOrDefault( i => string.Equals( i.PropId, id, StringComparison.OrdinalIgnoreCase ) ) is { } item )
			return Math.Max( 1, (int)MathF.Round( (item.Price / 2) * mult ) );
		if ( VotvPropCatalog.Catalog?.Props.GetValueOrDefault( id ) is { Price: > 0 } prop )
			return Math.Max( 1, (int)MathF.Round( prop.Price * mult ) );
		return 0;
	}

	/// <summary>
	/// Back past the spline start: the sale is paid and graded against the daily task (SignalReceiver.Sell: "Daily task
	/// progress", Auto's "Package recieved"), then the next order goes out. shortcut: the 4–10 s scientist response email
	/// (list_charactersSignalResponse) is left out.
	/// </summary>
	void Finish()
	{
		if ( !cargo.Empty && Sim is { } sim ) Tell( $"Drone delivered the cargo: +{sim.Sell( cargo )} credits!" );
		cargo = new();
		Cargo = 0;
		GameObject.Tags.Remove( "votv-npc" );
		State = Phase.Idle;
		if ( orders.Count > 0 ) TryLaunch();
	}

	// ---------------------------------------------------------------- simulation

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || length <= 0 ) return;
		var dt = Time.Delta;
		switch ( State )
		{
			// Held orders go out once the radio tower is back.
			case Phase.Idle when orders.Count > 0 && Sim is { RadioOnline: true }:
				TryLaunch();
				break;
			case Phase.Inbound:
				along = MathF.Min( length, along + SpeedAt( length - along ) * dt );
				Place( along, 1 );
				if ( along >= length ) Arrive();
				break;
			case Phase.Outbound:
				along = MathF.Max( 0, along - SpeedAt( length - along ) * dt );
				Place( along, -1 );
				if ( along <= 0 ) Finish();
				break;
			case Phase.Hovering:
				// A slow bob over the pad while it waits.
				WorldPosition = Path[^1] + Vector3.Up * MathF.Sin( Time.Now * 1.5f ) * 2;
				WorldRotation = Rotation.Slerp( WorldRotation, Rotation.FromYaw( yaw ), dt * 3 );
				if ( LeaveAfter5Min && (leaveIn -= dt) <= 0 && Sim is not { RadioOnline: false } ) Depart();
				break;
		}
		Distance = length - along;
		Eta = State == Phase.Inbound ? TimeToPad( Distance ) : State == Phase.Outbound ? along / Cruise : 0;
	}

	/// <summary>Puts the drone at path distance <paramref name="s"/>, nose along the travel direction, banked into turns.</summary>
	void Place( float s, int direction )
	{
		var at = Sample( s );
		var ahead = Sample( s + direction * 200 ) - at;
		var flat = ahead.WithZ( 0 );
		var turn = 0f;
		if ( flat.Length > 20 )
		{
			var target = MathF.Atan2( flat.y, flat.x ).RadianToDegree();
			turn = (target - yaw + 540) % 360 - 180;
			yaw += turn * MathF.Min( 1, Time.Delta * 2 );
		}
		var speed = SpeedAt( length - s ) / Cruise;
		var pose = Rotation.From( 12 * speed, yaw, Math.Clamp( turn * .5f, -20, 20 ) );
		WorldPosition = at;
		WorldRotation = Rotation.Slerp( WorldRotation, pose, MathF.Min( 1, Time.Delta * 4 ) );
	}

	// ---------------------------------------------------------------- every machine

	protected override void OnUpdate()
	{
		if ( shownPhase != State )
		{
			var visible = State != Phase.Idle;
			foreach ( var r in Components.GetAll<ModelRenderer>( FindMode.EverythingInSelfAndDescendants ) ) r.Enabled = visible;
			foreach ( var c in Components.GetAll<Collider>( FindMode.EverythingInSelfAndDescendants ) ) c.Enabled = visible;
			if ( State == Phase.Hovering ) arrived = 0;
			shownPhase = State;
		}
		if ( OrderVisual.IsValid() ) OrderVisual.Enabled = State != Phase.Idle && Cargo == 1;
		if ( SaleVisual.IsValid() ) SaleVisual.Enabled = State != Phase.Idle && Cargo == 2;
		// light_alarm blinks while the alarm sounds on arrival (soundAlarm / timerAlarm).
		if ( AlarmLight.IsValid() ) AlarmLight.Enabled = State == Phase.Hovering && arrived < 6 && (int)(arrived * 4) % 2 == 0;

		if ( Notice != shownNotice )
		{
			shownNotice = Notice;
			var text = Notice?[(Notice.IndexOf( '|' ) + 1)..];
			if ( !string.IsNullOrEmpty( text ) ) VotvShared.ShowToast( text );
		}
		Audio();
	}

	/// <summary>blades (att_far) and blades_distant (att_sfar) loop while it is out; pitch follows speed like @pitch.</summary>
	void Audio()
	{
		if ( State == Phase.Idle )
		{
			blades?.Stop(); distant?.Stop();
			blades = distant = null;
			return;
		}
		blades ??= VotvAudio.Loop( BladesSound, WorldPosition, .75f, 4000 );
		distant ??= VotvAudio.Loop( DistantSound, WorldPosition, .5f, 30000 );
		var pitch = (State == Phase.Hovering ? .75f : MathF.Min( 1, .75f + .25f * SpeedAt( Distance ) / Cruise )) / 1.2f * 1.5f;
		foreach ( var h in new[] { blades, distant } )
		{
			if ( h is null ) continue;
			h.Position = WorldPosition;
			h.Pitch = pitch;
		}
	}

	protected override void OnDestroy()
	{
		blades?.Stop();
		distant?.Stop();
	}
}
