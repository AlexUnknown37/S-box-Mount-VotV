using System;
using Votv.Unreal;

namespace Votv;

/// <summary>
/// Approximates a UMaterial / UMaterialInstanceConstant with s&box's complex shader: base colour texture,
/// colour tint, emission, blend mode, opacity and two-sidedness. Unreal material graphs aren't evaluated.
/// </summary>
class VotvMaterial( string pakPath ) : ResourceLoader<VotvMount>
{
	public string PakPath { get; } = pakPath;

	protected override object Load()
	{
		// Copy a stock complex material so tint, roughness and the rest keep sane defaults (Material.Create zeroes them)
		var info = MaterialInfo.Read( Host, PakPath );
		// Custom compiled VotV water shader: hardware alpha-blended Beer-Lambert depth absorption, lit volume scatter,
		// and VotV's scrolling normal maps (no FrameBufferCopyTexture, so zero magenta in indoor/basement pools).
		if ( info.IsWater )
		{
			var water = Material.Create( Path, "shaders/votv_water.shader" );
			if ( water is { IsError: false } )
			{
				Texture LoadWaterTex( string objPath )
				{
					if ( Host.MountUrl( objPath, ".vtex" ) is not { } url ) return null;
					var t = Texture.Load( url );
					return t is { IsValid: true, IsError: false } ? t : null;
				}
				var isRiver = PakPath.Contains( "river", StringComparison.OrdinalIgnoreCase );
				var isDirty = PakPath.Contains( "dirty", StringComparison.OrdinalIgnoreCase )
					|| PakPath.Contains( "sludge", StringComparison.OrdinalIgnoreCase )
					|| PakPath.Contains( "dark", StringComparison.OrdinalIgnoreCase )
					|| PakPath.Contains( "black", StringComparison.OrdinalIgnoreCase );
				var isBlood = PakPath.Contains( "blood", StringComparison.OrdinalIgnoreCase );

				var n1 = LoadWaterTex( isRiver ? "/Game/textures/water/waterNorm1" : "/Game/textures/water/waterNorm" )
					?? LoadWaterTex( "/Game/textures/water/waterNorm1" );
				var n2 = LoadWaterTex( "/Game/textures/water/waterNorm1_2x" ) ?? n1;
				if ( n1 is not null ) water.Set( "g_tWaterNormal1", n1 );
				if ( n2 is not null ) water.Set( "g_tWaterNormal2", n2 );

				if ( isBlood )
				{
					water.Set( "g_vDeepColor", new Vector3( 0.14f, 0.01f, 0.01f ) );
					water.Set( "g_vShallowColor", new Vector3( 0.35f, 0.04f, 0.04f ) );
					water.Set( "g_flClarity", 0.022f );
				}
				else if ( isDirty )
				{
					// Murky standing shower / basement / sludge water: dark olive-brown, gentle ripples
					water.Set( "g_vDeepColor", new Vector3( 0.03f, 0.035f, 0.02f ) );
					water.Set( "g_vShallowColor", new Vector3( 0.09f, 0.085f, 0.055f ) );
					water.Set( "g_flClarity", 0.028f );
					water.Set( "g_flFlowSpeed", 0.015f );
					water.Set( "g_flNormalStrength", 0.18f );
					water.Set( "g_flReflectivity", 0.42f );
				}
				else if ( isRiver )
				{
					// Clear VotV mountain river: riverbed pebbles clearly visible through flowing ripples
					water.Set( "g_vDeepColor", new Vector3( 0.03f, 0.11f, 0.12f ) );
					water.Set( "g_vShallowColor", new Vector3( 0.22f, 0.34f, 0.33f ) );
					water.Set( "g_flClarity", 0.0055f );
					water.Set( "g_flFlowSpeed", 0.12f );
					water.Set( "g_flNormalStrength", 0.30f );
					water.Set( "g_flRefraction", 0.015f );
					water.Set( "g_flReflectivity", 0.45f );
				}
				else
				{
					// Forest lake/pool: clear shallows fading gently into deep dark teal
					water.Set( "g_vDeepColor", new Vector3( 0.02f, 0.08f, 0.09f ) );
					water.Set( "g_vShallowColor", new Vector3( 0.16f, 0.28f, 0.27f ) );
					water.Set( "g_flClarity", 0.007f );
					water.Set( "g_flFlowSpeed", 0.04f );
					water.Set( "g_flNormalStrength", 0.26f );
					water.Set( "g_flRefraction", 0.014f );
					water.Set( "g_flReflectivity", 0.50f );
				}
				return water;
			}
		}
		// World-aligned mat_triplanar (bunker walls, floors, rock, dirt): the stretched UV fallback tiles them per mesh, so
		// texture them in world space with the instance's own `size` (Unreal units per tile), like the cave tunnels.
		if ( info.TriplanarSide is not null && info.SurfaceOpacity is null )
		{
			var tri = Material.Create( Path, "shaders/votv_triplanar.shader" );
			if ( tri is { IsError: false } && LoadTex( info.TriplanarSide ) is { } side )
			{
				tri.Set( "g_tColor", side );
				tri.Set( "g_tTop", LoadTex( info.TriplanarTop ) ?? side );
				tri.Set( "g_flTileScale", 1f / MathF.Max( (info.Size ?? 2048f) * UnrealSpace.Scale, 1f ) );
				if ( info.SurfaceTint is { } tt ) tri.Set( "g_vColorTint", new Vector4( tt[0], tt[1], tt[2], 1f ) );
				// votv_triplanar uses the factor as roughness directly (shader default 0.85)
				if ( info.SurfaceRoughness( false ) is float tr ) tri.Set( "g_flRoughnessScaleFactor", Math.Clamp( tr, 0f, 1f ) );
				return tri;
			}
		}

		// Unlit graphs (signs, screens, glows) only output emission: draw them self-illuminated from their own colour so
		// they don't go black in the dark. Masked ones stay on votv_surface below, which can't glow but doesn't flicker.
		var unlit = info.Unlit && info.BlendMode != "BLEND_Masked";
		var emissive = info.IsEmissive || unlit;

		// Two-sided and alpha-masked materials (papers, chainlink fences, bushes, pine needles) use our compiled
		// votv_surface.shader instead of runtime SetFeature(F_RENDER_BACKFACES / F_ALPHA_TEST) on default.vmat,
		// which desyncs Source 2's depth prepass and creates flickering sky-blue holes on camera movement.
		if ( !emissive && info.SurfaceOpacity is null && (info.TwoSided == true || info.BlendMode == "BLEND_Masked")
			&& info.Root is not ("invisible" or "mat_invisrender" or "mat_border" or "wireframematerial") )
		{
			var surface = Material.Create( Path, "shaders/votv_surface.shader" );
			if ( surface is { IsError: false } )
			{
				Texture LoadSurfaceTex( string path )
				{
					if ( path is null || Host.MountUrl( path, ".vtex" ) is not { } url ) return null;
					var tex = Texture.Load( url );
					return tex is { IsValid: true, IsError: false } ? tex : null;
				}
				var placeholder = info.IsPlaceholderScreen( PakPath );
				surface.Set( "g_tColor", placeholder ? Texture.White : (LoadSurfaceTex( info.BaseColor ) ?? Texture.White) );
				var st = placeholder ? new[] { 0.012f, 0.028f, 0.018f, 1f } : info.SurfaceTint;
				if ( st is not null )
					surface.Set( "g_vColorTint", new Vector4( st[0], st[1], st[2], 1f ) );
				surface.Set( "g_flAlphaTestReference", info.BlendMode == "BLEND_Masked" ? 0.333f : 0f );
				// votv_surface uses the factor as roughness directly (shader default 0.75)
				if ( info.SurfaceRoughness( placeholder ) is float sr ) surface.Set( "g_flRoughnessScaleFactor", Math.Clamp( sr, 0f, 1f ) );
				if ( info.Metalness is float sm ) surface.Set( "g_flMetalness", Math.Clamp( sm, 0f, 1f ) );
				return surface;
			}
		}

		// The template must already declare the mask binding before we assign a runtime texture.
		var material = Material.Load( emissive ? "materials/dev/primary_white_emissive.vmat" : "materials/default.vmat" ).CreateCopy( Path );

		// Runtime F_RENDER_BACKFACES desyncs the depth prepass on opaque copies (flickering holes). Translucent passes skip
		// the prepass, so only they keep back faces; two-sided opaque emissives (closed lamp meshes) draw front faces only.
		if ( info.TwoSided == true && info.SurfaceOpacity is not null ) material.SetFeature( "F_RENDER_BACKFACES", 1 );

		// Engine helpers, collision wireframes and the map border shader draw nothing without their graphs
		if ( info.Root is "invisible" or "mat_invisrender" or "mat_border" or "wireframematerial" )
		{
			material.SetFeature( "F_ALPHA_TEST", 1 );
			material.Set( "g_tColor", Texture.Transparent );
			return material;
		}

		Texture LoadTexture( string path ) => LoadTex( path );
		// VotV's Blueprint-driven CRT/TV/radar screens default to magenta placeholder textures (00000000texture, tex_compassscr)
		// until runtime render targets replace them; show dark CRT glass instead of magenta checkerboards.
		var isPlaceholderScreen = info.IsPlaceholderScreen( PakPath );
		material.Set( "g_tColor", isPlaceholderScreen ? Texture.White : (LoadTexture( info.BaseColor ) ?? Texture.White) );
		var tint = isPlaceholderScreen ? new[] { 0.012f, 0.028f, 0.018f, 1f } : info.SurfaceTint;
		if ( tint is not null )
		{
			material.Set( "g_vColorTint", ShaderTint( tint ) );
			material.Set( "g_flModelTintAmount", 1f );
		}

		if ( info.SurfaceRoughness( isPlaceholderScreen ) is float r ) material.Set( "g_flRoughnessScaleFactor", ComplexRoughnessExponent( r ) );
		if ( info.Metalness is float metalness ) material.Set( "g_flMetalness", Math.Clamp( metalness, 0f, 1f ) );

		if ( !isPlaceholderScreen && LoadNormal( info.Normal ) is { } normal ) material.Set( "g_tNormal", normal );

		if ( unlit && !info.IsEmissive )
		{
			material.SetFeature( "F_SELF_ILLUM", 1 );
			material.Set( "g_tSelfIllumMask", Texture.White );
			material.Set( "g_flSelfIllumAlbedoFactor", 1f ); // glow in the albedo's own colour
			material.Set( "g_flSelfIllumScale", 1f );
			material.Set( "g_flSelfIllumBrightness", 0f );
		}
		else if ( emissive )
		{
			material.SetFeature( "F_SELF_ILLUM", 1 );
			material.Set( "g_tSelfIllumMask", LoadTexture( info.EmissiveMask ) ?? Texture.White );
			// The complex shader saturates scale and multiplies it by 2^brightness.
			var strength = info.Strength ?? 1f;
			material.Set( "g_flSelfIllumScale", Math.Min( strength, 1f ) );
			material.Set( "g_flSelfIllumBrightness", Math.Clamp( MathF.Log2( strength ), 0f, 10f ) );
			if ( info.EmissionColor is { } emission )
				material.Set( "g_vSelfIllumTint", ShaderTint( emission ) );
		}

		if ( info.SurfaceOpacity is float opacity )
		{
			material.SetFeature( "F_TRANSLUCENT", 1 );
			material.Set( "g_flOpacityScale", opacity );
		}
		else if ( info.BlendMode == "BLEND_Masked" )
		{
			material.SetFeature( "F_ALPHA_TEST", 1 );
			material.Set( "g_flAlphaTestReference", 0.333f ); // Unreal's default opacity mask clip value
		}

		return material;
	}

