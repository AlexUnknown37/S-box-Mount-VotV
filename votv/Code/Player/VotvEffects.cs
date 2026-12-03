using System;
using System.Collections.Generic;
using Sandbox.UI;
using Sandbox.UI.Construct;
using Votv.Unreal;

namespace Votv;

/// <summary>
/// The local player's VotV status effects: list_effects' rows (lsd, foodPoison, nausea, sleepy, bloodLoss, vaccine,
/// vaccine_a, poo) as their effect_*_C graphs run them, plus mainPlayer's own conditions (irradiation, smoking, burning,
/// air). Like <see cref="VotvSurvival"/>, every machine runs only its own player; damage goes through
/// <see cref="VotvSurvival.TakeDamage(float, string, bool)"/>, which honours the host's damage rule.
/// </summary>
sealed class VotvEffects( VotvPlayerSystem system )
{
	/// <summary>mainPlayer: air += -2·(1 + depth/200 cm) under water (50 s at the surface), +20 out of it; irradiation decays dt/10.</summary>
	const float AirDrain = 2, AirRefill = 20, RadDecay = 10, MaxIrradiation = 2;
	/// <summary>shortcut: comp_radiation's dose rate isn't decoded; strength · closeness² · 10 per second outruns the dt/10 decay within ~25 m of a crystal.</summary>
	const float DoseScale = 10;
	const float BurnDamage = 4, DrownDamage = 8, RadDamage = 1.5f;
	const string Poison = "foodPoison";

	sealed class Effect
	{
		public string Id;
		public float Strength, Time, Init, Next, A, M = 1;
		public bool Started;
	}

	record struct Row( string Name, bool Stackable );

	static Dictionary<string, Row> table;

