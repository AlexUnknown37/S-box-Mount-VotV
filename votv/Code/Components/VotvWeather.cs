using System;
using System.Collections.Generic;
using Sandbox.UI;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvWeather : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// 0.9.0n weather (docs/spec-cctv-towers-weather.md §3): daynightCycle's rain roll (every 300-600 s, 10 %; stop checks every
/// 60-120 s; 120 s fade), the weatherFogController / superFog events, the church's storm lightning and the always-on gusty
/// wind. The host runs every timer; clients read the synced values and apply fog, audio and the lightning flash locally.
/// Lives next to <see cref="VotvDayNight"/>, which reads <see cref="Rain"/>, <see cref="FogLevel"/>, <see cref="Density"/> and <see cref="Flash"/>.
/// </summary>
/// <remarks>
/// Rain and snow render as camera-following 3D sprite streaks/flakes with per-column overhead roof traces so precipitation
/// stays outside the Alpha base, bunker and caves. Lightning draws a 3D forked bolt, checks baseLightningRod_2 (module 20),
/// and applies explosion impulse, player ignition, dish/transformer damage and sand fulgurites.
/// </remarks>
[Title( "VotV Weather" ), Category( "Voices of the Void" ), Icon( "thunderstorm" )]
public sealed partial class VotvWeather : Component
{
#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	/// <summary>daynightCycle.isRaining: the target the envelope ramps toward.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool RainTarget { get; set; }
	/// <summary>daynightCycle.rain 0..1, synced in ~1 % steps; clients also ramp it themselves.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float RainLevel { get; set; }
	/// <summary>rainStrength 0.5..3.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float RainStrength { get; set; } = .5f;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float LightningChance { get; set; } = .0125f;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float RainWind { get; set; } = 1;
	/// <summary>thickFog, written by the fog controllers (0..~2), synced in 0.01 steps.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float FogLevel { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool SnowEnabled { get; set; }
	/// <summary>outsideChurch.superstorm: a strike roll every 0.2 s while it rains hard.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Superstorm { get; set; }
#pragma warning restore CS0618

	static VotvWeather current;
	public static VotvWeather Find( Scene scene )
	{
		if ( current.IsValid() && current.Scene == scene ) return current;
		return current = scene.IsValid() ? scene.GetAllComponents<VotvWeather>().FirstOrDefault() : null;
	}

	float rain;
	/// <summary>Local rain envelope 0..1.</summary>
	public float Rain => rain;

	/// <summary>mainGamemode finalFogDensity: clear 0.03, up to ~0.5 in a full storm, ~0.9 in thick fog.</summary>
	public float Density
	{
		get
		{
			var fog = FogLevel;
			var wet = MathF.Max( Lerp( .03f, RainStrength / 10 + .05f, rain ) * Lerp( 1, 15, fog ), Lerp( 0, RainStrength / 10 + .2f, rain * rain * rain ) );
			return wet;
		}
	}

	/// <summary>Wind gust 0..~5 (directionalWind.intensity), used by the wind loop.</summary>
	public float WindIntensity { get; private set; }

	/// <summary>Lightning sky flash 0..1 (the strike light's lerp(1,10,a^3) curve), read by <see cref="VotvDayNight"/>.</summary>
	public float Flash => flashAmount * MathF.Pow( MathF.Max( 0, 1 - sinceFlash ), 3 );

	static float Lerp( float a, float b, float t ) => a + (b - a) * t;

	// ---------------------------------------------------------------- host timers

	TimeUntil rainRoll, stopCheck, fogRoll, superFogRoll, strikeTimer, gust;
	float deactivateChance = .25f;
	// the fog controller in flight (weatherFogController_C / superFog_C)
	bool fogActive, fogSuper;
	float fogAlpha, fogDuration = 10, fogPhase = 100, fogStrength = 1, fogTime;

	Func<float> rainHook;

	protected override void OnEnabled()
	{
		current = this;
		VotvShared.WeatherRain = rainHook = () => RainLevel;
	}

	protected override void OnDisabled()
	{
		if ( current == this ) current = null;
		if ( VotvShared.WeatherRain == rainHook ) VotvShared.WeatherRain = null;
		rainLoop?.Stop();
		windLoop?.Stop();
		(rainLoop, windLoop) = (null, null);
		if ( fog.IsValid() ) fog.FogEnabled = false;
		if ( strikeLight.IsValid() ) { strikeLight.Destroy(); strikeLight = null; }
		if ( boltRoot.IsValid() ) { boltRoot.Destroy(); boltRoot = null; }
		if ( flashObject.IsValid() ) { flashObject.Destroy(); flashObject = null; }
		if ( precipRoot.IsValid() ) { precipRoot.Destroy(); precipRoot = null; }
		drops = null;
	}

