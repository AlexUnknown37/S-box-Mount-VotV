using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Votv;

/// <summary>
/// Co-op Save / Load persistence (<c>FileSystem.Data</c>, <c>votv_save</c> / <c>votv_load</c>, and Pause Menu buttons).
/// Persists shared world progress (day, clock, points, upgrades, Ariral reputation, unlocked doors, advancements,
/// fired story events), world props, vehicles, devices, and player survival and inventory by Steam ID.
/// </summary>
static partial class VotvSave
{
	const string SavePath = "votv_save_slot0.json";
	static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, IncludeFields = true };

	sealed class SavedItem
	{
		public VotvItem Item { get; set; }
		public Guid Stashed { get; set; }
		public List<SavedItem> Contents { get; set; }

		public static SavedItem Capture( VotvItem item ) => item == null ? null : new()
		{
			Item = item,
			Stashed = item.Stashed.IsValid() ? SaveId( item.Stashed ) : Guid.Empty,
			Contents = item.Contents?.Select( Capture ).ToList()
		};

		public VotvItem Restore( Scene scene )
		{
			if ( Item == null ) throw new JsonException( "Missing inventory item." );
			Item.Stashed = Stashed == Guid.Empty ? null : FindBySaveId( scene, Stashed );
			Item.Contents = RestoreItems( Contents, scene );
			return Item;
		}

		public void Validate()
		{
			if ( Item == null || !float.IsFinite( Item.Weight + Item.Volume + Item.ContainerCapacity ) )
				throw new JsonException( "Invalid inventory item." );
			ValidateItems( Contents );
		}

		public void HideStashed( VotvWorldSync sync )
		{
			if ( Item.Stashed.IsValid() && Item.Stashed.Active )
			{
				if ( sync.IsValid() ) sync.SetHidden( Item.Stashed.Id, true );
				else Item.Stashed.Enabled = false;
			}
			if ( Contents != null ) foreach ( var item in Contents ) item.HideStashed( sync );
		}
	}

	sealed class SavedPeer
	{
		public float Health { get; set; } = 100;
		public float Food { get; set; } = 100;
		public float Sleep { get; set; } = 100;
		public SavedItem[] Hotbar { get; set; }
		public List<SavedItem> Backpack { get; set; }
		public List<SavedItem> Worn { get; set; }
		public int ActiveSlot { get; set; } = -1;

		public void Validate()
		{
			if ( !float.IsFinite( Health + Food + Sleep ) || Hotbar is not { Length: VotvInventory.HotbarSize }
				|| ActiveSlot is < -1 or >= VotvInventory.HotbarSize ) throw new JsonException( "Invalid saved player." );
			foreach ( var item in Hotbar ) item?.Validate();
			ValidateItems( Backpack );
			ValidateItems( Worn );
		}

		public VotvWorldSync.Peer Restore( Scene scene, VotvWorldSync sync )
		{
			var hotbar = Hotbar.Select( entry => entry?.Restore( scene ) ).ToArray();
			var backpack = RestoreItems( Backpack, scene ) ?? new();
			var worn = RestoreItems( Worn, scene ) ?? new();
			var items = hotbar.Concat( backpack ).Concat( worn ).Where( item => item != null ).ToList();
			var seen = new HashSet<Guid>();
			foreach ( var item in items )
				if ( item.InventoryId == Guid.Empty || !seen.Add( item.InventoryId ) )
				{
					item.InventoryId = Guid.NewGuid();
					seen.Add( item.InventoryId );
				}
			foreach ( var item in Hotbar.Concat( Backpack ?? new() ).Concat( Worn ?? new() ) ) item?.HideStashed( sync );
			return new()
			{
				Items = items, Hotbar = hotbar.Select( item => item?.InventoryId ?? Guid.Empty ).ToArray(),
				Worn = worn.Select( item => item.InventoryId ).ToArray(), ActiveSlot = ActiveSlot,
				Health = Health, Food = Food, Sleep = Sleep
			};
		}
	}

	sealed class SaveData
	{
		public int Version { get; set; } = 1;
		public string SavedAt { get; set; } = "";
		public string Map { get; set; }
		public int Day { get; set; }
		public float TimeOfDay { get; set; } = 8f / 24f;
		public int Points { get; set; }
		/// <summary>saveSlot.dailyDelivery: the 06:00 supply drone already left today (old saves: false).</summary>
		public bool DailyDelivered { get; set; }
		public Dictionary<string, int> Upgrades { get; set; } = new();
		public float ArirReputation { get; set; }
		public List<string> FiredStoryEvents { get; set; } = new();
		public Dictionary<string, int> Advancements { get; set; } = new();
		public List<string> UnlockedDoors { get; set; } = new();
		public float Health { get; set; } = 100f;
		public float Food { get; set; } = 100f;
		public float Sleep { get; set; } = 100f;
		public List<string> CarriedTokens { get; set; } = new();
		public List<string> WornTokens { get; set; } = new();
		public Dictionary<string, bool> DoorStates { get; set; }
		public SavedItem[] Hotbar { get; set; }
		public List<SavedItem> Backpack { get; set; }
		public List<SavedItem> Worn { get; set; }
		public int ActiveSlot { get; set; } = -1;
		public Dictionary<ulong, SavedPeer> Players { get; set; }
		public List<SavedProp> Props { get; set; }
		public List<SavedAtv> Atvs { get; set; }
		public List<SavedDevice> Devices { get; set; }
		public bool[] Breakers { get; set; }
	}

	public static bool HasSave => Networking.IsHost && FileSystem.Data?.FileExists( SavePath ) == true;
	static string MapName( Scene scene ) => scene.GetAllComponents<MapInstance>()
		.FirstOrDefault( map => map.IsLoaded && map.MapName?.StartsWith( "mount://votv/", StringComparison.OrdinalIgnoreCase ) == true )?.MapName;
	static List<VotvItem> RestoreItems( List<SavedItem> items, Scene scene ) =>
		items?.Select( item => item?.Restore( scene ) ?? throw new JsonException( "Missing inventory item." ) ).ToList();

	static void ValidateItems( List<SavedItem> items )
	{
		if ( items != null ) foreach ( var item in items ) (item ?? throw new JsonException( "Missing inventory item." )).Validate();
	}

	static ulong LocalSteamId => Connection.Local is { } local ? local.SteamId : 0UL;

	internal static string EncodeItem( VotvItem item ) => JsonSerializer.Serialize( SavedItem.Capture( item ), JsonOptions );
	internal static VotvItem DecodeItem( string data, Scene scene ) => JsonSerializer.Deserialize<SavedItem>( data, JsonOptions ).Restore( scene );

	public static bool Save( Scene scene, out string message )
	{
		message = "Only the host can save the session.";
		if ( !Networking.IsHost ) return false;
		if ( VotvDayNight.Find( scene ) is not { } clock || FileSystem.Data == null )
		{
			message = "Load a VotV map before saving.";
			return false;
		}

		var data = new SaveData
		{
			Version = 3, SavedAt = DateTime.Now.ToString( "yyyy-MM-dd HH:mm" ),
			Map = MapName( scene ),
			Day = clock.DayNumber, TimeOfDay = clock.TimeOfDay, DoorStates = new(), Players = new()
		};
		if ( VotvReceiver.Of( scene ) is { } recv && recv.Simulation is { } sim )
		{
			data.Points = sim.Points;
			data.DailyDelivered = sim.DailyDelivered;
			data.Upgrades = sim.ExportUpgrades();
		}
		if ( VotvEventDirector.Find( scene ) is { } dir )
		{
			data.ArirReputation = dir.ArirReputation;
			data.FiredStoryEvents = dir.ExportFiredStory();
		}
		if ( VotvAdvancements.Find( scene ) is { } adv )
			data.Advancements = adv.ExportState();
		foreach ( var door in scene.GetAllComponents<VotvDoor>() )
			if ( door.IsValid() ) data.DoorStates[door.GameObject.Name] = door.Unlocked;

		var system = scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		try
		{
			if ( VotvWorldSync.Find( scene ) is { } sync )
				foreach ( var (id, peer) in sync.Peers )
				{
					VotvItem Find( Guid itemId ) => peer.Items.FirstOrDefault( i => i.InventoryId == itemId );
					data.Players[id] = new()
					{
						Health = peer.Health, Food = peer.Food, Sleep = peer.Sleep, ActiveSlot = peer.ActiveSlot,
						Hotbar = Enumerable.Range( 0, VotvInventory.HotbarSize ).Select( i => SavedItem.Capture( Find( peer.Hotbar.ElementAtOrDefault( i ) ) ) ).ToArray(),
						Worn = peer.Worn.Select( Find ).Where( i => i != null ).Select( SavedItem.Capture ).ToList(),
						Backpack = peer.Items.Where( i => !peer.Hotbar.Contains( i.InventoryId ) && !peer.Worn.Contains( i.InventoryId ) ).Select( SavedItem.Capture ).ToList()
					};
				}
			if ( system.IsValid() )
				data.Players[LocalSteamId] = new()
				{
					Health = system.Survival.Health, Food = system.Survival.Food, Sleep = system.Survival.Sleep, ActiveSlot = system.Inventory.ActiveSlot,
					Hotbar = system.Inventory.Hotbar.Select( SavedItem.Capture ).ToArray(),
					Backpack = system.Inventory.Items.Select( SavedItem.Capture ).ToList(),
					Worn = system.Equipment.Worn.Select( SavedItem.Capture ).ToList()
				};
			CaptureWorld( scene, data );
			var json = JsonSerializer.Serialize( data, JsonOptions );
			FileSystem.Data.WriteAllText( SavePath, json );
			message = $"Saved Day {data.Day} · {data.Points} pts.";
			return true;
		}
		catch ( Exception ex )
		{
			message = $"Save failed: {ex.Message}";
			return false;
		}
	}

	public static bool Load( Scene scene, out string message )
	{
		message = "Only the host can load the session.";
		if ( !Networking.IsHost ) return false;
		message = "Load a VotV map before restoring a save.";
		if ( VotvDayNight.Find( scene ) is not { } clock ) return false;
		message = "No save file found.";
		if ( !HasSave ) return false;

		SaveData data;
		VotvItem[] hotbar = Array.Empty<VotvItem>();
		List<VotvItem> backpack = new(), worn = new();
		var sync = VotvWorldSync.Find( scene );
		try
		{
			data = JsonSerializer.Deserialize<SaveData>( FileSystem.Data.ReadAllText( SavePath ), JsonOptions );
			if ( data?.Map != null && !string.Equals( data.Map, MapName( scene ), StringComparison.OrdinalIgnoreCase ) )
				throw new JsonException( "This save belongs to a different VotV map." );
			if ( data == null || data.Version is not (1 or 2 or 3) || data.Day is < 0 or > 1000000
				|| !float.IsFinite( data.TimeOfDay ) || !float.IsFinite( data.ArirReputation )
				|| !float.IsFinite( data.Health ) || !float.IsFinite( data.Food ) || !float.IsFinite( data.Sleep ) )
				throw new JsonException( "Unsupported or invalid save data." );

			if ( data.Version == 1 )
			{
				var carried = VotvItem.FromNames( data.CarriedTokens ).ToList();
				hotbar = carried.Take( VotvInventory.HotbarSize ).ToArray();
				backpack = carried.Skip( VotvInventory.HotbarSize ).ToList();
				worn = VotvItem.FromNames( data.WornTokens );
			}
			else if ( data.Version == 2 )
			{
				hotbar = data.Hotbar?.Take( VotvInventory.HotbarSize ).Select( item => item?.Restore( scene ) ).ToArray() ?? Array.Empty<VotvItem>();
				backpack = RestoreItems( data.Backpack, scene ) ?? new();
				worn = RestoreItems( data.Worn, scene ) ?? new();
			}
			else
			{
				if ( !sync.IsValid() ) throw new JsonException( "Wait for the VotV systems to finish loading." );
				ValidateWorld( data );
			}
		}
		catch ( Exception ex ) { message = $"Load failed: {ex.Message}"; return false; }

		clock.RestoreClock( data.Day, data.TimeOfDay );
		if ( VotvReceiver.Of( scene ) is { Simulation: { } sim } recv )
		{
			sim.SetPoints( data.Points );
			sim.DailyDelivered = data.DailyDelivered;
			sim.ImportUpgrades( data.Upgrades );
			recv.MarkDirty();
		}
		if ( VotvEventDirector.Find( scene ) is { } dir )
		{
			dir.ArirReputation = Math.Clamp( data.ArirReputation, -100f, 100f );
			dir.ImportFiredStory( data.FiredStoryEvents );
		}
		VotvAdvancements.Find( scene )?.ImportState( data.Advancements ?? new() );
		var unlocked = new HashSet<string>( data.UnlockedDoors ?? new(), StringComparer.OrdinalIgnoreCase );
		foreach ( var door in scene.GetAllComponents<VotvDoor>() )
		{
			if ( !door.IsValid() ) continue;
			if ( data.DoorStates?.TryGetValue( door.GameObject.Name, out var wasUnlocked ) == true ) door.Unlocked = wasUnlocked;
			else if ( data.Version == 1 && !string.IsNullOrEmpty( door.Key ) ) door.Unlocked = unlocked.Contains( door.Key );
		}

		var system = scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( data.Version == 3 )
		{
			RestoreWorld( scene, sync, data );
			sync.Peers.Clear();
			foreach ( var (id, saved) in data.Players )
			{
				var peer = saved.Restore( scene, sync );
				if ( id == LocalSteamId )
				{
					if ( system.IsValid() )
						ApplyLocal( system, peer.Health, peer.Food, peer.Sleep, saved.ActiveSlot,
							saved.Hotbar.Select( item => item?.Item ).ToArray(), saved.Backpack?.Select( item => item.Item ), saved.Worn?.Select( item => item.Item ) );
				}
				else sync.Peers.Add( id, peer );
			}
			if ( system.IsValid() && !data.Players.ContainsKey( LocalSteamId ) )
				ApplyLocal( system, 100, 100, 100, -1, Array.Empty<VotvItem>(), null, null );
			foreach ( var connection in Connection.All.Where( connection => !connection.IsHost && connection.IsActive ) )
			{
				if ( !sync.Peers.TryGetValue( connection.SteamId, out var peer ) )
					sync.Peers[connection.SteamId] = peer = new();
				sync.SendPeer( connection, peer );
			}
		}
		else if ( system.IsValid() )
		{
			ApplyLocal( system, data.Health, data.Food, data.Sleep, data.ActiveSlot, hotbar, backpack, worn );
			foreach ( var item in (data.Hotbar ?? Array.Empty<SavedItem>()).Concat( data.Backpack ?? new() ).Concat( data.Worn ?? new() ) )
				item?.HideStashed( sync );
		}

		message = $"Loaded Day {data.Day} · {data.Points} pts (saved {data.SavedAt}).";
		return true;
	}

	static void ApplyLocal( VotvPlayerSystem system, float health, float food, float sleep, int slot,
		VotvItem[] hotbar, IEnumerable<VotvItem> backpack, IEnumerable<VotvItem> worn )
	{
		system.Survival.SetStats( health, food, sleep );
		system.Tools.Unequip();
		system.Inventory.Items.Clear();
		Array.Clear( system.Inventory.Hotbar );
		system.Equipment.Worn.Clear();
		Array.Copy( hotbar, system.Inventory.Hotbar, hotbar.Length );
		if ( backpack != null ) system.Inventory.Items.AddRange( backpack );
		if ( worn != null ) system.Equipment.Worn.AddRange( worn );
		system.Inventory.SelectSlot( slot );
	}

	[ConCmd( "votv_save" )]
	public static void SaveCommand()
	{
		var ok = Save( Game.ActiveScene, out var msg );
		VotvShared.ShowToast( msg );
		if ( !ok ) Sandbox.Internal.GlobalGameNamespace.Log.Warning( msg );
	}

	[ConCmd( "votv_load" )]
	public static void LoadCommand()
	{
		var ok = Load( Game.ActiveScene, out var msg );
		VotvShared.ShowToast( msg );
		if ( !ok ) Sandbox.Internal.GlobalGameNamespace.Log.Warning( msg );
	}
}