	Texture LoadTex( string path )
	{
		if ( path is null || Host.MountUrl( path, ".vtex" ) is not { } url ) return null;
		var tex = Texture.Load( url );
		return tex is { IsValid: true, IsError: false } ? tex : null;
	}

	// Decoded tangent-space normal maps by pak path; misses cache as null. Cleared by VotvMount.Shutdown.
	internal static readonly Dictionary<string, Texture> NormalCache = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// A UE normal map decoded for complex.shader's g_tNormal, which reads RGB as XYZ. The shared .vtex can't be used:
	/// BC5 goes to the GPU as two channels (Z samples as 0, flipping the normal), so decode on the CPU, where
	/// PixelDecoder rebuilds Z, and flip green from Unreal's DirectX (Y-) to s&box's Y+ convention.
	/// shortcut: green flip assumes s&box's TransformNormal y-negation over Unreal's own tangents; verify on a lit wall if bumps look inverted.
	/// </summary>
	Texture LoadNormal( string objectPath )
	{
		if ( VotvMount.ToPakPath( objectPath ) is not { } pakPath ) return null;
		lock ( NormalCache )
			if ( NormalCache.TryGetValue( pakPath, out var cached ) ) return cached is { IsValid: true } ? cached : null;

		Texture result = null;
		try
		{
			var tex = TextureReader.Read( Host.Open( pakPath ) );
			// Largest mip up to 1024 keeps the CPU decode cheap; normals hold up well at that size.
			var mip = tex.Mips.FirstOrDefault( m => Math.Max( m.Width, m.Height ) <= 1024 && m.Data is { Length: > 0 } )
				?? tex.Mips.LastOrDefault( m => m.Data is { Length: > 0 } );
			if ( mip is not null && PixelDecoder.ToRgba( tex.Format, mip.Data, mip.Width, mip.Height ) is { } rgba )
			{
				for ( var i = 1; i < rgba.Length; i += 4 ) rgba[i] = (byte)(255 - rgba[i]);
				result = Texture.Create( mip.Width, mip.Height, ImageFormat.RGBA8888_LINEAR )
					.WithName( pakPath + "_normal" ).WithData( rgba ).WithMips().Finish();
			}
		}
		catch ( Exception )
		{
			// Virtual-textured or truncated normal: the material keeps the flat default.
		}
		lock ( NormalCache ) NormalCache[pakPath] = result;
		return result;
	}

