using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvDayNight : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// The host's clock and coop rules: time of day (driving the map's sun, sky and ambient light on every machine) and the
/// admin switches for damage, hunger and tiredness that <see cref="VotvSurvival"/> and <see cref="VotvEffects"/> read.
/// Lives on the map's Environment object; only the host advances or changes it (<c>Request*</c>).
/// </summary>
/// <remarks>
/// Never toggles a light's Enabled: VotvCaveGenerator switches the sun, ambient and sky off underground and back on, so
/// only their colours and the sun's angle are driven here, plus the tints of VotvMap's ambient probes.
/// </remarks>
[Title( "VotV Day/Night" ), Category( "Voices of the Void" ), Icon( "brightness_4" )]
public sealed partial class VotvDayNight : Component
{
	/// <summary>daynightCycle.maxTime: a VotV day is 4500 clock-seconds (75 real minutes at Normal difficulty).</summary>
	public const float DayLengthSeconds = 4500f;

	/// <summary>mainGamemode sleep: SetGlobalTimeDilation(20) while every player is in bed.</summary>
	public const float SleepDilation = 20f;

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	/// <summary>0 midnight, 0.25 06:00, 0.5 noon, 0.75 18:00. Starts at 08:00 morning daylight on Day 0.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float TimeOfDay { get; set; } = 8f / 24f;
	/// <summary>saveSlot.savedtime.Z: a new game starts on Day 0 at 00:00.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int DayNumber { get; set; } = 0;
	/// <summary>The clock's speed multiplier (1, up to 20 while every player sleeps), eased so the jump is smooth.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float TimeScale { get; set; } = 1;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool DayNightEnabled { get; set; } = true;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool DamageEnabled { get; set; } = true;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool HungerEnabled { get; set; } = true;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool TirednessEnabled { get; set; } = true;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool NightmaresEnabled { get; set; } = true;
	/// <summary>Sky curve preset: 0 Summer, 1 Autumn, 2 Red/BadSun (sampled directly from pak CurveLinearColor assets).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int Season { get; set; } = 0;
#pragma warning restore CS0618

	static VotvDayNight current;

	/// <summary>True on the local machine while the local player is inside a nightmare dream pocket.</summary>
	internal static bool LocalDream;

	/// <summary>Outdoor sleep camera pose from the map's sleepCam CameraActor (untitled_1: UE 1791,521,6265 rot 30,170,0).</summary>
	[Property] public bool HasSleepCam { get; set; }
	[Property] public Vector3 SleepCamPosition { get; set; }
	[Property] public Rotation SleepCamRotation { get; set; } = Rotation.Identity;
	[Property] public float SleepCamFov { get; set; } = 120f;

	/// <summary>The scene's clock, or null (sub-maps without one play by the default rules).</summary>
	public static VotvDayNight Find( Scene scene )
	{
		if ( current.IsValid() && current.Scene == scene ) return current;
		return current = scene.IsValid() ? scene.GetAllComponents<VotvDayNight>().FirstOrDefault() : null;
	}

	public static bool Damage( Scene scene ) => Find( scene )?.DamageEnabled ?? true;
	public static bool Hunger( Scene scene ) => Find( scene )?.HungerEnabled ?? true;
	public static bool Tiredness( Scene scene ) => Find( scene )?.TirednessEnabled ?? true;
	public static bool Nightmares( Scene scene ) => Find( scene )?.NightmaresEnabled ?? true;

	/// <summary>
	/// daynightCycle.sun_height (offsets 14325-14597): (1 - dot(sun forward, up)) / 2, i.e. (1 + sin elevation) / 2 of the
	/// same sun arc <see cref="Apply"/> draws: 0 at midnight, 0.5 at 06:00 and 18:00, 1 at noon.
	/// </summary>
	public float SunHeight => (1 + MathF.Sin( (TimeOfDay - .25f) * MathF.PI * 2 )) / 2;

	/// <summary>VotV's night test, NearlyEqual(sun_height, 0, 0.5) (antibreatherSPawner offset 81): the sun is at or below the horizon.</summary>
	public bool IsNight => SunHeight <= .5f;

