// VotV cave rock (mat_object_splineMesh): world-aligned triplanar texturing per pixel, so bent cave tunnels and their
// junction meshes need no UVs and show no stretched seams. tex_X/tex_Y map to g_tColor, tex_Z (floor and ceiling) to g_tTop.
// Rebuild after editing:
//   D:\_Games\Steam\steamapps\common\sbox\bin\managed\ShaderCompiler.exe C:\Users\alexi\.t3\projects\sbox-mounting\votv\Assets\shaders\votv_triplanar.shader -assets C:\Users\alexi\.t3\projects\sbox-mounting\votv\Assets -f

HEADER
{
	Description = "Voices of the Void world-aligned triplanar rock";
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

	RenderState( CullMode, BACK );

	CreateInputTexture2D( Color, Srgb, 8, "", "_color", "Material,10/10", Default3( 0.35, 0.33, 0.3 ) );
	Texture2D g_tColor < Channel( RGB, Box( Color ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;
	CreateInputTexture2D( Top, Srgb, 8, "", "_color", "Material,10/20", Default3( 0.35, 0.33, 0.3 ) );
	Texture2D g_tTop < Channel( RGB, Box( Top ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;

	SamplerState g_sWrap < Filter( ANISOTROPIC ); MaxAniso( 8 ); AddressU( WRAP ); AddressV( WRAP ); >;

	float4 g_vColorTint < Default4( 1, 1, 1, 1 ); >;
	// Repeats per inch: 0.0125 is one copy per 80 in (~2 m)
	float g_flTileScale < Default( 0.0125 ); >;
	float g_flRoughnessScaleFactor < Default( 0.85 ); >;

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		Material m = Material::Init( i );
		float3 p = m.WorldPosition * g_flTileScale;
		float3 n = normalize( i.vNormalWs.xyz );
		float3 w = pow( abs( n ), 4.0 );
		w /= max( dot( w, 1.0 ), 0.0001 );

		float3 albedo = g_tColor.Sample( g_sWrap, p.yz ).rgb * w.x
			+ g_tColor.Sample( g_sWrap, p.xz ).rgb * w.y
			+ g_tTop.Sample( g_sWrap, p.xy ).rgb * w.z;

		m.Albedo = albedo * g_vColorTint.rgb;
		m.Normal = n;
		m.Roughness = saturate( g_flRoughnessScaleFactor );
		m.Metalness = 0.0;
		m.AmbientOcclusion = 1.0;
		m.Opacity = 1.0;
		return ShadingModelStandard::Shade( i, m );
	}
}
