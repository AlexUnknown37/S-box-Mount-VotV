using System.Globalization;
using Votv.Unreal;

// kismet-check: decode every Function and BlueprintGeneratedClass export in the pak and check the reader's invariants.
// bp-disasm <package> [function]: readable listing of a package's functions (memory offsets match kismet-dump's).
static class KismetProbe
{
	public static void Check( UnrealPak pak )
	{
		var sw = System.Diagnostics.Stopwatch.StartNew();
		int packages = 0, functions = 0, failed = 0, invariant = 0, classes = 0, classFailed = 0, entryBad = 0, mapFunctions = 0, mapFailed = 0;
		long script = 0;
		var tokens = new SortedDictionary<int, int>();
		var problems = new List<string>();
		void Note( string s ) { if ( problems.Count < 40 ) problems.Add( s ); }
		void Count( KExpr x ) { tokens[(int)x.Token] = tokens.GetValueOrDefault( (int)x.Token ) + 1; foreach ( var a in x.Args ) Count( a ); }

		foreach ( var file in pak.Files.Keys.Where( k => k.EndsWith( ".uasset" ) || k.EndsWith( ".umap" ) ).Order() )
		{
			var isMap = file.EndsWith( ".umap" );
			var stem = file[..file.LastIndexOf( '.' )];
			UnrealPackage pkg;
			try
			{
				var head = new UnrealPackage( pak, stem, headerOnly: true );
				if ( !head.Exports.Any( e => e.ClassName == "Function" ) ) continue;
				pkg = new UnrealPackage( pak, stem );
			}
			catch ( Exception ex ) { Note( $"{stem}: package {ex.Message}" ); continue; }
			packages++;
			var decoded = new Dictionary<int, KFunction>();
			for ( var i = 0; i < pkg.Exports.Count; i++ )
			{
				var e = pkg.Exports[i];
				if ( e.ClassName == "BlueprintGeneratedClass" )
				{
					classes++;
					try { KismetReader.ReadClass( pkg, e ); }
					catch ( Exception ex ) { classFailed++; Note( $"{stem}:{e.ObjectName}: class {ex.Message}" ); }
				}
				if ( e.ClassName != "Function" ) continue;
				if ( isMap ) mapFunctions++; else functions++;
				try
				{
					var f = KismetReader.ReadFunction( pkg, e );
					decoded[i + 1] = f;
					script += f.DiskSize;
					foreach ( var st in f.Statements ) Count( st );
					foreach ( var p in KismetReader.Check( f ) ) { invariant++; Note( $"{stem}:{f.Name}: {p}" ); }
				}
				catch ( Exception ex ) { if ( isMap ) mapFailed++; else failed++; Note( $"{stem}:{e.ObjectName}: {ex.Message}" ); }
			}
			// Event stubs call ExecuteUbergraph_X(EventGraphCallOffset): that offset must be an ubergraph statement start.
			foreach ( var f in decoded.Values )
				if ( f.EventGraphFunction > 0 && decoded.TryGetValue( f.EventGraphFunction, out var ug ) && !ug.StatementAt.ContainsKey( f.EventGraphCallOffset ) )
				{ entryBad++; Note( $"{stem}:{f.Name}: entry {f.EventGraphCallOffset} not a statement of {ug.Name}" ); }
		}

		Console.WriteLine( $"kismet-check: {packages} packages, functions {functions - failed}/{functions} decoded (.uasset), " +
			$"level-script functions {mapFunctions - mapFailed}/{mapFunctions} (.umap), invariant failures {invariant}, " +
			$"bad event entries {entryBad}, classes {classes - classFailed}/{classes}, script {script} bytes, {sw.Elapsed.TotalSeconds:F1}s" );
		Console.WriteLine( "tokens: " + string.Join( " ", tokens.Select( kv => $"{(EExprToken)kv.Key}={kv.Value}" ) ) );
		foreach ( var p in problems ) Console.WriteLine( "FAIL " + p );
	}

	public static void Disasm( UnrealPak pak, string path, string only )
	{
		var pkg = new UnrealPackage( pak, path );
		foreach ( var e in pkg.Exports.Where( e => e.ClassName == "BlueprintGeneratedClass" ) )
		{
			var c = KismetReader.ReadClass( pkg, e );
			Console.WriteLine( $"class {c.Name} : {pkg.ObjectName( c.Super )} flags 0x{c.ClassFlags:X} cdo {pkg.ObjectName( c.Cdo )}, {e.SerialSize} bytes, tail parsed to the export end" );
			Console.WriteLine( $"  vars: {string.Join( ", ", c.Props.Select( p => Field( pkg, p ) ) )}" );
			Console.WriteLine( $"  interfaces: {string.Join( ", ", c.Interfaces.Select( i => pkg.ObjectName( i.Class ) ) )}" );
		}
		foreach ( var e in pkg.Exports.Where( e => e.ClassName == "Function" && (only == null || e.ObjectName == only) ) )
		{
			var f = KismetReader.ReadFunction( pkg, e );
			var entry = f.EventGraphFunction != 0 ? $" -> {pkg.ObjectName( f.EventGraphFunction )}@{f.EventGraphCallOffset}" : "";
			Console.WriteLine( $"\nfunction {f.Name} flags 0x{f.Flags:X} size {f.MemSize}{entry} fp {KismetReader.Fingerprint( KismetReader.Canonical( f ) ):x16}" );
			if ( f.Props.Length > 0 ) Console.WriteLine( $"  locals: {string.Join( ", ", f.Props.Select( p => Field( pkg, p ) ) )}" );
			foreach ( var st in f.Statements ) Console.WriteLine( $"  {st.Offset,6}: {Text( pkg, st )}" );
		}
	}

