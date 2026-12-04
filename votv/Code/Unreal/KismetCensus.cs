using System;
using System.Collections.Generic;
using System.Linq;

namespace Votv.Unreal;

/// <summary>
/// Static reachability census of one Blueprint class (plan section 3.7 preflight; probe bp-census prints it). Starting
/// from the live entry events, it follows calls into own, parent and other VotV Blueprints and sorts every callee:
/// core (KismetLib shim), engine / noop (host shim, M3), bridge (hub function answered in C#), bp (interpreted),
/// hub (a hub Blueprint without a bridge), actor (another actor's Blueprint function: covered by that class's census),
/// dynamic (call on an untyped or interface-typed object, resolved at run time),
/// noimpl (interface message the class does not implement: a no-op), missing (no shim).
/// </summary>
public sealed class KCensus
{
	public static readonly string[] StandardEntries =
		{ "UserConstructionScript", "ReceiveBeginPlay", "intComs_gamemodeBeginPlay", "actionOptionIndex", "lookAt", "runTrigger", "ReceiveTick",
			"ReceiveEndPlay", "ReceiveDestroyed", // KismetVm.Destroy (K2_DestroyActor) runs them
			"getKey", "processKeys", "intComs_gamemodePostKeys", // mainGamemode calls these three on every int_objects/int_coms actor at map start
			"getTriggerData", "loadTriggerData" }; // VotV's save path for triggers (triggerBase_C and its children)

	/// <summary>Component events the runtime dispatches (VotvKismet host overlap sensing); other bound delegates are reported missing.</summary>
	public static readonly HashSet<string> DispatchedDelegates = new() { "OnComponentBeginOverlap", "OnComponentEndOverlap" };

	/// <summary>
	/// The default opt-in set (docs/blueprint-translation.md, Coverage status): the PoC chain (switch, light root, ceiling
	/// lamps), doors (live A/B against VotvDoor), and the wine rack and Easter egg spots, which had no hand port. Keypads
	/// (passwordLock_C) stay hand-ported: their display is material parameters, which translated actors cannot show yet.
	/// </summary>
	public static readonly string[] DefaultClasses =
		{ "lightswitch_C", "trigger_lightRoot_C", "ceilingLamp_C", "door_C", "door_pryable_C", "winerack_C", "easterEggSpawn_C" };

	public BpClass Class;
	public readonly List<string> Entries = new();
	public readonly HashSet<string> Functions = new(); // "Owner.Function" reached
	public int Statements;
	public readonly SortedDictionary<string, int> Sites = new(); // callee key -> call sites
	public readonly Dictionary<string, string> Kind = new();
	public readonly SortedDictionary<string, int> Unsupported = new(); // opcode -> uses
	public readonly HashSet<string> Dynamic = new(); // function names called on other actors (entries for the whole set)
	public readonly HashSet<string> Bound = new(); // functions bound as delegates (entries of this class)

	public IEnumerable<string> Missing => Kind.Where( kv => kv.Value is "missing" or "hub" ).Select( kv => kv.Key ).OrderBy( k => k );
	public bool Clean => !Missing.Any() && Unsupported.Count == 0;

	public static string Classify( KismetVm vm, string key, string package )
	{
		if ( KismetLib.BridgeKeys.Contains( key ) ) return "bridge";
		if ( package != null ) return KismetLib.Hubs.Contains( key[..key.IndexOf( '.' )] ) ? "hub" : "bp";
		if ( vm.Natives.ContainsKey( key ) ) return "core";
		if ( KismetLib.EngineKeys.Contains( key ) ) return "engine";
		return KismetLib.NoopKeys.Contains( key ) ? "noop" : "missing";
	}

