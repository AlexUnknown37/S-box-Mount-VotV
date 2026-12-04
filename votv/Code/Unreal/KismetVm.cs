using System;
using System.Collections.Generic;
using System.Linq;

namespace Votv.Unreal;

// Tree-walking interpreter for the KExpr AST from KismetReader (plan: docs/blueprint-translation.md section 3.2).
// No Sandbox references: the host (VotvBlueprintActor, M3) and probe kismet-test drive it through Natives, KObject
// bridges and Advance(). Values stay in UE form: bool, int, byte, float, string (FName/FText/FString), float[] for
// vectors/rotators/transforms, PropertyBag for structs, List<object> for arrays, KObject for objects,
// List<KDelegate> for multicast delegates.

public delegate object KNative( KCall c );

/// <summary>An object the VM can address: a Blueprint instance, an asset/CDO constant, or a host bridge/fake.</summary>
public class KObject
{
	public string Name, ClassName;
	public string[] Also = Array.Empty<string>(); // extra class/interface names IsA accepts (fakes and bridges)
	public readonly Dictionary<string, object> Vars = new();
	public Dictionary<string, KNative> Methods; // bridge/fake functions by name; win over interpreted bytecode
	/// <summary>The actor's world transform as a UE FTransform (quat x, y, z, w; translation; scale); null reads as identity.</summary>
	public Func<float[]> Pose;
	public virtual bool IsA( string cls )
	{
		if ( Array.IndexOf( Also, cls ) >= 0 ) return true;
		for ( var n = ClassName; n != null; n = KismetLib.NativeParents.GetValueOrDefault( n ) ) if ( n == cls ) return true; // cast<PrimitiveComponent> on a StaticMeshComponent
		return false;
	}
	public override string ToString() => Name;
}

/// <summary>GameplayStatics.GetObjectClass: the class of an object, which MetaCast and class equality test.</summary>
public sealed class KClassOf : KObject
{
	public KObject Of;
	public KClassOf( KObject of ) { Of = of; Name = of.ClassName; ClassName = "Class"; }
}

/// <summary>ObjectConst: an asset, class or class default object, by package path and object name.</summary>
public sealed class KAsset : KObject
{
	public string Path;
}

/// <summary>
/// A TMap value: insertion-ordered pairs (TMap iterates in insertion order until something is removed), keys compared
/// as UE compares them (FString/FName case-insensitive, numbers by value).
/// </summary>
public sealed class KMap : Dictionary<object, object>
{
	public KMap() : base( KeyComparer.Instance ) { }
	sealed class KeyComparer : IEqualityComparer<object>
	{
		public static readonly KeyComparer Instance = new();
		public new bool Equals( object a, object b ) => KismetVm.Same( a, b );
		public int GetHashCode( object o ) => o switch
		{
			null => 0,
			string s => StringComparer.OrdinalIgnoreCase.GetHashCode( s ),
			int or byte or long or float or double => KismetVm.F( o ).GetHashCode(),
			_ => o.GetHashCode(),
		};
	}
}

public sealed class KDelegate
{
	public KObject Target;
	public string Function;
	public override bool Equals( object o ) => o is KDelegate d && d.Target == Target && d.Function == Function;
	public override int GetHashCode() => (Target?.GetHashCode() ?? 0) * 31 ^ (Function?.GetHashCode() ?? 0);
}

/// <summary>Arguments of a native (shim) call. Out(i, v) writes through the i-th argument expression.</summary>
public sealed class KCall
{
	public KismetVm Vm;
	public string Key;
	public KObject Self, Caller; // context object (component, CDO, actor) and the instance whose bytecode made the call
	public object[] Args;
	public int Offset;
	internal KExpr[] Exprs;
	internal KismetVm.Frame Frame;
	public T Arg<T>( int i, T fallback = default ) => i < Args.Length && Args[i] is T t ? t : fallback;
	public void Out( int i, object v ) { if ( Exprs != null && i < Exprs.Length ) Vm.Ref( Exprs[i], Frame, Frame.Self ).Set( KismetVm.Copy( v ) ); } // no-op for host-made calls
	/// <summary>The declared property of the i-th argument when it is a variable (its struct type, for the JSON shims), and the package it is declared in.</summary>
	public (UnrealPackage Pkg, KField Field) ArgField( int i )
	{
		if ( Exprs == null || i >= Exprs.Length || Frame == null ) return default;
		var x = Exprs[i];
		if ( x.Token is EExprToken.LocalVariable or EExprToken.LocalOutVariable )
			return (Frame.Owner.Pkg, Frame.Fn.Props.FirstOrDefault( p => p.Name == x.Prop.Name ));
		if ( x.Token == EExprToken.InstanceVariable && Frame.Self is BpInstance bi )
			foreach ( var k in bi.Class.Chain() )
				if ( k.Class.Props.FirstOrDefault( p => p.Name == x.Prop.Name ) is { } f ) return (k.Pkg, f);
		return default;
	}
}

public sealed class BpClass
{
	public string Path, Name, NativeSuper;
	public UnrealPackage Pkg;
	public KClass Class;
	public BpClass Super;
	public string[] Interfaces;
	public PropertyBag Defaults; // CDO tagged properties, ObjectRefs resolved to KAsset
	public (string Var, string Class)[] Components; // SCS nodes of this class only
	public Dictionary<string, string> ChildActors = new(); // SCS ChildActorComponent var -> its ChildActorClass package
	public KTimelineTemplate[] Timelines = Array.Empty<KTimelineTemplate>(); // this class's timeline components
	public (string Component, string Delegate, string Function)[] Bindings = Array.Empty<(string, string, string)>(); // ComponentDelegateBinding (bound component events)
	public readonly Dictionary<string, PropertyBag> Templates = new(); // SCS var -> its component template's tagged properties (BoxExtent, RelativeLocation, ...)
	public string RootVar; // the SCS root node of this class (null when it adds none)
	public readonly Dictionary<string, UnrealPackage.Export> FunctionExports = new();
	readonly Dictionary<string, KFunction> _decoded = new();

	public KFunction Function( string name )
	{
		if ( _decoded.TryGetValue( name, out var f ) ) return f;
		if ( !FunctionExports.TryGetValue( name, out var e ) ) return null;
		return _decoded[name] = KismetReader.ReadFunction( Pkg, e );
	}

	/// <summary>Virtual lookup up the class chain.</summary>
	public (BpClass Owner, KFunction Fn) Find( string name )
	{
		for ( var c = this; c != null; c = c.Super )
			if ( c.FunctionExports.ContainsKey( name ) ) return (c, c.Function( name ));
		return default;
	}

	public IEnumerable<BpClass> Chain() { for ( var c = this; c != null; c = c.Super ) yield return c; }

	public bool IsA( string cls )
	{
		BpClass root = null;
		foreach ( var c in Chain() ) { if ( c.Name == cls || Array.IndexOf( c.Interfaces, cls ) >= 0 ) return true; root = c; }
		for ( var n = root.NativeSuper; n != null; n = KismetLib.NativeParents.GetValueOrDefault( n ) ) if ( n == cls ) return true; // Cast<Actor> on a Character BP
		return false;
	}

	public KFunction Ubergraph => FunctionExports.Keys.FirstOrDefault( n => n.StartsWith( "ExecuteUbergraph_" ) ) is { } n ? Function( n ) : null;
}

