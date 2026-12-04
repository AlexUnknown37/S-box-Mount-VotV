using System;
using System.Collections.Generic;

namespace Votv;

public enum VotvItemKind
{
	Generic = 0,
	Paper = 1,
	Container = 2,
	Shovel = 3,
	Hook = 4,
	String = 5,
	Flashlight = 6,
	Drive = 7,
	Food = 8,
	Tool = 9,
	Atv = 10,
	Wrench = 11,
	Crowbar = 12,
	Hammer = 13,
	Module = 14,
	Keycard = 15,
	Poster = 16,
	GarbagePile = 17,
	MetalDetector = 18,
	TrashBag = 19,
	Sponge = 20,
	GasCan = 21,
	Medkit = 22,
	TrashHeap = 23,
	Fuse = 24,
	Floppy = 25,
	LogTape = 26,
	SecurityCamera = 27,
}

static class VotvItemKindExtensions
{
	/// <summary>The melee tools (VotvTools.StartMelee swings them): held and swung like s&box's crowbar, not on VotV's weapon_R.</summary>
	public static bool Swings( this VotvItemKind kind ) => kind is VotvItemKind.Crowbar or VotvItemKind.Hammer or VotvItemKind.Wrench
		or VotvItemKind.Shovel or VotvItemKind.Tool;
}

/// <summary>
/// Metadata attached to translated VotV props (notes, briefcases/containers, tools, collectibles) so both world
/// translation and the VotV player/inventory layer share one schema without coupling files.
/// </summary>
[Title( "VotV Prop Metadata" ), Category( "Voices of the Void" ), Icon( "inventory_2" )]
public sealed class VotvPropMeta : Component
{
	// Device rewards require a world item the host already knew about.
	internal bool ValidForRedemption { get; set; } = true;
	[Property] public int ContainerRevision { get; set; }

	[Property] public string ActorName { get; set; }
	[Property] public string ActorClass { get; set; }
	[Property] public string DisplayName { get; set; }
	[Property] public VotvItemKind Kind { get; set; }
	[Property] public string ModelPath { get; set; }
	[Property] public string NoteTitle { get; set; }
	[Property] public string NoteText { get; set; }
	[Property] public List<string> ContainerItems { get; set; } = new();
	[Property] public float ContainerCapacity { get; set; } = 100f;
	[Property] public float Weight { get; set; } = 1f;
	[Property] public bool CanCollect { get; set; } = true;
	/// <summary>VotV enum_physicalModules id for installable computer/radar/ATV modules (docs/computers.md §8.4).</summary>
	[Property] public int ModuleId { get; set; }
	/// <summary>VotV list_props / list_breakableProps row name (e.g. "wbox", "mre", "cubicle").</summary>
	[Property] public string PropId { get; set; }
	/// <summary>True for sealed supply crates (prop_container_sbox_C) that must be smashed open instead of browsed.</summary>
	[Property, Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool ContainerLocked { get; set; }
	/// <summary>Remaining bites/uses for multi-bite food items (0 = uninitialized / full uses from list_food).</summary>
	[Property] public int UsesLeft { get; set; }
	/// <summary>True once a sealed consumable (beer, wine, canned food, pizza box) has been opened.</summary>
	[Property] public bool Opened { get; set; }
	/// <summary>Food temperature in Kelvin (VotV default 293 K; frozen &lt;= 273 K, warm &gt; 303 K, burning &gt;= 348 K).</summary>
	[Property] public float Temperature { get; set; } = 293f;
	/// <summary>True once raw food has been cooked/heated (e.g. via microwave).</summary>
	[Property] public bool Cooked { get; set; }
}

/// <summary>Lightweight cross-subsystem runtime hooks populated by audio and player modules on scene start.</summary>
public static class VotvShared
{
	/// <summary>Plays a VotV pak sound path or alias at worldPos (volume, pitch). Registered by VotvAudio.</summary>
	public static Action<string, Vector3, float, float> PlaySound;

	/// <summary>Opens the VotV readable paper UI for (title, body). Registered by the VotV player UI.</summary>
	public static Action<string, string> OpenPaper;

	/// <summary>Opens the VotV storage container UI (briefcase, crate, ATV trunk). Registered by the VotV player UI.</summary>
	public static Action<VotvPropMeta> OpenContainer;

	/// <summary>True while the local player is toggled into VotV Player Controller mode (key P).</summary>
	public static Func<bool> IsVotvMode;

	/// <summary>Returns the VotvItemKind currently held in hand (or Generic if none). Registered by VotvPlayerSystem.</summary>
	public static Func<VotvItemKind> HeldItemKind;

	/// <summary>Returns the physical ModuleId of the held module (0 if none). Registered by VotvPlayerSystem.</summary>
	public static Func<int> HeldModuleId;

	/// <summary>Consumes the currently held item (e.g. when plugged into a physical module slot).</summary>
	public static Action ConsumeHeldItem;

	/// <summary>Drains up to needed fuel (0..100) from the held GasCan item; returns (drained, remaining). Registered by VotvPlayerSystem.</summary>
	public static Func<float, (float Drained, float Remaining)> DrainHeldFuel;

