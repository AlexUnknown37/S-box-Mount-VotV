using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Votv.Unreal;

/// <summary>Cooked UE settings. Distances stay in centimeters until playback.</summary>
public sealed record SoundAttenuation(
	bool Enabled, bool Spatialize, float InnerRadius, float FalloffDistance, string Function, float DecibelsAtMax,
	bool Occlusion, float OcclusionGain, float OcclusionLowPass )
{
	public float OuterRadius => InnerRadius + FalloffDistance;

	public float Gain( float distance )
	{
		if ( !Enabled ) return 1;
		var t = MathF.Max( 0, distance - InnerRadius ) / MathF.Max( 1, FalloffDistance );
		return Math.Clamp( Function switch
		{
			"NaturalSound" => MathF.Pow( 10, t * DecibelsAtMax / 20 ),
			"Logarithmic" => -.5f * MathF.Log( MathF.Max( t, .0001f ) ),
			"Inverse" => .02f / MathF.Max( t, .0001f ),
			"LogReverse" => 1 + .5f * MathF.Log( MathF.Max( 1 - t, .0001f ) ),
			_ => 1 - t,
		}, 0, 1 );
	}

	internal static SoundAttenuation Read( PropertyBag bag )
	{
		if ( bag is null ) return null;
		var shape = bag.Get<float[]>( "AttenuationShapeExtents" );
		var algorithm = bag.Get( "DistanceAlgorithm", "Linear" );
		return new( bag.Get( "bAttenuate", true ), bag.Get( "bSpatialize", true ),
			MathF.Max( 0, shape is { Length: > 0 } ? shape[0] : 400 ),
			MathF.Max( 1, bag.Get( "FalloffDistance", 3600f ) ), algorithm[(algorithm.LastIndexOf( ':' ) + 1)..],
			bag.Get( "dBAttenuationAtMax", -60f ),
			bag.Get( "bEnableOcclusion", false ), bag.Get( "OcclusionVolumeAttenuation", 1f ),
			bag.Get( "OcclusionLowPassFilterFrequency", 20000f ) );
	}
}

public static class SoundProperties
{
	static readonly ConditionalWeakTable<UnrealPak, Dictionary<(string, string), PropertyBag>> Cache = new();

	internal static string Reference( UnrealPackage pkg, PropertyBag bag, string field ) =>
		pkg.ImportPackagePath( bag.Get<ObjectRef>( field ).Index );

	internal static PropertyBag Read( UnrealPak pak, string path, string type )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return null;
		var map = Cache.GetOrCreateValue( pak );
		lock ( map )
		{
			var key = (path.ToLowerInvariant(), type);
			if ( map.TryGetValue( key, out var bag ) ) return bag;
			UnrealPackage pkg = null;
			try
			{
				var stem = path.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) ? "VotV/Content/" + path[6..]
					: path.StartsWith( "/Engine/", StringComparison.OrdinalIgnoreCase ) ? "Engine/Content/" + path[8..] : path;
				pkg = new UnrealPackage( pak, stem );
				if ( pkg.FindExport( type ) is { } e )
				{
					bag = PropertyReader.ReadTagged( pkg, pkg.ExportReader( e ) );
					foreach ( var field in new[] { "ParentClass", "SoundClassObject", "AttenuationSettings" } )
						if ( bag.ContainsKey( field ) ) bag[field] = Reference( pkg, bag, field );
				}
			}
			catch { }
			map[key] = bag;
			return bag;
		}
	}

	public static SoundAttenuation Attenuation( UnrealPak pak, string path ) =>
		SoundAttenuation.Read( Read( pak, path, "SoundAttenuation" )?.Struct( "Attenuation" ) );

	public static float ClassGain( UnrealPak pak, string path )
	{
		float gain = 1;
		for ( int depth = 0; depth < 16 && Read( pak, path, "SoundClass" ) is { } soundClass; depth++ )
		{
			gain *= soundClass.Struct( "Properties" )?.Get( "Volume", 1f ) ?? 1;
			path = soundClass.Get<string>( "ParentClass" );
		}
		return gain;
	}
}
