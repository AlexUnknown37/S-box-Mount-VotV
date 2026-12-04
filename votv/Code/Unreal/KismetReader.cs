using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Votv.Unreal;

// Reads Blueprint (Kismet) bytecode from cooked UE4.27 packages into a small AST. Clean rewrite from format facts;
// CUE4Parse was a reference only. Offsets are in-memory units (object pointer 8, FName 12, FField pointer 8), which is
// what jump targets, flow-stack addresses and Context skip offsets use. No reflection, no System.Text.Encoding.

/// <summary>UE4.27 EExprToken.</summary>
public enum EExprToken : byte
{
	LocalVariable = 0x00, InstanceVariable = 0x01, DefaultVariable = 0x02, Return = 0x04, Jump = 0x06, JumpIfNot = 0x07,
	Assert = 0x09, Nothing = 0x0B, NothingInt32 = 0x0C, Let = 0x0F, BitFieldConst = 0x11, ClassContext = 0x12, MetaCast = 0x13,
	LetBool = 0x14, EndParmValue = 0x15, EndFunctionParms = 0x16, Self = 0x17, Skip = 0x18, Context = 0x19,
	Context_FailSilent = 0x1A, VirtualFunction = 0x1B, FinalFunction = 0x1C, IntConst = 0x1D, FloatConst = 0x1E,
	StringConst = 0x1F, ObjectConst = 0x20, NameConst = 0x21, RotationConst = 0x22, VectorConst = 0x23, ByteConst = 0x24,
	IntZero = 0x25, IntOne = 0x26, True = 0x27, False = 0x28, TextConst = 0x29, NoObject = 0x2A, TransformConst = 0x2B,
	IntConstByte = 0x2C, NoInterface = 0x2D, DynamicCast = 0x2E, StructConst = 0x2F, EndStructConst = 0x30, SetArray = 0x31,
	EndArray = 0x32, PropertyConst = 0x33, UnicodeStringConst = 0x34, Int64Const = 0x35, UInt64Const = 0x36,
	DoubleConst = 0x37, PrimitiveCast = 0x38, SetSet = 0x39, EndSet = 0x3A, SetMap = 0x3B, EndMap = 0x3C, SetConst = 0x3D,
	EndSetConst = 0x3E, MapConst = 0x3F, EndMapConst = 0x40, StructMemberContext = 0x42, LetMulticastDelegate = 0x43,
	LetDelegate = 0x44, LocalVirtualFunction = 0x45, LocalFinalFunction = 0x46, LocalOutVariable = 0x48,
	DeprecatedOp4A = 0x4A, InstanceDelegate = 0x4B, PushExecutionFlow = 0x4C, PopExecutionFlow = 0x4D, ComputedJump = 0x4E,
	PopExecutionFlowIfNot = 0x4F, Breakpoint = 0x50, InterfaceContext = 0x51, ObjToInterfaceCast = 0x52, EndOfScript = 0x53,
	CrossInterfaceCast = 0x54, InterfaceToObjCast = 0x55, WireTracepoint = 0x5A, SkipOffsetConst = 0x5B,
	AddMulticastDelegate = 0x5C, ClearMulticastDelegate = 0x5D, Tracepoint = 0x5E, LetObj = 0x5F, LetWeakObjPtr = 0x60,
	BindDelegate = 0x61, RemoveMulticastDelegate = 0x62, CallMulticastDelegate = 0x63, LetValueOnPersistentFrame = 0x64,
	ArrayConst = 0x65, EndArrayConst = 0x66, SoftObjectConst = 0x67, CallMath = 0x68, SwitchValue = 0x69,
	InstrumentationEvent = 0x6A, ArrayGetByRef = 0x6B, ClassSparseDataVariable = 0x6C, FieldPathConst = 0x6D,
}

/// <summary>A serialized FFieldPath (property pointer): names innermost first, plus the owning struct's package index.</summary>
public sealed class KProp
{
	public string[] Path;
	public int Owner;
	public string Name => Path.Length > 0 ? Path[0] : null;
	public override string ToString() => Path.Length == 0 ? "null" : string.Join( ".", Path ) + (Owner != 0 ? "@" + Owner : "");
}

