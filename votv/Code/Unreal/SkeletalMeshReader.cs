using System;
using System.Collections.Generic;
using System.IO;

namespace Votv.Unreal;

/// <summary>
/// LOD0 of a cooked USkeletalMesh in its reference (bind) pose, as static <see cref="MeshData"/>: enough to draw a
/// rigid prop like the garage shutter or a wall button. Bones and skin weights are ignored.
/// </summary>
/// <remarks>
/// FSkeletalMeshLODRenderData's layout shifts with engine flags, so the buffers are found by their headers instead of
/// walking every field: the index container (u8 size, bulk array) directly precedes the position buffer (stride 12,
/// count, bulk 12 x count), which is followed by the FStaticMeshVertexBuffer that StaticMeshReader already knows.
/// Sections are the run of (u16 material, u32 base index, u32 triangles) records that tile the index buffer.
/// </remarks>
public static class SkeletalMeshReader
{
	public static MeshData Read( UnrealPackage pkg )
	{
		var export = pkg.FindExport( "SkeletalMesh" ) ?? throw new InvalidDataException( $"{pkg.Path}: no SkeletalMesh export" );
		var r = pkg.ExportReader( export );
		var mesh = new MeshData { Properties = PropertyReader.ReadTagged( pkg, r ) };
		var native = r.Position;
		var data = r.Data;

		// Streamed LODs keep their buffers in bulk data; inline ones sit in the export. Try the export first.
		var (buffers, start) = (data, native);
		if ( !TryBuffers( buffers, start, mesh ) )
		{
			var bulk = pkg.ReadBulkData( r );
			if ( bulk is null || !TryBuffers( bulk, 0, mesh ) ) throw new InvalidDataException( $"{pkg.Path}: LOD0 buffers not found" );
		}

		var triangles = mesh.Indices.Length / 3;
		mesh.Sections = FindSections( data, native, triangles ) ?? new List<MeshData.Section> { new() { MaterialIndex = 0, FirstIndex = 0, NumTriangles = triangles } };
		ResolveMaterials( pkg, data, native, mesh );
		return mesh;
	}

	static int I32( byte[] d, int p ) => BitConverter.ToInt32( d, p );

	static bool TryBuffers( byte[] d, int start, MeshData mesh )
	{
		for ( var p = start; p + 16 <= d.Length; p++ )
		{
			if ( I32( d, p ) != 12 || I32( d, p + 8 ) != 12 ) continue;
			var count = I32( d, p + 4 );
			if ( count <= 2 || count > 1_000_000 || I32( d, p + 12 ) != count || p + 16 + (long)count * 12 > d.Length ) continue;
			if ( !TryIndices( d, start, p, out var indices ) || indices.Length < 3 ) continue;
			var r = new ByteReader( d ) { Position = p + 16 };
			var positions = new float[count * 3];
			for ( var i = 0; i < positions.Length; i++ ) positions[i] = r.F32();
			if ( !TryVertexBuffer( r, count, mesh ) ) continue;
			var ok = true;
			foreach ( var index in indices ) if ( (uint)index >= (uint)count ) { ok = false; break; }
			if ( !ok ) continue;
			mesh.VertexCount = count;
			mesh.Positions = positions;
			mesh.Indices = indices;
			return true;
		}
		return false;
	}

	/// <summary>The index container ending exactly at <paramref name="end"/>: u8 element size, then a bulk array of it.</summary>
	static bool TryIndices( byte[] d, int start, int end, out int[] indices )
	{
		indices = null;
		foreach ( var size in new[] { 2, 4 } )
			for ( var q = end - 9; q >= start; q-- )
			{
				if ( d[q] != size || I32( d, q + 1 ) != size ) continue;
				var count = I32( d, q + 5 );
				if ( count <= 0 || q + 9 + (long)count * size != end ) continue;
				indices = new int[count];
				for ( var i = 0; i < count; i++ ) indices[i] = size == 4 ? I32( d, q + 9 + i * 4 ) : BitConverter.ToUInt16( d, q + 9 + i * 2 );
				return count % 3 == 0;
			}
		return false;
	}