	/// <summary>"HH:MM" of <see cref="TimeOfDay"/>.</summary>
	public string Clock
	{
		get
		{
			var minutes = (int)(TimeOfDay * 1440) % 1440;
			return $"{minutes / 60:00}:{minutes % 60:00}";
		}
	}

	static readonly string[] Weekdays = { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" };

	/// <summary>updateWeekDay: <c>Z % 7</c> (inferred: weekday 0 is Monday; only "Z % 7 == 0" is read in VotV).</summary>
	public string Weekday => Weekdays[Math.Max( 0, DayNumber ) % 7];

	/// <summary>The Day Tracker line: "Day N · Weekday · HH:MM".</summary>
	public string Tracker => $"Day {DayNumber} · {Weekday} · {Clock}";

	/// <summary>Whether this machine may change the rules: the host, or anyone offline.</summary>
	public static bool CanAdmin => !Networking.IsActive || Networking.IsHost;

	internal void RestoreClock( int day, float time )
	{
		if ( !Networking.IsHost ) return;
		DayNumber = lastDay = day;
		TimeOfDay = Math.Clamp( time, 0f, .999999f );
		lastHour = (int)(TimeOfDay * 24);
	}

	DirectionalLight sun;
	SkyBox2D sky;
	Color sunColor, skyTint;
	float baseYaw;
	bool captured;
	/// <summary>VotvMap's ambient probes by layer (priority 0 outdoor, 10 base rooms, 20 underground).</summary>
	readonly List<EnvmapProbe> outdoor = new(), indoor = new(), underground = new();
	/// <summary>0 while the camera is underground (no sun cascades leak into the basement), 1 elsewhere.</summary>
	float sunFade = 1;
	static Texture white;

	/// <summary>1 outdoors, 0 once the camera is underground (VotvWeather drops its fog with it).</summary>
	internal float SunFade => sunFade;

	/// <summary>Whether this scene is the main map with the Alpha base, so <see cref="VotvZones"/> apply.</summary>
	internal bool HasBase => underground.Count > 0;

	Func<(int Day, float Hour, float DayLength)> clockHook;
	int lastDay = -1, lastHour = -1;
	readonly HashSet<Guid> sleepers = new();

	protected override void OnEnabled()
	{
		current = this;
		VotvShared.DayClock = clockHook = () => (DayNumber, TimeOfDay * 24f, DayLengthSeconds);
	}

	protected override void OnDisabled()
	{
		if ( current == this ) current = null;
		if ( VotvShared.DayClock == clockHook ) VotvShared.DayClock = null;
	}

	void Capture()
	{
		captured = true;
		sun = Components.Get<DirectionalLight>( FindMode.EverythingInSelfAndDescendants );
		sky = Components.Get<SkyBox2D>( FindMode.EverythingInSelfAndDescendants );
		if ( sun.IsValid() ) (sunColor, baseYaw, sun.SkyColor) = (sun.LightColor, sun.WorldRotation.Yaw(), Color.Transparent);
		if ( sky.IsValid() ) skyTint = sky.Tint;
		// One constant white cube (built here: the serialized scene can't hold a runtime texture) tinted per layer, so
		// diffuse and specular ambient are both a flat colour and the sky never shows indoors.
		white ??= Texture.CreateCube( 1, 1 ).WithData( Enumerable.Repeat( (byte)255, 6 * 4 ).ToArray() ).Finish();
		foreach ( var probe in Components.GetAll<EnvmapProbe>( FindMode.EverythingInSelfAndDescendants ) )
		{
			if ( probe.Mode != EnvmapProbe.EnvmapProbeMode.CustomTexture ) continue;
			probe.Texture = white;
			(probe.Priority >= 20 ? underground : probe.Priority >= 10 ? indoor : outdoor).Add( probe );
		}
	}

	protected override void OnUpdate()
	{
		if ( Scene.IsEditor ) return;
		if ( Networking.IsHost )
		{
			var scale = TickScale();
			if ( DayNightEnabled )
			{
				var time = TimeOfDay + Time.Delta * scale / DayLengthSeconds;
				if ( time >= 1 )
				{
					time -= 1;
					DayNumber++;
				}
				TimeOfDay = time;
			}
			FireClockEvents();
		}
		if ( !captured ) Capture();
		Apply();
	}

	/// <summary>Eases <see cref="TimeScale"/> to 20 while every connected player sleeps, else 1.</summary>
	float TickScale()
	{
		var players = Networking.IsActive ? Connection.All.Count : 1;
		sleepers.RemoveWhere( id => id != Guid.Empty && Networking.IsActive && Connection.Find( id ) is null );
		var target = players > 0 && sleepers.Count >= players ? SleepDilation : 1f;
		var next = TimeScale.Approach( target, Time.Delta * SleepDilation );
		if ( next != TimeScale ) TimeScale = next;
		return next;
	}

	/// <summary>saveSlot.settime: the host announces each new day (00:00 rollover) and each new integer hour.</summary>
	void FireClockEvents()
	{
		var hour = Math.Clamp( (int)(TimeOfDay * 24), 0, 23 );
		if ( lastDay < 0 ) (lastDay, lastHour) = (DayNumber, hour);
		if ( DayNumber != lastDay ) { if ( DayNumber > lastDay ) VotvShared.OnNewDay?.Invoke( DayNumber ); lastDay = DayNumber; }
		if ( hour != lastHour ) { lastHour = hour; VotvShared.OnHourChanged?.Invoke( DayNumber, hour ); }
	}

	static float Smooth( float x, float from, float to )
	{
		var t = Math.Clamp( (x - from) / (to - from), 0, 1 );
		return t * t * (3 - 2 * t);
	}

	static readonly (string Sun, string Sky, string Amb)[] SeasonCurvePaths =
	{
		("/Game/materials/curves/sky_summer/skyCurve_sun_summer", "/Game/materials/curves/sky_summer/skyCurve_top_summer", "/Game/materials/curves/sky_summer/skyCurve_amb_summer"),
		("/Game/materials/curves/sky_autumn/skyCurve_sun_autumn", "/Game/materials/curves/sky_autumn/skyCurve_top_autumn", "/Game/materials/curves/sky_autumn/skyCurve_amb_autumn"),
		("/Game/materials/curves/sky_summer/skyCurve_sun_summer", "/Game/materials/curves/skyCurve_top_red", "/Game/materials/curves/skyCurve_amb_red"),
	};

	Unreal.LinearColorCurve sunCurve, skyCurve, ambCurve;
	int loadedSeason = -1;

	void EnsureCurves()
	{
		var s = Math.Clamp( Season, 0, SeasonCurvePaths.Length - 1 );
		if ( loadedSeason == s ) return;
		loadedSeason = s;
		var pak = (Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount)?.Pak;
		if ( pak == null ) return;
		var p = SeasonCurvePaths[s];
		sunCurve = Unreal.CurveReader.TryReadColor( pak, p.Sun );
		skyCurve = Unreal.CurveReader.TryReadColor( pak, p.Sky );
		ambCurve = Unreal.CurveReader.TryReadColor( pak, p.Amb );
	}

	static Color EvalCurve( Unreal.LinearColorCurve curve, float t, Color fallback )
	{
		if ( curve == null ) return fallback;
		var (r, g, b, _) = curve.Evaluate( Math.Clamp( t, 0f, 1f ) );
		return new Color( Math.Clamp( r, 0f, 4f ), Math.Clamp( g, 0f, 4f ), Math.Clamp( b, 0f, 4f ) );
	}

	[ConCmd( "votv_season" )]
	public static void SeasonCommand( int season = 0 )
	{
		if ( !CanAdmin || Find( Game.ActiveScene ) is not { } dn ) return;
		dn.Season = Math.Clamp( season, 0, 2 );
		string[] names = { "Summer", "Autumn", "Red Sky" };
		VotvShared.ShowToast( $"Sky curve season: {names[dn.Season]}" );
	}

	/// <summary>Sun arc, then a moon once it's down: sampled from VotV's real CurveLinearColor sky curves.</summary>
	void Apply()
	{
		EnsureCurves();
		// -1 at midnight, 0 at 06:00 and 18:00, 1 at noon.
		var height = SunHeight * 2 - 1;
		var sunT = Math.Clamp( height, 0f, 1f );
		var day = Smooth( height, -.15f, .3f );
		var warm = 1 - Smooth( height, 0, .4f );
		var fallbackTint = Color.Lerp( Color.White, new Color( 1f, .55f, .3f ), warm * .8f );
		var tint = EvalCurve( sunCurve, sunT, fallbackTint );
		if ( Season == 2 ) tint *= new Color( 1.2f, .45f, .35f );
		var yaw = baseYaw + (TimeOfDay - .5f) * 360;

		// VotvWeather: rain/fog dim the sun to x0.05, fog dims the outdoor ambient and sky by 1/(5*density+1), lightning flashes everything.
		var weather = VotvWeather.Find( Scene );
		var overcast = weather.IsValid() ? MathF.Max( weather.Rain, weather.FogLevel ) : 0f;
		var haze = 1f / ((weather.IsValid() ? weather.Density : 0f) * 5f + 1f);
		var flash = weather.IsValid() ? 1f + weather.Flash * 8f : 1f;
		var dim = Lerp( 1f, .05f, MathF.Min( 1, overcast ) ) * flash;

		if ( LocalDream )
		{
			if ( sun.IsValid() ) sun.LightColor = Color.Black;
			Tint( outdoor, Color.Black );
			Tint( indoor, Color.Black );
			Tint( underground, Color.Black );
			if ( sky.IsValid() ) sky.Tint = Color.Black;
			return;
		}
		if ( sun.IsValid() )
		{
			if ( height >= 0 )
			{
				sun.WorldRotation = Rotation.From( MathF.Max( 2, 60 * height ), yaw, 0 );
				sun.LightColor = sunColor * tint * Smooth( height, 0, .15f );
			}
			else
			{
				// The moon rides opposite the sun, never brighter than a faint blue.
				sun.WorldRotation = Rotation.From( MathF.Max( 15, 55 * -height ), yaw + 180, 0 );
				sun.LightColor = new Color( .18f, .22f, .34f ) * Smooth( -height, 0, .25f );
			}
			// Underground (basement, freezer, sub-basement, wine cellar; not the open bunker) the sun fades out over 0.3 s,
			// so no cascade gap lets it in.
			var camera = Scene.Camera;
			var below = HasBase && camera.IsValid() && VotvZones.In( VotvZones.Underground, camera.WorldPosition );
			sunFade = below ? MathF.Max( 0, sunFade - Time.Delta / .3f ) : MathF.Min( 1, sunFade + Time.Delta / .3f );
			sun.LightColor *= dim * sunFade;
		}
		// Per-surface ambient (docs/audit-player-lighting.md §2.4) modulated by VotV's skyCurve_amb_* curves.
		var ambSample = EvalCurve( ambCurve, sunT, new Color( .6f, .8f, 1f ) );
		var ambNorm = new Color( Math.Clamp( ambSample.r, .15f, 1.4f ), Math.Clamp( ambSample.g, .15f, 1.4f ), Math.Clamp( ambSample.b, .15f, 1.4f ) );
		Tint( outdoor, Color.Lerp( new Color( .035f, .045f, .08f ), new Color( .24f, .32f, .39f ) * ambNorm, day ) * (haze * flash) );
		Tint( indoor, Color.Lerp( new Color( .004f, .005f, .008f ), new Color( .035f, .045f, .055f ) * ambNorm, day ) );
		Tint( underground, new Color( .0015f, .0018f, .0022f ) );
		if ( sky.IsValid() )
		{
			var skyCurveColor = EvalCurve( skyCurve, sunT, skyTint * Color.Lerp( Color.White, new Color( 1f, .7f, .55f ), warm * .7f ) );
			var clear = Color.Lerp( new Color( .05f, .06f, .1f ), skyCurveColor, day );
			var grey = clear.r * .3f + clear.g * .59f + clear.b * .11f;
			// Rain greys the sky toward its luma; fog dims it like the ambient.
			sky.Tint = Color.Lerp( clear, new Color( grey, grey, grey ), weather.IsValid() ? weather.Rain * .7f : 0 ) * (haze * flash);
		}
	}

	static float Lerp( float a, float b, float t ) => a + (b - a) * t;

	/// <summary>Sets a probe layer's tint, only on a change over ~1% so the probes aren't rebuilt every frame.</summary>
	static void Tint( List<EnvmapProbe> probes, Color color )
	{
		foreach ( var probe in probes )
		{
			if ( !probe.IsValid() ) continue;
			var old = probe.TintColor;
			var change = MathF.Max( MathF.Abs( old.r - color.r ), MathF.Max( MathF.Abs( old.g - color.g ), MathF.Abs( old.b - color.b ) ) );
			if ( change > MathF.Max( .0002f, MathF.Max( color.r, MathF.Max( color.g, color.b ) ) * .01f ) ) probe.TintColor = color;
		}
	}

	// ---------------------------------------------------------------- host requests

#if VOTV_TRUSTED
	// The standalone DLL has no RPC source rewriter: build the WrappedMethod it would (as VotvWorldSync.Relay does).
	static readonly Attribute[] ToHost = { new Rpc.HostAttribute() };
	static readonly Attribute[] FromHost = { new Rpc.BroadcastAttribute( NetFlags.HostOnly | NetFlags.Reliable ) };

	bool Relay( string method, Attribute[] attributes, Action resume, params object[] args )
	{
		var description = Game.TypeLibrary.GetType<VotvDayNight>()?.GetMethod( method );
		if ( description == null ) return false;
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = description.Identity, MethodName = method, TypeName = typeof( VotvDayNight ).FullName,
			Attributes = attributes, Resume = resume
		};
		__rpc_Wrapper( in wrapped, args );
		return true;
	}
#endif