/// <summary>
/// One Kismet expression. Payload by token: Prop for variables/Let/StructMember/PropertyConst; Int for jump targets,
/// int/byte consts, Context skip, struct size, cast type, text kind, container counts, switch end; Obj (package index)
/// for called functions, casts, ObjectConst, StructConst, CallMulticastDelegate signature; Name for FNames, virtual
/// function names and string consts; Value for float (float), vector/rotator (float[3]), transform (float[10]),
/// Int64/UInt64/Double (long/ulong/double), Assert debug flag (byte) and SwitchValue next offsets (int[]).
/// Args are the child expressions in serialization order (SwitchValue: index, case0, result0, ..., default).
/// </summary>
public sealed class KExpr
{
	public EExprToken Token;
	public int Offset, End; // in-memory offsets of the token byte and of the first byte after the expression
	public int Int, Obj;
	public string Name;
	public object Value;
	public KProp Prop, Prop2;
	public KExpr[] Args = Array.Empty<KExpr>();
}

/// <summary>A child FProperty of a struct or function (type, name, flags, referenced class/struct/enum, inner props).</summary>
public sealed class KField
{
	public string Type, Name;
	public int ArrayDim;
	public ulong Flags; // EPropertyFlags
	public int Ref, Ref2; // PropertyClass/Struct/Enum/SignatureFunction, MetaClass
	public string PathClass; // FieldPathProperty
	public KField[] Inner = Array.Empty<KField>(); // Array/Set inner, Map key+value, Enum underlying
	public override string ToString() => $"{Type} {Name}";
}

public class KStruct
{
	public string Name;
	public int Super;
	public int[] Children;
	public KField[] Props;
	public int MemSize, DiskSize;
	public KExpr[] Statements;
	public Dictionary<int, int> StatementAt = new(); // in-memory offset -> statement index
}

public sealed class KFunction : KStruct
{
	public uint Flags; // EFunctionFlags
	public int EventGraphFunction, EventGraphCallOffset;
}

public sealed class KClass : KStruct
{
	public PropertyBag Tagged;
	public Dictionary<string, int> FuncMap = new();
	public uint ClassFlags;
	public int Within, GeneratedBy, Cdo;
	public string ConfigName;
	public (int Class, int PointerOffset, bool ByK2)[] Interfaces;
	public bool Cooked;
}

public static class KismetReader
{
	const uint FUNC_Net = 0x40;

	public static KFunction ReadFunction( UnrealPackage pkg, UnrealPackage.Export e )
	{
		var r = pkg.ExportReader( e );
		if ( pkg.Name( r ) != "None" ) throw new InvalidDataException( $"{pkg.Path}:{e.ObjectName}: Function has tagged properties" );
		PropertyReader.SkipObjectGuid( r );
		var f = new KFunction { Name = e.ObjectName };
		ReadStruct( pkg, r, f );
		f.Flags = r.U32();
		if ( (f.Flags & FUNC_Net) != 0 ) r.U16(); // RepOffset
		f.EventGraphFunction = r.I32();
		f.EventGraphCallOffset = r.I32();
		if ( r.Position != r.Length ) throw new InvalidDataException( $"{pkg.Path}:{e.ObjectName}: {r.Length - r.Position} bytes after function tail" );
		return f;
	}

	public static KClass ReadClass( UnrealPackage pkg, UnrealPackage.Export e )
	{
		var r = pkg.ExportReader( e );
		var c = new KClass { Name = e.ObjectName, Tagged = PropertyReader.ReadTagged( pkg, r ) };
		PropertyReader.SkipObjectGuid( r );
		ReadStruct( pkg, r, c );
		var n = r.I32();
		for ( var i = 0; i < n; i++ ) { var name = pkg.Name( r ); c.FuncMap[name] = r.I32(); }
		c.ClassFlags = r.U32();
		c.Within = r.I32();
		c.ConfigName = pkg.Name( r );
		c.GeneratedBy = r.I32();
		c.Interfaces = new (int, int, bool)[r.I32()];
		for ( var i = 0; i < c.Interfaces.Length; i++ ) c.Interfaces[i] = (r.I32(), r.I32(), r.Bool32());
		r.Bool32(); // bDeprecatedForceScriptOrder
		pkg.Name( r ); // dummy FName
		c.Cooked = r.Bool32();
		c.Cdo = r.I32();
		if ( r.Position != r.Length ) throw new InvalidDataException( $"{pkg.Path}:{e.ObjectName}: {r.Length - r.Position} bytes after class tail" );
		return c;
	}

