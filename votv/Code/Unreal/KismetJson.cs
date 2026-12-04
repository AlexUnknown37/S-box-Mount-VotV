using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using static Votv.Unreal.KismetVm;

namespace Votv.Unreal;

/// <summary>
/// The JSONParser plugin's SJsonObject as the VM holds it: one JSON value. <see cref="Value"/> is a
/// <c>List&lt;KeyValuePair&lt;string, object&gt;&gt;</c> (an object, fields in order), a <c>List&lt;object&gt;</c> (an array), a
/// double, a bool, a string, or null. Nested objects and arrays are raw values, not KJson.
/// </summary>
public sealed class KJson
{
	public object Value = new List<KeyValuePair<string, object>>();
	public override string ToString() => KismetJson.Write( Value, false );
}

/// <summary>
/// The JSON half of batch 4 (grime_C.loadPrimitiveData, lib_C.stringToSaveData): VotV's JSONParser plugin calls, a JSON
/// reader and writer in UE's format, and struct conversion in FJsonObjectConverter's conventions. Pure: no scene.
/// </summary>
public static class KismetJson
{
	// ---- writer: TJsonWriter with TPrettyJsonPrintPolicy / TCondensedJsonPrintPolicy ----

	/// <summary>
	/// A JSON value as UE 4.27's TJsonWriter prints it. Pretty: tabs, "\r\n", <c>"key": value</c>, value arrays inline as
	/// <c>[ 1, 2 ]</c> (VotV's own save strings read "[ -1, 110 ]"), an object value on the line after its key.
	/// Numbers are printed with %.17g of the double (a float 68.8 reads "68.799980163574219" in VotV's saves).
	/// </summary>
	// shortcut: the value-array and number forms are checked against VotV's saves; the object layout (key then "{" on the next line, empty "{}"/"[]") is recalled UE 4.27, not seen in a VotV string; check it on the first saved floppy
	public static string Write( object value, bool pretty )
	{
		var sb = new System.Text.StringBuilder();
		Value( sb, value, 0, pretty );
		return sb.ToString();
	}

	const string Line = "\r\n";

	static void Tabs( System.Text.StringBuilder sb, int n ) => sb.Append( '\t', n );

	static void Value( System.Text.StringBuilder sb, object v, int depth, bool pretty )
	{
		switch ( v )
		{
			case List<KeyValuePair<string, object>> obj:
				sb.Append( '{' );
				for ( var i = 0; i < obj.Count; i++ )
				{
					if ( i > 0 ) sb.Append( ',' );
					if ( pretty ) { sb.Append( Line ); Tabs( sb, depth + 1 ); }
					Quote( sb, obj[i].Key );
					var nested = pretty && obj[i].Value is List<KeyValuePair<string, object>>;
					sb.Append( pretty && !nested ? ": " : ":" );
					if ( nested ) { sb.Append( Line ); Tabs( sb, depth + 1 ); }
					Value( sb, obj[i].Value, depth + 1, pretty );
				}
				if ( pretty ) { sb.Append( Line ); Tabs( sb, depth ); }
				sb.Append( '}' );
				break;
			case List<object> arr:
				sb.Append( '[' );
				var lastObject = false;
				for ( var i = 0; i < arr.Count; i++ )
				{
					lastObject = arr[i] is List<KeyValuePair<string, object>>;
					if ( i > 0 ) sb.Append( ',' );
					if ( pretty && lastObject ) { sb.Append( Line ); Tabs( sb, depth + 1 ); }
					else if ( pretty ) sb.Append( ' ' );
					Value( sb, arr[i], depth + 1, pretty );
				}
				if ( pretty && lastObject ) { sb.Append( Line ); Tabs( sb, depth ); }
				else if ( pretty && arr.Count > 0 ) sb.Append( ' ' );
				sb.Append( ']' );
				break;
			case string s: Quote( sb, s ); break;
			case bool b: sb.Append( b ? "true" : "false" ); break;
			case null: sb.Append( "null" ); break;
			default: sb.Append( G17( D( v ) ) ); break;
		}
	}

	static double D( object v ) => v switch { double d => d, float f => f, int i => i, long l => l, byte b => b, uint u => u, _ => 0 };

