using System;
using System.Collections.Generic;
using System.IO;
using Votv.Unreal;

namespace Votv.Caves;

public enum CaveHeightRule { Both, Up, Down }

public sealed class CaveRow
{
	public string Name, PointClass;
	public float LengthMin, LengthMax, PitchMin, PitchMax, YawMin, YawMax, ScaleMin, ScaleMax;
	public CaveHeightRule HeightRule;
	public float HeightPoint, HeightExtend, TangentStrength;
	public List<(string Row, float Weight)> Children;
	public string Material;
}

public static class CaveTable
{
	const string CavePath = "/Game/objects/caves2/";

	public static CaveRow StructDefault => new()
	{
		Name = "None", PointClass = CavePath + "caveSplinePoint",
		LengthMin = 2000f, LengthMax = 4000f, PitchMin = -35f, PitchMax = 20f,
		YawMin = -35f, YawMax = 35f, ScaleMin = 1.5f, ScaleMax = 5f,
		TangentStrength = 1f, Children = new() { ("default", 100f) },
		Material = "/Game/materials/basic/inst_splineRock",
	};

	public static Dictionary<string, CaveRow> Read( UnrealPak pak )
	{
		var pkg = Open( pak, CavePath + "list_caveSplines" );
		var table = pkg.FindExport( "DataTable" ) ?? throw new InvalidDataException( $"{pkg.Path}: missing DataTable" );
		var reader = pkg.ExportReader( table );
		PropertyReader.ReadTagged( pkg, reader );
		PropertyReader.SkipObjectGuid( reader );
		var count = reader.I32();
		if ( count < 0 || count > (reader.Length - reader.Position) / 16 )
			throw new InvalidDataException( $"{pkg.Path}: invalid row count {count}" );

		var rows = new Dictionary<string, CaveRow>( StringComparer.OrdinalIgnoreCase );
		var materials = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		for ( var i = 0; i < count; i++ )
		{
			var row = StructDefault;
			row.Name = pkg.Name( reader );
			ReadRow( pkg, reader, row );
			if ( !materials.TryGetValue( row.PointClass, out var material ) )
			{
				material = ReadMaterial( pak, row.PointClass );
				materials.Add( row.PointClass, material );
			}
			row.Material = material;
			rows.Add( row.Name, row );
		}
		return rows;
	}

	// PropertyReader does not decode MapProperty. Read these row tags here to retain the serialized map order.
	static void ReadRow( UnrealPackage pkg, ByteReader reader, CaveRow row )
	{
		while ( true )
		{
			var name = pkg.Name( reader );
			if ( name == "None" ) return;
			var type = pkg.Name( reader );
			var size = reader.I32();
			reader.Skip( 4 ); // static array index
			string inner = null, value = null;
			switch ( type )
			{
				case "StructProperty": inner = pkg.Name( reader ); reader.Skip( 16 ); break;
				case "BoolProperty": reader.Skip( 1 ); break;
				case "ByteProperty":
				case "EnumProperty":
				case "ArrayProperty":
				case "SetProperty": inner = pkg.Name( reader ); break;
				case "MapProperty": inner = pkg.Name( reader ); value = pkg.Name( reader ); break;
			}
			if ( reader.U8() != 0 ) reader.Skip( 16 );
			if ( size < 0 || size > reader.Length - reader.Position )
				throw new InvalidDataException( $"{pkg.Path}: invalid size for {row.Name}.{name}" );
			var end = reader.Position + size;
			var suffix = name.LastIndexOf( '_' );
			if ( suffix > 0 && name.Length - suffix == 33 )
			{
				var index = name.LastIndexOf( '_', suffix - 1 );
				if ( index >= 0 ) name = name[..index];
			}

			if ( type == "StructProperty" && inner == "Vector2D" && size == 8 )
			{
				var pair = (reader.F32(), reader.F32());
				switch ( name )
				{
					case "length": (row.LengthMin, row.LengthMax) = pair; break;
					case "turn_pitch": (row.PitchMin, row.PitchMax) = pair; break;
					case "turn_yaw": (row.YawMin, row.YawMax) = pair; break;
					case "scale": (row.ScaleMin, row.ScaleMax) = pair; break;
					case "spawnHeight_point-extend": (row.HeightPoint, row.HeightExtend) = pair; break;
				}
			}
			else if ( name == "segment" && size == 4 )
				row.PointClass = pkg.ImportPackagePath( reader.I32() ) ?? row.PointClass;
			else if ( name == "tangentStrength" && size == 4 )
				row.TangentStrength = reader.F32();
			else if ( name == "heightDirection" )
				row.HeightRule = ReadHeight( pkg, reader, size );
			else if ( name == "childSegments" && inner == "NameProperty" && value == "FloatProperty" )
				row.Children = ReadChildren( pkg, reader, end );
			reader.Position = end;
		}
	}

