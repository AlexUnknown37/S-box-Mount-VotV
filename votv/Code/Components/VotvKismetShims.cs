using System;
using System.Globalization;
using Votv.Unreal;
using static Votv.Unreal.KismetVm;

namespace Votv;

/// <summary>An SCS component of a translated actor as the VM sees it. Engine shims turn calls on it into effects.</summary>
sealed class KComponent : KObject
{
	public VotvBlueprintActor Actor;
	public string Var;
	/// <summary>Host: RelativeScale3D before bytecode first set it (the <c>.scale</c> effect is the ratio to it).</summary>
	public float[] PlacedScale;
}

/// <summary>
/// Host-only Blueprint runtime for the active scene (docs/blueprint-translation.md sections 3.4-3.6): one Kismet VM, the
/// mainGamemode and player bridges, the engine shims, the map-start sequence and the latent clock. Clients run none of
/// it; they apply <see cref="VotvBlueprintActor.Effects"/>.
/// </summary>
static partial class VotvKismet
{
	/// <summary>
	/// The host's opt-in Blueprint class names (subclasses follow). Default: <see cref="KCensus.DefaultClasses"/>, run wherever preflight passes;
	/// <c>votv_kismet off</c> empties it so every hand port runs.
	/// </summary>
	public static readonly HashSet<string> Classes = new( KCensus.DefaultClasses, StringComparer.OrdinalIgnoreCase );
	const string DataKey = "votv_kismet";
	static RealTimeSince _published;
	/// <summary>Host: the set the live map was built with. A joining client must build the same scene, so this is what is published, not a pending change.</summary>
	static string _built;
	/// <summary>Host: that set as names; the gamemode bridge starts the runtime tickers it names (ticker_flickerer_C, ...).</summary>
	static HashSet<string> _builtSet = new( StringComparer.OrdinalIgnoreCase );

	static string Csv( ICollection<string> set ) => set.Count == 0 ? "off" : string.Join( ",", set.Order( StringComparer.OrdinalIgnoreCase ) );

	/// <summary>The set this peer builds with: its own on the host or offline, the host's lobby data on a client.</summary>
	// shortcut: lobby data reached a -joinlocal client before its scene built in the M6 duo run; a miss would still mean the default set, so send it with the scene if a real join ever misses
	public static HashSet<string> OptIn() => Networking.IsActive && !Networking.IsHost
		? new( Networking.GetData( DataKey, string.Join( ",", KCensus.DefaultClasses ) ).Split( ',', StringSplitOptions.RemoveEmptyEntries ), StringComparer.OrdinalIgnoreCase )
		: Classes;

	/// <summary>Host (map build, VotvPlayerSystem about once a second, votv_kismet): puts the live map's set (the pending one before any map) in the lobby data when it differs ("off" when empty: no class has that name).</summary>
	public static void Publish( bool now = false )
	{
		if ( !Networking.IsActive || !Networking.IsHost || (!now && _published < 1) ) return;
		_published = 0;
		var csv = _built ?? Csv( Classes );
		if ( Networking.GetData( DataKey, "" ) != csv ) Networking.SetData( DataKey, csv );
	}

	/// <summary>
	/// Map build, every peer: the placed actors that run in the VM (KCensus.Plan over this peer's opt-in set; one log line
	/// per failing class, whose actors keep their hand ports). Marks them in <see cref="WorldData.Interpreted"/>.
	/// </summary>
	public static Dictionary<string, BpClass> Preflight( WorldData world )
	{
		var set = OptIn();
		if ( IsHost ) { (_built, _builtSet) = (Csv( set ), new HashSet<string>( set, StringComparer.OrdinalIgnoreCase )); Publish( now: true ); }
		var plan = new Dictionary<string, BpClass>( StringComparer.OrdinalIgnoreCase );
		try { if ( set.Count > 0 && NewVm() is { } vm ) plan = KCensus.Plan( vm, world, set, Log ); }
		catch ( Exception ex ) { Log( $"[kismet] preflight failed ({ex.Message}); hand ports kept" ); plan.Clear(); }
		world.Interpreted = plan.Keys.ToHashSet( StringComparer.OrdinalIgnoreCase );
		if ( plan.Count > 0 ) Log( $"[kismet] translating {string.Join( ", ", plan.Values.GroupBy( c => c.Name ).Select( g => $"{g.Count()} {g.Key}" ) )}" );
		return plan;
	}

	public static bool IsHost => !Networking.IsActive || Networking.IsHost;
	public static KismetVm Vm { get; private set; }
	public static bool Tracing;
	public static IEnumerable<VotvBlueprintActor> Actors => ByInstance.Values;

	static readonly Dictionary<BpInstance, VotvBlueprintActor> ByInstance = new();
	static readonly Dictionary<PlayerController, KObject> Players = new();
	static readonly Dictionary<PlayerController, KObject> Cameras = new();
	static readonly Dictionary<VotvPropMeta, KObject> Props = new();
	/// <summary>VM-only actors a translated actor spawned (esparkEffect_C): their sounds go out through the spawner.</summary>
	static readonly Dictionary<BpInstance, VotvBlueprintActor> SpawnedBy = new();
	static readonly Dictionary<string, bool> CleanSpawn = new();
	static VotvReceiver _receiver;
	static Scene _scene;
	static KObject _gamemode;
	static PlayerController _instigator;
	static bool _started, _powerSynced;
	static float _frame = -1;
	static double _tickMs;

	static void Log( string s ) => Sandbox.Internal.GlobalGameNamespace.Log.Info( s );