	/// <param name="placed">A placed actor's census: its construction script ran in the editor and never runs in a cooked game (M2), so it is no entry.</param>
	public static KCensus Run( KismetVm vm, BpClass cls, IEnumerable<string> extraEntries, bool placed = false )
	{
		var c = new KCensus { Class = cls };
		var queue = new Queue<(BpClass Owner, KFunction Fn, BpClass Self, int Entry)>();
		var queued = new HashSet<string>();
		var seen = new HashSet<(KFunction, int)>();
		void Enqueue( BpClass owner, KFunction fn, BpClass self, int entry )
		{
			if ( fn == null ) return;
			c.Functions.Add( owner.Name + "." + fn.Name );
			if ( queued.Add( $"{owner.Name}.{fn.Name}@{entry}/{self.Name}" ) ) queue.Enqueue( (owner, fn, self, entry) );
		}
		void Site( string key, string kind ) { c.Sites[key] = c.Sites.GetValueOrDefault( key ) + 1; c.Kind[key] = kind; }
		void Native( string nativeClass, string name )
		{
			for ( var t = nativeClass; t != null; t = KismetLib.NativeParents.GetValueOrDefault( t ) )
			{
				var kind = Classify( vm, t + "." + name, null );
				if ( kind != "missing" ) { Site( t + "." + name, kind ); return; }
			}
			Site( nativeClass + "." + name, "missing" );
		}
		void Other( string key, string kind, string name ) { Site( key, kind ); if ( kind is "actor" or "dynamic" ) c.Dynamic.Add( name ); }

		// Engine-driven entries the runtime dispatches: timeline Update/Finished/event functions and bound component events.
		var driven = new List<string>();
		foreach ( var k in cls.Chain() )
		{
			foreach ( var t in k.Timelines )
			{
				driven.AddRange( new[] { t.Update, t.Finished }.Concat( t.Events.Select( e => e.Function ) ).Where( f => !string.IsNullOrEmpty( f ) ) );
				if ( t.OtherTracks > 0 ) c.Unsupported["TimelineVectorTrack"] = c.Unsupported.GetValueOrDefault( "TimelineVectorTrack" ) + t.OtherTracks;
			}
			foreach ( var (component, del, fn) in k.Bindings )
				if ( DispatchedDelegates.Contains( del ) ) driven.Add( fn );
				else Site( $"bound {k.Name}.{component}.{del}", "missing" ); // not dispatched yet: visible, and blocks preflight
		}
		foreach ( var name in StandardEntries.Where( n => !placed || n != "UserConstructionScript" ).Concat( driven ).Concat( extraEntries ).Distinct() )
		{
			var (owner, fn) = cls.Find( name );
			if ( fn == null ) continue;
			c.Entries.Add( name );
			Enqueue( owner, fn, cls, -1 );
		}

		while ( queue.Count > 0 )
		{
			var (owner, fn, self, entry) = queue.Dequeue();
			var pkg = owner.Pkg;

			// The class a context expression points at: (name, package) from the declared type of a variable.
			(string Name, string Package) TypeOf( KExpr e )
			{
				if ( e.Token == EExprToken.InterfaceContext ) return TypeOf( e.Args[0] );
				KField field = null;
				var at = pkg;
				if ( e.Token is EExprToken.LocalVariable or EExprToken.LocalOutVariable ) field = fn.Props.FirstOrDefault( p => p.Name == e.Prop.Name );
				else if ( e.Token == EExprToken.InstanceVariable )
					foreach ( var k in self.Chain() )
						if ( (field = k.Class.Props.FirstOrDefault( p => p.Name == e.Prop.Name )) != null ) { at = k.Pkg; break; }
				if ( field == null || field.Ref == 0 || field.Type is not ("ObjectProperty" or "InterfaceProperty" or "WeakObjectProperty") ) return default;
				return (at.ObjectName( field.Ref ), field.Ref < 0 ? at.ImportPackagePath( field.Ref ) : at.Path);
			}

			void Walk( KExpr x, KExpr ctx )
			{
				if ( !KismetVm.Supported.Contains( x.Token ) ) c.Unsupported[x.Token.ToString()] = c.Unsupported.GetValueOrDefault( x.Token.ToString() ) + 1;
				var onSelf = ctx == null || ctx.Token == EExprToken.Self;
				switch ( x.Token )
				{
					case EExprToken.Context: case EExprToken.Context_FailSilent: case EExprToken.ClassContext:
						Walk( x.Args[0], ctx );
						Walk( x.Args[1], x.Args[0] );
						return;
					case EExprToken.FinalFunction: case EExprToken.LocalFinalFunction: case EExprToken.CallMath:
						{
							var (key, package, name) = KismetVm.Callee( pkg, x.Obj );
							var kind = Classify( vm, key, package );
							var isStatic = x.Token == EExprToken.CallMath || ctx?.Token == EExprToken.ObjectConst;
							if ( kind == "hub" && onSelf && !isStatic ) kind = "bp"; // a hub's census follows its own calls
							if ( kind == "bp" && !onSelf && !isStatic ) kind = "actor"; // another actor's function: checked in its own census
							Other( key, kind, name );
							if ( kind == "bp" )
							{
								var target = vm.Load( package );
								var ug = name.StartsWith( "ExecuteUbergraph_" ) && x.Args.Length > 0 && x.Args[0].Token == EExprToken.IntConst ? x.Args[0].Int : -1;
								Enqueue( target, target.Function( name ), isStatic ? target : self, ug );
							}
							if ( key is "KismetSystemLibrary.Delay" or "KismetSystemLibrary.RetriggerableDelay" && x.Args[2].Token == EExprToken.StructConst )
								Enqueue( owner, owner.Function( x.Args[2].Args[2].Name ), self, x.Args[2].Args[0].Int ); // latent resume
							// literal spawn targets, listed as their own kind: the host routes or runs them (VotvKismet.Spawn), else counts them unbound
							if ( key == "GameplayStatics.BeginDeferredActorSpawnFromClass" && x.Args.Length > 1 && x.Args[1].Token == EExprToken.ObjectConst )
								Site( "spawn " + pkg.ObjectName( x.Args[1].Obj ), "spawn" );
							break;
						}
					case EExprToken.VirtualFunction: case EExprToken.LocalVirtualFunction:
						{
							BpClass target = null;
							string native = null;
							if ( onSelf ) target = self;
							else if ( ctx.Token == EExprToken.ObjectConst )
							{
								var path = ctx.Obj < 0 ? pkg.ImportPackagePath( ctx.Obj ) : pkg.Path;
								if ( path != null && path.StartsWith( "/Game/" ) ) target = vm.Load( path ); else native = pkg.ClassName( ctx.Obj );
							}
							else
							{
								var (type, package) = TypeOf( ctx );
								if ( type == null ) { Other( "?." + x.Name, "dynamic", x.Name ); break; }
								if ( package == null || package.StartsWith( "/Script/" ) ) native = type;
								else
								{
									var k = vm.Load( package );
									if ( k.Chain().Last().NativeSuper == "Interface" ) { Other( type + "." + x.Name, "dynamic", x.Name ); break; }
									var (o2, f2) = k.Find( x.Name );
									if ( f2 == null ) native = k.Chain().Last().NativeSuper;
									else { var key2 = o2.Name + "." + x.Name; Other( key2, Classify( vm, key2, package ) == "bp" ? "actor" : Classify( vm, key2, package ), x.Name ); break; }
								}
							}
							if ( native != null ) { Native( native, x.Name ); break; }
							var (o, f) = target.Find( x.Name );
							if ( f == null ) { if ( target.Chain().Last().NativeSuper == "Interface" ) Site( target.Name + "." + x.Name, "noimpl" ); else Native( target.Chain().Last().NativeSuper, x.Name ); break; }
							var key = o.Name + "." + x.Name;
							var kind = Classify( vm, key, o.Pkg.Path );
							if ( kind == "hub" && onSelf ) kind = "bp";
							Site( key, kind );
							if ( kind == "bp" ) Enqueue( o, f, target, -1 );
							break;
						}
					case EExprToken.BindDelegate: case EExprToken.InstanceDelegate:
						if ( x.Token == EExprToken.InstanceDelegate || x.Args[1].Token == EExprToken.Self )
						{
							c.Bound.Add( x.Name );
							var (o, f) = self.Find( x.Name );
							Enqueue( o, f, self, -1 );
						}
						break;
				}
				foreach ( var a in x.Args ) Walk( a, null ); // call arguments are evaluated in the caller's object
			}

			// Control-flow walk from the entry: both arms of a branch, pushed flow addresses, editor-only branches pruned.
			var falseLocals = fn.Statements.Where( st => st.Token is EExprToken.Let or EExprToken.LetBool && st.Args[0].Token == EExprToken.LocalVariable && CallKey( pkg, st.Args[1] ) is { } k && KismetLib.ConstFalse.Contains( k ) )
				.Select( st => st.Args[0].Prop.Name ).ToHashSet();
			bool False( KExpr e ) => e.Token == EExprToken.False || e.Token == EExprToken.LocalVariable && falseLocals.Contains( e.Prop.Name )
				|| e.Token == EExprToken.InstanceVariable && KismetLib.DebugVars.Contains( e.Prop.Name );
			int At( int offset ) => fn.StatementAt.TryGetValue( offset, out var i ) ? i : fn.Statements.Length;
			var work = new Stack<int>();
			work.Push( entry >= 0 && fn.Name.StartsWith( "ExecuteUbergraph_" ) ? At( entry ) : 0 ); // past the "goto *EntryPoint" prologue
			while ( work.Count > 0 )
			{
				var i = work.Pop();
				while ( i < fn.Statements.Length && seen.Add( (fn, i) ) )
				{
					var st = fn.Statements[i];
					c.Statements++;
					Walk( st, null );
					switch ( st.Token )
					{
						case EExprToken.Jump: i = At( st.Int ); continue;
						case EExprToken.JumpIfNot:
							if ( False( st.Args[0] ) ) { i = At( st.Int ); continue; }
							if ( st.Args[0].Token != EExprToken.True ) work.Push( At( st.Int ) );
							i++; continue;
						case EExprToken.ComputedJump:
							if ( entry >= 0 ) { i = At( entry ); continue; }
							for ( var j = 0; j < fn.Statements.Length; j++ ) work.Push( j ); // unknown entry: everything
							i = fn.Statements.Length; continue;
						case EExprToken.PushExecutionFlow: work.Push( At( st.Int ) ); i++; continue;
						case EExprToken.PopExecutionFlowIfNot: if ( False( st.Args[0] ) ) i = fn.Statements.Length; else i++; continue;
						case EExprToken.PopExecutionFlow: case EExprToken.Return: case EExprToken.EndOfScript: i = fn.Statements.Length; continue;
						default: i++; continue;
					}
				}
			}
		}
		return c;
	}

