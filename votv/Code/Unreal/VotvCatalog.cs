using System;
using System.Collections.Generic;
using System.Linq;

namespace Votv.Unreal;

/// <summary>
/// VotV's item tables read straight from the pak: list_props (mesh, name, mass, flags per prop id), list_breakableProps
/// (health, impact resistance and gibs) and list_lootTable (weighted contents). Engine-independent so tools/probe can
/// check it; the s&box side turns <see cref="Prop.Mesh"/> into a mount URL.
/// </summary>
public sealed class VotvCatalog
{
	public sealed class Prop
	{
		public string Id;
		/// <summary>Package path of the mesh, e.g. "/Game/meshes/mre/mre2", or null.</summary>
		public string Mesh;
		public string DisplayName;
		public string Description;
		/// <summary>The Blueprint the prop spawns as (spawnAsObject), e.g. "prop_food_mre_C", or null for a plain prop_C.</summary>
		public string Class;
		/// <summary>enum_spawnmenuTabs index (4 = food).</summary>
		public int Category;
		public int Price;
		public float MassMultiply = 1;
		public float VolumeMultiply = 1;
		public string CraftTag;
		public bool Heavy, CanHold = true, CanCollect = true;
	}

	public sealed class Breakable
	{
		public string Id;
		public float Health, Damage, ImpactResistance, DamageResistance = 1;
		/// <summary>Gibs spawned on break: list_props id and its transform relative to the broken prop (Unreal space).</summary>
		public List<(string Prop, UMatrix Transform)> Gibs = new();
		public float ScatterRadius;
	}

	/// <summary>One recipe from list_craftRecipes (189 recipes in 0.9.0n).</summary>
	public sealed class CraftRecipe
	{
		public string Id;
		public List<string> Ingredients = new();
		public List<string> DepletingIngredients = new();
		public List<string> Results = new();
		public string Blueprint;
		public bool Reverse, Hidden, Funny;
	}

	/// <summary>One wearable row from list_equipment (34 wearables in 0.9.0n).</summary>
	public sealed class Equipment
	{
		public string Id, Tag;
		public int SlotType;
		public bool Singular = true;
	}

	/// <summary>One plant row from list_farmPlants (57 plants in 0.9.0n).</summary>
	public sealed class FarmPlant
	{
		public string Id, DisplayName, Drop, GrowMesh, RipeMesh;
		public int MinAmount = 1, MaxAmount = 1;
		public float GrowRate = 3600f, MaxDryness = 7200f;
		public bool Nocturnal, CanGrowInPots = true, CanGrowInGround = true;
		public float[] Size = { 1f, 1f, 1f };
	}

	/// <summary>One achievement or advancement row from list_achievements / list_advancements.</summary>
	public sealed class Achievement
	{
		public string Id, DisplayName, Description;
		public int Target = 1, Award;
		public bool IsAdvancement;
	}

	/// <summary>One character email response bucket from list_charactersSignalResponse.</summary>
	public sealed class SignalResponseSet
	{
		public string Character;
		public Dictionary<string, (List<string> Topics, List<string> Bodies)> Buckets = new( StringComparer.OrdinalIgnoreCase );
	}

	/// <summary>One scripted special signal email from list_specialResponses.</summary>
	public sealed class SpecialResponse
	{
		public string Id, Character;
		public List<string> Topics = new();
		public List<string> Messages = new();
	}

	/// <summary>One dated story event row from list_events (69 rows in 0.9.0n).</summary>
	public sealed class StoryEvent
	{
		public string Id, SpecialTrigger;
		public int Day, Hour, Minute;
		public int AtMinute => Day * 1440 + Hour * 60 + Minute;
	}

	/// <summary>One help manual entry from list_help (104 topics in 0.9.0n).</summary>
	public sealed class HelpTopic
	{
		public string Id, Name, Description, SubCategory;
		public int Category;
		public bool Spoiler;
	}

	/// <summary>A list_physSound row (struct_physSound): sound object paths ("/Game/audio/..."), null where the row has None.</summary>
	public sealed class PhysSound
	{
		public string Step, Impact, Soft, Damaged, Destroyed, Scrape;
		public bool StaticSound = true;
	}

