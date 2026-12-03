using System;
using System.Collections.Generic;
using System.IO;

namespace Votv.Unreal;

/// <summary>LOD0 geometry of a static mesh, in Unreal space (centimetres, left-handed, Z up).</summary>
public sealed class MeshData
{
	public sealed class Section
	{
		public int MaterialIndex, FirstIndex, NumTriangles;
		public bool EnableCollision;
	}

	public sealed class MaterialSlot
	{
		public int MaterialIndex;
		public string SlotName;
		/// <summary>Package path of the material, e.g. "/Game/materials/crate_mat", or null.</summary>
		public string MaterialPackage;
		public string MaterialName;
	}

	public int VertexCount;
	public float[] Positions;  // xyz
	public float[] Normals;    // xyz
	public float[] Tangents;   // xyzw, w = binormal sign
	public float[] UVs;        // uv for channel 0
	public int UVChannels;
	public byte[] Colors;      // rgba, null when the mesh has none
	public int[] Indices;
	public List<Section> Sections = new();
	public List<MaterialSlot> Materials = new();
	public PropertyBag Properties;
	public int BodySetupIndex;
}

public static class StaticMeshReader
{
	public static MeshData Read( UnrealPackage pkg )
	{
		var export = pkg.FindExport( "StaticMesh" ) ?? throw new InvalidDataException( $"{pkg.Path}: no StaticMesh export" );
		var r = pkg.ExportReader( export );
		var mesh = new MeshData { Properties = PropertyReader.ReadTagged( pkg, r ) };
		PropertyReader.SkipObjectGuid( r );

		r.Skip( 2 ); // strip flags
		var cooked = r.Bool32();
		if ( !cooked ) throw new InvalidDataException( $"{pkg.Path}: not cooked" );
		mesh.BodySetupIndex = r.I32();
		r.I32(); // NavCollision
		r.Skip( 16 ); // LightingGuid
		var sockets = r.I32();
		r.Skip( sockets * 4 );

		// FStaticMeshRenderData
		var lodCount = r.I32();
		if ( lodCount < 1 ) throw new InvalidDataException( $"{pkg.Path}: no LODs" );
		for ( var lod = 0; lod < lodCount; lod++ )
		{
			var keep = lod == 0 ? mesh : null;
			ReadLod( pkg, r, keep );
			if ( lod == 0 ) break; // the rest of the render data (other LODs, distance fields) isn't needed
		}

		// Materials come after render data we don't parse, so take them from the import table instead,
		// ordered by the mesh's StaticMaterials when it was saved as a tagged property.
		ResolveMaterials( pkg, mesh );
		return mesh;
	}

	static void ReadLod( UnrealPackage pkg, ByteReader r, MeshData mesh )
	{
		var strip = r.U16();
		var sectionCount = r.I32();
		var sections = new List<MeshData.Section>();
		for ( var i = 0; i < sectionCount; i++ )
		{
			var section = new MeshData.Section { MaterialIndex = r.I32(), FirstIndex = r.I32(), NumTriangles = r.I32() };
			r.Skip( 4 + 4 ); // min/max vertex index
			section.EnableCollision = r.Bool32();
			r.Skip( 3 * 4 ); // shadow, force opaque, visible in ray tracing
			sections.Add( section );
		}
		r.F32(); // MaxDeviation
		var cookedOut = r.Bool32();
		var inlined = r.Bool32();
		if ( (strip & 2) != 0 || cookedOut ) throw new InvalidDataException( $"{pkg.Path}: LOD0 has no render data" );

		ByteReader buffers;
		if ( inlined ) buffers = r;
		else
		{
			var bulk = pkg.ReadBulkData( r ) ?? throw new InvalidDataException( $"{pkg.Path}: LOD0 streamed data missing" );
			buffers = new ByteReader( bulk );
		}

		if ( mesh is null ) return;
		mesh.Sections = sections;
		ReadBuffers( pkg, buffers, mesh );
	}