	protected override void OnStart()
	{
		if ( Scene.IsEditor ) return;
		rainRoll = Game.Random.Float( 300, 600 );
		fogRoll = Game.Random.Float( 900, 1200 );
		superFogRoll = Game.Random.Float( 1800, 3600 );
		strikeTimer = 20;
		gust = Game.Random.Float( 1, 60 );
		rain = RainLevel;
	}

	protected override void OnUpdate()
	{
		if ( Scene.IsEditor ) return;
		var dt = Time.Delta;
		if ( Networking.IsHost )
		{
			HostTick( dt );
		}
		else
		{
			// Clients ramp the envelope themselves and only snap when the host's value drifts away.
			rain = rain.Approach( RainTarget ? 1 : 0, dt / 120f );
			if ( MathF.Abs( rain - RainLevel ) > .06f ) rain = RainLevel;
		}
		TickWind( dt );
		TickThunder();
		ApplyFog();
		TickPrecip( dt );
		ApplyAudio( dt );
		TickRainClean();
		TickFlashPanel();
	}

	void HostTick( float dt )
	{
		rain = rain.Approach( RainTarget ? 1 : 0, dt / 120f );
		if ( MathF.Abs( rain - RainLevel ) >= .01f || ((rain <= 0 || rain >= 1) && rain != RainLevel) ) RainLevel = rain;

		if ( rainRoll <= 0 )
		{
			rainRoll = Game.Random.Float( 300, 600 );
			if ( Game.Random.Float() < .1f && rain <= 0 && !RainTarget ) CauseRain( true );
		}
		if ( RainTarget && stopCheck <= 0 )
		{
			stopCheck = Game.Random.Float( 60, 120 );
			if ( Game.Random.Float() < deactivateChance ) RainTarget = false;
		}

		if ( fogRoll <= 0 )
		{
			fogRoll = Game.Random.Float( 900, 1200 );
			if ( Game.Random.Float() < .15f ) StartFog( false );
		}
		if ( superFogRoll <= 0 )
		{
			superFogRoll = Game.Random.Float( 1800, 3600 );
			if ( Game.Random.Float() < .05f ) StartFog( true );
		}
		TickFog( dt );

		if ( strikeTimer <= 0 )
		{
			strikeTimer = Superstorm ? .2f : 20f;
			// outsideChurch.truckLightning: only while it really rains.
			if ( rain >= .9f && (Superstorm || Game.Random.Float() < LightningChance) ) FireLightningAtPlayer();
		}
	}

	/// <summary>daynightCycle.causeRain: fresh strength 0.5+2.5r^2, lightning chance, stop chance 0.2-0.3 and wind 1+9r^3.</summary>
	void CauseRain( bool on )
	{
		RainTarget = on;
		if ( !on ) return;
		var r = Game.Random.Float();
		RainStrength = .5f + 2.5f * r * r;
		var l = Game.Random.Float();
		LightningChance = RainStrength / 2 * (.05f + .45f * l * l);
		deactivateChance = Game.Random.Float( .2f, .3f );
		var w = Game.Random.Float();
		RainWind = 1 + 9 * w * w * w;
		stopCheck = Game.Random.Float( 60, 120 );
	}

	/// <summary>spawnFog / superFog_C: a controller that fades thickFog in and out over its duration.</summary>
	void StartFog( bool super )
	{
		if ( fogActive && !super ) return;
		(fogActive, fogSuper, fogAlpha, fogTime) = (true, super, 0, Game.Random.Float( -1000, 1000 ));
		(fogDuration, fogPhase, fogStrength) = super ? (300f, 100f, 1.75f) : (Game.Random.Float( 300, 1200 ), Game.Random.Float( 200, 1000 ), Game.Random.Float( 1, 2 ));
	}

	void TickFog( float dt )
	{
		if ( !fogActive ) return;
		fogTime += dt / fogPhase;
		fogAlpha += dt / fogDuration;
		if ( fogAlpha > 1 ) { fogActive = false; SetFog( 0 ); return; }
		var envelope = MathF.Sin( fogAlpha * MathF.PI );
		if ( fogSuper ) envelope = envelope * envelope * envelope;
		SetFog( (Perlin( fogTime ) + 1) / 2 * fogStrength * envelope );
	}

	void SetFog( float value )
	{
		var rounded = MathF.Round( value, 2 );
		if ( rounded != FogLevel ) FogLevel = rounded;
	}

	/// <summary>Smooth 1D value noise in -1..1 (UE's Perlin1D stand-in; only its slow wander matters).</summary>
	static float Perlin( float x )
	{
		static float Hash( int n ) { n = (n << 13) ^ n; return 1f - ((n * (n * n * 15731 + 789221) + 1376312589) & 0x7fffffff) / 1073741824f; }
		var i = (int)MathF.Floor( x );
		var t = x - i;
		t = t * t * (3 - 2 * t);
		return Lerp( Hash( i ), Hash( i + 1 ), t );
	}

	// ---------------------------------------------------------------- lightning

