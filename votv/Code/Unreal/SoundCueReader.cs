using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;

namespace Votv.Unreal;

/// <summary>One resolved playback choice from a UE 4.27 USoundCue graph.</summary>
public readonly record struct SoundCuePick( string WavePath, float Volume, float Pitch, bool Looping, SoundAttenuation Attenuation );

/// <summary>
/// Reads UE 4.27 USoundCue node graphs (WavePlayer, Random, Modulator, Looping, Attenuation, Mixer, Concatenator, Delay)
/// straight from the pak so any "/Game/.../*_Cue" plays with VotV's exact wave pool, weights, pitch/volume ranges, and looping.
/// </summary>
public sealed class SoundCueData
{
	public sealed class Node
	{
		public string Class;
		public string WavePath;
		public bool Looping;
		public float PitchMin = 1f, PitchMax = 1f;
		public float VolumeMin = 1f, VolumeMax = 1f;
		public float[] Weights;
		public SoundAttenuation Attenuation;
		public List<Node> Children = new();
	}

	public Node Root { get; init; }
	public float VolumeMultiplier { get; init; } = .75f;
	public float PitchMultiplier { get; init; } = 1f;
	public string SoundClass { get; init; }
	public SoundAttenuation Attenuation { get; init; }
	public float Duration { get; init; }

	/// <summary>Evaluates the cue graph once (weighted random selection + pitch/volume modulation).</summary>
	public SoundCuePick? Sample( Random rng = null )
	{
		if ( Root is null ) return null;
		rng ??= Random.Shared;
		float vol = VolumeMultiplier, pitch = PitchMultiplier;
		var attenuation = Attenuation;
		bool loop = false;
		var wave = Walk( Root, rng, ref vol, ref pitch, ref loop, ref attenuation, 0 );
		if ( string.IsNullOrEmpty( wave ) ) return null;
		return new SoundCuePick( wave, vol, pitch, loop, attenuation );
	}

	static float Range( Random rng, float min, float max ) =>
		max <= min ? min : min + (max - min) * (float)rng.NextDouble();

	static string Walk( Node n, Random rng, ref float vol, ref float pitch, ref bool loop, ref SoundAttenuation attenuation, int depth )
	{
		if ( n is null || depth > 16 ) return null;
		switch ( n.Class )
		{
			case "SoundNodeWavePlayer":
				if ( n.Looping ) loop = true;
				return n.WavePath;

			case "SoundNodeLooping":
				if ( n.Looping ) loop = true;
				return n.Children.Count > 0 ? Walk( n.Children[0], rng, ref vol, ref pitch, ref loop, ref attenuation, depth + 1 ) : null;

			case "SoundNodeModulator":
				vol *= Range( rng, n.VolumeMin, n.VolumeMax );
				pitch *= Range( rng, n.PitchMin, n.PitchMax );
				return n.Children.Count > 0 ? Walk( n.Children[0], rng, ref vol, ref pitch, ref loop, ref attenuation, depth + 1 ) : null;

			case "SoundNodeAttenuation":
				attenuation = n.Attenuation ?? attenuation;
				return n.Children.Count > 0 ? Walk( n.Children[0], rng, ref vol, ref pitch, ref loop, ref attenuation, depth + 1 ) : null;

			case "SoundNodeRandom":
			{
				if ( n.Children.Count == 0 ) return null;
				float total = 0f;
				for ( int i = 0; i < n.Children.Count; i++ )
					total += n.Weights != null && i < n.Weights.Length ? MathF.Max( 0f, n.Weights[i] ) : 1f;
				float roll = (float)rng.NextDouble() * (total > 0f ? total : n.Children.Count);
				for ( int i = 0; i < n.Children.Count; i++ )
				{
					float w = n.Weights != null && i < n.Weights.Length ? MathF.Max( 0f, n.Weights[i] ) : 1f;
					if ( (roll -= w) <= 0f || i == n.Children.Count - 1 )
						return Walk( n.Children[i], rng, ref vol, ref pitch, ref loop, ref attenuation, depth + 1 );
				}
				return null;
			}

			default:
				// Mixer, Concatenator, Delay, Switch, QualityLevel, etc.: follow first valid child.
				foreach ( var child in n.Children )
					if ( Walk( child, rng, ref vol, ref pitch, ref loop, ref attenuation, depth + 1 ) is { Length: > 0 } hit ) return hit;
				return null;
		}
	}
}