	/// <summary>A UserDefinedStruct's member properties (UStruct::Serialize after its tagged properties); the default instance after them is not read.</summary>
	public static KField[] ReadUserStruct( UnrealPackage pkg, UnrealPackage.Export e )
	{
		var r = pkg.ExportReader( e );
		PropertyReader.ReadTagged( pkg, r );
		PropertyReader.SkipObjectGuid( r );
		var s = new KStruct { Name = e.ObjectName };
		ReadStruct( pkg, r, s );
		return s.Props;
	}

	static void ReadStruct( UnrealPackage pkg, ByteReader r, KStruct s )
	{
		s.Super = r.I32();
		s.Children = new int[r.I32()];
		for ( var i = 0; i < s.Children.Length; i++ ) s.Children[i] = r.I32();
		s.Props = new KField[r.I32()];
		for ( var i = 0; i < s.Props.Length; i++ ) s.Props[i] = ReadField( pkg, r, pkg.Name( r ) );
		s.MemSize = r.I32();
		s.DiskSize = r.I32();
		var d = new Decoder( pkg, r.Bytes( s.DiskSize ) );
		var list = new List<KExpr>();
		while ( d.P < d.S.Length )
		{
			s.StatementAt[d.Mem] = list.Count;
			list.Add( d.Expr() );
		}
		s.Statements = list.ToArray();
		if ( d.Mem != s.MemSize ) throw new InvalidDataException( $"{pkg.Path}:{s.Name}: walked size {d.Mem} != ScriptBytecodeSize {s.MemSize}" );
	}

	// FField + FProperty (4.25+ layout): Name, Flags, ArrayDim, ElementSize, PropertyFlags, RepIndex, RepNotifyFunc,
	// BlueprintReplicationCondition, then a per-type tail.
	static KField ReadField( UnrealPackage pkg, ByteReader r, string type )
	{
		var f = new KField { Type = type, Name = pkg.Name( r ) };
		r.U32(); // object flags
		f.ArrayDim = r.I32();
		r.I32(); // ElementSize
		f.Flags = (ulong)r.I64();
		r.U16(); // RepIndex
		pkg.Name( r ); // RepNotifyFunc
		r.U8(); // BlueprintReplicationCondition
		switch ( type )
		{
			case "ObjectProperty": case "WeakObjectProperty": case "LazyObjectProperty": case "SoftObjectProperty":
			case "InterfaceProperty": case "StructProperty": case "ByteProperty": case "DelegateProperty":
			case "MulticastDelegateProperty": case "MulticastInlineDelegateProperty": case "MulticastSparseDelegateProperty":
				f.Ref = r.I32(); break;
			case "ClassProperty": case "SoftClassProperty": f.Ref = r.I32(); f.Ref2 = r.I32(); break;
			case "BoolProperty": r.Skip( 6 ); break; // FieldSize, ByteOffset, ByteMask, FieldMask, BoolSize, bIsNativeBool
			case "EnumProperty": f.Ref = r.I32(); f.Inner = Inner( pkg, r, 1 ); break;
			case "ArrayProperty": case "SetProperty": f.Inner = Inner( pkg, r, 1 ); break;
			case "MapProperty": f.Inner = Inner( pkg, r, 2 ); break;
			case "FieldPathProperty": f.PathClass = pkg.Name( r ); break;
		}
		return f;
	}

