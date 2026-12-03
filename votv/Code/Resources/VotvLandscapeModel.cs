using System;
using Votv.Unreal;

namespace Votv;

/// <summary>One landscape component of a map as a model with collision, in world space.</summary>
class VotvLandscapeModel( string mapPakPath, int index ) : ResourceLoader<VotvMount>
{
	/// <summary>Landscape vertices taken every N quads; 2 keeps a 4 km map at a 4 m grid.</summary>
	internal const int Step = 2;

	/// <summary>Quads next to a hole are cut on a grid this fine, so the cut follows Unreal's per-pixel clip.</summary>
	const int HoleSubdivisions = 3;

	protected override object Load()
	{
		var map = Host.LoadWorld( mapPakPath );
		if ( index < 0 || index >= map.World.LandscapeComponents.Count ) return null;
		var component = map.World.LandscapeComponents[index];
		var grid = map.Landscape( component );
		Material material;
		try
		{
			material = map.LandscapeMaterial( Host, component, Path );
		}
		catch ( Exception ex ) when ( ex is InvalidDataException or IOException )
		{
			Log.Warning( ex, $"Couldn't read the landscape layers for {Path}" );
			material = Material.Load( "materials/default.vmat" );
		}
		return Build( Path, grid, component.Transform, material );
	}

	/// <param name="name">The resource path; scenes serialize models by it, so it must be this loader's.</param>
	static Model Build( string name, LandscapeGrid grid, UMatrix t, Material material )
	{
		// Full resolution where holes are cut, so cave mouths keep their shape
		var step = grid.Holes is null ? Step : 1;
		var n = (grid.Size - 1) / step + 1;
		var positions = new Vector3[n * n];
		var vertices = new Vertex[n * n];
		// The splat map has a texel per full-resolution vertex, centred on it, whatever the mesh step is.
		var inset = 0.5f / grid.Size;
		var uvStep = (1f - 2f * inset) * step / (grid.Size - 1);
		for ( var y = 0; y < n; y++ )
			for ( var x = 0; x < n; x++ )
			{
				int gx = Math.Min( x * step, grid.Size - 1 ), gy = Math.Min( y * step, grid.Size - 1 );
				float h = grid.Heights[gy * grid.Size + gx];
				positions[y * n + x] = UnrealSpace.Point( new[]
				{
					gx * t.M00 + gy * t.M10 + h * t.M20 + t.TX,
					gx * t.M01 + gy * t.M11 + h * t.M21 + t.TY,
					gx * t.M02 + gy * t.M12 + h * t.M22 + t.TZ,
				} );
			}

		for ( var y = 0; y < n; y++ )
			for ( var x = 0; x < n; x++ )
			{
				var i = y * n + x;
				var dx = positions[y * n + Math.Min( n - 1, x + 1 )] - positions[y * n + Math.Max( 0, x - 1 )];
				var dy = positions[Math.Min( n - 1, y + 1 ) * n + x] - positions[Math.Max( 0, y - 1 ) * n + x];
				var normal = Vector3.Cross( dy, dx ).Normal;
				if ( normal.z < 0 ) normal = -normal;
				vertices[i] = new Vertex
				{
					Position = positions[i],
					Normal = normal,
					Tangent = new Vector4( dx.Normal, 1 ),
					TexCoord0 = new Vector4( inset + x * uvStep, inset + y * uvStep, 0, 0 ),
					Color = Color32.White,
				};
			}

		var indices = new List<int>( (n - 1) * (n - 1) * 6 );
		var allVertices = vertices.ToList();
		var allPositions = positions.ToList();
		for ( var y = 0; y < n - 1; y++ )
			for ( var x = 0; x < n - 1; x++ )
			{
				int a = y * n + x, b = a + 1, c = a + n, d = c + 1;
				if ( grid.Holes is not null )
				{
					// step is 1 here: quad corners are full-resolution vertices
					bool Hole( int v ) => grid.Holes[v];
					var h = (Hole( a ) ? 1 : 0) + (Hole( b ) ? 1 : 0) + (Hole( c ) ? 1 : 0) + (Hole( d ) ? 1 : 0);
					if ( h == 4 ) continue;
					if ( h > 0 )
					{
						CutQuad( a, b, c, d, Hole( a ), Hole( b ), Hole( c ), Hole( d ), allVertices, allPositions, indices );
						continue;
					}
				}
				// Counter-clockwise seen from above, in s&box space (Y mirrored)
				indices.AddRange( new[] { a, c, b, b, c, d } );
			}

		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( allVertices.Count, allVertices );
		mesh.CreateIndexBuffer( indices.Count, indices );
		mesh.Bounds = BBox.FromPoints( allPositions );

		return Model.Builder.WithName( name ).AddMesh( mesh ).AddCollisionMesh( allPositions, indices ).Create();
	}

	/// <summary>
	/// A quad with some hole corners, as Unreal draws it: its material samples the visibility weight bilinearly and clips
	/// where it passes 2/3 (LandscapeVisibilityMask into the 1/3 opacity-mask clip). Cutting whole quads instead opened
	/// 4-6 m gaps beside the alpha bunker's stairwell hut, where the void showed through.
	/// </summary>
	static void CutQuad( int a, int b, int c, int d, bool ha, bool hb, bool hc, bool hd, List<Vertex> vertices, List<Vector3> positions, List<int> indices )
	{
		const int k = HoleSubdivisions;
		var corners = new[] { vertices[a], vertices[b], vertices[c], vertices[d] };
		var ids = new int[(k + 1) * (k + 1)];
		for ( var j = 0; j <= k; j++ )
			for ( var i = 0; i <= k; i++ )
			{
				var at = j * (k + 1) + i;
				if ( (i == 0 || i == k) && (j == 0 || j == k) ) { ids[at] = i == 0 ? (j == 0 ? a : c) : (j == 0 ? b : d); continue; }
				float u = (float)i / k, v = (float)j / k;
				float wa = (1 - u) * (1 - v), wb = u * (1 - v), wc = (1 - u) * v, wd = u * v;
				var vertex = corners[0];
				vertex.Position = corners[0].Position * wa + corners[1].Position * wb + corners[2].Position * wc + corners[3].Position * wd;
				vertex.Normal = (corners[0].Normal * wa + corners[1].Normal * wb + corners[2].Normal * wc + corners[3].Normal * wd).Normal;
				vertex.TexCoord0 = corners[0].TexCoord0 * wa + corners[1].TexCoord0 * wb + corners[2].TexCoord0 * wc + corners[3].TexCoord0 * wd;
				ids[at] = vertices.Count;
				vertices.Add( vertex );
				positions.Add( vertex.Position );
			}

		for ( var j = 0; j < k; j++ )
			for ( var i = 0; i < k; i++ )
			{
				float u = (i + 0.5f) / k, v = (j + 0.5f) / k;
				var weight = (ha ? (1 - u) * (1 - v) : 0) + (hb ? u * (1 - v) : 0) + (hc ? (1 - u) * v : 0) + (hd ? u * v : 0);
				if ( weight > 2f / 3f ) continue;
				int sa = ids[j * (k + 1) + i], sb = ids[j * (k + 1) + i + 1], sc = ids[(j + 1) * (k + 1) + i], sd = ids[(j + 1) * (k + 1) + i + 1];
				indices.AddRange( new[] { sa, sc, sb, sb, sc, sd } );
			}
	}
}

