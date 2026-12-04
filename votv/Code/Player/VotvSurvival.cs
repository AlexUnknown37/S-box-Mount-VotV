using System;
using System.Collections.Generic;
using Sandbox.UI;
using Sandbox.UI.Construct;
using Votv.Unreal;

namespace Votv;

/// <summary>
/// The local player's VotV survival layer: health, hunger, sleep, beds and its HUD. Only ticks in VotV mode. Every
/// machine tracks its own player and nothing here is networked except sounds, so sleeping or fainting never stalls
/// teammates. shortcut: stats last as long as the scene; save them when VotV gets saves.
/// </summary>
sealed class VotvSurvival( VotvPlayerSystem system )
{
	// mainPlayer drains in cm/s terms: food dt/25 · lerp(1, 1.5, (v-400)/400), sleep dt/45 · lerp(1, 2, v/400).
	const float FoodSeconds = 25, SleepSeconds = 45, CmPerInch = 2.54f;
	const float SleepComfort = 1, SleepHeal = 1.5f, StarveDamage = .25f, BedReach = 110;
	const float DeathSeconds = 5, FaintSeconds = 4;

	enum State { Awake, Sleeping, Fainted, Dead }

	public float Health { get; private set; } = 100;
	public float Food { get; private set; } = 100;
	public float Sleep { get; private set; } = 100;

	State state;
	/// <summary>Passed out: the tumble belongs to us and no key gets up from it.</summary>
	public bool Down => state is State.Fainted or State.Dead;
	/// <summary>Asleep or passed out: no moving or interacting.</summary>
	public bool Busy => state != State.Awake;
	/// <summary>The damage toast is still fresh; don't write over it.</summary>
	public bool JustHurt => sinceHurt < 2;

	TimeSince sinceState, sinceHurtSound = 10, sinceHurt = 10, sinceRumble = 0, sinceYawn = 0, sinceYawnShown = 10;
	bool starvingWarned, hungryWarned, tiredWarned;
	GameObject bed;
	Vector3 bedPoint;
	bool aimingAtBed;
	SoundHandle restAudio;

	PlayerController Player => system.Player;
	Scene Scene => system.Scene;

	/// <summary>
	/// Energy from tiredness and hunger: 0.35..1, or 0.3 when exhausted by mainPlayer.isExhausted's rule, which
	/// VotvMovement (anything under 0.35) turns into no running.
	/// </summary>
	public float StaminaFactor
	{
		get
		{
			if ( !system.IsVotvMode ) return 1;
			if ( Health <= 25 || Sleep <= 15 || Food <= 10 ) return .3f;
			var factor = Math.Clamp( .35f + .65f * Sleep / 25f, .35f, 1f );
			if ( Food < 15 ) factor = MathF.Min( factor, .75f );
			// Smoking, poo and blood loss wear you down further, never below the exhausted floor.
			return MathF.Max( .35f, factor * system.Effects.StaminaFactor );
		}
	}

	// ---------------------------------------------------------------- damage

	public void TakeDamage( float amount, string reason ) => TakeDamage( amount, reason, true );

	/// <summary>
	/// Hurts the player unless the host turned damage off (<see cref="VotvDayNight.DamageEnabled"/>). Effects that tick
	/// (burning, drowning, radiation sickness) pass <paramref name="toast"/> false and show their HUD badge instead.
	/// </summary>
	public void TakeDamage( float amount, string reason, bool toast )
	{
		if ( !system.IsVotvMode || !Player.IsValid() || state == State.Dead || !(amount > 0) || !VotvDayNight.Damage( Scene ) ) return;
		var burnCheck = reason != null && (reason.Contains( "fire", StringComparison.OrdinalIgnoreCase ) || reason.Contains( "burn", StringComparison.OrdinalIgnoreCase ));
		if ( reason == "Fall" && system.Equipment.HasFallBoots ) return;
		if ( reason == "Radiation" && system.Equipment.HasHazmat ) return;
		if ( reason == "Drowning" && system.Equipment.HasScuba ) return;
		if ( burnCheck && system.Equipment.HasFireSuit ) return;
		if ( reason is not ("Radiation" or "Food poisoning" or "Blood loss" or "Drowning") )
			amount *= system.Equipment.DamageMultiplier;
		if ( amount <= 0.1f ) return;
		if ( state == State.Sleeping ) Wake( null );
		Health = MathF.Max( 0, Health - amount );
		sinceHurt = 0;
		reason = reason == "Fall" ? "Fall damage" : string.IsNullOrWhiteSpace( reason ) ? "Hurt" : reason;
		var burn = reason.Contains( "fire", StringComparison.OrdinalIgnoreCase ) || reason.Contains( "burn", StringComparison.OrdinalIgnoreCase );
		Grunt( burn ? "/Game/audio/ui/pain_fire_" : "/Game/audio/effects/player_hurt_" );
		if ( toast ) system.Toast( $"{reason} (-{MathF.Max( 1, MathF.Round( amount ) )})" );
		// mainPlayer: a real blow (dmg >= 1) bleeds: x = dmg/5 + 0.01, bloodLoss strength clamp(0.2x, 0, 1) for clamp(7.5x, 0, 120) s.
		if ( toast && amount >= 5 && !burn && reason is not ("Radiation" or "Food poisoning" or "Blood loss" or "Drowning") )
		{
			var x = amount / 5 + .01f;
			system.Effects.Add( "bloodLoss", Math.Clamp( .2f * x, 0, 1 ), Math.Clamp( 7.5f * x, 0, 120 ) );
		}
		if ( Health <= 0 )
		{
			if ( !toast ) system.Toast( $"{reason} got you." );
			// mainPlayer drowning tick (26914): progressAchievement('drown') once @dead.
			if ( reason == "Drowning" ) VotvAdvancements.Report( Scene, "drown" );
			Die();
		}
	}

	/// <summary>Adds food and sleep (a cigarette's small sleep relief), capped at full.</summary>
	internal void Refresh( float food, float sleep )
	{
		Food = Math.Clamp( Food + food, 0, 100 );
		Sleep = Math.Clamp( Sleep + sleep, 0, 100 );
	}

	/// <summary>The admin menu's heal: full health, food and sleep, and up from a faint.</summary>
	internal void Refill()
	{
		if ( state is State.Fainted or State.Dead )
		{
			system.Ragdoll.Stop();
			state = State.Awake;
		}
		(Health, Food, Sleep) = (100, 100, 100);
	}

