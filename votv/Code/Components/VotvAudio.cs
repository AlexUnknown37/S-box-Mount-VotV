using System;
using System.Collections.Generic;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvAudio : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// Real VotV sounds: <see cref="Play"/> resolves aliases or "/Game/..." SoundWave paths from the pak; the component
/// (spawned locally by <see cref="VotvReceiver"/>) runs the base's computer hums and the outdoor and river ambience.
/// <see cref="PlayNetworked"/> plays a one-shot for every player in the lobby.
/// </summary>
[Title( "VotV Audio" ), Category( "Voices of the Void" ), Icon( "volume_up" )]
public sealed partial class VotvAudio : Component
{
	public enum Channel { Auto, Effects, Ambience, Weather }
	internal const string DefaultAttenuation = "/Game/audio/misc/att_default";
	internal const string SmallAttenuation = "/Game/audio/misc/att_small";

	sealed class LoopGain
	{
		public float Authored, Source;
		public Channel Bus;
	}

	static readonly Dictionary<SoundHandle, LoopGain> LoopVolumes = new();
	static readonly Dictionary<SoundAttenuation, Curve> FalloffCurves = new();

	/// <summary>Alias → cooked SoundWaves (one is picked at random). Paths verified to hold Ogg data in the v11 pak.</summary>
	static readonly Dictionary<string, string[]> Aliases = new( StringComparer.OrdinalIgnoreCase )
	{
		// desk and consoles (docs/computers.md §8.2, §11)
		["click"] = new[] { "/Game/audio/effects/button_computer_click" },
		["switch"] = new[] { "/Game/audio/sort/switch1", "/Game/audio/sort/switch2" },
		["tick"] = new[] { "/Game/audio/effects/tick1" },
		["deny"] = new[] { "/Game/audio/effects/button_keypad_deny" },
		["success"] = new[] { "/Game/audio/effects/button_keypad_success" },
		["modify"] = new[] { "/Game/audio/effects/button_keypad_modify" },
		["beep"] = new[] { "/Game/audio/newsounds/effects/newdesk_beep1" },
		["radar_beep"] = new[] { "/Game/audio/sort/buttonshort15" },
		["quick"] = new[] { "/Game/audio/sort/buttonquick1" },
		["cursor"] = new[] { "/Game/audio/newsounds/effects/newdesk_panelCoord_pingChangeCursor" },
		["coord_start"] = new[] { "/Game/audio/newsounds/effects/newdesk_panelCoord_pingStart" },
		["coord_stage"] = new[] { "/Game/audio/newsounds/effects/newdesk_panelCoord_stageChange" },
		["coord_fail"] = new[] { "/Game/audio/newsounds/effects/newdesk_panelCoord_pingFailed" },
		["coord_success"] = new[] { "/Game/audio/newsounds/effects/newdesk_panelCoord_pingSuccess" },
		["coord_quick"] = new[] { "/Game/audio/newsounds/effects/newdesk_beepLong1" },
		["coord_cooldown"] = new[] { "/Game/audio/newsounds/effects/newdesk_beep4" },
		["coord_background"] = new[] { "/Game/audio/newsounds/effects/newdesk_panelCoord_pingBackgroundProcess" },
		["coord_active"] = new[] { "/Game/audio/sort/buttonshort14" },
		["detector_done"] = new[] { "/Game/audio/sort/buttonlong6" },
		["terminal"] = Numbered( "/Game/audio/ui/terminalClick-0", 1, 6 ),
		["phone"] = new[] { "/Game/audio/newsounds/effects/redphone" },
		["drive_in"] = new[] { "/Game/audio/effects/drive_in" },
		["drive_out"] = new[] { "/Game/audio/effects/drive_out" },
		["pc_boot"] = new[] { "/Game/audio/effects/hiveBootup" },
		// powerControl.playSND imports turnon / turnoff; levers clunk
		["breaker_on"] = new[] { "/Game/audio/effects/turnon" },
		["breaker_off"] = new[] { "/Game/audio/effects/turnoff" },
		["breaker"] = new[] { "/Game/audio/effects/leverOn", "/Game/audio/effects/leverOff" },
		["lever"] = Numbered( "/Game/audio/effects/lever-0", 1, 8 ),
		// base
		["door_open"] = new[] { "/Game/audio/effects/door0_open" },
		["door_close"] = new[] { "/Game/audio/effects/door0_closed" },
		["door_locked"] = new[] { "/Game/audio/effects/door0_locked" },
		["garage"] = new[] { "/Game/audio/effects/garageStart" },
		["garage_stop"] = new[] { "/Game/audio/effects/garageStop" },
		["light_switch"] = new[] { "/Game/audio/effects/lightswitch" },
		["paper"] = new[] { "/Game/audio/newsounds/effects/paperContainerOpen", "/Game/audio/effects/physics/impact/impact_paper_0001" },
		["container"] = new[] { "/Game/audio/newsounds/effects/metalContainerOpen" },
		["container_close"] = new[] { "/Game/audio/newsounds/effects/metalContainerClose" },
		["pickup"] = new[] { "/Game/audio/effects/object_grab" },
		["throw"] = new[] { "/Game/audio/effects/object_throw" },
		["use"] = new[] { "/Game/audio/interface/use" },
		["use_deny"] = new[] { "/Game/audio/interface/use_deny" },
		// tools
		["dig"] = new[] { "/Game/audio/effects/shovelDig_0", "/Game/audio/effects/shovelDig_1", "/Game/audio/effects/shovelDig_2" },
		["hook"] = new[] { "/Game/audio/effects/swing" },
		["hook_latch"] = Numbered( "/Game/audio/effects/physics/impact/impact_chainlink-0", 1, 3 ),
		["rope"] = new[] { "/Game/audio/effects/physics/scrape/scrape_chainlink" },
		// a trash clump landing as a pile (SoundWaves audio/effects/garbageDrop-01..05)
		["garbage_drop"] = Numbered( "/Game/audio/effects/garbageDrop-0", 1, 5 ),
		// world controls (Pass 4A): back panels, module shocks (explotano: sparkLong_Cue), pried doors, generators, servers
		["metal_scrape"] = new[] { "/Game/audio/effects/physics/scrape/metal_scrape" },
		["panel_clink"] = new[] { "/Game/audio/effects/physics/impact/impact_metalSheet-01", "/Game/audio/effects/physics/impact/impact_metalSheet-02" },
		["shock"] = new[] { "/Game/audio/effects/sparkLong-01", "/Game/audio/effects/sparkLong-02", "/Game/audio/effects/sparkLong-03", "/Game/audio/effects/sparkLong-04", "/Game/audio/effects/zap-zapzap" },
		["power_down"] = new[] { "/Game/audio/effects/powerDown" },
		["crate_break"] = Numbered( "/Game/audio/effects/physics/impact/break_crate-0", 1, 5 ),
		["nail"] = Numbered( "/Game/audio/effects/physics/impact/impact_smallMetal-0", 1, 3 ),
		["pry"] = Numbered( "/Game/audio/effects/metalStrain-0", 1, 4 ),
		["transformer_on"] = new[] { "/Game/audio/effects/stationTurnon" },
		["server_beep"] = new[] { "/Game/audio/newsounds/effects/newdesk_beepShort1" },
		["server_down"] = new[] { "/Game/audio/effects/serverDown" },
		["server_fix"] = Numbered( "/Game/audio/effects/toolboxFix-0", 1, 3 ),
		// ATV (newatv_* SoundWaves)
		["atv_start"] = new[] { "/Game/audio/effects/newatv_engineStart" },
		["atv_stop"] = new[] { "/Game/audio/effects/newatv_engineStop" },
		["atv_idle"] = new[] { "/Game/audio/effects/newatv_idle" },
		["atv_drive"] = new[] { "/Game/audio/effects/newatv_driveLoop" },
		["atv_turbo"] = new[] { "/Game/audio/effects/newatv_turbo" },
		["atv_brake"] = new[] { "/Game/audio/effects/newatv_brake" },
		["atv_horn"] = new[] { "/Game/audio/effects/atvHorn_in" },
		["atv_bump"] = new[] { "/Game/audio/ambience/metalBump_0", "/Game/audio/ambience/metalBump_1", "/Game/audio/ambience/metalBump_2" },
		// ambience loops
		["hum_coords"] = new[] { "/Game/audio/effects/computerHum_coords" },
		["hum_download"] = new[] { "/Game/audio/effects/computerHum_downl" },
		["hum_playback"] = new[] { "/Game/audio/effects/computerHum_play" },
		["forest"] = new[] { "/Game/audio/ambience/ambience_outsideMorning" },
		["forest_night"] = new[] { "/Game/audio/ambience/ambience_outsideNight" },
		["river"] = new[] { "/Game/audio/effects/waterRiverLoop" },
	};