	static string CallKey( UnrealPackage pkg, KExpr e )
	{
		if ( e.Token is EExprToken.Context or EExprToken.Context_FailSilent ) e = e.Args[1];
		return e.Token is EExprToken.FinalFunction or EExprToken.LocalFinalFunction or EExprToken.CallMath ? KismetVm.Callee( pkg, e.Obj ).Key : null;
	}

	/// <summary>
	/// Map preflight (plan section 3.7): which placed actors run in the VM, as actor name to class. A class is opted in when
	/// it or a Blueprint parent is named in <paramref name="optIn"/> (so a light root's lightOut_ceil_C lamps follow
	/// ceilingLamp_C); it passes when it loads and its census within the opted-in set is clean. One log line per failing
	/// class names what is missing. Fallback spreads along object references both ways, so a switch, its root and their
	/// lamps never run half translated. Uses only the pak, so host and clients decide alike.
	/// </summary>
	public static Dictionary<string, BpClass> Plan( KismetVm vm, WorldData world, ICollection<string> optIn, Action<string> log )
	{
		var result = new Dictionary<string, BpClass>( StringComparer.OrdinalIgnoreCase );
		if ( optIn.Count == 0 ) return result;
		var byName = new Dictionary<string, WorldData.Blueprint>( StringComparer.OrdinalIgnoreCase );
		foreach ( var b in world.Blueprints ) byName.TryAdd( b.Name, b );
		// Named classes plus the classes their actors reference: subclasses of a named class are found there.
		var candidates = world.Blueprints.Where( b => optIn.Contains( b.Class ) )
			.SelectMany( b => b.Refs.Select( r => byName.GetValueOrDefault( r ) ).Append( b ) ).Where( b => b != null )
			.GroupBy( b => b.ClassPath, StringComparer.OrdinalIgnoreCase ).Select( g => g.First() ).ToList();
		var classes = new Dictionary<string, BpClass>( StringComparer.OrdinalIgnoreCase ); // class path -> opted-in class
		var failed = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var b in candidates )
		{
			try { if ( vm.Load( b.ClassPath ) is var c && c.Chain().Any( k => optIn.Contains( k.Name ) ) ) classes[b.ClassPath] = c; }
			catch ( Exception ex )
			{
				if ( !optIn.Contains( b.Class ) ) continue; // an unreadable referenced class is simply not opted in
				failed.Add( b.ClassPath );
				log( $"[kismet] {b.Class}: preflight failed, class unreadable ({ex.Message}); hand port kept" );
			}
		}
		try
		{
			foreach ( var c in RunSet( vm, classes.Values.ToList(), Array.Empty<string>(), placed: true ) )
				if ( !c.Clean && failed.Add( c.Class.Path ) )
					log( $"[kismet] {c.Class.Name}: preflight failed, missing {string.Join( ", ", c.Missing.Concat( c.Unsupported.Keys.Select( k => "opcode " + k ) ) )}; hand port kept" );
		}
		catch ( Exception ex )
		{
			failed.UnionWith( classes.Keys );
			log( $"[kismet] preflight failed to decode ({ex.Message}); hand ports kept" );
		}

