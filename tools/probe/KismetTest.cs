using Votv.Unreal;

// kismet-test: runs the PoC Blueprints (lightswitch_C, trigger_lightRoot_C, ceilingLamp_C, ambientLight_C) headless from
// the pak against recording fakes: engine shims record their calls, a gamemode bridge answers lib_C.getMainGamemode,
// and components are plain KObjects named after their SCS variables. Exit code = number of failed checks.
static class KismetTest
{
	const string Switch = "VotV/Content/objects/lightswitch", Root = "VotV/Content/objects/triggers/trigger_lightRoot",
		Lamp = "VotV/Content/objects/ceilingLamp", Amb = "VotV/Content/objects/ambientLight";

	static int _failed;

	static void Check( string name, bool ok, string detail = "" )
	{
		if ( !ok ) _failed++;
		Console.WriteLine( $"{(ok ? "PASS" : "FAIL")} {name}{(ok || detail == "" ? "" : ": " + detail)}" );
	}

	sealed class World
	{
		public readonly KismetVm Vm;
		public readonly List<string> Calls = new(); // every native/bridge call, "Key(args)"
		public readonly KObject Gamemode = new() { Name = "gamemode", ClassName = "mainGamemode_C" };

		public World( UnrealPak pak )
		{
			Vm = new KismetVm( p => new UnrealPackage( pak, p ) ) { Rng = new Random( 1 ), Log = s => Console.WriteLine( "  log " + s ) };
			Vm.Trace = s => { if ( !s.Contains( "ExecuteUbergraph" ) ) Calls.Add( s ); };
			foreach ( var key in KismetLib.EngineKeys.Concat( KismetLib.NoopKeys ) )
				Vm.Natives[key] = c => key switch { "Actor.IsChildActor" => false, "SceneComponent.K2_GetComponentLocation" => new float[3], _ => null };
			Vm.Natives["lib_C.getMainGamemode"] = c => { c.Out( 1, Gamemode ); return null; };
			foreach ( var v in new[] { "keyObj_key", "keyObj_obj", "allCeilingLights" } ) Gamemode.Vars[v] = new List<object>();
			Gamemode.Vars["powerChanged"] = new List<KDelegate>();
			Gamemode.Vars["usesp_light"] = true; // base light power on (VotvKismet mirrors VotvReceiver.LightingOn)
			Gamemode.Methods = new()
			{
				// mainGamemode_C.getObjectFromKey: the registry lib_C.assignKey fills
				["getObjectFromKey"] = c =>
				{
					var i = ((List<object>)Gamemode.Vars["keyObj_key"]).FindIndex( k => KismetVm.Same( k, c.Args[0] ) );
					c.Out( 1, i >= 0 ? ((List<object>)Gamemode.Vars["keyObj_obj"])[i] : null );
					return null;
				},
			};
		}

		public BpInstance Spawn( string path, string name )
		{
			var cls = Vm.Load( path );
			var inst = Vm.Spawn( cls, name );
			Vm.AttachComponents( inst, ( v, type ) => new KObject { Name = $"{name}.{v}", ClassName = type } );
			return inst;
		}

		/// <summary>Fake actor that records calls to the given function names.</summary>
		public KObject Fake( string name, string cls, params string[] functions )
		{
			var o = new KObject { Name = name, ClassName = cls, Also = new[] { "int_ttrigger_C", "int_objects_C", "Actor" }, Methods = new() };
			foreach ( var f in functions ) o.Methods[f] = _ => null;
			return o;
		}

		public List<string> Take() { var l = Calls.ToList(); Calls.Clear(); return l; }
	}

	/// <summary>KCensus.Plan: a class that fails preflight takes every actor linked to it by references back to the hand ports.</summary>
	static void Preflight( UnrealPak pak )
	{
		WorldData.Blueprint B( string name, string cls, string path, params string[] refs ) => new() { Name = name, Class = cls, ClassPath = path, Refs = refs.ToList() };
		var world = new WorldData();
		world.Blueprints.AddRange( new[]
		{
			B( "sw", "lightswitch_C", Switch, "root" ), B( "root", "trigger_lightRoot_C", "VotV/Content/missing/root", "lamp" ), B( "lamp", "ceilingLamp_C", Lamp ),
			B( "sw2", "lightswitch_C", Switch, "root2" ), B( "root2", "trigger_lightRoot_C", Root, "lamp2", "amb" ), B( "lamp2", "ceilingLamp_C", Lamp ), B( "amb", "ambientLight_C", Amb ),
		} );
		var log = new List<string>();
		var plan = KCensus.Plan( new World( pak ).Vm, world, KCensus.DefaultClasses.ToHashSet(), log.Add );
		Check( "preflight: an unreadable root drops its switch and lamp; the other room and nothing outside the set translate",
			string.Join( ",", plan.Keys.Order() ) == "lamp2,root2,sw2" && log.Any( l => l.Contains( "trigger_lightRoot_C: preflight failed" ) ) && log.Any( l => l.Contains( "2 actor(s)" ) ),
			string.Join( ",", plan.Keys ) + " | " + string.Join( " | ", log ) );
	}

	static int IndexOf( List<string> calls, string prefix, int from = 0 )
	{
		for ( var i = from; i >= 0 && i < calls.Count; i++ ) if ( calls[i].Contains( prefix ) ) return i;
		return -1;
	}

	public static int Run( UnrealPak pak )
	{
		_failed = 0;
		SwitchPress( pak );
		RootRunTrigger( pak );
		RootFlick( pak );
		Chain( pak );
		Semantics( pak );
		Preflight( pak );
		B1Math();
		Doors( pak );
		TimelineBounds( pak );
		B2( pak );
		B3( pak );
		B4( pak );
		Console.WriteLine( _failed == 0 ? "kismet-test: all checks passed" : $"kismet-test: {_failed} checks failed" );
		return _failed;
	}

	// VM semantics the PoC chain does not reach: vector members, timer replacement, native cast chain, fault attribution.
	static void Semantics( UnrealPak pak )
	{
		var v = new[] { 1f, 2f, 3f };
		KRef.Member( v, "Y" ).Set( 5 );
		var t = new float[] { 0, 0, 0, 1, 4, 5, 6, 1, 1, 1 };
		Check( "struct member refs on float[] (Vector.Y write, Transform.Translation read)", v[1] == 5f && KRef.Member( t, "Translation" ).Get() is float[] { Length: 3 } tr && tr[2] == 6f && KRef.Member( v, "W" ) == null );

		var w = new World( pak );
		var sw = w.Spawn( Switch, "switch" );
		var d = new KDelegate { Target = sw, Function = "use" };
		w.Vm.SetTimer( d, 1, true );
		w.Vm.SetTimer( new KDelegate { Target = sw, Function = "use" }, 2, false );
		var one = w.Vm.Pending == 1 && w.Vm.Latents.Single().Due == 2;
		Check( "K2_SetTimerDelegate replaces the delegate's timer; time 0 clears it", one && w.Vm.SetTimer( d, 0, false ) == 0 && w.Vm.Pending == 0 );
		Check( "Blueprint IsA walks the native parents (lightswitch_C is an Actor and an Object)", sw.IsA( "Actor" ) && sw.IsA( "Object" ) && !sw.IsA( "Pawn" ) );

		// a throwing call inside lightRoot's frame faults lightRoot, not the switch whose press reached it
		var (w2, root, lamps) = RootWithFakes( pak );
		var sw2 = w2.Spawn( Switch, "switch" );
		sw2.Vars["objects"] = new List<object> { root };
		root.Vars["active"] = true;
		lamps[0].Methods["setActive"] = _ => throw new InvalidOperationException( "test" );
		w2.Vm.Call( sw2, "actionOptionIndex", null, new PropertyBag(), (byte)0, null );
		Check( "an exception faults the instance whose bytecode ran (root), not the caller (switch)", root.Faulted && !sw2.Faulted );
	}

	// lightswitch: UCS fills @objects[0] from @trigger; actionOptionIndex flips @a and calls the root, the click and the mesh.
	static void SwitchPress( UnrealPak pak )
	{
		var w = new World( pak );
		var root = w.Fake( "root", "trigger_lightRoot_C", "runTrigger" );
		var sw = w.Spawn( Switch, "switch" );
		sw.Vars["trigger"] = root;
		w.Vm.Call( sw, "UserConstructionScript" );
		Check( "lightswitch UCS sets @objects[0] = @trigger", sw.Vars["objects"] is List<object> { Count: > 0 } o && o[0] == root );
		w.Vm.Call( sw, "ReceiveBeginPlay" );
		Check( "lightswitch BeginPlay sets @gamemode through the bridge", sw.Vars["gamemode"] == w.Gamemode );
		var look = w.Vm.Call( sw, "lookAt", null, new PropertyBag() );
		Check( "lightswitch lookAt text is 'Toggle lights'", look?["text"] as string == "Toggle lights", KismetVm.Show( look?.GetValueOrDefault( "text" ) ) );

		// VotvKismet.Use sends options_enum[option] as the action, as mainPlayer.useSelectedAction does
		var opts = w.Vm.Call( sw, "getActionOptions", null, null, sw, (byte)0 )?.GetValueOrDefault( "options_enum" ) as List<object>;
		Check( "lightswitch getActionOptions offers one action, enum value 4", opts is { Count: 1 } && KismetVm.I( opts[0] ) == 4, KismetVm.Show( opts ) );

		var a0 = KismetVm.B( sw.Vars["a"] );
		w.Take();
		w.Vm.Call( sw, "actionOptionIndex", null, new PropertyBag(), (byte)0, null );
		var calls = w.Take();
		Console.WriteLine( "  trace: " + string.Join( " -> ", calls ) );
		Check( "press flips @a", KismetVm.B( sw.Vars["a"] ) == !a0 );
		var get = IndexOf( calls, "KismetArrayLibrary.Array_Get" );
		var run = IndexOf( calls, "runTrigger(switch, 0)", get );
		var snd = IndexOf( calls, "GameplayStatics.PlaySound2D(switch, lightswitch", run );
		var mesh = IndexOf( calls, $"StaticMeshComponent.SetStaticMesh({(a0 ? "lswitch_off" : "lswitch_on")})", snd );
		Check( "press order Array_Get -> runTrigger(self,0) -> PlaySound2D(lightswitch) -> SetStaticMesh", get >= 0 && run > get && snd > run && mesh > snd, string.Join( " | ", calls ) );
		w.Vm.Call( sw, "actionOptionIndex", null, new PropertyBag(), (byte)0, null );
		Check( "second press restores @a and the mesh", KismetVm.B( sw.Vars["a"] ) == a0 && w.Take().Any( c => c.Contains( a0 ? "lswitch_on" : "lswitch_off" ) ) );
	}

	static (World, BpInstance, KObject[]) RootWithFakes( UnrealPak pak )
	{
		var w = new World( pak );
		var root = w.Spawn( Root, "root" );
		var lamps = new[] { w.Fake( "lampA", "ceilingLamp_C", "setActive" ), w.Fake( "lampB", "ceilingLamp_C", "setActive" ), w.Fake( "amb", "ambientLight_C", "setActive" ) };
		root.Vars["lights"] = new List<object> { lamps[0], lamps[1] };
		root.Vars["ambs"] = new List<object> { lamps[2] };
		return (w, root, lamps);
	}

	static List<string> SetActives( List<string> calls, string lamp ) => calls.Where( c => c.StartsWith( "setActive(" ) && c.Contains( lamp ) ).ToList();

	// lightRoot runTrigger(owner, 0): toggles @isActive (gated by @active) and calls setActive(@isActive) on every lamp.
	static void RootRunTrigger( UnrealPak pak )
	{
		var (w, root, lamps) = RootWithFakes( pak );
		// setActive on the fakes records "setActive(<bool>)"; tag the target so lamps can be told apart
		foreach ( var l in lamps ) { var name = l.Name; l.Methods["setActive"] = c => { w.Calls.Add( $"setActive({name}, {KismetVm.Show( c.Args[0] )})" ); return null; }; }
		Console.WriteLine( $"  lightRoot CDO: isActive={KismetVm.Show( root.Vars["isActive"] )} active={KismetVm.Show( root.Vars["active"] )} buffIsActive={KismetVm.Show( root.Vars["buffIsActive"] )}" );
		root.Vars["active"] = true;
		root.Vars["isActive"] = true;
		w.Take();
		w.Vm.Call( root, "runTrigger", null, 0 );
		var calls = w.Take();
		Check( "lightRoot runTrigger(0) toggles @isActive", KismetVm.B( root.Vars["isActive"] ) == false );
		Check( "lightRoot runTrigger(0) reaches setActive(false) on all 3 fake lamps", lamps.All( l => calls.Contains( $"setActive({l.Name}, false)" ) ), string.Join( " | ", calls ) );
		root.Vars["active"] = false;
		w.Vm.Call( root, "runTrigger", null, 0 );
		Check( "lightRoot runTrigger(0) is ignored while @active is false", KismetVm.B( root.Vars["isActive"] ) == false && !w.Take().Any( c => c.StartsWith( "setActive(" ) ) );
		w.Vm.Call( root, "runTrigger", null, 1 );
		Check( "lightRoot runTrigger(1) forces on", KismetVm.B( root.Vars["isActive"] ) && w.Take().Count( c => c.EndsWith( ", true)" ) ) == 3 );
	}

	// flick: lights off, Delay(0.02-0.1) resuming at 88 (lights back), then 1-4 more pulses via Delay resuming at 1092.
	static void RootFlick( UnrealPak pak )
	{
		var (w, root, lamps) = RootWithFakes( pak );
		var log = new List<(string Lamp, bool On)>();
		foreach ( var l in lamps ) { var name = l.Name; l.Methods["setActive"] = c => { log.Add( (name, KismetVm.B( c.Args[0] )) ); return null; }; }
		root.Vars["isActive"] = true;
		w.Vm.Call( root, "flick" );
		var first = w.Vm.Latents.ToList();
		Check( "flick turns lamps off and schedules Delay resuming at 88", log.Count == 3 && log.All( x => !x.On ) && first.Count == 1 && first[0].Linkage == 88, string.Join( ",", first.Select( l => l.Linkage ) ) );
		var linkages = new List<int> { first[0].Linkage };
		for ( var i = 0; i < 100 && w.Vm.Pending > 0; i++ )
		{
			w.Vm.Advance( 0.05 );
			linkages.AddRange( w.Vm.Latents.Select( l => l.Linkage ) );
		}
		var offPulses = log.Count( x => x.Lamp == "lampA" && !x.On );
		Console.WriteLine( $"  flick: {offPulses} off pulses, latent linkages {string.Join( ",", linkages.Distinct() )}, settled at t={w.Vm.Now:0.00}s" );
		Check( "flick uses Delays with linkages 88 and 1092 only", linkages.Distinct().OrderBy( x => x ).SequenceEqual( new[] { 88, 1092 } ) || linkages.Distinct().SequenceEqual( new[] { 88 } ) );
		Check( "flick settles (no pending latents) with every lamp back on", w.Vm.Pending == 0 && lamps.All( l => log.Last( x => x.Lamp == l.Name ).On ) );
		Check( "flick pulses 1-5 times", offPulses >= 1 && offPulses <= 5, offPulses.ToString() );
	}

