using Votv.Unreal;

// bp-census [--entry a,b] [--map <umap>] [--all] <package>...: per-class reachable callees, unsupported opcodes and a verdict;
//   --map lists each class's placed instances and the classes their object references point at; --all adds the
//   whole-pak coverage report (own functions only, not transitive).
// bp-callers <function>: every call site of a function name in the pak (virtual by name or final by import/export name).
static class KismetCensusProbe
{
	public static KismetVm Vm( UnrealPak pak ) => new( p => new UnrealPackage( pak, p ) ) { Log = s => Console.WriteLine( s ) };

	public static void Census( UnrealPak pak, string[] args )
	{
		var entries = new List<string>();
		string map = null;
		var all = false;
		var packages = new List<string>();
		for ( var i = 0; i < args.Length; i++ )
		{
			if ( args[i] == "--entry" ) entries.AddRange( args[++i].Split( ',' ) );
			else if ( args[i] == "--map" ) map = args[++i];
			else if ( args[i] == "--all" ) all = true;
			else packages.Add( args[i] );
		}
		var vm = Vm( pak );
		var classes = packages.Select( vm.Load ).ToList();
		foreach ( var c in KCensus.RunSet( vm, classes, entries ) ) Print( c );
		if ( map != null ) Placements( pak, map, classes.Select( c => c.Name ).ToHashSet() );
		if ( all ) Coverage( pak, vm );
	}

