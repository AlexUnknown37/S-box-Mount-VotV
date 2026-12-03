using System;
using System.Collections.Generic;

namespace Votv;

/// <summary>
/// A VotV indoorAmbienceVolume_C: a box (no collider, a plain bounds test) whose room tone plays while the camera is
/// inside it. <see cref="Indoors"/> / <see cref="Current"/> tell other systems which room the local player is in.
/// </summary>
/// <remarks>
/// <see cref="VotvLightCuller"/> calls <see cref="Tick"/> a few times a second. The outdoor forest bed already fades out
/// under a roof in VotvAudio; this adds the room's own loop (ambience_corridor, ambience_dish, consoleRoom_loop...).
/// </remarks>
[Title( "VotV Ambience Zone" ), Category( "Voices of the Void" ), Icon( "spatial_audio" )]
public sealed class VotvAmbienceZone : Component
{
	/// <summary>indoorAmbienceVolume @room, e.g. "base", "dish", "bunker".</summary>
	[Property] public string Room { get; set; }
	/// <summary>Half size of the box in its own frame, inches.</summary>
	[Property] public Vector3 Extents { get; set; } = new( 16 );
	/// <summary>Pak sound path of @sound, looped while inside.</summary>
	[Property] public string Sound { get; set; }
	/// <summary>@audio_volume.</summary>
	[Property] public float Volume { get; set; } = 1;
	/// <summary>@audio_pitch * Audio.PitchMultiplier.</summary>
	[Property] public float Pitch { get; set; } = 1;
	/// <summary>@priority (CDO default 1).</summary>
	[Property] public float Priority { get; set; } = 1;
	/// <summary>@volume_priority (e.g. 1 on base_vents and rift so nested volumes win over surrounding rooms).</summary>
	[Property] public float VolumePriority { get; set; }

	static readonly List<VotvAmbienceZone> Live = new();

	/// <summary>The zone the camera is in, or null outdoors.</summary>
	public static VotvAmbienceZone Current { get; private set; }
	public static bool Indoors => Current.IsValid();
	internal static bool HasZones( Scene scene ) => Live.Any( z => z.IsValid() && z.Scene == scene );

	static SoundHandle _loop;
	static string _playing;
	static float _playingPitch = 1;
	static float _level;

	protected override void OnEnabled() => Live.Add( this );

	protected override void OnDisabled()
	{
		Live.Remove( this );
		if ( Current == this ) Current = null;
	}

	public bool Contains( Vector3 point )
	{
		var local = WorldTransform.PointToLocal( point );
		return MathF.Abs( local.x ) <= Extents.x && MathF.Abs( local.y ) <= Extents.y && MathF.Abs( local.z ) <= Extents.z;
	}

	/// <summary>Finds the highest-priority zone around <paramref name="eye"/> and fades its loop in (and the last one out) over <paramref name="delta"/> seconds.</summary>
	internal static void Tick( Scene scene, Vector3 eye, float delta )
	{
		VotvAmbienceZone best = null;
		foreach ( var zone in Live )
		{
			if ( !zone.IsValid() || zone.Scene != scene || !zone.Contains( eye ) ) continue;
			if ( best is null
				|| zone.VolumePriority > best.VolumePriority
				|| (zone.VolumePriority == best.VolumePriority && zone.Priority > best.Priority)
				|| (zone.VolumePriority == best.VolumePriority && zone.Priority == best.Priority && zone == Current) )
				best = zone;
		}
		Current = best;

		var want = Current?.Sound;
		var wantPitch = Current is not null && Current.Pitch > 0 ? Current.Pitch : 1f;
		if ( want != _playing || MathF.Abs( wantPitch - _playingPitch ) > 0.01f )
		{
			// Fade the old loop out before switching
			_level = _level.Approach( 0, delta * 1.5f );
			if ( _level <= 0.01f )
			{
				_loop?.Stop();
				_loop = string.IsNullOrEmpty( want ) ? null : VotvAudio.Loop( want, eye, 0, channel: VotvAudio.Channel.Ambience, spatial: false, pitch: wantPitch );
				_playing = want;
				_playingPitch = wantPitch;
			}
		}
		else _level = _level.Approach( Current is null ? 0 : MathF.Max( 0, Current.Volume ), delta * 0.75f );

		VotvAudio.SetLoopVolume( _loop, VotvDayNight.LocalDream ? 0 : _level );
	}

	internal static void StopAll()
	{
		_loop?.Stop();
		(_loop, _playing, _playingPitch, _level, Current) = (null, null, 1, 0, null);
	}
}