	/// <summary>
	/// complex.shader computes roughness = pow( g_tNormal.b, g_flRoughnessScaleFactor ) (sbox standard_pixel_processing.slangh,
	/// legacy vr_shared_standard_ps_code.fxc:500), and default.vmat's packed roughness texel is its 0.5 default, so the
	/// exponent for a target roughness is -log2( target ): 1 -> 0, 0.18 -> 2.47, 0.05 -> 4.32.
	/// shortcut: assumes the stock 0.5 texel; a LoadNormal map puts its Z (~1) in .b so those stay fully rough, pack roughness into B if normal-mapped props matter.
	/// </summary>
	static float ComplexRoughnessExponent( float roughness ) => MathF.Max( 0f, -MathF.Log2( Math.Clamp( roughness, 0.01f, 1f ) ) );

	// Unreal stores linear RGB. The complex shader decodes its tint uniforms from sRGB (SrgbGammaToLinear( g_vColorTint ) in
	// sbox standard_vertex_processing.slangh); votv_surface/votv_triplanar multiply g_vColorTint raw, so they get linear.
	static Vector4 ShaderTint( float[] rgba )
	{
		static float Srgb( float x ) => x <= 0.0031308f ? 12.92f * x : 1.055f * MathF.Pow( x, 1f / 2.4f ) - 0.055f;
		return new Vector4( Srgb( rgba[0] ), Srgb( rgba[1] ), Srgb( rgba[2] ), 1 );
	}
}