	static string[] Numbered( string prefix, int first, int last )
	{
		var paths = new string[last - first + 1];
		for ( int i = 0; i < paths.Length; i++ ) paths[i] = prefix + (first + i);
		return paths;
	}

	static VotvMount Mount => Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount;

	/// <summary>An alias, SoundWave, or SoundCue path as a decoded SoundFile, or null.</summary>
	public static SoundFile File( string sound, bool loop = false )
	{
		if ( string.IsNullOrEmpty( sound ) || Mount is not { } mount ) return null;
		var path = Aliases.TryGetValue( sound, out var paths ) ? paths[Random.Shared.Next( paths.Length )] : sound;
		return mount.ResolveAudio( path, loop )?.File;
	}

	/// <summary>Plays a one-shot (alias, SoundWave, or SoundCue with modulation/randomization) at a world position.</summary>
	public static SoundHandle Play( string sound, Vector3 position, float volume = 1f, float pitch = 1f, float distance = 700f,
		string attenuation = null, Channel channel = Channel.Auto )
	{
		if ( string.IsNullOrEmpty( sound ) || Mount is not { } mount ) return null;
		var path = Aliases.TryGetValue( sound, out var paths ) ? paths[Random.Shared.Next( paths.Length )] : sound;
		if ( mount.ResolveAudio( path, attenuation: attenuation ) is not { } resolved ) return null;
		var scaled = volume * resolved.Volume * Slider( Bus( channel, resolved.SoundClass ) );
		if ( scaled <= 0 ) return null;
		var handle = Sound.PlayFile( resolved.File, scaled, Math.Clamp( pitch * resolved.Pitch, .2f, 3f ) );
		if ( handle == null ) return null;
		Place( handle, position, distance, resolved.Attenuation );
		return handle;
	}