	internal void SetStats( float health, float food, float sleep )
	{
		Health = Math.Clamp( health, 5f, 100f );
		Food = Math.Clamp( food, 0f, 100f );
		Sleep = Math.Clamp( sleep, 0f, 100f );
	}

	void Grunt( string prefix = "/Game/audio/effects/player_hurt_" )
	{
		if ( sinceHurtSound <= .4f ) return;
		sinceHurtSound = 0;
		Voice( $"{prefix}{Random.Shared.Next( 3 )}" );
	}

	void Die()
	{
		state = State.Dead;
		sinceState = 0;
		system.Effects.Clear();
		StopRest();
		// Local only: it is the 11 s death sting, not a world sound.
		VotvAudio.Play( "/Game/audio/effects/deathEnd", Player.EyePosition, .7f );
		Collapse( "You passed out..." );
	}

	void Faint()
	{
		state = State.Fainted;
		sinceState = 0;
		Collapse( "You fainted from exhaustion." );
	}

	void Collapse( string why )
	{
		system.CloseModal();
		system.Interact.Reset();
		system.Tools.Unequip();
		if ( Player.GetComponentInParent<BaseChair>() is { } chair && chair.IsValid() ) chair.Eject( Player );
		// A tumble already under way could stand itself up, so start our own.
		system.Ragdoll.Stop();
		system.Ragdoll.Begin( Player, Player.Velocity + Vector3.Up * 40, why );
	}

	void Respawn()
	{
		system.Ragdoll.Stop();
		state = State.Awake;
		(Health, Food, Sleep) = (100, MathF.Max( Food, 60 ), MathF.Max( Sleep, 60 ));
		var spawn = Scene.GetAllComponents<SpawnPoint>().FirstOrDefault();
		if ( spawn.IsValid() )
		{
			Player.WorldPosition = spawn.WorldPosition;
			Player.EyeAngles = new Angles( 0, spawn.WorldRotation.Yaw(), 0 );
			Player.Transform.ClearInterpolation();
			if ( Player.Body.IsValid() ) Player.Body.Velocity = Vector3.Zero;
		}
		system.Toast( "You wake up back at the base." );
	}

	/// <summary>Drops sleep or a blackout (mode switched off, player gone). A death still restores health.</summary>
	public void Cancel()
	{
		if ( state == State.Dead ) Health = 100;
		else if ( state == State.Fainted ) Sleep = 15;
		if ( Down ) system.Ragdoll.Stop();
		state = State.Awake;
		system.Effects.Clear();
		aimingAtBed = false;
		sleepSpeed = 1;
		ReportSleeping( false );
		StopRest();
	}

	// ---------------------------------------------------------------- food

	record struct Nutrition( float Food, float Health, float Sleep, int Uses, int Type, float Tolerance = .05f, float Taste = .05f );

	static Dictionary<string, Nutrition> foodTable;