/// <summary>What we can use from an Unreal material and its parents.</summary>
sealed class MaterialInfo
{
	public string BaseColor, EmissiveMask, Normal; // Unreal object paths
	public string TriplanarSide, TriplanarTop; // mat_triplanar's wall and floor textures, null for other graphs
	public string Root = ""; // lower-case name of the UMaterial at the top of the parent chain
	public float[] Tint, EmissionColor;
	public float? Strength, Roughness, Metalness, Opacity, Size;
	public bool? UseColor, UseEmissive;
	public bool HasExplicitEmission, HasEmissiveSlot;
	public bool FullyRough; // the root UMaterial's bFullyRough: UE forces roughness 1 (mat_object, mat_map, mat_triplanar, mat_foliage*)
	public string BlendMode;
	public bool? TwoSided, ShadingUnlit;
	public bool Unlit => ShadingUnlit == true;

	/// <summary>Target roughness for every path: explicit `roughness` scalar > glass (sharp reflections, no milky sheen) > dark CRT glass > the root's bFullyRough.</summary>
	public float? SurfaceRoughness( bool placeholderScreen ) => Roughness ?? (IsGlass ? 0.05f : placeholderScreen ? 0.18f : FullyRough ? 1f : null);

	public bool IsWater => Root is "mat_water2" or "mat_waterriver" or "mat_water";
	bool IsVoid => Root is "mat_void" or "mat_voidup" or "mat_space" or "mat_space2"; // black backdrops
	// These graphs lay dirt, masked by "tex", over a clean pane (color_glass at opacity_a). Without the graph only the
	// pane is drawn: the greyscale mask used as a colour map turns the window into a grey sheet.
	bool IsWindowPane => Root is "mat_window_cheap" or "mat_newwindow";
	public bool IsGlass => IsWindowPane || Root is "mat_glass" or "mat_glass_op" or "mat_glassdebris" or "mat_tentacleballglass";
	public bool IsPlaceholderScreen( string pakPath )
	{
		var texName = BaseColor is not null ? FileName( BaseColor ) : "";
		if ( texName is "00000000texture" or "tex_compassscr" ) return true;
		return IsPlaceholderName( pakPath );
	}