	/// <summary>
	/// Plays a one-shot for everyone in the lobby (offline: just here). The caller must not also <see cref="Play"/> it,
	/// since the broadcast runs on this machine too.
	/// </summary>
	public static void PlayNetworked( string sound, Vector3 position, float volume = 1f, float pitch = 1f, float distance = 700f, string attenuation = null )
	{
		if ( string.IsNullOrEmpty( sound ) ) return;
		if ( Networking.IsActive ) BroadcastSound( sound, position, volume, pitch, distance, attenuation ?? "" );
		else Play( sound, position, volume, pitch, distance, attenuation );
	}

	/// <summary>Every machine plays the sound locally. Any player may send one; the arguments are clamped.</summary>
	[Rpc.Broadcast]
	public static void BroadcastSound( string sound, Vector3 position, float volume, float pitch, float distance, string attenuation )
	{
#if VOTV_TRUSTED
		// No RPC source rewriter in the standalone DLL: a static RPC goes through Rpc.OnCallRpc (incoming calls re-enter here).
		var method = Game.TypeLibrary.GetType<VotvAudio>()?.GetMethod( nameof( BroadcastSound ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = null, MethodIdentity = method.Identity, MethodName = nameof( BroadcastSound ), TypeName = typeof( VotvAudio ).FullName,
				Attributes = new Attribute[] { new Rpc.BroadcastAttribute() }, Resume = () => PlayChecked( sound, position, volume, pitch, distance, attenuation )
			};
			Rpc.OnCallRpc( wrapped, sound, position, volume, pitch, distance, attenuation );
			return;
		}
#endif
		PlayChecked( sound, position, volume, pitch, distance, attenuation );
	}