	// lightRoot's construction script (runtime-spawned actors only; a placed actor's UCS ran in the editor and its
	// results are saved in the map): collects the lamps' keys through getKey -> lib_C.assignKey.
	static void RootConstruction( UnrealPak pak )
	{
		var w = new World( pak );
		var root = w.Spawn( Root, "root" );
		var lampA = w.Spawn( Lamp, "lampA" );
		var lampB = w.Spawn( Lamp, "lampB" );
		lampA.Vars["key"] = "lampA_key"; // lampB keeps None: assignKey generates one (lib_C.generateRandomKey)
		root.Vars["lights"] = new List<object> { lampA, lampB };
		w.Vm.Call( root, "UserConstructionScript" );
		Check( "lightRoot UCS collects lamp keys through getKey", root.Vars["lights_keys"] is List<object> { Count: 2 } k && KismetVm.Same( k[0], "lampA_key" ) && k[1] is string s && s.Length == 22, KismetVm.Show( root.Vars["lights_keys"] ) );
		Check( "assignKey registers both lamps with the gamemode", ((List<object>)w.Gamemode.Vars["keyObj_obj"]).Count == 2 );
	}

	// The real chain from the pak, seeded the way untitled_1 stores it (refs plus keys), then the gamemode's start
	// sequence: BeginPlay, gamemodeBeginPlay, getKey on all, processKeys on all.
	static void Chain( UnrealPak pak )
	{
		RootConstruction( pak );
		var w = new World( pak );
		var sw = w.Spawn( Switch, "switch" );
		var root = w.Spawn( Root, "root" );
		var lampA = w.Spawn( Lamp, "lampA" );
		var lampB = w.Spawn( Lamp, "lampB" );
		var amb = w.Spawn( Amb, "amb" );
		(lampA.Vars["key"], lampB.Vars["key"], amb.Vars["key"], root.Vars["key"], sw.Vars["key"]) = ("kA", "kB", "kAmb", "kRoot", "kSwitch");
		sw.Vars["trigger"] = root;
		sw.Vars["objects"] = new List<object> { root };
		sw.Vars["objects_keys"] = new List<object> { "kRoot" };
		root.Vars["lights"] = new List<object> { lampA, lampB };
		root.Vars["lights_keys"] = new List<object> { "kA", "kB" };
		root.Vars["ambs"] = new List<object> { amb };
		root.Vars["ambs_keys"] = new List<object> { "kAmb" };
		var all = new[] { (KObject)lampA, lampB, amb, root, sw };
		foreach ( var a in all ) w.Vm.Call( a, "ReceiveBeginPlay" );
		foreach ( var a in all ) w.Vm.Call( a, "intComs_gamemodeBeginPlay" );
		w.Vm.Advance( 0 );
		w.Vm.Advance( 0.016 ); // Delay(0) resumes
		Check( "ceilingLamp BeginPlay registers in allCeilingLights and binds powerChanged", ((List<object>)w.Gamemode.Vars["allCeilingLights"]).Count == 2 && ((List<KDelegate>)w.Gamemode.Vars["powerChanged"]).Count == 2 );
		Check( "setLightRoots points each lamp at its root", lampA.Vars["belongsToRoot"] == root && lampB.Vars["belongsToRoot"] == root );
		foreach ( var a in all ) w.Vm.Call( a, "getKey" );
		foreach ( var a in all ) w.Vm.Call( a, "processKeys" );
		w.Vm.Advance( 0.3 ); // loadAft: Delay 0.2, then @isActive = @buffIsActive and updLig
		var lights = (List<object>)root.Vars["lights"];
		Console.WriteLine( $"  after getKey + processKeys + loadAft: root isActive={KismetVm.Show( root.Vars["isActive"] )}, @lights {KismetVm.Show( lights )}, switch @objects {KismetVm.Show( sw.Vars["objects"] )}" );
		Check( "processKeys rebuilds @objects and appends @lights from keys (VotV keeps the duplicates)", lights.Count == 4 && lights.Distinct().Count() == 2 && sw.Vars["objects"] is List<object> { Count: 1 } o && o[0] == root );

		var before = KismetVm.B( root.Vars["isActive"] );
		var state = before ? "false" : "true";
		w.Take();
		w.Vm.Call( sw, "actionOptionIndex", null, new PropertyBag(), (byte)0, null );
		var calls = w.Take();
		Console.WriteLine( "  press trace: " + string.Join( " -> ", calls.Where( c => !c.StartsWith( "Kismet" ) ) ) );
		Check( $"press turns both lamps {(before ? "off" : "on")}", KismetVm.B( lampA.Vars["isActive"] ) == !before && KismetVm.B( lampB.Vars["isActive"] ) == !before );
		Check( $"press sets lamp PointLight visibility {state}", calls.Count( c => c.StartsWith( $"SceneComponent.SetVisibility({state}, true)" ) ) >= 2, string.Join( " | ", calls ) );
		Check( $"press swaps lamp material to inst_lightInt_{(before ? "off" : "on")}", calls.Count( c => c.Contains( $"SetMaterial(0, inst_lightInt_{(before ? "off" : "on")})" ) ) >= 2 );
		Check( "press toggles the ambientLight (RectLight visibility)", calls.Contains( "ambientLight_C.setActive(" + state + ")" ) && calls.Any( c => c.StartsWith( $"SceneComponent.SetVisibility({state}, false)" ) ) );
		Check( "press does not flicker (no latent scheduled)", w.Vm.Pending == 0 );

		// base power loss: the bound powerChanged -> off() -> random Delay -> lamp off with a spark
		foreach ( var d in ((List<KDelegate>)w.Gamemode.Vars["powerChanged"]).ToList() ) w.Vm.Call( d.Target, d.Function, true, true, true, true, false );
		w.Vm.Advance( 1.1 );
		calls = w.Take();
		Check( "powerChanged(light=false) turns both lamps off with a spark", calls.Count( c => c.StartsWith( "GameplayStatics.PlaySoundAtLocation" ) ) == 2 && !KismetVm.B( lampA.Vars["isActive"] ) && !KismetVm.B( lampB.Vars["isActive"] ), string.Join( " | ", calls ) );
		Check( "no faults, no Accessed None, no unbound natives", all.OfType<BpInstance>().All( a => !a.Faulted ) && w.Vm.AccessedNone == 0 && w.Vm.Unbound.Count == 0,
			$"none {w.Vm.AccessedNone}, unbound {string.Join( ",", w.Vm.Unbound.Keys )}" );
	}

	const string Door = "VotV/Content/objects/door", Pry = "VotV/Content/objects/door_pryable";

	static bool Near( float a, float b, float eps = 1e-3f ) => MathF.Abs( a - b ) <= eps;
	static bool Near( float[] a, params float[] b ) => a != null && a.Length >= b.Length && b.Select( ( x, i ) => Near( a[i], x ) ).All( ok => ok );

	/// <summary>Batch 1 pure shims, called the way the bytecode calls them (KCall with arguments, out params through Exprs).</summary>
	static void B1Math()
	{
		var vm = new KismetVm( _ => throw new InvalidOperationException() );
		object M( string key, params object[] args ) => vm.Natives[key]( new KCall { Vm = vm, Key = key, Args = args } );
		object K( string fn, params object[] args ) => M( "KismetMathLibrary." + fn, args );
		float[] a = { 1, 2, 3 }, b = { 4, -2, 0.5f };
		Check( "vector math: Add, Subtract, Multiply_VectorFloat, Dot, VSize, Vector_Distance",
			Near( (float[])K( "Add_VectorVector", a, b ), 5, 0, 3.5f ) && Near( (float[])K( "Subtract_VectorVector", a, b ), -3, 4, 2.5f )
			&& Near( (float[])K( "Multiply_VectorFloat", a, -2f ), -2, -4, -6 ) && Near( (float)K( "Dot_VectorVector", a, b ), 1.5f )
			&& Near( (float)K( "VSize", new[] { 3f, 4f, 0f } ), 5 ) && Near( (float)K( "Vector_Distance", a, b ), MathF.Sqrt( 9 + 16 + 6.25f ) ) );
		Check( "Normal: unit result; a vector shorter than the tolerance gives zero (GetSafeNormal)",
			Near( (float[])K( "Normal", new[] { 0f, 3f, 4f }, 1e-4f ), 0, 0.6f, 0.8f ) && Near( (float[])K( "Normal", new[] { 0.001f, 0f, 0f }, 1e-4f ), 0, 0, 0 ) );
		Check( "VLerp and VInterpTo (clamped step; snaps within KINDA_SMALL_NUMBER; speed 0 gives the target)",
			Near( (float[])K( "VLerp", a, b, 0.5f ), 2.5f, 0, 1.75f ) && Near( (float[])K( "VInterpTo", new[] { 0f, 0, 0 }, new[] { 10f, 0, 0 }, 0.1f, 2f ), 2, 0, 0 )
			&& Near( (float[])K( "VInterpTo", new[] { 0f, 0, 0 }, new[] { 10f, 0, 0 }, 1f, 5f ), 10, 0, 0 ) && Near( (float[])K( "VInterpTo", new[] { 0f, 0, 0 }, new[] { 0.005f, 0, 0 }, 0.01f, 1f ), 0.005f, 0, 0 )
			&& Near( (float[])K( "VInterpTo", a, b, 0.1f, 0f ), 4, -2, 0.5f ) );
		Check( "Ease: EaseIn/EaseOut with exponent 2 (door move), Linear, Step, SinusoidalInOut midpoint",
			Near( (float)K( "Ease", 0f, 1f, 0.5f, (byte)5, 2f, 2 ), 0.25f ) && Near( (float)K( "Ease", 0f, 1f, 0.5f, (byte)6, 2f, 2 ), 0.75f )
			&& Near( (float)K( "Ease", 10f, 20f, 0.3f, (byte)0, 2f, 2 ), 13 ) && Near( (float)K( "Ease", 0f, 1f, 0.6f, (byte)1, 2f, 3 ), 0.5f )
			&& Near( (float)K( "Ease", 0f, 1f, 0.5f, (byte)4, 2f, 2 ), 0.5f ) );
		Check( "SelectFloat picks A when true", Near( (float)K( "SelectFloat", -50f, 50f, true ), -50 ) && Near( (float)K( "SelectFloat", -50f, 50f, false ), 50 ) );
		var r = KismetLib.Rotator( KismetLib.Quat( new[] { 30f, 120f, -20f } ) );
		var fwd = KismetLib.Rotate( KismetLib.Quat( new[] { 0f, 90f, 0f } ), new[] { 1f, 0f, 0f } );
		var up = KismetLib.Rotate( KismetLib.Quat( new[] { 90f, 0f, 0f } ), new[] { 1f, 0f, 0f } );
		var mixed = new[] { 30f, 120f, -20f };
		var viaQuat = KismetLib.Rotate( KismetLib.Quat( mixed ), new[] { 1f, 2f, 3f } );
		var viaMatrix = UnrealSpaceRotate( mixed, new[] { 1f, 2f, 3f } );
		Check( "rotator <-> quat: round trip, yaw 90 turns X to Y, pitch 90 turns X to Z, matches FRotationMatrix",
			Near( r, 30, 120, -20 ) && Near( fwd, 0, 1, 0 ) && Near( up, 0, 0, 1 ) && Near( viaQuat, viaMatrix ), $"{KismetVm.Show( r )} {KismetVm.Show( viaQuat )} vs {KismetVm.Show( viaMatrix )}" );
		var t = (float[])K( "MakeTransform", new[] { 1f, 2f, 3f }, new[] { 0f, 90f, 0f }, new[] { 1f, 1f, 2f } );
		var m = UMatrix.FromTRS( new[] { 5f, 6f, 7f }, mixed, new[] { 2f, 1f, 1f } );
		var tm = KismetLib.TransformOf( m );
		Check( "MakeTransform layout (quat, translation, scale) and a world matrix back to its rotator and scale",
			Near( t, 0, 0, MathF.Sqrt( 0.5f ), MathF.Sqrt( 0.5f ), 1, 2, 3, 1, 1, 2 ) && Near( KismetLib.Rotator( tm[..4] ), mixed ) && Near( tm[4..], 5, 6, 7, 2, 1, 1 ), KismetVm.Show( tm ) );
		var actor = new KObject { Name = "a", ClassName = "door_C", Pose = () => tm };
		object A( string fn ) => vm.Natives["Actor." + fn]( new KCall { Vm = vm, Key = fn, Self = actor, Args = Array.Empty<object>() } );
		Check( "actor reads: K2_GetActorLocation, K2_GetActorRotation, GetActorRightVector (unit Y axis), GetTransform",
			Near( (float[])A( "K2_GetActorLocation" ), 5, 6, 7 ) && Near( (float[])A( "K2_GetActorRotation" ), mixed ) && Near( (float[])A( "GetActorRightVector" ), UnrealSpaceRotate( mixed, new[] { 0f, 1f, 0f } ) )
			&& Near( (float[])A( "GetTransform" ), tm ) );
		var broken = new KismetVm( _ => throw new InvalidOperationException() );
		var outs = new Dictionary<string, object>();
		Check( "GetObjectClass + SetNamePropertyByName", M( "GameplayStatics.GetObjectClass", actor ) is KClassOf { Name: "door_C" } && M( "KismetSystemLibrary.SetNamePropertyByName", actor, "name", "fakeGray_0" ) == null && Same( actor.Vars["name"], "fakeGray_0" ) );
	}

	static bool Same( object a, object b ) => KismetVm.Same( a, b );

	/// <summary>FRotationMatrix's axes applied to a vector (the mount's UnrealSpace.Rotate, which the probe does not compile).</summary>
	static float[] UnrealSpaceRotate( float[] rot, float[] v )
	{
		var m = UMatrix.FromTRS( new float[3], rot, new[] { 1f, 1f, 1f } );
		return new[] { v[0] * m.M00 + v[1] * m.M10 + v[2] * m.M20, v[0] * m.M01 + v[1] * m.M11 + v[2] * m.M21, v[0] * m.M02 + v[1] * m.M12 + v[2] * m.M22 };
	}

	const string Tickers = "VotV/Content/objects/tickers/";

	static float[] Rot( KObject comp ) => comp.Vars.GetValueOrDefault( "RelativeRotation" ) as float[] ?? new float[3];
	static float QDot( float[] a, float[] b ) => MathF.Abs( a[0] * b[0] + a[1] * b[1] + a[2] * b[2] + a[3] * b[3] );

