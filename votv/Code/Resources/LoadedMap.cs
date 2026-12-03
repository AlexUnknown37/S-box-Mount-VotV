using System;
using Votv.Unreal;

namespace Votv;

/// <summary>A parsed map kept by the mount, so the scene and its landscape child resources read the .umap once.</summary>
sealed class LoadedMap
{
	public UnrealPackage Package { get; init; }
	public WorldData World { get; init; }
	public List<string> Warnings { get; init; }

	readonly Dictionary<int, TextureData> _heightmaps = new();
	readonly Dictionary<string, Dictionary<string, string>> _landscapeTextures = new( StringComparer.OrdinalIgnoreCase );
	readonly object _lock = new();

	public LandscapeGrid Landscape( WorldData.Landscape component )
	{
		lock ( _lock ) return LandscapeReader.Read( Package, component, _heightmaps );
	}

	/// <summary>Painted layer weights (0-255) per vertex, by layer info name ("grass_LayerInfo", ...), holes excluded.</summary>
	public Dictionary<string, byte[]> LayerWeights( WorldData.Landscape component )
	{
		lock ( _lock ) return LandscapeReader.ReadWeights( Package, component );
	}

	/// <summary>One LandscapeGrassType variety: its mesh (object path), instances per m² at full weight, uniform scale range, and UE EndCullDistance (cm).</summary>
	public sealed record GrassVariety( string Type, string Mesh, float PerSquareMeter, float ScaleMin, float ScaleMax, float Jitter, float EndCullDistance = 5000f );

	Dictionary<(int X, int Y), UnrealPackage.Export> _componentExports;

	/// <summary>
	/// The grass density (0-255 per vertex) of each grass type, as the cook baked it into the component
	/// (FLandscapeComponentGrassData after the object GUID: uint16 heights, then a map of type to bytes). These are the
	/// landscape material's LandscapeGrassOutput values, so they already leave out holes, the base and painted paths.
	/// Null when the component has none or the layout isn't the one we know.
	/// </summary>
	public Dictionary<string, byte[]> GrassWeights( WorldData.Landscape component )
	{
		lock ( _lock )
		{
			_componentExports ??= Package.Exports.Where( e => e.ClassName == "LandscapeComponent" ).Select( e =>
			{
				var props = PropertyReader.ReadTagged( Package, Package.ExportReader( e ) );
				return (Key: (props.Get( "SectionBaseX", 0 ), props.Get( "SectionBaseY", 0 )), Export: e);
			} ).GroupBy( x => x.Key ).ToDictionary( g => g.Key, g => g.First().Export );
			if ( !_componentExports.TryGetValue( (component.SectionBaseX, component.SectionBaseY), out var export ) ) return null;

			var r = Package.ExportReader( export );
			PropertyReader.ReadTagged( Package, r );
			PropertyReader.SkipObjectGuid( r );
			var size = component.ComponentSizeQuads + 1;
			int elementSize = r.I32(), heights = r.I32();
			if ( heights != 0 && (elementSize != 2 || heights != size * size) ) return null;
			r.Skip( heights * 2 );
			var result = new Dictionary<string, byte[]>( StringComparer.OrdinalIgnoreCase );
			for ( var count = r.I32(); count > 0; count-- )
			{
				var type = Package.ObjectName( r.I32() );
				var n = r.I32();
				if ( type is null || n != size * size ) return null;
				result[type] = r.Bytes( n );
			}
			return result;
		}
	}

