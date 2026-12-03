using System;
using System.Collections.Generic;
using System.Linq;

namespace Votv.Unreal;

/// <summary>
/// The landscape's base colour inputs, independent of the s&box renderer: which textures the material instance paints
/// with, and one component's painted weights packed as a splat map. votv_terrain.shader blends them.
/// </summary>
public static class LandscapeAlbedo
{
	/// <summary>The layers in the splat map's R, G, B and A channels. Grass, and any layer not listed, is the rest.</summary>
	static readonly string[] SplatLayers = { "gravel_LayerInfo", "dirt_LayerInfo", "sand_LayerInfo", "rock_LayerInfo" };

	/// <summary>
	/// Texture parameter name ("tex_grass", "tex_grass_h", ...) to Unreal object path: the instance's overrides, with
	/// missing slots filled from its parents.
	/// </summary>
	public static Dictionary<string, string> ReadTextures( UnrealPak pak, string materialPath, Func<string, string> toPakPath )
	{
		var textures = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var path = toPakPath( materialPath );
		for ( var depth = 0; depth < 8 && path is not null && pak.Exists( path + ".uasset" ); depth++ )
		{
			var pkg = new UnrealPackage( pak, path );
			var export = pkg.Exports.FirstOrDefault( e => e.ClassName is "MaterialInstanceConstant" or "Material" );
			if ( export is null ) break;
			var props = PropertyReader.ReadTagged( pkg, pkg.ExportReader( export ) );
			foreach ( var parameter in props.Array( "TextureParameterValues" ).OfType<PropertyBag>() )
				Add( parameter.Struct( "ParameterInfo" ), parameter.Get<ObjectRef>( "ParameterValue" ) );

			// The cooked parent stores its texture defaults in parallel name and value arrays.
			var cached = props.Struct( "CachedExpressionData" )?.Struct( "Parameters" );
			var infos = cached?.Struct( "RuntimeEntries[2]" )?.Array( "ParameterInfos" );
			var values = cached?.Array( "TextureValues" );
			if ( infos is not null )
				for ( var i = 0; i < Math.Min( infos.Count, values.Count ); i++ )
					if ( values[i] is ObjectRef reference ) Add( infos[i] as PropertyBag, reference );

			path = toPakPath( pkg.ImportPackagePath( props.Get<ObjectRef>( "Parent" ).Index ) );

			void Add( PropertyBag info, ObjectRef reference )
			{
				var name = info?.Get<string>( "Name" );
				var texture = pkg.ImportPackagePath( reference.Index );
				if ( name is not null && toPakPath( texture ) is { } file && pak.Exists( file + ".uasset" ) ) textures.TryAdd( name, texture );
			}
		}
		return textures;
	}

	/// <summary>An RGBA weight per landscape vertex, in the order of <see cref="SplatLayers"/>, as shares of the total paint.</summary>
	public static byte[] Splat( int size, Dictionary<string, byte[]> weights )
	{
		var splat = new byte[size * size * 4];
		var channels = SplatLayers.Select( layer => weights.GetValueOrDefault( layer ) ).ToArray();
		for ( var v = 0; v < size * size; v++ )
		{
			var total = 0;
			foreach ( var layer in weights.Values ) total += layer[v];
			if ( total == 0 ) continue; // unpainted is grass
			for ( var c = 0; c < channels.Length; c++ )
				if ( channels[c] is not null ) splat[v * 4 + c] = (byte)(channels[c][v] * 255 / total);
		}
		return splat;
	}
}