	/// <summary>CRT screen materials replaced by dark glass. Some have a UI-domain parent, so the mount must still list them.</summary>
	public static bool IsPlaceholderName( string pakPath )
	{
		var matName = FileName( pakPath );
		return matName is "mat_tvscreen" or "inst_scanlines_compass" or "mat_frequency" or "mat_polarity"
			|| matName.StartsWith( "inst_analogds_screen" );
	}

	/// <summary>
	/// mat_object-family instances glow only when their switch says so: many are copies of lamps (cottage walls, a
	/// nail, a hoe at strength 1000) that kept the mask and strength. A mask slot left black means no glow.
	/// </summary>
	public bool IsEmissive => (UseEmissive ?? (HasExplicitEmission && !Root.StartsWith( "mat_object" )))
		&& (Strength ?? 1f) > 0 && !(HasEmissiveSlot && EmissiveMask is null);

	/// <summary>Linear colour multiplier, including stand-ins for colours that only exist in the material graph.</summary>
	public float[] SurfaceTint
	{
		get
		{
			if ( IsVoid ) return new[] { 0f, 0f, 0f, 1f };
			// Water's colour is an absorption tint; at face value it reads as pale paint.
			if ( IsWater && Tint is { } water ) return new[] { water[0] * 0.3f, water[1] * 0.3f, water[2] * 0.3f, 1f };
			// A see-through film, not a surface: at face value the pale pane colour reads as haze.
			if ( IsWindowPane && Tint is { } pane ) return new[] { pane[0] * 0.3f, pane[1] * 0.3f, pane[2] * 0.3f, 1f };
			// Nothing to show (WorldGridMaterial and friends): mid grey rather than glaring white.
			return Tint ?? (BaseColor is null ? new[] { 0.18f, 0.18f, 0.18f, 1f } : null);
		}
	}