	static KField[] Inner( UnrealPackage pkg, ByteReader r, int count )
	{
		var list = new List<KField>();
		for ( var i = 0; i < count; i++ )
		{
			var type = pkg.Name( r );
			if ( type != "None" ) list.Add( ReadField( pkg, r, type ) );
		}
		return list.ToArray();
	}

	sealed class Decoder
	{
		readonly UnrealPackage _pkg;
		public readonly byte[] S;
		public int P, Mem;

		public Decoder( UnrealPackage pkg, byte[] script ) { _pkg = pkg; S = script; }

		void Need( int n ) { if ( P + n > S.Length ) throw new InvalidDataException( $"{_pkg.Path}: script overrun at {P}" ); }
		byte U8() { Need( 1 ); Mem++; return S[P++]; }
		ushort U16() { Need( 2 ); var v = BitConverter.ToUInt16( S, P ); P += 2; Mem += 2; return v; }
		int I32() { Need( 4 ); var v = BitConverter.ToInt32( S, P ); P += 4; Mem += 4; return v; }
		long I64() { Need( 8 ); var v = BitConverter.ToInt64( S, P ); P += 8; Mem += 8; return v; }
		float F32() { Need( 4 ); var v = BitConverter.ToSingle( S, P ); P += 4; Mem += 4; return v; }
		float[] Floats( int n ) { var a = new float[n]; for ( var i = 0; i < n; i++ ) a[i] = F32(); return a; }
		int Obj() { Need( 4 ); var v = BitConverter.ToInt32( S, P ); P += 4; Mem += 8; return v; }

		string Name()
		{
			Need( 8 );
			var v = NameAt( P );
			P += 8; Mem += 12;
			return v;
		}

		string NameAt( int at )
		{
			var i = BitConverter.ToInt32( S, at );
			var n = BitConverter.ToInt32( S, at + 4 );
			if ( i < 0 || i >= _pkg.Names.Length ) throw new InvalidDataException( $"{_pkg.Path}: bad script name {i}" );
			return n == 0 ? _pkg.Names[i] : $"{_pkg.Names[i]}_{n - 1}";
		}

		// FFieldPath on disk: int count, count FNames, int owner index. In memory: one 8-byte FField pointer.
		KProp Prop()
		{
			Need( 4 );
			var n = BitConverter.ToInt32( S, P ); P += 4;
			if ( n < 0 || n > 64 ) throw new InvalidDataException( $"{_pkg.Path}: bad field path length {n}" );
			var path = new string[n];
			Need( n * 8 + 4 );
			for ( var i = 0; i < n; i++ ) { path[i] = NameAt( P ); P += 8; }
			var owner = BitConverter.ToInt32( S, P ); P += 4;
			Mem += 8;
			return new KProp { Path = path, Owner = owner };
		}

		string Ansi()
		{
			var end = Array.IndexOf<byte>( S, 0, P );
			if ( end < 0 ) throw new InvalidDataException( $"{_pkg.Path}: unterminated string" );
			var c = new char[end - P];
			for ( var i = 0; i < c.Length; i++ ) c[i] = (char)S[P + i];
			Mem += end + 1 - P; P = end + 1;
			return new string( c );
		}

		string Wide()
		{
			var q = P;
			while ( true ) { if ( q + 1 >= S.Length ) throw new InvalidDataException( $"{_pkg.Path}: unterminated string" ); if ( S[q] == 0 && S[q + 1] == 0 ) break; q += 2; }
			var c = new char[(q - P) / 2];
			for ( var i = 0; i < c.Length; i++ ) c[i] = (char)BitConverter.ToUInt16( S, P + i * 2 );
			Mem += q + 2 - P; P = q + 2;
			return new string( c );
		}

		KExpr[] Until( EExprToken end, List<KExpr> into = null )
		{
			into ??= new List<KExpr>();
			while ( true )
			{
				Need( 1 );
				if ( S[P] == (byte)end ) { U8(); return into.ToArray(); }
				into.Add( Expr() );
			}
		}

		KExpr[] Args( params KExpr[] a ) => a;