	/// <summary>The varieties of every LandscapeGrassType the map references (pak "foliage/landscapeGrass/grass_*").</summary>
	public List<GrassVariety> GrassVarieties( VotvMount host )
	{
		var result = new List<GrassVariety>();
		foreach ( var import in Package.Imports.Where( i => i.ClassName == "LandscapeGrassType" ).Select( i => i.ObjectName ).Distinct() )
		{
			var path = host.Pak.Files.Keys.FirstOrDefault( k => k.EndsWith( $"/{import}.uasset", StringComparison.OrdinalIgnoreCase ) );
			if ( path is null ) continue;
			try
			{
				var pkg = host.Open( path[..^".uasset".Length] );
				var props = PropertyReader.ReadTagged( pkg, pkg.ExportReader( pkg.FindExport( "LandscapeGrassType" ) ) );
				foreach ( var v in props.Array( "GrassVarieties" ).OfType<PropertyBag>() )
				{
					var mesh = pkg.ImportPackagePath( v.Get<ObjectRef>( "GrassMesh" ).Index );
					var scale = v.Struct( "ScaleX" );
					// UE: GrassDensity is instances per 10 m²; EndCullDistance is IntProperty in UE cm (e.g. 3125, 6250, 12500, 25000, 50000).
					var cullCm = v.TryGetValue( "EndCullDistance", out var ec ) ? (ec is int ei ? ei : ec is float ef ? ef : 5000f) : 5000f;
					if ( mesh is not null ) result.Add( new GrassVariety( import, mesh, v.Get( "GrassDensity", 0f ) / 10f,
						scale?.Get( "Min", 1f ) ?? 1f, scale?.Get( "Max", 1f ) ?? 1f, v.Get( "PlacementJitter", 1f ), cullCm > 0 ? cullCm : 5000f ) );
				}
			}
			catch ( Exception ex ) when ( ex is InvalidDataException or IOException or InvalidOperationException or ArgumentException )
			{
				Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"Couldn't read grass type {import}: {ex.Message}" );
			}
		}
		return result;
	}

	/// <summary>votv_terrain.shader texture name, the landscape material's parameter that fills it.</summary>
	static readonly (string Shader, string Parameter)[] GroundTextures =
	{
		("g_tGrass", "tex_grass"), ("g_tGravel", "tex_gravel"), ("g_tDirt", "tex_dirt"), ("g_tSand", "tex_sand"),
		("g_tRock", "tex_rock"), ("g_tForest", "tex_forestFloor"), ("g_tDryGrass", "tex_grassdry"),
		("g_tGrassHeight", "tex_grass_h"), ("g_tGravelHeight", "tex_gravel_h"), ("g_tDirtHeight", "tex_dirt_h"),
		("g_tSandHeight", "tex_sand_h"), ("g_tRockHeight", "tex_rock_h"),
	};

	public Material LandscapeMaterial( VotvMount host, WorldData.Landscape component, string name )
	{
		var fallback = Material.Load( "materials/default.vmat" );
		if ( component.Material is null ) return fallback;
		Dictionary<string, string> textures;
		Dictionary<string, byte[]> weights;
		lock ( _lock )
		{
			if ( !_landscapeTextures.TryGetValue( component.Material, out textures ) )
				_landscapeTextures[component.Material] = textures = LandscapeAlbedo.ReadTextures( host.Pak, component.Material, VotvMount.ToPakPath );
			if ( !textures.ContainsKey( "tex_grass" ) ) return fallback;
			weights = LandscapeReader.ReadWeights( Package, component );
		}

		Texture LoadTexture( string objectPath )
		{
			if ( objectPath is null || host.MountUrl( objectPath, ".vtex" ) is not { } url ) return null;
			var texture = Texture.Load( url );
			return texture is { IsValid: true, IsError: false } ? texture : null;
		}

		// Shipped compiled in the mount's Assets/shaders. Material.Create validates any extension against ".vmat".
		var matName = (name.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) ? name[..^5] : name) + ".vmat";
		var material = Material.Create( matName, "shaders/votv_terrain.shader" )
			?? throw new InvalidDataException( "Couldn't create the terrain material" );

		var size = component.ComponentSizeQuads + 1;
		material.Set( "g_tSplat", Texture.Create( size, size, ImageFormat.RGBA8888_LINEAR )
			.WithName( name + "_splat" ).WithData( LandscapeAlbedo.Splat( size, weights ) ).WithMips().Finish() );

		var grass = LoadTexture( textures["tex_grass"] ) ?? Texture.White;
		foreach ( var (slot, parameter) in GroundTextures )
		{
			var texture = LoadTexture( textures.GetValueOrDefault( parameter ) );
			// A layer without its own colour looks like grass; a missing height map keeps the shader's flat default
			if ( texture is not null ) material.Set( slot, texture );
			else if ( !slot.EndsWith( "Height" ) ) material.Set( slot, grass );
		}

		// Engine noise the original graph uses for grass patches and macro colour variation
		if ( LoadTexture( "/Engine/MapTemplates/TilingNoise05" ) is { } noise ) material.Set( "g_tPatchNoise", noise );
		if ( LoadTexture( "/Engine/EngineMaterials/T_Default_MacroVariation" ) is { } macro ) material.Set( "g_tMacro", macro );
		return material;
	}
}