	/// <summary>
	/// lib.physSound's result for a physical material that is not a row (or none): only step = foot_def_Cue, so impacts,
	/// grabs, damage, breaking and scraping are silent.
	/// </summary>
	public static readonly PhysSound DefaultPhysSound = new() { Step = "/Game/audio/effects/physics/footsteps/foot_def_Cue" };

	public Dictionary<string, Prop> Props { get; } = new( StringComparer.OrdinalIgnoreCase );
	public Dictionary<string, Breakable> Breakables { get; } = new( StringComparer.OrdinalIgnoreCase );
	/// <summary>list_physSound rows by physical material name (lib.physSound looks up GetDisplayName(physMat)).</summary>
	public Dictionary<string, PhysSound> PhysSounds { get; } = new( StringComparer.OrdinalIgnoreCase );
	/// <summary>list_lootTable rows: item id, max amount, chance (0..1).</summary>
	public Dictionary<string, List<(string Item, int Amount, float Weight)>> Loot { get; } = new( StringComparer.OrdinalIgnoreCase );
	public List<CraftRecipe> Recipes { get; } = new();
	public Dictionary<string, Equipment> Equipments { get; } = new( StringComparer.OrdinalIgnoreCase );
	public Dictionary<string, FarmPlant> FarmPlants { get; } = new( StringComparer.OrdinalIgnoreCase );
	public List<Achievement> Advancements { get; } = new();
	public List<Achievement> Achievements { get; } = new();
	public List<SignalResponseSet> SignalResponses { get; } = new();
	public Dictionary<string, SpecialResponse> SpecialResponses { get; } = new( StringComparer.OrdinalIgnoreCase );
	public List<StoryEvent> StoryEvents { get; } = new();
	public List<HelpTopic> HelpTopics { get; } = new();
	public List<string> Warnings { get; } = new();

	const string Tables = "VotV/Content/main/datatables/";

	/// <summary>
	/// list_props atvup_* rows (store "upgrades") to the enum_physicalModules id the ATV installs (VotvAtv.UpgradeIds;
	/// 13, guns, is dead in VotV).
	/// </summary>
	static readonly Dictionary<string, int> AtvUpgrades = new( StringComparer.OrdinalIgnoreCase )
	{
		["atvup_lights"] = 8, ["atvup_bumper"] = 9, ["atvup_solar"] = 10, ["atvup_belt"] = 11, ["atvup_container"] = 12,
		["atvup_guns"] = 13, ["atvup_floaties"] = 14, ["atvup_map"] = 15, ["atvup_radio"] = 16, ["atvup_aircontrol"] = 17,
		["atvup_fly"] = 18, ["atvup_chargedEngine"] = 19, ["atvup_alternator"] = 33,
	};

	/// <summary>The physical module id of a list_props row, 0 if it isn't one.</summary>
	public static int ModuleOf( string id ) => id is not null && AtvUpgrades.TryGetValue( id, out var module ) ? module : 0;

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UnrealPak, VotvCatalog> Cache = new();

	/// <summary>The pak's catalog, read once and shared by the map reader and the runtime.</summary>
	public static VotvCatalog For( UnrealPak pak ) => Cache.GetValue( pak, Load );