	static void PlayChecked( string sound, Vector3 position, float volume, float pitch, float distance, string attenuation )
	{
		// Only pak audio or a known alias, from anyone.
		if ( sound is not { Length: > 0 and <= 160 } || !(Aliases.ContainsKey( sound ) || sound.StartsWith( "/Game/audio/", StringComparison.OrdinalIgnoreCase )) ) return;
		if ( !float.IsFinite( volume ) || !float.IsFinite( pitch ) || !float.IsFinite( distance ) ) return;
		Play( sound, position, Math.Clamp( volume, 0f, 2f ), Math.Clamp( pitch, .25f, 3f ), Math.Clamp( distance, 50f, 30000f ),
			attenuation is DefaultAttenuation or SmallAttenuation ? attenuation : null );
	}

	/// <summary>Starts a looping sound (alias, SoundWave, or SoundCue); the caller owns the handle and must Stop it.</summary>
	public static SoundHandle Loop( string sound, Vector3 position, float volume, float distance = 700f,
		string attenuation = null, Channel channel = Channel.Auto, bool spatial = true, float pitch = 1f )
	{
		if ( string.IsNullOrEmpty( sound ) || Mount is not { } mount ) return null;
		var path = Aliases.TryGetValue( sound, out var paths ) ? paths[Random.Shared.Next( paths.Length )] : sound;
		if ( mount.ResolveAudio( path, true, attenuation ) is not { } resolved ) return null;
		var bus = Bus( channel, resolved.SoundClass );
		var handle = Sound.PlayFile( resolved.File, volume * resolved.Volume * Slider( bus ), Math.Clamp( pitch * resolved.Pitch, .2f, 3f ) );
		if ( handle == null ) return null;
		Place( handle, position, distance, resolved.Attenuation );
		if ( !spatial )
		{
			handle.SpacialBlend = 0;
			handle.DistanceAttenuation = false;
			handle.OcclusionEnabled = false;
		}
		LoopVolumes[handle] = new() { Authored = resolved.Volume, Source = volume, Bus = bus };
		return handle;
	}

	/// <summary>Plays a decoded SoundFile (e.g. a downloaded signal track) with VotV attenuation and Effects slider routing.</summary>
	internal static SoundHandle PlayRaw( SoundFile file, Vector3 position, float volume, float distance = 650f,
		string attenuation = DefaultAttenuation, Channel channel = Channel.Effects )
	{
		if ( file is null ) return null;
		var handle = Sound.PlayFile( file, MathF.Max( 0, volume ) * Slider( channel ), 1f );
		if ( handle is null ) return null;
		var att = !string.IsNullOrEmpty( attenuation ) && Mount is { } mount ? SoundProperties.Attenuation( mount.Pak, attenuation ) : null;
		Place( handle, position, distance, att );
		return handle;
	}

	internal static void SetLoopVolume( SoundHandle handle, float source )
	{
		if ( handle is null || !LoopVolumes.TryGetValue( handle, out var gain ) ) return;
		gain.Source = source;
		handle.Volume = source * gain.Authored * Slider( gain.Bus );
	}

	internal static void FadeLoopVolume( SoundHandle handle, float target, float delta )
	{
		if ( LoopVolumes.TryGetValue( handle, out var gain ) ) SetLoopVolume( handle, gain.Source.Approach( target, delta ) );
	}

	static Channel Bus( Channel requested, string soundClass ) => requested != Channel.Auto ? requested : soundClass switch
	{
		"/Game/audio/classes/cl_ambient" or "/Game/audio/classes/cl_music_amb" => Channel.Ambience,
		"/Game/audio/classes/cl_rain" => Channel.Weather,
		_ => Channel.Effects,
	};

	static float Slider( Channel bus ) => bus switch
	{
		Channel.Ambience => VotvSettings.EffectiveAmbience,
		Channel.Weather => VotvSettings.EffectiveWeather,
		_ => VotvSettings.EffectiveEffects,
	};

