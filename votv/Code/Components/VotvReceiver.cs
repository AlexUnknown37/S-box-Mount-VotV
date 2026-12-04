using System;
using System.Collections.Generic;
using Votv.Signals;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvReceiver : Sandbox.Internal.IFixedUpdateSubscriber { }
#endif

/// <summary>
/// Host-owned signal simulation for the whole base. Clients only see JSON snapshots ([Sync] strings) and send
/// commands through <see cref="VotvComputer.SendCommand"/>.
/// </summary>
public sealed partial class VotvReceiver : Component
{
#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool LightingOn { get; set; } = true;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string StateText { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string ListsText { get; set; }
	/// <summary>Physical world controls (<see cref="WorldControls"/>) as JSON.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string ControlsText { get; set; }
#pragma warning restore CS0618

	public static readonly DeskState EmptyDesk = new()
	{
		Power = new[] { true, true, true, true, true }, Vertices = new float[6], Center = new float[3], Returns = Array.Empty<float>(),
		DishCalibration = new float[24], DishMoving = new bool[24], Filters = new[] { true, true, true, true }, PingStatus = "Connecting...",
	};
	public static readonly DeskLists EmptyLists = new();
	public static readonly WorldControls EmptyControls = new()
	{
		Modules = new int[SignalReceiver.DeskSlots + SignalReceiver.RadarSlots], Panels = new bool[4], Transformers = new[] { 100f, 100f, 100f },
	};

	/// <summary>The scene's receiver (one per map), or null.</summary>
	internal static VotvReceiver Of( Scene scene ) => scene?.GetAllComponents<VotvReceiver>().FirstOrDefault();
	/// <summary>Changes whenever a new state snapshot arrives; used as a rebuild key for live lists.</summary>
	public static string StateKey( DeskState s ) => s.GetHashCode().ToString();

	bool appliedLights = true;
	internal SignalReceiver Simulation { get; private set; }
	/// <summary>The five breakers (calc, download, coords, playback, lights); the light state alone when there is no simulation.</summary>
	internal bool[] Breakers => Simulation?.ExportBreakerStates() ?? new[] { LightingOn, LightingOn, LightingOn, LightingOn, LightingOn };
	float nextDisplay;
	int sentLists = -1;
	VotvDish[] dishes;
	VotvComputer[] computers;
	readonly Dictionary<VotvComputer, Terminal> terminals = new();
	// Host-owned world controls: unbolted desk panels (and the props they dropped), down server racks and their repairs.
	readonly bool[] panels = new bool[4];
	readonly GameObject[] droppedPanels = new GameObject[4];
	readonly HashSet<string> downServers = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, int> repairs = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, Dish> rackDishes = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, string> dishRacks = new( StringComparer.OrdinalIgnoreCase );
	VotvServerRack[] racks;
	float nextFault = 1200, totalElapsed;

	string parsedState, parsedLists;
	DeskState desk;
	DeskLists lists;
	/// <summary>Latest host state, parsed on demand on every machine (the host parses its own JSON too).</summary>
	internal DeskState Desk
	{
		get
		{
			if ( StateText != parsedState ) { parsedState = StateText; desk = Parse<DeskState>( StateText ); }
			return desk;
		}
	}
	string parsedControls;
	WorldControls controls;
	internal WorldControls Controls
	{
		get
		{
			if ( ControlsText != parsedControls ) { parsedControls = ControlsText; controls = Parse<WorldControls>( ControlsText ); }
			return controls ?? EmptyControls;
		}
	}
	internal DeskLists Lists
	{
		get
		{
			if ( ListsText != parsedLists ) { parsedLists = ListsText; lists = Parse<DeskLists>( ListsText ); }
			return lists;
		}
	}

	static T Parse<T>( string json ) where T : class
	{
		if ( string.IsNullOrEmpty( json ) ) return null;
		try { return Json.Deserialize<T>( json ); }
		catch ( Exception ) { return null; } // a malformed snapshot just keeps the screen blank until the next one
	}

	/// <summary>Unreal metres (X north, Y east) of an s&box world position.</summary>
	static (float X, float Y) Metres( Vector3 p ) => (p.x * .0254f, -p.y * .0254f);