	/// <summary>FStaticMeshVertexBuffer: normals/tangents and UV channel 0.</summary>
	static bool TryVertexBuffer( ByteReader r, int count, MeshData mesh, bool separateUVElements = false )
	{
		try
		{
			var strip = r.U16();
			var channels = r.I32();
			if ( r.I32() != count || channels < 1 || channels > 8 ) return false;
			var fullUVs = r.Bool32();
			var high = r.Bool32();
			mesh.UVChannels = channels;
			mesh.Normals = new float[count * 3];
			mesh.Tangents = new float[count * 4];
			mesh.UVs = new float[count * 2];
			if ( (strip & 2) != 0 ) return true;
			if ( r.I32() != (high ? 16 : 8) || r.I32() != count ) return false;
			for ( var i = 0; i < count; i++ )
			{
				Packed( r, high, out var tx, out var ty, out var tz, out _ );
				Packed( r, high, out var nx, out var ny, out var nz, out var nw );
				mesh.Tangents[i * 4] = tx; mesh.Tangents[i * 4 + 1] = ty; mesh.Tangents[i * 4 + 2] = tz; mesh.Tangents[i * 4 + 3] = nw < 0 ? -1 : 1;
				mesh.Normals[i * 3] = nx; mesh.Normals[i * 3 + 1] = ny; mesh.Normals[i * 3 + 2] = nz;
			}
			var per = fullUVs ? 8 : 4;
			var size = r.I32(); var uvCount = r.I32();
			if ( separateUVElements ? size != per || uvCount != count * channels : size != per * channels || uvCount != count ) return false;
			for ( var i = 0; i < count; i++ )
				for ( var c = 0; c < channels; c++ )
				{
					float u = fullUVs ? r.F32() : r.Half(), v = fullUVs ? r.F32() : r.Half();
					if ( c == 0 ) { mesh.UVs[i * 2] = u; mesh.UVs[i * 2 + 1] = v; }
				}
			return true;
		}
		catch ( Exception ) { return false; }
	}

	static void Packed( ByteReader r, bool high, out float x, out float y, out float z, out float w )
	{
		if ( high ) { x = r.I16() / 32767f; y = r.I16() / 32767f; z = r.I16() / 32767f; w = r.I16() / 32767f; return; }
		x = (sbyte)r.U8() / 127f; y = (sbyte)r.U8() / 127f; z = (sbyte)r.U8() / 127f; w = (sbyte)r.U8() / 127f;
	}

	/// <summary>The render sections: an array count, then records whose base indices tile 0..triangles*3.</summary>
	static List<MeshData.Section> FindSections( byte[] d, int start, int triangles )
	{
		for ( var p = start; p + 14 <= d.Length; p++ )
		{
			var n = I32( d, p );
			if ( n < 1 || n > 16 || BitConverter.ToUInt16( d, p + 4 ) > 16 || I32( d, p + 6 ) != 0 ) continue;
			var sections = new List<MeshData.Section>();
			var at = p + 4;
			var covered = 0;
			for ( var s = 0; s < n && at + 10 <= d.Length; s++ )
			{
				// The next record starts within ~1 KB (cloth/bone maps between); find it by its expected base index.
				var found = -1;
				for ( var q = at; q + 10 <= d.Length && q < at + 4096; q++ )
					if ( BitConverter.ToUInt16( d, q ) <= 16 && I32( d, q + 2 ) == covered * 3 && I32( d, q + 6 ) > 0 && covered + I32( d, q + 6 ) <= triangles ) { found = q; break; }
				if ( found < 0 ) break;
				var tris = I32( d, found + 6 );
				sections.Add( new MeshData.Section { MaterialIndex = BitConverter.ToUInt16( d, found ), FirstIndex = covered * 3, NumTriangles = tris } );
				covered += tris;
				at = found + 10;
			}
			if ( sections.Count == n && covered == triangles ) return sections;
		}
		return null;
	}