		public KExpr Expr()
		{
			var x = new KExpr { Offset = Mem };
			Need( 1 );
			var t = x.Token = (EExprToken)U8();
			switch ( t )
			{
				case EExprToken.LocalVariable: case EExprToken.InstanceVariable: case EExprToken.DefaultVariable:
				case EExprToken.LocalOutVariable: case EExprToken.ClassSparseDataVariable: case EExprToken.PropertyConst:
					x.Prop = Prop(); break;
				case EExprToken.Return: case EExprToken.ComputedJump: case EExprToken.PopExecutionFlowIfNot:
				case EExprToken.InterfaceContext: case EExprToken.ClearMulticastDelegate: case EExprToken.SoftObjectConst:
				case EExprToken.FieldPathConst:
					x.Args = Args( Expr() ); break;
				case EExprToken.Jump: case EExprToken.PushExecutionFlow: case EExprToken.SkipOffsetConst:
				case EExprToken.IntConst: case EExprToken.NothingInt32:
					x.Int = I32(); break;
				case EExprToken.JumpIfNot: case EExprToken.Skip:
					x.Int = I32(); x.Args = Args( Expr() ); break;
				case EExprToken.Assert:
					x.Int = U16(); x.Value = U8(); x.Args = Args( Expr() ); break;
				case EExprToken.Let:
					x.Prop = Prop(); x.Args = Args( Expr(), Expr() ); break;
				case EExprToken.LetBool: case EExprToken.LetObj: case EExprToken.LetWeakObjPtr: case EExprToken.LetDelegate:
				case EExprToken.LetMulticastDelegate: case EExprToken.AddMulticastDelegate: case EExprToken.RemoveMulticastDelegate:
				case EExprToken.ArrayGetByRef:
					x.Args = Args( Expr(), Expr() ); break;
				case EExprToken.BitFieldConst:
					x.Prop = Prop(); x.Int = U8(); break;
				case EExprToken.ClassContext: case EExprToken.Context: case EExprToken.Context_FailSilent:
					{
						var obj = Expr();
						x.Int = I32();
						x.Prop = Prop();
						x.Args = Args( obj, Expr() );
						break;
					}
				case EExprToken.MetaCast: case EExprToken.DynamicCast: case EExprToken.ObjToInterfaceCast:
				case EExprToken.CrossInterfaceCast: case EExprToken.InterfaceToObjCast:
					x.Obj = Obj(); x.Args = Args( Expr() ); break;
				case EExprToken.VirtualFunction: case EExprToken.LocalVirtualFunction:
					x.Name = Name(); x.Args = Until( EExprToken.EndFunctionParms ); break;
				case EExprToken.FinalFunction: case EExprToken.LocalFinalFunction: case EExprToken.CallMath:
					x.Obj = Obj(); x.Args = Until( EExprToken.EndFunctionParms ); break;
				case EExprToken.FloatConst: x.Value = F32(); break;
				case EExprToken.StringConst: x.Name = Ansi(); break;
				case EExprToken.UnicodeStringConst: x.Name = Wide(); break;
				case EExprToken.ObjectConst: x.Obj = Obj(); break;
				case EExprToken.NameConst: case EExprToken.InstanceDelegate: x.Name = Name(); break;
				case EExprToken.RotationConst: case EExprToken.VectorConst: x.Value = Floats( 3 ); break;
				case EExprToken.TransformConst: x.Value = Floats( 10 ); break; // rotation quat, translation, scale
				case EExprToken.ByteConst: case EExprToken.IntConstByte: x.Int = U8(); break;
				case EExprToken.Int64Const: x.Value = I64(); break;
				case EExprToken.UInt64Const: x.Value = (ulong)I64(); break;
				case EExprToken.DoubleConst: Need( 8 ); x.Value = BitConverter.ToDouble( S, P ); P += 8; Mem += 8; break; // ToDouble: the ByteReader API set
				case EExprToken.TextConst:
					x.Int = U8();
					switch ( x.Int )
					{
						case 0: break; // empty
						case 1: x.Args = Args( Expr(), Expr(), Expr() ); break; // localized: source, key, namespace
						case 2: case 3: x.Args = Args( Expr() ); break; // invariant, literal string
						case 4: x.Obj = Obj(); x.Args = Args( Expr(), Expr() ); break; // string table: table, id, key
						default: throw new InvalidDataException( $"{_pkg.Path}: text literal kind {x.Int}" );
					}
					break;
				case EExprToken.StructConst:
					x.Obj = Obj(); x.Int = I32(); x.Args = Until( EExprToken.EndStructConst ); break;
				case EExprToken.SetArray:
					x.Args = Until( EExprToken.EndArray, new List<KExpr> { Expr() } ); break;
				case EExprToken.SetSet:
					{ var target = Expr(); x.Int = I32(); x.Args = Until( EExprToken.EndSet, new List<KExpr> { target } ); break; }
				case EExprToken.SetMap:
					{ var target = Expr(); x.Int = I32(); x.Args = Until( EExprToken.EndMap, new List<KExpr> { target } ); break; }
				case EExprToken.SetConst:
					x.Prop = Prop(); x.Int = I32(); x.Args = Until( EExprToken.EndSetConst ); break;
				case EExprToken.ArrayConst:
					x.Prop = Prop(); x.Int = I32(); x.Args = Until( EExprToken.EndArrayConst ); break;
				case EExprToken.MapConst:
					x.Prop = Prop(); x.Prop2 = Prop(); x.Int = I32(); x.Args = Until( EExprToken.EndMapConst ); break;
				case EExprToken.PrimitiveCast:
					x.Int = U8(); x.Args = Args( Expr() ); break;
				case EExprToken.StructMemberContext: case EExprToken.LetValueOnPersistentFrame:
					x.Prop = Prop(); x.Args = Args( Expr() ); break;
				case EExprToken.BindDelegate:
					x.Name = Name(); x.Args = Args( Expr(), Expr() ); break;
				case EExprToken.CallMulticastDelegate:
					x.Obj = Obj(); x.Args = Until( EExprToken.EndFunctionParms, new List<KExpr> { Expr() } ); break;
				case EExprToken.SwitchValue:
					{
						var cases = U16();
						x.Int = I32();
						var args = new List<KExpr> { Expr() };
						var next = new int[cases];
						for ( var i = 0; i < cases; i++ ) { args.Add( Expr() ); next[i] = I32(); args.Add( Expr() ); }
						args.Add( Expr() );
						x.Args = args.ToArray();
						x.Value = next;
						break;
					}
				case EExprToken.InstrumentationEvent:
					x.Int = U8();
					if ( x.Int == 4 ) x.Name = Name(); // InlineEvent
					break;
				case EExprToken.Nothing: case EExprToken.Self: case EExprToken.IntZero: case EExprToken.IntOne:
				case EExprToken.True: case EExprToken.False: case EExprToken.NoObject: case EExprToken.NoInterface:
				case EExprToken.PopExecutionFlow: case EExprToken.Breakpoint: case EExprToken.EndOfScript:
				case EExprToken.WireTracepoint: case EExprToken.Tracepoint: case EExprToken.DeprecatedOp4A:
				case EExprToken.EndParmValue:
					break;
				default:
					throw new InvalidDataException( $"{_pkg.Path}: unknown Kismet token 0x{(byte)t:X2} at memory offset {x.Offset}" );
			}
			x.End = Mem;
			return x;
		}
	}

