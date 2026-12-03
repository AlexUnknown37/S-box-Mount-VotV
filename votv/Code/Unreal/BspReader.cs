using System;
using System.Collections.Generic;
using System.IO;

namespace Votv.Unreal;

/// <summary>Triangulated faces of a level's BSP (UModel), grouped by material, in Unreal world space (cm).</summary>
public sealed class BspData
{
	public sealed class Section
	{
		/// <summary>Package path of the surface material, or null for the engine default.</summary>
		public string Material;
		public List<float> Positions = new(); // xyz per vertex
		public List<float> Normals = new();
		public List<float> UVs = new();
		public List<float> Tangents = new(); // xyz, the texture U direction
		public List<int> Indices = new();
	}

	public List<Section> Sections = new();
	/// <summary>Faces flagged invisible or non-solid still block in Unreal unless PF_NotSolid; kept for collision.</summary>
	public List<float> CollisionPositions = new();
	public List<int> CollisionIndices = new();
}

/// <summary>
/// Reads UModel (UE4.27 Model.cpp Serialize): Bounds, bulk Vectors/Points/Nodes, Surfs, bulk Verts, then data we skip.
/// Each BSP node is a convex polygon (NumVertices verts from iVertPool) on its surface; UVs follow
/// FModelVertexBuffer: ((P - Base) · TextureU) / UModel::GlobalBSPTexelScale (100). Polygons wind opposite to static mesh triangles, so fans are reversed.
/// </summary>
public static class BspReader
{
	/// <summary>UModel::GlobalBSPTexelScale: world units per texture repeat at a texture scale of 1.</summary>
	const float TexelScale = 100f;
	const uint PF_Invisible = 0x00000001, PF_NotSolid = 0x00000008, PF_Portal = 0x04000000;

	public static BspData Read( UnrealPackage pkg, UnrealPackage.Export model )
	{
		var r = pkg.ExportReader( model );
		PropertyReader.ReadTagged( pkg, r );
		PropertyReader.SkipObjectGuid( r );
		r.Skip( 2 ); // FStripDataFlags
		r.Skip( 28 ); // FBoxSphereBounds

		var vectors = Bulk( r, 12, b => (b.F32(), b.F32(), b.F32()) );
		var points = Bulk( r, 12, b => (b.F32(), b.F32(), b.F32()) );
		var nodes = Bulk( r, 64, b =>
		{
			b.Skip( 16 ); // Plane
			var vertPool = b.I32();
			var surf = b.I32();
			b.Skip( 4 + 2 + 2 + 4 + 12 + 4 + 2 ); // iVertexIndex, component indices, iBack/iFront/iPlane, iCollisionBound, iZone
			var count = b.U8();
			b.Skip( 1 + 8 ); // NodeFlags, iLeaf
			return (VertPool: vertPool, Surf: surf, Count: count);
		} );

		var surfCount = r.I32();
		if ( surfCount < 0 || surfCount > (r.Length - r.Position) / 56 ) throw new InvalidDataException( $"bad surf count {surfCount}" );
		var surfs = new (int Material, uint Flags, int Base, int Normal, int U, int V)[surfCount];
		for ( var i = 0; i < surfCount; i++ )
		{
			surfs[i] = (r.I32(), r.U32(), r.I32(), r.I32(), r.I32(), r.I32());
			r.Skip( 4 + 4 + 16 + 4 + 4 ); // iBrushPoly, Actor, Plane, LightMapScale, iLightmassIndex
		}
		var verts = Bulk( r, 24, b => { var p = b.I32(); b.Skip( 20 ); return p; } );

		var data = new BspData();
		var sections = new Dictionary<int, BspData.Section>();
		foreach ( var node in nodes )
		{
			if ( node.Count < 3 || node.Surf < 0 || node.Surf >= surfs.Length || node.VertPool < 0 || node.VertPool + node.Count > verts.Length ) continue;
			var s = surfs[node.Surf];
			if ( (s.Flags & PF_Portal) != 0 ) continue;

			if ( (s.Flags & PF_NotSolid) == 0 )
			{
				var first = data.CollisionPositions.Count / 3;
				for ( var k = 0; k < node.Count; k++ )
				{
					var p = points[verts[node.VertPool + k]];
					data.CollisionPositions.Add( p.Item1 ); data.CollisionPositions.Add( p.Item2 ); data.CollisionPositions.Add( p.Item3 );
				}
				for ( var k = 2; k < node.Count; k++ ) { data.CollisionIndices.Add( first ); data.CollisionIndices.Add( first + k ); data.CollisionIndices.Add( first + k - 1 ); }
			}
			if ( (s.Flags & PF_Invisible) != 0 ) continue;

			if ( !sections.TryGetValue( s.Material, out var section ) )
			{
				sections[s.Material] = section = new BspData.Section { Material = s.Material < 0 ? pkg.ImportPackagePath( s.Material ) : null };
				data.Sections.Add( section );
			}
			var n = s.Normal >= 0 && s.Normal < vectors.Length ? vectors[s.Normal] : (0f, 0f, 1f);
			var b0 = s.Base >= 0 && s.Base < points.Length ? points[s.Base] : (0f, 0f, 0f);
			var tu = s.U >= 0 && s.U < vectors.Length ? vectors[s.U] : (0f, 0f, 0f);
			var tv = s.V >= 0 && s.V < vectors.Length ? vectors[s.V] : (0f, 0f, 0f);
			var start = section.Positions.Count / 3;
			for ( var k = 0; k < node.Count; k++ )
			{
				var p = points[verts[node.VertPool + k]];
				section.Positions.Add( p.Item1 ); section.Positions.Add( p.Item2 ); section.Positions.Add( p.Item3 );
				section.Normals.Add( n.Item1 ); section.Normals.Add( n.Item2 ); section.Normals.Add( n.Item3 );
				float dx = p.Item1 - b0.Item1, dy = p.Item2 - b0.Item2, dz = p.Item3 - b0.Item3;
				section.UVs.Add( (dx * tu.Item1 + dy * tu.Item2 + dz * tu.Item3) / TexelScale );
				section.UVs.Add( (dx * tv.Item1 + dy * tv.Item2 + dz * tv.Item3) / TexelScale );
				var tl = MathF.Max( MathF.Sqrt( tu.Item1 * tu.Item1 + tu.Item2 * tu.Item2 + tu.Item3 * tu.Item3 ), 1e-8f );
				section.Tangents.Add( tu.Item1 / tl ); section.Tangents.Add( tu.Item2 / tl ); section.Tangents.Add( tu.Item3 / tl );
			}
			for ( var k = 2; k < node.Count; k++ ) { section.Indices.Add( start ); section.Indices.Add( start + k ); section.Indices.Add( start + k - 1 ); }
		}
		return data;
	}

	/// <summary>TArray::BulkSerialize: element size, count, then the raw elements.</summary>
	static T[] Bulk<T>( ByteReader r, int elementSize, Func<ByteReader, T> read )
	{
		var size = r.I32();
		var count = r.I32();
		if ( size != elementSize && count > 0 ) throw new InvalidDataException( $"bulk element size {size}, expected {elementSize}" );
		if ( count < 0 || (long)count * elementSize > r.Length - r.Position ) throw new InvalidDataException( $"bad bulk count {count}" );
		var items = new T[count];
		for ( var i = 0; i < count; i++ ) items[i] = read( r );
		return items;
	}
}
