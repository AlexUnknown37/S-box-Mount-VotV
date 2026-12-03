// VotV two-sided & alpha-masked surface shader (papers, chainlink fences, bushes, pine needles, decals).
// Avoids runtime SetFeature(F_RENDER_BACKFACES / F_ALPHA_TEST) on opaque default.vmat copies, which desyncs
// Source 2's depth prepass from the forward pass and causes sky-blue holes and flickering on camera movement.
// Rebuild after editing:
//   D:\_Games\Steam\steamapps\common\sbox\bin\managed\ShaderCompiler.exe C:\Users\alexi\.t3\projects\sbox-mounting\votv\Assets\shaders\votv_surface.shader -assets C:\Users\alexi\.t3\projects\sbox-mounting\votv\Assets -f

HEADER
{
	Description = "Voices of the Void two-sided and alpha-masked standard surface";
	DevShader = true;
}

FEATURES
{
	#include "common/features.hlsl"
}

MODES
{
	Forward();
	Depth( S_MODE_DEPTH );
	ToolsShadingComplexity( "tools_shading_complexity.shader" );
}

COMMON
{
	#include "common/shared.hlsl"
}

struct VertexInput
{
	#include "common/vertexinput.hlsl"
};

struct PixelInput
{
	#include "common/pixelinput.hlsl"
};

VS
{
	#include "common/vertex.hlsl"

	PixelInput MainVs( VertexInput i )
	{
		PixelInput o = ProcessVertex( i );
		return FinalizeVertex( o );
	}
}

PS
{
	#include "common/pixel.hlsl"

	// Must come AFTER common/pixel.hlsl (sbox_pixel.fxc sets CullMode to BACK when S_RENDER_BACKFACES is unset).
	RenderState( CullMode, NONE );
	// Tell Source 2's depth prepass and shadow-map passes that this shader clips pixels in MainPs and is two-sided,
	// so pine boughs, leaves, bushes and chainlink fences cast alpha-cutout shadows instead of solid quad silhouettes.
	BoolAttribute( alphatest, true );
	BoolAttribute( renderbackfaces, true );
	BoolAttribute( ShadowFastPath, false );

	CreateInputTexture2D( Color, Srgb, 8, "", "_color", "Material", Default4( 1, 1, 1, 1 ) );
	Texture2D g_tColor < Channel( RGBA, Box( Color ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;
	TextureAttribute( LightSim_Opacity_A, g_tColor );

	SamplerState g_sWrap < Filter( ANISOTROPIC ); MaxAniso( 8 ); AddressU( WRAP ); AddressV( WRAP ); >;

	float4 g_vColorTint < Default4( 1, 1, 1, 1 ); >;
	float g_flAlphaTestReference < Default( 0.0 ); >;
	float g_flRoughnessScaleFactor < Default( 0.75 ); >;
	float g_flMetalness < Default( 0.0 ); >;

	float4 MainPs( PixelInput i, bool bFrontFace : SV_IsFrontFace ) : SV_Target0
	{
		float4 tex = g_tColor.Sample( g_sWrap, i.vTextureCoords.xy );
		if ( g_flAlphaTestReference > 0.001 )
		{
			clip( tex.a - g_flAlphaTestReference );
		}

		float3 n = normalize( i.vNormalWs.xyz );
		if ( !bFrontFace ) n = -n;
		float roughness = saturate( g_flRoughnessScaleFactor );

		#if ( S_MODE_DEPTH )
			return DepthNormals::Output( n, roughness, 1.0 );
		#else
			Material m = Material::Init( i );
			m.Albedo = tex.rgb * g_vColorTint.rgb;
			m.Normal = n;
			m.Roughness = roughness;
			m.Metalness = saturate( g_flMetalness );
			m.AmbientOcclusion = 1.0;
			m.Opacity = 1.0;
			return ShadingModelStandard::Shade( i, m );
		#endif
	}
}