	public static VotvCatalog Load( UnrealPak pak )
	{
		var catalog = new VotvCatalog();
		var classPaths = new Dictionary<string, string>();
		catalog.Read( pak, "list_props", ( pkg, id, row, texts ) =>
		{
			if ( Field<ObjectRef>( row, "spawnAsObject_" ) is { Index: < 0 } spawn ) classPaths[id] = pkg.ImportPackagePath( spawn.Index );
			catalog.Props[id] = new Prop
		{
			Id = id,
			Mesh = Field<ObjectRef>( row, "mesh_" ) is { Index: < 0 } mesh ? pkg.ImportPackagePath( mesh.Index ) : null,
			DisplayName = Field<string>( row, "displayName_" ) ?? texts.FirstOrDefault( t => t.Key.StartsWith( "displayName_" ) ).Value,
			Description = Field<string>( row, "description_" ),
			Class = Field<ObjectRef>( row, "spawnAsObject_" ) is { Index: < 0 } cls ? pkg.ObjectName( cls.Index ) : null,
			Category = EnumIndex( Field<string>( row, "category_" ) ),
			Price = Field( row, "price_", 0 ),
			MassMultiply = Field( row, "massMultiply_", 1f ),
			VolumeMultiply = Field( row, "volumeMultiply_", 1f ),
			CraftTag = Field<string>( row, "craftTag_" ),
			Heavy = Field( row, "heavy_", false ),
			CanHold = Field( row, "canHold_", true ),
			CanCollect = Field( row, "canCollect_", true ),
		};
		} );
		// A row with no displayName shows as its class's own prop: mre_poison_* spawn prop_food_mrePoison_*, whose
		// inherited default name is still "mre", so a poisoned MRE reads "MRE" like any other.
		var classNames = new Dictionary<string, string>();
		foreach ( var prop in catalog.Props.Values.Where( p => string.IsNullOrWhiteSpace( p.DisplayName ) ) )
			if ( ClassPropName( pak, classPaths.GetValueOrDefault( prop.Id ), classNames ) is { } shownAs && shownAs != prop.Id
				&& catalog.Props.GetValueOrDefault( shownAs ) is { DisplayName.Length: > 0 } shown )
				(prop.DisplayName, prop.Description) = (shown.DisplayName, shown.Description);
		catalog.Read( pak, "list_breakableProps", ( pkg, id, row, _ ) => catalog.Breakables[id] = new Breakable
		{
			Id = id,
			Health = Field( row, "health_", 100f ),
			Damage = Field( row, "damage_", 0f ),
			ImpactResistance = Field( row, "impactResistance_", 100f ),
			DamageResistance = Field( row, "damageResistance_", 1f ) is var r && r > 0 ? r : 1f,
			ScatterRadius = Field( row, "gibsScatter_radius_", 0f ),
			Gibs = (Field<List<object>>( row, "propGibs_" ) ?? new()).OfType<PropertyBag>().Select( g =>
			{
				var t = Field<PropertyBag>( g, "relativeTransform_" ) ?? new PropertyBag();
				return (Field<string>( g, "prop_" ) ?? "", UMatrix.FromQuat( t.Get<float[]>( "Rotation" ) ?? new[] { 0f, 0f, 0f, 1f },
					t.Get<float[]>( "Translation" ) ?? new float[3], t.Get<float[]>( "Scale3D" ) ?? new[] { 1f, 1f, 1f } ));
			} ).Where( g => g.Item1.Length > 0 && g.Item1 != "None" ).ToList(),
		} );
		catalog.Read( pak, "list_physSound", ( pkg, id, row, _ ) =>
		{
			string Sound( string prefix ) => Field<ObjectRef>( row, prefix ) is { Index: < 0 } s ? pkg.ImportPackagePath( s.Index ) : null;
			catalog.PhysSounds[id] = new PhysSound
			{
				Step = Sound( "step_" ), Impact = Sound( "impact_" ), Soft = Sound( "soft_" ), Damaged = Sound( "damaged_" ),
				Destroyed = Sound( "destroyed_" ), Scrape = Sound( "scrape_" ), StaticSound = Field( row, "staticSound_", true ),
			};
		} );
		catalog.Read( pak, "list_lootTable",( _, id, row, _ ) => catalog.Loot[id] = row.Values.OfType<List<object>>().SelectMany( l => l.OfType<PropertyBag>() ).Select( w => (
			Field<string>( w, "object_" ) ?? "", Field( w, "amount_", 1 ), Field( w, "weight_", 1f ) ) ).Where( x => x.Item1.Length > 0 && x.Item1 != "None" ).ToList() );

		static List<string> StringList( PropertyBag bag, string prefix ) =>
			(Field<List<object>>( bag, prefix ) ?? new()).OfType<string>().Where( s => !string.IsNullOrWhiteSpace( s ) && s != "None" ).ToList();
		static string TextOrStr( PropertyBag bag, Dictionary<string, string> texts, string prefix ) =>
			Field<string>( bag, prefix ) is { Length: > 0 } s ? s
			: texts.FirstOrDefault( t => t.Key.StartsWith( prefix, StringComparison.Ordinal ) ).Value ?? "";

		catalog.Read( pak, "list_craftRecipes", ( _, id, row, _ ) =>
		{
			var ingredients = StringList( row, "ingredients_" );
			var results = StringList( row, "result_" );
			if ( ingredients.Count == 0 || results.Count == 0 ) return;
			catalog.Recipes.Add( new CraftRecipe
			{
				Id = id,
				Ingredients = ingredients,
				DepletingIngredients = StringList( row, "depletingIngredients_" ),
				Results = results,
				Blueprint = Field<string>( row, "blueprint_" ) ?? "",
				Reverse = Field( row, "reverse_", false ),
				Hidden = Field( row, "hidden_", false ),
				Funny = Field( row, "funny_", false ),
			} );
		} );

		catalog.Read( pak, "list_equipment", ( _, id, row, _ ) =>
		{
			var tag = Field<string>( row, "tag_" );
			if ( string.IsNullOrEmpty( tag ) || tag == "None" ) tag = id;
			catalog.Equipments[id] = new Equipment
			{
				Id = id,
				Tag = tag,
				SlotType = Field( row, "type_", 0 ),
				Singular = Field( row, "singular_", true ),
			};
		} );

		catalog.Read( pak, "list_farmPlants", ( pkg, id, row, texts ) =>
		{
			var range = Field<float[]>( row, "amount_range_" );
			var minAmt = range is { Length: >= 1 } ? Math.Max( 1, (int)MathF.Round( range[0] ) ) : 1;
			var maxAmt = range is { Length: >= 2 } ? Math.Max( minAmt, (int)MathF.Round( range[1] ) ) : minAmt;
			catalog.FarmPlants[id] = new FarmPlant
			{
				Id = id,
				DisplayName = TextOrStr( row, texts, "displayName_" ) is { Length: > 0 } dn ? dn : id,
				Drop = Field<string>( row, "drop_" ) ?? "",
				GrowMesh = Field<ObjectRef>( row, "plantGrow_" ) is { Index: < 0 } gm ? pkg.ImportPackagePath( gm.Index ) : null,
				RipeMesh = Field<ObjectRef>( row, "plantRipe_" ) is { Index: < 0 } rm ? pkg.ImportPackagePath( rm.Index ) : null,
				MinAmount = minAmt,
				MaxAmount = maxAmt,
				GrowRate = MathF.Max( 60f, Field( row, "growRate_", 3600f ) ),
				MaxDryness = MathF.Max( 120f, Field( row, "maxDryness_", 7200f ) ),
				Nocturnal = Field( row, "nocturnal_", false ),
				CanGrowInPots = Field( row, "canGrowInPots_", true ),
				CanGrowInGround = Field( row, "canGrowInGround_", true ),
				Size = Field<float[]>( row, "size_" ) is { Length: >= 3 } sz ? sz : new[] { 1f, 1f, 1f },
			};
		} );

		void ReadAch( string table, List<Achievement> dest, bool isAdv ) => catalog.Read( pak, table, ( _, id, row, texts ) =>
		{
			var name = TextOrStr( row, texts, "displayName_" );
			if ( string.IsNullOrWhiteSpace( name ) || name.Equals( "counter", StringComparison.OrdinalIgnoreCase ) ) return;
			dest.Add( new Achievement
			{
				Id = id,
				DisplayName = name,
				Description = TextOrStr( row, texts, "desc_" ),
				Target = Math.Max( 1, Field( row, "progressTarget_", 1 ) ),
				Award = Field( row, "award_", 0 ),
				IsAdvancement = isAdv,
			} );
		} );
		ReadAch( "list_advancements", catalog.Advancements, true );
		ReadAch( "list_achievements", catalog.Achievements, false );

		string[] responseBuckets = { "normal_raw", "normal_low", "normal_noisy", "normal_clear", "interest_noisy", "interest_clear", "spooky_clear", "empty" };
		catalog.Read( pak, "list_charactersSignalResponse", ( _, id, row, _ ) =>
		{
			var set = new SignalResponseSet { Character = id.Replace( '_', '.' ) };
			foreach ( var bucket in responseBuckets )
			{
				if ( Field<PropertyBag>( row, bucket + "_" ) is not { } sub ) continue;
				var topics = StringList( sub, "topics_" );
				var bodies = StringList( sub, "responses_" );
				if ( bodies.Count > 0 ) set.Buckets[bucket] = (topics, bodies);
			}
			if ( set.Buckets.Count > 0 ) catalog.SignalResponses.Add( set );
		} );

		catalog.Read( pak, "list_specialResponses", ( _, id, row, _ ) =>
		{
			var chIdx = EnumIndex( Field<string>( row, "character_" ) );
			var chName = chIdx switch { 1 => "Dr. Ken", 2 => "Dr. Ena", 3 => "Dr. Max", _ => "Dr. Bao" };
			var msgs = StringList( row, "messages_" );
			if ( msgs.Count == 0 ) return;
			catalog.SpecialResponses[id] = new SpecialResponse
			{
				Id = id,
				Character = chName,
				Topics = StringList( row, "topics_" ),
				Messages = msgs,
			};
		} );

		catalog.Read( pak, "list_events", ( _, id, row, _ ) =>
		{
			var t = Field<float[]>( row, "time_" ) ?? Field<int[]>( row, "time_" )?.Select( v => (float)v ).ToArray();
			if ( t is not { Length: >= 3 } ) return;
			var spec = Field<string>( row, "specialTrigger_" );
			catalog.StoryEvents.Add( new StoryEvent
			{
				Id = id,
				Hour = Math.Clamp( (int)MathF.Round( t[0] ), 0, 23 ),
				Minute = Math.Clamp( (int)MathF.Round( t[1] ), 0, 59 ),
				Day = Math.Max( 1, (int)MathF.Round( t[2] ) ),
				SpecialTrigger = spec is null || spec == "None" ? "" : spec,
			} );
		} );
		catalog.StoryEvents.Sort( ( a, b ) => a.AtMinute.CompareTo( b.AtMinute ) );

		catalog.Read( pak, "list_help", ( _, id, row, texts ) =>
		{
			var name = TextOrStr( row, texts, "name_" );
			var desc = TextOrStr( row, texts, "description_" );
			if ( string.IsNullOrWhiteSpace( name ) || string.IsNullOrWhiteSpace( desc ) ) return;
			catalog.HelpTopics.Add( new HelpTopic
			{
				Id = id,
				Name = name,
				Description = desc,
				Category = EnumIndex( Field<string>( row, "category_" ) ),
				SubCategory = Field<string>( row, "subCategory_" ) ?? "",
				Spoiler = Field( row, "spoiler_", false ),
			} );
		} );
		return catalog;
	}