	internal void Interact( VotvComputer station, PlayerController player, string command )
	{
		if ( computers == null || Simulation == null ) return;
		if ( station.Station == "Terminal" )
		{
			if ( terminals.TryGetValue( station, out var terminal ) ) Simulation.Enter( terminal, command );
			return;
		}
		// Drives go in and out by hand, powered or not (module swaps need the desk breakers off). The recording lives on
		// the drive's own VotvComputer.Media, so it survives every carry, slot and eject. A drive goes in by touching the
		// port (VotvDriveSlot) or from the hand (VotvWorldSync.InsertHeldDrive); use on it or on its slot pulls it out.
		if ( command is "take" or "eject" )
		{
			if ( command == "take" && station.Station == "Drive" && station.Dock.IsValid() ) Eject( station.Dock );
			else if ( command == "eject" && station.Station is "Processing" or "Playback" or "Drone" && station.Inserted.IsValid() ) Eject( station );
			return;
		}
		if ( !Simulation.Powered( station.Station ) ) { station.Notify( "No power: check the breakers" ); return; }
		if ( station.Station == "Download" )
		{
			var verb = command.Trim().Split( ' ', 2 )[0].ToLowerInvariant();
			if ( verb == "cap" ) { station.CapOpen = !station.CapOpen; return; }
			if ( verb == "discard" && !station.CapOpen ) return;
			if ( verb is "frequency" or "polarity" ) return;
		}
		Simulation.Command( station.Station, command, station.Inserted?.Media );
		RouteNotices();
		// Interactive scanner/radar moves publish promptly (~25 Hz) instead of waiting for the 4 Hz idle ticker.
		if ( station.Station is "Coordinates" or "Radar" ) nextDisplay = MathF.Min( nextDisplay, .04f );
	}

	static string DriveLabel( SignalReceiver.Drive drive ) => drive.Content == null ? "blank" : $"{drive.Content.Data.Name} Lv{drive.Content.Level}";

	/// <summary>
	/// Host: driveSlot putDriveIn (@271..797): the drive is frozen in the port (setPropProps frozen), whoever grabbed it lets
	/// go (dropGrabObject; a client's grab ends as the host takes the body back), and a processing slot starts on it.
	/// </summary>
	internal void Insert( VotvComputer station, VotvComputer drive )
	{
		if ( !Networking.IsHost || computers == null || !station.IsValid() || !drive.IsValid() || station.Inserted.IsValid() || drive.Dock.IsValid() ) return;
		if ( drive.GameObject.Network.Active && drive.IsProxy ) drive.GameObject.Network.DropOwnership();
		if ( drive.GetComponent<Rigidbody>() is { } body ) body.MotionEnabled = false;
		station.Inserted = drive;
		(drive.Dock, drive.Docked) = (station, true);
		if ( !computers.Contains( drive ) ) computers = computers.Append( drive ).ToArray();
		var slot = Scene.GetAllComponents<VotvDriveSlot>().FirstOrDefault( s => s.Station == station );
		// shortcut: aligned to the drivePort box; check in game that the cooked drive mesh faces the slot this way.
		drive.WorldTransform = slot.IsValid() ? slot.WorldTransform.WithScale( drive.WorldScale ) : new Transform( station.WorldPosition + Vector3.Up * 6, drive.WorldRotation, drive.WorldScale );
		drive.Transform.ClearInterpolation();
		if ( station.Station == "Processing" ) Simulation.AutoProcess( drive.Media );
		station.Notify( $"Drive inserted ({DriveLabel( drive.Media )})" + station.Station switch
		{
			"Playback" => drive.Media.Content == null ? ": press Import/Export to copy the selected signal onto it" : ": press Import/Export to import it",
			"Processing" => drive.Media.Content == null ? ": it is blank" : ": press Start to process it",
			_ => ": open the door and call the drone to sell it"
		} );
	}

	/// <summary>
	/// Host: prop_drive driveAction (@220..315) and driveSlot drivePulledOut (@929): the drive comes 8 cm up out of the port
	/// with its physics back on, a loose prop again; the slot won't take it back until it has left the port.
	/// </summary>
	internal void Eject( VotvComputer station )
	{
		var drive = station.Inserted;
		station.Inserted = null;
		if ( station.Station == "Processing" ) Simulation.ProcessingDrive = null;
		if ( !drive.IsValid() ) return;
		(drive.Dock, drive.Docked) = (null, false);
		drive.WorldPosition += drive.WorldRotation.Up * 8 * UnrealSpace.Scale;
		drive.Transform.ClearInterpolation();
		if ( drive.GetComponent<Rigidbody>() is { } body ) (body.MotionEnabled, body.Sleeping) = (true, false);
		if ( Scene.GetAllComponents<VotvDriveSlot>().FirstOrDefault( s => s.Station == station ) is { } slot ) slot.Detached = drive;
		drive.Notify( $"Ejected drive ({DriveLabel( drive.Media )})" );
	}

	/// <summary>Shows the simulation's status lines on the stations they belong to.</summary>
	void RouteNotices()
	{
		foreach ( var (name, text) in Simulation.TakeNotices() )
			foreach ( var screen in computers.Where( c => c.IsValid() && c.Station == name ) ) screen.Notify( text );
	}