	/// <summary>Once per frame, from every actor's update: starts the scene's actors on the first host frame, then runs due latents.</summary>
	public static void Tick( Scene scene )
	{
		if ( !IsHost || scene is null ) return;
		if ( scene != _scene ) Reset( scene );
		if ( _frame == Time.Now || Vm is null ) return;
		_frame = Time.Now;
		var timer = Sandbox.Diagnostics.FastTimer.StartNew();
		if ( !_started ) Start( scene );
		else
		{
			Generators( scene );
			Vm.Advance( Time.Delta );
			// Lamps bind powerChanged after BeginPlay's Delay(0): a base already dark (a loaded save) is reported once they have.
			if ( !_powerSynced && _gamemode?.Vars.GetValueOrDefault( "powerChanged" ) is List<KDelegate> { Count: > 0 } )
			{
				_powerSynced = true;
				if ( Receiver( scene ) is { LightingOn: false } r ) PowerChanged( r.Breakers );
			}
		}
		_tickMs = _tickMs * .95 + timer.ElapsedMilliSeconds * .05;
	}

	/// <summary>
	/// Host, an actor's OnDestroy: its instance stops (no latents, calls into it skipped as on a fault). When none is left
	/// the runtime lets go of the scene, so a map reloaded into the same scene (MapInstance) starts its actors afresh.
	/// </summary>
	public static void Forget( VotvBlueprintActor a )
	{
		if ( a.Instance is { } inst )
		{
			(a.Instance, inst.Faulted) = (null, true);
			ByInstance.Remove( inst );
			Vm?.Forget( inst );
		}
		if ( ByInstance.Count == 0 ) (_scene, Vm, _gamemode) = (null, null, null);
	}

	static VotvReceiver Receiver( Scene scene ) => _receiver.IsValid() ? _receiver : _receiver = scene.GetAllComponents<VotvReceiver>().FirstOrDefault();

	/// <summary>
	/// mainGamemode's @generators, as proxies of the hand-ported field generators (generator_C TR1-TR3): @cycle is the
	/// receiver's transformer charge (whole numbers 0-100), which ticker_flickerer_C reads to flicker the base more often.
	/// </summary>
	static void Generators( Scene scene )
	{
		if ( _gamemode?.Vars.GetValueOrDefault( "generators" ) is not List<object> gens || Receiver( scene )?.Controls.Transformers is not { } charge ) return;
		while ( gens.Count < charge.Length ) gens.Add( new KObject { Name = $"generator{gens.Count + 1}", ClassName = "generator_C", Also = new[] { "Actor", "Object" } } );
		for ( var i = 0; i < charge.Length; i++ ) ((KObject)gens[i]).Vars["cycle"] = (int)MathF.Round( charge[i] );
	}

	/// <summary>mainGamemode's @usesp_calc/downl/coords/play/light: the breakers powerChanged reports (door_C reads @usesp_light).</summary>
	static void Breakers( bool[] b )
	{
		if ( _gamemode is null ) return;
		var names = new[] { "usesp_calc", "usesp_downl", "usesp_coords", "usesp_play", "usesp_light" };
		for ( var i = 0; i < names.Length; i++ ) _gamemode.Vars[names[i]] = b is null || i >= b.Length || b[i];
	}

	static void Reset( Scene scene )
	{
		(_scene, _started, _powerSynced, _frame, _tickMs, _receiver) = (scene, false, false, -1, 0, null);
		ByInstance.Clear();
		Players.Clear();
		Cameras.Clear();
		Props.Clear();
		SpawnedBy.Clear();
		WorldObjects.Clear();
		Vm = NewVm();
		if ( Vm is null ) return;
		if ( Tracing ) Vm.Trace = s => Log( "[kismet] " + s );
		_gamemode = new KObject { Name = "gamemode", ClassName = "mainGamemode_C" };
		foreach ( var v in new[] { "keyObj_key", "keyObj_obj", "allCeilingLights", "allLampPosts", "generators" } ) _gamemode.Vars[v] = new List<object>();
		_gamemode.Vars["powerChanged"] = new List<KDelegate>(); // lamps bind it in BeginPlay; PowerChanged fires it
		Breakers( null ); // all on until the receiver says otherwise (Start)
		// every other mainGamemode var reads its class default (empty arrays such as @allMannsSpawns, @difficulty), not None
		// shortcut: object vars stay None (@daynightCycle, @saveSlot); reads through them count as Accessed None until those hubs are bridged
		try { foreach ( var kv in Vm.Spawn( Vm.Load( "VotV/Content/main/mainGamemode" ), "gamemode" ).Vars ) if ( kv.Value is not KTimeline ) _gamemode.Vars.TryAdd( kv.Key, kv.Value ); }
		catch ( Exception ex ) { Log( $"[kismet] mainGamemode defaults unreadable ({ex.Message}); its other vars read None" ); }
		_gamemode.Vars["gameInstance"] = Vm.Natives["GameplayStatics.GetGameInstance"]( new KCall { Vm = Vm, Args = new object[1] } );
		_gamemode.Methods = new()
		{
			// mainGamemode_C.getObjectFromKey(key, out obj): the registry lib_C.assignKey fills during getKey
			["getObjectFromKey"] = c =>
			{
				var i = ((List<object>)_gamemode.Vars["keyObj_key"]).FindIndex( k => Same( k, c.Args[0] ) );
				c.Out( 1, i >= 0 ? ((List<object>)_gamemode.Vars["keyObj_obj"])[i] : null );
				return null;
			},
		};
	}