	// a property with its struct/object type and container element types: "MapProperty<StrProperty, StructProperty JsonObject> m"
	static string Type( UnrealPackage pkg, KField p ) => p.Type + (p.Ref != 0 && p.Type is "StructProperty" or "ObjectProperty" or "ClassProperty" ? " " + pkg.ObjectName( p.Ref ) : "")
		+ (p.Inner.Length > 0 && p.Type != "EnumProperty" ? "<" + string.Join( ", ", p.Inner.Select( i => Type( pkg, i ) ) ) + ">" : "");
	static string Field( UnrealPackage pkg, KField p ) => Type( pkg, p ) + " " + p.Name;

	static string Obj( UnrealPackage pkg, int index )
	{
		if ( index == 0 ) return "null";
		var name = pkg.ObjectName( index ) ?? index.ToString();
		var outer = index < 0 ? pkg.Imports[-index - 1].OuterIndex : pkg.Exports[index - 1].OuterIndex;
		return outer != 0 && pkg.ClassName( outer ) != "Package" ? $"{pkg.ObjectName( outer )}.{name}" : name;
	}

	static string F( float f ) => f.ToString( "0.###", CultureInfo.InvariantCulture );

	static string Text( UnrealPackage pkg, KExpr x )
	{
		string A( int i ) => Text( pkg, x.Args[i] );
		string All( int from = 0 ) => string.Join( ", ", x.Args.Skip( from ).Select( a => Text( pkg, a ) ) );
		return x.Token switch
		{
			EExprToken.LocalVariable => x.Prop.Name,
			EExprToken.InstanceVariable => "@" + x.Prop.Name,
			EExprToken.DefaultVariable => "default." + x.Prop.Name,
			EExprToken.LocalOutVariable => "out " + x.Prop.Name,
			EExprToken.Return => "return " + A( 0 ),
			EExprToken.Jump => $"goto {x.Int}",
			EExprToken.JumpIfNot => $"if !({A( 0 )}) goto {x.Int}",
			EExprToken.Let or EExprToken.LetBool or EExprToken.LetObj or EExprToken.LetWeakObjPtr or EExprToken.LetDelegate
				or EExprToken.LetMulticastDelegate => $"{A( 0 )} = {A( 1 )}",
			EExprToken.LetValueOnPersistentFrame => $"@{x.Prop.Name} = {A( 0 )}",
			EExprToken.Context => $"{A( 0 )}.{A( 1 )}",
			EExprToken.Context_FailSilent => $"{A( 0 )}?.{A( 1 )}",
			EExprToken.ClassContext => $"{A( 0 )}::{A( 1 )}",
			EExprToken.InterfaceContext => A( 0 ),
			EExprToken.StructMemberContext => $"{A( 0 )}.{x.Prop.Name}",
			EExprToken.VirtualFunction or EExprToken.LocalVirtualFunction => $"{x.Name}({All()})",
			EExprToken.FinalFunction or EExprToken.LocalFinalFunction or EExprToken.CallMath => $"{Obj( pkg, x.Obj )}({All()})",
			EExprToken.CallMulticastDelegate => $"{A( 0 )}.Broadcast({All( 1 )})",
			EExprToken.MetaCast or EExprToken.DynamicCast or EExprToken.ObjToInterfaceCast or EExprToken.CrossInterfaceCast
				or EExprToken.InterfaceToObjCast => $"cast<{pkg.ObjectName( x.Obj )}>({A( 0 )})",
			EExprToken.IntConst or EExprToken.ByteConst or EExprToken.IntConstByte or EExprToken.SkipOffsetConst => x.Int.ToString(),
			EExprToken.FloatConst => F( (float)x.Value ),
			EExprToken.VectorConst or EExprToken.RotationConst or EExprToken.TransformConst => $"{x.Token}({string.Join( ",", ((float[])x.Value).Select( F ) )})",
			EExprToken.StringConst or EExprToken.UnicodeStringConst => $"\"{x.Name}\"",
			EExprToken.NameConst => $"'{x.Name}'",
			EExprToken.ObjectConst => Obj( pkg, x.Obj ),
			EExprToken.Self => "self",
			EExprToken.IntZero => "0",
			EExprToken.IntOne => "1",
			EExprToken.True => "true",
			EExprToken.False => "false",
			EExprToken.NoObject => "None",
			EExprToken.PushExecutionFlow => $"push {x.Int}",
			EExprToken.PopExecutionFlow => "pop",
			EExprToken.PopExecutionFlowIfNot => $"if !({A( 0 )}) pop",
			EExprToken.ComputedJump => $"goto *{A( 0 )}",
			EExprToken.ArrayGetByRef => $"{A( 0 )}[{A( 1 )}]",
			EExprToken.InstanceDelegate => $"delegate {x.Name}",
			EExprToken.BindDelegate => $"{A( 0 )} = bind({A( 1 )}.{x.Name})",
			EExprToken.TextConst => x.Int == 0 ? "text()" : $"text({A( 0 )})",
			EExprToken.StructConst => $"{pkg.ObjectName( x.Obj )}{{{All()}}}",
			EExprToken.SwitchValue => $"switch({All()})",
			_ => x.Args.Length == 0 ? x.Token.ToString() : $"{x.Token}({All()})",
		};
	}
}