	static void Place( SoundHandle handle, Vector3 position, float fallbackDistance, SoundAttenuation attenuation )
	{
		handle.Position = position;
		handle.Distance = fallbackDistance; // Port-authored caller values are already in inches.
		if ( attenuation is null ) return;
		handle.DistanceAttenuation = attenuation.Enabled;
		handle.SpacialBlend = attenuation.Spatialize ? 1 : 0;
		handle.OcclusionEnabled = attenuation.Occlusion;
		if ( !attenuation.Enabled ) return;
		handle.Distance = attenuation.OuterRadius * UnrealSpace.Scale;
		handle.MinDistance = attenuation.InnerRadius * UnrealSpace.Scale;
		if ( !FalloffCurves.TryGetValue( attenuation, out var curve ) )
		{
			var frames = new List<Curve.Frame>();
			if ( attenuation.InnerRadius > 0 )
				frames.Add( new( 0, attenuation.Gain( 0 ) ) { Mode = Curve.HandleMode.Linear } );
			const int samples = 64;
			for ( int i = 0; i <= samples; i++ )
			{
				var cm = attenuation.InnerRadius + attenuation.FalloffDistance * i / samples;
				var gain = i == samples ? 0 : attenuation.Gain( cm );
				frames.Add( new( cm / attenuation.OuterRadius, gain ) { Mode = Curve.HandleMode.Linear } );
			}
			FalloffCurves[attenuation] = curve = new Curve( frames.ToArray() );
		}
		handle.Falloff = curve;
	}

	// ---------------------------------------------------------------- ambience

	static readonly Dictionary<string, (string Sound, float Volume)> Hums = new()
	{
		// AudioComponent defaults in /Game/test/analogDScreenTest.
		["Coordinates"] = ("hum_coords", 1.5f), ["Download"] = ("hum_download", .3f), ["Playback"] = ("hum_playback", .3f),
	};

	readonly Dictionary<GameObject, SoundHandle> hums = new();
	SoundHandle forest, forestNight, river;
	float forestLevel, forestNightLevel, riverLevel, nextScan;
	Vector3 riverAt;
	bool outside, riverNear;
	/// <summary>The map's large water volumes, gathered once (they're static scenery) instead of every scan.</summary>
	List<BoxCollider> rivers;

	protected override void OnStart()
	{
		VotvShared.PlaySound ??= ( sound, position, volume, pitch ) => Play( sound, position, volume, pitch );
		// Every machine has a VotvAudio, so the host makes the networked gameplay systems here (clients get them in the snapshot).
		if ( Networking.IsHost && !Scene.IsEditor ) VotvWorldSync.SpawnSystems( Scene );
	}

	protected override void OnUpdate()
	{
		foreach ( var (handle, gain) in LoopVolumes )
		{
			if ( handle.IsStopped ) LoopVolumes.Remove( handle );
			else handle.Volume = gain.Source * gain.Authored * Slider( gain.Bus );
		}
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;
		var eye = camera.WorldPosition;
		if ( (nextScan -= Time.Delta) <= 0 )
		{
			nextScan = .5f;
			Scan( eye );
		}
		var ambience = !VotvDayNight.LocalDream;
		// indoorAmbienceMaster_C (volume=1, affectOutdoorVolume=True): on maps with ambience zones, anything outside a zone
		// is outdoors (so walking under pine trees keeps forest ambience); maps without zones fall back to the open-sky check.
		var outdoors = VotvAmbienceZone.HasZones( Scene ) ? !VotvAmbienceZone.Indoors : outside;
		var hour = (VotvDayNight.Find( Scene )?.TimeOfDay ?? .5f) * 24f;
		var dayWeight = hour < 5f ? 0f : hour < 7f ? (hour - 5f) * .5f : hour < 18f ? 1f : hour < 20f ? 1f - (hour - 18f) * .5f : 0f;
		forestLevel = forestLevel.Approach( outdoors ? dayWeight : 0f, Time.Delta * .5f );
		if ( ambience && forestLevel > .005f )
		{
			forest ??= Loop( "forest", eye, 0, spatial: false );
			SetLoopVolume( forest, forestLevel );
		}
		else Stop( ref forest );
		forestNightLevel = forestNightLevel.Approach( outdoors ? 1f - dayWeight : 0f, Time.Delta * .5f );
		if ( ambience && forestNightLevel > .005f )
		{
			forestNight ??= Loop( "forest_night", eye, 0, spatial: false );
			SetLoopVolume( forestNight, forestNightLevel );
		}
		else Stop( ref forestNight );
		// Rooms (ambience zones or a roof overhead) shut the river out; wading a puddle still splashes (VotvMovement footsteps).
		riverLevel = riverLevel.Approach( riverNear && outdoors ? .5f : 0f, Time.Delta * .5f );
		if ( ambience && riverLevel > .005f )
		{
			river ??= Loop( "river", riverAt, 0, 1500, channel: Channel.Ambience );
			if ( river != null ) { river.Position = riverAt; SetLoopVolume( river, riverLevel ); }
		}
		else Stop( ref river );
		foreach ( var (go, handle) in hums )
		{
			if ( handle == null || !go.IsValid() ) continue;
			var st = go.GetComponent<VotvComputer>()?.Station ?? "";
			if ( Hums.TryGetValue( st, out var info ) ) SetLoopVolume( handle, ambience ? info.Volume : 0 );
		}
	}