	/// <summary>Host only: the host itself, or nobody at all offline.</summary>
	internal static bool FromHostCaller => Networking.IsHost && (Rpc.Caller is null || Rpc.Caller == Connection.Local || Rpc.Caller.IsHost);

	[Rpc.Host]
	public void RequestSetDayNight( bool enabled )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestSetDayNight ), ToHost, () => HostSet( () => DayNightEnabled = enabled ), enabled ) ) return;
#endif
		HostSet( () => DayNightEnabled = enabled );
	}

	[Rpc.Host]
	public void RequestSetTime( float timeOfDay )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestSetTime ), ToHost, () => HostSetTime( timeOfDay ), timeOfDay ) ) return;
#endif
		HostSetTime( timeOfDay );
	}

	[Rpc.Host]
	public void RequestSetDamage( bool enabled )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestSetDamage ), ToHost, () => HostSet( () => DamageEnabled = enabled ), enabled ) ) return;
#endif
		HostSet( () => DamageEnabled = enabled );
	}

	[Rpc.Host]
	public void RequestSetHunger( bool enabled )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestSetHunger ), ToHost, () => HostSet( () => HungerEnabled = enabled ), enabled ) ) return;
#endif
		HostSet( () => HungerEnabled = enabled );
	}

	[Rpc.Host]
	public void RequestSetTiredness( bool enabled )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestSetTiredness ), ToHost, () => HostSet( () => TirednessEnabled = enabled ), enabled ) ) return;