	/// <summary>Opacity scale for see-through surfaces, null for opaque and masked ones.</summary>
	public float? SurfaceOpacity
	{
		get
		{
			if ( IsWater ) return 0.75f;
			if ( IsVoid ) return null;
			if ( BlendMode is not ("BLEND_Translucent" or "BLEND_Additive" or "BLEND_Modulate") ) return null;
			if ( IsWindowPane ) return Math.Clamp( (Opacity ?? 0f) + 0.06f, 0f, 0.2f );
			if ( Root == "mat_glass_op" ) return Math.Clamp( Opacity ?? 0.15f, 0.1f, 0.3f );
			if ( Root == "mat_glassdebris" ) return (Opacity ?? 0.5f) * 0.4f;
			// Other graphs blend from opacity_a towards layers we don't evaluate, so lean a little above it.
			if ( Opacity is float a ) return Math.Clamp( a + 0.2f, 0f, 1f );
			return BaseColor is null ? 0.15f : 1f;
		}
	}

	static readonly string[] ColorNames = { "tex", "diffuse", "basecolor", "base color", "albedo", "color", "texture", "diff", "base", "maintex", "t_diffuse", "texbase", "texcolor", "spritetexture", "roadtexture", "etx", "slateui" };
	static readonly string[] NotColor = { "glow", "distort", "rough", "metal", "specular", "emis", "height", "detail", "opac", "alpha", "rma", "bump", "flowmap", "cubemap" };