		var actors = world.Blueprints.Where( b => classes.ContainsKey( b.ClassPath ) || failed.Contains( b.ClassPath ) ).ToList();
		var opted = actors.Select( b => b.Name ).ToHashSet( StringComparer.OrdinalIgnoreCase );
		var bad = actors.Where( b => failed.Contains( b.ClassPath ) ).Select( b => b.Name ).ToHashSet( StringComparer.OrdinalIgnoreCase );
		for ( var grew = bad.Count > 0; grew; )
		{
			grew = false;
			foreach ( var b in actors )
				foreach ( var r in b.Refs.Where( opted.Contains ) )
					if ( bad.Contains( b.Name ) != bad.Contains( r ) ) { bad.Add( b.Name ); bad.Add( r ); grew = true; }
		}
		foreach ( var b in actors ) if ( !bad.Contains( b.Name ) ) result[b.Name] = classes[b.ClassPath];
		var linked = bad.Count( n => !failed.Contains( byName[n].ClassPath ) );
		if ( linked > 0 ) log( $"[kismet] {linked} actor(s) of passing classes keep their hand ports: they are linked to a failed one" );
		// shortcut: references to actors outside the set (a root's ambientLight_C fills) resolve to inert objects, calls on them do nothing; add a bridge or opt the class in when one matters
		var outside = result.Keys.SelectMany( n => byName[n].Refs ).Where( r => byName.ContainsKey( r ) && !result.ContainsKey( r ) && !bad.Contains( r ) )
			.Select( r => byName[r].Class ).Distinct().Order().ToList();
		if ( outside.Count > 0 ) log( $"[kismet] translated actors reference untranslated {string.Join( ", ", outside )} (calls on them do nothing)" );
		return result;
	}

	/// <summary>
	/// Census of a set of classes that call each other: a function name one class calls on another actor becomes an
	/// entry for every class in the set, until no new names appear.
	/// </summary>
	public static List<KCensus> RunSet( KismetVm vm, IList<BpClass> classes, IEnumerable<string> extraEntries, bool placed = false )
	{
		var extra = extraEntries.ToList();
		var results = classes.Select( cls => Run( vm, cls, extra, placed ) ).ToList();
		while ( true )
		{
			// names each class calls on other actors become entries of the other classes in the set
			var next = classes.Select( ( cls, i ) => Run( vm, cls, extra.Concat( results.Where( ( _, j ) => j != i ).SelectMany( r => r.Dynamic ) ), placed ) ).ToList();
			if ( next.Select( r => r.Entries.Count ).SequenceEqual( results.Select( r => r.Entries.Count ) ) ) return next;
			results = next;
		}
	}
}