#endif
		HostSet( () => TirednessEnabled = enabled );
	}

	[Rpc.Host]
	public void RequestSetNightmares( bool enabled )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestSetNightmares ), ToHost, () => HostSet( () => NightmaresEnabled = enabled ), enabled ) ) return;
#endif
		HostSet( () => NightmaresEnabled = enabled );
	}

	/// <summary>A player's bed state; when every player sleeps the clock runs <see cref="SleepDilation"/> times faster.</summary>
	[Rpc.Host]
	public void RequestSleeping( bool asleep )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestSleeping ), ToHost, () => HostSleeping( asleep ), asleep ) ) return;
#endif
		HostSleeping( asleep );
	}

	void HostSleeping( bool asleep )
	{
		if ( !Networking.IsHost ) return;
		var id = Rpc.Caller?.Id ?? Guid.Empty;
		if ( asleep ) sleepers.Add( id );
		else sleepers.Remove( id );
	}

	static void HostSet( Action change )
	{
		if ( FromHostCaller ) change();
	}

	void HostSetTime( float timeOfDay )
	{
		if ( !FromHostCaller || !float.IsFinite( timeOfDay ) ) return;
		var wrapped = timeOfDay - MathF.Floor( timeOfDay );
		// Stepping past midnight either way moves the day count with it.
		DayNumber = Math.Max( 0, DayNumber + (int)MathF.Floor( timeOfDay ) );
		TimeOfDay = wrapped;
	}

	/// <summary>Host: heals (and with <paramref name="clearEffects"/>, cures) every player; each machine fixes its own.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void RestoreEveryone( bool clearEffects )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RestoreEveryone ), FromHost, () => Restored?.Invoke( clearEffects ), clearEffects ) ) return;