	public static MaterialInfo Read( VotvMount host, string pakPath )
	{
		var info = new MaterialInfo();
		var textures = new Dictionary<string, string>();
		var imports = new List<string>();
		var parameterTextures = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var instanceTextures = new HashSet<string>( StringComparer.OrdinalIgnoreCase ); // parameter names an instance set
		var instanceTint = false;
		var visited = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

		// Instance values win over parents', so walk instance → parent → ... and fill in what's still missing
		for ( var path = pakPath; path is not null && visited.Add( path ) && visited.Count < 8; )
		{
			if ( !host.Pak.Exists( path + ".uasset" ) ) break;
			var pkg = host.Open( path );
			var export = pkg.Exports.FirstOrDefault( e => e.ClassName is "MaterialInstanceConstant" or "Material" );
			if ( export is null ) break;
			var props = PropertyReader.ReadTagged( pkg, pkg.ExportReader( export ) );

			var isBase = export.ClassName == "Material";
			var cached = props.Struct( "CachedExpressionData" )?.Struct( "Parameters" );
			foreach ( var (name, value) in Parameters( props, cached, "Vector", "RuntimeEntries[1]" ) )
			{
				if ( value is not float[] { Length: 4 } v ) continue;
				if ( name is "color" or "tint" or "colortint" or "basecolor" or "base_color" or "watercolor" or "water_color" or "color_glass" )
				{
					info.Tint ??= v;
					instanceTint |= !isBase;
				}
				if ( name is "emissioncolor" or "emissivecolor" or "emissive_color" )
				{
					info.EmissionColor ??= v;
					if ( !isBase ) info.HasExplicitEmission = true;
				}
			}
			foreach ( var (name, value) in Parameters( props, cached, "Scalar", "RuntimeEntries" ) )
			{
				if ( value is not float f ) continue;
				if ( name is "emisive_strength" or "emissive_strength" or "emissivestrength" or "emissive" or "emiss" )
				{
					info.Strength ??= f;
					// The shared object material carries emisive_strength even when its emission switch is off.
					if ( !isBase && name != "emisive_strength" ) info.HasExplicitEmission = true;
				}
				if ( name == "roughness" ) info.Roughness ??= f;
				if ( name == "metallic" ) info.Metalness ??= f;
				if ( name is "opacity_a" or "opac" or "opacity" ) info.Opacity ??= f;
				if ( name == "size" ) info.Size ??= f; // world-aligned tile size in Unreal units (mat_triplanar 250-4096)
			}
			foreach ( var p in props.Struct( "StaticParameters" )?.Array( "StaticSwitchParameters" ).OfType<PropertyBag>() ?? Enumerable.Empty<PropertyBag>() )
			{
				if ( !p.Get<bool>( "bOverride" ) ) continue;
				switch ( p.Struct( "ParameterInfo" )?.Get<string>( "Name" )?.ToLowerInvariant() )
				{
					case "usecolor": info.UseColor ??= p.Get<bool>( "Value" ); break;
					case "useemissive": case "use_emissive": case "emissive": info.UseEmissive ??= p.Get<bool>( "Value" ); break;
				}
			}
			foreach ( var (name, value) in Parameters( props, cached, "Texture", "RuntimeEntries[2]" ) )
			{
				if ( value is ObjectRef r && pkg.ImportPackagePath( r.Index ) is { } texture )
				{
					if ( textures.TryAdd( name, texture ) && !isBase ) instanceTextures.Add( name );
					parameterTextures.Add( texture );
				}
			}
			if ( isBase )
			{
				info.Root = FileName( path );
				info.FullyRough = props.Get( "bFullyRough", false );
				for ( var i = 0; i < pkg.Imports.Count; i++ )
					if ( pkg.Imports[i].ClassName == "Texture2D" && pkg.ImportPackagePath( -i - 1 ) is { } texture && texture.StartsWith( "/Game/" ) )
						if ( !parameterTextures.Contains( texture ) && !IsAuxiliary( FileName( texture ) ) ) imports.Add( texture );
			}

			var overrides = props.Struct( "BasePropertyOverrides" );
			if ( info.BlendMode is null )
			{
				if ( overrides is not null && overrides.Get( "bOverride_BlendMode", false ) ) info.BlendMode = overrides.Get<string>( "BlendMode" );
				else if ( export.ClassName == "Material" ) info.BlendMode = props.Get<string>( "BlendMode" ) ?? "BLEND_Opaque";
			}
			if ( info.ShadingUnlit is null )
			{
				if ( overrides is not null && overrides.Get( "bOverride_ShadingModel", false ) )
					info.ShadingUnlit = overrides.Get<string>( "ShadingModel" )?.EndsWith( "MSM_Unlit" ) == true;
				else if ( export.ClassName == "Material" ) info.ShadingUnlit = props.Get<string>( "ShadingModel" )?.EndsWith( "MSM_Unlit" ) == true;
			}
			if ( info.TwoSided is null )
			{
				if ( overrides is not null && overrides.Get( "bOverride_TwoSided", false ) ) info.TwoSided = overrides.Get( "TwoSided", false );
				else if ( export.ClassName == "Material" ) info.TwoSided = props.Get( "TwoSided", false );
			}

			path = export.ClassName == "MaterialInstanceConstant"
				? VotvMount.ToPakPath( pkg.ImportPackagePath( props.Get<ObjectRef>( "Parent" ).Index ) )
				: null;
		}

		// A named colour slot can legitimately contain tex_glowstick or ceilingmetal0001. An instance's own colour texture
		// with a data-like name (tex_Lockerv2_Normal is the plain locker's paint) is trusted when it's cooked as colour.
		info.BaseColor = textures.FirstOrDefault( t => ColorNames.Contains( t.Key ) && (!IsDataTexture( FileName( t.Value ) )
			|| instanceTextures.Contains( t.Key ) && IsColorTexture( host, t.Value )) ).Value;
		var candidates = textures.Where( t => !IsAuxiliary( t.Key ) && !IsAuxiliary( FileName( t.Value ) ) );
		info.BaseColor ??= candidates.Select( t => t.Value ).Concat( imports ).FirstOrDefault( HasColorName );
		// Triplanar/world-aligned materials name their slot by axis (tex_X = basalt1); any remaining parameter that isn't
		// a data texture is still the surface colour.
		info.BaseColor ??= candidates.Select( t => t.Value ).FirstOrDefault();
		// A lone import is common on simple materials with a hard-wired texture sample.
		if ( info.BaseColor is null && imports.Count == 1 && !textures.Keys.Any( ColorNames.Contains ) ) info.BaseColor = imports[0];
		if ( info.IsWindowPane ) info.BaseColor = null;
		if ( info.UseColor == false || (info.BaseColor is not null && !instanceTint && info.UseColor != true) )
			info.Tint = null;

		foreach ( var name in new[] { "emissive", "tex_emit", "tex_glow", "ag" } )
		{
			if ( !textures.TryGetValue( name, out var mask ) ) continue;
			info.HasEmissiveSlot = true;
			// Base materials default their mask slot to an engine black texture (mat_foliageLeaves, mat_object's ag).
			if ( FileName( mask ).Contains( "black" ) ) continue;
			info.EmissiveMask ??= mask;
			if ( name != "ag" ) info.HasExplicitEmission |= instanceTextures.Contains( name );
		}

		info.Normal = textures.FirstOrDefault( t => t.Key is "normal" or "norm" or "tex_norm" or "tex_normal" or "normalmap" or "n" or "nm"
			&& !FileName( t.Value ).Contains( "flatnormal" ) && !FileName( t.Value ).Contains( "defaultnormal" ) ).Value;

		// mat_triplanar samples `tex` on every axis unless an instance overrides the per-axis slots (rock: basalt walls, floor)
		if ( info.Root is "mat_triplanar" or "mat_triplanar_ins" or "mat_triplanar_snow" )
		{
			textures.TryGetValue( "tex", out var tex );
			info.TriplanarSide = instanceTextures.Contains( "tex_x" ) ? textures["tex_x"] : tex;
			info.TriplanarTop = instanceTextures.Contains( "tex_z" ) ? textures["tex_z"] : info.TriplanarSide;
		}

		info.BlendMode = (info.BlendMode ?? "BLEND_Opaque").Replace( "EBlendMode::", "" );
		return info;
	}