	/// <summary>baseLightningRod_2 on untitled_1 (UE -250, 2800, 7049 cm); module 20 redirects strikes within 5000 cm XY to +600 cm tip.</summary>
	static readonly Vector3 BaseRod = new( -250f * UnrealSpace.Scale, -2800f * UnrealSpace.Scale, 7049f * UnrealSpace.Scale );

	void FireLightningAtPlayer()
	{
		if ( !Superstorm && Game.Random.Float() >= .15f ) return;
		var players = Scene.GetAllComponents<PlayerController>().ToList();
		if ( players.Count == 0 ) return;
		var player = players[Game.Random.Int( 0, players.Count - 1 )];
		// Spot 0-1 km from the player; the analyzer then picks the best conductor around it.
		var around = player.WorldPosition + Rotation.FromYaw( Game.Random.Float( 0, 360 ) ).Forward * (Game.Random.Float() * 100000 * UnrealSpace.Scale);
		if ( Analyze( around ) is { } hit )
		{
			Strike( hit );
			HostStrikeImpact( hit );
		}
	}

	/// <summary>lightningHeightAnalyzer: 50 downward sphere traces over +-5000 cm, scored by height x conductor multiplier; module 20 redirects near baseLightningRod_2.</summary>
	Vector3? Analyze( Vector3 centre )
	{
		const float Cm = UnrealSpace.Scale;
		if ( VotvShared.HasModule?.Invoke( 20 ) == true && (centre - BaseRod).WithZ( 0 ).Length <= 5000 * Cm )
			return BaseRod + Vector3.Up * 600 * Cm;
		Vector3? best = null;
		float bestScore = 0, chance = 0;
		for ( var i = 0; i < 50; i++ )
		{
			var from = centre + new Vector3( Game.Random.Float( -5000, 5000 ), Game.Random.Float( -5000, 5000 ), 0 ) * Cm + Vector3.Up * 15000 * Cm;
			var tr = Scene.Trace.Sphere( Game.Random.Float( 100, 500 ) * Cm, from, from + Vector3.Down * 30000 * Cm ).Run();
			if ( !tr.Hit ) continue;
			var mult = Conductivity( tr );
			if ( mult <= 0 ) continue;
			var ease = 1 - .5f * MathF.Pow( Game.Random.Float(), 3 );
			var score = tr.HitPosition.z / Cm * mult * ease;
			chance += mult / (50 - i) / 1.5f;
			if ( score > bestScore ) (bestScore, best) = (score, tr.HitPosition + Vector3.Up * 5 * Cm);
		}
		return best is { } hit && Game.Random.Float() < MathF.Min( 1, chance ) ? hit : null;
	}

	/// <summary>Host impact of lightningStrike_C (spec §3.5): explosion push, dish/transformer damage and sand fulgurite spawn.</summary>
	void HostStrikeImpact( Vector3 position )
	{
		if ( !Networking.IsHost ) return;
		const float Cm = UnrealSpace.Scale;
		var radius = 1500 * Cm;
		foreach ( var body in Scene.GetAllComponents<Rigidbody>() )
		{
			if ( !body.IsValid() || !body.MotionEnabled ) continue;
			var delta = body.WorldPosition - position;
			var dist = delta.Length;
			if ( dist > radius || dist < 1f ) continue;
			var push = (delta / dist + Vector3.Up * .5f).Normal * (250 * Cm * (1 - dist / radius) * 2.5f);
			body.Sleeping = false;
			body.Velocity += push;
		}
		var recv = VotvReceiver.Of( Scene );
		if ( recv.IsValid() )
		{
			foreach ( var dish in Scene.GetAllComponents<VotvDish>() )
				if ( dish.IsValid() && (dish.WorldPosition - position).WithZ( 0 ).Length < 900 * Cm )
					recv.StrikeDish( dish.Actor );
			foreach ( var tr in Scene.GetAllComponents<VotvTransformer>() )
				if ( tr.IsValid() && tr.WorldPosition.Distance( position ) < 900 * Cm )
					recv.StrikeTransformer( tr.Index );
		}
		var ground = Scene.Trace.Ray( position + Vector3.Up * 100 * Cm, position + Vector3.Down * 1000 * Cm ).Run();
		if ( ground.Hit && (ground.Surface?.ResourceName ?? "").Contains( "sand", StringComparison.OrdinalIgnoreCase ) )
			VotvShared.SpawnCatalogProp?.Invoke( Game.Random.Float() < .01f ? "radCrystal" : "quartzCrystal", ground.HitPosition + Vector3.Up * 10 * Cm, Rotation.Identity, Vector3.Up * 40 );
	}