	/// <summary>
	/// Structural invariants of a decoded function: jump and flow targets land on statement starts, Context skip offsets
	/// equal the context expression's size, SwitchValue offsets point past their terms. Empty when all hold.
	/// </summary>
	public static List<string> Check( KStruct s )
	{
		var bad = new List<string>();
		void Walk( KExpr x )
		{
			switch ( x.Token )
			{
				case EExprToken.Jump: case EExprToken.JumpIfNot: case EExprToken.PushExecutionFlow:
					if ( !s.StatementAt.ContainsKey( x.Int ) && x.Int != s.MemSize ) bad.Add( $"{x.Token}@{x.Offset} -> {x.Int} not a statement" );
					break;
				case EExprToken.ClassContext: case EExprToken.Context: case EExprToken.Context_FailSilent:
					var ctx = x.Args[1];
					if ( ctx.End - ctx.Offset != x.Int ) bad.Add( $"{x.Token}@{x.Offset} skip {x.Int} != {ctx.End - ctx.Offset}" );
					break;
				case EExprToken.Skip:
					if ( x.Args[0].End - x.Args[0].Offset != x.Int ) bad.Add( $"Skip@{x.Offset} {x.Int} != {x.Args[0].End - x.Args[0].Offset}" );
					break;
				case EExprToken.SwitchValue:
					var next = (int[])x.Value;
					for ( var i = 0; i < next.Length; i++ )
						if ( next[i] != x.Args[2 + i * 2].End ) bad.Add( $"SwitchValue@{x.Offset} case {i} next {next[i]} != {x.Args[2 + i * 2].End}" );
					if ( x.Int != x.End ) bad.Add( $"SwitchValue@{x.Offset} end {x.Int} != {x.End}" );
					break;
			}
			foreach ( var a in x.Args ) Walk( a );
		}
		foreach ( var st in s.Statements ) Walk( st );
		return bad;
	}