	static void ReadBuffers( UnrealPackage pkg, ByteReader r, MeshData mesh )
	{
		r.Skip( 2 ); // strip flags

		// FPositionVertexBuffer
		r.I32(); // stride
		var numVerts = r.I32();
		var posSize = r.I32(); var posCount = r.I32();
		if ( posSize != 12 || posCount != numVerts ) throw new InvalidDataException( $"{pkg.Path}: unexpected position buffer {posSize}x{posCount}" );
		mesh.VertexCount = numVerts;
		mesh.Positions = new float[numVerts * 3];
		for ( var i = 0; i < mesh.Positions.Length; i++ ) mesh.Positions[i] = r.F32();

		// FStaticMeshVertexBuffer
		var vbStrip = r.U16();
		var numTexCoords = r.I32();
		var vbVerts = r.I32();
		var fullUVs = r.Bool32();
		var highPrecisionTangents = r.Bool32();
		if ( vbVerts != numVerts ) throw new InvalidDataException( $"{pkg.Path}: vertex count mismatch {vbVerts} != {numVerts}" );
		mesh.UVChannels = numTexCoords;
		mesh.Normals = new float[numVerts * 3];
		mesh.Tangents = new float[numVerts * 4];
		mesh.UVs = new float[numVerts * 2];
		if ( (vbStrip & 2) == 0 )
		{
			var tanSize = r.I32(); var tanCount = r.I32();
			if ( tanCount != numVerts || tanSize != (highPrecisionTangents ? 16 : 8) ) throw new InvalidDataException( $"{pkg.Path}: tangent buffer {tanSize}x{tanCount}" );
			for ( var i = 0; i < numVerts; i++ )
			{
				ReadPacked( r, highPrecisionTangents, out var tx, out var ty, out var tz, out _ );
				ReadPacked( r, highPrecisionTangents, out var nx, out var ny, out var nz, out var nw );
				mesh.Tangents[i * 4] = tx; mesh.Tangents[i * 4 + 1] = ty; mesh.Tangents[i * 4 + 2] = tz;
				mesh.Tangents[i * 4 + 3] = nw < 0 ? -1 : 1;
				mesh.Normals[i * 3] = nx; mesh.Normals[i * 3 + 1] = ny; mesh.Normals[i * 3 + 2] = nz;
			}

			var uvSize = r.I32(); var uvCount = r.I32();
			var perChannel = fullUVs ? 8 : 4;
			if ( uvSize != perChannel * numTexCoords && uvSize != perChannel ) throw new InvalidDataException( $"{pkg.Path}: uv element size {uvSize}" );
			var end = r.Position + uvSize * uvCount;
			var uvVerts = uvCount * uvSize / (perChannel * numTexCoords);
			for ( var i = 0; i < Math.Min( uvVerts, numVerts ); i++ )
			{
				for ( var c = 0; c < numTexCoords; c++ )
				{
					float u = fullUVs ? r.F32() : r.Half();
					float v = fullUVs ? r.F32() : r.Half();
					if ( c == 0 ) { mesh.UVs[i * 2] = u; mesh.UVs[i * 2 + 1] = v; }
				}
			}
			r.Position = end;
		}

		// FColorVertexBuffer
		var colStrip = r.U16();
		r.I32(); // stride
		var colVerts = r.I32();
		if ( (colStrip & 2) == 0 && colVerts > 0 )
		{
			var cSize = r.I32(); var cCount = r.I32();
			if ( cSize != 4 ) throw new InvalidDataException( $"{pkg.Path}: color element size {cSize}" );
			var raw = r.Bytes( cCount * 4 );
			if ( cCount == numVerts )
			{
				mesh.Colors = new byte[numVerts * 4];
				for ( var i = 0; i < numVerts; i++ )
				{
					// FColor is stored BGRA
					mesh.Colors[i * 4] = raw[i * 4 + 2];
					mesh.Colors[i * 4 + 1] = raw[i * 4 + 1];
					mesh.Colors[i * 4 + 2] = raw[i * 4];
					mesh.Colors[i * 4 + 3] = raw[i * 4 + 3];
				}
			}
		}

		// FRawStaticIndexBuffer
		var is32 = r.Bool32();
		var iSize = r.I32(); var iCount = r.I32();
		if ( iSize != 1 ) throw new InvalidDataException( $"{pkg.Path}: index element size {iSize}" );
		var bytes = r.Bytes( iCount );
		var stride = is32 ? 4 : 2;
		mesh.Indices = new int[iCount / stride];
		for ( var i = 0; i < mesh.Indices.Length; i++ )
			mesh.Indices[i] = is32 ? BitConverter.ToInt32( bytes, i * 4 ) : BitConverter.ToUInt16( bytes, i * 2 );

		foreach ( var index in mesh.Indices )
			if ( (uint)index >= (uint)numVerts ) throw new InvalidDataException( $"{pkg.Path}: index {index} out of range ({numVerts})" );
		foreach ( var s in mesh.Sections )
			if ( s.FirstIndex < 0 || s.FirstIndex + s.NumTriangles * 3 > mesh.Indices.Length ) throw new InvalidDataException( $"{pkg.Path}: section out of range" );
	}

	static void ReadPacked( ByteReader r, bool high, out float x, out float y, out float z, out float w )
	{
		if ( high )
		{
			x = r.I16() / 32767f; y = r.I16() / 32767f; z = r.I16() / 32767f; w = r.I16() / 32767f;
			return;
		}
		// FPackedNormal is signed bytes since 4.20 (IncreaseNormalPrecision)
		x = (sbyte)r.U8() / 127f; y = (sbyte)r.U8() / 127f; z = (sbyte)r.U8() / 127f; w = (sbyte)r.U8() / 127f;
	}

	static void ResolveMaterials( UnrealPackage pkg, MeshData mesh )
	{
		var maxIndex = 0;
		foreach ( var s in mesh.Sections ) maxIndex = Math.Max( maxIndex, s.MaterialIndex );

		var tagged = mesh.Properties.Array( "StaticMaterials" );
		if ( tagged.Count > 0 )
		{
			for ( var i = 0; i < tagged.Count; i++ )
			{
				if ( tagged[i] is not PropertyBag sm ) continue;
				var mat = sm.Get<ObjectRef>( "MaterialInterface" );
				mesh.Materials.Add( new MeshData.MaterialSlot
				{
					MaterialIndex = i,
					SlotName = sm.Get<string>( "MaterialSlotName" ),
					MaterialPackage = pkg.ImportPackagePath( mat.Index ),
					MaterialName = pkg.ObjectName( mat.Index ),
				} );
			}
			return;
		}

		// shortcut: without tagged StaticMaterials, assume material imports appear in slot order; wrong for some multi-material meshes.
		var slot = 0;
		for ( var i = 0; i < pkg.Imports.Count; i++ )
		{
			var imp = pkg.Imports[i];
			if ( !imp.ClassName.StartsWith( "Material" ) || imp.ClassName == "MaterialFunction" ) continue;
			mesh.Materials.Add( new MeshData.MaterialSlot
			{
				MaterialIndex = slot++,
				MaterialPackage = pkg.ImportPackagePath( -(i + 1) ),
				MaterialName = imp.ObjectName,
			} );
		}
	}
}