	/// <summary>A Blueprint class's default prop name (Default__X.name), following the template chain up to the parent that sets it.</summary>
	static string ClassPropName( UnrealPak pak, string gamePath, Dictionary<string, string> known, int depth = 0 )
	{
		if ( gamePath is null || !gamePath.StartsWith( "/Game/", StringComparison.Ordinal ) || depth > 8 ) return null;
		if ( known.TryGetValue( gamePath, out var found ) ) return found;
		string name = null;
		try
		{
			var pkg = new UnrealPackage( pak, "VotV/Content/" + gamePath[6..] );
			if ( pkg.Exports.FirstOrDefault( e => e.ObjectName.StartsWith( "Default__", StringComparison.Ordinal ) ) is { } cdo )
				name = PropertyReader.ReadTagged( pkg, pkg.ExportReader( cdo ) ).Get<string>( "name" ) is { Length: > 0 } own && own != "None" ? own
					: ClassPropName( pak, pkg.ImportPackagePath( cdo.TemplateIndex ), known, depth + 1 );
		}
		catch ( Exception ) { }
		return known[gamePath] = name;
	}

	void Read( UnrealPak pak, string table, Action<UnrealPackage, string, PropertyBag, Dictionary<string, string>> add )
	{
		try
		{
			var pkg = new UnrealPackage( pak, Tables + table );
			var r = pkg.ExportReader( pkg.FindExport( "DataTable" ) ?? throw new InvalidOperationException( "no DataTable" ) );
			PropertyReader.ReadTagged( pkg, r );
			PropertyReader.SkipObjectGuid( r );
			for ( var count = r.I32(); count > 0; count-- )
			{
				var id = pkg.Name( r );
				var start = r.Position;
				var texts = TextFields( pkg, r );
				r.Position = start;
				add( pkg, id, PropertyReader.ReadTagged( pkg, r ), texts );
			}
		}
		catch ( Exception ex ) { Warnings.Add( $"{table}: {ex.Message}" ); }
	}