	/// <summary>A VM over the mounted pak with the pure and engine shims and the bridges, or null when VotV is not mounted.</summary>
	internal static KismetVm NewVm()
	{
		if ( Sandbox.Mounting.Directory.Get( "votv" ) is not VotvMount mount ) return null;
		var vm = new KismetVm( mount.Open ) { Log = Log };
		Register( vm );
		vm.OnSpawn = Spawn;
		return vm;
	}

	/// <summary>
	/// Map start, as mainGamemode does it: instances for every actor, vars seeded from the map (a placed actor's construction
	/// script ran in the editor), then BeginPlay, gamemodeBeginPlay, getKey, processKeys and gamemodePostKeys on all.
	/// </summary>
	// shortcut: actors built after the first host frame (runtime spawns) are not started; add when a translated class spawns at run time
	static void Start( Scene scene )
	{
		_started = true;
		var byExport = new Dictionary<(UnrealPackage, int), VotvBlueprintActor>();
		var maps = new Dictionary<string, UnrealPackage>( StringComparer.OrdinalIgnoreCase );
		UnrealPackage Map( string path )
		{
			if ( string.IsNullOrEmpty( path ) ) return null;
			if ( maps.TryGetValue( path, out var pkg ) ) return pkg;
			try { pkg = (Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount)?.LoadWorld( path )?.Package; } // cached by the mount while the scene is up
			catch ( Exception ex ) { Log( $"[kismet] {path}: map unreadable ({ex.Message}); class defaults only" ); }
			return maps[path] = pkg;
		}
		foreach ( var a in scene.GetAllComponents<VotvBlueprintActor>() )
		{
			if ( string.IsNullOrEmpty( a.ClassPath ) ) continue;
			try { a.Instance = Vm.Spawn( Vm.Load( a.ClassPath ), a.ActorName ?? a.GameObject.Name ); }
			catch ( Exception ex ) { Log( $"[kismet] {a.ActorName}: {a.ClassPath} failed to load ({ex.Message}); it stays inert" ); continue; }
			ByInstance[a.Instance] = a;
			if ( Map( a.MapPath ) is { } map && a.Export > 0 ) byExport[(map, a.Export)] = a;
		}
		foreach ( var (inst, a) in ByInstance ) Seed( a, inst, Map( a.MapPath ), byExport );
		if ( Receiver( scene ) is { } receiver ) Breakers( receiver.Breakers );
		Generators( scene );
		var all = ByInstance.Keys.ToList();
		foreach ( var inst in all ) Vm.BeginPlay( inst ); // placed actors begin play before the game mode (spawned at InitGame, later in the level's actor list)
		StartTickers( all ); // mainGamemode spawns its tickers before its gamemodeBeginPlay loop, so they get the calls below too
		foreach ( var fn in new[] { "intComs_gamemodeBeginPlay", "getKey", "processKeys", "intComs_gamemodePostKeys" } )
			foreach ( var inst in all ) Vm.Call( inst, fn );
		RefreshTooltips();
		if ( all.Count > 0 ) Log( $"[kismet] started {string.Join( ", ", all.GroupBy( i => i.ClassName ).Select( g => $"{g.Count()} {g.Key}" ) )}" );
	}

	/// <summary>
	/// The gamemode bridge's runtime tickers: mainGamemode's BeginPlay spawns its ticker_* actors (read from its bytecode, in
	/// that order) at the origin. Host only, VM-only actors with no scene object; started here when the built opt-in set names
	/// them and their census is clean, otherwise counted as an unbound spawn.
	/// </summary>
	// shortcut: mainGamemode spawns the first group only outside ambient mode (gameInstance.gamemode != 6); the mount plays story, so all are spawned
	static void StartTickers( List<BpInstance> all )
	{
		if ( !_builtSet.Any( c => c.StartsWith( "ticker_", StringComparison.OrdinalIgnoreCase ) ) ) return;
		List<(string Name, string Path)> tickers;
		try { tickers = KismetLib.GamemodeTickers( Vm ); }
		catch ( Exception ex ) { Log( $"[kismet] mainGamemode unreadable ({ex.Message}); no tickers" ); return; }
		foreach ( var (name, path) in tickers.Where( t => _builtSet.Contains( t.Name ) ) )
		{
			BpInstance bi;
			try { bi = Vm.Spawn( Vm.Load( path ), name ); }
			catch ( Exception ex ) { Log( $"[kismet] {name}: unreadable ({ex.Message}); not started" ); continue; }
			Vm.AttachComponents( bi, ( v, type ) => new KObject { Name = $"{name}.{v}", ClassName = type } );
			bi.Pose = KismetLib.IdentityTransform;
			if ( !Clean( bi.Class ) ) { Unbound( Vm, "unbound spawn " + name ); continue; }
			SpawnedBy[bi] = null; // no scene object: its own sounds are dropped
			Vm.Call( bi, "UserConstructionScript" );
			Vm.BeginPlay( bi );
			all.Add( bi );
		}
	}

	/// <summary>Whether a runtime-spawned class's census (construction script included) is clean, cached per class.</summary>
	static bool Clean( BpClass cls )
	{
		if ( CleanSpawn.TryGetValue( cls.Path, out var clean ) ) return clean;
		try { clean = KCensus.Run( Vm, cls, Array.Empty<string>() ).Clean; }
		catch ( Exception ex ) { clean = false; Log( $"[kismet] spawn {cls.Name}: census failed ({ex.Message})" ); }
		return CleanSpawn[cls.Path] = clean;
	}