	/// <summary>Batch 2 from the pak: actor ticks, tick control, movement, GetAllActorsOfClass, destruction, the gamemode tickers.</summary>
	static void B2( UnrealPak pak )
	{
		// pure shims
		var vm = new KismetVm( p => new UnrealPackage( pak, p ) ) { Rng = new Random( 2 ) };
		var exprs = new KExpr[0];
		object N( string key, params object[] args ) => vm.Natives[key]( new KCall { Vm = vm, Key = key, Args = args } );
		var box = Enumerable.Range( 0, 200 ).Select( _ => (float[])N( "KismetMathLibrary.RandomPointInBoundingBox", new[] { 10f, 0f, 0f }, new[] { 1f, 2f, 3f } ) ).ToList();
		Check( "RandomPointInBoundingBox stays in Origin +/- Extent and spans it", box.All( v => v[0] >= 9 && v[0] <= 11 && MathF.Abs( v[1] ) <= 2 && MathF.Abs( v[2] ) <= 3 ) && box.Max( v => v[2] ) > 2 && box.Min( v => v[2] ) < -2 );
		var axis = (float[])N( "KismetMathLibrary.RotateAngleAxis", new[] { 1f, 0f, 0f }, 90f, new[] { 0f, 0f, 2f } );
		var odd = new[] { 0.3f, -0.5f, 0.8f };
		var viaQuat = KismetLib.Rotate( new[] { 0.3f * MathF.Sin( 0.35f ) / Len( odd ), -0.5f * MathF.Sin( 0.35f ) / Len( odd ), 0.8f * MathF.Sin( 0.35f ) / Len( odd ), MathF.Cos( 0.35f ) }, new[] { 1f, 2f, 3f } );
		Check( "RotateAngleAxis: X by 90 about +Z (unnormalised axis) is +Y; an odd axis matches the quaternion rotation",
			Near( axis, 0, 1, 0 ) && Near( KismetLib.RotateAngleAxis( new[] { 1f, 2f, 3f }, 0.7f * 180 / MathF.PI, odd ), viaQuat ), KismetVm.Show( axis ) );
		var enums = vm.EnumValues( "/Game/main/enums/enum_gamemode" );
		var gmEnum = new KAsset { Name = "enum_gamemode", ClassName = "UserDefinedEnum", Path = "/Game/main/enums/enum_gamemode" };
		Check( "enum_gamemode names read from the asset (8 modes + _MAX); GetValidValue keeps 3 and maps 20 to the max",
			enums is { Length: 9 } && enums[0].Name == "enum_gamemode::NewEnumerator0" && enums[8].Value == 8 && (byte)N( "KismetNodeHelperLibrary.GetValidValue", gmEnum, (byte)3 ) == 3
			&& (byte)N( "KismetNodeHelperLibrary.GetValidValue", gmEnum, (byte)20 ) == 8, string.Join( ",", enums?.Select( e => $"{e.Name}={e.Value}" ) ?? new string[0] ) );
		var gi = (KObject)N( "GameplayStatics.GetGameInstance", (object)null );
		var cdo = vm.Load( "VotV/Content/main/mainGameInstance" ).Defaults.Get<object>( "gamemode" );
		Check( "GetGameInstance: a mainGameInstance_C in story mode (its CDO enum resolves to the byte 4, sandbox)", gi.IsA( "mainGameInstance_C" ) && KismetVm.I( gi.Vars["gamemode"] ) == 0 && cdo is byte b4 && b4 == 4, KismetVm.Show( cdo ) );
		var tickers = KismetLib.GamemodeTickers( vm ).Select( t => t.Name ).ToList();
		var b2Tickers = new[] { "flickerer", "dishUncalib", "serverBreaker", "disher", "tick", "foodTolerance", "mannequinSpawner", "surveilanceMaster", "treeSpawner", "fossilhoundSpawner", "foodSleeper", "roachSummoner" };
		Check( "mainGamemode's ticker spawns read from its bytecode include the 12 B2 tickers", b2Tickers.All( t => tickers.Contains( $"ticker_{t}_C" ) ), string.Join( ",", tickers ) );
		var notClean = b2Tickers.Select( t => KCensus.Run( vm, vm.Load( Tickers + "ticker_" + t ), Array.Empty<string>() ) ).Where( c => !c.Clean ).Select( c => c.Class.Name + ":" + string.Join( "/", c.Missing ) ).ToList();
		Check( "the 12 tickers are census clean as spawned actors (construction script included)", notClean.Count == 0, string.Join( " ", notClean ) );
		var placed = new[] { "objects/wMannequinSpawn", "objects/misc/easterEggSpawn", "objects/alarmLamp", "objects/fireExtHolder", "objects/misc/burstWaterPipe", "objects/misc/freezerAudioBox", "objects/misc/lampBlinker", "objects/misc/fprints", "objects/misc/villageGates" }
			.Select( c => KCensus.Run( vm, vm.Load( "VotV/Content/" + c ), Array.Empty<string>(), placed: true ) ).Where( c => !c.Clean ).Select( c => c.Class.Name + ":" + string.Join( "/", c.Missing ) ).ToList();
		Check( "B2 placed classes are census clean as placed actors", placed.Count == 0, string.Join( " ", placed ) );
		Check( "PrimaryActorTick from the CDO chain: lampPost every 5 s, lampBlinker off at start every 0.5 s, door_C cannot tick",
			KismetVm.TickSettings( vm.Load( "VotV/Content/objects/lampPost" ) ) == (true, true, 5f) && KismetVm.TickSettings( vm.Load( "VotV/Content/objects/misc/lampBlinker" ) ) == (true, false, 0.5f)
			&& !KismetVm.TickSettings( vm.Load( Door ) ).CanTick );

		// alarmLamp: BeginPlay turns @speen to a random yaw; every frame's tick adds 360 * GetWorldDeltaSeconds of yaw in the parent's space
		var w = new World( pak );
		var lamp = w.Spawn( "VotV/Content/objects/alarmLamp", "alarm" );
		w.Vm.BeginPlay( lamp );
		var speen = (KObject)lamp.Vars["speen"];
		var q0 = KismetLib.Quat( Rot( speen ) );
		for ( var i = 0; i < 15; i++ ) w.Vm.Advance( 1 / 60.0 );
		var expect = KismetLib.QMul( KismetLib.Quat( new[] { 0f, 90f, 0f } ), q0 );
		Check( "alarmLamp: 15 frame ticks at 1/60 s spin @speen 90 degrees of parent yaw (GetWorldDeltaSeconds, K2_AddRelativeRotation)",
			QDot( expect, KismetLib.Quat( Rot( speen ) ) ) > 0.9999f && lamp.TickEnabled && lamp.TickInterval == 0, $"{KismetVm.Show( KismetLib.Rotator( q0 ) )} -> {KismetVm.Show( Rot( speen ) )}" );

		// lampBlinker: off at start; its 3 s timer turns the tick on at 3:30-3:39 (daynightCycle @timeZ), the tick blinks a random lamp and re-arms 0.25-0.5 s
		w = new World( pak );
		var blinks = new List<string>();
		var lamps = Enumerable.Range( 0, 3 ).Select( i => { var l = w.Fake( "post" + i, "lampPost_C" ); l.Methods["blink"] = c => { blinks.Add( l.Name ); return null; }; l.Methods["upd"] = _ => null; l.Vars["isOn"] = true; return l; } ).ToList();
		var time = new PropertyBag { StructName = "IntVector", ["X"] = 3, ["Y"] = 35, ["Z"] = 1 };
		w.Gamemode.Vars["daynightCycle"] = new KObject { Name = "daynight", ClassName = "daynightCycle_C", Vars = { ["timeZ"] = time } };
		var blinker = w.Spawn( "VotV/Content/objects/misc/lampBlinker", "blinker" );
		blinker.Vars["lamps"] = lamps.Cast<object>().ToList();
		w.Vm.BeginPlay( blinker );
		w.Vm.Advance( 1.0 );
		var offAtStart = !blinker.TickEnabled && blinks.Count == 0;
		w.Vm.Advance( 2.05 ); // the 3 s check: IsActorTickEnabled false, then SetActorTickEnabled(3:35)
		var on = blinker.TickEnabled;
		w.Vm.Advance( 0.016 ); // the next frame ticks
		var first = blinks.Count;
		var interval = blinker.TickInterval;
		w.Vm.Advance( 0.1 );
		var none = blinks.Count == first;
		for ( var i = 0; i < 30; i++ ) w.Vm.Advance( 0.1 ); // 3 s more: re-armed ticks, then the next check
		Check( "lampBlinker: tick off at start, the 3 s timer enables it, the next frame blinks lamps (Array_Random) and re-arms 0.25-0.5 s, no tick before that",
			offAtStart && on && first >= 1 && interval is >= 0.25f and <= 0.5f && none && blinks.Count > first + 3, $"off {offAtStart} on {on} first {first} interval {interval} total {blinks.Count}" );
		time["X"] = 4;
		for ( var i = 0; i < 31; i++ ) w.Vm.Advance( 0.1 );
		Check( "lampBlinker: past 3:39 the check resets every lamp (@isOn false) and turns the tick off", !blinker.TickEnabled && lamps.All( l => KismetVm.B( l.Vars["isOn"] ) == false ) && w.Vm.AccessedNone == 0, $"tick {blinker.TickEnabled} none {w.Vm.AccessedNone}" );

		// freezerAudioBox: each tick moves @audio_snow to a random point in @box_inner's scaled extent (template BoxExtent) and plays it
		w = new World( pak );
		var freezer = w.Spawn( "VotV/Content/objects/misc/freezerAudioBox", "freezer" );
		w.Vm.BeginPlay( freezer );
		w.Take();
		w.Vm.Advance( 0.016 );
		var ext = ((KObject)freezer.Vars["box_inner"]).Vars.GetValueOrDefault( "BoxExtent" ) as float[] ?? new[] { 32f, 32f, 32f };
		var snow = ((KObject)freezer.Vars["audio_snow"]).Vars.GetValueOrDefault( "RelativeLocation" ) as float[];
		var played = w.Take();
		Check( "freezerAudioBox: first frame ticks; @audio_snow lands inside box_inner's extent (GetScaledBoxExtent, RandomPointInBoundingBox) and plays; next tick in 5-10 s",
			snow != null && Enumerable.Range( 0, 3 ).All( i => MathF.Abs( snow[i] ) <= ext[i] ) && played.Any( c => c.StartsWith( "AudioComponent.Play(" ) ) && freezer.TickInterval is >= 5 and <= 10,
			$"extent {KismetVm.Show( ext )} snow {KismetVm.Show( snow )} interval {freezer.TickInterval}" );

		// fireExtHolder: a prop_fireExt_C entering @coll is snapped to @attach's world transform (K2_GetComponentToWorld, K2_SetActorTransform)
		w = new World( pak );
		var holder = w.Spawn( "VotV/Content/objects/fireExtHolder", "holder" );
		var attachAt = new float[] { 0, 0, MathF.Sqrt( 0.5f ), MathF.Sqrt( 0.5f ), 100, 200, 50, 1, 1, 1 };
		((KObject)holder.Vars["attach"]).Pose = () => attachAt;
		w.Vm.BeginPlay( holder );
		w.Vm.Advance( 0.016 );
		var ext1 = new KObject { Name = "ext", ClassName = "prop_fireExt_C", Also = new[] { "prop_C", "Actor", "Object" }, Pose = KismetLib.IdentityTransform };
		w.Vm.Overlap( holder, "coll", ext1, true );
		var snapped = Near( KismetLib.PoseOf( ext1 ), attachAt ) && holder.Vars["fireExt"] == ext1;
		w.Vm.Overlap( holder, "coll", ext1, false );
		Check( "fireExtHolder: an extinguisher entering is snapped to @attach and held; leaving clears @fireExt", snapped && holder.Vars["fireExt"] == null && !holder.Faulted, KismetVm.Show( KismetLib.PoseOf( ext1 ) ) );

		// the gamemode bridge's tickers
		w = new World( pak );
		var roots = Enumerable.Range( 0, 3 ).Select( i => { var r = w.Spawn( Root, "root" + i ); r.Vars["lights"] = new List<object> { w.Fake( "l" + i, "ceilingLamp_C", "setActive" ) }; r.Vars["isActive"] = true; return r; } ).ToList();
		foreach ( var r in roots ) w.Vm.BeginPlay( r );
		w.Vm.Destroy( roots[2] );
		w.Gamemode.Vars["generators"] = new List<object> { new KObject { Name = "gen", ClassName = "generator_C", Vars = { ["cycle"] = 0 } } }; // a drained generator: flickers for sure
		var flick = w.Spawn( Tickers + "ticker_flickerer", "flickerer" );
		w.Vm.BeginPlay( flick );
		w.Vm.Call( flick, "intComs_gamemodeBeginPlay" );
		var found = flick.Vars["roots"] as List<object>;
		w.Vm.Advance( 0.016 );
		Check( "ticker_flickerer: GetAllActorsOfClass finds the live light roots (not a destroyed one); its first tick flicks them all at cycle 0 and re-arms 30-60 s",
			found is { Count: 2 } && found.Contains( roots[0] ) && roots.Take( 2 ).All( r => w.Vm.Latents.Any( l => l.Target == r ) ) && flick.TickInterval is >= 30 and <= 60 && !KismetVm.B( vm.Natives["KismetSystemLibrary.IsValid"]( new KCall { Vm = vm, Args = new object[] { roots[2] } } ) ),
			$"roots {KismetVm.Show( found )} interval {flick.TickInterval}" );

		var dish = new KObject { Name = "dish", ClassName = "dish_C" };
		w.Gamemode.Vars["dishs"] = new List<object> { dish };
		w.Gamemode.Vars["difficulty"] = (byte)2; // Normal: x1 (the host bridge reads mainGamemode's class default)
		var uncalib = w.Spawn( Tickers + "ticker_dishUncalib", "uncalib" );
		w.Vm.BeginPlay( uncalib );
		w.Vm.Advance( 0.016 );
		Check( "ticker_dishUncalib: story mode through GetGameInstance, a random dish loses precision (Array_Random), next in 5-10 s on Normal",
			KismetVm.B( dish.Vars.GetValueOrDefault( "losePrec" ) ) && uncalib.TickInterval is >= 5 and <= 10, $"interval {uncalib.TickInterval}" );

		var save = new KObject { Name = "save", ClassName = "saveSlot_C", Vars = { ["food_tolerance"] = new List<object> { 1.5f, 0.5f }, ["food_consumed"] = new List<object> { "a", "b" } } };
		w.Gamemode.Vars["saveSlot"] = save;
		var food = w.Spawn( Tickers + "ticker_foodTolerance", "food" );
		w.Vm.BeginPlay( food );
		w.Vm.Advance( 0.016 );
		var tol = (List<object>)save.Vars["food_tolerance"];
		Check( "ticker_foodTolerance: VictoryFloatMinusEquals lowers each tolerance in place by 0.01; one at or below 1 is dropped with its food",
			tol.Count == 1 && Near( KismetVm.F( tol[0] ), 1.49f ) && ((List<object>)save.Vars["food_consumed"]).SequenceEqual( new object[] { "a" } ) && food.TickInterval == 60, $"{KismetVm.Show( tol )} {KismetVm.Show( save.Vars["food_consumed"] )}" );

		// wMannequinSpawn: registers in @allMannsSpawns, spawn() makes a prop_wMannequin_C where it stands when unseen; destroyed, it unregisters
		w.Gamemode.Vars["allMannsSpawns"] = new List<object>();
		var spot = w.Spawn( "VotV/Content/objects/wMannequinSpawn", "mannSpot" );
		var spotAt = new float[] { 0, 0, 0, 1, 500, -300, 20, 1, 1, 1 };
		spot.Pose = () => spotAt;
		w.Vm.BeginPlay( spot );
		var registered = ((List<object>)w.Gamemode.Vars["allMannsSpawns"]).Contains( spot );
		var ret = w.Vm.Call( spot, "spawn" );
		var mann = w.Vm.Spawned.LastOrDefault();
		w.Vm.Destroy( spot );
		Check( "wMannequinSpawn: registers, spawns prop_wMannequin_C at its transform when not rendered, and K2_DestroyActor runs ReceiveDestroyed (unregisters) and stops it",
			registered && KismetVm.B( ret?.GetValueOrDefault( "return" ) ) && mann?.ClassName == "prop_wMannequin_C" && Near( KismetLib.PoseOf( mann ), spotAt )
			&& ((List<object>)w.Gamemode.Vars["allMannsSpawns"]).Count == 0 && spot.Destroyed && !w.Vm.Actors.Contains( spot ) && w.Vm.Call( spot, "spawn" ) == null,
			$"registered {registered} spawned {mann?.ClassName}" );

		var root = KismetLib.RootVar( flick.Class );
		Check( "K2_GetRootComponent: the SCS root of the base-most class (ticker_base_C DefaultSceneRoot), a component cast<SceneComponent> accepts",
			root == "DefaultSceneRoot" && w.Vm.Natives["Actor.K2_GetRootComponent"]( new KCall { Vm = w.Vm, Self = flick, Args = new object[0] } ) is KObject rc && rc == flick.Vars[root] && rc.IsA( "SceneComponent" ), root );
		Check( "B2 runs: no faults, no Accessed None", new[] { lamp, blinker, freezer, holder, flick, uncalib, food }.All( a => !a.Faulted ) && w.Vm.AccessedNone == 0, $"none {w.Vm.AccessedNone}" );
	}