	/// <summary>VotV list_food: food/health/sleep per bite, bites per item and eating sound (soft, juicy, crunchy, drink).</summary>
	static Dictionary<string, Nutrition> FoodTable()
	{
		if ( foodTable != null ) return foodTable;
		if ( (Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount)?.Pak is not { } pak ) return null;
		var rows = new Dictionary<string, Nutrition>( StringComparer.OrdinalIgnoreCase );
		try
		{
			var pkg = new UnrealPackage( pak, "VotV/Content/main/datatables/list_food" );
			var r = pkg.ExportReader( pkg.FindExport( "DataTable" ) ?? throw new InvalidOperationException( "no DataTable" ) );
			PropertyReader.ReadTagged( pkg, r );
			PropertyReader.SkipObjectGuid( r );
			for ( var count = r.I32(); count > 0; count-- )
			{
				var id = pkg.Name( r );
				var row = PropertyReader.ReadTagged( pkg, r );
				T Field<T>( string prefix, T fallback ) =>
					row.FirstOrDefault( kv => kv.Key.StartsWith( prefix, StringComparison.Ordinal ) ).Value is T value ? value : fallback;
				var type = Field<string>( "type_", "" );
				rows[id] = new( Field( "food_", 0f ), Field( "health_", 0f ), Field( "sleep_", 0f ), Field( "uses_", 1 ),
					type.Length > 0 && char.IsDigit( type[^1] ) ? type[^1] - '0' : 0, Field( "tolerance_", 0f ), Field( "taste_", 0f ) );
			}
		}
		catch ( Exception ex ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"VotV list_food: {ex.Message}" ); }
		return foodTable = rows;
	}

	/// <summary>
	/// The Blueprint families that carry their food values as class defaults instead of a list_food row (prop_snack*,
	/// prop_cannedFood, prop_pizza). Per bite. "wug" and "foodbox" use their list_food rows; these are their stand-ins.
	/// </summary>
	static readonly Dictionary<string, Nutrition> Families = new()
	{
		["candy"] = new( 5, 0, 0, 4, 2 ), ["chips"] = new( 5, 0, 0, 4, 2 ), ["soda"] = new( 2, 0, 5, 3, 3 ), ["beer"] = new( 4, -1, 0, 8, 3 ),
		["wine"] = new( 10, 0, 0, 10, 3 ), ["milk"] = new( 2, 1, 0, 12, 3 ), ["sushi"] = new( 20, 0, 5, 13, 0 ), ["can"] = new( 10, 0, 0, 4, 0 ),
		["pizza"] = new( 8, 0, 0, 6, 0 ), ["wug"] = new( 5, 0, 25, 1, 3 ), ["foodbox"] = new( 5, 0, 0, 8, 0 ),
	};

	/// <summary>
	/// Items without a list_food row or a family (raw food, bad MREs) borrow the closest row or an estimate. Order
	/// matters: the first word found in "id name" wins. Per-bite values, like the table.
	/// </summary>
	static readonly (string Word, string Row, Nutrition Estimate)[] Lookalikes =
	{
		("energy", "wug_c", new( 5, 0, 12, 5, 3 )), ("coffee", "cup_c", new( .5f, 0, 15, 2, 3 )), ("yog", null, new( 6, 0, 0, 5, 3 )),
		("choco", "choco", new( 5, 0, 10, 3, 0 )), ("mre", "mre", new( 17.5f, 0, 0, 4, 0 )), ("burger", "burger", new( 15, 0, 0, 6, 0 )),
		("shroom", "shroom", new( 4, 0, 0, 1, 0 )), ("mushroom", "shroom", new( 4, 0, 0, 1, 0 )), ("shrimp", "shrimp", new( 10, 0, 0, 8, 0 )),
		("bread", "bread", new( 10, 0, 0, 8, 0 )), ("potato", "potato", new( 10, 0, 0, 2, 0 )),
	};

	static Nutrition Lookup( string id, string name, string cls = null )
	{
		var table = FoodTable();
		if ( table != null && table.TryGetValue( id, out var exact ) ) return exact;
		if ( Family( id, cls ) is { } family )
		{
			var own = family switch { "wug" => "wug_c", "foodbox" => "foodbox", _ => null };
			return own != null && table != null && table.TryGetValue( own, out var shared ) ? shared : Families[family];
		}
		// Raw fish steaks only have cooked rows (fishsteakC_N); eaten raw they feed half.
		if ( table != null && id.StartsWith( "fishsteak_" ) && table.TryGetValue( "fishsteakC_" + id["fishsteak_".Length..], out var cooked ) )
			return cooked with { Food = cooked.Food / 2, Health = 0 };
		var text = $"{id} {name}".ToLowerInvariant();
		foreach ( var (word, row, estimate) in Lookalikes )
			if ( text.Contains( word ) ) return row != null && table != null && table.TryGetValue( row, out var found ) ? found : estimate;
		return new( 5, 0, 0, 5, 0 );
	}

	/// <summary>Total bites in a fresh food item, from VotV's list_food uses_ column or the Blueprint's (default 5).</summary>
	public static int BitesFor( string propId, string displayName, string actorClass = null )
		=> Math.Max( 1, Lookup( propId ?? "", displayName, actorClass ).Uses );

	// ---------------------------------------------------------------- what a prop is

	/// <summary>The actor class and the Blueprint its list_props row spawns, lower case, to match families by.</summary>
	static string Blueprint( string id, string cls ) => $"{cls} {VotvPropCatalog.Catalog?.Props.GetValueOrDefault( id ?? "" )?.Class}".ToLowerInvariant();

	/// <summary>A wrapper, bottle, can or box with nothing left in it (several sit in VotV's food spawn tab).</summary>
	internal static bool IsEmpty( string id, string cls )
	{
		var i = (id ?? "").ToLowerInvariant();
		return i.StartsWith( "e_candy" ) || i.StartsWith( "e_chips" ) || i.StartsWith( "fcan_pe" )
			|| i is "fcan_e" or "beer_e" or "wine_e" or "sushi_e" or "shrimp_e" or "g_foodbox" or "encan" or "bandage_p_0" or "cup"
			|| cls?.Contains( "emptyBottle", StringComparison.OrdinalIgnoreCase ) == true;
	}

	/// <summary>The <see cref="Families"/> key of a prop, or null.</summary>
	internal static string Family( string id, string cls )
	{
		if ( IsEmpty( id, cls ) ) return null;
		var i = (id ?? "").ToLowerInvariant();
		var c = Blueprint( id, cls );
		if ( c.Contains( "snack_candy" ) || i.StartsWith( "sn_candy" ) ) return "candy";
		if ( c.Contains( "snack_chips" ) || i.StartsWith( "sn_chips" ) ) return "chips";
		if ( i == "sn_soda_5" || c.Contains( "soda_wug" ) ) return "wug";
		if ( c.Contains( "prop_soda_" ) || c.Contains( "snacksoda" ) || i.StartsWith( "sn_soda" ) ) return "soda";
		if ( c.Contains( "snack_beer" ) || i is "beer_c" or "beer_o" ) return "beer";
		if ( c.Contains( "snack_wine" ) || i == "wine" ) return "wine";
		if ( c.Contains( "snack_milk" ) || i.StartsWith( "milk" ) ) return "milk";
		if ( c.Contains( "snack_sushi" ) || i == "sushi" ) return "sushi";
		if ( c.Contains( "cannedfood" ) || i.StartsWith( "fcan_p" ) ) return "can";
		// Not the pizzad_ doughs.
		if ( c.Contains( "prop_pizza" ) || i == "pizza" || i.StartsWith( "pizza_" ) ) return "pizza";
		if ( i == "foodbox" || (c.Contains( "prop_foodbox" ) && !c.Contains( "arir" )) ) return "foodbox";
		return null;
	}

	/// <summary>Something to eat or drink: translated as food, or one of the families.</summary>
	internal static bool Edible( VotvItemKind kind, string id, string cls )
		=> !IsEmpty( id, cls ) && Medical( id, cls ) == null && (kind == VotvItemKind.Food || Family( id, cls ) != null);

	/// <summary>Beer, wine, cans and boxed pizza must be opened first.</summary>
	internal static bool IsSealed( string id, string cls, VotvPropMeta meta )
	{
		if ( meta?.Opened == true || Family( id, cls ) is not ("beer" or "wine" or "can" or "pizza") ) return false;
		var i = (id ?? "").ToLowerInvariant();
		return !(i == "beer_o" || i.StartsWith( "fcan_po" ) || i.StartsWith( "pizza_nb" ) || Blueprint( id, cls ).Contains( "nobox" ));
	}

	/// <summary>prop_food_shrimp: a pack that shrimp are taken out of one at a time.</summary>
	internal static bool IsShrimpPack( string id, string cls )
	{
		var c = Blueprint( id, cls );
		return id is "shrimp" or "shrimp_rad" || c.Contains( "prop_food_shrimp_c" ) || c.Contains( "prop_food_shrimp_rad_c" );
	}

	/// <summary><see cref="Medical"/>'s sentinel answers for non-HP consumables.</summary>
	internal const float MedkitPack = -1, SleepPills = -2, VaccineShot = -3, CancerMeds = -4;

	/// <summary>What a prop_medkit* / medicine heals, a negative sentinel for special meds, or null for anything else.</summary>
	internal static float? Medical( string id, string cls )
	{
		var i = (id ?? "").ToLowerInvariant();
		var c = Blueprint( id, cls );
		if ( i.StartsWith( "medkitbox" ) || i == "bandage_p_0" || c.Contains( "wallmedkit" ) ) return null;
		if ( c.Contains( "medkit_pack" ) ) return MedkitPack;
		if ( i.Contains( "sleeppill" ) || c.Contains( "sleeppills" ) ) return SleepPills;
		if ( i == "vaccine" || c.Contains( "prop_vaccine" ) ) return VaccineShot;
		if ( i.Contains( "cancermed" ) || c.Contains( "cancermeds" ) ) return CancerMeds;
		if ( i is "pills_b" or "medkit_m" || c.Contains( "medkit_m_c" ) ) return 30;
		if ( i is "pills_bt_0" or "medkit_s" || c.Contains( "medkit_s_c" ) ) return 20;
		if ( i is "pills_bt_1" or "medkit_xs" || c.Contains( "medkit_xs_c" ) ) return 10;
		if ( i is "bandage" or "bandage_p" || c.Contains( "medkit_bandage" ) || c.Contains( "bandagebag" ) ) return 10;
		return i is "medkit" or "medkit_big" || c.Contains( "prop_medkit_c" ) || c.Contains( "medkit_big" ) ? 100 : null;
	}

	/// <summary>The list_props id of what's left after the last bite, or null. Sodas leave "sn_soda_0"'s can.</summary>
	internal static string TrashFor( string id, string cls )
	{
		var i = (id ?? "").ToLowerInvariant();
		var c = Blueprint( id, cls );
		var family = Family( id, cls );
		switch ( family )
		{
			case "candy" or "chips":
				// sn_candy_N and prop_snack_candy(N+1)_C leave e_candy_N; chips likewise.
				var n = i.StartsWith( $"sn_{family}_" ) && char.IsDigit( i[^1] ) ? i[^1] - '0' : 0;
				var at = c.IndexOf( "snack_" + family, StringComparison.Ordinal ) + family.Length + 6;
				if ( !i.StartsWith( "sn_" ) && at >= family.Length + 6 && at < c.Length && char.IsDigit( c[at] ) ) n = Math.Max( 0, c[at] - '1' );
				return $"e_{family}_{n}";
			case "soda" or "wug": return "sn_soda_0";
			case "beer": return "beer_e";
			case "wine": return "wine_e";
			case "sushi": return "sushi_e";
			case "foodbox": return "g_foodbox";
			case "can": return i.StartsWith( "fcan_p" ) && i[^2] == '_' && i[^1] is >= '0' and <= '2' ? $"fcan_pe_{i[^1]}" : "fcan_pe";
		}
		return i == "cup_c" || c.Contains( "coffeecup" ) ? "cup" : null;
	}

	// ---------------------------------------------------------------- eating

	static readonly string[] EatSounds = { "eat_soft_", "eat_juicy_", "eat_crunchy_", "eat_drink_" };

	// saveSlot.food_tolerance and coffeePower: this player's own, like the other stats.
	readonly Dictionary<string, float> tolerance = new( StringComparer.OrdinalIgnoreCase );
	float coffeePower;

	/// <summary>
	/// addFood's bookkeeping: each bite of a food raises its tolerance (from 1, to 2.5 at most) and makes the others
	/// fade, forgotten at 1. Returns the tolerance from before this bite.
	/// </summary>
	float Tolerate( string food, Nutrition row )
	{
		var before = 1f;
		if ( tolerance.TryGetValue( food, out var known ) )
		{
			before = known;
			tolerance[food] = Math.Clamp( known + row.Tolerance, 0, 2.5f );
		}
		else tolerance[food] = 1;
		foreach ( var other in tolerance.Keys.Where( k => !k.Equals( food, StringComparison.OrdinalIgnoreCase ) ).ToList() )
		{
			var left = tolerance[other] - row.Taste;
			if ( left <= 1 ) tolerance.Remove( other );
			else tolerance[other] = left;
		}
		return before;
	}

	/// <summary><see cref="VotvShared.EatFood"/>: a bite of something with no prop behind it.</summary>
	public bool Eat( string propId, string displayName ) => Eat( propId, displayName, null, null );

	/// <summary>
	/// Takes one bite of an item using VotV's per-bite values. <paramref name="meta"/> carries its opened and temperature
	/// state. Returns false, leaving the item untouched, outside VotV mode, while passed out or asleep, when it's empty,
	/// sealed, frozen or scalding, when too full, or when sick of it.
	/// </summary>
	internal bool Eat( string propId, string displayName, VotvPropMeta meta, string actorClass )
	{
		if ( !system.IsVotvMode || !Player.IsValid() || Busy ) return false;
		var id = propId ?? "";
		var cls = meta?.ActorClass ?? actorClass;
		if ( IsEmpty( id, cls ) ) { system.Toast( "It's empty." ); return false; }
		if ( IsSealed( id, cls, meta ) )
		{
			system.Toast( Family( id, cls ) == "can" ? "The can is sealed. Put it down, look at it and open it with a tool [E]."
				: "It's sealed. Put it down, look at it and open it [E]." );
			return false;
		}
		var kelvin = meta?.Temperature ?? 293;
		if ( kelvin <= 273 ) { system.Toast( "Too cold! Heat it up first." ); return false; }
		if ( kelvin >= 348 )
		{
			system.Toast( "Too hot!" );
			system.Effects.Ignite( 1.5f );
			return false;
		}

		var text = $"{id} {displayName}".ToLowerInvariant();
		var row = Lookup( id, displayName, cls );
		var health = Math.Clamp( row.Health, -50, 40 );
		var poisoned = text.Contains( "poison" );
		var infested = text.Contains( "infested" );
		var effects = system.Effects;

		if ( Food >= 100 && !(health != 0 && Health <= 80) )
		{
			system.Toast( "I'm not hungry." );
			return false;
		}
		// Starving, anything goes down.
		var sick = Tolerate( id.Length > 0 ? id : displayName ?? "", row ) > 2;
		if ( sick && Food > 15 )
		{
			system.Toast( "I'm sick of eating this." );
			return false;
		}

		// Warm food feeds up to 20% more.
		var warm = kelvin > 303 ? MathX.Lerp( 1, 1.2f, (kelvin - 273.15f - 20) / 40 ) : 1;
		Food = MathF.Min( 100, Food + Math.Clamp( row.Food, 0, 100 ) * warm * MathX.Lerp( 1, .5f, coffeePower ) );
		var sleep = Math.Clamp( row.Sleep, 0, 100 );
		Sleep = MathF.Min( 100, Sleep + sleep * (1 - coffeePower) );
		// shortcut: the cup and soda graphs that raise coffeePower weren't decoded; a full cup (2 x 15 sleep) adds 0.2.
		coffeePower = MathF.Min( 1, coffeePower + sleep / 150 );
		if ( health > 0 ) Health = MathF.Min( 100, Health + health );
		Voice( $"/Game/audio/ui/{EatSounds[Math.Clamp( row.Type, 0, 3 )]}{Random.Shared.Next( 1, 4 )}" );

		// prop_snack_beer: each sip costs health and runs addEffect('nausea', 2, 10).
		if ( Family( id, cls ) == "beer" )
		{
			effects.Add( "nausea", 2, 10 );
			TakeDamage( -health, "Beer", false );
			return true;
		}
		// prop_food_funnyshroom: addEffect('lsd'); prop_food_spng: addEffect('foodPoison', 40, 10).
		if ( id.StartsWith( "funnyshroom", StringComparison.OrdinalIgnoreCase ) || id.StartsWith( "fshroom", StringComparison.OrdinalIgnoreCase ) )
			effects.Add( "lsd", 0, 0 );
		if ( id.Equals( "shroom_spng", StringComparison.OrdinalIgnoreCase ) )
		{
			effects.Add( "foodPoison", 40, 10 );
			return true;
		}
		// A poisoned MRE item: prop_food_mre sets poison_strength 4-6 and poison_delay 10-15 s, which prop_food passes to
		// addEffect('foodPoison'). Other bad bites (negative health rows) hit as foodPoison too: one hit of
		// rand(str/2, str) after the delay, so str = 4/3 of the row's harm.
		if ( poisoned ) effects.Add( "foodPoison", Random.Shared.Float( 4, 6 ), Random.Shared.Float( 10, 15 ) );
		else if ( (infested ? 4 : MathF.Max( 0, -health )) is var harm && harm > 0 ) effects.Add( "foodPoison", harm * 4 / 3, 4 );
		return true;
	}

	// ---------------------------------------------------------------- healing

	/// <summary>Uses a carried medkit, pills or bandage up, or unpacks the first aid kit. False if nothing happened.</summary>
	public bool Heal( VotvItem item )
	{
		if ( item == null ) return false;
		if ( Medical( item.PropId, item.ActorClass ) is not { } amount ) return false;
		if ( amount == MedkitPack ) return system.Tools.UnpackMedkit( item );
		if ( !Mend( amount ) ) return false;
		system.Inventory.Consume( item );
		return true;
	}

	/// <summary>The same for one lying in the world.</summary>
	public bool Heal( GameObject go )
	{
		if ( !go.IsValid() ) return false;
		var meta = VotvInventory.EnsureMeta( go );
		if ( Medical( meta.PropId, meta.ActorClass ) is not { } amount ) return false;
		if ( amount == MedkitPack ) return system.Tools.UnpackMedkit( go );
		if ( !Mend( amount ) ) return false;
		system.Tools.RemoveWorld( go );
		return true;
	}

	bool Mend( float amount )
	{
		if ( !system.IsVotvMode || !Player.IsValid() || Busy ) return false;
		if ( amount == SleepPills )
		{
			Sleep = MathF.Max( 5f, Sleep - 30f );
			system.Effects.Add( "sleepy", 1f, 90f );
			Voice( "/Game/audio/ui/eat_soft1" );
			system.Toast( "Took sleeping pills — feeling drowsy..." );
			return true;
		}
		if ( amount == VaccineShot )
		{
			system.Effects.Clear();
			system.Effects.Add( "vaccine", 1f, 300f );
			Health = MathF.Min( 100f, Health + 25f );
			Voice( "/Game/audio/effects/player_hurt_0" );
			system.Toast( "Injected vaccine — infection & poison purged." );
			// prop_vaccine use (341): progressAchievement('vaccine').
			VotvAdvancements.Report( Scene, "vaccine" );
			return true;
		}
		if ( amount == CancerMeds )
		{
			Health = MathF.Min( 100f, Health + 35f );
			system.Effects.Clear();
			Voice( "/Game/audio/ui/eat_soft1" );
			system.Toast( "Took anti-radiation meds (+35 HP)." );
			return true;
		}
		var bleeding = system.Effects.Has( "bloodLoss" );
		if ( Health >= 100 && !bleeding ) { system.Toast( "I do not need it right now." ); return false; }
		var gained = MathF.Min( 100 - Health, amount );
		Health += gained;
		VotvShared.Play( "use", Player.EyePosition );
		system.Toast( $"You treated your wounds (+{MathF.Ceiling( gained ):0} HP)." );
		return true;
	}

	void Voice( string sound ) => VotvAudio.PlayNetworked( sound, Player.EyePosition, .8f, 1, 600 );

	// ---------------------------------------------------------------- beds and sleep

	/// <summary>A sleepable bed, mattress or laid-out sleeping bag, by its object, prop or model name.</summary>
	public static bool IsBed( GameObject go )
	{
		for ( var depth = 0; depth < 3 && go.IsValid() && go is not Sandbox.Scene; depth++, go = go.Parent )
		{
			var meta = go.GetComponent<VotvPropMeta>();
			if ( BedName( go.Name ) || BedName( meta?.ActorClass ) || BedName( meta?.PropId ) || BedName( meta?.ModelPath )
				|| BedName( go.GetComponent<ModelRenderer>()?.Model?.ResourcePath ) || BedName( go.GetComponent<ModelCollider>()?.Model?.ResourcePath ) )
				return true;
		}
		return false;
	}

	static bool BedName( string name )
	{
		if ( string.IsNullOrEmpty( name ) ) return false;
		bool Has( string word ) => name.Contains( word, StringComparison.OrdinalIgnoreCase );
		// Not the broken bunk, its debris, the bedside table or a rolled-up sleeping bag.
		return (Has( "bunkbed" ) || Has( "mattress" ) || Has( "sleepingbag" ) || Has( "bed_C" ))
			&& !(Has( "broken" ) || Has( "debris" ) || Has( "bedside" ) || Has( "wrap" ) || Has( "rolled" ));
	}

	/// <summary>True while lying in bed watching the outdoor sleepCam timelapse.</summary>
	public bool Sleeping => state == State.Sleeping;

	/// <summary>Starts sleeping on a bed, or wakes if already asleep.</summary>
	public void StartSleep( GameObject onto )
	{
		if ( !system.IsVotvMode || !Player.IsValid() || Down || system.Ragdoll.Active || system.Dream.Active ) return;
		if ( state == State.Sleeping ) { Wake( "You wake up." ); return; }
		// mainGamemode: no lying down at sleep >= 99, or while starving (food <= 10).
		if ( Sleep >= 99 ) { system.Toast( "You're not tired." ); return; }
		if ( Food <= 10 ) { system.Toast( "You're too hungry to sleep." ); return; }
		system.CloseModal();
		system.Interact.Reset();
		system.Tools.Unequip();
		system.Movement.ExtinguishFlashlight();
		state = State.Sleeping;
		sinceState = 0;
		bed = onto;
		bedPoint = Player.WorldPosition;
		aimingAtBed = false;
		dreamCheckTimer = 16f;
		sleepBlink = 1f;
		restAudio = VotvAudio.Loop( "/Game/audio/ambience/ambience_dream", Player.EyePosition, .14f, channel: VotvAudio.Channel.Ambience );
	}

	/// <summary>Tells the host clock whether this player is in bed (it runs 20x faster while everyone is).</summary>
	void ReportSleeping( bool asleep )
	{
		if ( asleep == reportedAsleep ) return;
		reportedAsleep = asleep;
		VotvDayNight.Find( Scene )?.RequestSleeping( asleep );
	}

	bool reportedAsleep;
	/// <summary>Smooth bed time dilation 1..20 (mainGamemode SetGlobalTimeDilation(20)), eased in and out.</summary>
	float sleepSpeed = 1;
	float dreamCheckTimer = 16f;
	float sleepBlink;

	void Wake( string message )
	{
		state = State.Awake;
		bed = null;
		sleepBlink = .7f;
		StopRest();
		if ( message != null ) system.Toast( message );
	}

	/// <summary>Called by <see cref="VotvDream"/> when the player completes or jolts awake from a nightmare.</summary>
	internal void ApplyDreamResult( bool survived )
	{
		if ( survived )
		{
			Sleep = MathF.Min( 100f, Sleep + 30f );
			return;
		}
		Sleep = MathF.Max( 5f, Sleep - 12f );
		Food = MathF.Max( 5f, Food - 5f );
		sinceHurt = 0;
		// Brief jolt awake (mirrors mainGamemode's wake-up punch).
		if ( Player.IsValid() && Player.Body.IsValid() )
		{
			var dir = Rotation.FromYaw( Random.Shared.Float( 0f, 360f ) ).Forward;
			Player.Body.Velocity += dir * 90f + Vector3.Up * 65f;
		}
	}

	/// <summary>
	/// VotV's outdoor sleep camera (mainGamemode SetViewTargetWithBlend(@sleepCam)): watches the Alpha Base and sky
	/// from untitled_1's CameraActor sleepCam while time accelerates 20x.
	/// </summary>
	public void SleepCamera( ref CameraView view )
	{
		if ( state != State.Sleeping ) return;
		var dn = VotvDayNight.Find( Scene );
		if ( dn.IsValid() && dn.HasSleepCam )
		{
			view.Position = dn.SleepCamPosition;
			view.Rotation = dn.SleepCamRotation;
			view.FieldOfView = dn.SleepCamFov;
			return;
		}
		// Fallback on maps without a sleepCam actor: elevated outdoor sky vantage.
		var anchor = Player.IsValid() ? Player.WorldPosition : Vector3.Zero;
		view.Position = anchor + new Vector3( 360f, 180f, 240f );
		view.Rotation = Rotation.From( -28f, -155f, 0f );
		view.FieldOfView = 110f;
	}

	void StopRest()
	{
		restAudio?.Stop();
		restAudio = null;
	}

	/// <summary>
	/// VotV has no seat on its bunk beds, so use on one is picked up here, ahead of the action menu's first row (a loose
	/// bed can still be grabbed with RMB, or by scrolling to another row).
	/// </summary>
	void AimAtBed( bool free )
	{
		aimingAtBed = false;
		if ( !free || system.Movement.Seated || system.Interact.Grabbing || system.Interact.Selected > 0 ) return;
		var eye = Player.EyeTransform;
		var hit = Scene.Trace.Ray( eye.Position, eye.Position + eye.Forward * BedReach ).IgnoreGameObjectHierarchy( Player.GameObject ).Run();
		var go = hit.Collider?.GameObject ?? hit.GameObject;
		if ( !hit.Hit || !IsBed( go ) ) return;
		aimingAtBed = true;
		if ( !Input.Pressed( "use" ) || system.Movement.JustStood ) return;
		Input.Clear( "use" );
		StartSleep( go );
	}

	// ---------------------------------------------------------------- tick

	/// <summary>VotV mode only, before the movement update. Fall damage comes in from VotvMovement.</summary>
	public void Update( bool free )
	{
		if ( !Player.IsValid() ) return;
		switch ( state )
		{
			case State.Dead:
				if ( sinceState >= DeathSeconds ) Respawn();
				return;
			case State.Fainted:
				if ( sinceState < FaintSeconds ) return;
				system.Ragdoll.Stop();
				state = State.Awake;
				Sleep = MathF.Max( Sleep, 15 );
				system.Toast( Food < 20 ? "You come to. Eat something." : "You come to. Find a bed." );
				return;
		}

		ReportSleeping( state == State.Sleeping );
		sleepSpeed = sleepSpeed.Approach( state == State.Sleeping ? VotvDayNight.SleepDilation : 1, Time.Delta * (state == State.Sleeping ? 15 : 40) );
		var speed = Player.Velocity.Length * CmPerInch;
		var moving = !system.Movement.Seated;
		var sprint = moving ? Math.Clamp( (speed - 400) / 400, 0, 1 ) : 0;
		var hunger = VotvDayNight.Hunger( Scene );
		var tiredness = VotvDayNight.Tiredness( Scene );
		system.Effects.Update( state == State.Sleeping );
		// mainGamemode: coffee wears off asleep (dt/360), and barely at all awake (dt/250000).
		coffeePower = MathF.Max( 0, coffeePower - Time.Delta / (state == State.Sleeping ? 360 : 250000) );
		if ( Down ) return;
		if ( hunger ) Food = MathF.Max( 0, Food - Time.Delta * sleepSpeed / FoodSeconds * (1 + .5f * sprint) * system.Effects.FoodDrain );

		if ( state == State.Sleeping )
		{
			// mainPlayer asleep: sleep += dt / 15 * bed.comfort under the 20x dilation (about 75 s for a full bar).
			Sleep = MathF.Min( 100, Sleep + Time.Delta * sleepSpeed / 15f * SleepComfort );
			if ( Food > 0 ) Health = MathF.Min( 100, Health + SleepHeal * Time.Delta );
			if ( restAudio != null )
			{
				restAudio.Position = Scene.Camera.IsValid() ? Scene.Camera.WorldPosition : Player.EyePosition;
			}
			// mainGamemode nightmare roll: Delay(500s / 20x = 25s) -> bedSleepProb() -> wakeup() + createDream().
			if ( VotvDayNight.Nightmares( Scene ) && Sleep < 92f && (dreamCheckTimer -= Time.Delta) <= 0f )
			{
				dreamCheckTimer = 25f;
				var dn = VotvDayNight.Find( Scene );
				var night = dn.IsValid() && (dn.TimeOfDay < .25f || dn.TimeOfDay > .80f);
				var prob = .22f + (Food < 40f ? .10f : 0f) + (Health < 60f ? .08f : 0f) + (night ? .10f : 0f);
				if ( Random.Shared.NextSingle() < MathF.Min( .50f, prob ) )
				{
					Wake( null );
					system.Dream.StartRandom();
					return;
				}
			}
			var key = sinceState > .5f && (Input.Keyboard.Pressed( "space" ) || Input.Pressed( "jump" ) || Input.Pressed( "use" ));
			// The bed was smashed or carried off, or we were moved away from it.
			var lost = !bed.IsValid() || Player.WorldPosition.Distance( bedPoint ) > 80;
			// H2: Wakes at sleep 100, food <= 20, or when a world event becomes active (no health condition).
			var worldEvent = VotvEventDirector.Find( Scene )?.ActiveEvent is { Length: > 0 };
			if ( key || lost || worldEvent || Sleep >= 100 || Food <= 20 )
			{
				Input.Clear( "jump" );
				Input.Clear( "use" );
				Wake( worldEvent ? "Something woke you up!" : lost ? "Your sleep was interrupted." : Food <= 20 && Sleep < 100 ? "You wake up hungry." : "You wake up." );
				return;
			}
		}
		else if ( tiredness )
		{
			Sleep = MathF.Max( 0, Sleep - Time.Delta / SleepSeconds * (1 + Math.Clamp( moving ? speed / 400 : 0, 0, 1 )) * system.Effects.SleepDrain
				- system.Effects.SleepLoss * Time.Delta );
		}

		Needs( hunger, tiredness );
		if ( state == State.Awake && !Down ) AimAtBed( free );
	}

	float foodSleeperTimer = 20f;

	void Needs( bool hunger, bool tiredness )
	{
		// H4 ticker_foodSleeper (20 s tick): food < 20 faints with chance (1 - food/20) and takes 5 dmg at food <= 0; sleep <= 0 faints.
		if ( state == State.Awake && (foodSleeperTimer -= Time.Delta) <= 0 )
		{
			foodSleeperTimer = 20f;
			if ( hunger && Food < 20 )
			{
				if ( Food <= 0 && VotvDayNight.Damage( Scene ) )
				{
					Health = MathF.Max( 0, Health - 5f );
					if ( Health <= 0 ) { system.Toast( "You starved." ); Die(); return; }
				}
				if ( Random.Shared.NextSingle() < 1f - Math.Clamp( Food / 20f, 0f, 1f ) )
				{
					system.Toast( "You fainted from hunger!" );
					Faint();
					return;
				}
			}
			if ( tiredness && Sleep <= 0 ) { Faint(); return; }
		}

		if ( hunger )
		{
			if ( Food <= 0 && !starvingWarned ) { starvingWarned = true; system.Toast( "You are starving!" ); Rumble(); }
			else if ( Food < 15 && !hungryWarned ) { hungryWarned = true; system.Toast( "You're very hungry." ); Rumble(); }
			// mainPlayer.hungerSound: likelier the emptier you are, never above half full.
			if ( sinceRumble > 20 )
			{
				sinceRumble = 0;
				if ( Random.Shared.Float( 0, 1 ) < (1 - Food / 100 * 2) * 2 ) Rumble();
			}
		}
		if ( Food > 1 ) starvingWarned = false;
		if ( Food >= 15 ) hungryWarned = false;

		if ( state != State.Awake || !tiredness ) return;
		if ( Sleep < 15 && (!tiredWarned || sinceYawn > 25) )
		{
			tiredWarned = true;
			sinceYawn = 0;
			sinceYawnShown = 0;
			// The pak has no yawn sound.
			system.Toast( "*yawn*  You can barely keep your eyes open." );
		}
		if ( Sleep >= 20 ) tiredWarned = false;
	}

	void Rumble() => VotvAudio.PlayNetworked( $"/Game/audio/ui/hungry-0{Random.Shared.Next( 1, 10 )}", Player.WorldPosition + Vector3.Up * 40, .6f, 1, 300 );

	// ---------------------------------------------------------------- HUD

	const string Css = """
		.vs { font-family: Consolas; font-size: 13px; color: #e8e8e8; pointer-events: none; }
		.vs .full { position: absolute; left: 0px; top: 0px; width: 100%; height: 100%; flex-direction: column; justify-content: center; align-items: center; gap: 12px; }
		.vs .hurt { box-shadow: inset 0px 0px 180px 60px #b00000; }
		.vs .dark { background-color: #000000; }
		.vs .big { font-size: 30px; text-shadow: 1px 1px 4px #000000; }
		.vs .sub { font-size: 16px; color: #9aa3b0; }
		.vs .dock { position: absolute; left: 20px; bottom: 20px; width: 250px; flex-direction: column; align-items: flex-start; gap: 6px; }
		.vs .badges { flex-direction: row; flex-wrap: wrap; gap: 4px; width: 250px; }
		.vs .badge { padding: 2px 7px; font-size: 11px; font-weight: bold; color: #101010; border-radius: 2px; }
		.vs .card { width: 250px; flex-direction: column; gap: 6px; padding: 10px 12px; background-color: #10130fb8; border: 1px solid #8a8f8266; }
		.vs .stat { flex-direction: row; align-items: center; gap: 8px; }
		.vs .tag { width: 62px; flex-shrink: 0; font-weight: bold; }
		.vs .bar { flex-grow: 1; height: 9px; background-color: #00000099; border: 1px solid #ffffff33; }
		.vs .fill { height: 100%; }
		.vs .num { width: 38px; flex-shrink: 0; justify-content: flex-end; }
		.vs .stat.low .tag, .vs .stat.low .num { color: #ff5a4a; }
		.vs .clock { position: absolute; left: 0px; top: 8px; width: 100%; justify-content: center; font-size: 12px; color: #d4dacdb0; text-shadow: 1px 1px 2px #000000; }
		.vs .prompt { position: absolute; left: 53%; top: 43%; background-color: #e8e8e8e6; color: #101010; padding: 2px 8px; font-size: 15px; }
		.vs .sleep-vignette { position: absolute; left: 0px; top: 0px; width: 100%; height: 100%; box-shadow: inset 0px 0px 180px 55px #000000cc; }
		.vs .sleep-bar { position: absolute; left: 0px; bottom: 34px; width: 100%; flex-direction: column; align-items: center; gap: 6px; }
		.vs .sleep-clock { font-size: 26px; color: #f0f4e8e6; text-shadow: 0px 2px 8px #000000; letter-spacing: 2px; }
		.vs .sleep-stats { font-size: 14px; color: #c4d0c4dd; background-color: #0b0e0aa8; border: 1px solid #8a8f8255; padding: 5px 14px; }
		""";

	GameObject hud;
	Panel card, vignette, haze, dark, prompt, badges, sleepVignette, sleepBar;
	string badgeKey;
	Label darkTitle, darkSub, clockLabel, sleepClock, sleepStats;
	readonly (Panel Row, Panel Fill, Label Number)[] bars = new (Panel, Panel, Label)[3];
	float darkness;

	void BuildHud()
	{
		hud = new GameObject( true, "VotV survival HUD" ) { NetworkMode = NetworkMode.Never };
		var screen = hud.AddComponent<ScreenPanel>();
		screen.ZIndex = 95;
		var root = screen.GetPanel();
		root.StyleSheet.AddInline( Css, "votv-survival" );
		root.AddClass( "vs" );
		haze = root.Add.Panel( "full" );
		vignette = root.Add.Panel( "full hurt" );
		sleepVignette = root.Add.Panel( "sleep-vignette" );
		sleepBar = root.Add.Panel( "sleep-bar" );
		sleepClock = sleepBar.Add.Label( "", "sleep-clock" );
		sleepStats = sleepBar.Add.Label( "", "sleep-stats" );
		dark = root.Add.Panel( "full dark" );
		darkTitle = dark.Add.Label( "", "big" );
		darkSub = dark.Add.Label( "", "sub" );
		prompt = root.Add.Label( "[E] Sleep", "prompt" );
		clockLabel = root.Add.Label( "", "clock" );
		var dock = root.Add.Panel( "dock" );
		badges = dock.Add.Panel( "badges" );
		badgeKey = null;
		card = dock.Add.Panel( "card" );
		var stats = new[] { ("HP", "#e0453a"), ("FOOD", "#e89b2c"), ("SLEEP", "#3fb6e8") };
		for ( var i = 0; i < stats.Length; i++ )
		{
			var row = card.Add.Panel( "stat" );
			row.Add.Label( stats[i].Item1, "tag" );
			var fill = row.Add.Panel( "bar" ).Add.Panel( "fill" );
			fill.Style.Set( "background-color", stats[i].Item2 );
			bars[i] = (row, fill, row.Add.Label( "", "num" ));
		}
		darkness = 0;
	}

	public void UpdateHud()
	{
		if ( !system.IsVotvMode ) { ClearHud(); return; }
		if ( !hud.IsValid() ) BuildHud();

		var values = new[] { Health, Food, Sleep };
		for ( var i = 0; i < bars.Length; i++ )
		{
			var (row, fill, number) = bars[i];
			fill.Style.Width = Length.Percent( values[i] );
			VotvUi.Set( number, $"{MathF.Ceiling( values[i] ):0}%" );
			row.SetClass( "low", values[i] < 20 );
		}
		var sleeping = state == State.Sleeping;
		VotvUi.Show( card, !Down && !sleeping && !system.Dream.Active && VotvSettings.ShowStats );
		VotvUi.Show( prompt, aimingAtBed && !system.ModalOpen && !system.Dream.Active );
		// The Day Tracker: "Day N · HH:MM" (daynightCycle.timeZ), subtle at the top of the screen.
		var clock = VotvDayNight.Find( Scene );
		VotvUi.Set( clockLabel, clock.IsValid() && !Down && !sleeping && !system.Dream.Active && VotvSettings.ShowStats ? $"Day {clock.DayNumber} · {clock.Clock}" : "" );
		UpdateBadges();

		var hurt = MathF.Max( 0, .8f - sinceHurt ) + (Health < 25 && !Down ? .25f : 0);
		VotvUi.Show( vignette, hurt > .01f );
		vignette.Style.Opacity = MathF.Min( .75f, hurt );

		// A heavy-eyelids pulse of blur and dimming while very tired.
		var drowsy = state == State.Awake && !system.Dream.Active && Sleep < 15 ? MathF.Max( 0, 1 - MathF.Abs( sinceYawnShown - 1.5f ) / 1.5f ) : 0;
		VotvUi.Show( haze, drowsy > .01f );
		haze.Style.Set( "backdrop-filter", $"blur( {drowsy * 5:0.0}px )" );
		haze.Style.Set( "background-color", $"rgba( 0, 0, 0, {drowsy * .45f:0.00} )" );

		// Outdoor sleepCam overlay: unobstructed view of the sky & Alpha Base with a subtle vignette & live timelapse clock.
		VotvUi.Show( sleepVignette, sleeping );
		VotvUi.Show( sleepBar, sleeping );
		if ( sleeping )
		{
			var timeText = clock.IsValid() ? $"{clock.Tracker}   ·   {clock.TimeScale:0.#}x" : "Sleeping...";
			VotvUi.Set( sleepClock, timeText );
			VotvUi.Set( sleepStats, $"SLEEP {Sleep:0}%   ·   FOOD {Food:0}%   ·   HP {Health:0}%      [SPACE / E] Wake up" );
		}

		// Brief eye-close blink when entering/exiting sleep; solid dark only when fainted or dead.
		sleepBlink = MathF.Max( 0f, sleepBlink - Time.Delta * 2.6f );
		var target = state switch { State.Fainted => .96f, State.Dead => 1f, _ => sleepBlink };
		darkness = state is State.Fainted or State.Dead
			? darkness.Approach( target, Time.Delta * (target > darkness ? .8f : 1.6f) )
			: target;
		VotvUi.Show( dark, darkness > .01f );
		dark.Style.Opacity = darkness;
		VotvUi.Set( darkTitle, state switch
		{
			State.Dead => "You passed out...",
			State.Fainted => "You fainted from exhaustion...",
			_ => ""
		} );
		VotvUi.Set( darkSub, "" );
	}

	/// <summary>Effect pills above the card, rebuilt only when their text changes; hidden when nothing is active.</summary>
	void UpdateBadges()
	{
		var list = Down ? new List<(string Text, string Color)>() : system.Effects.Badges();
		var key = string.Join( "|", list.Select( b => b.Text ) );
		if ( key == badgeKey ) return;
		badgeKey = key;
		badges.DeleteChildren( true );
		VotvUi.Show( badges, list.Count > 0 );
		foreach ( var (text, color) in list )
			badges.Add.Label( text, "badge" ).Style.Set( "background-color", color );
	}

	public void ClearHud()
	{
		if ( hud.IsValid() ) hud.Destroy();
		hud = null;
	}
}