	// bp-plan <umap> [class...]: the map builder's preflight (KCensus.Plan): which placed actors run in the VM; default set: the PoC chain.
	public static void Plan( UnrealPak pak, string map, string[] classes )
	{
		var world = new WorldReader( pak, new UnrealPackage( pak, map ) ).Read();
		var set = (classes.Length > 0 ? classes : KCensus.DefaultClasses).ToHashSet( StringComparer.OrdinalIgnoreCase );
		var plan = KCensus.Plan( Vm( pak ), world, set, Console.WriteLine );
		Console.WriteLine( $"{world.Blueprints.Count} placed Blueprint actors; opt-in [{string.Join( ", ", set )}]; translated {plan.Count}: "
			+ string.Join( ", ", plan.Values.GroupBy( c => c.Name ).Select( g => $"{g.Count()} {g.Key}" ) ) );
		foreach ( var b in world.Blueprints.Where( b => plan.ContainsKey( b.Name ) ) )
		{
			Console.WriteLine( $"  {b.Class} {b.Name} #{b.Export} refs [{string.Join( ", ", b.Refs )}]" );
			// shapes and sounds the map seam builds for it (a solid box only on the actor's own object, when it blocks and binds no overlap)
			var sensors = plan[b.Name].Chain().SelectMany( c => c.Bindings ).Select( x => x.Component ).ToHashSet();
			foreach ( var p in b.Parts.Where( p => p.Extent != null || p.Sound != null ) )
				Console.WriteLine( $"    {p.Var} {p.Class}{(p.Extent is { } e ? $" extent {e[0]:0.#},{e[1]:0.#},{e[2]:0.#}{(sensors.Contains( p.Var ) ? " sensor" : p.Blocks ? " blocks" : "")}" : "")}{(p.Sound != null ? " sound " + p.Sound : "")} parent {p.Parent}" );
		}
	}

	// bp-cover [--bridge a,b] <umap>: one TSV row per placed Blueprint class (coverage planning): placed count, chain, then the
	//   census over the standard entries (what preflight gates on) and over every function in the chain except the construction
	//   script, which placed actors do not run (overlap BndEvts, timeline callbacks, custom and interface events), as missing
	//   keys with sites, unsupported opcodes and the entries the standard set skips. --bridge: what-if, counts those keys as
	//   bridged (e.g. lib_C.addHint) for this run only.
	public static void Cover( UnrealPak pak, string[] args )
	{
		var map = args[^1];
		for ( var i = 0; i < args.Length - 1; i++ ) if ( args[i] == "--bridge" ) KismetLib.BridgeKeys.UnionWith( args[++i].Split( ',' ) );
		var world = new WorldReader( pak, new UnrealPackage( pak, map ) ).Read();
		var vm = Vm( pak );
		vm.Log = _ => { };
		Console.WriteLine( "class\tpath\tplaced\tchain\tstd_missing\tstd_unsupported\tall_missing\tall_unsupported\textra_events\tengine\tfeatures" );
		var rows = new List<(IGrouping<string, WorldData.Blueprint> G, BpClass Cls, KCensus Std)>();
		foreach ( var g in world.Blueprints.GroupBy( b => b.ClassPath, StringComparer.OrdinalIgnoreCase ).OrderByDescending( g => g.Count() ) )
		{
			try { var cls = vm.Load( g.Key ); rows.Add( (g, cls, KCensus.Run( vm, cls, Array.Empty<string>() )) ); }
			catch ( Exception ex ) { Console.WriteLine( $"{g.First().Class}\t{g.Key}\t{g.Count()}\tUNREADABLE {ex.Message}\t\t\t\t\t\t" ); }
		}
		// a placed actor's construction script does not run in a cooked game (M2), so the full census skips it (after every
		// std census: parents are shared); the probe VM is throwaway
		foreach ( var row in rows ) foreach ( var k in row.Cls.Chain() ) k.FunctionExports.Remove( "UserConstructionScript" );
		foreach ( var (g, cls, std) in rows )
		{
			var name = g.First().Class;
			var events = cls.Chain().SelectMany( k => k.FunctionExports.Keys.Where( n => !n.StartsWith( "ExecuteUbergraph_" ) && (k.Function( n )?.Flags & 0x100000) == 0 ) ).Distinct(); // not FUNC_Delegate
			var full = KCensus.Run( vm, cls, events.Except( new[] { "genObj", "Enable Debug View" } ) ); // triggerBase's editor-only route view
			string Keys( KCensus c ) => string.Join( ",", c.Missing.Select( k => $"{k}x{c.Sites[k]}" ) );
			string Ops( KCensus c ) => string.Join( ",", c.Unsupported.Select( kv => $"{kv.Key}x{kv.Value}" ) );
			var chain = string.Join( "<", cls.Chain().Select( x => x.Name ) ) + "<" + cls.Chain().Last().NativeSuper;
			var extra = string.Join( ",", full.Entries.Except( std.Entries ) );
			var engine = string.Join( ",", full.Kind.Where( kv => kv.Value is "engine" or "noop" ).Select( kv => kv.Key ).Order() );
			// engine-driven entries the runtime must dispatch (no call site names them): timelines, component-bound and Receive* events
			var fns = cls.Chain().SelectMany( k => k.FunctionExports.Keys ).ToList();
			var features = fns.Where( n => n.EndsWith( "__UpdateFunc" ) || n.EndsWith( "__FinishedFunc" ) ).Select( n => n[..n.IndexOf( "__" )] ).Distinct().Select( t => "timeline:" + t )
				.Concat( fns.Where( n => n.StartsWith( "BndEvt__" ) ).Select( n => "bound:" + n.Split( "_K2Node_ComponentBoundEvent_" )[^1].Split( '_' )[1].Replace( "Signature", "" ) ).Distinct() )
				.Concat( fns.Where( n => n.StartsWith( "Receive" ) && n != "ReceiveBeginPlay" ).Distinct() )
				.Concat( full.Kind.Keys.Where( k => k is "KismetSystemLibrary.MoveComponentTo" or "KismetSystemLibrary.K2_SetTimerDelegate" or "KismetSystemLibrary.RetriggerableDelay" ) );
			Console.WriteLine( $"{name}\t{g.Key}\t{g.Count()}\t{chain}\t{Keys( std )}\t{Ops( std )}\t{Keys( full )}\t{Ops( full )}\t{extra}\t{engine}\t{string.Join( ",", features )}" );
		}
	}

	static void Print( KCensus c )
	{
		var chain = string.Join( " < ", c.Class.Chain().Select( x => x.Name ) ) + " < " + c.Class.Chain().Last().NativeSuper;
		Console.WriteLine( $"\n== {c.Class.Name} ({chain})" );
		Console.WriteLine( $"entries: {string.Join( ", ", c.Entries )}" );
		Console.WriteLine( $"reached: {c.Functions.Count} functions, {c.Statements} statements: {string.Join( ", ", c.Functions.OrderBy( f => f ) )}" );
		if ( c.Bound.Count > 0 ) Console.WriteLine( $"delegate-bound: {string.Join( ", ", c.Bound )}" );
		foreach ( var kind in new[] { "core", "engine", "noop", "bridge", "bp", "spawn", "noimpl", "actor", "dynamic", "hub", "missing" } )
		{
			var keys = c.Kind.Where( kv => kv.Value == kind ).Select( kv => kv.Key ).OrderBy( k => k ).ToList();
			if ( keys.Count > 0 ) Console.WriteLine( $"  {kind,-8} {keys.Count,3}: {string.Join( ", ", keys.Select( k => c.Sites[k] > 1 ? $"{k} x{c.Sites[k]}" : k ) )}" );
		}
		Console.WriteLine( $"  opcodes unsupported: {(c.Unsupported.Count == 0 ? "none" : string.Join( ", ", c.Unsupported.Select( kv => $"{kv.Key} x{kv.Value}" ) ))}" );
		var engine = c.Kind.Count( kv => kv.Value == "engine" );
		Console.WriteLine( c.Clean ? $"  verdict: CLEAN (runs once the {engine} engine shims exist)" : $"  verdict: BLOCKED ({c.Missing.Count()} missing, {c.Unsupported.Count} unsupported opcodes)" );
	}

	static void Placements( UnrealPak pak, string map, HashSet<string> classes )
	{
		var pkg = new UnrealPackage( pak, map );
		Console.WriteLine( $"\n== placements in {map}" );
		foreach ( var cls in classes )
		{
			var all = pkg.Exports.Where( e => e.ClassName == cls && !e.ObjectName.StartsWith( "Default__" ) ).ToList();
			var placed = all.Where( e => !e.ObjectName.Contains( "_GEN_VARIABLE_" ) ).ToList(); // the rest are child-actor templates
			var refs = new SortedDictionary<string, int>();
			foreach ( var e in placed )
				foreach ( var kv in PropertyReader.ReadTagged( pkg, pkg.ExportReader( e ) ) )
				{
					var key = kv.Value switch { bool b => $"{kv.Key}={b}", ObjectRef or List<object> => null, _ => kv.Key };
					if ( key != null ) refs[key] = refs.GetValueOrDefault( key ) + 1;
					foreach ( var r in kv.Value is List<object> l ? l.OfType<ObjectRef>() : kv.Value is ObjectRef one ? new[] { one } : Enumerable.Empty<ObjectRef>() )
					{
						key = $"{kv.Key} -> {(r.Index == 0 ? "None" : pkg.ClassName( r.Index ))}";
						refs[key] = refs.GetValueOrDefault( key ) + 1;
					}
				}
			Console.WriteLine( $"{cls}: {placed.Count} placed, {all.Count - placed.Count} child-actor templates (not listed)" );
			foreach ( var kv in refs.Where( kv => !kv.Key.Contains( "Component" ) ) ) Console.WriteLine( $"  {kv.Key}: {kv.Value}" );
		}
	}

	static IEnumerable<string> BlueprintPackages( UnrealPak pak ) =>
		pak.Files.Keys.Where( k => k.EndsWith( ".uasset" ) ).Select( k => k[..^7] ).Where( stem =>
		{
			try { return new UnrealPackage( pak, stem, headerOnly: true ).Exports.Any( e => e.ClassName == "BlueprintGeneratedClass" ); }
			catch { return false; }
		} ).Order();

	static void Coverage( UnrealPak pak, KismetVm vm )
	{
		int total = 0, coreOnly = 0, planned = 0, failed = 0, scripted = 0;
		var missingBy = new Dictionary<string, int>();
		foreach ( var stem in BlueprintPackages( pak ) )
		{
			BpClass cls;
			try { cls = vm.Load( stem ); } catch { failed++; continue; }
			total++;
			if ( cls.FunctionExports.Count == 0 ) continue; // data-only Blueprint: nothing to run
			scripted++;
			var keys = new HashSet<string>();
			var unsupported = false;
			void Walk( KExpr x )
			{
				if ( !KismetVm.Supported.Contains( x.Token ) ) unsupported = true;
				if ( x.Token is EExprToken.FinalFunction or EExprToken.LocalFinalFunction or EExprToken.CallMath )
				{
					var (key, package, _) = KismetVm.Callee( cls.Pkg, x.Obj );
					var kind = KCensus.Classify( vm, key, package );
					if ( kind is "missing" or "hub" or "engine" ) keys.Add( kind == "engine" ? "engine:" + key : key );
				}
				foreach ( var a in x.Args ) Walk( a );
			}
			foreach ( var name in cls.FunctionExports.Keys ) foreach ( var st in cls.Function( name ).Statements ) Walk( st );
			var missing = keys.Where( k => !k.StartsWith( "engine:" ) ).ToList();
			if ( !unsupported && missing.Count == 0 ) { planned++; if ( keys.Count == 0 ) coreOnly++; }
			foreach ( var k in missing ) missingBy[k] = missingBy.GetValueOrDefault( k ) + 1;
		}
		Console.WriteLine( $"\n== coverage (own Final/CallMath callees, not transitive): {total} Blueprint classes ({failed} failed to load), {scripted} with bytecode" );
		Console.WriteLine( $"  of those, core shims only: {coreOnly} ({100.0 * coreOnly / scripted:F1}%); core + planned engine/noop/bridge: {planned} ({100.0 * planned / scripted:F1}%)" );
		Console.WriteLine( $"  distinct missing callees: {missingBy.Count}; top 30 by classes blocked:" );
		foreach ( var kv in missingBy.OrderByDescending( kv => kv.Value ).Take( 30 ) ) Console.WriteLine( $"    {kv.Value,5}  {kv.Key}" );
	}

	public static void Callers( UnrealPak pak, string function )
	{
		var hits = 0;
		foreach ( var file in pak.Files.Keys.Where( k => k.EndsWith( ".uasset" ) || k.EndsWith( ".umap" ) ).Order() )
		{
			var stem = file[..file.LastIndexOf( '.' )];
			UnrealPackage pkg;
			try
			{
				if ( !new UnrealPackage( pak, stem, headerOnly: true ).Exports.Any( e => e.ClassName == "Function" ) ) continue;
				pkg = new UnrealPackage( pak, stem );
			}
			catch { continue; }
			foreach ( var e in pkg.Exports.Where( e => e.ClassName == "Function" ) )
			{
				KFunction f;
				try { f = KismetReader.ReadFunction( pkg, e ); } catch { continue; }
				void Walk( KExpr x )
				{
					var name = x.Token switch
					{
						EExprToken.VirtualFunction or EExprToken.LocalVirtualFunction => x.Name,
						EExprToken.FinalFunction or EExprToken.LocalFinalFunction or EExprToken.CallMath => pkg.ObjectName( x.Obj ),
						EExprToken.BindDelegate or EExprToken.InstanceDelegate => x.Name,
						_ => null,
					};
					if ( name == function ) { hits++; Console.WriteLine( $"{stem}:{f.Name}@{x.Offset} {x.Token}" ); }
					foreach ( var a in x.Args ) Walk( a );
				}
				foreach ( var st in f.Statements ) Walk( st );
			}
		}
		Console.WriteLine( $"{hits} call sites of {function}" );
	}
}