	static float Len( float[] v ) => MathF.Sqrt( v[0] * v[0] + v[1] * v[1] + v[2] * v[2] );

	/// <summary>FTimeline event bounds, end condition, loop wrap and AutoPlay on a hand-made template (events at 0, 0.5 and 1 s).</summary>
	static void TimelineBounds( UnrealPak pak )
	{
		var w = new World( pak );
		var log = new List<string>();
		var door = w.Spawn( Door, "tlDoor" );
		KTimeline T( bool loop, bool auto = false ) => new( door, new KTimelineTemplate
		{
			Variable = "probe", Update = "tlUpd", Finished = "tlFin", Length = 1, Loop = loop, AutoPlay = auto,
			Floats = Array.Empty<(string, RichCurveData)>(), Events = new[] { ("tlEvt", new[] { 0f, 0.5f, 1f }) },
		} );
		door.Methods = new()
		{
			["tlEvt"] = _ => { log.Add( "evt" ); return null; },
			["tlUpd"] = _ => { log.Add( "upd" ); return null; },
			["tlFin"] = _ => { log.Add( "fin" ); return null; },
		};
		string Run( Action a ) { log.Clear(); a(); return string.Join( ",", log ); }

		var t = T( false );
		var first = Run( () => { w.Vm.TimelinePlay( t, false, fromStart: true ); w.Vm.Advance( 0.25 ); } );
		Check( "timeline forward: PlayFromStart updates at once, the first tick fires the key at 0 ([old, new))", first == "upd,evt,upd", first );
		var mid = Run( () => w.Vm.Advance( 0.7 ) );
		Check( "timeline: the next step fires the key at 0.5 only (no key fires twice)", mid == "evt,upd" && t.Playing, mid );
		var fin = Run( () => w.Vm.Advance( 0.1 ) );
		Check( "timeline: past the end it stops at the length, the end key fires (nudge), Update, then Finished", fin == "evt,upd,fin" && !t.Playing && t.Position == 1, fin );
		var back = Run( () => { w.Vm.TimelinePlay( t, true ); w.Vm.Advance( 1.5 ); } );
		Check( "timeline reverse from the end: (new, old] fires the key at 1 and 0.5, the 0 key via the nudge, then Finished", back == "evt,evt,evt,upd,fin" && t.Position == 0, back );

		var l = T( true );
		var wrap = Run( () => { w.Vm.TimelinePlay( l, false, fromStart: true ); w.Vm.Advance( 0.75 ); w.Vm.Advance( 0.5 ); } );
		Check( "looping timeline: plays to the end (0.75 to 1 fires the end key), jumps to 0 (an update, no events), wraps to 0.25 firing the key at 0",
			wrap == "upd,evt,evt,upd,evt,upd,upd,evt,upd" && l.Playing && Near( l.Position, 0.25f ), wrap + " @" + l.Position );
		l.Playing = false;
		w.Vm.Advance( 0 );

		var a = T( false, auto: true );
		door.Vars["probe"] = a;
		w.Vm.BeginPlay( door );
		var auto = Run( () => w.Vm.Advance( 0.1 ) );
		Check( "AutoPlay timeline plays from BeginPlay (its component auto-activates)", a.Playing && auto.StartsWith( "evt,upd" ), auto );
	}

	/// <summary>door_C from the pak: timelines (move, openJammed, Timeline_0), sensor overlaps, autoclose, SetNewTime, MetaCast, spawn.</summary>
	static void Doors( UnrealPak pak )
	{
		var w = new World( pak );
		var cls = w.Vm.Load( Door );
		var cubic = cls.Timelines.Single( t => t.Variable == "Timeline_0" ).Floats[0].Curve;
		// key 0 (t 0, v 0, leave 16.016964) to key 1 (t 0.125, v 1, arrive 0), cubic: Bezier P1 = 16.016964 * 0.125 / 3, P2 = 1
		var p1 = 16.016964f * 0.125f / 3;
		var hand = 0.375f * p1 + 0.375f + 0.125f;
		Check( "Timeline_0 cubic curve at 0.0625 matches the hand Bezier", Near( cubic.Evaluate( 0.0625f ), hand ), $"{cubic.Evaluate( 0.0625f )} vs {hand}" );
		var templ = string.Join( "; ", cls.Timelines.Select( t => $"{t.Variable} {t.Length}s floats {t.Floats.Length} events {string.Join( ",", t.Events.Select( e => string.Join( "/", e.Times ) ) )}" ) );
		Check( "door_C timeline templates: move 0.8 s, openJammed 1 s with events at 0.25 and 0.75, Timeline_0 0.5 s",
			templ == "move 0.8s floats 1 events ; openJammed 1s floats 1 events 0.25,0.75; Timeline_0 0.5s floats 1 events ", templ );
		Check( "door_C binds sensor begin/end and faceSmasher begin overlaps", cls.Bindings.Length == 3 && cls.Bindings.Count( b => b.Component == "sensor" ) == 2 );
		var placedCensus = KCensus.Run( w.Vm, cls, Array.Empty<string>(), placed: true );
		Check( "door_C census: clean as a placed actor (timeline and overlap entries included), not as a spawned one (its construction script needs SetReceivesDecals)",
			placedCensus.Clean && placedCensus.Entries.Contains( "move__UpdateFunc" ) && placedCensus.Entries.Contains( "getTriggerData" ) && !KCensus.Run( w.Vm, cls, Array.Empty<string>() ).Clean,
			string.Join( ",", placedCensus.Missing ) );

		var door = w.Spawn( Door, "door" );
		door.Vars["active"] = true;
		door.Pose = () => KismetLib.IdentityTransform();
		Check( "door child actor: @navmod.@ChildActor is a navModifierBox instance (cast in BeginPlay)", (door.Vars["navmod"] as KObject)?.Vars.GetValueOrDefault( "ChildActor" ) is BpInstance nav && nav.IsA( "navModifierBox_C" ) );
		foreach ( var fn in new[] { "ReceiveBeginPlay", "intComs_gamemodeBeginPlay" } ) w.Vm.Call( door, fn );
		w.Vm.Advance( 0.016 );
		Check( "door BeginPlay binds @nav (child actor cast) and reaches upd without Accessed None", door.Vars["nav"] is BpInstance && w.Vm.AccessedNone == 0, $"none {w.Vm.AccessedNone}" );
		w.Take();

		// use opens: actionOptionIndex -> doorOpen(true) -> move.Play; Update eases both leaf roots out to +/- @openDoor
		w.Vm.Call( door, "actionOptionIndex", null, new PropertyBag(), (byte)4, null );
		var open = w.Take();
		Check( "use opens: collision off on coll, slide sound on, move.Play", KismetVm.B( door.Vars["isMoving"] ) && open.Any( c => c.StartsWith( "PrimitiveComponent.SetCollisionEnabled(0)" ) )
			&& open.Any( c => c.StartsWith( "AudioComponent.Activate(true)" ) ) && open.Any( c => c.StartsWith( "TimelineComponent.Play(" ) ), string.Join( " | ", open ) );
		float[] Rel( string v ) => ((KObject)door.Vars[v]).Vars.GetValueOrDefault( "RelativeLocation" ) as float[];
		w.Vm.Advance( 0.4 );
		var mid = Rel( "door_L_root" );
		w.Vm.Advance( 0.5 );
		var opened = w.Take();
		Check( "move: halfway the left root is part open (EaseIn); at the end it sits at +openDoor, the right at -openDoor",
			mid != null && mid[0] > 5 && mid[0] < 30 && Near( Rel( "door_L_root" ), 70, 0, 0 ) && Near( Rel( "door_R_root" ), -70, 0, 0 ), $"{KismetVm.Show( mid )} {KismetVm.Show( Rel( "door_L_root" ) )}" );
		Check( "move finished: @isOpened, not moving, door-opened sound, slide sound off, RetriggerableDelay(5) pending",
			KismetVm.B( door.Vars["isOpened"] ) && !KismetVm.B( door.Vars["isMoving"] ) && opened.Any( c => c.StartsWith( "AudioComponent.Play(" ) )
			&& opened.Any( c => c.StartsWith( "AudioComponent.Deactivate(" ) ) && w.Vm.Latents.Any( l => l.Target == door ), string.Join( " | ", opened ) );
		w.Vm.Advance( 0.6 );
		var impact = w.Take();
		Check( "move Finished -> doorImpact(0.025): Timeline_0 PlayFromStart runs Update at once (door_L placed), Finished after 0.5 s",
			opened.Any( c => c.Contains( "TimelineComponent.PlayFromStart" ) ) && opened.Any( c => c.Contains( "Timeline_0__UpdateFunc" ) ) && Rel( "door_L" ) != null
			&& impact.Count( c => c.Contains( "Timeline_0__FinishedFunc" ) ) == 1, string.Join( " | ", impact.Where( c => c.Contains( "Timeline_0" ) ) ) );

		// someone stands in the sensor: checkSensor keeps re-arming the delay; leaving lets it close
		var pawn = new KObject { Name = "player", ClassName = "mainPlayer_C", Also = new[] { "Character", "Pawn", "Actor", "Object" } };
		var prop = new KObject { Name = "box", ClassName = "prop_box_C", Also = new[] { "prop_C", "Actor", "Object" } };
		var other = new KObject { Name = "lamp", ClassName = "ceilingLamp_C", Also = new[] { "Actor", "Object" } };
		var ran = w.Vm.Overlap( door, "sensor", pawn, true ) + w.Vm.Overlap( door, "sensor", prop, true ) + w.Vm.Overlap( door, "sensor", other, true );
		var overlaps = (List<object>)door.Vars["sensorOverlaps"];
		Check( "sensor begin overlap: cast<Pawn>/cast<prop_C> on GetObjectClass let a pawn and a prop in, not a lamp", ran == 3 && overlaps.Count == 2 && overlaps.Contains( pawn ) && overlaps.Contains( prop ), KismetVm.Show( overlaps ) );
		w.Vm.Advance( 5.1 );
		Check( "occupied sensor keeps the door open past the 5 s autoclose", KismetVm.B( door.Vars["isOpened"] ) && !KismetVm.B( door.Vars["isMoving"] ) );
		w.Vm.Overlap( door, "sensor", pawn, false );
		w.Vm.Overlap( door, "sensor", prop, false );
		Check( "sensor end overlap removes them", overlaps.Count == 0 );
		w.Take();
		w.Vm.Advance( 4.5 ); // the 5 s RetriggerableDelay was re-armed by the last checkSensor; frames from here
		for ( var i = 0; i < 60 && !KismetVm.B( door.Vars["isMoving"] ); i++ ) w.Vm.Advance( 1 / 60.0 );
		var closing = w.Take();
		Check( "empty sensor: after RetriggerableDelay(5) the door closes (doorClose -> move.Reverse)", closing.Any( c => c.StartsWith( "TimelineComponent.Reverse(" ) ) && KismetVm.B( door.Vars["isMoving"] ), string.Join( " | ", closing ) );
		w.Vm.Advance( 1.0 );
		Check( "Reverse returns both roots to the frame and clears @isOpened", !KismetVm.B( door.Vars["isOpened"] ) && Near( Rel( "door_L_root" ), 0, 0, 0 ) && Near( Rel( "door_R_root" ), 0, 0, 0 ), KismetVm.Show( Rel( "door_L_root" ) ) );

		// loadTriggerData's setTime(true): SetNewTime(1) runs Update (leaves open) without Finished or events
		w.Take();
		w.Vm.Call( door, "setTime", true );
		var set = w.Take();
		Check( "setTime(true): SetNewTime places the leaves open, runs move Update but not Finished", Near( Rel( "door_L_root" ), 70, 0, 0 ) && set.Any( c => c.Contains( "move__UpdateFunc" ) ) && !set.Any( c => c.Contains( "move__FinishedFunc" ) ), string.Join( " | ", set ) );
		w.Vm.Call( door, "setTime", false );

		// jam: openJammed plays from start; jam1 and jam2 fire once each as the playhead crosses 0.25 and 0.75
		door.Vars["jammed"] = true;
		w.Take();
		w.Vm.Call( door, "doorOpen", false );
		for ( var i = 0; i < 70; i++ ) w.Vm.Advance( 1 / 60.0 );
		var jam = w.Take();
		Check( "openJammed: jam1 and jam2 fire once each, then Finished", jam.Count( c => c.Contains( "openJammed__jam1__EventFunc" ) ) == 1 && jam.Count( c => c.Contains( "openJammed__jam2__EventFunc" ) ) == 1
			&& jam.Count( c => c.Contains( "openJammed__FinishedFunc" ) ) == 1 && jam.IndexOf( jam.First( c => c.Contains( "jam1" ) ) ) < jam.IndexOf( jam.First( c => c.Contains( "jam2" ) ) ), string.Join( " | ", jam.Where( c => c.Contains( "openJammed" ) ) ) );

		// the alienated branch spawns a prop_C named fakeGray_0 on the camera side (narrow spawn; headless it is counted unbound)
		door.Vars["jammed"] = false;
		door.Vars["alienated"] = true;
		var cam = new KObject { Name = "camera", ClassName = "PlayerCameraManager", Pose = () => new float[] { 0, 0, 0, 1, 0, 300, 100, 1, 1, 1 } };
		w.Vm.Natives["GameplayStatics.GetPlayerCameraManager"] = _ => cam;
		w.Vm.Call( door, "actionOptionIndex", null, new PropertyBag(), (byte)4, null );
		var spawned = w.Vm.Spawned.LastOrDefault();
		// the bytecode picks SelectFloat(-50, 50, dot > 0): the side of the door away from the camera, facing yaw + 90
		Check( "alienated use: deferred prop_C spawn named fakeGray_0, 50 cm on the far side from the camera (-Y)", spawned is BpInstance { ClassName: "prop_C" } sp && Same( sp.Vars["name"], "fakeGray_0" )
			&& Near( KismetLib.PoseOf( sp )[4..7], 0, -50, 0 ) && Near( KismetLib.Rotator( KismetLib.PoseOf( sp )[..4] ), 0, 90, 0 ) && w.Vm.Unbound.ContainsKey( "spawn prop_C" ), $"{spawned?.ClassName} {KismetVm.Show( spawned?.Vars.GetValueOrDefault( "name" ) )} {KismetVm.Show( spawned == null ? null : KismetLib.PoseOf( spawned ) )}" );
		Check( "door run: no faults, no Accessed None", !door.Faulted && w.Vm.AccessedNone == 0, $"none {w.Vm.AccessedNone}" );

		// door_pryable_C.crowbarOpen -> addDamage(100): the leaves are forced part way and the door opens
		var w2 = new World( pak );
		var pry = w2.Spawn( Pry, "pry" );
		pry.Pose = () => KismetLib.IdentityTransform();
		foreach ( var fn in new[] { "ReceiveBeginPlay", "intComs_gamemodeBeginPlay" } ) w2.Vm.Call( pry, fn );
		w2.Vm.Advance( 0.016 );
		w2.Vm.Call( pry, "crowbarOpen", (object)null );
		w2.Vm.Advance( 1.0 );
		Check( "door_pryable crowbarOpen forces it open (addDamage -> doorOpen(true))", KismetVm.B( pry.Vars["isOpened"] ) && !pry.Faulted, $"isOpened {KismetVm.Show( pry.Vars["isOpened"] )}" );
	}

