// VotV see-through SingleLayerWater approximation: scrolling VotV normal maps, framebuffer refraction,
// depth-based Beer-Lambert absorption (clear shallows, murky depths), shoreline feathering, and Fresnel reflections.
// Rebuild after editing:
//   D:\_Games\Steam\steamapps\common\sbox\bin\managed\ShaderCompiler.exe C:\Users\alexi\.t3\projects\sbox-mounting\votv\Assets\shaders\votv_water.shader -assets C:\Users\alexi\.t3\projects\sbox-mounting\votv\Assets -f

HEADER
{
	Description = "Voices of the Void clear see-through river and lake water";
	DevShader = true;
}

FEATURES
{
	#include "common/features.hlsl"
}

MODES
{
	Forward();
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
	RenderState( DepthWriteEnable, false );
	RenderState( DepthEnable, true );
	RenderState( CullMode, NONE );
	RenderState( BlendEnable, true );
	RenderState( SrcBlend, SRC_ALPHA );
	RenderState( DstBlend, INV_SRC_ALPHA );

	#define DEPTH_STATE_ALREADY_SET 1
	#define BLEND_MODE_ALREADY_SET 1
	#define S_TRANSLUCENT 1

	#include "common/pixel.hlsl"
	#include "common/classes/Depth.hlsl"

	// Must come AFTER common/pixel.hlsl (sbox_pixel.fxc resets CullMode to BACK when S_RENDER_BACKFACES is unset).
	RenderState( CullMode, NONE );

	CreateInputTexture2D( WaterNormal1, Linear, 8, "", "_n1", "Water", Default3( 0.5, 0.5, 1.0 ) );
	CreateInputTexture2D( WaterNormal2, Linear, 8, "", "_n2", "Water", Default3( 0.5, 0.5, 1.0 ) );

	Texture2D g_tWaterNormal1 < Channel( RGB, Box( WaterNormal1 ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;
	Texture2D g_tWaterNormal2 < Channel( RGB, Box( WaterNormal2 ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;

	SamplerState g_sWrap < Filter( ANISOTROPIC ); MaxAniso( 8 ); AddressU( WRAP ); AddressV( WRAP ); >;

	float3 g_vDeepColor < Default3( 0.03, 0.11, 0.12 ); >;
	float3 g_vShallowColor < Default3( 0.12, 0.24, 0.23 ); >;
	float g_flClarity < Default( 0.008 ); >;       // lower = clearer see-through water
	float g_flNormalStrength < Default( 0.35 ); >;
	float g_flRefraction < Default( 0.018 ); >;
	float g_flFlowSpeed < Default( 0.08 ); >;
	float g_flTileScale < Default( 0.0045 ); >;    // world inches -> normal UV scale
	float g_flReflectivity < Default( 0.55 ); >;

	float3 DecodeNormal( Texture2D tex, float2 uv )
	{
		float3 n = tex.Sample( g_sWrap, uv ).rgb * 2.0 - 1.0;
		n.z = sqrt( saturate( 1.0 - dot( n.xy, n.xy ) ) );
		return normalize( n );
	}

	float4 MainPs( PixelInput i ) : SV_Target
	{
		float3 worldPos = g_vCameraPositionWs + i.vPositionWithOffsetWs.xyz;
		float3 viewDir = normalize( g_vCameraPositionWs - worldPos );
		float3 geomN = normalize( i.vNormalWs.xyz );
		if ( dot( geomN, viewDir ) < 0.0 ) geomN = -geomN;

		// Dual-layer scrolling VotV water normals (flows cleanly along UV.y / world space)
		float2 uv1 = worldPos.xy * g_flTileScale + float2( g_flTime * g_flFlowSpeed, g_flTime * g_flFlowSpeed * 0.45 );
		float2 uv2 = worldPos.xy * (g_flTileScale * 1.85) + float2( -g_flTime * g_flFlowSpeed * 0.65, g_flTime * g_flFlowSpeed * 0.9 );
		float3 n1 = DecodeNormal( g_tWaterNormal1, uv1 );
		float3 n2 = DecodeNormal( g_tWaterNormal2, uv2 );
		float3 waveN = normalize( float3( (n1.xy + n2.xy) * g_flNormalStrength, 1.0 ) );

		// Blend ripple normal onto surface normal
		float3 worldN = normalize( float3( geomN.xy + waveN.xy, max( 0.25, geomN.z ) ) );
		float ndotv = saturate( dot( worldN, viewDir ) );

		// Scene depth behind this water pixel (view-space linear inches)
		float sceneDepth = Depth::GetLinear( i.vPositionSs.xy );
		float surfDepth = Depth::Linearize( Depth::Normalize( i.vPositionSs.z ), i.vPositionSs.xy );
		float waterDepth = max( 0.0, sceneDepth - surfDepth );

		// Gentle shore feathering & Beer-Lambert optical opacity (hardware alpha blending sees cleanly through shallow water
		// without FrameBufferCopyTexture, eliminating unbound-magenta artifacts in indoor/basement pools and under DLSS).
		float shoreFade = saturate( waterDepth / 8.0 );
		float transmittance = exp( -waterDepth * g_flClarity );
		float volumeAlpha = saturate( (1.0 - transmittance) * 0.94 );

		// Physical Fresnel + lit specular/env reflection and lit deep-water scatter from s&box Standard shading
		float fresnel = saturate( 0.04 + 0.96 * pow( 1.0 - ndotv, 4.5 ) ) * g_flReflectivity;

		Material mSpec = Material::Init( i );
		mSpec.Albedo = g_vDeepColor * 0.25;
		mSpec.Normal = worldN;
		mSpec.Roughness = 0.05;
		mSpec.Metalness = 0.0;
		mSpec.AmbientOcclusion = 1.0;
		mSpec.Opacity = 1.0;
		float3 litSpec = ShadingModelStandard::Shade( i, mSpec ).rgb;

		// Lit water volume color (dark in pitch-black basements / night, rich teal/olive in sunlight or flashlight)
		Material mDeep = Material::Init( i );
		mDeep.Albedo = lerp( g_vShallowColor, g_vDeepColor, volumeAlpha );
		mDeep.Normal = normalize( lerp( geomN, worldN, 0.35 ) );
		mDeep.Roughness = 0.85;
		mDeep.Metalness = 0.0;
		mDeep.AmbientOcclusion = 1.0;
		mDeep.Opacity = 1.0;
		float3 litDeep = ShadingModelStandard::Shade( i, mDeep ).rgb;

		float alpha = saturate( max( volumeAlpha, fresnel ) * shoreFade );
		float specMix = saturate( fresnel / max( alpha, 0.001 ) );
		float3 finalRgb = lerp( litDeep, litSpec, specMix ) + litSpec * 0.08;
		return float4( finalRgb, alpha );
	}
}