	/// <summary>multHeight: characters and ATVs 10, metal surfaces 5, wood / sand 1.5, everything else 0.</summary>
	static float Conductivity( SceneTraceResult tr )
	{
		var go = tr.GameObject;
		if ( go.IsValid() && (go.GetComponentInParent<PlayerController>().IsValid() || go.GetComponentInParent<VotvAtv>().IsValid()) ) return 10;
		var surface = tr.Surface?.ResourceName ?? "";
		if ( surface.Contains( "metal", StringComparison.OrdinalIgnoreCase ) ) return 5;
		if ( surface.Contains( "wood", StringComparison.OrdinalIgnoreCase ) || surface.Contains( "sand", StringComparison.OrdinalIgnoreCase ) ) return 1.5f;
		return 0;
	}

	/// <summary>lightningStrike_C on every machine: flash, delayed thunder, and the 1 s strike light.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void Strike( Vector3 position )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( Strike ), FromHost, () => DoStrike( position ), position ) ) return;
#endif
		DoStrike( position );
	}

	record struct Thunder( TimeUntil At, string Sound, float Volume, float Pitch, Vector3 Where );
	readonly List<Thunder> thunder = new();
	TimeSince sinceFlash = 99;
	float flashAmount;
	GameObject strikeLight, boltRoot;
	TimeUntil strikeLightEnd, boltEnd;
	readonly List<LineRenderer> boltLines = new();

	void DoStrike( Vector3 position )
	{
		const float Cm = UnrealSpace.Scale;
		var eye = Scene.Camera.IsValid() ? Scene.Camera.WorldPosition : position;
		var distanceCm = eye.Distance( position ) / Cm;
		flashAmount = MathF.Pow( 1 - Math.Clamp( distanceCm / 100000f, 0, 1 ), 3 );
		sinceFlash = 0;
		if ( strikeLight.IsValid() ) strikeLight.Destroy();
		strikeLight = new GameObject( true, "Lightning strike" ) { NetworkMode = NetworkMode.Never, WorldPosition = position + Vector3.Up * 40 };
		var light = strikeLight.AddComponent<PointLight>();
		(light.LightColor, light.Radius, light.Shadows) = (new Color( .8f, .85f, 1f ) * 45, 3500 * Cm, false);
		strikeLightEnd = 1;
		SpawnBolt( position );
		// Close strike ignites and nudges the local player (spec §3.5: explosion radius 1500 cm, fireFuel 15).
		var localPlayer = Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => p.IsValid() && !p.IsProxy );
		if ( localPlayer.IsValid() && localPlayer.WorldPosition.Distance( position ) <= 1500 * Cm )
		{
			VotvShared.IgniteLocal?.Invoke( 15f );
			var away = (localPlayer.WorldPosition - position).WithZ( 0 );
			localPlayer.Jump( (away.Length > 1 ? away.Normal : Vector3.Forward) * 240 + Vector3.Up * 150 );
		}
		// The speed of sound (lib.getAudioDistanceDelay): 343 m/s.
		var delay = distanceCm / 100f / 343f;
		var n = Game.Random.Int( 1, 3 );
		var atten = 1f - Math.Clamp( distanceCm / 80000f, 0, .65f );
		thunder.Add( new( delay, $"/Game/audio/effects/lightningHit-0{n}", .5f * atten, 1, position ) );
		thunder.Add( new( delay, $"/Game/audio/effects/lightningPost-0{Game.Random.Int( 1, 3 )}", .4f * atten, Game.Random.Float( .9f, 1 ), eye ) );
		thunder.Add( new( delay, $"/Game/audio/ambience/thunder{Game.Random.Int( 1, 3 )}", .55f * atten, Game.Random.Float( .75f, 1.4f ), eye ) );
	}

	/// <summary>eff_lightningSTrike visual stand-in: jagged sky-to-ground bolt with two forked branches flickering 0.38 s.</summary>
	void SpawnBolt( Vector3 impact )
	{
		if ( boltRoot.IsValid() ) boltRoot.Destroy();
		boltLines.Clear();
		boltRoot = new GameObject( true, "Lightning bolt" ) { NetworkMode = NetworkMode.Never };
		LineRenderer MakeLine( float width, List<Vector3> pts )
		{
			var go = new GameObject( boltRoot, true, "Bolt segment" ) { NetworkMode = NetworkMode.Never };
			var lr = go.AddComponent<LineRenderer>();
			lr.UseVectorPoints = true;
			lr.VectorPoints = pts;
			lr.Color = new Color( .85f, .95f, 1f, 1f );
			lr.Width = width;
			lr.CastShadows = false;
			lr.Lighting = false;
			lr.Opaque = false;
			boltLines.Add( lr );
			return lr;
		}
		const int Segs = 16;
		var top = impact + new Vector3( Game.Random.Float( -1400, 1400 ), Game.Random.Float( -1400, 1400 ), 12000 );
		var main = new List<Vector3>( Segs + 1 );
		for ( var i = 0; i <= Segs; i++ )
		{
			var t = i / (float)Segs;
			var jag = i == 0 || i == Segs ? Vector3.Zero : new Vector3( Game.Random.Float( -280, 280 ), Game.Random.Float( -280, 280 ), 0 );
			main.Add( Vector3.Lerp( impact, top, t ) + jag );
		}
		MakeLine( 26f, main );
		// Two side forks branching downward from the mid-bolt.
		for ( var b = 0; b < 2; b++ )
		{
			var start = main[b == 0 ? 6 : 11];
			var dir = Rotation.FromYaw( Game.Random.Float( 0, 360 ) ).Forward;
			var fork = new List<Vector3>( 6 ) { start };
			var cur = start;
			for ( var j = 1; j <= 5; j++ )
			{
				cur += dir * Game.Random.Float( 160, 360 ) + Vector3.Down * Game.Random.Float( 220, 460 )
					+ new Vector3( Game.Random.Float( -90, 90 ), Game.Random.Float( -90, 90 ), 0 );
				fork.Add( cur );
			}
			MakeLine( 11f, fork );
		}
		boltEnd = .38f;
	}

	void TickThunder()
	{
		for ( var i = thunder.Count - 1; i >= 0; i-- )
		{
			if ( thunder[i].At > 0 ) continue;
			var t = thunder[i];
			thunder.RemoveAt( i );
			var vol = t.Volume * Lerp( 1, .45f, indoorMix );
			VotvAudio.Play( t.Sound, t.Where, vol, Math.Clamp( t.Pitch, .5f, 2.5f ), 100000, channel: VotvAudio.Channel.Weather );
		}
		if ( strikeLight.IsValid() )
		{
			var light = strikeLight.GetComponent<PointLight>();
			if ( light.IsValid() ) light.LightColor = new Color( .8f, .85f, 1f ) * (45 * Flash);
			if ( strikeLightEnd <= 0 ) { strikeLight.Destroy(); strikeLight = null; }
		}
		if ( boltRoot.IsValid() )
		{
			if ( boltEnd <= 0 ) { boltRoot.Destroy(); boltRoot = null; boltLines.Clear(); }
			else
			{
				var frac = Math.Clamp( boltEnd / .38f, 0, 1 );
				var flicker = ((int)(RealTime.Now * 34) % 3 == 0) ? .35f : 1f;
				var col = new Color( .82f, .94f, 1f, frac * flicker );
				foreach ( var lr in boltLines ) if ( lr.IsValid() ) lr.Color = col;
			}
		}
	}

	// A white overlay, (1 - d/100000)^3 strong, fading with the strike light (ui_flashbang).
	GameObject flashObject;
	Panel flashPanel;

	void TickFlashPanel()
	{
		var wanted = Flash * .85f;
		if ( wanted < .01f )
		{
			if ( flashObject.IsValid() ) { flashObject.Destroy(); flashObject = null; }
			return;
		}
		if ( !flashObject.IsValid() )
		{
			flashObject = new GameObject( true, "VotV lightning flash" ) { NetworkMode = NetworkMode.Never };
			var screen = flashObject.AddComponent<ScreenPanel>();
			screen.ZIndex = 90;
			flashPanel = screen.GetPanel().Add.Panel();
			flashPanel.Style.Position = PositionMode.Absolute;
			(flashPanel.Style.Left, flashPanel.Style.Top, flashPanel.Style.Width, flashPanel.Style.Height) = (0, 0, Length.Percent( 100 ), Length.Percent( 100 ));
			flashPanel.Style.BackgroundColor = new Color( .85f, .9f, 1f );
			flashPanel.Style.PointerEvents = PointerEvents.None;
		}
		flashPanel.Style.Opacity = wanted;
	}

	// ---------------------------------------------------------------- wind and audio (per machine)

	float gustMagnitude, gustTarget, indoorMix, roofCheck;
	bool sheltered;
	SoundHandle rainLoop, windLoop;

	/// <summary>directionalWind: a gust target every 1-60 s (bigger the harder it rains) that the wind offset springs toward.</summary>
	void TickWind( float dt )
	{
		if ( gust <= 0 )
		{
			gust = Game.Random.Float( 1, 60 );
			var exponent = Lerp( 4, 2, rain );
			gustTarget = Game.Random.Float( 0, 260 ) * MathF.Pow( Game.Random.Float(), exponent );
		}
		gustMagnitude = Lerp( gustMagnitude, gustTarget, 1 - MathF.Exp( -dt * 1.2f ) );
		WindIntensity = MathF.Max( gustMagnitude - 5, 0 ) / 50f;
	}

	void ApplyAudio( float dt )
	{
		if ( VotvDayNight.LocalDream )
		{
			Loop( ref rainLoop, "/Game/audio/misc/rain", 0, 1, Vector3.Zero );
			Loop( ref windLoop, "/Game/audio/ambience/highwind_loop", 0, 1, Vector3.Zero );
			return;
		}
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;
		var eye = camera.WorldPosition + Vector3.Up * 60;
		if ( (roofCheck -= dt) <= 0 )
		{
			roofCheck = .25f;
			sheltered = VotvAmbienceZone.Indoors
				|| Scene.Trace.Ray( camera.WorldPosition, camera.WorldPosition + Vector3.Up * 4000 )
					.IgnoreGameObjectHierarchy( camera.GameObject ).WithoutTags( "player" ).Run().Hit;
		}
		// smix_rain: indoors or under a roof, rain and wind drop cleanly into the background.
		indoorMix = indoorMix.Approach( sheltered ? 1 : 0, dt * 2 );
		var muffle = Lerp( 1, .22f, indoorMix );

		// rainSnd: scaled to sit comfortably alongside forest ambience (~0.35), never blasting at 1.5x.
		var rainVolume = SnowEnabled ? 0 : Math.Clamp( .18f * rain * rain * rain * MathF.Min( RainStrength, 2f ), 0, .36f ) * muffle;
		Loop( ref rainLoop, "/Game/audio/misc/rain", rainVolume, Lerp( 1.15f, .85f, Math.Clamp( (RainStrength - .5f) / 1.5f, 0, 1 ) ), eye );

		// highwind_loop: gusty wind, capped well below ear-splitting levels.
		var strengthTotal = (RainStrength + .5f) * rain + WindIntensity;
		var speedTotal = RainWind * rain + 2f;
		var windVolume = Math.Clamp( strengthTotal / 10 * WindIntensity * .16f, 0, .30f ) * muffle;
		Loop( ref windLoop, "/Game/audio/ambience/highwind_loop", windVolume, Lerp( 1, 1.25f, Math.Clamp( speedTotal * WindIntensity / 25, 0, 1 ) ), eye );
	}

	static void Loop( ref SoundHandle handle, string sound, float volume, float pitch, Vector3 at )
	{
		if ( volume < .004f ) { handle?.Stop(); handle = null; return; }
		handle ??= VotvAudio.Loop( sound, at, volume, channel: VotvAudio.Channel.Weather, spatial: false );
		if ( handle is null ) return;
		handle.Position = at;
		VotvAudio.SetLoopVolume( handle, volume );
		handle.Pitch = pitch;
	}

	// ---------------------------------------------------------------- rain & snow sprites (eff_rain / eff_snow stand-in)

	struct Drop
	{
		public GameObject Go;
		public LineRenderer Line;
		public Vector3 Pos;
		public float RoofZ, Phase, Speed;
		public bool Sheltered;
	}

	GameObject precipRoot;
	Drop[] drops;
	float windYaw;
	TimeUntil nextRainClean;

	void EnsurePrecipPool()
	{
		if ( drops != null && precipRoot.IsValid() ) return;
		precipRoot = new GameObject( true, "VotV precipitation" ) { NetworkMode = NetworkMode.Never };
		drops = new Drop[84];
		for ( var i = 0; i < drops.Length; i++ )
		{
			var go = new GameObject( precipRoot, false, $"Drop {i}" ) { NetworkMode = NetworkMode.Never };
			var lr = go.AddComponent<LineRenderer>();
			lr.UseVectorPoints = true;
			lr.VectorPoints = new List<Vector3> { Vector3.Zero, Vector3.Zero };
			lr.CastShadows = false;
			lr.Lighting = false;
			lr.Opaque = false;
			drops[i] = new Drop { Go = go, Line = lr, Phase = Game.Random.Float( 0, MathF.Tau ), RoofZ = -999999f };
		}
	}

	void RespawnDrop( ref Drop d, Vector3 camPos, Vector3 camFwd, bool snow )
	{
		// Bias slightly forward of the camera so the visible frustum stays rich with streaks/flakes.
		var angle = Game.Random.Float( 0, MathF.Tau );
		var radius = 24f + MathF.Sqrt( Game.Random.Float() ) * (snow ? 340f : 380f);
		var flatFwd = camFwd.WithZ( 0 );
		var center = camPos + (flatFwd.Length > .1f ? flatFwd.Normal * 130f : Vector3.Zero);
		var x = center.x + MathF.Cos( angle ) * radius;
		var y = center.y + MathF.Sin( angle ) * radius;
		var topZ = camPos.z + Game.Random.Float( 120f, 360f );
		// Single downward roof check on respawn keeps every drop outside Alpha Base, huts, bunker and caves.
		var tr = Scene.Trace.Ray( new Vector3( x, y, camPos.z + 950f ), new Vector3( x, y, camPos.z - 420f ) ).WithoutTags( "player" ).Run();
		d.RoofZ = tr.Hit ? tr.HitPosition.z : camPos.z - 500f;
		d.Sheltered = tr.Hit && d.RoofZ >= camPos.z + 24f;
		d.Pos = new Vector3( x, y, topZ );
		d.Speed = snow ? Game.Random.Float( 42f, 76f ) : Game.Random.Float( 680f, 1080f ) * (.7f + .3f * RainStrength);
		d.Phase = Game.Random.Float( 0, MathF.Tau );
	}

	void TickPrecip( float dt )
	{
		if ( rain < .02f || VotvDayNight.LocalDream )
		{
			if ( precipRoot.IsValid() && precipRoot.Enabled ) precipRoot.Enabled = false;
			return;
		}
		var cam = Scene.Camera;
		if ( !cam.IsValid() ) return;
		EnsurePrecipPool();
		if ( !precipRoot.Enabled ) precipRoot.Enabled = true;

		windYaw += dt * 4f;
		var snow = SnowEnabled;
		var strengthTotal = (RainStrength + .5f) * rain + WindIntensity;
		var speedTotal = RainWind * rain + 2f;
		// Spec §3.2: rain_tilt pitch = atan(windSpeed_total * windStrength_total * intensity / 50) / 2.
		var tiltRad = MathF.Atan( speedTotal * strengthTotal * MathF.Max( .15f, WindIntensity ) / 50f ) * .5f;
		var windFlat = new Vector3( MathF.Cos( windYaw * MathF.PI / 180f ), MathF.Sin( windYaw * MathF.PI / 180f ), 0 );
		var fallDir = (Vector3.Down + windFlat * MathF.Tan( Math.Clamp( tiltRad, 0, .55f ) )).Normal;

		var active = Math.Clamp( (int)MathF.Round( 28 + 56 * MathF.Pow( rain, .6f ) * Math.Clamp( RainStrength / 2f, .5f, 1.5f ) ), 16, drops.Length );
		var camPos = cam.WorldPosition;
		var camFwd = cam.WorldRotation.Forward;
		var streakLen = snow ? 1.8f : Math.Clamp( 14f + 14f * RainStrength, 12f, 44f );
		var width = snow ? 1.6f : Math.Clamp( .18f + .12f * RainStrength, .16f, .42f );
		var col = snow
			? new Color( .94f, .97f, 1f, Math.Clamp( .45f + .4f * rain, .2f, .82f ) )
			: new Color( .72f, .84f, .96f, Math.Clamp( .14f + .18f * rain * Math.Min( 1.5f, RainStrength ), .08f, .34f ) );
		var tNow = RealTime.Now;

		for ( var i = 0; i < drops.Length; i++ )
		{
			ref var d = ref drops[i];
			if ( i >= active ) { if ( d.Go.Enabled ) d.Go.Enabled = false; continue; }
			if ( d.Pos == Vector3.Zero || d.Pos.z < d.RoofZ + 2f || d.Pos.z < camPos.z - 220f || d.Pos.WithZ( 0 ).Distance( camPos.WithZ( 0 ) ) > 580f )
				RespawnDrop( ref d, camPos, camFwd, snow );
			var vel = snow
				? fallDir * d.Speed + new Vector3( MathF.Sin( tNow * 2.1f + d.Phase ), MathF.Cos( tNow * 1.7f + d.Phase ), 0 ) * 22f
				: fallDir * d.Speed;
			d.Pos += vel * dt;
			var visible = !d.Sheltered && d.Pos.z > d.RoofZ + 2f;
			if ( d.Go.Enabled != visible ) d.Go.Enabled = visible;
			if ( !visible ) continue;
			d.Line.Width = width;
			d.Line.Color = col;
			var pts = d.Line.VectorPoints;
			pts[0] = d.Pos;
			pts[1] = d.Pos - fallDir * streakLen;
		}
	}

	/// <summary>rainClean (2 s, non-winter): outdoor open-sky rain extinguishes burning players.</summary>
	void TickRainClean()
	{
		if ( nextRainClean > 0 ) return;
		nextRainClean = 2;
		if ( SnowEnabled || rain < .25f || VotvAmbienceZone.Indoors ) return;
		var local = Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => p.IsValid() && !p.IsProxy );
		if ( !local.IsValid() ) return;
		var up = Scene.Trace.Ray( local.WorldPosition + Vector3.Up * 40, local.WorldPosition + Vector3.Up * (2500 * UnrealSpace.Scale) ).WithoutTags( "player" ).Run();
		if ( !up.Hit ) VotvShared.ExtinguishLocal?.Invoke();
	}

	// ---------------------------------------------------------------- fog (GradientFog on this object)

	Fog fog;

	/// <summary>finalFogDensity as a distance fog: 50 % visibility at ~1000/density cm (inferred table), off while it is clear or underground.</summary>
	void ApplyFog()
	{
		fog ??= Components.GetOrCreate<Fog>();
		if ( VotvDayNight.LocalDream ) { fog.FogEnabled = false; return; }
		var density = Density;
		var clock = VotvDayNight.Find( Scene );
		var below = clock.IsValid() && clock.SunFade < 1 ? 1 - clock.SunFade : 0;
		var amount = Math.Clamp( (density - .04f) / .3f, 0, 1 ) * (1 - below);
		fog.FogEnabled = amount > .003f;
		if ( !fog.FogEnabled ) return;
		fog.DistanceEnabled = true;
		fog.MaximumOpacity = Math.Clamp( .35f + amount * .6f, 0, .95f );
		var end = MathF.Max( 300, 2 * 1000 / density * UnrealSpace.Scale );
		fog.StartDistance = 0;
		fog.DistanceRange = end;
		// Fog inscattering: the horizon colour of the hour, greyed by rain and fully desaturated by thick fog.
		var day = clock.IsValid() ? Math.Clamp( (MathF.Sin( (clock.TimeOfDay - .25f) * MathF.PI * 2 ) + .15f) / .55f, 0, 1 ) : 1;
		var tint = Color.Lerp( new Color( .02f, .025f, .045f ), new Color( .55f, .62f, .7f ), day );
		var grey = tint.r * .3f + tint.g * .59f + tint.b * .11f;
		var grayed = Color.Lerp( tint, new Color( grey, grey, grey ), Math.Clamp( rain + FogLevel, 0, 1 ) );
		fog.Color = SnowEnabled ? Color.Lerp( grayed, Color.White * (.3f + .5f * day), .5f ) : grayed;
	}

	// ---------------------------------------------------------------- admin (ui_cheatMenu / tool_rain)

