using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Votv.Unreal;

/// <summary>A landscape component's height grid in its own local space (quads, 1 unit apart; heights in local units).</summary>
public sealed class LandscapeGrid
{
	public int Size; // vertices per side
	public float[] Heights;
	/// <summary>Per vertex: painted out with the visibility (hole) layer. Null when the component has no holes.</summary>
	public bool[] Holes;
}

public static class LandscapeReader
{
	const float ZScale = 1f / 128f; // LANDSCAPE_ZSCALE

	/// <summary>Unreal's landscape visibility layer, painted to cut holes (cave mouths).</summary>
	const string HoleLayer = "DataLayer";

	/// <summary>Heights of one component from its (possibly shared) heightmap texture: 16-bit height in R (high) and G (low).</summary>
	public static LandscapeGrid Read( UnrealPackage pkg, WorldData.Landscape component, Dictionary<int, TextureData> textureCache )
	{
		var size = component.ComponentSizeQuads + 1;
		var heightmap = Pixels( pkg, component.HeightmapIndex, textureCache, out var hw, out var hh );
		var heights = new float[size * size];
		Sample( component, component.ScaleBias, hw, hh, size, ( v, i ) => heights[v] = (((heightmap[i] << 8) | heightmap[i + 1]) - 32768) * ZScale );

		bool[] holes = null;
		var hole = component.Layers.FirstOrDefault( l => l.Layer == HoleLayer );
		if ( hole.Layer is not null && (uint)hole.Texture < component.Weightmaps.Count && (uint)hole.Channel < 4
			&& component.WeightmapScaleBias is { Length: >= 4 } )
		{
			var weights = Pixels( pkg, component.Weightmaps[hole.Texture], textureCache, out var ww, out var wh );
			holes = new bool[size * size];
			Sample( component, component.WeightmapScaleBias, ww, wh, size, ( v, i ) => holes[v] = weights[i + hole.Channel] > 127, weightmap: true );
		}

		return new LandscapeGrid { Size = size, Heights = heights, Holes = holes };
	}

	/// <summary>Painted weights in logical vertex order, with duplicate subsection seam texels removed.</summary>
	public static Dictionary<string, byte[]> ReadWeights( UnrealPackage pkg, WorldData.Landscape component )
	{
		var result = new Dictionary<string, byte[]>( StringComparer.OrdinalIgnoreCase );
		if ( component.WeightmapScaleBias is not { Length: >= 4 } ) return result;

		var size = component.ComponentSizeQuads + 1;
		var layers = component.Layers.Where( l => l.Layer != HoleLayer && (uint)l.Texture < component.Weightmaps.Count && (uint)l.Channel < 4 );
		foreach ( var group in layers.GroupBy( l => component.Weightmaps[l.Texture] ) )
		{
			if ( group.Key <= 0 || group.Key > pkg.Exports.Count ) continue;
			var tex = TextureReader.Read( pkg, pkg.Exports[group.Key - 1] );
			var mip = tex.Mips[0];
			var rgba = Decode( tex, mip );
			foreach ( var layer in group )
			{
				var weights = new byte[size * size];
				Sample( component, component.WeightmapScaleBias, mip.Width, mip.Height, size, ( v, i ) => weights[v] = rgba[i + layer.Channel], weightmap: true );
				result[layer.Layer] = weights;
			}
		}
		return result;
	}

	static byte[] Pixels( UnrealPackage pkg, int exportIndex, Dictionary<int, TextureData> cache, out int width, out int height )
	{
		if ( !cache.TryGetValue( exportIndex, out var tex ) )
			cache[exportIndex] = tex = TextureReader.Read( pkg, pkg.Exports[exportIndex - 1] );
		var mip = tex.Mips[0];
		width = mip.Width; height = mip.Height;
		return Decode( tex, mip );
	}

	static byte[] Decode( TextureData tex, TextureData.Mip mip )
	{
		return PixelDecoder.ToRgba( tex.Format, mip.Data, mip.Width, mip.Height )
			?? throw new InvalidDataException( $"landscape texture format {tex.Format}" );
	}

	/// <summary>
	/// Calls <paramref name="sample"/>(vertex, rgba byte offset) for each vertex. Each subsection stores its own
	/// (sub + 1) texels, so vertices on a subsection seam appear twice in the texture.
	/// </summary>
	static void Sample( WorldData.Landscape c, float[] scaleBias, int width, int height, int size, Action<int, int> sample, bool weightmap = false )
	{
		// Weightmap bias points at a texel center. Heightmap bias points at its edge.
		int Offset( float bias, int dimension ) => (int)(weightmap ? MathF.Floor( bias * dimension ) : MathF.Round( bias * dimension ));
		var offsetX = Offset( scaleBias[2], width );
		var offsetY = Offset( scaleBias[3], height );
		var sub = Math.Max( 1, c.SubsectionSizeQuads );
		int Texel( int v ) { var s = Math.Min( v / sub, Math.Max( 0, c.NumSubsections - 1 ) ); return s * (sub + 1) + (v - s * sub); }

		for ( var y = 0; y < size; y++ )
			for ( var x = 0; x < size; x++ )
			{
				var px = Math.Clamp( offsetX + Texel( x ), 0, width - 1 );
				var py = Math.Clamp( offsetY + Texel( y ), 0, height - 1 );
				sample( y * size + x, (py * width + px) * 4 );
			}
	}
}