	/// <summary>A row field by its name prefix (DataTable structs suffix each member with a number and GUID).</summary>
	static T Field<T>( PropertyBag bag, string prefix, T fallback = default ) =>
		bag.FirstOrDefault( kv => kv.Key.StartsWith( prefix, StringComparison.Ordinal ) ).Value is T value ? value : fallback;

	static int EnumIndex( string value ) =>
		value is not null && value.LastIndexOf( "NewEnumerator", StringComparison.Ordinal ) is var at && at >= 0
		&& int.TryParse( value[(at + "NewEnumerator".Length)..], out var n ) ? n : -1;

	/// <summary>
	/// The TextProperty values of one tagged property stream (PropertyReader skips FText), leaving the reader after it.
	/// </summary>
	public static Dictionary<string, string> TextFields( UnrealPackage pkg, ByteReader r )
	{
		var texts = new Dictionary<string, string>();
		while ( true )
		{
			var name = pkg.Name( r );
			if ( name == "None" ) return texts;
			var type = pkg.Name( r );
			var size = r.I32();
			r.I32(); // array index
			switch ( type )
			{
				case "StructProperty": pkg.Name( r ); r.Skip( 16 ); break;
				case "BoolProperty": r.U8(); break;
				case "ByteProperty": case "EnumProperty": pkg.Name( r ); break;
				case "ArrayProperty": case "SetProperty": pkg.Name( r ); break;
				case "MapProperty": pkg.Name( r ); pkg.Name( r ); break;
			}
			if ( r.U8() != 0 ) r.Skip( 16 );
			var start = r.Position;
			if ( type == "TextProperty" ) texts[name] = ReadText( pkg, r );
			r.Position = start + (type == "BoolProperty" ? 0 : size);
		}
	}