#endif
		Restored?.Invoke( clearEffects );
	}

	/// <summary>The local player system's handler for <see cref="RestoreEveryone"/>.</summary>
	internal static Action<bool> Restored;
}

/// <summary>
/// The Alpha base's rooms on untitled_1, s&box inches (docs/audit-player-lighting.md §2.3: shell AABBs, walls included;
/// shrink about 6 in for lighting bounds). Basement floor ~2265, ground floor ~2453.
/// </summary>
static class VotvZones
{
	static BBox B( float x0, float y0, float z0, float x1, float y1, float z1 ) => new( new Vector3( x0, y0, z0 ), new Vector3( x1, y1, z1 ) );

	/// <summary>Above-ground rooms: garage; entrance/security/lobby; bottom hall/breakroom/storage; signal room; server room; upper floor (two).</summary>
	public static readonly BBox[] Base =
	{
		B( -964.6f, -610.2f, 2452.8f, -551.2f, 50.8f, 2768.1f ), B( -574.8f, -502.0f, 2452.8f, 89.4f, 40.9f, 2574.4f ),
		B( -864.6f, -1225.2f, 2453.5f, -343.7f, -194.1f, 2583.9f ), B( -374.0f, -985.0f, 2453.1f, 199.6f, -452.8f, 2644.1f ),
		B( -375.6f, -1239.8f, 2453.1f, 100.0f, -965.4f, 2653.1f ), B( -610.2f, -433.1f, 2583.9f, -141.7f, 19.7f, 2797.2f ),
		B( -951.6f, -1274.0f, 2583.9f, -324.8f, -409.8f, 2805.9f ),
	};