	/// <summary>printf("%.17g"): 17 significant digits, trailing zeros trimmed, an exponent below 1e-4 or from 1e17 up.</summary>
	public static string G17( double v )
	{
		if ( double.IsNaN( v ) ) return "nan";
		if ( double.IsInfinity( v ) ) return v > 0 ? "inf" : "-inf";
		if ( v == 0 ) return 1 / v < 0 ? "-0" : "0";
		var e = Math.Abs( v ).ToString( "E16", CultureInfo.InvariantCulture ); // d.dddddddddddddddde+xxx, correctly rounded
		var digits = e[0] + e[2..18];
		var exp = int.Parse( e[19..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture );
		var sign = v < 0 ? "-" : "";
		if ( exp < -4 || exp >= 17 )
		{
			var mant = digits[1..].TrimEnd( '0' );
			return $"{sign}{digits[0]}{(mant.Length > 0 ? "." + mant : "")}e{(exp < 0 ? "-" : "+")}{Math.Abs( exp ):00}";
		}
		string whole, frac;
		if ( exp >= 0 ) (whole, frac) = (digits[..(exp + 1)], digits[(exp + 1)..]);
		else (whole, frac) = ("0", new string( '0', -exp - 1 ) + digits);
		frac = frac.TrimEnd( '0' );
		return sign + whole + (frac.Length > 0 ? "." + frac : "");
	}

	/// <summary>UE's AppendEscapeJsonString: quotes, backslashes, \b \f \n \r \t, other control characters as \u00XX.</summary>
	static void Quote( System.Text.StringBuilder sb, string s )
	{
		sb.Append( '"' );
		foreach ( var ch in s ?? "" )
			switch ( ch )
			{
				case '"': sb.Append( "\\\"" ); break;
				case '\\': sb.Append( "\\\\" ); break;
				case '\b': sb.Append( "\\b" ); break;
				case '\f': sb.Append( "\\f" ); break;
				case '\n': sb.Append( "\\n" ); break;
				case '\r': sb.Append( "\\r" ); break;
				case '\t': sb.Append( "\\t" ); break;
				default:
					if ( ch < 0x20 ) sb.Append( "\\u" ).Append( ((int)ch).ToString( "x4", CultureInfo.InvariantCulture ) );
					else sb.Append( ch );
					break;
			}
		sb.Append( '"' );
	}

	// ---- reader ----

	/// <summary>Parses one JSON value (RFC 8259; numbers as double), or returns false.</summary>
	public static bool TryParse( string s, out object value )
	{
		var i = 0;
		value = null;
		try
		{
			value = Parse( s ?? "", ref i );
			Space( s, ref i );
			return i == s.Length;
		}
		catch ( FormatException ) { return false; }
		catch ( IndexOutOfRangeException ) { return false; }
		catch ( ArgumentOutOfRangeException ) { return false; }
	}

	static void Space( string s, ref int i ) { while ( i < s.Length && s[i] is ' ' or '\t' or '\r' or '\n' ) i++; }

	static object Parse( string s, ref int i )
	{
		Space( s, ref i );
		switch ( s[i] )
		{
			case '{':
				{
					i++;
					var obj = new List<KeyValuePair<string, object>>();
					Space( s, ref i );
					if ( s[i] == '}' ) { i++; return obj; }
					while ( true )
					{
						Space( s, ref i );
						if ( s[i] != '"' ) throw new FormatException( "key" );
						var key = Str( s, ref i );
						Space( s, ref i );
						if ( s[i++] != ':' ) throw new FormatException( ":" );
						obj.Add( new( key, Parse( s, ref i ) ) );
						Space( s, ref i );
						if ( s[i] == ',' ) { i++; continue; }
						if ( s[i++] != '}' ) throw new FormatException( "}" );
						return obj;
					}
				}
			case '[':
				{
					i++;
					var arr = new List<object>();
					Space( s, ref i );
					if ( s[i] == ']' ) { i++; return arr; }
					while ( true )
					{
						arr.Add( Parse( s, ref i ) );
						Space( s, ref i );
						if ( s[i] == ',' ) { i++; continue; }
						if ( s[i++] != ']' ) throw new FormatException( "]" );
						return arr;
					}
				}
			case '"': return Str( s, ref i );
			case 't' when string.CompareOrdinal( s, i, "true", 0, 4 ) == 0: i += 4; return true;
			case 'f' when string.CompareOrdinal( s, i, "false", 0, 5 ) == 0: i += 5; return false;
			case 'n' when string.CompareOrdinal( s, i, "null", 0, 4 ) == 0: i += 4; return null;
			default:
				{
					var start = i;
					if ( s[i] == '-' ) i++;
					while ( i < s.Length && (char.IsDigit( s[i] ) || s[i] is '.' or 'e' or 'E' or '+' or '-') ) i++;
					return double.Parse( s[start..i], NumberStyles.Float, CultureInfo.InvariantCulture );
				}
		}
	}

	static string Str( string s, ref int i )
	{
		var sb = new System.Text.StringBuilder();
		i++; // opening quote
		while ( s[i] != '"' )
		{
			var ch = s[i++];
			if ( ch != '\\' ) { sb.Append( ch ); continue; }
			ch = s[i++];
			sb.Append( ch switch
			{
				'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t',
				'u' => (char)int.Parse( s.Substring( (i += 4) - 4, 4 ), NumberStyles.HexNumber, CultureInfo.InvariantCulture ),
				_ => ch,
			} );
		}
		i++;
		return sb.ToString();
	}

	// ---- the JSONParser plugin's Blueprint calls ----

	/// <summary>
	/// MakeJson_Object(ObjectMap, BoolMap, NumberMap, StringMap, ObjectArray, BoolArray, NumberArray, StringArray): a JSON
	/// object from the maps, or, when every map is empty, an array from the arrays (VotV saves grime as "[ type, process ]").
	/// </summary>
	// shortcut: the plugin's order when several maps (or arrays) are filled is not known; object, bool, number, string is assumed (every VotV caller fills one); check against the plugin when one fills two
	public static KJson Make( object[] a )
	{
		var maps = a.Take( 4 ).Select( m => m as KMap ?? new KMap() ).ToList();
		var arrays = a.Skip( 4 ).Take( 4 ).Select( l => l as List<object> ?? new List<object>() ).ToList();
		object Raw( object v ) => v switch { KJson j => j.Value, float f => (double)f, int i => (double)i, _ => v };
		if ( maps.Any( m => m.Count > 0 ) || arrays.All( l => l.Count == 0 ) )
			return new KJson { Value = maps.SelectMany( m => m ).Select( kv => new KeyValuePair<string, object>( kv.Key?.ToString() ?? "", Raw( kv.Value ) ) ).ToList() };
		return new KJson { Value = arrays.SelectMany( l => l ).Select( Raw ).ToList() };
	}

	/// <summary>BreakJson_Object: an object's fields, or an array's elements, sorted by JSON type into the 8 outs (objects and nested arrays as SJsonObject, numbers as float).</summary>
	public static object[] Break( KJson j )
	{
		var outs = new object[] { new KMap(), new KMap(), new KMap(), new KMap(), new List<object>(), new List<object>(), new List<object>(), new List<object>() };
		int Slot( object v ) => v switch { bool => 1, double => 2, string => 3, null => -1, _ => 0 };
		object Vm( object v ) => v switch { double d => (float)d, List<KeyValuePair<string, object>> or List<object> => new KJson { Value = v }, _ => v };
		switch ( j?.Value )
		{
			case List<KeyValuePair<string, object>> obj:
				foreach ( var kv in obj ) if ( Slot( kv.Value ) is var s and >= 0 ) ((KMap)outs[s])[kv.Key] = Vm( kv.Value );
				break;
			case List<object> arr:
				foreach ( var v in arr ) if ( Slot( v ) is var s and >= 0 ) ((List<object>)outs[4 + s]).Add( Vm( v ) );
				break;
		}
		return outs;
	}

	// ---- structs: FJsonObjectConverter's conventions ----

	/// <summary>A UserDefinedStruct member's authored name: "floats_31_D6C466A44741391D1041468F43632D7F" is "floats".</summary>
	public static string Authored( string name )
	{
		var u = name.LastIndexOf( '_' );
		if ( u <= 0 || name.Length - u - 1 != 32 || !name[(u + 1)..].All( ch => ch is >= '0' and <= '9' or >= 'A' and <= 'F' ) ) return name;
		var v = name.LastIndexOf( '_', u - 1 );
		return v > 0 && name[(v + 1)..u].All( char.IsDigit ) ? name[..v] : name;
	}

	/// <summary>FJsonObjectConverter::StandardizeCase: the first letter lowered, "ID" written "Id".</summary>
	public static string StandardizeCase( string s ) => s.Length == 0 ? s : (char.ToLowerInvariant( s[0] ) + s[1..]).Replace( "ID", "Id" );

	static readonly Dictionary<string, (string Name, int Index, int Count)[]> NativeStructs = new()
	{
		["Vector"] = new[] { ("x", 0, 1), ("y", 1, 1), ("z", 2, 1) },
		["Rotator"] = new[] { ("pitch", 0, 1), ("yaw", 1, 1), ("roll", 2, 1) },
		["Vector2D"] = new[] { ("x", 0, 1), ("y", 1, 1) },
		["LinearColor"] = new[] { ("r", 0, 1), ("g", 1, 1), ("b", 2, 1), ("a", 3, 1) },
		["Quat"] = new[] { ("x", 0, 1), ("y", 1, 1), ("z", 2, 1), ("w", 3, 1) },
		["Transform"] = new[] { ("rotation", 0, 4), ("translation", 4, 3), ("scale3D", 7, 3) },
	};

	/// <summary>The JSON value of a VM value of property <paramref name="f"/> declared in <paramref name="pkg"/> (FJsonObjectConverter::UPropertyToJsonValue).</summary>
	// shortcut: object and class references print as ExportText's Class'/Game/path.Name' (recalled 4.27), enums by their short name; no VotV floppy string exists to check them against
	public static object ToJson( KismetVm vm, UnrealPackage pkg, KField f, object v )
	{
		switch ( f.Type )
		{
			case "BoolProperty": return B( v );
			case "IntProperty" or "FloatProperty" or "DoubleProperty" or "Int64Property" or "UInt32Property" or "Int16Property": return D( v );
			case "ByteProperty" or "EnumProperty":
				{
					if ( f.Ref != 0 && vm.EnumValues( EnumPath( pkg, f.Ref ) ) is { } names && names.FirstOrDefault( n => n.Value == I( v ) ) is { Name: { } full } )
						return full[(full.IndexOf( "::", StringComparison.Ordinal ) is var sep and >= 0 ? sep + 2 : 0)..];
					return (double)I( v );
				}
			case "StrProperty" or "NameProperty" or "TextProperty": return v?.ToString() ?? "";
			case "ObjectProperty" or "ClassProperty" or "SoftObjectProperty" or "SoftClassProperty" or "WeakObjectProperty":
				return v switch
				{
					KAsset a => $"{a.ClassName}'{GamePath( a.Path )}.{a.Name}'",
					KClassOf k when vm.ClassOf( k.Of ) is { } cls => $"BlueprintGeneratedClass'{GamePath( cls.Path )}.{cls.Name}'",
					KObject o => o.Name,
					_ => "None",
				};
			case "ArrayProperty" or "SetProperty":
				return (v as List<object> ?? new List<object>()).Select( x => f.Inner.Length > 0 ? ToJson( vm, pkg, f.Inner[0], x ) : null ).ToList();
			case "MapProperty":
				return (v as KMap ?? new KMap()).Select( kv => new KeyValuePair<string, object>( kv.Key?.ToString() ?? "", f.Inner.Length > 1 ? ToJson( vm, pkg, f.Inner[1], kv.Value ) : null ) ).ToList();
			case "StructProperty":
				{
					var name = pkg.ObjectName( f.Ref );
					if ( NativeStructs.TryGetValue( name, out var members ) && v is float[] a )
						return members.Select( m => new KeyValuePair<string, object>( m.Name, m.Count == 1 ? (object)(double)a[m.Index]
							: NativeStructs[m.Count == 4 ? "Quat" : "Vector"].Select( x => new KeyValuePair<string, object>( x.Name, (double)a[m.Index + x.Index] ) ).ToList() ) ).ToList();
					return StructToJson( vm, pkg, f.Ref, v as PropertyBag );
				}
			default: return null;
		}
	}

	/// <summary>A struct value as a JSON object: a user struct by its members' authored names (StandardizeCase), any other bag by its keys.</summary>
	public static List<KeyValuePair<string, object>> StructToJson( KismetVm vm, UnrealPackage pkg, int structRef, PropertyBag bag )
	{
		bag ??= new PropertyBag();
		var (spkg, fields) = vm.StructFields( pkg, structRef );
		if ( fields == null ) return bag.Select( kv => new KeyValuePair<string, object>( StandardizeCase( Authored( kv.Key ) ), Plain( kv.Value ) ) ).ToList();
		return fields.Select( f => new KeyValuePair<string, object>( StandardizeCase( Authored( f.Name ) ), ToJson( vm, spkg, f, bag.GetValueOrDefault( f.Name ) ?? Default( spkg, f ) ) ) ).ToList();
	}

	static object Plain( object v ) => v switch
	{
		float or int or byte or long or double => D( v ),
		float[] a => a.Select( x => (object)(double)x ).ToList(),
		List<object> l => l.Select( Plain ).ToList(),
		PropertyBag b => b.Select( kv => new KeyValuePair<string, object>( kv.Key, Plain( kv.Value ) ) ).ToList(),
		KObject o => o.Name,
		_ => v,
	};

	/// <summary>
	/// FJsonObjectConverter::JsonObjectToUStruct: every member whose authored name is a key (case-insensitive) takes the
	/// converted value; members the JSON lacks keep theirs.
	/// </summary>
	public static void FillStruct( KismetVm vm, UnrealPackage pkg, int structRef, PropertyBag bag, object json )
	{
		if ( bag == null || json is not List<KeyValuePair<string, object>> obj ) return;
		var (spkg, fields) = vm.StructFields( pkg, structRef );
		if ( fields == null ) return;
		foreach ( var f in fields )
		{
			var key = Authored( f.Name );
			var hit = obj.FindIndex( kv => string.Equals( kv.Key, key, StringComparison.OrdinalIgnoreCase ) );
			if ( hit >= 0 ) bag[f.Name] = FromJson( vm, spkg, f, obj[hit].Value, bag.GetValueOrDefault( f.Name ) );
		}
	}

	/// <summary>A JSON value converted to property <paramref name="f"/>'s VM form (FJsonValue::TryGetNumber rounds half away from zero for integers).</summary>
	public static object FromJson( KismetVm vm, UnrealPackage pkg, KField f, object j, object old = null )
	{
		static double Num( object j ) => j switch { double d => d, bool b => b ? 1 : 0, string s when double.TryParse( s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d ) => d, _ => 0 };
		static int Round( double d ) => (int)Math.Clamp( d >= 0 ? Math.Floor( d + 0.5 ) : Math.Ceiling( d - 0.5 ), int.MinValue, int.MaxValue );
		switch ( f.Type )
		{
			case "BoolProperty": return j is bool b ? b : j is string s ? s.Equals( "true", StringComparison.OrdinalIgnoreCase ) : Num( j ) != 0;
			case "IntProperty": return Round( Num( j ) );
			case "Int64Property": return (long)Num( j );
			case "FloatProperty": return (float)Num( j );
			case "DoubleProperty": return Num( j );
			case "ByteProperty" or "EnumProperty":
				if ( j is string name && f.Ref != 0 && vm.EnumValues( EnumPath( pkg, f.Ref ) ) is { } names
					&& names.FirstOrDefault( n => n.Name.EndsWith( "::" + name, StringComparison.OrdinalIgnoreCase ) || n.Name == name ) is { Name: not null } hit )
					return (byte)hit.Value;
				return (byte)Round( Num( j ) );
			case "StrProperty" or "NameProperty" or "TextProperty": return j is string str ? str : j is double d ? G17( d ) : j is bool bb ? (bb ? "true" : "false") : "";
			case "ObjectProperty" or "ClassProperty" or "SoftObjectProperty" or "SoftClassProperty" or "WeakObjectProperty": return ParseRef( j as string );
			case "ArrayProperty" or "SetProperty":
				return j is List<object> arr && f.Inner.Length > 0 ? arr.Select( x => FromJson( vm, pkg, f.Inner[0], x ) ).ToList() : old ?? new List<object>();
			case "MapProperty":
				{
					var m = new KMap();
					if ( j is List<KeyValuePair<string, object>> o && f.Inner.Length > 1 )
						foreach ( var kv in o ) m[FromJson( vm, pkg, f.Inner[0], kv.Key )] = FromJson( vm, pkg, f.Inner[1], kv.Value );
					return m;
				}
			case "StructProperty":
				{
					var sname = pkg.ObjectName( f.Ref );
					if ( NativeStructs.TryGetValue( sname, out var members ) )
					{
						var a = old is float[] prev ? (float[])prev.Clone() : (float[])Default( pkg, f );
						if ( j is not List<KeyValuePair<string, object>> o ) return a;
						foreach ( var m in members )
						{
							var v = o.FirstOrDefault( kv => string.Equals( kv.Key, m.Name, StringComparison.OrdinalIgnoreCase ) ).Value;
							if ( m.Count == 1 ) { if ( v != null ) a[m.Index] = (float)Num( v ); continue; }
							if ( v is not List<KeyValuePair<string, object>> sub ) continue;
							foreach ( var x in NativeStructs[m.Count == 4 ? "Quat" : "Vector"] )
								if ( sub.FirstOrDefault( kv => string.Equals( kv.Key, x.Name, StringComparison.OrdinalIgnoreCase ) ).Value is { } xv ) a[m.Index + x.Index] = (float)Num( xv );
						}
						return a;
					}
					var bag = old is PropertyBag ob ? (PropertyBag)Copy( ob ) : new PropertyBag { StructName = sname };
					FillStruct( vm, pkg, f.Ref, bag, j );
					return bag;
				}
			default: return old;
		}
	}

	/// <summary>"Class'/Game/a/b.b_C'" (or "/Game/a/b.b_C") as an asset constant; "None" or anything else is None.</summary>
	static KAsset ParseRef( string s )
	{
		if ( string.IsNullOrEmpty( s ) || s == "None" ) return null;
		var cls = "Object";
		var q = s.IndexOf( '\'' );
		if ( q > 0 && s.EndsWith( "'" ) ) (cls, s) = (s[..q], s[(q + 1)..^1]);
		var dot = s.LastIndexOf( '.' );
		return dot > 0 && s.StartsWith( "/" ) ? new KAsset { ClassName = cls, Path = s[..dot], Name = s[(dot + 1)..] } : null;
	}

	static string GamePath( string path ) => path != null && path.StartsWith( "VotV/Content/", StringComparison.OrdinalIgnoreCase ) ? "/Game/" + path[13..] : path;

	static string EnumPath( UnrealPackage pkg, int r ) => r < 0 ? pkg.ImportPackagePath( r ) : pkg.Path;
}

public sealed partial class KismetVm
{
	readonly Dictionary<string, (UnrealPackage, KField[])> _structs = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>A UserDefinedStruct's members by the struct reference in <paramref name="pkg"/> (and the package declaring them), or null fields for a native struct or an unreadable one.</summary>
	public (UnrealPackage Pkg, KField[] Fields) StructFields( UnrealPackage pkg, int structRef )
	{
		if ( pkg == null || structRef == 0 ) return default;
		var name = pkg.ObjectName( structRef );
		var path = structRef < 0 ? pkg.ImportPackagePath( structRef ) : pkg.Path;
		if ( path == null || path.StartsWith( "/Script/" ) ) return default;
		var key = path + ":" + name;
		if ( _structs.TryGetValue( key, out var hit ) ) return hit;
		(UnrealPackage, KField[]) result = default;
		try
		{
			var spkg = Open( PakPath( path ) );
			if ( spkg.Exports.FirstOrDefault( e => e.ClassName == "UserDefinedStruct" && e.ObjectName == name ) is { } e ) result = (spkg, KismetReader.ReadUserStruct( spkg, e ));
		}
		catch ( Exception ex ) { Once( "struct:" + key, $"[kismet] {key}: struct unreadable ({ex.Message})" ); }
		return _structs[key] = result;
	}
}
