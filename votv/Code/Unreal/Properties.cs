using System;
using System.Collections.Generic;
using System.IO;

namespace Votv.Unreal;

/// <summary>A reference to another object: negative = import, positive = export, 0 = null.</summary>
public readonly record struct ObjectRef( int Index )
{
	public bool IsNull => Index == 0;
}

/// <summary>A soft object path such as "/Game/meshes/crate.crate".</summary>
public readonly record struct SoftRef( string AssetPath, string SubPath );

/// <summary>UE 4.27 FRichCurveKey (28 bytes: 3 enum bytes + 1 pad + 6 floats).</summary>
public readonly record struct RichCurveKey(
	byte InterpMode, byte TangentMode, byte TangentWeightMode,
	float Time, float Value, float ArriveTangent, float ArriveTangentWeight, float LeaveTangent, float LeaveTangentWeight );

/// <summary>Tagged properties of an object or struct. Static arrays store element N under "Name[N]".</summary>
public sealed class PropertyBag : Dictionary<string, object>
{
	public string StructName { get; init; }

	public T Get<T>( string name, T fallback = default ) => TryGetValue( name, out var v ) && v is T t ? t : fallback;
	public List<object> Array( string name ) => Get<List<object>>( name ) ?? new List<object>();
	public PropertyBag Struct( string name ) => Get<PropertyBag>( name );
}

/// <summary>
/// Reads UE4 tagged property streams (FPropertyTag + value) into <see cref="PropertyBag"/>s.
/// Values that aren't understood are skipped using the tag's size, so unknown types never desync the stream.
/// </summary>
public static class PropertyReader
{
	// Binary-serialized ("native") structs and their sizes in UE4.27
	static readonly Dictionary<string, int> NativeStructSizes = new()
	{
		["Vector"] = 12, ["Vector4"] = 16, ["Vector2D"] = 8, ["Rotator"] = 12, ["Quat"] = 16,
		["LinearColor"] = 16, ["Color"] = 4, ["Guid"] = 16, ["IntPoint"] = 8, ["IntVector"] = 12,
		["Box"] = 25, ["Box2D"] = 17, ["Plane"] = 16, ["Matrix"] = 64, ["FrameNumber"] = 4,
		["DateTime"] = 8, ["Timespan"] = 8, ["SoftObjectPath"] = -1, ["SoftClassPath"] = -1,
		["PerPlatformFloat"] = 8, ["PerPlatformInt"] = 8, ["PerPlatformBool"] = 8, ["NavAgentSelector"] = 4,
		["Vector_NetQuantize"] = 12, ["Vector_NetQuantize10"] = 12, ["Vector_NetQuantize100"] = 12,
		["Vector_NetQuantizeNormal"] = 12, ["RichCurveKey"] = 27, ["SkeletalMeshSamplingLODBuiltData"] = -1,
		["GameplayTagContainer"] = -1, ["GameplayTag"] = -1, ["MovieSceneFrameRange"] = -1,
	};

	public static PropertyBag ReadTagged( UnrealPackage pkg, ByteReader r, string structName = null )
	{
		var bag = new PropertyBag { StructName = structName };
		while ( true )
		{
			var name = pkg.Name( r );
			if ( name == "None" ) break;

			var type = pkg.Name( r );
			var size = r.I32();
			var arrayIndex = r.I32();

			string tagStruct = null, inner = null, valueType = null, enumName = null;
			var boolValue = false;
			switch ( type )
			{
				case "StructProperty": tagStruct = pkg.Name( r ); r.Skip( 16 ); break;
				case "BoolProperty": boolValue = r.U8() != 0; break;
				case "ByteProperty":
				case "EnumProperty": enumName = pkg.Name( r ); break;
				case "ArrayProperty":
				case "SetProperty": inner = pkg.Name( r ); break;
				case "MapProperty": inner = pkg.Name( r ); valueType = pkg.Name( r ); break;
			}
			if ( r.U8() != 0 ) r.Skip( 16 ); // property guid

			var start = r.Position;
			object value;
			try
			{
				value = type switch
				{
					"BoolProperty" => boolValue,
					"StructProperty" => ReadStruct( pkg, r, tagStruct, size ),
					"ArrayProperty" => ReadArray( pkg, r, inner, size ),
					"ByteProperty" => size == 1 ? r.U8() : pkg.Name( r ),
					_ => ReadSimple( pkg, r, type, size ),
				};
			}
			catch ( Exception ) when ( size >= 0 && start + size <= r.Length )
			{
				value = null; // unreadable value: skip it below
			}

			r.Position = start + (type == "BoolProperty" ? 0 : size);
			bag[arrayIndex == 0 ? name : $"{name}[{arrayIndex}]"] = value;
		}
		return bag;
	}

