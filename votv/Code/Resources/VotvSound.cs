using System;
using Votv.Unreal;

namespace Votv;

public partial class VotvMount
{
	// Decoded SoundWaves by "/Game/..." path (+ "#loop"). Misses are cached as null so a bad path costs one pak read.
	readonly Dictionary<string, SoundFile> _sounds = new( StringComparer.OrdinalIgnoreCase );

	internal SoundFile SignalSound( string path ) => GameSound( path );

	internal (SoundFile File, float Volume, float Pitch, string SoundClass, SoundAttenuation Attenuation)? ResolveAudio(
		string path, bool forceLoop = false, string attenuation = null, float sourceGain = 1 )
	{
		if ( Pak == null || string.IsNullOrEmpty( path ) || !path.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) ) return null;
		var wave = SoundProperties.Read( Pak, path, "SoundWave" );
		var cue = wave is null ? SoundCueReader.TryRead( Pak, path ) : null;
		var pick = cue?.Sample();
		if ( pick is { } choice ) wave = SoundProperties.Read( Pak, choice.WavePath, "SoundWave" );
		if ( wave is null || GameSound( pick?.WavePath ?? path, forceLoop || pick?.Looping == true ) is not { } file ) return null;

		var soundClass = cue?.SoundClass ?? wave.Get<string>( "SoundClassObject" );
		var profile = SoundProperties.Attenuation( Pak, attenuation ) ?? pick?.Attenuation
			?? SoundProperties.Attenuation( Pak, wave.Get<string>( "AttenuationSettings" ) );
		var volume = sourceGain * wave.Get( "Volume", 1f ) * (pick?.Volume ?? 1f) * SoundProperties.ClassGain( Pak, soundClass );
		return (file, volume, wave.Get( "Pitch", 1f ) * (pick?.Pitch ?? 1f), soundClass, profile);
	}

	/// <summary>Whether a SoundWave (bLooping) or SoundCue (a looping wave player) plays until stopped.</summary>
	internal bool AudioLoops( string path )
	{
		if ( Pak == null || string.IsNullOrEmpty( path ) || !path.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) ) return false;
		if ( SoundProperties.Read( Pak, path, "SoundWave" ) is { } wave ) return wave.Get( "bLooping", false );
		var pick = SoundCueReader.TryRead( Pak, path )?.Sample();
		return pick?.Looping == true;
	}

	/// <summary>A cooked VotV SoundWave ("/Game/audio/effects/tick1") as a SoundFile, decoded once and cached.</summary>
	internal SoundFile GameSound( string path, bool loop = false )
	{
		if ( Pak == null || path == null || !path.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) ) return null;
		var key = loop ? path + "#loop" : path;
		lock ( _sounds )
		{
			if ( _sounds.TryGetValue( key, out var cached ) ) return cached;
			SoundFile file = null;
			try { file = Decode( path, loop ); }
			catch ( Exception e ) { Log.Warning( $"VotV sound {path}: {e.Message}" ); }
			_sounds[key] = file;
			return file;
		}
	}

	SoundFile Decode( string path, bool loop )
	{
		var stem = GameContent + path[6..];
		foreach ( var ext in new[] { ".uexp", ".ubulk" } )
		{
			var bytes = Pak.Read( stem + ext );
			if ( bytes == null ) continue;
			var start = bytes.AsSpan().IndexOf( "OggS"u8 );
			if ( start < 0 ) continue;
			// Exports can include other fields after the last Vorbis page.
			for ( int pos = start; pos + 27 <= bytes.Length; )
			{
				if ( !bytes.AsSpan( pos, 4 ).SequenceEqual( "OggS"u8 ) ) break;
				int count = bytes[pos+26], end = pos + 27 + count;
				if ( end > bytes.Length ) break;
				for ( int i = 0; i < count; i++ ) end += bytes[pos+27+i];
				if ( end > bytes.Length ) break;
				if ( (bytes[pos+5] & 4) != 0 )
					return SoundFile.FromOgg( stem + (loop ? ".loop.ogg" : ".ogg"), bytes.AsSpan( start, end-start ),
						loop ? new SoundFile.LoadOptions { Loop = true } : null );
				pos = end;
			}
		}
		return null;
	}
}