	static void Seed( VotvBlueprintActor a, BpInstance inst, UnrealPackage pkg, Dictionary<(UnrealPackage, int), VotvBlueprintActor> byExport )
	{
		if ( pkg is not null && a.Export > 0 && a.Export <= pkg.Exports.Count )
		{
			try
			{
				var placed = PropertyReader.ReadTagged( pkg, pkg.ExportReader( pkg.Exports[a.Export - 1] ) );
				foreach ( var kv in placed ) // the map's references to its timeline component exports keep the VM's timelines
					if ( !kv.Key.Contains( '[' ) && inst.Vars.GetValueOrDefault( kv.Key ) is not KTimeline ) inst.Vars[kv.Key] = Vm.Resolve( pkg, kv.Value, i => byExport.GetValueOrDefault( (pkg, i) )?.Instance );
			}
			catch ( Exception ex ) { Log( $"[kismet] {a.ActorName}: placed properties unreadable ({ex.Message}); class defaults kept" ); }
		}
		// Component variables last: the map stores them as references to its own component exports.
		Vm.AttachComponents( inst, ( v, type ) =>
		{
			var k = new KComponent { Name = $"{a.ActorName}.{v}", ClassName = type, Actor = a, Var = v, Pose = () => a.ComponentPose( v ) };
			if ( a.RelativeOf( v ) is { } rel ) k.Vars["RelativeLocation"] = rel;
			if ( a.RotationOf( v ) is { } rot ) k.Vars["RelativeRotation"] = rot;
			if ( type == "BoxComponent" && a.ExtentOf( v ) is { } extent ) k.Vars["BoxExtent"] = extent; // the placed box, over the template's
			return k;
		} );
		inst.Pose = () => a.UePose;
	}

	/// <summary>
	/// Host: the player's use of an actor. <paramref name="option"/> indexes the Blueprint's getActionOptions list and
	/// <paramref name="hit"/> is the player's look trace (<see cref="HitFor"/>; empty when none): it becomes the player's
	/// @hitResult, goes to lookAt (mainPlayer runs it every frame, so the last one before a use saw this hit), and its
	/// component to getActionOptions and actionOptionIndex, as mainPlayer_C passes them.
	/// </summary>
	public static void Use( VotvBlueprintActor a, int option, PlayerController by, PropertyBag hit = null )
	{
		if ( !IsHost || a.Instance is not { } inst || Vm is null ) return;
		_instigator = by;
		try
		{
			var player = PlayerFor( inst );
			hit ??= KismetLib.HitResult();
			var component = hit.GetValueOrDefault( "Component" ) as KObject;
			if ( player is not null ) player.Vars["hitResult"] = hit;
			if ( inst.Class.Find( "lookAt" ).Fn != null ) Vm.Call( inst, "lookAt", player, hit );
			// mainPlayer.useSelectedAction sends @actions[@actionIndex]: the enum value of the selected option, not its index
			var options = Vm.Call( inst, "getActionOptions", player, component, inst, (byte)0 )?.GetValueOrDefault( "options_enum" ) as List<object>;
			if ( options is { Count: > 0 } && option >= options.Count ) return;
			var action = options is { Count: > 0 } ? (byte)I( options[option] ) : (byte)0;
			Vm.Call( inst, "actionOptionIndex", player, hit, action, component );
		}
		finally { _instigator = null; }
		RefreshTooltips();
	}

	/// <summary>
	/// Host, VotvReceiver when base light power flips: mainGamemode's powerChanged multicast (calc, downl, coords, play,
	/// light breakers). A lamp keeps @hasPower = light; losing it runs its own solar() → off() bytecode.
	/// </summary>
	// shortcut: fired only when the light breaker flips (all the PoC lamps read); fire on every breaker once a translated class reads the others
	public static void PowerChanged( bool[] breakers )
	{
		Breakers( breakers );
		if ( !IsHost || Vm is null || !_started || _gamemode?.Vars.GetValueOrDefault( "powerChanged" ) is not List<KDelegate> list ) return;
		var args = breakers.Cast<object>().ToArray();
		foreach ( var d in list.ToList() ) Vm.Call( d.Target, d.Function, args );
		RefreshTooltips();
	}

	/// <summary>Host: a begin/end overlap on one of the actor's sensors (VotvBlueprintActor.Sense) runs the class's bound events.</summary>
	public static void Overlap( VotvBlueprintActor a, string component, KObject other, bool begin )
	{
		if ( !IsHost || Vm is null || !_started || a.Instance is not { } inst ) return;
		if ( Vm.Overlap( inst, component, other, begin ) > 0 ) RefreshTooltips();
	}

	/// <summary>Host: calls a Blueprint function on one translated actor (the VotvDoor facade's open, lock and pry). False when it has none.</summary>
	public static bool Call( VotvBlueprintActor a, string function, params object[] args )
	{
		if ( !IsHost || Vm is null || !_started || a?.Instance is not { } inst || inst.Class.Find( function ).Fn is null ) return false;
		Vm.Call( inst, function, args );
		RefreshTooltips();
		return true;
	}

	/// <summary>Host: calls a Blueprint event on actors matched by actor name, class name, or "all". Returns how many.</summary>
	public static int Fire( string who, string function )
	{
		if ( !IsHost || Vm is null ) return 0;
		var hits = ByInstance.Keys.Where( i => who.Equals( "all", StringComparison.OrdinalIgnoreCase ) || string.Equals( i.Name, who, StringComparison.OrdinalIgnoreCase ) || i.IsA( who ) ).ToList();
		foreach ( var inst in hits ) Vm.Call( inst, function );
		RefreshTooltips();
		return hits.Count;
	}