	/// <summary>Returns the PropId or DisplayName of the currently held item (or null). Registered by VotvPlayerSystem.</summary>
	public static Func<string> HeldItemName;

	/// <summary>Shows a brief VotV HUD hint/toast message on the local player's screen.</summary>
	public static Action<string> Toast;

	/// <summary>Called when a physical desk/radar module is inserted or removed: (moduleId, installed).</summary>
	public static Action<int, bool> OnModuleChanged;

	/// <summary>Resolves a VotV list_props row id (e.g. "mre", "coal", "cubicleP_0") to its real pak mount URL and metadata. Registered by VotvCatalog.</summary>
	public static Func<string, (string ModelUrl, string DisplayName, float Weight, bool CanCollect, VotvItemKind Kind)?> ResolvePropId;

	/// <summary>Applies tool/impact damage to a VotvBreakable target (returns true if target was breakable). Registered by VotvBreakable.</summary>
	public static Func<GameObject, float, Vector3, bool> DamageProp;

	/// <summary>Finds the nearest undug buried VotvDigSpot within maxRange of pos (for Metal Detector). Registered by VotvDigSpot.</summary>
	public static Func<Vector3, float, (Vector3 Position, string ItemId)?> NearestDigSpot;

	/// <summary>Host-authoritative dig at pos within radius (for Shovel). Returns a toast/summary if a spot was unearthed, else null.</summary>
	public static Func<Vector3, float, string> DigAt;

	/// <summary>Requests the host to thaw a static-settled VotvGarbagePile into a grabbable dynamic ball.</summary>
	public static Action<GameObject> ThawPile;

	/// <summary>True while the local player is physically holding this Rigidbody in front of them (prevents trash balls settling while held).</summary>
	public static Func<Rigidbody, bool> IsHeldBody;

	/// <summary>Requests the host to pull one loose trash prop out of a VotvTrashBits heap for a player.</summary>
	public static Func<GameObject, PlayerController, bool> PullTrashHeap;

	/// <summary>Unified 0.9.0n clock from VotvDayNight: (day starting at 0, hour 0..24, dayLengthSeconds).</summary>
	public static Func<(int Day, float Hour, float DayLength)> DayClock;

	/// <summary>Fired on the host by VotvDayNight at 00:00 rollover with the new day index (1, 2, ...).</summary>
	public static Action<int> OnNewDay;

	/// <summary>Fired on the host by VotvDayNight whenever the integer hour changes: (day, hour 0..23).</summary>
	public static Action<int, int> OnHourChanged;

	/// <summary>Current rain strength (0 = dry, 0.5..3.0 = raining/storm) from VotvWeather.</summary>
	public static Func<float> WeatherRain;

	/// <summary>Sends a host tower/fuse/tape/floppy command (e.g. "tower.repair cr1", "tower.fuse cr1") to VotvReceiver.</summary>
	public static Action<string> ReceiverCommand;

	/// <summary>Gets live tower healths (cr1, cr2, cr3, radio; -1 = offline, 0..8 = live fuses) from VotvReceiver.</summary>
	public static Func<(int Cr1, int Cr2, int Cr3, int Radio)> TowerHealth;

	/// <summary>Spawns a real networked VotV prop from a list_props id at pos/rot/vel. Registered by VotvWorldSync.</summary>
	public static Func<string, Vector3, Rotation, Vector3, GameObject> SpawnCatalogProp;

	/// <summary>True when physical module id (enum_physicalModules) is currently plugged into the desk or radar. Registered by VotvReceiver.</summary>
	public static Func<int, bool> HasModule;

	/// <summary>Ignites the local player for N seconds (e.g. lightning strike). Registered by VotvPlayerSystem.</summary>
	public static Action<float> IgniteLocal;

	/// <summary>Extinguishes fire on the local player (e.g. outdoor rain cleanup). Registered by VotvPlayerSystem.</summary>
	public static Action ExtinguishLocal;

	/// <summary>Applies survival damage to the local player: (amount, reason). Registered by VotvSurvival.</summary>
	public static Action<float, string> DamagePlayer;

	/// <summary>Consumes a food/drink item (propId, displayName), restoring hunger/sleep/health. Returns true if eaten. Registered by VotvSurvival.</summary>
	public static Func<string, string, bool> EatFood;

	/// <summary>Begins/toggles sleeping on a bed GameObject. Registered by VotvSurvival.</summary>
	public static Action<GameObject> SleepInBed;

	/// <summary>Returns current stamina/energy factor (0..1) from hunger &amp; sleep for movement speed/sprinting. Registered by VotvSurvival.</summary>
	public static Func<float> StaminaFactor;

	/// <summary>
	/// Starts a VotV status effect on the local player: (list_effects row or "burning", strength, seconds); a negative
	/// strength or time takes the effect's default. Registered by VotvPlayerSystem (VotvEffects).
	/// </summary>
	public static Action<string, float, float> AddEffect;

	public static void Play( string sound, Vector3 position, float volume = 1f, float pitch = 1f )
	{
		try { PlaySound?.Invoke( sound, position, volume, pitch ); }
		catch { }
	}

	public static void ShowToast( string message )
	{
		try { Toast?.Invoke( message ); }
		catch { }
	}
}