	/// <summary>Batch 3: text, string and select shims; DataTable rows; then passwordLock_C, trigger_box_N_C, locker_C, winerack_C, trashBitsPile_C, indoorAmbienceVolume_C and cordSocket_C from the pak.</summary>
	static void B3( UnrealPak pak )
	{
		var vm = new KismetVm( p => new UnrealPackage( pak, p ) ) { Rng = new Random( 3 ) };
		object N( string key, params object[] args ) => vm.Natives[key]( new KCall { Vm = vm, Key = key, Args = args } );
		static PropertyBag Arg( string name, int type, object value ) => new()
		{
			StructName = "FormatArgumentData", ["ArgumentName"] = name, ["ArgumentValueType"] = (byte)type,
			["ArgumentValue"] = type == 4 ? value : "", ["ArgumentValueInt"] = type == 0 ? value : 0, ["ArgumentValueFloat"] = type == 2 ? value : 0f,
		};
		var format = (string)N( "KismetTextLibrary.Format", "Trash pile: {a}", new List<object> { Arg( "a", 0, 1234 ) } );
		var format2 = (string)N( "KismetTextLibrary.Format", "Drone timer: {a} `{b} {c} {f}", new List<object> { Arg( "a", 4, "5 min" ), Arg( "f", 2, 0.12345f ) } );
		Check( "Text.Format: an Int grouped as FText::AsNumber (en), Text as is, a Float to 3 places, a backtick escapes, an unknown name stays",
			format == "Trash pile: 1,234" && format2 == "Drone timer: 5 min {b} {c} 0.123", $"'{format}' '{format2}'" );
		string FloatText( float v ) => (string)N( "KismetTextLibrary.Conv_FloatToText", v, (byte)0, false, true, 1, 324, 1, 1 ); // droneConsole_C's arguments
		Check( "Conv_FloatToText (HalfToEven, grouping, 1 fraction digit) and Conv_IntToText (grouped, AlwaysSign)",
			FloatText( 1234.56f ) == "1,234.6" && FloatText( 2.25f ) == "2.2" && FloatText( 2f ) == "2.0" && FloatText( 0.35f ) == "0.3" /* 0.35f is 0.34999999 */ && FloatText( -2.25f ) == "-2.2"
			&& (string)N( "KismetTextLibrary.Conv_IntToText", 12345, false, true, 1, 324 ) == "12,345" && (string)N( "KismetTextLibrary.Conv_IntToText", 7, true, true, 1, 324 ) == "+7"
			&& (string)N( "KismetTextLibrary.Conv_IntToText", -1234567 ) == "-1,234,567",
			$"{FloatText( 1234.56f )} {FloatText( 2.25f )} {FloatText( 2f )} {N( "KismetTextLibrary.Conv_IntToText", -1234567 )}" );
		Check( "string shims: FindSubstring (from start, from end), Contains (case), Left/RightChop clamp, IsNumeric (FCString), Conv_StringToInt (Atoi)",
			(int)N( "KismetStringLibrary.FindSubstring", "m-r-w", "-", false, false, -1 ) == 1 && (int)N( "KismetStringLibrary.FindSubstring", "m-r-w", "-", false, true, -1 ) == 3
			&& (bool)N( "KismetStringLibrary.Contains", "Num 1", "num", false, false ) && !(bool)N( "KismetStringLibrary.Contains", "Num 1", "num", true, false )
			&& (string)N( "KismetStringLibrary.Left", "abc", 5 ) == "abc" && (string)N( "KismetStringLibrary.Left", "abc", -1 ) == "" && (string)N( "KismetStringLibrary.RightChop", "trashBitsPiles_C_w-r", 17 ) == "w-r"
			&& (bool)N( "KismetStringLibrary.IsNumeric", "-" ) && !(bool)N( "KismetStringLibrary.IsNumeric", "1.2.3" ) && !(bool)N( "KismetStringLibrary.IsNumeric", "" ) && (bool)N( "KismetStringLibrary.IsNumeric", "+4.5" )
			&& (int)N( "KismetStringLibrary.Conv_StringToInt", "12ab" ) == 12 && (int)N( "KismetStringLibrary.Conv_StringToInt", " -7" ) == -7 && (int)N( "KismetStringLibrary.Conv_StringToInt", "99999999999" ) == int.MaxValue );
		string Key( string k ) => (string)N( "KismetInputLibrary.Key_GetDisplayName", new PropertyBag { StructName = "Key", ["KeyName"] = k }, true );
		Check( "Key_GetDisplayName (EKeys text: 'Num 1', '1', 'Num +') and RegexReplace (literal replacement; a bad pattern leaves the string)",
			Key( "NumPadOne" ) == "Num 1" && Key( "One" ) == "1" && Key( "Add" ) == "Num +" && Key( "A" ) == "A"
			&& (string)N( "LowEntryExtendedStandardLibrary.RegexReplace", "Num 5", "Num ", "" ) == "5" && (string)N( "LowEntryExtendedStandardLibrary.RegexReplace", "a$b", "(", "x" ) == "a$b"
			&& (string)N( "LowEntryExtendedStandardLibrary.RegexReplace", "a1b22", "[0-9]+", "$0" ) == "a$0b$0" );
		object K( string fn, params object[] args ) => N( "KismetMathLibrary." + fn, args );
		Check( "selects and conversions: SelectString/Int/Vector, Conv_BoolToByte, Multiply_IntFloat, Multiply_VectorVector, Divide_VectorFloat (by 0 gives zero)",
			(string)K( "SelectString", "a", "b", true ) == "a" && (int)K( "SelectInt", 1, 2, false ) == 2 && Near( (float[])K( "SelectVector", new[] { 1f, -1, 1 }, new[] { 1f, 1, 1 }, true ), 1, -1, 1 )
			&& (byte)K( "Conv_BoolToByte", true ) == 1 && Near( (float)K( "Multiply_IntFloat", 3, 45f ), 135 ) && Near( (float[])K( "Multiply_VectorVector", new[] { 2f, 3, 4 }, new[] { 1f, 1, 0 } ), 2, 3, 0 )
			&& Near( (float[])K( "Divide_VectorFloat", new[] { 2f, 4, 6 }, 2.5f ), 0.8f, 1.6f, 2.4f ) && Near( (float[])K( "Divide_VectorFloat", new[] { 2f, 4, 6 }, 0f ), 0, 0, 0 ) );
		var shortest = (float[])K( "RLerp", new float[3], new[] { 0f, 350, 0 }, 0.5f, true );
		Check( "RLerp: per axis without bShortestPath (locker door to yaw -100), quaternion slerp the short way with it",
			Near( (float[])K( "RLerp", new float[3], new[] { 0f, -100, 0 }, 0.5f, false ), 0, -50, 0 ) && Near( (float[])K( "RLerp", new float[3], new[] { 0f, 350, 0 }, 0.5f, false ), 0, 175, 0 )
			&& Near( shortest, 0, -5, 0 ), KismetVm.Show( shortest ) );
		var r1 = (float[])K( "RandomRotator", false );
		var r2 = (float[])K( "RandomRotator", true );
		Check( "RandomRotator: pitch and yaw in [0, 360), roll only with bRoll", r1[0] is >= 0 and < 360 && r1[1] is >= 0 and < 360 && r1[2] == 0 && r2[2] is > 0 and < 360 );
		var trashEnum = pak.Files.Keys.First( k => k.EndsWith( "/enum_trashType.uasset", StringComparison.OrdinalIgnoreCase ) )[..^7];
		var trashEnumAsset = new KAsset { Name = "enum_trashType", ClassName = "UserDefinedEnum", Path = trashEnum };
		Check( "GetEnumeratorValueFromIndex: enum_trashType's value at an index (UEnum::Names), INDEX_NONE past the end or without an enum",
			(byte)N( "KismetNodeHelperLibrary.GetEnumeratorValueFromIndex", trashEnumAsset, (byte)3 ) == 3 && (byte)N( "KismetNodeHelperLibrary.GetEnumeratorValueFromIndex", trashEnumAsset, (byte)200 ) == 255
			&& (byte)N( "KismetNodeHelperLibrary.GetEnumeratorValueFromIndex", null, (byte)1 ) == 255, trashEnum );
		var other = new KObject { Name = "b", ClassName = "Actor", Pose = () => new float[] { 0, 0, 0, 1, 300, 400, 0, 1, 1, 1 } };
		var self = new KObject { Name = "a", ClassName = "Actor", Pose = KismetLib.IdentityTransform };
		Check( "GetDistanceTo (actor locations), GetParentActor (None: no translated actor is a child actor), GetDisplayName (object name; None gives '')",
			Near( (float)vm.Natives["Actor.GetDistanceTo"]( new KCall { Vm = vm, Self = self, Args = new object[] { other } } ), 500 ) && vm.Natives["Actor.GetParentActor"]( new KCall { Vm = vm, Self = self, Args = new object[0] } ) == null
			&& (string)N( "KismetSystemLibrary.GetDisplayName", new KAsset { Name = "trashBitsPiles_C_w-r" } ) == "trashBitsPiles_C_w-r" && (string)N( "KismetSystemLibrary.GetDisplayName", (object)null ) == "" );

		// DataTable rows through real bytecode: propSpawner_editor's construction script sets its mesh from list_props[@prop]
		var listProps = pak.Files.Keys.First( k => k.EndsWith( "/list_props.uasset", StringComparison.OrdinalIgnoreCase ) )[..^7];
		var row = WorldReader.DataTableRows( new UnrealPackage( pak, listProps ) ).First( r => r.Row.Keys.Any( k => k.StartsWith( "mesh_" ) ) && r.Row.First( kv => kv.Key.StartsWith( "mesh_" ) ).Value is ObjectRef { Index: not 0 } );
		var w = new World( pak );
		var spawner = w.Spawn( "VotV/Content/objects/propSpawner_editor", "spawner" );
		spawner.Vars["prop"] = row.Name;
		w.Vm.Call( spawner, "UserConstructionScript" );
		var found = w.Take();
		spawner.Vars["prop"] = "no_such_prop_row";
		w.Vm.Call( spawner, "UserConstructionScript" );
		var missing = w.Take();
		Check( "GetDataTableRowFromName: list_props has the row (its mesh reaches SetStaticMesh); a missing row returns false, so the mesh is left alone",
			found.Any( c => c.StartsWith( "StaticMeshComponent.SetStaticMesh(" ) && !c.Contains( "(None)" ) ) && !missing.Any( c => c.Contains( "SetStaticMesh" ) ) && !spawner.Faulted,
			$"{row.Name}: {string.Join( " | ", found )}" );

		// passwordLock_C: lookAt picks the key from the hit; use types it; the focused keypad takes keys from anyKeyEvent
		w = new World( pak );
		var player = new KObject { Name = "player", ClassName = "mainPlayer_C", Also = new[] { "Character", "Pawn", "Actor", "Object", "int_player_C" }, Pose = KismetLib.IdentityTransform };
		player.Vars["anyKeyEvent"] = new List<KDelegate>();
		w.Vm.Natives["lib_C.getMainPlayer"] = c => { c.Out( 1, player ); return null; };
		var door = w.Fake( "keyDoor", "door_C", "upd", "doorOpen" );
		var pair = w.Fake( "pairLock", "passwordLock_C", "setActive", "upd" );
		var pl = w.Spawn( "VotV/Content/objects/passwordLock", "lock" );
		(pl.Pose, pl.Vars["door"], pl.Vars["pair"]) = (KismetLib.IdentityTransform, door, pair);
		foreach ( var fn in new[] { "ReceiveBeginPlay", "intComs_gamemodeBeginPlay" } ) w.Vm.Call( pl, fn );
		w.Vm.Advance( 0.016 );
		var key5 = (KObject)pl.Vars["key_5"];
		var hit5 = KismetLib.HitResult( pl, key5, new float[] { 1, 2, 3 }, new[] { 1f, 0, 0 }, new float[3], new[] { 200f, 0, 0 } );
		var look5 = w.Vm.Call( pl, "lookAt", player, hit5 );
		var lookNone = w.Vm.Call( pl, "lookAt", player, KismetLib.HitResult() );
		Check( "passwordLock lookAt: BreakHitResult's HitComponent picks the key (key_5 shows '5'); the empty hit shows the entry hint and @num -1",
			look5?.GetValueOrDefault( "text" ) as string == "5" && (lookNone?.GetValueOrDefault( "text" ) as string ?? "").StartsWith( "Enter the password" ) && KismetVm.I( pl.Vars["num"] ) == -1,
			$"{KismetVm.Show( look5?.GetValueOrDefault( "text" ) )} {KismetVm.Show( lookNone?.GetValueOrDefault( "text" ) )}" );
		w.Take();
		// VotvKismet.Use's order: lookAt with the hit, getActionOptions (focusOn binds anyKeyEvent), actionOptionIndex
		w.Vm.Call( pl, "lookAt", player, hit5 );
		var options = w.Vm.Call( pl, "getActionOptions", player, key5, pl, (byte)0 )?.GetValueOrDefault( "options_enum" ) as List<object>;
		w.Vm.Call( pl, "actionOptionIndex", player, hit5, (byte)KismetVm.I( options?[0] ), key5 );
		var typed = w.Take();
		var anyKey = (List<KDelegate>)player.Vars["anyKeyEvent"];
		Check( "use on key_5: focusOn binds playerAnykey to the player's anyKeyEvent, inputNumber(5) types '5' with the key click, upd sets the 'num' material parameter",
			pl.Vars["inPassword"] as string == "5" && anyKey.Any( d => d.Target == pl && d.Function == "playerAnykey" )
			&& typed.Any( c => c.StartsWith( "MeshComponent.SetScalarParameterValueOnMaterials('num', 5)" ) ) && typed.Any( c => c.StartsWith( "AudioComponent.SetActive(true, true)" ) ),
			$"{KismetVm.Show( pl.Vars["inPassword"] )} | {string.Join( " | ", typed.Where( c => !c.StartsWith( "Kismet" ) ) )}" );
		void Press( string key, bool alt = false )
		{
			player.Vars["input_alt"] = alt;
			foreach ( var d in anyKey.ToList() )
			{
				w.Vm.Call( d.Target, d.Function, new PropertyBag { StructName = "Key", ["KeyName"] = key }, true );
				w.Vm.Call( d.Target, d.Function, new PropertyBag { StructName = "Key", ["KeyName"] = key }, false );
			}
		}
		Press( "NumPadTwo" );
		Press( "Three" );
		var noAlt = pl.Vars["inPassword"] as string;
		Press( "Three", alt: true );
		Check( "anyKeyEvent keys: numpad 2 types (Key_GetDisplayName 'Num 2', RegexReplace, Conv_StringToInt); the number row types only with @input_alt",
			noAlt == "52" && pl.Vars["inPassword"] as string == "523", $"{noAlt} {KismetVm.Show( pl.Vars["inPassword"] )}" );
		pl.Vars["password"] = "523";
		w.Take();
		Press( "Add" );
		for ( var i = 0; i < 30; i++ ) w.Vm.Advance( 0.05 );
		var accepted = w.Take();
		Check( "numpad + with the right code: open(true) after the entry delay, @active, success sound, and the door it guards is set active",
			KismetVm.B( pl.Vars["active"] ) && KismetVm.B( door.Vars.GetValueOrDefault( "active" ) ) && accepted.Any( c => c.StartsWith( "GameplayStatics.SpawnSoundAttached(button_keypad_success" ) ) && pl.Vars["inPassword"] as string == "",
			string.Join( " | ", accepted.Where( c => c.Contains( "Sound" ) || c.Contains( "setActive" ) ) ) );
		Check( "passwordLock run: no faults, no Accessed None", !pl.Faulted && w.Vm.AccessedNone == 0, $"none {w.Vm.AccessedNone}" );

		// trigger_box_N_C: setColls ignores everything, then overlaps the @colls channels; its last count turns the box off
		w = new World( pak );
		var box = w.Spawn( "VotV/Content/objects/triggers/trigger_box_N", "boxN" );
		(box.Vars["colls"], box.Vars["n"], box.Vars["isActive"]) = (new List<object> { (byte)2 }, 1, true);
		w.Vm.Call( box, "intComs_gamemodeBeginPlay" );
		var boxComp = (KObject)box.Vars["Box"];
		var resp = KismetLib.Responses( boxComp );
		var enabledBefore = KismetLib.CollisionEnabled( boxComp );
		w.Vm.Overlap( box, "Box", player, true );
		Check( "trigger_box_N: SetCollisionResponseToAllChannels(Ignore) then ToChannel(Pawn, Overlap); a box starts QueryOnly; the last overlap SetCollisionEnabled(0)s it",
			resp is { } && resp[2] == 1 && resp[5] == 0 && resp[0] == 0 && enabledBefore == 1 && KismetLib.CollisionEnabled( boxComp ) == 0 && KismetVm.I( box.Vars["n"] ) == 0,
			$"{(resp is null ? "none" : string.Join( ",", resp.Take( 6 ) ))} before {enabledBefore} after {KismetLib.CollisionEnabled( boxComp )}" );

		// cordSocket_C BeginPlay -> lib_C.updateCollision: GetCollisionEnabled, query-only, then the old state back
		var sock = w.Spawn( "VotV/Content/objects/cordSocket", "socket" );
		sock.Pose = KismetLib.IdentityTransform;
		var sphereBefore = KismetLib.CollisionEnabled( (KObject)sock.Vars["Sphere"] );
		w.Take();
		w.Vm.Call( sock, "ReceiveBeginPlay" );
		var upd = w.Take();
		Check( "cordSocket BeginPlay: lib_C.updateCollision reads GetCollisionEnabled, sets QueryOnly and restores it (IsChildActor false skips GetParentActor)",
			upd.Any( c => c.StartsWith( "PrimitiveComponent.SetCollisionEnabled(1)" ) ) && KismetLib.CollisionEnabled( (KObject)sock.Vars["Sphere"] ) == sphereBefore && !sock.Faulted,
			string.Join( " | ", upd.Where( c => c.Contains( "Collision" ) ) ) );

		// locker_C: open swings the door with RLerp on its timeline, makes it a "trigger" object and swaps the audio sound
		var locker = w.Spawn( "VotV/Content/objects/locker", "locker" );
		locker.Pose = KismetLib.IdentityTransform;
		w.Vm.Call( locker, "ReceiveBeginPlay" );
		w.Vm.Advance( 0.016 );
		w.Take();
		var lockerActions = w.Vm.Call( locker, "getActionOptions", player, null, locker, (byte)0 )?.GetValueOrDefault( "options_enum" ) as List<object>;
		w.Vm.Call( locker, "actionOptionIndex", player, KismetLib.HitResult(), (byte)KismetVm.I( lockerActions?[0] ), null );
		for ( var i = 0; i < 120; i++ ) w.Vm.Advance( 1 / 60.0 );
		var opened = w.Take();
		var axisRot = ((KObject)locker.Vars["axis"]).Vars.GetValueOrDefault( "RelativeRotation" ) as float[];
		Check( "locker use: @opened, door SetCollisionObjectType(15, VotV's trigger channel), SetSound(locker_open) and Activate, the axis swings to yaw -100 (RLerp)",
			KismetVm.B( locker.Vars["opened"] ) && KismetVm.I( ((KObject)locker.Vars["door"]).Vars.GetValueOrDefault( "@ObjectType" ) ) == 15
			&& opened.Any( c => c.StartsWith( "AudioComponent.SetSound(locker_open" ) ) && Near( axisRot, 0, -100, 0 ),
			$"{KismetVm.Show( axisRot )} | {string.Join( " | ", opened.Where( c => c.Contains( "Sound" ) || c.Contains( "Collision" ) ) )}" );

		// winerack_C: a use spawns prop_snack_wine_C at the player and hands it over with "Hold Object"
		var held = new List<object>();
		w.Vm.Natives["mainPlayer_C.Hold Object"] = c => { held.Add( c.Args[1] ); c.Out( 2, true ); return null; };
		var rack = w.Spawn( "VotV/Content/objects/winerack", "rack" );
		(rack.Pose, rack.Vars["amount"]) = (KismetLib.IdentityTransform, 2);
		player.Pose = () => new float[] { 0, 0, 0, 1, 100, 200, 0, 1, 1, 1 };
		w.Vm.Call( rack, "actionOptionIndex", player, KismetLib.HitResult(), (byte)4, null );
		var wine = w.Vm.Spawned.LastOrDefault();
		Check( "winerack use: prop_snack_wine_C spawned at the player, passed to mainPlayer_C.\"Hold Object\", one bottle fewer",
			wine?.ClassName == "prop_snack_wine_C" && Near( KismetLib.PoseOf( wine )[4..7], 100, 200, 0 ) && held.Count == 1 && held[0] == wine && KismetVm.I( rack.Vars["amount"] ) == 1,
			$"{wine?.ClassName} held {held.Count} amount {KismetVm.Show( rack.Vars["amount"] )}" );

		// trashBitsPile_C lookAt: Text.Format of the two piles' amounts
		var pile = w.Spawn( "VotV/Content/objects/trashBitsPile", "pile" );
		(pile.Vars["amountA"], pile.Vars["amountB"]) = (2, 1);
		Check( "trashBitsPile lookAt: 'Trash pile: {a}' formats amountA + amountB", w.Vm.Call( pile, "lookAt", player, KismetLib.HitResult() )?.GetValueOrDefault( "text" ) as string == "Trash pile: 3" );

		// indoorAmbienceVolume_C: activate pitches and starts its audio, timeline a fades the volume up to @audio_volume (reverb is a no-op)
		var amb = w.Spawn( "VotV/Content/objects/misc/indoorAmbienceVolume", "amb" );
		(amb.Vars["audio_volume"], amb.Vars["audio_pitch"]) = (0.7f, 0.9f);
		w.Take();
		w.Vm.Call( amb, "activate", true, true );
		for ( var i = 0; i < 300; i++ ) w.Vm.Advance( 1 / 60.0 );
		var fade = w.Take();
		var lastVol = fade.LastOrDefault( c => c.StartsWith( "AudioComponent.SetVolumeMultiplier(" ) );
		Check( "indoorAmbienceVolume activate: SetPitchMultiplier(0.9), ActivateReverbEffect (documented no-op), Activate, the timeline fades SetVolumeMultiplier up to 0.7",
			fade.Any( c => c.StartsWith( "AudioComponent.SetPitchMultiplier(0.9)" ) ) && fade.Any( c => c.StartsWith( "GameplayStatics.ActivateReverbEffect(" ) ) && fade.Any( c => c.StartsWith( "AudioComponent.Activate(" ) )
			&& lastVol == "AudioComponent.SetVolumeMultiplier(0.7)" && fade.Count( c => c.StartsWith( "AudioComponent.SetVolumeMultiplier(" ) ) > 2, $"{lastVol} x{fade.Count( c => c.StartsWith( "AudioComponent.SetVolumeMultiplier(" ) )}" );
		Check( "B3 runs: no faults, no Accessed None", new[] { box, sock, locker, rack, pile, amb }.All( a => !a.Faulted ) && w.Vm.AccessedNone == 0, $"none {w.Vm.AccessedNone}" );

		// the 25 placed classes batch 3 makes fully clean (bp-cover's census: every function but the construction script)
		var b3Classes = new[]
		{
			"objects/trashBitsPile", "objects/misc/indoorAmbienceVolume", "objects/cordSocket", "objects/triggers/trigger_spawnProp", "objects/winerack", "objects/sign",
			"objects/triggers/trigger_box_N", "objects/locker", "objects/passwordLock", "objects/locker_personal", "objects/sink", "objects/triggers/trigger_sound",
			"objects/triggers/trigger_box", "objects/ABplushSpawner", "objects/carDropperFence", "objects/darkrock", "objects/droneConsole", "objects/generatorFuckuper",
			"objects/misc/hallwayDoor", "objects/locker_death", "objects/NewBlueprint10", "objects/NewBlueprint6", "objects/propSpawner_editor", "objects/triggers/trigger_arirEgg",
			"objects/triggers/trigger_box_AB",
		};
		var cv = new KismetVm( p => new UnrealPackage( pak, p ) );
		var blocked = b3Classes.Select( p => (p, c: KCensus.Run( cv, cv.Load( "VotV/Content/" + p ), Array.Empty<string>(), placed: true )) ).Where( x => !x.c.Clean ).ToList();
		Check( "batch 3's 25 classes are census clean as placed actors (standard entries, timeline and overlap entries)", blocked.Count == 0,
			string.Join( "; ", blocked.Select( x => $"{x.p}: {string.Join( ",", x.c.Missing.Concat( x.c.Unsupported.Keys ) )}" ) ) );
	}

	// batch 4: transform/rotator math, JSON in VotV's save format, dynamic materials and grime, queries, runtime components, bridges
	static void B4( UnrealPak pak )
	{
		var vm = new KismetVm( p => new UnrealPackage( pak, p ) ) { Rng = new Random( 4 ) };
		object N( string key, params object[] args ) => vm.Natives[key]( new KCall { Vm = vm, Key = key, Args = args } );
		object K( string fn, params object[] args ) => N( "KismetMathLibrary." + fn, args );
		float[] Tr( float[] loc, float[] rot, float[] scale ) => (float[])K( "MakeTransform", loc, rot, scale );
		var a = Tr( new[] { 100f, 0, 0 }, new[] { 0f, 90, 0 }, new[] { 1f, 1, 1 } );
		var b = Tr( new float[3], new[] { 0f, 90, 0 }, new[] { 2f, 2, 2 } );
		var ab = (float[])K( "ComposeTransforms", a, b );
		var back = (float[])K( "MakeRelativeTransform", ab, b );
		Check( "ComposeTransforms (A then B: yaw 180, translation B.R*(B.S*A.T)), MakeRelativeTransform undoes it, TransformLocation",
			Near( ab[4..7], 0, 200, 0 ) && MathF.Abs( MathF.Abs( KismetLib.Rotator( ab[..4] )[1] ) - 180 ) < 1e-3f && Near( ab[7..10], 2, 2, 2 )
			&& Near( back[4..7], 100, 0, 0 ) && Near( KismetLib.Rotator( back[..4] ), 0, 90, 0 ) && Near( back[7..10], 1, 1, 1 )
			&& Near( (float[])K( "TransformLocation", b, new[] { 1f, 0, 0 } ), 0, 2, 0 ), $"{KismetVm.Show( ab )} | {KismetVm.Show( back )}" );
		var box = Tr( new[] { 0f, 0, 100 }, new[] { 0f, 45, 0 }, new[] { 1f, 1, 1 } );
		bool In( float[] p ) => (bool)K( "IsPointInBoxWithTransform", p, box, new[] { 10f, 10, 10 } );
		Check( "IsPointInBoxWithTransform: a point in the turned box's space, inclusive (0,14 is inside a 45° box of extent 10, 0,15 is not)",
			In( new[] { 0f, 0, 105 } ) && In( new[] { 0f, 14, 100 } ) && !In( new[] { 0f, 15, 100 } ) && !In( new[] { 0f, 0, 111 } ) );
		Check( "Conv_VectorToRotator (FVector::Rotation), ComposeRotators (A then B), BreakTransform's rotator",
			Near( (float[])K( "Conv_VectorToRotator", new[] { 1f, 1, 0 } ), 0, 45, 0 ) && Near( (float[])K( "Conv_VectorToRotator", new[] { 0f, 0, 3 } ), 90, 0, 0 )
			&& Near( (float[])K( "ComposeRotators", new[] { 0f, 30, 0 }, new[] { 0f, 60, 0 } ), 0, 90, 0 ) );
		Check( "RInterpTo_Constant: the short way round, clamped to speed*dt; dt 0 keeps, speed 0 snaps; EqualEqual_RotatorRotator wraps",
			Near( (float[])K( "RInterpTo_Constant", new[] { 0f, 170, 0 }, new[] { 0f, -170, 0 }, 0.1f, 50f ), 0, 175, 0 )
			&& Near( (float[])K( "RInterpTo_Constant", new[] { 0f, 170, 0 }, new[] { 0f, -170, 0 }, 0f, 50f ), 0, 170, 0 )
			&& Near( (float[])K( "RInterpTo_Constant", new[] { 0f, 170, 0 }, new[] { 0f, -170, 0 }, 0.1f, 0f ), 0, -170, 0 )
			&& (bool)K( "EqualEqual_RotatorRotator", new[] { 0f, 179.5f, 0 }, new[] { 0f, -179.5f, 0 }, 1f ) && !(bool)K( "EqualEqual_RotatorRotator", new[] { 0f, 179.5f, 0 }, new[] { 0f, -179.5f, 0 }, 0.5f ) );
		var half = (float[])K( "TLerp", KismetLib.IdentityTransform(), Tr( new[] { 100f, 0, 0 }, new[] { 0f, 90, 0 }, new[] { 3f, 3, 3 } ), 0.5f, (byte)0 );
		Check( "TLerp (QuatInterp): translation and scale lerp, rotation FastLerp renormalised (yaw 45 at half)",
			Near( half[4..7], 50, 0, 0 ) && Near( half[7..10], 2, 2, 2 ) && Near( KismetLib.Rotator( half[..4] ), 0, 45, 0 ), KismetVm.Show( half ) );
		Check( "Conv_ObjectToText (name, 'None'), ToLower, Conv_VectorToLinearColor, Conv_ByteToFloat",
			(string)N( "KismetTextLibrary.Conv_ObjectToText", new KObject { Name = "grime_dyn_12" } ) == "grime_dyn_12" && (string)N( "KismetTextLibrary.Conv_ObjectToText", (object)null ) == "None"
			&& (string)N( "KismetStringLibrary.ToLower", "Ab_C" ) == "ab_c" && Near( (float[])K( "Conv_VectorToLinearColor", new[] { 1f, 2, 3 } ), 1, 2, 3, 1 ) && (float)K( "Conv_ByteToFloat", (byte)7 ) == 7f );

		// JSON: VotV's own save strings ("[ -1, 110 ]", "68.799980163574219") and UE's escapes
		Check( "%.17g numbers as UE's TJsonWriter prints them (VotV saves a float 68.8 as 68.799980163574219)",
			KismetJson.G17( 68.79998f ) == "68.799980163574219" && KismetJson.G17( -1 ) == "-1" && KismetJson.G17( 110 ) == "110" && KismetJson.G17( 1e-5 ) == "1.0000000000000001e-05"
			&& KismetJson.G17( 1e20 ) == "1e+20" && KismetJson.G17( 0.25 ) == "0.25", $"{KismetJson.G17( 68.79998f )} {KismetJson.G17( 1e-5 )} {KismetJson.G17( 1e20 )}" );
		var parsed = KismetJson.TryParse( "{ \"a\": [ 1, \"x\\n\\u0041\" ], \"b\": { \"c\": true }, \"d\": null }", out var pv );
		var pretty = KismetJson.Write( pv, true );
		Check( "JSON reader and writer: arrays inline '[ 1, \"x\\nA\" ]', an object value on the next line, tabs and CRLF, escapes; malformed input fails",
			parsed && pretty == "{\r\n\t\"a\": [ 1, \"x\\nA\" ],\r\n\t\"b\":\r\n\t{\r\n\t\t\"c\": true\r\n\t},\r\n\t\"d\": null\r\n}" && !KismetJson.TryParse( "[ 1, ", out _ )
			&& KismetJson.Write( pv, false ) == "{\"a\":[1,\"x\\nA\"],\"b\":{\"c\":true},\"d\":null}", pretty.Replace( "\r", "\\r" ).Replace( "\n", "\\n" ).Replace( "\t", "\\t" ) );

		// grime_dyn_C on real bytecode: BeginPlay's applyMaterial makes a MID for the decal; getPrimitiveData writes VotV's save string
		var w = new World( pak );
		var hints = new List<string>();
		w.Vm.Natives["lib_C.addHint"] = c => { hints.Add( c.Args[0]?.ToString() ); return null; };
		var g = w.Spawn( "VotV/Content/objects/grime_dyn", "grime_dyn_3" );
		g.Pose = () => new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 2, 4 };
		w.Vm.BeginPlay( g );
		var decal = (KObject)g.Vars["Decal"];
		var mid = decal.Vars.GetValueOrDefault( "DecalMaterial" ) as KObject;
		var roll = ((float[])decal.Vars.GetValueOrDefault( "RelativeRotation" ) ?? new float[3])[2];
		Check( "grime_dyn BeginPlay: a MID of @material set on the Decal, 'alpha' = process/maxProcess (1.1), 'scale' = lerp(Y, Z) of the actor scale (3), the decal rolled a random quarter turn",
			mid?.ClassName == "MaterialInstanceDynamic" && mid.Vars["Parent"] == g.Vars["material"] && Near( KismetVm.F( mid.Vars.GetValueOrDefault( "@p.alpha" ) ), 1.1f )
			&& Near( KismetVm.F( mid.Vars.GetValueOrDefault( "@p.scale" ) ), 3f ) && ((List<object>)mid.Vars["@users"]).Contains( decal ) && Near( MathF.Abs( roll ) % 90, 0 ) && !g.Faulted,
			$"{mid?.ClassName} alpha {KismetVm.Show( mid?.Vars.GetValueOrDefault( "@p.alpha" ) )} scale {KismetVm.Show( mid?.Vars.GetValueOrDefault( "@p.scale" ) )} roll {roll}" );
		const string Json = "json_68_517CA57A4D535E00F00407AA3B33253F";
		var saved = (w.Vm.Call( g, "getPrimitiveData" )?.GetValueOrDefault( "data" ) as PropertyBag)?.GetValueOrDefault( Json ) as string;
		Check( "grime_dyn getPrimitiveData: MakeJson_Object (MapConst maps) and JsonObjectToString give VotV's own save string '[ -1, 110 ]'", saved == "[ -1, 110 ]", saved ?? "null" );
		var load = w.Vm.Call( g, "loadPrimitiveData", new PropertyBag { StructName = "struct_primitiveSave", [Json] = "[ 16, 68.799980163574219 ]" } );
		Check( "grime_dyn loadPrimitiveData of a VotV save string: JsonStringToObject, BreakJson_Object's NumberArray, type 16 and process 68.8, alpha re-applied",
			KismetVm.B( load?.GetValueOrDefault( "return" ) ) && KismetVm.I( g.Vars["type"] ) == 16 && Near( KismetVm.F( g.Vars["process"] ), 68.79998f ) && Near( KismetVm.F( mid.Vars["@p.alpha"] ), 0.6879998f )
			|| KismetVm.F( ((KObject)((KObject)g.Vars["Decal"]).Vars["DecalMaterial"]).Vars["@p.alpha"] ) is var alpha && Near( alpha, 0.6879998f ) && KismetVm.I( g.Vars["type"] ) == 16,
			$"type {KismetVm.Show( g.Vars["type"] )} process {KismetVm.Show( g.Vars["process"] )}" );
		var bad = w.Vm.Call( g, "loadPrimitiveData", new PropertyBag { StructName = "struct_primitiveSave", [Json] = "nope" } );
		Check( "grime_dyn loadPrimitiveData of a malformed string: false and VotV's 'Convertion from JSON: failed!' hint with the actor's name",
			!KismetVm.B( bad?.GetValueOrDefault( "return" ) ) && hints.Any( h => h.StartsWith( "Convertion from JSON: failed!" ) && h.Contains( "grime_dyn_3" ) ), string.Join( " | ", hints ) );
		(g.Vars["process"], g.Vars["isCleanable"]) = (110f, true);
		var clean = w.Vm.Call( g, "clean", null, 10f, false ); // with noSound clean() returns false: the "return true" is on the sound branch
		var alphaAfter = KismetVm.F( ((KObject)((KObject)g.Vars["Decal"]).Vars["DecalMaterial"]).Vars["@p.alpha"] );
		w.Vm.Call( g, "clean", null, 100f, false );
		Check( "grime clean(Sub 10): process -= Sub*cleanStrength*1.2 (98), 'alpha' = process/100; scrubbed below 0 the actor is destroyed",
			KismetVm.B( clean?.GetValueOrDefault( "return" ) ) && Near( alphaAfter, 0.98f ) && g.Destroyed, $"alpha {alphaAfter} destroyed {g.Destroyed}" );

		// queries against VM actors: grime's Box is VotV's "trigger" object type (ObjectTypeQuery7, GameTraceChannel2)
		var g2 = w.Spawn( "VotV/Content/objects/grime_dusty", "grime_dusty_1" );
		var pose2 = new float[] { 0, 0, 0, 1, 1000, 0, 0, 1, 1, 1 };
		g2.Pose = () => pose2;
		((KObject)g2.Vars["Box"]).Pose = () => pose2;
		w.Vm.BeginPlay( g2 );
		object W( string key, params object[] args ) => w.Vm.Natives[key]( new KCall { Vm = w.Vm, Key = key, Args = args } );
		var trigger = KismetLib.QueryChannels( new List<object> { (byte)6 } );
		var hit = KismetLib.TraceActors( w.Vm, new[] { 900f, 0, 0 }, new[] { 1100f, 0, 0 }, 0, trigger, new HashSet<KObject>() );
		var missStatic = KismetLib.TraceActors( w.Vm, new[] { 900f, 0, 0 }, new[] { 1100f, 0, 0 }, 0, KismetLib.QueryChannels( new List<object> { (byte)0 } ), new HashSet<KObject>() );
		var sweep = KismetLib.TraceActors( w.Vm, new[] { 900f, 200, 0 }, new[] { 1100f, 200, 0 }, 60, trigger, new HashSet<KObject>() );
		Check( "LineTrace/SphereTrace for objects on VM actors: the trigger channel hits grime's Box face at x=999 (normal -X), WorldStatic misses, a sweep is the box grown by its radius",
			hit?["Actor"] == g2 && Near( (float[])hit["Location"], 999, 0, 0 ) && Near( (float[])hit["Normal"], -1, 0, 0 ) && missStatic == null && sweep?["Actor"] == g2,
			$"{KismetVm.Show( hit?["Location"] )} {KismetVm.Show( hit?["Normal"] )} sweep {KismetVm.Show( sweep?["Location"] )}" );
		Check( "SphereOverlapActors on VM actors: grime_dusty within 40 of its box on the trigger channel, not with WorldStatic, nor 60 away; the class filter and ignore list apply",
			KismetLib.OverlapActors( w.Vm, new[] { 1030f, 0, 0 }, 40, trigger ).Contains( g2 ) && !KismetLib.OverlapActors( w.Vm, new[] { 1030f, 0, 0 }, 40, KismetLib.QueryChannels( new List<object> { (byte)0 } ) ).Any()
			&& !KismetLib.OverlapActors( w.Vm, new[] { 1061f, 0, 0 }, 40, trigger ).Any()
			&& (bool)W( "KismetSystemLibrary.SphereOverlapActors", g2, new[] { 1030f, 0, 0 }, 40f, new List<object> { (byte)6 }, new KAsset { Name = "grime_C" }, new List<object>(), null )
			&& !(bool)W( "KismetSystemLibrary.SphereOverlapActors", g2, new[] { 1030f, 0, 0 }, 40f, new List<object> { (byte)6 }, new KAsset { Name = "dish_C" }, new List<object>(), null )
			&& !(bool)W( "KismetSystemLibrary.SphereOverlapActors", g2, new[] { 1030f, 0, 0 }, 40f, new List<object> { (byte)6 }, null, new List<object> { g2 }, null ) );

		// dish_C buildRailing on real bytecode: ClearInstances, then a railing post wherever the WorldStatic trace down finds no floor (TraceHook)
		var dish = w.Spawn( "VotV/Content/objects/dish", "dish_1" );
		dish.Pose = KismetLib.IdentityTransform;
		var asked = new List<HashSet<int>>();
		w.Vm.TraceHook = ( s, e, r, ch, ig ) => { asked.Add( ch ); return null; };
		w.Vm.Call( dish, "buildRailing" );
		var rail = (KObject)dish.Vars["HierarchicalInstancedStaticMesh"];
		var noFloor = (rail.Vars.GetValueOrDefault( "@Instances" ) as List<object>)?.Count ?? 0;
		w.Vm.TraceHook = ( s, e, r, ch, ig ) => KismetLib.HitResult( null, null, e, new[] { 0f, 0, 1 }, s, e );
		w.Vm.Call( dish, "buildRailing" );
		var floor = (rail.Vars.GetValueOrDefault( "@Instances" ) as List<object>)?.Count ?? 0;
		w.Vm.TraceHook = null;
		Check( "dish buildRailing: 4 sides x 11 posts where the WorldStatic (obj_static) trace finds no floor (44), none over floor; ClearInstances first",
			noFloor == 44 && floor == 0 && asked.All( ch => ch.SetEquals( new[] { 0 } ) ) && !dish.Faulted, $"{noFloor} / {floor}" );

		// transforms through the shims: K2_SetActorLocation keeps rotation; K2_SetWorldTransform becomes a relative one; ToggleVisibility
		var mover = new KObject { Name = "mover", ClassName = "Actor", Pose = () => new float[] { 0, 0, 0.7071068f, 0.7071068f, 0, 0, 0, 1, 1, 1 } };
		w.Vm.Natives["Actor.K2_SetActorLocation"]( new KCall { Vm = w.Vm, Self = mover, Args = new object[] { new[] { 5f, 6, 7 }, false, null, false } } );
		var owner = Tr( new[] { 100f, 0, 0 }, new[] { 0f, 90, 0 }, new[] { 1f, 1, 1 } );
		var comp = new KObject { Name = "comp", ClassName = "StaticMeshComponent" };
		comp.Vars["RelativeLocation"] = new[] { 10f, 0, 0 };
		comp.Pose = () => (float[])K( "ComposeTransforms", Tr( (float[])comp.Vars["RelativeLocation"], comp.Vars.GetValueOrDefault( "RelativeRotation" ) as float[] ?? new float[3], new[] { 1f, 1, 1 } ), owner );
		var target = Tr( new[] { 100f, 50, 20 }, new[] { 0f, 180, 0 }, new[] { 1f, 1, 1 } );
		w.Vm.Natives["SceneComponent.K2_SetWorldTransform"]( new KCall { Vm = w.Vm, Self = comp, Args = new object[] { target, false, null, false } } );
		var vis = new List<string>();
		w.Vm.Natives["SceneComponent.SetVisibility"] = c => { vis.Add( $"SceneComponent.SetVisibility({KismetVm.Show( c.Args[0] )}" ); return null; };
		w.Vm.Natives["SceneComponent.ToggleVisibility"]( new KCall { Vm = w.Vm, Self = comp, Args = new object[] { false } } );
		Check( "K2_SetActorLocation moves the pose and keeps its rotation; K2_SetWorldTransform lands the component on the world transform through its relative one; ToggleVisibility calls SetVisibility(false)",
			Near( KismetLib.PoseOf( mover )[4..7], 5, 6, 7 ) && Near( KismetLib.PoseOf( mover )[..4], 0, 0, 0.7071068f, 0.7071068f )
			&& Near( comp.Pose()[4..7], 100, 50, 20 ) && Near( (float[])comp.Vars["RelativeLocation"], 50, 0, 20 ) && Near( MathF.Abs( ((float[])comp.Vars["RelativeRotation"])[1] ), 90 )
			&& comp.Vars["bVisible"] is false && vis.Any( c => c.StartsWith( "SceneComponent.SetVisibility(false" ) ),
			$"{KismetVm.Show( comp.Pose() )} rel {KismetVm.Show( comp.Vars["RelativeLocation"] )} {KismetVm.Show( comp.Vars["RelativeRotation"] )} | {string.Join( " | ", vis )}" );

		// actorChipPile_C: AddComponent builds comp_flammable_C from the class's NODE_Addcomp_flammable-0 template
		var chips = w.Spawn( "VotV/Content/objects/actorChipPile", "chips" );
		chips.Pose = KismetLib.IdentityTransform;
		var flame = w.Vm.Natives["Actor.AddComponent"]( new KCall { Vm = w.Vm, Self = chips, Args = new object[] { "NODE_Addcomp_flammable-0", false, KismetLib.IdentityTransform(), chips, true } } ) as BpInstance;
		var startedBefore = flame != null && w.Vm.Actors.Contains( flame );
		w.Vm.Natives["Actor.FinishAddComponent"]( new KCall { Vm = w.Vm, Self = chips, Args = new object[] { flame, false, KismetLib.IdentityTransform() } } );
		var flameClean = flame != null && KCensus.Run( w.Vm, flame.Class, Array.Empty<string>() ).Clean;
		Check( "actorChipPile AddComponent: a comp_flammable_C instance from the template, owned by the pile, not begun until FinishAddComponent; then BeginPlay if its census is clean, else an unbound component",
			flame?.ClassName == "comp_flammable_C" && flame.Vars["@Owner"] == chips && !startedBefore
			&& (flameClean ? w.Vm.Actors.Contains( flame ) : w.Vm.Unbound.ContainsKey( "unbound component comp_flammable_C" )), $"clean {flameClean}" );

		// JSON structs: lib_C.stringToSaveData (JsonStringToObject, PrepareStructToFillItWithJson, FillStructWithJson) and StructToJsonObject back
		var lib = w.Vm.Load( "VotV/Content/main/lib" );
		var floppy = "{\r\n\t\"class\": \"BlueprintGeneratedClass'/Game/objects/prop_floppyDisc.prop_floppyDisc_C'\",\r\n\t\"transform\":\r\n\t{\r\n\t\t\"rotation\":\r\n\t\t{\r\n\t\t\t\"x\": 0,\r\n\t\t\t\"y\": 0,\r\n\t\t\t\"z\": 0,\r\n\t\t\t\"w\": 1\r\n\t\t},\r\n\t\t\"translation\":\r\n\t\t{\r\n\t\t\t\"x\": 1,\r\n\t\t\t\"y\": 2,\r\n\t\t\t\"z\": 3\r\n\t\t}\r\n\t},\r\n\t\"key\": \"DISHSERVER_a1\",\r\n\t\"floats\": [\r\n\t\t{\r\n\t\t\t\"floats\": [ 1.5, 2 ]\r\n\t\t}\r\n\t],\r\n\t\"ints\": [\r\n\t\t{\r\n\t\t\t\"ints\": [ 7 ]\r\n\t\t}\r\n\t]\r\n}";
		var cdo = w.Vm.Asset( lib.Pkg, lib.Pkg.Exports.FindIndex( e => e.ObjectName == "Default__lib_C" ) + 1 );
		var filled = w.Vm.CallAs( cdo, lib, "stringToSaveData", floppy, null )?.GetValueOrDefault( "dataStruct" ) as PropertyBag;
		string Member( PropertyBag bag, string authored ) => bag?.Keys.FirstOrDefault( k => KismetJson.Authored( k ) == authored );
		var floats = filled?.GetValueOrDefault( Member( filled, "floats" ) ?? "" ) as List<object>;
		var inner = (floats?.FirstOrDefault() as PropertyBag)?.Values.FirstOrDefault() as List<object>;
		var cls = filled?.GetValueOrDefault( Member( filled, "class" ) ?? "" ) as KAsset;
		var tr = filled?.GetValueOrDefault( Member( filled, "transform" ) ?? "" ) as float[];
		Check( "lib_C.stringToSaveData fills a struct_save by authored member names: class, transform, key, floats[0].floats, ints",
			filled?.GetValueOrDefault( Member( filled, "key" ) ?? "" ) as string == "DISHSERVER_a1" && inner is { Count: 2 } && Near( KismetVm.F( inner[0] ), 1.5f ) && cls?.Name == "prop_floppyDisc_C"
			&& Near( tr?[4..7], 1, 2, 3 ) && Near( tr?[7..10], 1, 1, 1 ), $"{KismetVm.Show( filled )}" );
		var dataField = lib.Function( "stringToSaveData" ).Props.First( f => f.Name == "dataStruct" );
		var again = KismetJson.Write( KismetJson.StructToJson( w.Vm, lib.Pkg, dataField.Ref, filled ), true );
		var refilled = w.Vm.CallAs( cdo, lib, "stringToSaveData", again, null )?.GetValueOrDefault( "dataStruct" ) as PropertyBag;
		Check( "StructToJsonObject round trip: the struct written back as JSON (authored names, StandardizeCase, every member) fills an equal struct (the members the first string lacked come back empty)",
			again.Contains( "\"key\": \"DISHSERVER_a1\"" ) && again.Contains( "\"scale3D\":" ) && refilled != null
			&& filled.All( kv => KismetVm.Show( refilled.GetValueOrDefault( kv.Key ) ) == KismetVm.Show( kv.Value ) ) && refilled.Keys.Except( filled.Keys ).All( k => refilled[k] is List<object> { Count: 0 } ), $"{again.Replace( "\r\n", " " ).Replace( "\t", "" )} || {KismetVm.Show( filled )} || {KismetVm.Show( refilled )}" );

		// mainGamemode bridges: itemBuried's broadcast order, checkFordDishes, getRandomServerMinigameType and calcServerEff on their own bytecode
		var gm = new KObject { Name = "gamemode", ClassName = "mainGamemode_C" };
		foreach ( var kv in w.Vm.Spawn( w.Vm.Load( "VotV/Content/main/mainGamemode" ), "gm" ).Vars ) if ( kv.Value is not KTimeline ) gm.Vars[kv.Key] = kv.Value;
		gm.Vars["gameInstance"] = w.Vm.Natives["GameplayStatics.GetGameInstance"]( new KCall { Vm = w.Vm, Args = new object[1] } );
		var heard = new List<string>();
		var listener = new KObject { Name = "listener", ClassName = "Actor", Methods = new() { ["buried"] = c => { heard.Add( $"{c.Args[0]},{c.Args[1]}" ); return null; }, ["stop"] = c => { heard.Add( "stop" ); return null; } } };
		gm.Vars["theItemWasBuried"] = new List<KDelegate> { new() { Target = listener, Function = "buried" } };
		gm.Vars["dishesStop"] = new List<KDelegate> { new() { Target = listener, Function = "stop" } };
		w.Vm.Natives["mainGamemode_C.itemBuried"]( new KCall { Vm = w.Vm, Self = gm, Args = new object[] { new KObject { Name = "item" }, new KObject { Name = "hole" } } } );
		gm.Vars["activeDishes"] = new List<object> { false, true };
		w.Vm.Natives["mainGamemode_C.checkFordDishes"]( new KCall { Vm = w.Vm, Self = gm, Args = new object[0] } );
		gm.Vars["activeDishes"] = new List<object> { false, false };
		w.Vm.Natives["mainGamemode_C.checkFordDishes"]( new KCall { Vm = w.Vm, Self = gm, Args = new object[0] } );
		var kinds = Enumerable.Range( 0, 40 ).Select( _ => w.Vm.CallAs( gm, w.Vm.Load( "VotV/Content/main/mainGamemode" ), "getRandomServerMinigameType" ) ).ToList();
		var unboundBefore = w.Vm.Unbound.Keys.Where( k => !k.Contains( "checkFordDishes" ) && !k.Contains( "component" ) ).ToList();
		w.Vm.Natives["mainGamemode_C.calcServerEff"]( new KCall { Vm = w.Vm, Self = gm, Args = new object[0] } );
		Check( "bridges: itemBuried broadcasts (dirthole, actor); checkFordDishes waits for every dish, then broadcasts dishesStop; getRandomServerMinigameType draws 0-7 from the enabled gameRules; calcServerEff runs",
			heard.SequenceEqual( new[] { "hole,item", "stop" } ) && kinds.All( k => k != null && !KismetVm.B( k["skip"] ) && KismetVm.I( k["minigame"] ) is >= 0 and <= 7 ) && kinds.Select( k => KismetVm.I( k["minigame"] ) ).Distinct().Count() > 3
			&& gm.Vars.ContainsKey( "serverEfficiency_calc" ) && w.Vm.Unbound.Keys.Where( k => !k.Contains( "checkFordDishes" ) && !k.Contains( "component" ) ).SequenceEqual( unboundBefore ),
			$"{string.Join( ",", heard )} kinds {string.Join( ",", kinds.Select( k => KismetVm.Show( k?["minigame"] ) ) )} unbound {string.Join( ",", w.Vm.Unbound.Keys )}" );
		var (ex, hint) = KismetLib.Exhausted( 80, 10, 50 );
		Check( "isExhausted's rule and hint (health <= 25 injured, food <= 10 hungry, both food and sleep 'exhausted', sleep alone tired)",
			ex && hint == "I'm too tired" && KismetLib.Exhausted( 20, 50, 50 ).Hint == "I'm too injured" && KismetLib.Exhausted( 80, 50, 5 ).Hint == "I'm too hungry"
			&& KismetLib.Exhausted( 80, 10, 5 ).Hint == "I'm too exhausted" && !KismetLib.Exhausted( 26, 16, 11 ).Exhausted );

		// the 26 placed classes batch 4 makes fully clean
		var b4Classes = new[]
		{
			"grime_dyn", "grime_leaky", "grime_dusty", "dirthole_rake", "grime_crack", "grime_grainy", "grime_leaky_rusty", "actorChipPile", "serverBox", "grime_light", "dish",
			"grime_leaky_wet", "grime_poo", "dish_Child", "grime_blood2", "grime_blood2_drip", "grime_oil",
		}.Select( p => "objects/" + p ).ToList();
		var cv = new KismetVm( p => new UnrealPackage( pak, p ) );
		var world = new WorldReader( pak, new UnrealPackage( pak, "VotV/Content/maps/untitled_1" ) ).Read();
		var singles = new[] { "ghostcarSpawner_C", "argc_spawn_C", "furfurAltarSpawner_C", "gost_C", "greenFireSpawner_C", "piramidSpawner_C", "tpBottom_C", "trigger_teleporter_C", "wallunit_tapes_C" }
			.Select( n => world.Blueprints.First( x => x.Class == n ).ClassPath ).ToList();
		var all = b4Classes.Select( p => "VotV/Content/" + p ).Concat( singles ).ToList();
		var blocked = all.Select( p => (p, c: KCensus.Run( cv, cv.Load( p ), Array.Empty<string>(), placed: true )) ).Where( x => !x.c.Clean ).ToList();
		Check( $"batch 4's {all.Count} classes are census clean as placed actors", blocked.Count == 0 && all.Count == 26,
			string.Join( "; ", blocked.Select( x => $"{x.p}: {string.Join( ",", x.c.Missing.Concat( x.c.Unsupported.Keys ) )}" ) ) );

		// Coverage status: the default set preflights clean on untitled_1 (every placed door, wine rack and egg spot translates)
		var log = new List<string>();
		var plan = KCensus.Plan( cv, world, KCensus.DefaultClasses.ToHashSet( StringComparer.OrdinalIgnoreCase ), log.Add );
		int Count( string cls ) => plan.Values.Count( c => c.Name == cls );
		Check( "default set: untitled_1 preflight translates 22 door_C, 4 door_pryable_C, 28 winerack_C, 12 easterEggSpawn_C and the PoC chain, with no failures",
			!log.Any( l => l.Contains( "preflight failed" ) ) && Count( "door_C" ) == 22 && Count( "door_pryable_C" ) == 4 && Count( "winerack_C" ) == 28
			&& Count( "easterEggSpawn_C" ) == 12 && Count( "lightswitch_C" ) == 15 && plan.Count == 115,
			$"{plan.Count}: " + string.Join( " | ", log ) );
	}
}