	/// <summary>
	/// Material slots in the order of USkeletalMesh's native Materials array (strip flags, bounds, then a count and one
	/// FSkeletalMaterial per slot, each starting with its material reference); import order if that isn't found.
	/// </summary>
	static void ResolveMaterials( UnrealPackage pkg, byte[] d, int native, MeshData mesh )
	{
		bool IsMaterial( int index ) => index < 0 && -index <= pkg.Imports.Count && pkg.Imports[-index - 1].ClassName is var c && c.StartsWith( "Material" ) && c != "MaterialFunction";
		var refs = new List<int>();
		for ( var p = native; p + 8 <= d.Length && p < native + 256 && refs.Count == 0; p++ )
		{
			var n = I32( d, p );
			if ( n < 1 || n > 16 || !IsMaterial( I32( d, p + 4 ) ) ) continue;
			// Each FSkeletalMaterial is a reference plus slot names and UV density; the next reference is the next material import.
			for ( var q = p + 4; q + 4 <= d.Length && refs.Count < n && q < p + 4 + n * 96; q++ )
				if ( IsMaterial( I32( d, q ) ) ) { refs.Add( I32( d, q ) ); q += 3; }
			if ( refs.Count != n ) refs.Clear();
		}
		if ( refs.Count == 0 )
			for ( var i = 0; i < pkg.Imports.Count; i++ )
				if ( IsMaterial( -(i + 1) ) ) refs.Add( -(i + 1) );
		for ( var slot = 0; slot < refs.Count; slot++ )
			mesh.Materials.Add( new MeshData.MaterialSlot { MaterialIndex = slot, MaterialPackage = pkg.ImportPackagePath( refs[slot] ), MaterialName = pkg.ObjectName( refs[slot] ) } );
	}

	/// <summary>Reads the cooked LOD0 geometry, reference skeleton, and section-local skin weights.</summary>
	public static SkinnedMeshData ReadSkinned( UnrealPackage pkg )
	{
		var export = pkg.FindExport( "SkeletalMesh" ) ?? throw new InvalidDataException( $"{pkg.Path}: no SkeletalMesh export" );
		var r = pkg.ExportReader( export );
		var mesh = new MeshData { Properties = PropertyReader.ReadTagged( pkg, r ) };
		PropertyReader.SkipObjectGuid( r );
		r.Skip( 2 + 28 ); // Strip flags and FBoxSphereBounds.
		var materials = SkeletonReader.Count( r, 40 );
		for ( var i = 0; i < materials; i++ )
		{
			var reference = r.I32();
			var slot = pkg.Name( r );
			if ( r.Bool32() ) pkg.Name( r ); // Imported slot name, normally stripped.
			r.Skip( 24 ); // FMeshUVChannelInfo
			mesh.Materials.Add( new() { MaterialIndex = i, SlotName = slot, MaterialPackage = pkg.ImportPackagePath( reference ), MaterialName = pkg.ObjectName( reference ) } );
		}

		var skeleton = SkeletonReader.ReadReference( pkg, r );
		if ( !r.Bool32() || SkeletonReader.Count( r, 2 ) == 0 )
			throw new InvalidDataException( $"{pkg.Path}: no cooked LOD0" );
		var lodStrip = r.U16();
		var cookedOut = r.Bool32();
		var inlined = r.Bool32();
		if ( cookedOut || (lodStrip & 2) != 0 ) throw new InvalidDataException( $"{pkg.Path}: LOD0 was stripped" );
		r.Skip( SkeletonReader.Count( r, 2 ) * 2 ); // RequiredBones
		var sections = ReadRenderSections( r, mesh, skeleton.Bones.Count );
		r.Skip( SkeletonReader.Count( r, 2 ) * 2 ); // ActiveBoneIndices
		var bufferSize = r.I32();
		if ( !inlined ) r = new ByteReader( pkg.ReadBulkData( r ) ?? throw new InvalidDataException( $"{pkg.Path}: missing LOD0 bulk data" ) );
		if ( bufferSize <= 0 || bufferSize > r.Length - r.Position ) throw new InvalidDataException( $"{pkg.Path}: invalid LOD0 buffer size" );

		r.Skip( 2 ); // Streamed buffer strip flags.
		var indexSize = r.U8();
		if ( indexSize is not (2 or 4) || r.I32() != indexSize ) throw new InvalidDataException( $"{pkg.Path}: invalid index buffer stride" );
		mesh.Indices = new int[SkeletonReader.Count( r, indexSize )];
		for ( var i = 0; i < mesh.Indices.Length; i++ ) mesh.Indices[i] = indexSize == 2 ? r.U16() : r.I32();

		if ( r.I32() != 12 ) throw new InvalidDataException( $"{pkg.Path}: invalid position stride" );
		mesh.VertexCount = r.I32();
		if ( r.I32() != 12 || SkeletonReader.Count( r, 12 ) != mesh.VertexCount )
			throw new InvalidDataException( $"{pkg.Path}: invalid position buffer" );
		mesh.Positions = new float[mesh.VertexCount * 3];
		for ( var i = 0; i < mesh.Positions.Length; i++ ) mesh.Positions[i] = r.F32();
		if ( !TryVertexBuffer( r, mesh.VertexCount, mesh, separateUVElements: true ) ) throw new InvalidDataException( $"{pkg.Path}: invalid tangent or UV buffer" );

		var weights = ReadSkinWeights( r, mesh, sections );
		return new( mesh, skeleton, SkeletonReader.SkeletonPath( pkg, mesh.Properties ), weights );
	}