	/// <summary>VotV main/datatables/list_effects: display name and stackable flag per effect row.</summary>
	static Dictionary<string, Row> Table()
	{
		if ( table != null ) return table;
		var rows = new Dictionary<string, Row>( StringComparer.OrdinalIgnoreCase );
		if ( (Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount)?.Pak is { } pak )
		{
			try
			{
				var pkg = new UnrealPackage( pak, "VotV/Content/main/datatables/list_effects" );
				var r = pkg.ExportReader( pkg.FindExport( "DataTable" ) ?? throw new InvalidOperationException( "no DataTable" ) );
				PropertyReader.ReadTagged( pkg, r );
				PropertyReader.SkipObjectGuid( r );
				for ( var count = r.I32(); count > 0; count-- )
				{
					var id = pkg.Name( r );
					var start = r.Position;
					var texts = VotvCatalog.TextFields( pkg, r );
					r.Position = start;
					var row = PropertyReader.ReadTagged( pkg, r );
					var name = texts.FirstOrDefault( t => t.Key.StartsWith( "displayName_", StringComparison.Ordinal ) ).Value;
					rows[id] = new( string.IsNullOrWhiteSpace( name ) ? id : name,
						row.FirstOrDefault( kv => kv.Key.StartsWith( "stackable_", StringComparison.Ordinal ) ).Value is true );
				}
			}
			catch ( Exception ex ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"VotV list_effects: {ex.Message}" ); }
		}
		// The pak's rows win; these only fill in when it can't be read.
		foreach ( var (id, name, stack) in new[] { ("lsd", "LSD", false), (Poison, "Food poisoning", true), ("nausea", "Nausea", false),
			("sleepy", "Sleepiness", false), ("bloodLoss", "Blood loss", false), ("vaccine", "Ariral vaccine", false),
			("vaccine_a", "After-vaccine", false), ("poo", "Poo", true) } )
			rows.TryAdd( id, new( name, stack ) );
		return table = rows;
	}

	/// <summary>Default (strength, seconds) when something adds an effect without its own values.</summary>
	static (float Strength, float Time) Defaults( string id ) => id switch
	{
		"nausea" => (5, 10), "sleepy" => (1, 30), "bloodLoss" => (.5f, 60), "vaccine" => (1, 1),
		"vaccine_a" => (0, 999), "poo" => (1, 60), Poison => (5, 10), _ => (1, 30)
	};

	readonly List<Effect> effects = new();
	readonly Dictionary<string, float> pending = new();
	readonly List<VotvRadiationSource> sources = new();
	float irradiation, burning, smoke, air = 100, depthCm, bloodPulse, kick;
	bool underwater, radAlarm;
	TimeSince sinceScan = 10, sinceDepth = 10, sinceCough = 10, sincePuff = 10;
	TimeUntil nextFlush;
	SoundHandle dreamLoop, burnLoop, waterLoop;

	PlayerController Player => system.Player;
	Scene Scene => system.Scene;

	public bool Has( string id ) => effects.Exists( e => e.Id.Equals( id, StringComparison.OrdinalIgnoreCase ) );
	public bool Burning => burning > 0;

	/// <summary>Hunger and tiredness drain multipliers (effect_ariralVaccine's foodDraining / sleepDraining).</summary>
	public float FoodDrain { get; private set; } = 1;
	public float SleepDrain { get; private set; } = 1;
	/// <summary>Flat sleep loss per second (effect_sleepy: 2/s).</summary>
	public float SleepLoss { get; private set; }

	/// <summary>Movement energy multiplier: heavy smoking, poo, burning and blood loss wear you out.</summary>
	public float StaminaFactor
	{
		get
		{
			var factor = 1f;
			if ( smoke > 4 ) factor *= .8f;
			if ( Has( "poo" ) ) factor *= .85f;
			if ( Has( "bloodLoss" ) ) factor *= .9f;
			return factor;
		}
	}

	// ---------------------------------------------------------------- adding and clearing

	/// <summary>
	/// lib.addEffect: starts <paramref name="id"/> (a list_effects row, or "burning" for mainPlayer.setOnFire). A
	/// stackable row runs another copy; otherwise the running one keeps the larger strength and time.
	/// </summary>
	public void Add( string id, float strength = -1, float time = -1 )
	{
		if ( string.IsNullOrWhiteSpace( id ) ) return;
		if ( id.Equals( "burning", StringComparison.OrdinalIgnoreCase ) || id.Equals( "fire", StringComparison.OrdinalIgnoreCase ) )
		{
			Ignite( time > 0 ? time : 8 );
			return;
		}
		if ( !Table().TryGetValue( id, out var row ) ) { system.Toast( $"Unknown effect '{id}'." ); return; }
		id = Table().Keys.First( k => k.Equals( id, StringComparison.OrdinalIgnoreCase ) );
		// shortcut: effect_afterVaccine has no graph; we treat it as immunity to poisoning and nausea.
		if ( id is Poison or "nausea" && Has( "vaccine_a" ) ) return;
		var (s, t) = Defaults( id );
		if ( strength < 0 ) strength = s;
		if ( time <= 0 ) time = t;
		var running = row.Stackable ? null : effects.Find( e => e.Id == id );
		if ( running != null )
		{
			running.Strength = MathF.Max( running.Strength, strength );
			running.Time = MathF.Max( running.Time, time );
			return;
		}
		var effect = new Effect { Id = id, Strength = strength, Time = time, Init = time };
		effects.Add( effect );
		Begin( effect );
	}

	void Begin( Effect e )
	{
		switch ( e.Id )
		{
			case "lsd":
				system.Toast( "Everything starts to shimmer..." );
				break;
			case "vaccine":
				e.A = 1;
				system.Toast( "You feel the vaccine kick in." );
				break;
			case "bloodLoss":
				e.Next = BloodInterval( e );
				break;
		}
	}

	/// <summary>mainPlayer.setOnFire: burningTime = max(fuel, burningTime).</summary>
	public void Ignite( float seconds )
	{
		if ( Underwater( Player.IsValid() ? Player.WorldPosition + Vector3.Up * 28 : default ) ) return;
		if ( burning <= 0 ) system.Toast( "You're on fire! Find water!" );
		burning = MathF.Max( burning, seconds );
	}

	/// <summary>Extinguishes fire (rainCleanup / water).</summary>
	public void Extinguish()
	{
		if ( burning <= 0 ) return;
		burning = 0;
		burnLoop?.Stop();
		burnLoop = null;
		system.Toast( "The rain put out the fire." );
	}

	/// <summary>Ends every effect and condition (death, respawn, the admin menu).</summary>
	public void Clear()
	{
		effects.Clear();
		pending.Clear();
		irradiation = burning = smoke = bloodPulse = kick = 0;
		air = 100;
		radAlarm = false;
		FoodDrain = SleepDrain = 1;
		SleepLoss = 0;
		StopSounds();
	}

	void StopSounds()
	{
		dreamLoop?.Stop();
		burnLoop?.Stop();
		waterLoop?.Stop();
		dreamLoop = burnLoop = waterLoop = null;
	}

	// ---------------------------------------------------------------- smoking

	/// <summary>A cigarette, cigar or pack in hand (list_props cig, cig_f, cigar, cigp, cigpo; not the empty box cigop).</summary>
	public static bool Smokable( VotvItem item )
	{
		if ( item == null ) return false;
		var text = $"{item.PropId} {item.ActorClass} {item.DisplayName}".ToLowerInvariant();
		return (text.Contains( "cig" ) || text.Contains( "cigar" )) && !text.Contains( "cigop" ) && !text.Contains( "empty" );
	}

	/// <summary>Puffs per item. shortcut: VotV's prop_cigpack (amount 20) and prop_cigar (amount 20) aren't decoded further; a cigarette is 8 puffs.</summary>
	public static int PuffsFor( VotvItem item ) => $"{item.PropId} {item.DisplayName}".Contains( "cigar", StringComparison.OrdinalIgnoreCase )
		|| (item.PropId ?? "").StartsWith( "cigp", StringComparison.OrdinalIgnoreCase ) ? 20 : 8;

	/// <summary>One drag: a little sleep relief, then a cough and short wind once you chain-smoke.</summary>
	public void Puff( bool lit )
	{
		if ( !Player.IsValid() ) return;
		if ( lit ) VotvAudio.PlayNetworked( "/Game/audio/effects/ignite", Player.EyePosition, .5f, 1, 400 );
		smoke = MathF.Min( 10, smoke + 1 );
		sincePuff = 0;
		system.Survival.Refresh( 0, 1.5f );
		if ( smoke > 5 && sinceCough > 4 && Random.Shared.Float( 0, 1 ) < (smoke - 5) / 5 + .2f ) Cough();
	}

	void Cough()
	{
		sinceCough = 0;
		kick = MathF.Max( kick, .5f );
		VotvAudio.PlayNetworked( $"/Game/audio/effects/cough-0{Random.Shared.Next( 1, 5 )}", Player.EyePosition, .8f, 1, 600 );
	}

	// ---------------------------------------------------------------- tick

	/// <summary>VotV mode, awake or asleep (not while passed out). <paramref name="asleep"/> slows the vaccine like gamemode.isSleep.</summary>
	public void Update( bool asleep )
	{
		if ( !Player.IsValid() ) return;
		var dt = Time.Delta;
		FoodDrain = SleepDrain = 1;
		SleepLoss = 0;
		for ( var i = effects.Count - 1; i >= 0; i-- )
			if ( !Tick( effects[i], dt, asleep ) ) effects.RemoveAt( i );
		Conditions( dt );
		bloodPulse = MathF.Max( 0, bloodPulse - dt * 4 );
		kick = MathF.Max( 0, kick - dt * 2 );
		Sounds();
		Flush();
	}

	/// <summary>One effect's frame; false when it has run out.</summary>
	bool Tick( Effect e, float dt, bool asleep )
	{
		switch ( e.Id )
		{
			case "lsd":
				// effect_lsd: a += dt·m·0.0075 (m = 1) until a > 1.1 (~147 s), then m = -100 fades it in a second and punches.
				e.A += dt * e.M * .0075f;
				if ( e.A > 1.1f && e.M > 0 )
				{
					e.M = -100;
					kick = 1;
				}
				return e.A >= 0;
			case Poison:
				// effect_foodPoison: after its delay, poisonedMessage, then one hit of rand(str/2, str) initTime/rand(4, 5) later.
				if ( !e.Started )
				{
					e.Time -= dt;
					if ( e.Time > 0 ) return true;
					e.Started = true;
					e.Next = e.Init / Random.Shared.Float( 4, 5 );
					system.Toast( "You feel poisoned..." );
					return true;
				}
				e.Next -= dt;
				if ( e.Next > 0 ) return true;
				kick = 1;
				Hurt( Random.Shared.Float( e.Strength / 2, e.Strength ), "Food poisoning", true );
				return false;
			case "sleepy":
				SleepLoss += 2;
				e.Time -= dt;
				return e.Time > 0 && system.Survival.Sleep > 0;
			case "bloodLoss":
				// effect_bloodLoss: a drop every clamp(2/str, .25, 5) s for str·0.1 damage, each one pulsing the blur widget.
				e.Next -= dt;
				if ( e.Next <= 0 )
				{
					e.Next = BloodInterval( e );
					bloodPulse = MathF.Min( 1.5f, bloodPulse + 1 );
					Hurt( e.Strength * .1f, "Blood loss", false );
				}
				e.Time -= dt;
				return e.Time > 0;
			case "vaccine":
				{
					// effect_ariralVaccine: time 1 → 0 over 1800 s (3600 asleep); drains peak mid-course (sleep 10x, food 5x).
					e.A = Math.Clamp( e.A - dt / (asleep ? 3600 : 1800), 0, 1 );
					var x = MathF.Abs( e.A * 2 - 1 );
					var eased = 1 - (x < .5f ? 2 * x * x : 1 - MathF.Pow( -2 * x + 2, 2 ) / 2);
					SleepDrain *= 1 + 9 * eased;
					FoodDrain *= 1 + 4 * eased;
					if ( e.A > 0 ) return true;
					Add( "vaccine_a", 0, 999 );
					system.Toast( "The vaccine has settled. You feel protected." );
					return false;
				}
			case "poo":
				e.Time -= dt;
				if ( e.Time > 0 ) return true;
				Poop();
				return false;
			default:
				e.Time -= dt;
				return e.Time > 0;
		}
	}

	static float BloodInterval( Effect e ) => Math.Clamp( 2 / MathF.Max( e.Strength, .01f ), .25f, 5 );

	/// <summary>effect_poo.poo: poop_Cue at a quarter volume, half pitch, and a prop_poo_Child under the camera.</summary>
	void Poop()
	{
		var at = Player.WorldPosition + Vector3.Up * 6;
		VotvAudio.PlayNetworked( $"/Game/audio/effects/poop_{Random.Shared.Next( 3 )}", at, .5f, .5f, 500 );
		system.Toast( "...oops." );
		if ( Networking.IsHost ) VotvPropCatalog.Spawn( "poo_1", at, Rotation.FromYaw( Random.Shared.Float( 0, 360 ) ), Vector3.Zero );
		else VotvWorldSync.Find( Scene )?.RequestLooseOutput( VotvWorldSync.Pack( VotvItem.FromName( "poo_1" ) ), at, Rotation.Identity, Vector3.Zero );
	}

	void Conditions( float dt )
	{
		// Radiation: crystals near the player build up irradiation; it always seeps away at dt/10.
		if ( sinceScan > 1 )
		{
			sinceScan = 0;
			sources.Clear();
			sources.AddRange( Scene.GetAllComponents<VotvRadiationSource>() );
		}
		var eye = Player.EyePosition;
		var dose = 0f;
		foreach ( var source in sources )
		{
			if ( !source.IsValid() || source.Strength <= 0 || source.GetComponent<VotvBreakable>()?.Broken == true ) continue;
			var distance = source.WorldPosition.Distance( eye );
			if ( distance >= source.Radius ) continue;
			var near = 1 - distance / source.Radius;
			dose += source.Strength * near * near * DoseScale;
		}
		irradiation = Math.Clamp( irradiation + (dose - 1 / RadDecay) * dt, 0, MaxIrradiation );
		// mainPlayer.radiationDetected: firetank_alarm once on crossing 1, re-armed below it.
		if ( irradiation >= 1 && !radAlarm )
		{
			radAlarm = true;
			VotvAudio.Play( "/Game/audio/firetank_alarm", eye, .5f, 2 );
			system.Toast( "Radiation dose critical! Get away from the source." );
		}
		else if ( irradiation < 1 ) radAlarm = false;
		// The crystals' own contact damage (VotvRadiationSource) stays; this is the sickness of a dose past 1.
		if ( irradiation >= 1 ) Hurt( (irradiation - .5f) * RadDamage * dt, "Radiation sickness", false );

		// Water: the same trigger overlap VotvMovement uses for wading.
		underwater = Underwater( eye );
		var wet = Underwater( Player.WorldPosition + Vector3.Up * 28 );
		if ( underwater && sinceDepth > .5f ) { sinceDepth = 0; depthCm = Depth( eye ); }
		air = Math.Clamp( air + (underwater ? -AirDrain * (1 + depthCm / 200) : AirRefill) * dt, 0, 100 );
		if ( underwater && air <= 0 ) Hurt( DrownDamage * dt, "Drowning", false );

		if ( burning > 0 )
		{
			if ( wet || underwater )
			{
				burning = 0;
				VotvAudio.PlayNetworked( $"/Game/audio/effects/physics/water/water_splash_{Random.Shared.Next( 1, 4 )}", Player.WorldPosition, .7f );
				system.Toast( "The water put the fire out." );
			}
			else
			{
				// mainPlayer: burningTime -= dt·(1 + fall speed/1000 cm/s).
				var fall = MathF.Max( 0, -Player.Velocity.z ) / UnrealSpace.Scale;
				burning = MathF.Max( 0, burning - dt * (1 + fall / 1000) );
				Hurt( BurnDamage * dt, "Burning", false );
			}
		}

		if ( sincePuff > 20 ) smoke = MathF.Max( 0, smoke - dt / 20 );
	}

	bool Underwater( Vector3 point ) => Scene.IsValid() && Scene.FindInPhysics( new Sphere( point, 4 ) ).Any( g => g.Tags.Has( "water" ) );

	/// <summary>Water above the eye, in cm, found by stepping up until out of the volume.</summary>
	float Depth( Vector3 eye )
	{
		const float Step = 8;
		var steps = 0;
		while ( steps < 60 && Underwater( eye + Vector3.Up * (Step * (steps + 1)) ) ) steps++;
		return steps * Step / UnrealSpace.Scale;
	}

	void Sounds()
	{
		var eye = Player.EyePosition;
		Keep( ref dreamLoop, Has( "lsd" ), "/Game/audio/ambience/ambience_dream", .25f, eye );
		Keep( ref burnLoop, burning > 0, "/Game/audio/effects/burning", .5f, eye );
		Keep( ref waterLoop, underwater, "/Game/audio/ambience/underwaterLoop", .6f, eye );
	}

	static void Keep( ref SoundHandle handle, bool on, string sound, float volume, Vector3 at )
	{
		if ( !on )
		{
			handle?.Stop();
			handle = null;
			return;
		}
		handle ??= VotvAudio.Loop( sound, at, volume );
		if ( handle != null ) handle.Position = at;
	}

	// ---------------------------------------------------------------- damage

	/// <summary>Collects small per-frame damage and deals it once a second, so one hurt sound covers a second of burning.</summary>
	/// <summary><paramref name="loud"/>: deal it now with a toast (a poisoning hit) instead of in the next quiet batch.</summary>
	void Hurt( float amount, string reason, bool loud )
	{
		if ( !(amount > 0) ) return;
		if ( loud ) { system.Survival.TakeDamage( amount, reason, true ); return; }
		pending[reason] = pending.GetValueOrDefault( reason ) + amount;
	}

	void Flush()
	{
		if ( nextFlush > 0 || pending.Count == 0 ) return;
		nextFlush = 1;
		foreach ( var (reason, amount) in pending.ToArray() ) system.Survival.TakeDamage( amount, reason, false );
		pending.Clear();
	}

	// ---------------------------------------------------------------- camera

	public void Camera( ref CameraView view )
	{
		if ( !Player.IsValid() || Player.ThirdPerson ) return;
		var t = Time.Now;
		var lsd = Lsd;
		var sway = Sick * 2.5f;
		if ( lsd > 0 )
		{
			view.Rotation *= Rotation.From( MathF.Sin( t * .7f ) * 2 * lsd, MathF.Sin( t * .5f ) * 3 * lsd, MathF.Sin( t * .9f ) * 4 * lsd );
			view.FieldOfView += MathF.Sin( t * .8f ) * 6 * lsd;
		}
		// effect_nausea: yaw sin(90t), pitch cos(45t + 45), scaled by strength/100 and clamp(time).
		if ( sway > 0 )
			view.Rotation *= Rotation.From( MathF.Cos( (t * 45 + 45).DegreeToRadian() ) * sway, MathF.Sin( (t * 90).DegreeToRadian() ) * sway, 0 );
		if ( kick > 0 ) view.Rotation *= Rotation.From( -kick * 4, 0, MathF.Sin( t * 30 ) * kick * 2 );
	}

	/// <summary>0..1 LSD visual strength: effect_lsd's ((a³)·5)³, held at full.</summary>
	float Lsd
	{
		get
		{
			var e = effects.Find( x => x.Id == "lsd" );
			if ( e == null ) return 0;
			var a = MathF.Max( 0, e.A );
			return Math.Clamp( MathF.Pow( a * a * a * 5, 3 ), 0, 1 );
		}
	}

	/// <summary>0..1 queasiness: nausea (strength·clamp(time)/5) and food poisoning once it has set in.</summary>
	float Sick
	{
		get
		{
			var sick = 0f;
			foreach ( var e in effects )
			{
				if ( e.Id == "nausea" ) sick = MathF.Max( sick, Math.Clamp( e.Strength / 5 * Math.Clamp( e.Time, 0, 1 ), 0, 1 ) );
				if ( e.Id == Poison && e.Started ) sick = MathF.Max( sick, .6f );
			}
			return sick;
		}
	}

	// ---------------------------------------------------------------- HUD

	/// <summary>Status pills for the survival card: (text, background colour). Empty when nothing is going on.</summary>
	public List<(string Text, string Color)> Badges()
	{
		var list = new List<(string, string)>();
		if ( irradiation > .05f ) list.Add( ($"RADIATION {irradiation * 100:0}%", irradiation >= 1 ? "#ff5a3a" : "#e8c43a") );
		if ( burning > 0 ) list.Add( ("BURNING", "#ff7a1a") );
		if ( underwater || air < 99.5f ) list.Add( ($"OXYGEN {air:0}%", air < 25 ? "#ff5a4a" : "#5ab8ff") );
		if ( smoke > .2f ) list.Add( (smoke > 5 ? "HEAVY SMOKING" : "SMOKING", "#b8b8b0") );
		foreach ( var group in effects.GroupBy( e => e.Id ) )
		{
			var name = Table().TryGetValue( group.Key, out var row ) ? row.Name : group.Key;
			var count = group.Count();
			list.Add( ((count > 1 ? $"{name} x{count}" : name).ToUpperInvariant(), group.Key switch
			{
				"lsd" => "#d98cff", Poison or "nausea" => "#8fd14f", "bloodLoss" => "#e0453a", "sleepy" => "#3fb6e8",
				"vaccine" or "vaccine_a" => "#7fe0c8", "poo" => "#a0703a", _ => "#e8e8e8"
			}) );
		}
		return list;
	}

	const string Css = """
		.vfx { pointer-events: none; }
		.vfx .full { position: absolute; left: 0px; top: 0px; width: 100%; height: 100%; }
		""";

	GameObject hud;
	Panel lsdPanel, sickPanel, bloodPanel, firePanel, radPanel, waterPanel, smokePanel, sleepyPanel;

	void BuildHud()
	{
		hud = new GameObject( true, "VotV effects HUD" ) { NetworkMode = NetworkMode.Never };
		var screen = hud.AddComponent<ScreenPanel>();
		screen.ZIndex = 94;
		var root = screen.GetPanel();
		root.StyleSheet.AddInline( Css, "votv-effects" );
		root.AddClass( "vfx" );
		Panel Layer( string shadow, string background = null )
		{
			var panel = root.Add.Panel( "full" );
			if ( shadow != null ) panel.Style.Set( "box-shadow", shadow );
			if ( background != null ) panel.Style.Set( "background-color", background );
			panel.Style.Display = DisplayMode.None;
			return panel;
		}
		waterPanel = Layer( "inset 0px 0px 220px 80px #04203a", "rgba( 20, 70, 110, 0.35 )" );
		smokePanel = Layer( null, "rgba( 150, 150, 140, 0.25 )" );
		sleepyPanel = Layer( "inset 0px 0px 260px 120px #000000" );
		sickPanel = Layer( "inset 0px 0px 240px 90px #3f7a12", "rgba( 90, 140, 30, 0.12 )" );
		radPanel = Layer( "inset 0px 0px 220px 70px #8a9a10" );
		bloodPanel = Layer( "inset 0px 0px 200px 80px #8a0000" );
		firePanel = Layer( "inset 0px 0px 220px 90px #ff5a00", "rgba( 255, 120, 20, 0.1 )" );
		lsdPanel = Layer( null );
	}

	static void Fade( Panel panel, float opacity )
	{
		var show = opacity > .01f;
		VotvUi.Show( panel, show );
		if ( show ) panel.Style.Opacity = Math.Clamp( opacity, 0, 1 );
	}

	public void UpdateHud()
	{
		if ( !system.IsVotvMode || !Player.IsValid() ) { ClearHud(); return; }
		if ( !hud.IsValid() ) BuildHud();
		var t = Time.Now;

		var lsd = Lsd;
		Fade( lsdPanel, lsd * .55f );
		if ( lsd > .01f )
		{
			var (r, g, b) = Hsv( t * 60 % 360, .7f, 1 );
			lsdPanel.Style.Set( "background-color", $"rgba( {r}, {g}, {b}, 0.35 )" );
			lsdPanel.Style.Set( "backdrop-filter", $"hue-rotate( {t * 90 % 360:0}deg ) saturate( {1 + lsd:0.00} ) blur( {lsd * 2:0.0}px )" );
		}

		var sick = Sick;
		Fade( sickPanel, sick * (.45f + .25f * MathF.Sin( t * 1.6f )) );
		if ( sick > .01f ) sickPanel.Style.Set( "backdrop-filter", $"blur( {sick * (2 + MathF.Sin( t * 1.6f )):0.0}px )" );

		var bleeding = Has( "bloodLoss" ) ? .25f + .4f * MathF.Min( 1, bloodPulse ) : 0;
		Fade( bloodPanel, bleeding );
		Fade( firePanel, burning > 0 ? .55f + .2f * MathF.Sin( t * 13 ) * MathF.Sin( t * 7 ) : 0 );
		// Radiation: a flickering amber-green edge that grows toward the critical dose.
		Fade( radPanel, irradiation > .05f ? Math.Clamp( irradiation * .5f, 0, .8f ) * Random.Shared.Float( .75f, 1 ) : 0 );
		Fade( waterPanel, underwater ? .6f + .4f * (1 - air / 100) : 0 );
		Fade( smokePanel, sincePuff < 3 ? (1 - sincePuff / 3) * .6f : 0 );

		var sleepy = Has( "sleepy" ) ? .35f + .2f * MathF.Sin( t * .8f ) : 0;
		Fade( sleepyPanel, sleepy );
		if ( sleepy > .01f ) sleepyPanel.Style.Set( "backdrop-filter", $"blur( {sleepy * 4:0.0}px )" );
	}

	static (int R, int G, int B) Hsv( float h, float s, float v )
	{
		var c = v * s;
		var x = c * (1 - MathF.Abs( h / 60 % 2 - 1 ));
		var (r, g, b) = h switch { < 60 => (c, x, 0f), < 120 => (x, c, 0f), < 180 => (0f, c, x), < 240 => (0f, x, c), < 300 => (x, 0f, c), _ => (c, 0f, x) };
		var m = v - c;
		return ((int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
	}

	public void ClearHud()
	{
		if ( hud.IsValid() ) hud.Destroy();
		hud = null;
		StopSounds();
	}
}