	static CaveHeightRule ReadHeight( UnrealPackage pkg, ByteReader reader, int size )
	{
		if ( size == 1 ) return (CaveHeightRule)reader.U8();
		return pkg.Name( reader ) switch
		{
			"enum_caveHeightDirection::NewEnumerator1" => CaveHeightRule.Up,
			"enum_caveHeightDirection::NewEnumerator2" => CaveHeightRule.Down,
			_ => CaveHeightRule.Both,
		};
	}

	static List<(string Row, float Weight)> ReadChildren( UnrealPackage pkg, ByteReader reader, int end )
	{
		if ( end - reader.Position < 8 ) throw new InvalidDataException( $"{pkg.Path}: truncated child map" );
		var removed = reader.I32();
		if ( removed < 0 || removed > (end - reader.Position - 4) / 8 )
			throw new InvalidDataException( $"{pkg.Path}: invalid removed child count" );
		reader.Skip( removed * 8 );
		var count = reader.I32();
		if ( count < 0 || count > (end - reader.Position) / 12 )
			throw new InvalidDataException( $"{pkg.Path}: invalid child count" );
		var list = new List<(string Row, float Weight)>( count );
		for ( var i = 0; i < count; i++ ) list.Add( (pkg.Name( reader ), reader.F32()) );
		return list;
	}

	static string ReadMaterial( UnrealPak pak, string pointClass )
	{
		var pkg = Open( pak, pointClass );
		foreach ( var export in pkg.Exports )
		{
			if ( export.ClassName != "SplineMeshComponent" || export.ObjectName != "splineMeshCave_GEN_VARIABLE" ) continue;
			var materials = PropertyReader.ReadTagged( pkg, pkg.ExportReader( export ) ).Array( "OverrideMaterials" );
			if ( materials.Count != 0 && materials[0] is ObjectRef slot )
			{
				var path = pkg.ImportPackagePath( slot.Index );
				if ( path is not null ) return path;
			}
		}
		return pointClass == CavePath + "caveSplinePoint" ? StructDefault.Material : ReadMaterial( pak, CavePath + "caveSplinePoint" );
	}

	/// <summary>
	/// mat_object_splineMesh is world-aligned: tex_X/tex_Y on the walls, tex_Z on floor and ceiling, one copy per
	/// "size" cm. Walks the instance chain (instance values win) and returns the texture object paths and the size.
	/// </summary>
	public static (string Side, string Top, float Size) ReadTriplanar( UnrealPak pak, string material )
	{
		string side = null, top = null;
		float? size = null;
		for ( var depth = 0; material is not null && depth < 8; depth++ )
		{
			var pkg = Open( pak, material );
			var export = pkg.Exports.FirstOrDefault( e => e.ClassName is "MaterialInstanceConstant" or "Material" );
			if ( export is null ) break;
			var props = PropertyReader.ReadTagged( pkg, pkg.ExportReader( export ) );
			void Take( string name, object value )
			{
				if ( name == "size" && value is float f ) size ??= f;
				if ( value is not ObjectRef r || pkg.ImportPackagePath( r.Index ) is not { } path ) return;
				if ( name == "tex_X" ) side ??= path;
				else if ( name == "tex_Z" ) top ??= path;
			}
			foreach ( var kind in new[] { "Texture", "Scalar" } )
				foreach ( var p in props.Array( kind + "ParameterValues" ).OfType<PropertyBag>() )
					Take( p.Struct( "ParameterInfo" )?.Get<string>( "Name" ), p.Get<object>( "ParameterValue" ) );
			// Cooked base materials keep their defaults as parallel name/value arrays
			var cached = props.Struct( "CachedExpressionData" )?.Struct( "Parameters" );
			foreach ( var (entry, kind) in new[] { ("RuntimeEntries[2]", "Texture"), ("RuntimeEntries", "Scalar") } )
			{
				var names = cached?.Struct( entry )?.Array( "ParameterInfos" );
				if ( names is null ) continue;
				var values = cached.Array( kind + "Values" );
				for ( var i = 0; i < Math.Min( names.Count, values.Count ); i++ )
					if ( names[i] is PropertyBag n ) Take( n.Get<string>( "Name" ), values[i] );
			}
			material = export.ClassName == "MaterialInstanceConstant" ? pkg.ImportPackagePath( props.Get<ObjectRef>( "Parent" ).Index ) : null;
		}
		return (side, top ?? side, size ?? 500f);
	}

	static UnrealPackage Open( UnrealPak pak, string gamePath ) => new( pak, "VotV/Content/" + gamePath[6..] );
}