	readonly record struct RenderSection( int FirstVertex, int VertexCount, ushort[] BoneMap );

	static RenderSection[] ReadRenderSections( ByteReader r, MeshData mesh, int boneCount )
	{
		var sections = new RenderSection[SkeletonReader.Count( r, 45 )];
		foreach ( ref var section in sections.AsSpan() )
		{
			var strip = r.U16();
			var material = r.U16();
			var firstIndex = r.I32();
			var triangles = r.I32();
			r.Skip( 4 + 1 + 4 ); // Recompute tangent, vertex color mask, cast shadow.
			var firstVertex = r.I32();
			r.Skip( SkeletonReader.Count( r, 64 ) * 64 ); // FMeshToMeshVertData
			var map = new ushort[SkeletonReader.Count( r, 2 )];
			for ( var i = 0; i < map.Length; i++ )
			{
				map[i] = r.U16();
				if ( map[i] >= boneCount ) throw new InvalidDataException( "Render section bone map exceeds reference skeleton" );
			}
			section = new( firstVertex, r.I32(), map );
			r.Skip( 4 + 2 + 20 ); // Max influences, cloth asset index, FClothingSectionData.
			if ( (strip & 0x100) == 0 )
			{
				r.Skip( SkeletonReader.Count( r, 4 ) * 4 ); // Duplicated vertex indices.
				r.Skip( SkeletonReader.Count( r, 8 ) * 8 ); // Per-vertex duplicate ranges.
			}
			var disabled = r.Bool32();
			mesh.Sections.Add( new() { MaterialIndex = material, FirstIndex = firstIndex, NumTriangles = disabled ? 0 : triangles } );
		}
		return sections;
	}