	/// <summary>
	/// Physical world controls (back panels, module slots, transformer and server buttons) ask the host through here:
	/// "panel i", "plug slot id", "unplug slot", "shock slot", "transformer i", "server name", and the tower panels'
	/// "tower.fuse cr1" / "tower.repair radio" (<see cref="VotvShared.ReceiverCommand"/>).
	/// </summary>
	[Rpc.Host]
	public void WorldCommand( string command )
	{
#if VOTV_TRUSTED
		// No RPC source rewriter in the standalone DLL: route through Rpc like VotvComputer.SendCommand does.
		var method = Game.TypeLibrary.GetType<VotvReceiver>()?.GetMethod( nameof( WorldCommand ) );
		if ( method == null ) { if ( Networking.IsHost ) HostWorld( command ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( WorldCommand ), TypeName = typeof( VotvReceiver ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostWorld( command )
		};
		__rpc_Wrapper( in wrapped, command );
#else
		HostWorld( command );
#endif
	}

	void HostWorld( string command )
	{
		if ( !Networking.IsHost || Simulation == null || command == null || command.Length > 60 ) return;
		var args = command.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		if ( args.Length == 0 || VotvRpcGuard.Caller( Scene ) is not { } player || !player.IsValid() ) return;
		int Arg( int i ) => i < args.Length && int.TryParse( args[i], out var n ) ? n : -1;
		bool Near( Component c ) => c.IsValid() && player.WorldPosition.Distance( c.WorldPosition ) < 200;
		switch ( args[0] )
		{
			case "panel":
			{
				var panel = Scene.GetAllComponents<VotvBackPanel>().FirstOrDefault( p => p.Index == Arg( 1 ) );
				if ( !Near( panel ) || !panel.Removable ) return;
				var open = panels[panel.Index] = !panels[panel.Index];
				if ( open ) droppedPanels[panel.Index] = panel.Drop( player );
				else if ( droppedPanels[panel.Index].IsValid() ) droppedPanels[panel.Index].Destroy();
				break;
			}
			case "plug" or "unplug" or "shock":
			{
				var slot = Scene.GetAllComponents<VotvModuleSlot>().FirstOrDefault( s => s.Index == Arg( 1 ) );
				if ( !Near( slot ) || VotvModuleSlot.PanelOf( slot.Index ) is var cover && cover >= 0 && !panels[cover] ) return;
				// The client already consumed the module it plugs; a refused plug drops it back instead of losing it.
				var refund = args[0] == "plug" && Arg( 2 ) is > 0 and <= 33;
				if ( Simulation.ColdSwapLocked ) { Simulation.Short(); if ( refund ) slot.Drop( Arg( 2 ), player ); break; }
				if ( args[0] == "plug" ) { if ( !Simulation.Plug( slot.Index, Arg( 2 ) ) && refund ) slot.Drop( Arg( 2 ), player ); }
				else if ( args[0] == "unplug" && Simulation.Unplug( slot.Index ) is var id && id > 0 ) slot.Drop( id, player );
				break;
			}
			case "transformer":
			{
				var transformer = Scene.GetAllComponents<VotvTransformer>().FirstOrDefault( t => t.Index == Arg( 1 ) );
				if ( Near( transformer ) ) Simulation.ResetTransformer( transformer.Index );
				break;
			}
			case "tower.fuse" or "tower.repair" or "tower.pull" when args.Length > 1:
			{
				// Only from beside that tower's panel; a swapped burnt fuse comes back as fuse_0 (Broken fuse).
				if ( !Near( Scene.GetAllComponents<VotvTowerPanel>().FirstOrDefault( t => t.TowerId.Equals( args[1], StringComparison.OrdinalIgnoreCase ) ) ) ) return;
				var burnt = Simulation.FindTower( args[1] )?.Fuses.Count( f => f == 2 ) ?? 0;
				if ( Simulation.TowerCommand( command ) && args[0] != "tower.repair" && Simulation.FindTower( args[1] ).Fuses.Count( f => f == 2 ) < burnt )
					VotvPropCatalog.Spawn( "fuse_0", player.WorldPosition + Vector3.Up * 50 + player.WorldRotation.Forward * 20, player.WorldRotation, Vector3.Zero );
				break;
			}
			case "server" when args.Length > 1:
			{
				var rack = racks?.FirstOrDefault( r => r.IsValid() && r.Name == args[1] );
				if ( !Near( rack ) || !downServers.Contains( rack.Name ) ) return;
				// A few repair passes bring a rack back (VotV: serverBox.fix after the toolboxFix repair).
				repairs[rack.Name] = repairs.GetValueOrDefault( rack.Name ) + 1;
				if ( repairs[rack.Name] >= VotvServerRack.RepairSteps )
				{
					downServers.Remove( rack.Name );
					repairs.Remove( rack.Name );
					if ( rackDishes.TryGetValue( rack.Name, out var dish ) ) dish.Broken = false;
				}
				break;
			}
			default: return;
		}
		nextDisplay = 0;
	}

	/// <summary>Host: a robot's repair (no player-reach check). True if the rack was down.</summary>
	internal bool RobotRepair( string name )
	{
		if ( !Networking.IsHost || name is null || !downServers.Remove( name ) ) return false;
		repairs.Remove( name );
		if ( rackDishes.TryGetValue( name, out var dish ) ) dish.Broken = false;
		nextDisplay = 0;
		return true;
	}

	// ---------------------------------------------------------------- credits and the laptop store

	/// <summary>Host: adds (or, negative, removes) credits.</summary>
	public void AddPoints( int delta )
	{
		if ( !Networking.IsHost || Simulation == null ) return;
		Simulation.AddPoints( delta );
		nextDisplay = 0;
	}

	internal void MarkDirty() => nextDisplay = 0;

	internal void HostBreakDishByName( string callsign )
	{
		if ( !Networking.IsHost || Simulation == null ) return;
		var dish = Simulation.Dishes.FirstOrDefault( d => d.Name.Equals( callsign, StringComparison.OrdinalIgnoreCase ) );
		if ( dish != null ) { dish.Broken = true; nextDisplay = 0; }
	}

	internal void HostStoryMail( string subject, string body )
	{
		if ( !Networking.IsHost || Simulation == null ) return;
		Simulation.SendStoryMail( subject, body );
		nextDisplay = 0;
	}

	internal void HostInjectStorySignal( string keyword )
	{
		if ( !Networking.IsHost || Simulation == null ) return;
		Simulation.InjectStorySignal( keyword );
		nextDisplay = 0;
	}

	/// <summary>Host: spends credits if the balance covers them.</summary>
	public bool TrySpendPoints( int cost )
	{
		if ( !Networking.IsHost || Simulation == null || !Simulation.TrySpendPoints( cost ) ) return false;
		nextDisplay = 0;
		return true;
	}

	/// <summary>
	/// The laptop's Order button (ui_laptop: points >= storePrice → addPoints(-storePrice), makeAnOrder → drone.sendShop):
	/// <paramref name="itemsCsv"/> is list_store row ids, one per cart entry; the host re-prices them and sends the drone.
	/// </summary>
	[Rpc.Host]
	public void OrderStoreItems( string itemsCsv, int totalCost )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvReceiver>()?.GetMethod( nameof( OrderStoreItems ) );
		if ( method == null ) { if ( Networking.IsHost ) HostOrder( itemsCsv, totalCost ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( OrderStoreItems ), TypeName = typeof( VotvReceiver ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostOrder( itemsCsv, totalCost )
		};
		__rpc_Wrapper( in wrapped, itemsCsv, totalCost );
#else
		HostOrder( itemsCsv, totalCost );
#endif
	}

	void HostOrder( string itemsCsv, int totalCost )
	{
		if ( !Networking.IsHost || Simulation == null || itemsCsv is null || itemsCsv.Length > 4000 ) return;
		var pc = Scene.GetAllComponents<VotvComputer>().Where( c => c.Station == "PC" ).MinBy( c => VotvRpcGuard.Caller( Scene )?.WorldPosition.Distance( c.WorldPosition ) ?? float.MaxValue );
		if ( pc == null || !VotvRpcGuard.CallerNear( Scene, pc.WorldPosition, 300 ) || VotvPropCatalog.Store is not { } store ) return;
		void Deny( string text ) { pc.Notify( text ); VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_deny", pc.WorldPosition, .6f ); }
		var items = new List<VotvStore.Item>();
		foreach ( var id in itemsCsv.Split( ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries ) )
		{
			if ( !store.Items.TryGetValue( id, out var item ) ) { Deny( $"Unknown store item '{id}'" ); return; }
			items.Add( item );
		}
		var price = items.Sum( i => i.Price );
		if ( items.Count == 0 || items.Sum( i => i.Size ) > VotvStore.MaxCart ) { Deny( $"The cart must hold 1–{VotvStore.MaxCart} items" ); return; }
		// The client's total is only a check that both sides priced the same cart.
		if ( price != totalCost ) { Deny( "Store prices changed: check the cart and order again" ); return; }
		if ( VotvDrone.Of( Scene ) is not { } drone ) { Deny( "No delivery drone on this map" ); return; }
		if ( !TrySpendPoints( price ) ) { Deny( $"Not enough credits: the order costs {price}, you have {Simulation.Points}" ); return; }
		pc.Notify( $"Order placed: {items.Count} item(s), -{price} credits. The drone is on its way" );
		VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_success", pc.WorldPosition, .6f );
		drone.EnqueueOrder( items.Select( i => i.PropId ) );
	}

	// ---------------------------------------------------------------- day rollover, hourly supply drone, floppies

	/// <summary>func_newHour: the daily supply drone leaves at 06:00 (dailyDelivery resets at the rollover).</summary>
	[Property] public bool DailySupplyDrone { get; set; } = true;

	Action<string> commandHook;
	Func<(int, int, int, int)> healthHook;
	Func<int, bool> moduleHook;
	Action<int> dayHook;
	Action<int, int> hourHook;
	int heardMail, lastContactCount = -1;

	/// <summary>Host: lightning hit on a dish (spec §3.5: calibration = rand(0, 0.1) + break its server).</summary>
	internal void StrikeDish( string actor )
	{
		if ( !Networking.IsHost || Simulation?.FindDish( actor ?? "" ) is not { } dish ) return;
		dish.Calibration = Random.Shared.NextSingle() * .1f;
		dish.Broken = true;
		if ( dishRacks.TryGetValue( dish.Name, out var rackName ) ) downServers.Add( rackName );
		if ( Simulation.HasModule( 1 ) )
			foreach ( var t in terminals.Values ) t.Write( $"<r>Satellite \"{dish.Upper}\" struck by lightning!</>" );
		nextDisplay = 0;
	}

	/// <summary>Host: lightning hit on a generator building or wind turbine (spec §3.5: breaks transformer).</summary>
	internal void StrikeTransformer( int index )
	{
		if ( !Networking.IsHost || Simulation == null ) return;
		Simulation.BreakTransformer( index );
		nextDisplay = 0;
	}

	[ConCmd( "votv_pace" )]
	public static void PaceCommand( float mult = 1f )
	{
		if ( !Networking.IsHost || Of( Game.ActiveScene )?.Simulation is not { } sim ) return;
		mult = Math.Clamp( mult, .25f, 50f );
		sim.DownloadPace = sim.ProcessPace = mult;
		VotvShared.ShowToast( $"Download & processing pace set to {mult:0.##}x" );
	}

	[ConCmd( "votv_funny" )]
	public static void FunnyCommand()
	{
		if ( !Networking.IsHost || Of( Game.ActiveScene )?.Simulation is not { } sim ) return;
		sim.FunnyMode = !sim.FunnyMode;
		VotvShared.ShowToast( $"Funny setting: {(sim.FunnyMode ? "ON" : "OFF")}" );
	}

	void OnNewDay( int day )
	{
		if ( Simulation == null ) return;
		Simulation.NewDay( day );
		nextDisplay = 0;
		// daynightCycle's new-day continuation (push 8340, run each day): 'sandbox' from day 30 (8551) and 'alphaFinish' on the
		// last list_events row's day (8959; the catalog sorts rows by time, whose last is the table's last, call0).
		// shortcut: the story-mode gate on 'sandbox' (gamemode 0) is not checked; this mount is story only.
		if ( day >= 30 ) VotvAdvancements.Record( Scene, "sandbox" );
		if ( VotvPropCatalog.Catalog?.StoryEvents.LastOrDefault() is { } last && last.Day == day ) VotvAdvancements.Record( Scene, "alphaFinish" );
	}

	/// <summary>Make Default Order: reels, tape case and lid, a drive, a ZIP disc, an MRE, and a drive box when none lies loose.</summary>
	void OnHourChanged( int day, int hour )
	{
		if ( Simulation == null || hour < 6 || Simulation.DailyDelivered || !DailySupplyDrone || VotvDrone.Of( Scene ) is not { } drone ) return;
		Simulation.DailyDelivered = true;
		var items = new List<string> { "reelcase_0", "reel_0", "reel_1", "reelcase_1", "drive", "floppy_4", "mre" };
		if ( !Scene.GetAllComponents<VotvPropMeta>().Any( m => string.Equals( m.PropId, "box", StringComparison.OrdinalIgnoreCase ) && m.GetComponent<Rigidbody>() is { MotionEnabled: true } ) )
			items.Add( "box" );
		drone.EnqueueOrder( items );
	}

	static readonly string[] FloppyTiers = { "red", "green", "yellow", "data", "zip", "blue", "orange" };

	/// <summary>A floppy prop's data (VotvFloppy) as the simulation's <see cref="Floppy"/>, or null.</summary>
	internal static Floppy ReadFloppy( GameObject go ) => go?.GetComponentInParent<VotvFloppy>() is { } f
		? new Floppy { Type = Math.Max( 0, Array.IndexOf( FloppyTiers, (f.Tier ?? "").ToLowerInvariant() ) ), Blocks = f.Entries.Select( VotvFloppy.Block ).ToList(), ReadWrites = f.Remaining }
		: null;

	/// <summary>Host: spawns floppy_{type} carrying <paramref name="floppy"/>'s blocks and read-writes.</summary>
	internal static GameObject SpawnFloppy( Floppy floppy, Vector3 at, Rotation rotation, Vector3 velocity )
	{
		var go = VotvPropCatalog.Spawn( $"floppy_{floppy.Type}", at, rotation, velocity );
		if ( !go.IsValid() ) return null;
		var disc = go.GetComponent<VotvFloppy>() ?? go.AddComponent<VotvFloppy>();
		disc.Tier = FloppyTiers[Math.Clamp( floppy.Type, 0, FloppyTiers.Length - 1 )];
		disc.UsesLeft = VotvFloppy.Capacity( disc.Tier );
		foreach ( var block in floppy.Blocks )
		{
			// "$t\r\nServer data: ...\r\n/n {name}\r\n/d {hashcode}"
			int n = block.IndexOf( "\r\n/n ", StringComparison.Ordinal ), d = block.IndexOf( "\r\n/d ", StringComparison.Ordinal );
			if ( n >= 0 && d > n ) disc.Write( block[(n + 5)..d], block[(d + 5)..] );
		}
		disc.UsesLeft = Math.Max( 0, floppy.ReadWrites );
		return go;
	}

	/// <summary>
	/// Host: a floppy prop put in a dish's server box (serverBox.pocessFloppy). Null when accepted (the prop is consumed),
	/// else the hint to show ("This disc is not compatible with the server", "Floppy disc slot is busy").
	/// </summary>
	internal string HostInsertFloppy( string dish, GameObject prop )
	{
		if ( !Networking.IsHost || Simulation?.FindDish( dish ?? "" ) is not { } target || ReadFloppy( prop ) is not { } floppy ) return "Server not found";
		var hint = Simulation.InsertFloppy( target, floppy );
		if ( hint == null ) prop.Destroy();
		return hint;
	}

	/// <summary>sv.eject: the disc pops out at the dish's console.</summary>
	void SpawnEjected()
	{
		foreach ( var (dish, floppy) in Simulation.TakeEjected() )
		{
			var screen = terminals.FirstOrDefault( t => t.Value.Dish == dish ).Key;
			var at = screen.IsValid() ? screen.WorldPosition : Vector3.Zero;
			SpawnFloppy( floppy, at + Vector3.Up * 10, Rotation.Identity, Vector3.Up * 40 );
		}
	}

	protected override void OnStart()
	{
		// Every machine runs its own ambience; a local child keeps it out of the network snapshot.
		new GameObject( GameObject, true, "VotV audio" ) { NetworkMode = NetworkMode.Never }.AddComponent<VotvAudio>();
		// Tower panels on every machine read live health from the snapshot and send their commands to the host.
		VotvShared.ReceiverCommand = commandHook = WorldCommand;
		VotvShared.TowerHealth = healthHook = () => Desk?.TowerHealth is { Length: 4 } h ? (h[0], h[1], h[2], h[3]) : (4, 4, 4, 3);
		VotvShared.HasModule = moduleHook = id => Simulation?.HasModule( id ) ?? Controls.Modules?.Contains( id ) == true;
		if ( !Networking.IsHost ) return;
		if ( Sandbox.Mounting.Directory.Get( "votv" ) is VotvMount mount && mount.Pak != null )
			Simulation = new( SignalCatalog.Read( mount.Pak ), new Random(), SignalCatalog.ReadResponses( mount.Pak ) )
			{
				PlaySound = (station, sound) =>
				{
					var screen = computers?.FirstOrDefault( c => c.IsValid() && c.Station == station );
					if ( screen.IsValid() ) VotvAudio.PlayNetworked( sound, screen.WorldPosition, .45f, 1, 350 );
				}
			};
		VotvShared.OnNewDay += dayHook = OnNewDay;
		VotvShared.OnHourChanged += hourHook = OnHourChanged;
	}

	protected override void OnDestroy()
	{
		if ( VotvShared.ReceiverCommand == commandHook ) VotvShared.ReceiverCommand = null;
		if ( VotvShared.TowerHealth == healthHook ) VotvShared.TowerHealth = null;
		if ( VotvShared.HasModule == moduleHook ) VotvShared.HasModule = null;
		if ( dayHook != null ) VotvShared.OnNewDay -= dayHook;
		if ( hourHook != null ) VotvShared.OnHourChanged -= hourHook;
	}

	void Bind()
	{
		dishes = Scene.GetAllComponents<VotvDish>().ToArray();
		computers = Scene.GetAllComponents<VotvComputer>().ToArray();
		racks = Scene.GetAllComponents<VotvServerRack>().ToArray();
		foreach ( var dish in dishes )
		{
			if ( Simulation.FindDish( dish.Actor ?? "" ) is not { } data ) continue;
			(data.X, data.Y) = Metres( dish.WorldPosition );
		}
		Simulation.MarkListsChanged();
		foreach ( var rack in racks )
		{
			if ( !rack.IsValid() ) continue;
			var hut = dishes.Where( d => d.IsValid() && d.WorldPosition.Distance( rack.WorldPosition ) < 1500 ).MinBy( d => d.WorldPosition.Distance( rack.WorldPosition ) );
			if ( hut != null && Simulation.FindDish( hut.Actor ?? "" ) is { } dish )
			{
				rackDishes[rack.Name] = dish;
				dishRacks[dish.Name] = rack.Name;
			}
		}
		foreach ( var screen in computers.Where( c => c.Station == "Terminal" ) )
		{
			// Dish huts each have their own console; the root console in the base is far from every dish.
			var hut = dishes.Where( d => d.WorldPosition.Distance( screen.WorldPosition ) < 1500 ).MinBy( d => d.WorldPosition.Distance( screen.WorldPosition ) );
			var dish = hut == null ? null : Simulation.FindDish( hut.Actor ?? "" );
			terminals[screen] = Simulation.OpenTerminal( dish );
			screen.Title = $"CONSOLE: {(dish?.Upper ?? "ROOT")}";
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( Simulation != null && Networking.IsHost ) LightingOn = Simulation.LightsOn;
		if ( appliedLights != LightingOn )
		{
			// false: a dark lamp is a disabled object and must come back. Tags inherit, so only the tagged object itself,
			// never its "Switched" holder (the light switch's or the Blueprint's).
			foreach ( var lamp in Scene.GetAllObjects( false ).Where( o => o.Tags.Has( "votv-base-light" ) && o.Parent?.Tags.Has( "votv-base-light" ) != true ) )
				lamp.Enabled = LightingOn;
			foreach ( var sw in Scene.GetAllComponents<VotvLightSwitch>() )
				if ( sw.IsValid() ) sw.RefreshPower( LightingOn );
			VotvKismet.PowerChanged( Breakers ); // translated lamps darken through their own bytecode (host only)
			appliedLights = LightingOn;
		}
		if ( Simulation == null || !Networking.IsHost ) return;
		if ( computers == null ) Bind();
		var moving = false;
		foreach ( var dish in dishes )
		{
			if ( !dish.IsValid() ) continue;
			var data = Simulation.FindDish( dish.Actor ?? "" );
			dish.Track( Simulation, data, Time.Delta );
			if ( data != null ) data.Moving = dish.Moving;
			moving |= dish.TrackingActive;
		}
		Simulation.SetDishesActive( moving );
		Simulation.ProcessingDrive = computers.FirstOrDefault( c => c.IsValid() && c.Station == "Processing" )?.Inserted?.Media;
		// One clock: VotvDayNight's (the rollover itself arrives through VotvShared.OnNewDay).
		if ( VotvShared.DayClock?.Invoke() is { } now ) Simulation.SetClock( now.Day, now.Hour );
		Simulation.Rain = VotvShared.WeatherRain?.Invoke() ?? 0;
		Simulation.Tick( Time.Delta );
		RouteNotices();
		SpawnEjected();
		if ( heardMail != Simulation.MailSerial )
		{
			// lib.addEmail: audio/effects/email at the laptop + (0, 0, 10), volume 0.25, att_small.
			heardMail = Simulation.MailSerial;
			if ( computers.FirstOrDefault( c => c.IsValid() && c.Station == "PC" ) is { } pc )
				VotvAudio.PlayNetworked( "/Game/audio/effects/email", pc.WorldPosition + Vector3.Up * 10 * UnrealSpace.Scale, .25f, 1, 400 );
		}
		Faults();
		if ( (nextDisplay -= Time.Delta) > 0 ) return;
		nextDisplay = .25f;
		Publish();
	}

	static readonly float[] BreakerDiffChance = { .25f, .30f, .35f, .40f, .45f };

	/// <summary>
	/// S2 ticker_serverBreaker: interval lerp(1200, 600, totalTime/25200) s, max 5 broken across all 54 servers (30 base + 24 dish),
	/// difficulty roll (0.25..0.45), day/7 roll, and server upgrade protection lerp(1, 0.1, (u/3)²).
	/// </summary>
	void Faults()
	{
		totalElapsed += Time.Delta;
		if ( racks is not { Length: > 0 } || (nextFault -= Time.Delta) > 0 ) return;
		var t = Math.Clamp( totalElapsed / 25200f, 0f, 1f );
		nextFault = 1200f + (600f - 1200f) * t;
		if ( downServers.Count >= 5 ) return;
		var diffChance = BreakerDiffChance[Math.Clamp( Simulation.Difficulty, 0, BreakerDiffChance.Length - 1 )];
		if ( Random.Shared.NextSingle() >= diffChance ) return;
		if ( Random.Shared.NextSingle() >= Math.Clamp( Simulation.Day / 7f, 0f, 1f ) ) return;
		var up = racks.Where( r => r.IsValid() && !downServers.Contains( r.Name ) ).ToList();
		if ( up.Count == 0 ) return;
		var chosen = up[Random.Shared.Next( up.Count )];
		if ( rackDishes.TryGetValue( chosen.Name, out var dish ) )
		{
			var u = dish.ServerUpgrades / 3f;
			var breakChance = 1f - .9f * u * u;
			if ( Random.Shared.NextSingle() >= breakChance ) return;
			dish.Broken = true;
		}
		downServers.Add( chosen.Name );
		var label = rackDishes.TryGetValue( chosen.Name, out var d2 ) ? d2.Upper : chosen.Name;
		if ( Simulation.HasModule( 1 ) )
		{
			var text = $"Server \"{label}\" is down!";
			Simulation.Mail( MailSender.Auto, "!!!Automatic Alert System!!!", text );
			foreach ( var term in terminals.Values ) term.Write( $"<r>{text}</>" );
		}
		nextDisplay = 0;
	}

	void Publish()
	{
		foreach ( var dish in dishes )
		{
			if ( !dish.IsValid() || Simulation.FindDish( dish.Actor ?? "" ) is not { Broken: false } data ) continue;
			var level = dish.Alignment * data.Calibration;
			data.Level = level * level;
		}
		var state = Simulation.Snapshot();
		// ui_radar plots world XY / 140000 · 500 + 250: centred on the world origin, ±700 m.
		state.RadarOrigin = new[] { 0f, 0f };
		state.RadarRange = 700;
		foreach ( var cam in Scene.GetAllComponents<VotvSecurityCamera>().Where( c => c.IsValid() && c.Active ) )
		{
			var (x, y) = Metres( cam.WorldPosition );
			state.Contacts.Add( new Contact { Kind = "cams", Name = string.IsNullOrEmpty( cam.CamName ) ? "Camera" : cam.CamName, X = x, Y = y } );
		}
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
		{
			var (x, y) = Metres( player.WorldPosition );
			state.Contacts.Add( new Contact { Kind = "orgs", Name = player.Network.Owner?.DisplayName ?? player.GameObject.Name, X = x, Y = y } );
		}
		foreach ( var atv in Scene.GetAllComponents<VotvAtv>() )
		{
			var (x, y) = Metres( atv.WorldPosition );
			state.Contacts.Add( new Contact { Kind = "macs", Name = "ATV", X = x, Y = y } );
		}
		foreach ( var npc in Scene.FindAllWithTag( "votv-npc" ) )
		{
			var (x, y) = Metres( npc.WorldPosition );
			state.Contacts.Add( new Contact { Kind = "npcs", Name = npc.Name, X = x, Y = y } );
		}
		// shortcut: with a radar module the field transformers and every drive show as beacons (VotV marks comp_radarPoint actors).
		if ( Simulation.Modules.Skip( SignalReceiver.DeskSlots ).Any( m => m != 0 ) )
		{
			foreach ( var tr in Scene.GetAllComponents<VotvTransformer>() )
			{
				var (x, y) = Metres( tr.WorldPosition );
				state.Contacts.Add( new Contact { Kind = "bcns", Name = $"TR{tr.Index + 1}", X = x, Y = y } );
			}
			foreach ( var drive in computers.Where( c => c.IsValid() && c.Station == "Drive" ) )
			{
				var (x, y) = Metres( drive.WorldPosition );
				state.Contacts.Add( new Contact { Kind = "bcns", Name = "Drive", X = x, Y = y } );
			}
		}
		// Module 23 (Radar alarm): trigger the alarm whenever the radar contact count grows over the last reading.
		if ( lastContactCount >= 0 && state.Contacts.Count > lastContactCount && Simulation.HasModule( 23 ) )
			Simulation.RadarAlarm = state.RadarAlarm = true;
		lastContactCount = state.Contacts.Count;
		StateText = Json.Serialize( state );
		ControlsText = Json.Serialize( new WorldControls
		{
			Modules = Simulation.Modules.ToArray(), Panels = panels.ToArray(),
			Transformers = Simulation.Transformers.Select( t => MathF.Round( t, 1 ) ).ToArray(), DownServers = downServers.ToList(),
		} );
		if ( sentLists != Simulation.ListsVersion )
		{
			sentLists = Simulation.ListsVersion;
			ListsText = Json.Serialize( Simulation.Lists() );
		}
		foreach ( var screen in computers )
		{
			if ( !screen.IsValid() ) continue;
			screen.Readout = screen.Station switch
			{
				"Terminal" => terminals.TryGetValue( screen, out var t ) ? t.Log : "",
				"Drive" => SignalReceiver.DescribeDrive( screen.Media ),
				_ => SignalReceiver.DescribeDrive( screen.Inserted?.Media )
			};
			screen.Track = Simulation.PlayingStation == screen.Station ? Simulation.Playing : null;
		}
	}
}

/// <summary>Host → client snapshot of the physical world controls (Pass 4A), serialized into <see cref="VotvReceiver.ControlsText"/>.</summary>
public sealed class WorldControls
{
	/// <summary>enum_physicalModules id per slot: desk 0–11, radar 12–15 (0 = empty).</summary>
	public int[] Modules { get; set; }
	/// <summary>Desk back panels TL, BL, TR, BR: true once unbolted.</summary>
	public bool[] Panels { get; set; }
	/// <summary>generator.cycle of TR_1–TR_3 (0 = broken).</summary>
	public float[] Transformers { get; set; }
	/// <summary>Names of the base server racks that are down.</summary>
	public List<string> DownServers { get; set; } = new();
}
