// VotV landscape: the painted layers, tiled at full texture resolution on the GPU.
// The mount ships the compiled .shader_c (the client can't compile). After editing, rebuild it from the repo root:
//   <sbox>\bin\managed\ShaderCompiler.exe <repo>\votv\Assets\shaders\votv_terrain.shader -assets <repo>\votv\Assets -f

HEADER
{
	Description = "Voices of the Void landscape layers";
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

	// Painted weights, one texel per landscape vertex: R gravel, G dirt, B sand, A rock; grass is the rest
	CreateInputTexture2D( TextureSplat, Linear, 8, "", "_mask", "Ground,10/10", Default4( 0.0, 0.0, 0.0, 0.0 ) );
	Texture2D g_tSplat < Channel( RGBA, Box( TextureSplat ), Linear ); OutputFormat( RGBA8888 ); SrgbRead( false ); >;

	#define GROUND_COLOR( Name, Order ) \
		CreateInputTexture2D( Texture##Name, Srgb, 8, "", "_color", Order, Default3( 0.25, 0.3, 0.2 ) ); \
		Texture2D g_t##Name < Channel( RGB, Box( Texture##Name ), Srgb ); OutputFormat( BC7 ); SrgbRead( true ); >;

	#define GROUND_DATA( Name, Order, Value ) \
		CreateInputTexture2D( Texture##Name, Linear, 8, "", "_mask", Order, Default( Value ) ); \
		Texture2D g_t##Name < Channel( R, Box( Texture##Name ), Linear ); OutputFormat( BC7 ); SrgbRead( false ); >;

	GROUND_COLOR( Grass, "Ground,10/20" )
	GROUND_COLOR( Gravel, "Ground,10/30" )
	GROUND_COLOR( Dirt, "Ground,10/40" )
	GROUND_COLOR( Sand, "Ground,10/50" )
	GROUND_COLOR( Rock, "Ground,10/60" )
	GROUND_COLOR( Forest, "Ground,10/70" )
	GROUND_COLOR( DryGrass, "Ground,10/80" )

	GROUND_DATA( GrassHeight, "Height,20/10", 0.5 )
	GROUND_DATA( GravelHeight, "Height,20/20", 0.5 )
	GROUND_DATA( DirtHeight, "Height,20/30", 0.5 )
	GROUND_DATA( SandHeight, "Height,20/40", 0.5 )
	GROUND_DATA( RockHeight, "Height,20/50", 0.5 )

	// Unset noise must mean "no patches, no tint": 0.5 stays under the patch thresholds, 0.7 is the macro map's mean
	GROUND_DATA( PatchNoise, "Variation,30/10", 0.5 )
	GROUND_DATA( Macro, "Variation,30/20", 0.7 )

	SamplerState g_sGround < Filter( ANISOTROPIC ); MaxAniso( 8 ); AddressU( WRAP ); AddressV( WRAP ); >;
	SamplerState g_sSplat < Filter( BILINEAR ); AddressU( CLAMP ); AddressV( CLAMP ); >;

	// World units are inches. How far one copy of each texture reaches.
	static const float Meter = 39.37;
	static const float GrassTile = 4.0 * Meter;
	static const float GravelTile = 3.0 * Meter;
	static const float DirtTile = 4.0 * Meter;
	static const float SandTile = 5.0 * Meter;
	static const float RockTile = 8.0 * Meter;
	static const float ForestTile = 4.0 * Meter;
	static const float DryGrassTile = 4.0 * Meter;

	float4 MainPs( PixelInput i ) : SV_Target0
	{
		Material m = Material::Init( i );
		float2 world = m.WorldPosition.xy;
		float distanceInches = length( i.vPositionWithOffsetWs.xyz );

		float4 splat = g_tSplat.Sample( g_sSplat, i.vTextureCoords.xy );
		float weight[5] = { saturate( 1.0 - dot( splat, 1.0 ) ), splat.r, splat.g, splat.b, splat.a };

		// Grass is most of the map: mix in a much larger copy with distance so the 4 m tile doesn't show as a grid
		float3 grass = g_tGrass.Sample( g_sGround, world / GrassTile ).rgb;
		float3 farGrass = g_tGrass.Sample( g_sGround, world.yx / ( GrassTile * 7.3 ) ).rgb;
		grass = lerp( grass, farGrass, 0.5 * smoothstep( 8.0 * Meter, 40.0 * Meter, distanceInches ) );

		// Forest litter and dry grass patches (VotV's grassPatches_scale is 102.4 m)
		float forestNoise = g_tPatchNoise.Sample( g_sGround, world / ( 102.4 * Meter ) ).r;
		float dryNoise = g_tPatchNoise.Sample( g_sGround, world.yx / ( 200.0 * Meter ) + 0.37 ).r;
		float edgeNoise = g_tPatchNoise.Sample( g_sGround, world / ( 20.0 * Meter ) ).r - 0.5;
		grass = lerp( grass, g_tForest.Sample( g_sGround, world / ForestTile ).rgb,
			0.85 * smoothstep( 0.55, 0.72, forestNoise + edgeNoise * 0.35 ) );
		grass = lerp( grass, g_tDryGrass.Sample( g_sGround, world / DryGrassTile ).rgb * 0.6,
			0.5 * smoothstep( 0.6, 0.78, dryNoise + edgeNoise * 0.35 ) );

		float3 color[5] =
		{
			grass,
			g_tGravel.Sample( g_sGround, world / GravelTile ).rgb,
			g_tDirt.Sample( g_sGround, world / DirtTile ).rgb,
			g_tSand.Sample( g_sGround, world / SandTile ).rgb,
			g_tRock.Sample( g_sGround, world / RockTile ).rgb
		};
		float height[5] =
		{
			g_tGrassHeight.Sample( g_sGround, world / GrassTile ).r,
			g_tGravelHeight.Sample( g_sGround, world / GravelTile ).r,
			g_tDirtHeight.Sample( g_sGround, world / DirtTile ).r,
			g_tSandHeight.Sample( g_sGround, world / SandTile ).r,
			g_tRockHeight.Sample( g_sGround, world / RockTile ).r
		};
		// The height maps are cooked without mips, so they only shape the transitions nearby
		float heightAmount = 0.6 * ( 1.0 - smoothstep( 3.0 * Meter, 12.0 * Meter, distanceInches ) );

		// Height blend: where layers overlap, the taller texel wins within a narrow band
		float score[5];
		float top = -10.0;
		[unroll] for ( int k = 0; k < 5; k++ )
		{
			score[k] = weight[k] + ( height[k] - 0.5 ) * heightAmount;
			if ( weight[k] > 0.004 ) top = max( top, score[k] );
		}
		float3 albedo = 0.0;
		float total = 0.0;
		[unroll] for ( int k = 0; k < 5; k++ )
		{
			float blend = max( score[k] - top + 0.25, 0.0 ) * saturate( weight[k] * 8.0 );
			albedo += color[k] * blend;
			total += blend;
		}
		albedo = total > 0.0001 ? albedo / total : grass;

		float macroNear = g_tMacro.Sample( g_sGround, world / ( 23.0 * Meter ) ).r;
		float macroFar = g_tMacro.Sample( g_sGround, world.yx / ( 157.0 * Meter ) ).r;
		albedo *= lerp( 1.0, clamp( ( macroNear / 0.7 ) * ( macroFar / 0.7 ), 0.65, 1.35 ), 0.6 );

		m.Albedo = albedo;
		m.Roughness = 0.95;
		m.Metalness = 0.0;
		return ShadingModelStandard::Shade( i, m );
	}
}