public sealed class BpInstance : KObject
{
	public BpClass Class;
	public bool Faulted;
	/// <summary>K2_DestroyActor ran: calls into it are skipped and IsValid is false, as for a pending-kill actor.</summary>
	public bool Destroyed;
	/// <summary>AActor::PrimaryActorTick: enabled state, interval, and the VM clock of the next and last tick (registered by KismetVm.BeginPlay).</summary>
	public bool TickEnabled;
	public float TickInterval;
	internal double NextTick, LastTick;
	public readonly Dictionary<BpClass, Dictionary<string, object>> Frames = new(); // persistent ubergraph frames
	public override bool IsA( string cls ) => Class.IsA( cls ) || base.IsA( cls );
}

/// <summary>A by-reference slot: a dictionary entry (locals, vars, struct member), a list element, or N floats of a float[] (vector members).</summary>
public sealed class KRef
{
	public IDictionary<string, object> D;
	public string K;
	public List<object> L;
	public float[] A;
	public int I, N;
	public object Get() => D != null ? (D.TryGetValue( K, out var v ) ? v : null)
		: A != null ? (N == 1 ? A[I] : A[I..(I + N)])
		: L != null && I >= 0 && I < L.Count ? L[I] : null;
	public void Set( object v )
	{
		if ( D != null ) D[K] = v;
		else if ( A != null ) { if ( N == 1 ) A[I] = KismetVm.F( v ); else if ( v is float[] f ) Array.Copy( f, 0, A, I, Math.Min( N, f.Length ) ); }
		else if ( L != null && I >= 0 && I < L.Count ) L[I] = v;
	}

	/// <summary>Member slot of a struct value: PropertyBag by name; float[] (Vector, Rotator, LinearColor, Transform) by UE member name.</summary>
	// shortcut: a multi-float member (Transform.Translation) reads as a copy, so a write to its X is lost; fix when a target does that
	public static KRef Member( object s, string name )
	{
		if ( s is PropertyBag b ) return new KRef { D = b, K = name };
		if ( s is not float[] a ) return null;
		var (i, n) = name switch
		{
			"X" or "Pitch" or "R" => (0, 1), "Y" or "Yaw" or "G" => (1, 1), "Z" or "Roll" or "B" => (2, 1), "W" or "A" => (3, 1),
			"Rotation" => (0, 4), "Translation" => (4, 3), "Scale3D" => (7, 3), _ => (-1, 0),
		};
		return i >= 0 && i + n <= a.Length ? new KRef { A = a, I = i, N = n } : null;
	}
}

public sealed partial class KismetVm
{
	const ulong CPF_Parm = 0x80, CPF_OutParm = 0x100, CPF_ReturnParm = 0x400;
	const int MaxDepth = 64, MaxSteps = 1_000_000;

	public readonly Func<string, UnrealPackage> Open; // pak path ("VotV/Content/x") -> package
	public readonly Dictionary<string, KNative> Natives = new(); // "Owner.Function" -> shim or bridge
	public readonly Dictionary<string, int> Unbound = new(); // unbound native keys -> call count
	public Action<string> Log = _ => { };
	public Action<string> Trace; // every native and Blueprint call, when set
	public Random Rng = new();
	public int AccessedNone;
	readonly Dictionary<string, BpClass> _classes = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, KAsset> _assets = new( StringComparer.OrdinalIgnoreCase );
	readonly HashSet<string> _logged = new();
	int _depth, _steps;

	public KismetVm( Func<string, UnrealPackage> open ) { Open = open; KismetLib.Register( this ); }