#if VOTV_TRUSTED
	static readonly Attribute[] ToHost = { new Rpc.HostAttribute() };
	static readonly Attribute[] FromHost = { new Rpc.BroadcastAttribute( NetFlags.HostOnly | NetFlags.Reliable ) };

	bool Relay( string method, Attribute[] attributes, Action resume, params object[] args )
	{
		var description = Game.TypeLibrary.GetType<VotvWeather>()?.GetMethod( method );
		if ( description == null ) return false;
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = description.Identity, MethodName = method, TypeName = typeof( VotvWeather ).FullName,
			Attributes = attributes, Resume = resume
		};
		__rpc_Wrapper( in wrapped, args );
		return true;
	}
#endif

	/// <summary>
	/// Host-gated weather change: <c>rain</c> toggles (new random parameters), <c>instarain</c> skips the 120 s ramp, <c>fog</c>
	/// / <c>superfog</c> start a fog event, <c>storm</c> toggles the superstorm (and a full-strength rain), <c>snow</c> toggles
	/// snow, <c>strike</c> hits near a random player, <c>clear</c> ends rain, fog and storm at once.
	/// </summary>
	[Rpc.Host]
	public void RequestWeather( string verb, bool on )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestWeather ), ToHost, () => HostWeather( verb, on ), verb, on ) ) return;