	/// <summary>
	/// lookAt() of every actor, as the synced tooltip ("" = not usable, like VotV's lookAt returning false), per component
	/// where lookAt reads the hit (<see cref="PartTooltips"/>), and <c>@keys</c> while a player's anyKeyEvent has it bound.
	/// </summary>
	static void RefreshTooltips( BpInstance only = null )
	{
		foreach ( var (inst, a) in ByInstance )
		{
			if ( only is not null && inst != only ) continue;
			var player = PlayerFor( inst );
			if ( inst.Class.Find( "lookAt" ).Fn is not null ) PartTooltips( a, inst, player );
			var look = inst.Class.Find( "lookAt" ).Fn is null ? null : Vm.Call( inst, "lookAt", player, KismetLib.HitResult() );
			a.SetEffect( "@tooltip", look is not null && B( look.GetValueOrDefault( "return" ) ) ? look.GetValueOrDefault( "text" ) as string : "" );
			a.SetEffect( "@keys", Listening( inst ) ? "1" : "" );
		}
	}

	public static string Status()
	{
		var set = $"opt-in [{string.Join( ", ", OptIn() )}]";
		if ( !IsHost ) return $"votv_kismet: {set}; client (the host runs the VM)";
		if ( Vm is null || ByInstance.Count == 0 ) return $"votv_kismet: {set}; no translated actors in this scene";
		var noTarget = ByInstance.Values.Sum( a => a.EffectKeys.Count( k => !k.StartsWith( '@' ) && a.Target( k[..Math.Max( 0, k.LastIndexOf( '.' ) )] ) is null ) );
		return $"votv_kismet: {set}; {string.Join( ", ", ByInstance.Keys.GroupBy( i => i.ClassName ).Select( g => $"{g.Count()} {g.Key}" ) )}; "
			+ $"faulted {ByInstance.Keys.Count( i => i.Faulted )}, accessed none {Vm.AccessedNone}, unbound [{string.Join( ", ", Vm.Unbound.Select( kv => $"{kv.Key} x{kv.Value}" ) )}], "
			+ $"pending latents {Vm.Pending}, playing timelines {Vm.PlayingTimelines}, ticking {Vm.Actors.Count( i => i.TickEnabled )}, destroyed {ByInstance.Keys.Concat( SpawnedBy.Keys ).Count( i => i.Destroyed )}, "
			+ $"VM-only spawns {SpawnedBy.Count} [{string.Join( ", ", SpawnedBy.Keys.Where( i => !i.Destroyed ).GroupBy( i => i.ClassName ).Select( g => $"{g.Count()} {g.Key}" ) )}], effects without a target {noTarget}, VM {_tickMs:0.000} ms/frame, trace {(Tracing ? "on" : "off")}";
	}

	static VotvBlueprintActor ActorOf( KObject o ) => o switch
	{
		BpInstance bi => ByInstance.GetValueOrDefault( bi ) ?? SpawnedBy.GetValueOrDefault( bi ),
		KComponent k => k.Actor,
		_ => null,
	};

	/// <summary>
	/// Player 0 for an actor's bytecode: the player who used it during a use event, otherwise the player nearest the actor
	/// (Delay and timer resumes), as plan section 4 sets out.
	/// </summary>
	static KObject PlayerFor( KObject caller )
	{
		var pc = _instigator;
		if ( !pc.IsValid() )
		{
			var at = ActorOf( caller )?.WorldPosition ?? Vector3.Zero;
			pc = _scene?.GetAllComponents<PlayerController>().Where( p => p.IsValid() ).OrderBy( p => p.WorldPosition.DistanceSquared( at ) ).FirstOrDefault();
		}
		return PlayerProxy( pc );
	}

	/// <summary>The VM's object for a player (mainPlayer_C: casts to Pawn and Character work), its pose and @fallVeloc live.</summary>
	// shortcut: @fallVeloc is the player's velocity while off the ground (VotV keeps the last fall speed), refreshed when the proxy is asked for
	internal static KObject PlayerProxy( PlayerController pc )
	{
		if ( pc is null ) return null;
		if ( !Players.TryGetValue( pc, out var o ) )
			Players[pc] = o = new KObject
			{
				Name = pc.GameObject.Name, ClassName = "mainPlayer_C", Also = new[] { "Character", "Pawn", "Actor", "Object", "int_player_C" },
				Pose = () => Pose( pc.WorldPosition, new Angles( 0, pc.WorldRotation.Yaw(), 0 ) ),
			};
		o.Vars["fallVeloc"] = pc.GroundObject is null ? Ue( pc.Velocity ) : new float[3];
		return o;
	}

	/// <summary>The player's camera manager (GetPlayerCameraManager): an Actor whose pose is the eye.</summary>
	static KObject CameraProxy( PlayerController pc )
	{
		if ( pc is null ) return null;
		if ( !Cameras.TryGetValue( pc, out var o ) )
			Cameras[pc] = o = new KObject { Name = pc.GameObject.Name + ".camera", ClassName = "PlayerCameraManager", Also = new[] { "Actor", "Object" }, Pose = () => Pose( pc.EyePosition, pc.EyeAngles ) };
		return o;
	}