	public static string PakPath( string path ) =>
		path.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) ? "VotV/Content/" + path[6..] : path;

	void Once( string key, string message ) { if ( _logged.Add( key ) ) Log( message ); }

	// ---- classes and instances ----

	public BpClass Load( string path )
	{
		path = PakPath( path );
		if ( _classes.TryGetValue( path, out var cached ) ) return cached;
		var pkg = Open( path );
		var index = pkg.Exports.FindIndex( e => e.ClassName.EndsWith( "BlueprintGeneratedClass" ) ); // also Widget/Anim BPs
		if ( index < 0 ) throw new InvalidOperationException( $"{path}: no BlueprintGeneratedClass" );
		var kc = KismetReader.ReadClass( pkg, pkg.Exports[index] );
		var c = new BpClass { Path = path, Name = kc.Name, Pkg = pkg, Class = kc };
		_classes[path] = c; // before the super load, so a broken cycle cannot recurse
		foreach ( var e in pkg.Exports )
			if ( e.ClassName == "Function" && e.OuterIndex == index + 1 ) c.FunctionExports[e.ObjectName] = e;
		if ( kc.Super < 0 && pkg.ClassName( kc.Super ) == "BlueprintGeneratedClass" ) c.Super = Load( pkg.ImportPackagePath( kc.Super ) );
		else c.NativeSuper = pkg.ObjectName( kc.Super );
		c.Interfaces = kc.Interfaces.Select( i => pkg.ObjectName( i.Class ) ).ToArray();
		c.Defaults = kc.Cdo > 0 ? (PropertyBag)Resolve( pkg, PropertyReader.ReadTagged( pkg, pkg.ExportReader( pkg.Exports[kc.Cdo - 1] ) ) ) : new PropertyBag();
		var scsNames = new Dictionary<int, string>(); // SCS_Node export index -> variable
		c.Components = pkg.Exports.Select( ( e, i ) => (e, i) ).Where( x => x.e.ClassName == "SCS_Node" ).Select( x =>
		{
			var e = x.e;
			var bag = PropertyReader.ReadTagged( pkg, pkg.ExportReader( e ) );
			var (name, type) = (bag.Get<string>( "InternalVariableName" ), bag.Get<ObjectRef>( "ComponentClass" ) is { Index: not 0 } r ? pkg.ObjectName( r.Index ) : null);
			scsNames[x.i + 1] = name;
			if ( name != null && bag.Get<ObjectRef>( "ComponentTemplate" ) is { Index: > 0 } tpl )
				try { c.Templates[name] = (PropertyBag)Resolve( pkg, Tagged( pkg, tpl.Index ) ); } catch ( Exception ex ) { Once( "tpl:" + path + name, $"[kismet] {path}.{name}: component template unreadable ({ex.Message})" ); }
			if ( type == "ChildActorComponent" && name != null && bag.Get<ObjectRef>( "ComponentTemplate" ) is { Index: > 0 } t
				&& Tagged( pkg, t.Index ).Get<ObjectRef>( "ChildActorClass" ) is { Index: < 0 } child && pkg.ImportPackagePath( child.Index ) is { } childPath )
				c.ChildActors[name] = childPath;
			return (name, type);
		} ).ToArray();
		if ( pkg.FindExport( "SimpleConstructionScript" ) is { } scs && PropertyReader.ReadTagged( pkg, pkg.ExportReader( scs ) ).Array( "RootNodes" ).OfType<ObjectRef>().FirstOrDefault() is { Index: > 0 } root )
			c.RootVar = scsNames.GetValueOrDefault( root.Index );
		// UBlueprintGeneratedClass::Timelines and DynamicBindingObjects (the component events the class binds at spawn)
		c.Timelines = kc.Tagged.Array( "Timelines" ).OfType<ObjectRef>().Where( r => r.Index > 0 ).Select( r => KTimelineTemplate.Read( pkg, Tagged( pkg, r.Index ) ) ).ToArray();
		c.Bindings = kc.Tagged.Array( "DynamicBindingObjects" ).OfType<ObjectRef>().Where( r => r.Index > 0 && pkg.Exports[r.Index - 1].ClassName == "ComponentDelegateBinding" )
			.SelectMany( r => Tagged( pkg, r.Index ).Array( "ComponentDelegateBindings" ).OfType<PropertyBag>() )
			.Select( b => (b.Get<string>( "ComponentPropertyName" ), b.Get<string>( "DelegatePropertyName" ), b.Get<string>( "FunctionNameToBind" )) ).ToArray();
		return c;
	}

	static PropertyBag Tagged( UnrealPackage pkg, int export ) => PropertyReader.ReadTagged( pkg, pkg.ExportReader( pkg.Exports[export - 1] ) );

	/// <summary>Converts PropertyReader output to VM values (ObjectRef to KAsset, or to what <paramref name="local"/> returns for an export, e.g. a placed actor's instance), recursively.</summary>
	public object Resolve( UnrealPackage pkg, object v, Func<int, KObject> local = null ) => v switch
	{
		ObjectRef r => r.Index == 0 ? null : r.Index > 0 && local?.Invoke( r.Index ) is { } o ? o : Asset( pkg, r.Index ),
		string s when s.Contains( "::" ) => EnumConst( pkg, s ),
		PropertyBag b => Bag( b.StructName, b.ToDictionary( kv => kv.Key, kv => Resolve( pkg, kv.Value, local ) ) ),
		List<object> l => l.Select( x => Resolve( pkg, x, local ) ).ToList(),
		_ => v,
	};

	/// <summary>
	/// A user enum value as PropertyReader gives it ("enum_gamemode::NewEnumerator4") to its byte value, from the enum asset
	/// the package imports (UEnum::Names), so CDO and placed enum vars compare with the bytecode's byte constants.
	/// Native enums ("ECollisionEnabled::QueryOnly") stay strings.
	/// </summary>
	object EnumConst( UnrealPackage pkg, string s )
	{
		var sep = s.IndexOf( "::", StringComparison.Ordinal );
		var enumName = s[..sep];
		var i = pkg.Imports.FindIndex( m => m.ObjectName == enumName && m.ClassName == "UserDefinedEnum" );
		if ( i >= 0 && pkg.ImportPackagePath( -i - 1 ) is { } path && EnumValues( path ) is { } names )
			foreach ( var (n, v) in names ) if ( n == s ) return (byte)v;
		// shortcut: an enum the package does not import reads NewEnumeratorN as N (true until an enumerator is reordered in the editor); read its asset if one is ever reordered
		var tail = s[(sep + 2)..];
		return i < 0 && tail.StartsWith( "NewEnumerator", StringComparison.Ordinal ) && int.TryParse( tail[13..], out var k ) ? (byte)k : s;
	}

	readonly Dictionary<string, (string Name, long Value)[]> _enums = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>UEnum::Names of an enum asset (full names with values, the _MAX entry included), or null when unreadable.</summary>
	public (string Name, long Value)[] EnumValues( string path )
	{
		path = PakPath( path );
		if ( _enums.TryGetValue( path, out var cached ) ) return cached;
		(string, long)[] names = null;
		try
		{
			var pkg = Open( path );
			if ( pkg.Exports.FirstOrDefault( x => x.ClassName is "UserDefinedEnum" or "Enum" ) is { } e )
			{
				var r = pkg.ExportReader( e );
				PropertyReader.ReadTagged( pkg, r );
				if ( r.I32() != 0 ) r.Skip( 16 ); // UObject::Serialize: lazy-object guid flag, then the guid
				names = new (string, long)[r.I32()];
				for ( var i = 0; i < names.Length; i++ ) names[i] = (pkg.Name( r ), r.I64());
			}
		}
		catch ( Exception ex ) { Once( "enum:" + path, $"[kismet] {path}: enum unreadable ({ex.Message})" ); names = null; }
		return _enums[path] = names;
	}

	static PropertyBag Bag( string structName, Dictionary<string, object> d )
	{
		var b = new PropertyBag { StructName = structName };
		foreach ( var kv in d ) b[kv.Key] = kv.Value;
		return b;
	}

	public KAsset Asset( UnrealPackage pkg, int index )
	{
		var name = pkg.ObjectName( index );
		var path = index < 0 ? pkg.ImportPackagePath( index ) : pkg.Path;
		var key = path + ":" + name;
		if ( !_assets.TryGetValue( key, out var a ) ) _assets[key] = a = new KAsset { Name = name, ClassName = pkg.ClassName( index ), Path = path };
		return a;
	}

	/// <summary>New instance: type defaults for every variable up the chain, then the CDO values, parent first.</summary>
	public BpInstance Spawn( BpClass cls, string name )
	{
		var inst = new BpInstance { Class = cls, Name = name, ClassName = cls.Name };
		var chain = cls.Chain().Reverse().ToList();
		foreach ( var c in chain ) foreach ( var p in c.Class.Props ) inst.Vars[p.Name] = Default( c.Pkg, p );
		foreach ( var c in chain ) foreach ( var kv in c.Defaults ) if ( !kv.Key.Contains( '[' ) ) inst.Vars[kv.Key] = Copy( kv.Value );
		foreach ( var c in chain ) foreach ( var t in c.Timelines ) inst.Vars[t.Variable] = new KTimeline( inst, t );
		return inst;
	}

	/// <summary>
	/// Sets every SCS component variable up the chain to <paramref name="make"/>(var, class). A ChildActorComponent also
	/// gets its child actor (@ChildActor): an instance of its class with its own components, never started.
	/// </summary>
	// shortcut: child actors are not run (no BeginPlay, no ticks); only casts and calls on their components work, enough for door_C's navModifierBox
	public void AttachComponents( BpInstance inst, Func<string, string, KObject> make, int depth = 0 )
	{
		foreach ( var c in inst.Class.Chain() )
			foreach ( var (v, type) in c.Components )
			{
				if ( v == null ) continue;
				var comp = make( v, type );
				inst.Vars[v] = comp;
				if ( comp != null && c.Templates.TryGetValue( v, out var tpl ) )
					foreach ( var kv in tpl ) if ( !kv.Key.Contains( '[' ) ) comp.Vars.TryAdd( kv.Key, Copy( kv.Value ) ); // the host's placed values win
				if ( depth > 0 || !c.ChildActors.TryGetValue( v, out var path ) || comp == null ) continue;
				try
				{
					var child = Spawn( Load( path ), $"{inst.Name}.{v}.child" );
					AttachComponents( child, ( cv, ct ) => new KObject { Name = $"{child.Name}.{cv}", ClassName = ct }, depth + 1 );
					comp.Vars["ChildActor"] = child;
				}
				catch ( Exception ex ) { Once( "child:" + path, $"[kismet] {inst.Name}.{v}: child actor {path} unreadable ({ex.Message})" ); }
			}
	}

	public static object Default( UnrealPackage pkg, KField f ) => f.Type switch
	{
		"BoolProperty" => false,
		"IntProperty" => 0,
		"FloatProperty" => 0f,
		"ByteProperty" or "EnumProperty" => (byte)0,
		"Int64Property" => 0L,
		"DoubleProperty" => 0d,
		"NameProperty" => "None",
		"StrProperty" or "TextProperty" => "",
		"ArrayProperty" or "SetProperty" => new List<object>(),
		"MulticastInlineDelegateProperty" or "MulticastDelegateProperty" or "MulticastSparseDelegateProperty" => new List<KDelegate>(),
		"StructProperty" => pkg.ObjectName( f.Ref ) switch
		{
			"Vector" or "Rotator" => new float[3],
			"Vector2D" => new float[2],
			"LinearColor" or "Quat" => new float[4],
			"Transform" => new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 1, 1 },
			var s => new PropertyBag { StructName = s },
		},
		"MapProperty" => new KMap(),
		_ => null, // object, class, interface, delegate
	};

	/// <summary>Value-semantics copy for Let: containers, structs and vectors are cloned; objects are shared.</summary>
	public static object Copy( object v ) => v switch
	{
		List<object> l => l.Select( Copy ).ToList(),
		List<KDelegate> l => new List<KDelegate>( l ),
		KMap m => CopyMap( m ),
		PropertyBag b => Bag( b.StructName, b.ToDictionary( kv => kv.Key, kv => Copy( kv.Value ) ) ),
		float[] f => (float[])f.Clone(),
		_ => v,
	};

	static KMap CopyMap( KMap m )
	{
		var c = new KMap();
		foreach ( var kv in m ) c[Copy( kv.Key )] = Copy( kv.Value );
		return c;
	}

	// ---- entry points ----

	/// <summary>
	/// Calls a function on an object by name (virtual lookup, bridges first). Returns the callee's locals so callers can
	/// read out params, or null when there is no such function. An exception faults the instance whose bytecode was
	/// running (logged), aborts the whole entry, and later calls to that instance are skipped.
	/// </summary>
	public Dictionary<string, object> Call( KObject target, string function, params object[] args )
	{
		var depth = _depth;
		try
		{
			if ( depth == 0 ) _steps = 0; // a bridge may call back in: the guards then cover the whole outer entry
			return Invoke( target, function, args );
		}
		catch ( KFault ex )
		{
			Log( $"[kismet] {target?.Name}.{function} aborted: {ex.Message}" );
			return null;
		}
		finally { _depth = depth; }
	}

	/// <summary>Script error: the instance named in the message is faulted; the exception unwinds the whole entry.</summary>
	sealed class KFault : Exception { public KFault( string message, Exception inner ) : base( message, inner ) { } }

	Dictionary<string, object> Invoke( KObject target, string function, object[] args )
	{
		if ( target is BpInstance { Faulted: true } or BpInstance { Destroyed: true } ) return null; // keeps its last state until the map reloads
		if ( target?.Methods != null && target.Methods.TryGetValue( function, out var m ) )
		{
			m( new KCall { Vm = this, Key = function, Self = target, Args = args, Exprs = Array.Empty<KExpr>() } );
			return new();
		}
		if ( target is not BpInstance bi ) return null;
		var (owner, fn) = bi.Class.Find( function );
		return fn == null ? null : Run( bi, owner, fn, args );
	}

	/// <summary>
	/// Runs a Blueprint class's function on any object as its self (an interpreted bridge: mainGamemode_C.calcServerEff on
	/// the gamemode bridge object), returning its locals for the outs, or null when the class has no such function.
	/// </summary>
	public Dictionary<string, object> CallAs( KObject self, BpClass cls, string function, params object[] args )
	{
		var (owner, fn) = cls.Find( function );
		if ( fn == null || fn.Name.StartsWith( "ExecuteUbergraph_" ) ) return null;
		var depth = _depth;
		try
		{
			if ( depth == 0 ) _steps = 0;
			return Run( self, owner, fn, args );
		}
		catch ( KFault ex )
		{
			Log( $"[kismet] {self?.Name}.{function} aborted: {ex.Message}" );
			return null;
		}
		finally { _depth = depth; }
	}

	// ---- latent actions and timers (host clock) ----

	sealed class Latent
	{
		public KObject Target;
		public string Function;
		public int Linkage, Uuid, Handle;
		public double Due, Interval;
		public KDelegate Timer;
		public bool Loop;
	}

	readonly List<Latent> _latent = new();
	int _handles;
	public double Now;
	public int Pending => _latent.Count;
	public IEnumerable<(KObject Target, string Function, int Linkage, double Due)> Latents => _latent.Select( l => (l.Target ?? l.Timer?.Target, l.Function ?? l.Timer?.Function, l.Linkage, l.Due) );

	/// <summary>Delay / RetriggerableDelay. A pending uuid on the same target ignores Delay and resets RetriggerableDelay.</summary>
	public void Delay( PropertyBag info, double seconds, bool retrigger )
	{
		var target = info.Get<KObject>( "CallbackTarget" );
		var uuid = info.Get( "UUID", 0 );
		var pending = _latent.Find( l => l.Timer == null && l.Target == target && l.Uuid == uuid );
		if ( pending != null ) { if ( retrigger ) pending.Due = Now + seconds; return; }
		_latent.Add( new Latent { Target = target, Function = info.Get<string>( "ExecutionFunction" ), Linkage = info.Get( "Linkage", 0 ), Uuid = uuid, Due = Now + seconds } );
	}

	/// <summary>K2_SetTimerDelegate: replaces the delegate's running timer; time &lt;= 0 (or no delegate) only clears it (handle 0).</summary>
	public int SetTimer( KDelegate d, double seconds, bool loop, double initialDelay = 0 )
	{
		if ( d?.Target == null ) return 0;
		_latent.RemoveAll( l => d.Equals( l.Timer ) );
		if ( seconds <= 0 ) return 0;
		_latent.Add( new Latent { Timer = d, Due = Now + seconds + initialDelay, Interval = seconds, Loop = loop, Handle = ++_handles } );
		return _handles;
	}

	public void ClearTimer( int handle ) => _latent.RemoveAll( l => l.Handle == handle && handle != 0 );

	/// <summary>Drops every Delay, timer, playing timeline and tick that would resume on <paramref name="target"/> (its actor was destroyed).</summary>
	public void Forget( KObject target )
	{
		_latent.RemoveAll( l => l.Target == target || l.Timer?.Target == target );
		_playing.RemoveAll( t => t.Owner == target );
		if ( target is BpInstance bi ) _actors.Remove( bi );
	}

	// ---- actors in play: ticks, destruction, GetAllActorsOfClass ----

	readonly List<BpInstance> _actors = new();
	/// <summary>Actors that began play and are not destroyed, in begin order (GetAllActorsOfClass walks them).</summary>
	public IReadOnlyList<BpInstance> Actors => _actors;
	/// <summary>The seconds of the current Advance (GameplayStatics.GetWorldDeltaSeconds).</summary>
	public float Delta;
	/// <summary>Seconds of the ReceiveTick being dispatched (0 outside one): engine shims tell a per-frame tick's change from a one-off.</summary>
	public float TickDelta { get; private set; }

	/// <summary>
	/// AActor::BeginPlay as UE 4.27 orders it: the actor's tick function registers first (enabled when the class can tick and
	/// PrimaryActorTick.bStartWithTickEnabled), then ReceiveBeginPlay runs, which may change it. An enabled tick runs on the
	/// next frame and then every TickInterval (UE queues enabled ticks first and only then cools interval ones down).
	/// </summary>
	public void BeginPlay( BpInstance inst )
	{
		if ( inst == null || _actors.Contains( inst ) ) return;
		_actors.Add( inst );
		var (canTick, start, interval) = TickSettings( inst.Class );
		(inst.TickEnabled, inst.TickInterval, inst.LastTick, inst.NextTick) = (canTick && start, interval, Now, Now);
		// an AutoPlay timeline's component auto-activates when it registers, before BeginPlay (UTimelineComponent::Activate plays it)
		foreach ( var t in inst.Vars.Values.OfType<KTimeline>().Where( t => t.T.AutoPlay && t.Owner == inst ).ToList() ) TimelinePlay( t, false );
		Call( inst, "ReceiveBeginPlay" );
	}

	/// <summary>
	/// PrimaryActorTick from the CDOs, parent first and member by member (a child's CDO stores only what it changes).
	/// A Blueprint that implements ReceiveTick can tick: the Blueprint compiler sets bCanEverTick for it.
	/// </summary>
	public static (bool CanTick, bool StartEnabled, float Interval) TickSettings( BpClass cls )
	{
		var (start, interval) = (true, 0f);
		foreach ( var k in cls.Chain().Reverse() )
			if ( k.Defaults.Get<PropertyBag>( "PrimaryActorTick" ) is { } t )
				(start, interval) = (t.Get( "bStartWithTickEnabled", start ), t.Get( "TickInterval", interval ));
		return (cls.Find( "ReceiveTick" ).Fn != null, start, interval);
	}

	/// <summary>Actor.SetActorTickEnabled: only an actor that can tick changes state (FTickFunction::SetTickFunctionEnable).</summary>
	public void SetTickEnabled( BpInstance inst, bool on )
	{
		if ( inst == null || inst.TickEnabled == on || !TickSettings( inst.Class ).CanTick ) return;
		inst.TickEnabled = on;
		if ( on ) (inst.LastTick, inst.NextTick) = (Now, Now); // re-enabled: ticks on the next frame, as a newly enabled tick function does
	}

	/// <summary>Actor.SetActorTickInterval: the next tick is a full new interval away (FTickFunction::UpdateTickIntervalAndCoolDown reschedules).</summary>
	// shortcut: recalled UE 4.27 rescheduling (the cooldown restarts at the new interval), not checked against the engine; check it if a ticker's period ever matters to a frame
	public void SetTickInterval( BpInstance inst, float seconds )
	{
		if ( inst == null ) return;
		inst.TickInterval = Math.Max( 0, seconds );
		inst.NextTick = Now + inst.TickInterval;
	}

	/// <summary>
	/// K2_DestroyActor: AActor::Destroyed routes EndPlay (reason Destroyed) and then ReceiveDestroyed; afterwards its latents,
	/// timers, timelines and tick are dropped and calls into it are skipped.
	/// </summary>
	public void Destroy( BpInstance inst )
	{
		if ( inst == null || inst.Destroyed ) return;
		Call( inst, "ReceiveEndPlay", (byte)0 );
		Call( inst, "ReceiveDestroyed" );
		inst.Destroyed = true;
		Forget( inst );
	}

	/// <summary>
	/// ReceiveTick for every enabled actor whose interval has elapsed, with the time since its last tick (UE passes an
	/// interval tick the elapsed time, not the frame delta). Ticks run before latents and timelines, as an actor's tick
	/// runs ReceiveTick and then its latent actions.
	/// </summary>
	void TickActors()
	{
		foreach ( var a in _actors.ToList() )
		{
			if ( !a.TickEnabled || a.Faulted || a.Destroyed || a.NextTick > Now + 1e-9 ) continue;
			var dt = (float)(Now - a.LastTick);
			(a.LastTick, a.NextTick) = (Now, Now + a.TickInterval);
			TickDelta = dt;
			try { Call( a, "ReceiveTick", dt ); }
			finally { TickDelta = 0; }
		}
	}

	/// <summary>
	/// Advances the clock: due actor ticks, then due latents in due order (ones added while draining wait for the next
	/// call), then playing timelines. UE runs ReceiveTick, then the actor's latent actions, in its own tick, before its components'.
	/// </summary>
	public void Advance( double seconds )
	{
		Now += seconds;
		Delta = (float)seconds;
		TickActors();
		Drain();
		TickTimelines( (float)seconds );
	}

	void Drain()
	{
		foreach ( var l in _latent.Where( l => l.Due <= Now ).OrderBy( l => l.Due ).ToList() )
		{
			if ( !_latent.Contains( l ) ) continue; // cleared by an earlier callback in this drain
			// shortcut: a looping timer fires at most once per Advance (UE catches up); fine at frame-sized steps
			if ( l.Loop && l.Interval > 0 ) l.Due += l.Interval; else _latent.Remove( l );
			if ( l.Timer != null ) Call( l.Timer.Target, l.Timer.Function );
			else Call( l.Target, l.Function, l.Linkage );
		}
	}

	// ---- interpreter ----

	internal sealed class Frame
	{
		public KObject Self;
		public BpClass Owner;
		public KFunction Fn;
		public Dictionary<string, object> Locals;
	}

	readonly Dictionary<KFunction, (KField[] Params, KField Ret)> _sigs = new();

	/// <summary>Parameters in call order (no return value) and the return property, cached per function.</summary>
	(KField[] Params, KField Ret) Sig( KFunction fn )
	{
		if ( !_sigs.TryGetValue( fn, out var s ) )
			_sigs[fn] = s = (fn.Props.Where( p => (p.Flags & CPF_Parm) != 0 && (p.Flags & CPF_ReturnParm) == 0 ).ToArray(), fn.Props.FirstOrDefault( p => (p.Flags & CPF_ReturnParm) != 0 ));
		return s;
	}

	Dictionary<string, object> Frame0( BpInstance bi, BpClass owner )
	{
		if ( bi.Frames.TryGetValue( owner, out var d ) ) return d;
		d = new Dictionary<string, object>();
		foreach ( var p in owner.Ubergraph?.Props ?? Array.Empty<KField>() ) d[p.Name] = Default( owner.Pkg, p );
		return bi.Frames[owner] = d;
	}

	Dictionary<string, object> Run( KObject self, BpClass owner, KFunction fn, object[] args )
	{
		if ( ++_depth > MaxDepth ) throw new InvalidOperationException( $"recursion deeper than {MaxDepth} at {owner.Name}.{fn.Name}" );
		try
		{
			Trace?.Invoke( $"{owner.Name}.{fn.Name}({string.Join( ", ", args.Select( Show ) )})" );
			Dictionary<string, object> locals;
			if ( fn.Name.StartsWith( "ExecuteUbergraph_" ) )
				locals = Frame0( self as BpInstance ?? throw new InvalidOperationException( $"ubergraph on non-instance {self}" ), owner );
			else
			{
				locals = new Dictionary<string, object>();
				foreach ( var p in fn.Props ) locals[p.Name] = Default( owner.Pkg, p );
			}
			var ps = Sig( fn ).Params;
			for ( var i = 0; i < ps.Length && i < args.Length; i++ ) locals[ps[i].Name] = Copy( args[i] );
			Exec( new Frame { Self = self, Owner = owner, Fn = fn, Locals = locals } );
			return locals;
		}
		catch ( Exception ex ) when ( ex is not KFault )
		{
			if ( self is BpInstance bi ) bi.Faulted = true;
			throw new KFault( $"{self?.Name} ({owner.Name}).{fn.Name} faulted: {ex.Message}", ex );
		}
		finally { _depth--; }
	}

	void Exec( Frame f )
	{
		var st = f.Fn.Statements;
		var flow = new Stack<int>();
		var pc = 0;
		int At( int offset ) => offset == f.Fn.MemSize ? st.Length
			: f.Fn.StatementAt.TryGetValue( offset, out var i ) ? i : throw new InvalidOperationException( $"{f.Fn.Name}: jump to {offset} is not a statement" );
		int Pop( KExpr x ) => flow.Count > 0 ? At( flow.Pop() ) : throw new InvalidOperationException( $"{f.Fn.Name}@{x.Offset}: pop from an empty flow stack" );

		while ( pc < st.Length )
		{
			if ( ++_steps > MaxSteps ) throw new InvalidOperationException( $"more than {MaxSteps} statements (runaway loop) in {f.Fn.Name}" );
			var x = st[pc++];
			switch ( x.Token )
			{
				case EExprToken.Jump: pc = At( x.Int ); break;
				case EExprToken.JumpIfNot: if ( !B( Eval( x.Args[0], f, f.Self ) ) ) pc = At( x.Int ); break;
				case EExprToken.ComputedJump: pc = At( I( Eval( x.Args[0], f, f.Self ) ) ); break;
				case EExprToken.PushExecutionFlow: flow.Push( x.Int ); break;
				case EExprToken.PopExecutionFlow: pc = Pop( x ); break;
				case EExprToken.PopExecutionFlowIfNot: if ( !B( Eval( x.Args[0], f, f.Self ) ) ) pc = Pop( x ); break;
				case EExprToken.Return: case EExprToken.EndOfScript: return;
				case EExprToken.Let: case EExprToken.LetBool: case EExprToken.LetObj: case EExprToken.LetWeakObjPtr:
				case EExprToken.LetDelegate: case EExprToken.LetMulticastDelegate:
					Ref( x.Args[0], f, f.Self ).Set( Copy( Eval( x.Args[1], f, f.Self ) ) ); break;
				case EExprToken.LetValueOnPersistentFrame:
					Frame0( f.Self as BpInstance ?? throw new InvalidOperationException( "persistent frame on non-instance" ), f.Owner )[x.Prop.Name] = Copy( Eval( x.Args[0], f, f.Self ) );
					break;
				case EExprToken.SetArray:
					Ref( x.Args[0], f, f.Self ).Set( x.Args.Skip( 1 ).Select( a => Copy( Eval( a, f, f.Self ) ) ).ToList() ); break;
				case EExprToken.AddMulticastDelegate: case EExprToken.RemoveMulticastDelegate: case EExprToken.ClearMulticastDelegate:
					{
						var r = Ref( x.Args[0], f, f.Self );
						if ( r.Get() is not List<KDelegate> list ) r.Set( list = new List<KDelegate>() );
						if ( x.Token == EExprToken.ClearMulticastDelegate ) list.Clear();
						else if ( Eval( x.Args[1], f, f.Self ) is KDelegate d )
						{
							if ( x.Token == EExprToken.RemoveMulticastDelegate ) list.Remove( d );
							else if ( !list.Contains( d ) ) list.Add( d ); // AddUnique keeps the existing position
						}
						break;
					}
				case EExprToken.BindDelegate:
					Ref( x.Args[0], f, f.Self ).Set( new KDelegate { Target = Eval( x.Args[1], f, f.Self ) as KObject, Function = x.Name } ); break;
				default: Eval( x, f, f.Self ); break;
			}
		}
	}

	/// <summary>Assignable reference for a Let target or an out argument.</summary>
	internal KRef Ref( KExpr x, Frame f, KObject ctx )
	{
		switch ( x.Token )
		{
			case EExprToken.LocalVariable: case EExprToken.LocalOutVariable: return new KRef { D = f.Locals, K = x.Prop.Name };
			case EExprToken.InstanceVariable: case EExprToken.DefaultVariable:
				return ctx == null ? Dead() : new KRef { D = ctx.Vars, K = x.Prop.Name };
			case EExprToken.Context: case EExprToken.Context_FailSilent: case EExprToken.ClassContext:
				return Eval( x.Args[0], f, ctx ) is KObject o ? Ref( x.Args[1], f, o ) : None( f, x, Dead() );
			case EExprToken.InterfaceContext: return Ref( x.Args[0], f, ctx );
			case EExprToken.StructMemberContext:
				return KRef.Member( Eval( x.Args[0], f, ctx ), x.Prop.Name ) ?? Dead();
			case EExprToken.ArrayGetByRef:
				return new KRef { L = Eval( x.Args[0], f, ctx ) as List<object>, I = I( Eval( x.Args[1], f, f.Self ) ) };
			default: throw new NotSupportedException( $"{f.Fn.Name}@{x.Offset}: {x.Token} is not assignable" );
		}
	}

	static KRef Dead() => new() { D = new Dictionary<string, object>(), K = "" };

	T None<T>( Frame f, KExpr x, T value )
	{
		AccessedNone++;
		Once( $"none:{f.Owner.Name}.{f.Fn.Name}@{x.Offset}", $"[kismet] {f.Owner.Name}.{f.Fn.Name}@{x.Offset}: Accessed None, skipped" );
		return value;
	}

	object Eval( KExpr x, Frame f, KObject ctx )
	{
		switch ( x.Token )
		{
			case EExprToken.LocalVariable: case EExprToken.LocalOutVariable:
				return f.Locals.TryGetValue( x.Prop.Name, out var lv ) ? lv : null;
			case EExprToken.InstanceVariable: case EExprToken.DefaultVariable: // shortcut: DefaultVariable reads the instance, fine until a class reads a CDO it changed
				return ctx != null && ctx.Vars.TryGetValue( x.Prop.Name, out var iv ) ? iv : null;
			case EExprToken.Context: case EExprToken.Context_FailSilent: case EExprToken.ClassContext:
				return Eval( x.Args[0], f, ctx ) is KObject o ? Eval( x.Args[1], f, o ) : None<object>( f, x, null );
			case EExprToken.InterfaceContext: case EExprToken.Skip: case EExprToken.SoftObjectConst:
				return Eval( x.Args[0], f, ctx );
			case EExprToken.MetaCast: // Cast<SomeClass>(a class): the class when it is that class or a subclass, else None
				{
					var v = Eval( x.Args[0], f, ctx );
					return ClassIsA( v, f.Owner.Pkg.ObjectName( x.Obj ) ) ? v : null;
				}
			case EExprToken.StructMemberContext:
				return KRef.Member( Eval( x.Args[0], f, ctx ), x.Prop.Name )?.Get();
			case EExprToken.ArrayGetByRef: return Ref( x, f, ctx ).Get();
			case EExprToken.Self: return f.Self;
			case EExprToken.IntConst: case EExprToken.IntConstByte: case EExprToken.SkipOffsetConst: return x.Int;
			case EExprToken.ByteConst: return (byte)x.Int;
			case EExprToken.IntZero: return 0;
			case EExprToken.IntOne: return 1;
			case EExprToken.True: return true;
			case EExprToken.False: return false;
			case EExprToken.FloatConst: case EExprToken.Int64Const: case EExprToken.UInt64Const: case EExprToken.DoubleConst: return x.Value;
			case EExprToken.VectorConst: case EExprToken.RotationConst: case EExprToken.TransformConst: return ((float[])x.Value).Clone();
			case EExprToken.StringConst: case EExprToken.UnicodeStringConst: case EExprToken.NameConst: return x.Name;
			case EExprToken.TextConst: // shortcut: FText is its source string; string-table entries give the key
				return x.Int == 0 ? "" : Eval( x.Args[x.Int == 4 ? 1 : 0], f, ctx );
			case EExprToken.NoObject: case EExprToken.NoInterface: case EExprToken.Nothing: case EExprToken.NothingInt32:
			case EExprToken.EndOfScript: case EExprToken.Tracepoint: case EExprToken.WireTracepoint: case EExprToken.Breakpoint:
			case EExprToken.InstrumentationEvent:
				return null;
			case EExprToken.ObjectConst: return Asset( f.Owner.Pkg, x.Obj );
			case EExprToken.PropertyConst: return x.Prop?.Name;
			case EExprToken.InstanceDelegate: return new KDelegate { Target = f.Self, Function = x.Name };
			case EExprToken.DynamicCast: case EExprToken.ObjToInterfaceCast: case EExprToken.CrossInterfaceCast: case EExprToken.InterfaceToObjCast:
				return Eval( x.Args[0], f, ctx ) is KObject co && co.IsA( f.Owner.Pkg.ObjectName( x.Obj ) ) ? co : null;
			case EExprToken.PrimitiveCast:
				{
					var v = Eval( x.Args[0], f, ctx );
					return x.Int switch
					{
						0x46 => v, // ObjectToInterface
						0x47 or 0x49 => v != null, // ObjectToBool, InterfaceToBool
						_ => throw new NotSupportedException( $"{f.Fn.Name}@{x.Offset}: primitive cast 0x{x.Int:X2}" ),
					};
				}
			case EExprToken.SwitchValue:
				{
					var key = Eval( x.Args[0], f, ctx );
					var n = (x.Args.Length - 2) / 2;
					for ( var i = 0; i < n; i++ )
						if ( Same( Eval( x.Args[1 + i * 2], f, ctx ), key ) ) return Eval( x.Args[2 + i * 2], f, ctx );
					return Eval( x.Args[^1], f, ctx );
				}
			case EExprToken.StructConst:
				{
					var name = f.Owner.Pkg.ObjectName( x.Obj );
					if ( name is "Vector2D" or "Vector4" or "LinearColor" or "Quat" ) return x.Args.Select( a => F( Eval( a, f, ctx ) ) ).ToArray(); // float[] like Default and PropertyReader
					var bag = new PropertyBag { StructName = name };
					// shortcut: member names are not in the bytecode; only LatentActionInfo is named, others are "0", "1", ...
					var names = name == "LatentActionInfo" ? new[] { "Linkage", "UUID", "ExecutionFunction", "CallbackTarget" } : null;
					for ( var i = 0; i < x.Args.Length; i++ ) bag[names != null && i < names.Length ? names[i] : i.ToString()] = Eval( x.Args[i], f, ctx );
					return bag;
				}
			case EExprToken.ArrayConst: return x.Args.Select( a => Eval( a, f, ctx ) ).ToList();
			case EExprToken.MapConst: // TMap literal: key, value, key, value, ...
				{
					var map = new KMap();
					for ( var i = 0; i + 1 < x.Args.Length; i += 2 ) map[Eval( x.Args[i], f, ctx )] = Eval( x.Args[i + 1], f, ctx );
					return map;
				}
			case EExprToken.CallMulticastDelegate:
				{
					var list = Eval( x.Args[0], f, ctx ) as List<KDelegate>;
					var args = x.Args.Skip( 1 ).Select( a => Eval( a, f, f.Self ) ).ToArray();
					foreach ( var d in list?.ToList() ?? new List<KDelegate>() ) Invoke( d.Target, d.Function, args );
					return null;
				}
			case EExprToken.FinalFunction: case EExprToken.LocalFinalFunction: case EExprToken.CallMath:
			case EExprToken.VirtualFunction: case EExprToken.LocalVirtualFunction:
				return CallExpr( x, f, ctx );
			default:
				throw new NotSupportedException( $"{f.Owner.Name}.{f.Fn.Name}@{x.Offset}: opcode {x.Token}" );
		}
	}

	/// <summary>Tokens Eval/Exec handle (bp-census reports the rest per class).</summary>
	public static readonly HashSet<EExprToken> Supported = new()
	{
		EExprToken.LocalVariable, EExprToken.LocalOutVariable, EExprToken.InstanceVariable, EExprToken.DefaultVariable,
		EExprToken.Context, EExprToken.Context_FailSilent, EExprToken.ClassContext, EExprToken.InterfaceContext, EExprToken.Skip,
		EExprToken.MetaCast, EExprToken.SoftObjectConst, EExprToken.StructMemberContext, EExprToken.ArrayGetByRef, EExprToken.Self,
		EExprToken.IntConst, EExprToken.IntConstByte, EExprToken.SkipOffsetConst, EExprToken.ByteConst, EExprToken.IntZero,
		EExprToken.IntOne, EExprToken.True, EExprToken.False, EExprToken.FloatConst, EExprToken.Int64Const, EExprToken.UInt64Const,
		EExprToken.DoubleConst, EExprToken.VectorConst, EExprToken.RotationConst, EExprToken.TransformConst, EExprToken.StringConst,
		EExprToken.UnicodeStringConst, EExprToken.NameConst, EExprToken.TextConst, EExprToken.NoObject, EExprToken.NoInterface,
		EExprToken.Nothing, EExprToken.NothingInt32, EExprToken.EndOfScript, EExprToken.Tracepoint, EExprToken.WireTracepoint,
		EExprToken.Breakpoint, EExprToken.InstrumentationEvent, EExprToken.ObjectConst, EExprToken.PropertyConst,
		EExprToken.InstanceDelegate, EExprToken.DynamicCast, EExprToken.ObjToInterfaceCast, EExprToken.CrossInterfaceCast,
		EExprToken.InterfaceToObjCast, EExprToken.PrimitiveCast, EExprToken.SwitchValue, EExprToken.StructConst,
		EExprToken.ArrayConst, EExprToken.MapConst, EExprToken.EndMapConst, EExprToken.CallMulticastDelegate, EExprToken.FinalFunction, EExprToken.LocalFinalFunction,
		EExprToken.CallMath, EExprToken.VirtualFunction, EExprToken.LocalVirtualFunction, EExprToken.Jump, EExprToken.JumpIfNot,
		EExprToken.ComputedJump, EExprToken.PushExecutionFlow, EExprToken.PopExecutionFlow, EExprToken.PopExecutionFlowIfNot,
		EExprToken.Return, EExprToken.Let, EExprToken.LetBool, EExprToken.LetObj, EExprToken.LetWeakObjPtr, EExprToken.LetDelegate,
		EExprToken.LetMulticastDelegate, EExprToken.LetValueOnPersistentFrame, EExprToken.SetArray, EExprToken.AddMulticastDelegate,
		EExprToken.RemoveMulticastDelegate, EExprToken.ClearMulticastDelegate, EExprToken.BindDelegate,
		EExprToken.EndFunctionParms, EExprToken.EndStructConst, EExprToken.EndArray, EExprToken.EndArrayConst, EExprToken.EndParmValue,
	};

	/// <summary>Where a Final/CallMath callee lives: a native key ("Owner.Function") and, for Blueprint owners, its package.</summary>
	public static (string Key, string Package, string Function) Callee( UnrealPackage pkg, int obj )
	{
		var name = pkg.ObjectName( obj );
		if ( obj > 0 ) return (pkg.ObjectName( pkg.Exports[obj - 1].OuterIndex ) + "." + name, pkg.Path, name);
		var outer = pkg.Imports[-obj - 1].OuterIndex;
		var package = pkg.ImportPackagePath( outer );
		return (pkg.ObjectName( outer ) + "." + name, package != null && package.StartsWith( "/Script/" ) ? null : package, name);
	}

	/// <summary>Whether a class value (GetObjectClass result or a class constant) is <paramref name="cls"/> or derives from it.</summary>
	public bool ClassIsA( object v, string cls )
	{
		switch ( v )
		{
			case KClassOf k: return k.Of.IsA( cls );
			case KAsset { ClassName: { } kind } a when kind.EndsWith( "BlueprintGeneratedClass" ):
				try { return Load( a.Path ).IsA( cls ); } catch { return a.Name == cls; }
			case KAsset { ClassName: "Class" } a:
				for ( var n = a.Name; n != null; n = KismetLib.NativeParents.GetValueOrDefault( n ) ) if ( n == cls ) return true;
				return false;
			default: return false;
		}
	}

	/// <summary>The Blueprint class whose functions a call on this object runs: an instance's class or a /Game CDO's class.</summary>
	public BpClass ClassOf( KObject o ) => o switch
	{
		BpInstance bi => bi.Class,
		KAsset { Path: { } p } a when a.Name.StartsWith( "Default__" ) && p.StartsWith( "/Game/" ) => Load( p ),
		_ => null,
	};

	/// <summary>Native shim for a virtual call: "Class.Function" walking the engine class chain from the object's native class.</summary>
	public KNative NativeVirtual( string nativeClass, string name, out string key )
	{
		for ( var c = nativeClass; c != null; c = KismetLib.NativeParents.GetValueOrDefault( c ) )
			if ( Natives.TryGetValue( key = c + "." + name, out var n ) ) return n;
		key = nativeClass + "." + name;
		return null;
	}

	object CallExpr( KExpr x, Frame f, KObject target ) // target: the context object (Local* calls too, as in UE)
	{
		var virt = x.Token == EExprToken.VirtualFunction || x.Token == EExprToken.LocalVirtualFunction;
		var (key, package, name) = virt ? (x.Name, null, x.Name) : Callee( f.Owner.Pkg, x.Obj );
		var args = new object[x.Args.Length];
		for ( var i = 0; i < args.Length; i++ ) args[i] = Eval( x.Args[i], f, f.Self ); // UE evaluates arguments in the caller's object
		BpClass owner = null;
		KFunction fn = null;
		KNative native = null;
		if ( virt )
		{
			var cls = ClassOf( target );
			if ( cls != null ) (owner, fn) = cls.Find( name );
			if ( fn != null ) Natives.TryGetValue( key = owner.Name + "." + name, out native ); // bridge override
			else if ( target != null )
			{
				native = NativeVirtual( cls?.Chain().Last().NativeSuper ?? target.ClassName, name, out key );
				// a proxy (hand-port prop, player) names its Blueprint class; its native chain is in Also ("Actor")
				foreach ( var also in cls == null && native == null ? target.Also : Array.Empty<string>() )
					if ( (native = NativeVirtual( also, name, out var k2 )) != null ) { key = k2; break; }
			}
		}
		else Natives.TryGetValue( key, out native );
		if ( native == null && target?.Methods != null && target.Methods.TryGetValue( name, out var m ) ) native = m;
		if ( native != null )
		{
			Trace?.Invoke( $"{key}({string.Join( ", ", args.Select( Show ) )})" );
			return native( new KCall { Vm = this, Key = key, Self = target, Caller = f.Self, Args = args, Offset = x.Offset, Exprs = x.Args, Frame = f } );
		}

		if ( virt ) // no implementation and no shim: an interface message nobody answers (a no-op), or an unbound engine call
		{
			if ( target == null ) return None<object>( f, x, null );
			if ( fn == null ) return target is BpInstance ? null : Unbound1( f, x, key );
		}
		else if ( package == null ) return Unbound1( f, x, key ); // engine native without a shim: outs and return stay default
		else
		{
			owner = Load( package );
			fn = owner.Function( name ) ?? throw new InvalidOperationException( $"{key}: no such function in {package}" );
		}
		if ( target == null ) return None<object>( f, x, null );
		if ( target is BpInstance { Faulted: true } or BpInstance { Destroyed: true } ) return null;
		var locals = Run( target, owner, fn, args );
		var (ps, ret) = Sig( fn );
		for ( var i = 0; i < ps.Length && i < x.Args.Length; i++ )
			if ( (ps[i].Flags & CPF_OutParm) != 0 ) Ref( x.Args[i], f, f.Self ).Set( Copy( locals[ps[i].Name] ) );
		return ret != null ? locals[ret.Name] : null;
	}

	object Unbound1( Frame f, KExpr x, string key )
	{
		Unbound[key] = Unbound.GetValueOrDefault( key ) + 1;
		Once( "unbound:" + key, $"[kismet] {f.Owner.Name}: unbound {key} @{x.Offset}, skipped" );
		return null;
	}

	// ---- value helpers ----

	public static bool B( object v ) => v switch { bool b => b, null => false, int i => i != 0, byte b8 => b8 != 0, _ => true };
	public static int I( object v ) => v switch { int i => i, byte b => b, float f => (int)f, long l => (int)l, bool b => b ? 1 : 0, double d => (int)d, _ => 0 };
	public static float F( object v ) => v switch { float f => f, int i => i, byte b => b, double d => (float)d, long l => l, _ => 0f };

	/// <summary>UE equality: numbers by value, FName/FString case-insensitive, objects by identity.</summary>
	public static bool Same( object a, object b ) => (a, b) switch
	{
		(string s, string t) => string.Equals( s, t, StringComparison.OrdinalIgnoreCase ),
		(bool p, bool q) => p == q,
		(float or double, _) or (_, float or double) => F( a ) == F( b ),
		(int or byte or long, int or byte or long) => I( a ) == I( b ),
		(float[] p, float[] q) => p.SequenceEqual( q ),
		(KClassOf p, KObject q) => p.Name == q.Name, // a class equals another GetObjectClass result or the class constant, by name
		(KObject p, KClassOf q) => p.Name == q.Name,
		_ => Equals( a, b ),
	};

	public static string Show( object v ) => v switch
	{
		null => "None",
		string s => "'" + s + "'",
		float f => f.ToString( "0.###", System.Globalization.CultureInfo.InvariantCulture ),
		float[] fs => "(" + string.Join( ",", fs.Select( x => Show( x ) ) ) + ")",
		List<object> l => "[" + string.Join( ",", l.Select( Show ) ) + "]",
		PropertyBag b => b.StructName + "{" + string.Join( ",", b.Select( kv => kv.Key + "=" + Show( kv.Value ) ) ) + "}",
		KDelegate d => $"delegate {d.Target}.{d.Function}",
		bool b => b ? "true" : "false",
		_ => v.ToString(),
	};
}