	static SkinnedMeshData.Influence[][] ReadSkinWeights( ByteReader r, MeshData mesh, RenderSection[] sections )
	{
		r.Skip( 2 ); // FSkinWeightDataVertexBuffer strip flags.
		var variable = r.Bool32();
		var maxInfluences = r.I32();
		var totalInfluences = r.I32();
		var vertexCount = r.I32();
		var indexSize = r.Bool32() ? 2 : 1;
		if ( vertexCount != mesh.VertexCount || maxInfluences is < 1 or > 12 || totalInfluences < 0 || r.I32() != 1 )
			throw new InvalidDataException( "Invalid skin weight buffer header" );
		var byteCount = SkeletonReader.Count( r, 1 );
		if ( byteCount != (long)totalInfluences * (indexSize + 1) || (!variable && totalInfluences != (long)vertexCount * maxInfluences) )
			throw new InvalidDataException( "Invalid skin weight buffer size" );
		var dataStart = r.Position;
		r.Skip( byteCount );
		r.Skip( 2 ); // FSkinWeightLookupVertexBuffer strip flags.
		var lookupVertices = r.I32();
		if ( r.I32() != 4 ) throw new InvalidDataException( "Invalid skin weight lookup stride" );
		var lookupCount = SkeletonReader.Count( r, 4 );
		if ( lookupCount != lookupVertices || (variable && lookupCount != vertexCount) )
			throw new InvalidDataException( "Invalid skin weight lookup count" );
		var lookupStart = r.Position;

		var weights = new SkinnedMeshData.Influence[vertexCount][];
		for ( var s = 0; s < sections.Length; s++ )
		{
			var (first, count, map) = sections[s];
			var geometry = mesh.Sections[s];
			if ( first < 0 || count < 0 || (long)first + count > vertexCount || geometry.FirstIndex < 0 || geometry.NumTriangles < 0 ||
				geometry.FirstIndex + (long)geometry.NumTriangles * 3 > mesh.Indices.Length )
				throw new InvalidDataException( "Invalid render section range" );
			for ( var i = geometry.FirstIndex; i < geometry.FirstIndex + geometry.NumTriangles * 3; i++ )
				if ( (uint)(mesh.Indices[i] - first) >= count ) throw new InvalidDataException( "Triangle references a vertex outside its section" );

			for ( var vertex = first; vertex < first + count; vertex++ )
			{
				if ( weights[vertex] is not null ) throw new InvalidDataException( "Overlapping section vertex ranges" );
				var offset = vertex * maxInfluences * (indexSize + 1);
				var influences = maxInfluences;
				if ( variable )
				{
					var entry = BitConverter.ToUInt32( r.Data, lookupStart + vertex * 4 );
					offset = (int)(entry >> 8);
					influences = (byte)entry;
				}
				if ( influences > maxInfluences || offset + (long)influences * (indexSize + 1) > byteCount )
					throw new InvalidDataException( "Skin weight lookup exceeds its data buffer" );

				var start = dataStart + offset;
				var weightStart = start + influences * indexSize;
				var sum = 0;
				var used = 0;
				for ( var i = 0; i < influences; i++ )
				{
					var weight = r.Data[weightStart + i];
					if ( weight == 0 ) continue;
					sum += weight;
					used++;
				}
				if ( sum == 0 ) throw new InvalidDataException( "Vertex has no skin weights" );
				var vertexWeights = new SkinnedMeshData.Influence[used];
				for ( int i = 0, j = 0; i < influences; i++ )
				{
					var weight = r.Data[weightStart + i];
					if ( weight == 0 ) continue;
					var local = indexSize == 2 ? BitConverter.ToUInt16( r.Data, start + i * 2 ) : r.Data[start + i];
					if ( local >= map.Length ) throw new InvalidDataException( "Skin weight index exceeds section bone map" );
					vertexWeights[j++] = new( map[local], weight / (float)sum );
				}
				weights[vertex] = vertexWeights;
			}
		}
		foreach ( var vertex in weights )
			if ( vertex is null ) throw new InvalidDataException( "Vertex is missing a render section" );
		return weights;
	}

}

public sealed record SkinnedMeshData(
	MeshData Geometry,
	ReferenceSkeleton Skeleton,
	string SkeletonPath,
	SkinnedMeshData.Influence[][] Weights )
{
	public readonly record struct Influence( int BoneIndex, float Weight );
}