	static object ReadSimple( UnrealPackage pkg, ByteReader r, string type, int size )
	{
		switch ( type )
		{
			case "IntProperty": return r.I32();
			case "UInt32Property": return r.U32();
			case "Int64Property":
			case "UInt64Property": return r.I64();
			case "Int16Property": return (int)r.I16();
			case "UInt16Property": return (int)r.U16();
			case "Int8Property": return (int)(sbyte)r.U8();
			case "FloatProperty": return r.F32();
			case "DoubleProperty": return r.F64();
			case "NameProperty":
			case "EnumProperty": return pkg.Name( r );
			case "StrProperty": return r.FString();
			case "TextProperty": return VotvCatalog.ReadText( pkg, r );
			case "ObjectProperty":
			case "ClassProperty":
			case "WeakObjectProperty":
			case "InterfaceProperty": return new ObjectRef( r.I32() );
			case "SoftObjectProperty":
			case "SoftClassProperty": return ReadSoftRef( pkg, r );
			default:
				r.Skip( size );
				return null;
		}
	}

	static SoftRef ReadSoftRef( UnrealPackage pkg, ByteReader r ) => new( pkg.Name( r ), r.FString() );

	static object ReadStruct( UnrealPackage pkg, ByteReader r, string structName, int size )
	{
		switch ( structName )
		{
			case "Vector":
			case "Vector_NetQuantize":
			case "Vector_NetQuantize10":
			case "Vector_NetQuantize100":
			case "Vector_NetQuantizeNormal":
			case "Rotator":
				return new[] { r.F32(), r.F32(), r.F32() };
			case "Vector2D": return new[] { r.F32(), r.F32() };
			case "Vector4":
			case "Quat":
			case "LinearColor":
			case "Plane":
				return new[] { r.F32(), r.F32(), r.F32(), r.F32() };
			case "Color":
				{
					var b = r.U8(); var g = r.U8(); var rr = r.U8(); var a = r.U8();
					return new[] { rr / 255f, g / 255f, b / 255f, a / 255f };
				}
			case "IntPoint": return new[] { r.I32(), r.I32() };
			case "IntVector": return new[] { r.I32(), r.I32(), r.I32() };
			case "SoftObjectPath":
			case "SoftClassPath": return ReadSoftRef( pkg, r );
			case "PerPlatformFloat": r.I32(); return r.F32();
			case "PerPlatformInt": r.I32(); return r.I32();
			case "Guid": return r.Bytes( 16 );
			case "RichCurveKey":
				{
					var interp = r.U8(); var tan = r.U8(); var weight = r.U8();
					return new RichCurveKey( interp, tan, weight, r.F32(), r.F32(), r.F32(), r.F32(), r.F32(), r.F32() );
				}
		}

		if ( NativeStructSizes.TryGetValue( structName, out var native ) )
		{
			r.Skip( native >= 0 ? native : size );
			return null;
		}

		return ReadTagged( pkg, r, structName );
	}

	static List<object> ReadArray( UnrealPackage pkg, ByteReader r, string inner, int size )
	{
		var end = r.Position + size;
		var count = r.I32();
		var list = new List<object>( Math.Min( count, 4096 ) );
		if ( count == 0 ) return list;

		if ( inner == "StructProperty" )
		{
			// Arrays of structs carry one inner tag describing the element struct
			pkg.Name( r ); pkg.Name( r ); // name, type
			r.I32(); r.I32(); // size, array index
			var structName = pkg.Name( r );
			r.Skip( 16 );
			if ( r.U8() != 0 ) r.Skip( 16 );
			for ( var i = 0; i < count; i++ ) list.Add( ReadStruct( pkg, r, structName, -1 ) );
			return list;
		}

		if ( inner == "BoolProperty" )
		{
			for ( var i = 0; i < count; i++ ) list.Add( r.U8() != 0 );
			return list;
		}

		if ( inner == "ByteProperty" )
		{
			var elementSize = (end - r.Position) / count;
			for ( var i = 0; i < count; i++ ) list.Add( elementSize == 1 ? r.U8() : pkg.Name( r ) );
			return list;
		}

		for ( var i = 0; i < count; i++ ) list.Add( ReadSimple( pkg, r, inner, (end - r.Position) / (count - i) ) );
		return list;
	}

	/// <summary>Skips UObject's trailing serialization after its tagged properties (the optional object guid).</summary>
	public static void SkipObjectGuid( ByteReader r )
	{
		if ( r.I32() != 0 ) r.Skip( 16 );
	}
}