#endif
		HostWeather( verb, on );
	}

	void HostWeather( string verb, bool on )
	{
		if ( !VotvDayNight.FromHostCaller ) return;
		switch ( verb )
		{
			case "rain": CauseRain( !RainTarget ); break;
			case "instarain": CauseRain( true ); rain = RainLevel = 1; break;
			case "fog": StartFog( false ); break;
			case "superfog": StartFog( true ); break;
			case "snow": SnowEnabled = on; break;
			case "storm" or "superstorm":
				Superstorm = on;
				if ( on )
				{
					(RainTarget, RainStrength, LightningChance, RainWind, deactivateChance, rain, RainLevel) = (true, 3f, .75f, 10f, .05f, 1f, 1f);
					strikeTimer = .2f;
				}
				break;
			case "strike":
				var players = Scene.GetAllComponents<PlayerController>().ToList();
				if ( players.Count == 0 ) break;
				var at = players[Game.Random.Int( 0, players.Count - 1 )].WorldPosition + Rotation.FromYaw( Game.Random.Float( 0, 360 ) ).Forward * Game.Random.Float( 800, 4000 );
				var tr = Scene.Trace.Ray( at + Vector3.Up * 4000, at + Vector3.Down * 8000 ).Run();
				var impact = tr.Hit ? tr.HitPosition : at;
				Strike( impact );
				HostStrikeImpact( impact );
				break;
			case "clear":
				(RainTarget, Superstorm, rain, RainLevel, fogActive) = (false, false, 0, 0, false);
				SetFog( 0 );
				break;
		}
	}

	static void Send( string verb, bool on = true )
	{
		var weather = Find( Game.ActiveScene );
		if ( !weather.IsValid() ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( "weather: load a VotV map first." ); return; }
		weather.RequestWeather( verb, on );
	}

	[ConCmd( "votv_rain" )] public static void RainCommand() => Send( "rain" );
	[ConCmd( "votv_instarain" )] public static void InstaRainCommand() => Send( "instarain" );
	[ConCmd( "votv_superfog" )] public static void SuperFogCommand() => Send( "superfog" );
	[ConCmd( "votv_superstorm" )] public static void SuperStormCommand() => Send( "storm", !(Find( Game.ActiveScene )?.Superstorm ?? false) );
	[ConCmd( "votv_clearweather" )] public static void ClearCommand() => Send( "clear" );
}