	/// <summary>A hand-port prop as an overlapping actor: its catalog class, and prop_C in its chain so cast&lt;prop_C&gt; works.</summary>
	// shortcut: every VotvPropMeta counts as a prop_C; calls on it do nothing (its Blueprint does not run)
	internal static KObject PropProxy( VotvPropMeta meta )
	{
		if ( !Props.TryGetValue( meta, out var o ) )
			Props[meta] = o = new KObject
			{
				Name = meta.GameObject.Name, ClassName = string.IsNullOrEmpty( meta.ActorClass ) ? "prop_C" : meta.ActorClass, Also = new[] { "prop_C", "Actor", "Object" },
				Pose = () => meta.IsValid() ? UeTransform( meta.WorldTransform ) : KismetLib.IdentityTransform(), // a prop's full rotation (Pose drops roll) and scale
			};
		return o;
	}

	/// <summary>An s&amp;box position and angles as a UE FTransform: the Y mirror flips yaw, and Unreal pitch is up where s&amp;box's is down.</summary>
	// shortcut: roll is dropped (players and cameras have none)
	static float[] Pose( Vector3 p, Angles a )
	{
		var q = KismetLib.Quat( new[] { -a.pitch, -a.yaw, 0f } );
		var l = Ue( p );
		return new[] { q[0], q[1], q[2], q[3], l[0], l[1], l[2], 1f, 1f, 1f };
	}

	/// <summary>
	/// FinishSpawningActor (narrow spawn, plan B1): a prop_C goes to the hand-port item spawner by its @name prop id; a class
	/// whose census is clean runs in the VM as a VM-only actor (construction script, then BeginPlay; sounds go out through
	/// the spawner); anything else is counted as "unbound spawn &lt;class&gt;" in votv_kismet status.
	/// </summary>
	// shortcut: VM-only actors have no scene object, so their component effects (an effect's light or particle) are dropped
	static KObject Spawn( KObject pending, KObject spawner )
	{
		var vm = Vm;
		var pose = KismetLib.PoseOf( pending );
		var at = UnrealSpace.Point( pose[4..7] );
		var r = KismetLib.Rotator( pose[..4] );
		var rotation = Rotation.From( -r[0], -r[1], 0 );
		if ( pending is BpInstance bi && vm is not null )
		{
			if ( bi.IsA( "prop_C" ) )
			{
				var id = bi.Vars.GetValueOrDefault( "name" ) as string;
				if ( !string.IsNullOrEmpty( id ) && id != "None" && VotvShared.SpawnCatalogProp?.Invoke( id, at, rotation, Vector3.Zero ) is { } go ) return PropProxy( go.GetComponent<VotvPropMeta>() ?? go.AddComponent<VotvPropMeta>() );
				Unbound( vm, $"unbound spawn prop_C '{id}'" );
				return null;
			}
			// a ticker (no scene object) may spawn too; its spawns have no actor to send their sounds through either
			if ( Clean( bi.Class ) && (ActorOf( spawner ) is { } || spawner is BpInstance sb && SpawnedBy.ContainsKey( sb )) )
			{
				SpawnedBy[bi] = ActorOf( spawner );
				vm.Call( bi, "UserConstructionScript" );
				vm.BeginPlay( bi );
				return bi;
			}
		}
		Unbound( vm, "unbound spawn " + pending.ClassName );
		return null;
	}

	static void Unbound( KismetVm vm, string key ) { if ( vm is not null ) vm.Unbound[key] = vm.Unbound.GetValueOrDefault( key ) + 1; }

	/// <summary>s&amp;box world position to Unreal centimetres (the inverse of UnrealSpace.Point).</summary>
	static float[] Ue( Vector3 p ) => new[] { p.x / UnrealSpace.Scale, -p.y / UnrealSpace.Scale, p.z / UnrealSpace.Scale };

	/// <summary>
	/// An s&amp;box world transform as a UE FTransform. The Y mirror conjugates rotations (S·R·S), which for a quaternion
	/// negates x and z; it is its own inverse, so <see cref="SboxRotation"/> is the same map back.
	/// </summary>
	internal static float[] UeTransform( Transform t )
	{
		var (r, l) = (t.Rotation, Ue( t.Position ));
		return new[] { -r.x, r.y, -r.z, r.w, l[0], l[1], l[2], t.Scale.x, t.Scale.y, t.Scale.z };
	}

	/// <summary>A UE rotator (pitch, yaw, roll degrees) as an s&amp;box rotation.</summary>
	internal static Rotation SboxRotation( float[] rotator )
	{
		var q = KismetLib.Quat( rotator );
		return new Rotation( -q[0], q[1], -q[2], q[3] );
	}

	/// <summary>A UE FTransform as an s&amp;box world transform (VotvMap.ToTransform of its matrix).</summary>
	internal static Transform SboxTransform( float[] t ) => VotvMap.ToTransform( UMatrix.FromTRS( t[4..7], KismetLib.Rotator( t[..4] ), t[7..10] ) );

	static VotvPropMeta PropOf( KObject o ) => o is null ? null : Props.FirstOrDefault( kv => kv.Value == o ).Key;

	static PlayerController ControllerOf( KObject proxy ) => proxy is null ? null : Players.FirstOrDefault( kv => kv.Value == proxy ).Key;