public static class SoundCueReader
{
	static readonly ConditionalWeakTable<UnrealPak, Dictionary<string, SoundCueData>> Cache = new();

	static SoundCueData Read( UnrealPak pak, UnrealPackage pkg )
	{
		var cueExport = pkg.FindExport( "SoundCue" );
		if ( cueExport is null ) return null;
		var cueBag = PropertyReader.ReadTagged( pkg, pkg.ExportReader( cueExport ) );
		var first = cueBag.Get<ObjectRef>( "FirstNode" );
		if ( first.Index <= 0 ) return null;

		var visited = new Dictionary<int, SoundCueData.Node>();
		SoundCueData.Node Build( int exportIndex )
		{
			if ( exportIndex <= 0 || exportIndex > pkg.Exports.Count ) return null;
			if ( visited.TryGetValue( exportIndex, out var existing ) ) return existing;
			var exp = pkg.Exports[exportIndex - 1];
			var bag = PropertyReader.ReadTagged( pkg, pkg.ExportReader( exp ) );
			var node = new SoundCueData.Node { Class = exp.ClassName };
			visited[exportIndex] = node;

			switch ( exp.ClassName )
			{
				case "SoundNodeWavePlayer":
					node.Looping = bag.Get( "bLooping", false );
					if ( bag.TryGetValue( "SoundWaveAssetPtr", out var sw ) && sw is SoftRef sr && !string.IsNullOrEmpty( sr.AssetPath ) )
					{
						var dot = sr.AssetPath.LastIndexOf( '.' );
						node.WavePath = dot > 0 ? sr.AssetPath[..dot] : sr.AssetPath;
					}
					else if ( bag.Get<ObjectRef>( "SoundWave" ) is { Index: < 0 } waveRef )
					{
						node.WavePath = pkg.ImportPackagePath( waveRef.Index );
					}
					break;

				case "SoundNodeModulator":
					// UE4 SoundNodeModulator defaults: 0.95..1.05
					node.PitchMin = bag.Get( "PitchMin", .95f );
					node.PitchMax = bag.Get( "PitchMax", 1.05f );
					node.VolumeMin = bag.Get( "VolumeMin", .95f );
					node.VolumeMax = bag.Get( "VolumeMax", 1.05f );
					break;

				case "SoundNodeLooping":
					node.Looping = bag.Get( "bLoopIndefinitely", true );
					break;

				case "SoundNodeRandom":
					var weights = bag.Array( "Weights" ).OfType<float>().ToArray();
					if ( weights.Length > 0 ) node.Weights = weights;
					break;

				case "SoundNodeAttenuation":
					node.Attenuation = bag.Get( "bOverrideAttenuation", false )
						? SoundAttenuation.Read( bag.Struct( "AttenuationOverrides" ) ?? new PropertyBag() )
						: SoundProperties.Attenuation( pak, SoundProperties.Reference( pkg, bag, "AttenuationSettings" ) );
					break;
			}

			foreach ( var child in bag.Array( "ChildNodes" ).OfType<ObjectRef>() )
				if ( Build( child.Index ) is { } built ) node.Children.Add( built );
			return node;
		}

		return new SoundCueData
		{
			Root = Build( first.Index ),
			VolumeMultiplier = cueBag.Get( "VolumeMultiplier", .75f ),
			PitchMultiplier = cueBag.Get( "PitchMultiplier", 1f ),
			SoundClass = SoundProperties.Reference( pkg, cueBag, "SoundClassObject" ),
			Attenuation = SoundProperties.Attenuation( pak, SoundProperties.Reference( pkg, cueBag, "AttenuationSettings" ) ),
			Duration = cueBag.Get( "Duration", 0f ),
		};
	}

	public static SoundCueData TryRead( UnrealPak pak, string gamePath )
	{
		if ( pak is null || string.IsNullOrWhiteSpace( gamePath ) ) return null;
		var map = Cache.GetOrCreateValue( pak );
		lock ( map )
		{
			if ( map.TryGetValue( gamePath, out var cached ) ) return cached;
			SoundCueData cue = null;
			try
			{
				var pakPath = gamePath.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase )
					? "VotV/Content/" + gamePath[6..] : gamePath;
				cue = Read( pak, new UnrealPackage( pak, pakPath ) );
			}
			catch { }
			map[gamePath] = cue;
			return cue;
		}
	}
}