	/// <summary>Basement, freezer, sub-basement, wine cellar and the stair shaft below the ground floor (Zmax 2448 captures basement ceiling lamps like ceilingLamp20 at 2426.4 while staying below the 2452.8 ground floor).</summary>
	public static readonly BBox[] Underground =
	{
		B( -888.6f, -1242.1f, 2169.3f, -237.4f, -730.3f, 2448.0f ), B( -521.3f, -753.1f, 2261.0f, -221.3f, -390.2f, 2448.0f ),
		B( -247.6f, -1214.6f, 2063.4f, 135.8f, -412.6f, 2448.0f ), B( -1080.7f, -1076.4f, 2075.2f, -243.7f, 119.7f, 2324.4f ),
		B( -865.7f, -1217.3f, 2263.4f, -613.0f, -942.5f, 2448.0f ),
	};

	/// <summary>The alpha bunker: underground, but its entrance is open to the outside.</summary>
	public static readonly BBox Bunker = B( 645.7f, -1629.1f, 2261.8f, 992.1f, -1181.1f, 2360.2f );

	/// <summary>base3stairs_stairs, basement to the upper floor: both levels are visible from it.</summary>
	public static readonly BBox Stairwell = B( -865.7f, -1217.3f, 2263.4f, -613.0f, -942.5f, 2701.2f );

	public enum Zone { Outdoor, Base, Underground, Stairwell }

	public static bool In( BBox[] boxes, Vector3 p )
	{
		foreach ( var box in boxes ) if ( box.Contains( p ) ) return true;
		return false;
	}

	/// <summary>Where a light is: underground first, then the base rooms (bunker included), else outdoors.</summary>
	public static Zone OfLight( Vector3 p ) => In( Underground, p ) ? Zone.Underground : In( Base, p ) || Bunker.Contains( p ) || Stairwell.Contains( p ) ? Zone.Base : Zone.Outdoor;

	/// <summary>Where the camera is: the stairwell sees both levels, so it wins.</summary>
	public static Zone OfCamera( Vector3 p ) => Stairwell.Contains( p ) ? Zone.Stairwell : OfLight( p );
}