	/// <summary>
	/// One serialized FText (UE 4.27): its source string for Base and culture-invariant histories, the number of an
	/// AsNumber one, a string table key, or null for histories that only make sense at runtime (formats, dates).
	/// </summary>
	public static string ReadText( UnrealPackage pkg, ByteReader r )
	{
		r.U32(); // flags
		switch ( (sbyte)r.U8() )
		{
			case -1: return r.I32() != 0 ? r.FString() ?? "" : "";
			case 0: r.FString(); r.FString(); return r.FString() ?? "";
			case 4: // AsNumber: FFormatArgumentValue, then format options and culture (ignored)
				return (sbyte)r.U8() switch
				{
					0 => r.I64().ToString(),
					1 => ((ulong)r.I64()).ToString(),
					2 => r.F32().ToString( System.Globalization.CultureInfo.InvariantCulture ),
					3 => r.F64().ToString( System.Globalization.CultureInfo.InvariantCulture ),
					_ => null,
				};
			case 11:
				{
					var tableId = pkg.Name( r );
					var key = r.FString();
					return StringTableReader.Resolve( pkg.Pak, tableId, key ) ?? key;
				}
			default: return null;
		}
	}

	/// <summary>
	/// One roll of a loot row, seeded so every machine gets the same: each entry is in with probability weight,
	/// 1..amount of it, as "item xN". VotV rolls at runtime; this keeps its odds.
	/// </summary>
	public List<string> Roll( string row, string seed )
	{
		var items = new List<string>();
		if ( row is null || !Loot.TryGetValue( row, out var entries ) ) return items;
		var rng = new Random( StableHash( seed ?? row ) );
		foreach ( var (item, amount, weight) in entries )
			if ( rng.NextDouble() < weight ) items.Add( $"{item} x{rng.Next( 1, Math.Max( 1, amount ) + 1 )}" );
		return items;
	}

	public static int StableHash( string s )
	{
		var h = 2166136261u;
		foreach ( var c in s ) h = (h ^ c) * 16777619u;
		return (int)h;
	}

	/// <summary>"mre x3" to ("mre", 3); a bare id is one.</summary>
	public static (string Id, int Count) ParseItem( string entry )
	{
		if ( string.IsNullOrWhiteSpace( entry ) ) return ("", 0);
		var at = entry.LastIndexOf( " x", StringComparison.Ordinal );
		return at > 0 && int.TryParse( entry[(at + 2)..], out var n ) ? (entry[..at].Trim(), Math.Max( 1, n )) : (entry.Trim(), 1);
	}
}