	/// <summary>Engine shims (KismetLib.EngineKeys) and bridges. They never touch the scene: they write effects or send Fx.</summary>
	static void Register( KismetVm vm )
	{
		var n = vm.Natives;
		static object Effect( KCall c, string what, string value ) { if ( c.Self is KComponent k ) k.Actor.SetEffect( k.Var + "." + what, value ); return null; }
		static string PathOf( object o ) => (o as KAsset)?.Path ?? "";
		static string Num( float f ) => f.ToString( "R", CultureInfo.InvariantCulture );

		n["StaticMeshComponent.SetStaticMesh"] = c => { Effect( c, "mesh", PathOf( c.Args[0] ) ); return true; };
		n["PrimitiveComponent.SetMaterial"] = c => Effect( c, "mat" + I( c.Args[0] ), PathOf( c.Args[1] ) );
		// shortcut: propagateToChildren is ignored; a target's child objects follow it anyway
		n["SceneComponent.SetVisibility"] = c => Effect( c, "vis", B( c.Args[0] ) ? "1" : "0" );
		n["LightComponent.SetIntensity"] = c => Effect( c, "int", Num( F( c.Args[0] ) ) );
		n["LocalLightComponent.SetAttenuationRadius"] = c => Effect( c, "rad", Num( F( c.Args[0] ) ) );
		n["SceneComponent.K2_GetComponentLocation"] = c => c.Self is KComponent k ? Ue( (k.Actor.Target( k.Var ) ?? k.Actor.GameObject).WorldPosition ) : new float[3];
		n["Actor.IsChildActor"] = _ => false; // shortcut: child-actor templates are never translated, so no instance is a child actor
		// batch 1: relative moves, collision and audio components are effects every peer applies
		var setRelative = n["SceneComponent.K2_SetRelativeLocation"]; // the VM's @RelativeLocation (KismetLib)
		n["SceneComponent.K2_SetRelativeLocation"] = c =>
		{
			setRelative( c );
			var v = c.Arg( 0, new float[3] );
			return Effect( c, "pos", $"{Num( v[0] )},{Num( v[1] )},{Num( v[2] )}" );
		};
		var setCollision = n["PrimitiveComponent.SetCollisionEnabled"]; // the VM's @CollisionEnabled (KismetLib, read back by GetCollisionEnabled)
		n["PrimitiveComponent.SetCollisionEnabled"] = c => { setCollision( c ); return Effect( c, "col", Math.Clamp( I( c.Args[0] ), 0, 3 ).ToString( CultureInfo.InvariantCulture ) ); };
		// UAudioComponent: Play always (re)starts; Activate(reset) plays when reset or not already active; Deactivate stops
		static bool Active( KCall c ) => c.Self is KComponent k && k.Actor.EffectValue( k.Var + ".snd" ) is { Length: > 0 } v && v != "0";
		static object Play( KCall c ) => c.Self is KComponent k ? Effect( c, "snd", k.Actor.NextSerial() ) : null;
		n["AudioComponent.Play"] = Play;
		n["AudioComponent.Activate"] = c => B( c.Arg<object>( 0, false ) ) || !Active( c ) ? Play( c ) : null;
		n["AudioComponent.Deactivate"] = c => Effect( c, "snd", "0" );
		n["AudioComponent.SetActive"] = c => B( c.Args[0] ) ? (B( c.Arg<object>( 1, false ) ) || !Active( c ) ? Play( c ) : null) : Effect( c, "snd", "0" );
		n["Actor.SetActorHiddenInGame"] = c => { ActorOf( c.Self )?.SetEffect( "@hidden", B( c.Args[0] ) ? "1" : "0" ); return null; };
		n["GameplayStatics.PlaySound2D"] = c =>
		{
			if ( ActorOf( c.Caller ) is { } a ) a.SendFx( 0, PathOf( c.Args[1] ), a.WorldPosition, F( c.Arg<object>( 2, 1f ) ), F( c.Arg<object>( 3, 1f ) ) );
			return null;
		};
		n["GameplayStatics.PlaySoundAtLocation"] = c =>
		{
			ActorOf( c.Caller )?.SendFx( 1, PathOf( c.Args[1] ), UnrealSpace.Point( c.Arg( 2, new float[3] ) ), F( c.Arg<object>( 4, 1f ) ), F( c.Arg<object>( 5, 1f ) ) );
			return null;
		};
		// shortcut: rect light size has no s&box target (ambientLight_C fills are not built); add with an area light
		foreach ( var key in KismetLib.NoopKeys.Concat( new[] { "RectLightComponent.SetSourceHeight", "RectLightComponent.SetSourceWidth" } ) )
			n[key] = _ => null;

		n["lib_C.getMainGamemode"] = c => { c.Out( 1, _gamemode ); return null; };
		n["lib_C.getMainPlayer"] = c => { c.Out( 1, PlayerFor( c.Caller ) ); return null; };
		n["GameplayStatics.GetPlayerCharacter"] = n["GameplayStatics.GetPlayerPawn"] = c => PlayerFor( c.Caller );
		// shortcut: player index 0 is the acting player during a use, else the one nearest the actor (UE: the local player)
		n["GameplayStatics.GetPlayerCameraManager"] = c => CameraProxy( _instigator.IsValid() ? _instigator : ControllerOf( PlayerFor( c.Caller ) ) );
		// mainPlayer_C.punch(fullBody, boneImpulse, bone, damage, location): ragdoll with an impulse, then damage. door_C's
		// face smasher passes damage 0; the host cannot ragdoll a client's player yet, so every punch is counted, not dropped.
		n["mainPlayer_C.punch"] = c => { Unbound( c.Vm, F( c.Arg<object>( 3, 0f ) ) > 0 ? "mainPlayer_C.punch (damage)" : "mainPlayer_C.punch (ragdoll)" ); return null; };
		// ---- batch 2: actor movement, component rotation, destruction, rendering ----
		// K2_SetActorTransform: the VM pose (KismetLib), then a scene actor's synced @pos/@rot (every peer moves its objects) or
		// a hand-port prop moved on the host (a networked object). VM-only actors have only the VM pose.
		var setActor = n["Actor.K2_SetActorTransform"];
		n["Actor.K2_SetActorTransform"] = c =>
		{
			// a prop or player proxy keeps its live pose (the VM pose is only for VM actors): the scene object moves instead
			var meta = PropOf( c.Self );
			var player = ControllerOf( c.Self );
			if ( meta.IsValid() || player.IsValid() )
			{
				c.Out( 2, KismetLib.HitResult() );
				var at = c.Args[0] is float[] { Length: 10 } given ? given : KismetLib.IdentityTransform();
				if ( player.IsValid() ) { MovePlayer( player, at, c.Caller ); return true; } // tpBottom_C, trigger_teleporter_C
				// shortcut: the prop keeps its physics (fireExtHolder's int_objects.setPropProps does not reach the hand port, the proxy is no int_objects_C), so a snapped extinguisher can drop out; route setPropProps to the hand port when that class is opted in
				var to = SboxTransform( at );
				(meta.WorldPosition, meta.WorldRotation) = (to.Position, to.Rotation);
				return true;
			}
			var moved = setActor( c );
			var t = KismetLib.PoseOf( c.Self );
			if ( c.Self is BpInstance bi && ByInstance.TryGetValue( bi, out var a ) )
			{
				var r = KismetLib.Rotator( t[..4] );
				a.SetEffect( "@pos", $"{Num( t[4] )},{Num( t[5] )},{Num( t[6] )}" );
				a.SetEffect( "@rot", $"{Num( r[0] )},{Num( r[1] )},{Num( r[2] )}" ); // shortcut: scale is kept as placed; sync it when a translated class scales an actor
			}
			return moved;
		};
		// Relative rotation: the VM's @RelativeRotation (KismetLib), then <var>.rot. An add made by a per-frame ReceiveTick
		// becomes <var>.spin, a rate every peer applies each frame, instead of a new angle in the blob every host frame.
		// shortcut: a spin keeps going until the component's next absolute rotation (alarmLamp_C never stops); the upgrade is B1's synced-curve plan for any per-frame motion
		foreach ( var key in new[] { "SceneComponent.K2_SetRelativeRotation", "SceneComponent.K2_AddRelativeRotation" } )
		{
			var vmPart = n[key];
			var add = key.EndsWith( "AddRelativeRotation" );
			n[key] = c =>
			{
				vmPart( c );
				if ( c.Self is not KComponent k ) return null;
				if ( add && c.Vm.TickDelta > 0 && c.Caller is BpInstance { TickInterval: <= 0 } )
				{
					var d = c.Arg( 0, new float[3] );
					string Rate( float x ) => Num( MathF.Round( x / c.Vm.TickDelta, 1 ) );
					k.Actor.SetEffect( k.Var + ".spin", $"{Rate( d[0] )},{Rate( d[1] )},{Rate( d[2] )}" );
					return null;
				}
				var rot = k.Vars["RelativeRotation"] as float[] ?? new float[3];
				k.Actor.SetEffect( k.Var + ".spin", "" );
				k.Actor.SetEffect( k.Var + ".rot", $"{Num( rot[0] )},{Num( rot[1] )},{Num( rot[2] )}" );
				return null;
			};
		}
		// K2_DestroyActor: a hand-port prop is a networked object the host destroys; a VM actor runs EndPlay and Destroyed
		// (KismetLib), and a scene one is then hidden and made inert on every peer through the synced @destroyed effect.
		// shortcut: scene actors are disabled, not GameObject.Destroy()ed: map objects are built locally by every peer, and the blob reaches late joiners
		var destroy = n["Actor.K2_DestroyActor"];
		n["Actor.K2_DestroyActor"] = c =>
		{
			if ( PropOf( c.Self ) is { } meta )
			{
				if ( meta.IsValid() && meta.GameObject.NetworkMode == NetworkMode.Object ) meta.GameObject.Destroy();
				else Unbound( c.Vm, "Actor.K2_DestroyActor on an unnetworked prop" );
				return null;
			}
			destroy( c );
			if ( c.Self is BpInstance bi && ByInstance.TryGetValue( bi, out var a ) ) a.SetEffect( "@destroyed", "1" );
			return null;
		};
		// WasRecentlyRendered(tolerance): UE asks whether the local view drew it in the last tolerance seconds; a host has no single view.
		// shortcut: "rendered" = some player's eye within 100 m faces it (a 100° cone), occlusion ignored, so an actor behind a wall counts as seen and VotV's "spawn only where unseen" errs toward not spawning; add a visibility trace if spawns become too rare
		n["Actor.WasRecentlyRendered"] = c =>
		{
			var at = UnrealSpace.Point( KismetLib.PoseOf( c.Self )[4..7] );
			return _scene?.GetAllComponents<PlayerController>().Any( pc =>
			{
				if ( !pc.IsValid() ) return false;
				var d = at - pc.EyePosition;
				var len = d.Length;
				return len < 10000 * UnrealSpace.Scale && (len < 1 || Vector3.Dot( d / len, pc.EyeAngles.Forward ) > 0.64f);
			} ) == true;
		};

		// lib_C.addHint(text, seconds, ...): VotV's hint popup, shown as a toast to the player the bytecode means
		n["lib_C.addHint"] = c =>
		{
			if ( ActorOf( c.Caller ) is { } a && c.Args[0] is string { Length: > 0 } text && ControllerOf( PlayerFor( c.Caller ) ) is { } pc )
				a.SendFx( 2, text.Length > 200 ? text[..200] : text, pc.WorldPosition, 1, 1 );
			return null;
		};
		RegisterB3( vm );
		RegisterB4( vm );
	}
}