	/// <summary>
	/// Canonical text of the decoded statements: "@offset" per statement, then each expression as
	/// Token(payload){children}. Package indices stay raw. tools/kismet-dump --fingerprint builds the same form from
	/// UAssetAPI, so a diff of the two checks this reader against an independent parser.
	/// </summary>
	public static string Canonical( KStruct s )
	{
		var sb = new StringBuilder();
		foreach ( var st in s.Statements )
		{
			sb.Append( '@' ).Append( st.Offset ).Append( ' ' );
			Canon( sb, st );
			sb.Append( '\n' );
		}
		return sb.ToString();
	}

	static void Canon( StringBuilder sb, KExpr x )
	{
		sb.Append( x.Token ).Append( '(' );
		if ( x.Prop != null ) sb.Append( "p=" ).Append( x.Prop ).Append( ';' );
		if ( x.Prop2 != null ) sb.Append( "p2=" ).Append( x.Prop2 ).Append( ';' );
		switch ( x.Token )
		{
			case EExprToken.SetSet: case EExprToken.SetMap: case EExprToken.SetConst: case EExprToken.ArrayConst:
			case EExprToken.MapConst: case EExprToken.Context: case EExprToken.Context_FailSilent: case EExprToken.ClassContext:
				break; // counts and skip offsets are checked structurally, not compared
			default:
				if ( x.Int != 0 ) sb.Append( "i=" ).Append( x.Int ).Append( ';' );
				break;
		}
		if ( x.Obj != 0 ) sb.Append( "o=" ).Append( x.Obj ).Append( ';' );
		if ( x.Name != null ) sb.Append( "n=" ).Append( x.Name ).Append( ';' );
		switch ( x.Value )
		{
			case float f: sb.Append( "f=" ).Append( BitConverter.SingleToInt32Bits( f ) ).Append( ';' ); break;
			case float[] fs: sb.Append( "f=" ); foreach ( var f in fs ) sb.Append( BitConverter.SingleToInt32Bits( f ) ).Append( ',' ); sb.Append( ';' ); break;
			case int[] ns: sb.Append( "next=" ); foreach ( var n in ns ) sb.Append( n ).Append( ',' ); sb.Append( ';' ); break;
			case null: break;
			default: sb.Append( "v=" ).Append( x.Value ).Append( ';' ); break;
		}
		sb.Append( ')' );
		if ( x.Args.Length == 0 ) return;
		sb.Append( '{' );
		foreach ( var a in x.Args ) { Canon( sb, a ); sb.Append( ' ' ); }
		sb.Append( '}' );
	}

	/// <summary>FNV-1a 64 of <see cref="Canonical"/>: a drift fingerprint, not code.</summary>
	public static ulong Fingerprint( string canonical )
	{
		var h = 14695981039346656037UL;
		foreach ( var c in canonical ) { h ^= c; h *= 1099511628211UL; }
		return h;
	}
}