	void Scan( Vector3 eye )
	{
		var receiver = Scene.GetAllComponents<VotvReceiver>().FirstOrDefault();
		var desk = receiver?.Desk ?? VotvReceiver.EmptyDesk;
		var live = new HashSet<GameObject>();
		var humRange = Mount is { } mount ? SoundProperties.Attenuation( mount.Pak, SmallAttenuation )?.OuterRadius * UnrealSpace.Scale ?? 500 : 500;
		foreach ( var computer in Scene.GetAllComponents<VotvComputer>() )
		{
			var at = computer.WorldPosition - Vector3.Up * (25 * UnrealSpace.Scale);
			var near = at.Distance( eye ) < humRange;
			if ( !Hums.TryGetValue( computer.Station ?? "", out var hum ) || !near || !VotvScreens.Powered( computer.Station, desk ) ) continue;
			live.Add( computer.GameObject );
			if ( !hums.TryGetValue( computer.GameObject, out var handle ) || handle == null || handle.IsStopped )
				hums[computer.GameObject] = Loop( hum.Sound, at, hum.Volume, 500, attenuation: SmallAttenuation );
		}
		foreach ( var gone in hums.Keys.Where( k => !live.Contains( k ) ).ToList() )
		{
			hums[gone]?.Stop();
			hums.Remove( gone );
		}

		// Open sky above the camera means outdoors (tall base ceilings and the cave both block it).
		var up = Scene.Trace.Ray( eye, eye + Vector3.Up * 4000 ).IgnoreGameObjectHierarchy( Scene.Camera.GameObject ).Run();
		outside = !up.Hit;

		// River: loop at the nearest point of the nearest large natural water volume. Only plain waterVolume_C (VotvMap names
		// them "{class} {name}"): the basement flooder under the base, the shower pool, sludge and blood stay quiet.
		var best = float.MaxValue;
		if ( rivers is null || rivers.Any( w => !w.IsValid() ) )
			rivers = Scene.GetAllComponents<BoxCollider>().Where( w => w.GameObject.Tags.Has( "water" )
				&& w.GameObject.Name.StartsWith( "waterVolume_C ", StringComparison.Ordinal )
				&& MathF.Max( (w.Scale * w.WorldScale).x, (w.Scale * w.WorldScale).y ) >= 400 ).ToList(); // ponds and tanks stay quiet
		foreach ( var water in rivers )
		{
			var local = water.WorldTransform.PointToLocal( eye ) - water.Center;
			var half = water.Scale / 2;
			var clamped = new Vector3( Math.Clamp( local.x, -half.x, half.x ), Math.Clamp( local.y, -half.y, half.y ), Math.Clamp( local.z, -half.z, half.z ) );
			var point = water.WorldTransform.PointToWorld( clamped + water.Center );
			var d = point.Distance( eye );
			if ( d < best ) { best = d; riverAt = point; }
		}
		riverNear = best < 1500;
	}

	static void Stop( ref SoundHandle handle )
	{
		handle?.Stop();
		handle = null;
	}

	void StopAll()
	{
		foreach ( var h in hums.Values ) h?.Stop();
		hums.Clear();
		Stop( ref forest );
		Stop( ref forestNight );
		Stop( ref river );
		forestLevel = forestNightLevel = riverLevel = 0;
	}

	protected override void OnDisabled() => StopAll();
	protected override void OnDestroy() => StopAll();
}