	static string FileName( string path ) => path[(path.LastIndexOf( '/' ) + 1)..].ToLowerInvariant();

	static bool HasColorName( string path ) => FileName( path ).Split( '_', '-' )
		.Any( part => part is "color" or "basecolor" or "diffuse" or "albedo" or "d" or "diff" );

	static bool IsDataTexture( string name ) =>
		name.Contains( "norm" ) || name.Contains( "noise" ) || name.Contains( "mask" ) || name.Contains( "placeholder" ) ||
		name.Contains( "heightmap" ) || name.Contains( "macrovariation" ) ||
		name.Split( '_', '-' ).Any( part => part is "ag" or "ao" or "orm" or "rma" or "n" or "nm" or "h" or "em" or "emit" or "pbr" or "spec" or "metallic" or "rough" or "roughness" or "specular" or "opacity" or "alpha" );

	static bool IsAuxiliary( string name ) => IsDataTexture( name ) || NotColor.Any( n => name.Contains( n ) );

	/// <summary>sRGB with default compression: a colour map, whatever its name (normal maps are TC_Normalmap, masks linear).</summary>
	static bool IsColorTexture( VotvMount host, string objectPath )
	{
		try
		{
			if ( VotvMount.ToPakPath( objectPath ) is not { } pakPath || !host.Pak.Exists( pakPath + ".uasset" ) ) return false;
			var pkg = host.Open( pakPath );
			if ( pkg.Exports.FirstOrDefault( e => e.ClassName == "Texture2D" ) is not { } export ) return false;
			var props = PropertyReader.ReadTagged( pkg, pkg.ExportReader( export ) );
			return props.Get( "SRGB", true ) && props.Get<string>( "CompressionSettings" ) is null or "TC_Default" or "TextureCompressionSettings::TC_Default";
		}
		catch ( Exception )
		{
			return false;
		}
	}

	// Cooked base materials store the names and default values in parallel arrays.
	static IEnumerable<(string name, object value)> Parameters( PropertyBag props, PropertyBag cached, string kind, string entry )
	{
		foreach ( var p in props.Array( kind + "ParameterValues" ).OfType<PropertyBag>() )
			if ( p.Struct( "ParameterInfo" )?.Get<string>( "Name" ) is { } name )
				yield return (name.ToLowerInvariant(), p.Get<object>( "ParameterValue" ));

		var names = cached?.Struct( entry )?.Array( "ParameterInfos" );
		if ( names is null ) yield break;
		var values = cached.Array( kind + "Values" );
		for ( var i = 0; i < Math.Min( names.Count, values.Count ); i++ )
			if ( names[i] is PropertyBag p && p.Get<string>( "Name" ) is { } name )
				yield return (name.ToLowerInvariant(), values[i]);
	}
}
