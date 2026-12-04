using System;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

/// <summary>One carried or stored thing.</summary>
public sealed class VotvItem
{
	public Guid InventoryId;
	public int StorageRevision;
	public bool ValidForRedemption = true;
	public string DisplayName, ModelPath, ActorName, ActorClass, NoteTitle, NoteText;
	public VotvItemKind Kind;
	public int ModuleId;
	public List<string> ContainerItems = new();
	public float ContainerCapacity = 100, Weight = 1, Volume = 1;
	/// <summary>The list_props row id, when it has one.</summary>
	public string PropId;
	/// <summary>A sealed supply crate: carried, never browsed. <see cref="NoCollect"/>: it may not be taken at all (VotvPropMeta.CanCollect false), kept when spawned.</summary>
	public bool ContainerLocked, NoCollect;
	/// <summary>Remaining bites/uses (for GasCan: fuel 0..100; Opened=false with UsesLeft=0 means untouched full 100).</summary>
	public int UsesLeft;
	public bool Opened;

	/// <summary>How a container's name list stores this item: the row id survives the trip to other machines, a display name may not.</summary>
	internal string Token => string.IsNullOrEmpty( PropId ) ? DisplayName : PropId;

	/// <summary>
	/// The collected scene object, kept disabled so dropping it brings back its materials, scale, tint and children.
	/// Null for things that never were in the world (container contents listed by name, dug finds).
	/// </summary>
	internal GameObject Stashed;
	/// <summary>Contents with full item data; <see cref="ContainerItems"/> mirrors their names.</summary>
	internal List<VotvItem> Contents;

	static readonly (string Word, VotvItemKind Kind)[] Words =
	{
		// Look-alikes first: these carry a later word but aren't that tool.
		("blueprint", VotvItemKind.Generic), ("smokedetec", VotvItemKind.Generic), ("emfdetec", VotvItemKind.Generic),
		("gdetec", VotvItemKind.Generic), ("shroomsponge", VotvItemKind.Generic), ("spongeshroom", VotvItemKind.Generic),
		("sponge_p", VotvItemKind.Generic),
		("metaldet", VotvItemKind.MetalDetector), ("metal detector", VotvItemKind.MetalDetector), ("mdetect", VotvItemKind.MetalDetector),
		// Only the roll is the tool: a filled "garbageBag" stays an ordinary prop (and "sleepbagRolled" isn't a bag roll).
		("garbbagroll", VotvItemKind.TrashBag), ("garbbag_r", VotvItemKind.TrashBag), ("garbagebag_roll", VotvItemKind.TrashBag),
		("garbage bag roll", VotvItemKind.TrashBag), ("trashbagroll", VotvItemKind.TrashBag), ("trash bag roll", VotvItemKind.TrashBag),
		("sponge", VotvItemKind.Sponge),
		("flashlight", VotvItemKind.Flashlight), ("screwdriver", VotvItemKind.Tool), ("propeller", VotvItemKind.Generic),
		("briefcase", VotvItemKind.Container), ("suitcase", VotvItemKind.Container), ("crate", VotvItemKind.Container),
		("container", VotvItemKind.Container), ("locker", VotvItemKind.Container), ("shovel", VotvItemKind.Shovel),
		("hook", VotvItemKind.Hook), ("rope", VotvItemKind.String), ("string", VotvItemKind.String),
		("paper", VotvItemKind.Paper), ("note", VotvItemKind.Paper), ("burger", VotvItemKind.Food),
		("food", VotvItemKind.Food), ("soda", VotvItemKind.Food), ("coffee", VotvItemKind.Food),
		("mre", VotvItemKind.Food), ("drive", VotvItemKind.Drive),
		// After paper and note, so a note about a tool stays a note.
		("gascan", VotvItemKind.GasCan), ("gas_can", VotvItemKind.GasCan), ("gas can", VotvItemKind.GasCan),
		("fuelcan", VotvItemKind.GasCan),
		("wrench", VotvItemKind.Wrench), ("tool_w", VotvItemKind.Wrench), ("powertool", VotvItemKind.Wrench),
		("spanner", VotvItemKind.Wrench), ("crowbar", VotvItemKind.Crowbar), ("prybar", VotvItemKind.Crowbar),
		("hammer", VotvItemKind.Hammer), ("mallet", VotvItemKind.Hammer),
		("module", VotvItemKind.Module), ("keycard", VotvItemKind.Keycard),
		("physmod", VotvItemKind.Module), ("upgrade", VotvItemKind.Module),
		// Last, so a "... detector module" stays a module.
		("detector", VotvItemKind.MetalDetector)
	};

	/// <summary>The kind a prop's object or model name suggests; the first matching word in the table wins.</summary>
	public static VotvItemKind InferKind( params string[] names )
	{
		foreach ( var (word, kind) in Words )
			foreach ( var name in names )
				if ( name?.Contains( word, StringComparison.OrdinalIgnoreCase ) == true ) return kind;
		return VotvItemKind.Generic;
	}

	/// <summary>"meshes/prop_old_shovel.vmdl" or "prop_old_shovel_C" → "Old shovel".</summary>
	public static string PrettyName( string raw )
	{
		if ( string.IsNullOrWhiteSpace( raw ) ) return "Object";
		var name = raw[(raw.LastIndexOf( '/' ) + 1)..];
		if ( name.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) ) name = name[..^5];
		if ( name.EndsWith( "_C", StringComparison.Ordinal ) ) name = name[..^2];
		if ( name.StartsWith( "prop_", StringComparison.OrdinalIgnoreCase ) ) name = name[5..];
		name = name.Replace( '_', ' ' ).Trim();
		return name.Length == 0 ? "Object" : char.ToUpperInvariant( name[0] ) + name[1..];
	}

	/// <summary>
	/// An item known only by the string in a container's list or loot roll ("mre", "coal_s x4"): the real catalog prop when
	/// the id resolves, else a guess from the name.
	/// </summary>
	public static VotvItem FromName( string entry )
	{
		var id = SplitCount( entry ).Id;
		if ( !string.IsNullOrEmpty( id ) && VotvShared.ResolvePropId?.Invoke( id ) is { } prop )
		{
			var name = string.IsNullOrWhiteSpace( prop.DisplayName ) ? PrettyName( id ) : prop.DisplayName;
			var kind = prop.Kind;
			// A catalog row with no kind of its own may still be food or a tool by name.
			if ( kind == VotvItemKind.Generic && InferKind( id, name ) is var guess
				&& guess is not (VotvItemKind.Generic or VotvItemKind.Paper or VotvItemKind.Container or VotvItemKind.Drive or VotvItemKind.String) )
				kind = guess;
			// Store-ordered ATV upgrades are physical modules the dashboard installs.
			var module = Unreal.VotvCatalog.ModuleOf( id );
			return new VotvItem
			{
				DisplayName = name, ActorClass = id, PropId = id, Kind = module > 0 ? VotvItemKind.Module : kind, ModuleId = module,
				// No NoCollect from the row: VotvInventory.CanHold / CanCollect read the row's flags themselves.
				ModelPath = prop.ModelUrl, Weight = prop.Weight > 0 ? prop.Weight : 1
			};
		}
		return new VotvItem
		{
			DisplayName = PrettyName( id ),
			ActorClass = id,
			Kind = InferKind( id ),
			ModelPath = id?.EndsWith( ".vmdl", StringComparison.OrdinalIgnoreCase ) == true ? id : null
		};
	}

	/// <summary>"coal_s x4" → ("coal_s", 4). Counts are capped, since the string can come from another machine.</summary>
	internal static (string Id, int Count) SplitCount( string entry )
	{
		var at = entry?.LastIndexOf( " x", StringComparison.Ordinal ) ?? -1;
		return at > 0 && int.TryParse( entry.AsSpan( at + 2 ), out var count ) && count > 0
			? (entry[..at].Trim(), Math.Min( count, 16 )) : (entry, 1);
	}

	/// <summary>One item per thing in a name list, a counted entry giving that many.</summary>
	internal static List<VotvItem> FromNames( IEnumerable<string> entries )
		=> (entries ?? Enumerable.Empty<string>()).SelectMany( e => Enumerable.Range( 0, SplitCount( e ).Count ).Select( _ => FromName( e ) ) ).ToList();

	public static bool Fits( IEnumerable<VotvItem> contents, VotvItem item, float capacity )
		=> contents.Sum( i => i.Volume ) + item.Volume <= (capacity > 0 ? capacity : 100) + .001f;
}

/// <summary>A container's contents, whether it stands in the world or sits in the inventory.</summary>
sealed class VotvStorage
{
	public string Title;
	public float Capacity;
	public List<VotvItem> Items;
	public Action Changed;
	/// <summary>The inventory item this storage belongs to, which can't be stored inside itself.</summary>
	public VotvItem Self;
	public VotvPropMeta WorldContainer;
	public int Revision;

	// Rich contents of world containers; the component's string list is the shared, visible form.
	static readonly Dictionary<VotvPropMeta, List<VotvItem>> World = new();

	public static void Remember( VotvPropMeta meta, List<VotvItem> contents ) => World[meta] = contents;

	/// <summary>Drops the entries of containers that went away with their scene.</summary>
	public static void Prune()
	{
		foreach ( var meta in World.Keys.Where( m => !m.IsValid() ).ToList() ) World.Remove( meta );
	}

	public static List<VotvItem> ContentsOf( VotvPropMeta meta )
	{
		var names = meta.ContainerItems ?? new();
		if ( World.TryGetValue( meta, out var known ) && known.Select( i => i.Token ).SequenceEqual( names ) ) return known;
		var items = VotvItem.FromNames( names );
		// Keep the list and its mirror identical, so the next call finds the same items.
		meta.ContainerItems = items.Select( i => i.Token ).ToList();
		Remember( meta, items );
		return items;
	}

	public static VotvStorage Of( VotvPropMeta meta )
	{
		Prune();
		var items = ContentsOf( meta );
		var cap = VotvInventory.ContainerVolume( meta.GameObject, meta );
		return new VotvStorage
		{
			Title = meta.DisplayName ?? meta.GameObject.Name,
			Capacity = cap,
			Items = items,
			WorldContainer = meta,
			Revision = meta.ContainerRevision,
			Changed = () =>
			{
				if ( !meta.IsValid() ) return;
				meta.ContainerItems = items.Select( i => i.Token ).ToList();
			}
		};
	}

	public static VotvStorage Of( VotvItem item )
	{
		item.Contents ??= VotvItem.FromNames( item.ContainerItems );
		return new VotvStorage
		{
			Title = item.DisplayName,
			Capacity = item.ContainerCapacity > 0 ? item.ContainerCapacity : 100,
			Items = item.Contents,
			Self = item,
			Revision = item.StorageRevision,
			Changed = () => item.ContainerItems = item.Contents.Select( i => i.Token ).ToList()
		};
	}
}

/// <summary>
/// The player's pockets and hotbar, and turning scene objects into items and back. Picking up and dropping go through the host
/// (<see cref="VotvWorldSync"/>), so every player sees the prop vanish and come back.
/// </summary>
sealed class VotvInventory( VotvPlayerSystem system )
{
	const float MaxCollectMass = 80, MaxCollectVolume = 150, LitresPerCubicInch = .016387f;
	/// <summary>list_props "garbBag", the filled trash bag.</summary>
	internal const string BagPropId = "garbBag";

	public const int HotbarSize = 9;

	/// <summary>The backpack. An item is here or in a <see cref="Hotbar"/> slot, never both.</summary>
	public readonly List<VotvItem> Items = new();
	public readonly VotvItem[] Hotbar = new VotvItem[HotbarSize];
	/// <summary>The selected slot: the one in hand, or an empty one picked by its key. -1 for none.</summary>
	public int ActiveSlot { get; private set; } = -1;
	public VotvItem Equipped { get; private set; }

	/// <summary>Everything on the player, hotbar first.</summary>
	public IEnumerable<VotvItem> Carried => Hotbar.Where( i => i != null ).Concat( Items );

	public int SlotOf( VotvItem item ) => item == null ? -1 : Array.IndexOf( Hotbar, item );

	public bool Has( VotvItem item ) => SlotOf( item ) >= 0 || Items.Contains( item );

	/// <summary>Where the next item goes: the selected slot if it's empty, else the first empty one. -1 when full.</summary>
	public int FreeSlot() => ActiveSlot >= 0 && Hotbar[ActiveSlot] == null ? ActiveSlot : Array.IndexOf( Hotbar, null );

	/// <summary>Takes a carried item in hand. One from the backpack moves to a free slot first, if there is one.</summary>
	public void Equip( VotvItem item )
	{
		if ( !Has( item ) ) return;
		if ( SlotOf( item ) < 0 ) MoveToHotbar( item );
		system.Tools.Unequip();
		Equipped = item;
		ActiveSlot = SlotOf( item );
		system.Tools.ShowHeld( item );
	}

	/// <summary>A number key: takes that slot in hand. The selected slot's own key holsters.</summary>
	public void SelectSlot( int slot )
	{
		if ( slot < 0 || slot >= HotbarSize ) return;
		var again = slot == ActiveSlot;
		system.Tools.Unequip();
		if ( again ) return;
		if ( Hotbar[slot] is { } item ) Equip( item );
		else ActiveSlot = slot;
	}

	/// <summary>Empties the hand. Call <see cref="VotvTools.Unequip"/>, which also removes the held model.</summary>
	public void ClearEquipped()
	{
		Equipped = null;
		ActiveSlot = -1;
	}

	public void Remove( VotvItem item )
	{
		var slot = SlotOf( item );
		if ( Equipped == item )
		{
			var selected = ActiveSlot;
			system.Tools.Unequip();
			// The emptied slot stays selected, so the next Hold goes back into it.
			if ( slot >= 0 && slot == selected ) ActiveSlot = slot;
		}
		if ( slot >= 0 ) Hotbar[slot] = null;
		else Items.Remove( item );
	}

	/// <summary>Moves a backpack item to a slot (-1: any free one). Whatever was there goes to the backpack.</summary>
	public bool MoveToHotbar( VotvItem item, int slot = -1 )
	{
		if ( slot < 0 ) slot = FreeSlot();
		if ( slot < 0 || slot >= HotbarSize || !Items.Contains( item ) ) return false;
		MoveToInventory( slot );
		// A selected empty slot that gets filled without being taken in hand is no longer selected.
		if ( ActiveSlot == slot ) ActiveSlot = -1;
		Items.Remove( item );
		Hotbar[slot] = item;
		if ( Equipped == item ) ActiveSlot = slot;
		return true;
	}

	/// <summary>Puts a slot's item away in the backpack, holstering it first if it's in hand.</summary>
	public void MoveToInventory( int slot )
	{
		if ( slot < 0 || slot >= HotbarSize || Hotbar[slot] is not { } item ) return;
		if ( Equipped == item ) system.Tools.Unequip();
		Hotbar[slot] = null;
		Items.Add( item );
	}

	/// <summary>Uses an item up: the collected object is gone for good.</summary>
	public void Consume( VotvItem item )
	{
		if ( !Has( item ) ) return;
		if ( !Networking.IsHost ) VotvWorldSync.Find( system.Scene )?.RequestConsumeItem( item.InventoryId );
		Remove( item );
		// A client can't destroy the host's networked prop; it just stays hidden.
		if ( Networking.IsHost && item.Stashed.IsValid() && !item.Stashed.Tags.Has( VotvMap.PlacementTag ) ) item.Stashed.Destroy();
	}

	public void ConsumeEquipped()
	{
		if ( Equipped != null ) Consume( Equipped );
	}

	/// <summary>V1: Drains up to <paramref name="needed"/> fuel from the equipped GasCan (0..100); returns (drained, remaining).</summary>
	public (float Drained, float Remaining) DrainEquippedFuel( float needed )
	{
		if ( Equipped is not { Kind: VotvItemKind.GasCan } can || needed <= 0 ) return (0, 0);
		float current = can.Opened ? Math.Clamp( can.UsesLeft, 0, 100 ) : (can.UsesLeft > 0 ? Math.Clamp( can.UsesLeft, 0, 100 ) : 100f);
		if ( current <= 0 ) return (0, 0);
		float take = MathF.Min( current, needed );
		float left = MathF.Max( 0f, current - take );
		can.Opened = true;
		can.UsesLeft = (int)MathF.Round( left );
		if ( can.Stashed.IsValid() && can.Stashed.GetComponent<VotvPropMeta>() is { } meta )
		{
			meta.Opened = true;
			meta.UsesLeft = can.UsesLeft;
		}
		ReportUse( can );
		return (take, left);
	}

	internal void ReportUse( VotvItem item )
	{
		if ( Networking.IsClient ) VotvWorldSync.Find( system.Scene )?.ReportItemUse( item.InventoryId, item.UsesLeft, item.Opened );
	}

	/// <summary>The first <see cref="HotbarSize"/> go on the hotbar, the rest in the backpack. No mesh: a list_props row.</summary>
	static readonly (string Name, VotvItemKind Kind, string Mesh, int ModuleId, float Weight, float Volume)[] Kit =
	{
		("Flashlight", VotvItemKind.Flashlight, null, 0, 1, 1), ("Hook", VotvItemKind.Hook, "hook/hook", 0, 2, 3),
		("Crowbar", VotvItemKind.Crowbar, "crowbar/crowbar", 0, 3, 3), ("Wrench", VotvItemKind.Wrench, "tools/tools_wrench", 0, 1, 1),
		("Hammer", VotvItemKind.Hammer, "tools/tools_hammer", 0, 1.5f, 1.5f), ("Shovel", VotvItemKind.Shovel, "newshovel/newshovel", 0, 3, 5),
		("Metal detector", VotvItemKind.MetalDetector, "newmetaldetector/newMetalDetector", 0, 3, 6),
		("Trash bag roll", VotvItemKind.TrashBag, "chipsPile/garbageBag_roll", 0, 1, 3),
		// list_props "gascan" (prop_gascan_C).
		("Gas Can", VotvItemKind.GasCan, "gascan/gascan2", 0, 5, 22),
		("Sponge", VotvItemKind.Sponge, "bucket/bucket_sponge", 0, .2f, .5f),
		("String", VotvItemKind.String, "ropeThread/threadRope", 0, .2f, .5f),
		("MRE", VotvItemKind.Food, null, 0, 1, 1),
		("Processing module LV2", VotvItemKind.Module, "physmodule/physmodule", 28, 1, 2),
		("Auto-polarity detection module", VotvItemKind.Module, "physmodule/physmodule", 4, 1, 2),
	};

	/// <summary>Adds one of every tool, a meal and two sample modules, skipping what's already carried.</summary>
	public void AddKit()
	{
		if ( !Networking.IsHost )
		{
			VotvWorldSync.Find( system.Scene )?.RequestKit();
			return;
		}
		foreach ( var (item, hold) in MissingKit( Carried ) )
		{
			Items.Add( item );
			if ( hold ) MoveToHotbar( item );
		}
	}

	internal static IEnumerable<(VotvItem Item, bool Hotbar)> MissingKit( IEnumerable<VotvItem> carried )
	{
		for ( var i = 0; i < Kit.Length; i++ )
		{
			var kit = Kit[i];
			if ( carried.Any( c => c.Kind == kit.Kind && c.ModuleId == kit.ModuleId ) ) continue;
			VotvItem item;
			if ( kit.Mesh == null )
			{
				item = VotvItem.FromName( kit.Name.ToLowerInvariant() );
				(item.DisplayName, item.Kind) = (kit.Name, kit.Kind);
			}
			else item = new VotvItem
			{
				DisplayName = kit.Name, Kind = kit.Kind, ModuleId = kit.ModuleId, Weight = kit.Weight, Volume = kit.Volume,
				ModelPath = $"mount://votv/meshes/{kit.Mesh}.vmdl"
			};
			yield return (item, i < HotbarSize);
		}
	}

	// ---------------------------------------------------------------- world → item

	/// <summary>The object's main model; disabled components count, since stashed items are disabled.</summary>
	public static Model ModelOf( GameObject go )
		=> go.GetComponentInChildren<ModelRenderer>( true )?.Model ?? go.GetComponentInChildren<ModelCollider>( true )?.Model;

	static (float Volume, float Mass) Measure( GameObject go )
	{
		var model = ModelOf( go );
		var scale = go.WorldScale;
		var size = model is null ? Vector3.One * 8 : model.Bounds.Size * new Vector3( MathF.Abs( scale.x ), MathF.Abs( scale.y ), MathF.Abs( scale.z ) );
		var body = go.GetComponent<Rigidbody>( true );
		var meta = go.GetComponent<VotvPropMeta>( true );
		var mass = body.IsValid() && body.Mass > 0 ? body.Mass : meta?.Weight ?? 1;
		return (MathF.Max( 1, size.x * size.y * size.z * LitresPerCubicInch ), mass);
	}

	/// <summary>A physics-hinged door or lid, or part of one: it's only ever pulled, never held or pocketed.</summary>
	internal static bool IsHinged( GameObject go ) => go.Tags.Has( "votv-hinge-door" ) || go.GetComponentInParent<HingeJoint>() != null;

	/// <summary>
	/// Whether <paramref name="go"/> may be taken at all: a free object (not part of a person, vehicle, weapon or fixture) the
	/// map let go of (<see cref="VotvPropMeta.CanCollect"/>; VotV's @static).
	/// </summary>
	internal static bool Free( GameObject go )
	{
		if ( !go.IsValid() || go is Scene ) return false;
		if ( go.Tags.Has( "player" ) || go.Tags.Has( "npc" ) || IsHinged( go ) ) return false;
		if ( go.GetComponentInParent<PlayerController>() != null || go.GetComponentInParent<VotvAtv>() != null ) return false;
		// A drive is a prop_drive like any other, once out of its slot (pulled out by use); the other stations are the desk.
		if ( go.GetComponent<BaseInventoryItem>() != null || go.GetComponent<VotvComputer>() is { Station: not "Drive" } or { Docked: true }
			|| go.GetComponent<BaseChair>() != null ) return false;
		var meta = go.GetComponent<VotvPropMeta>();
		return meta.IsValid() ? meta.CanCollect : go.GetComponent<Rigidbody>() != null;
	}

	/// <summary>
	/// Whether it can go in the hand: mainPlayer Hold Object (@2126/@2186) wants list_props canHold_ and not heavy_
	/// (ActorRules.PropRules). Without a row, whatever could be pocketed.
	/// </summary>
	public static bool CanHold( GameObject go )
		=> Free( go ) && (CatalogProp( go ) is { } prop ? Unreal.ActorRules.PropRules( false, prop.Heavy, prop.CanHold, prop.CanCollect ).Hold : CanCollect( go ));

	/// <summary>
	/// Whether it can be stashed: propInventory.addObject (@707/@752/@3195) wants list_props canCollect_, not heavy_ and the
	/// volume to fit, and never asks canHold_ (ActorRules.PropRules). Without a row, a small, light object.
	/// </summary>
	public static bool CanCollect( GameObject go )
	{
		if ( !Free( go ) ) return false;
		var meta = go.GetComponent<VotvPropMeta>();
		// A settled pile is measured as its wide mound, but it's carried as a clump. A filled bag is soft: its mesh's box
		// (about 200 L) overstates it.
		if ( meta.IsValid() && (meta.Kind == VotvItemKind.GarbagePile || meta.PropId == BagPropId) ) return true;
		var (volume, mass) = Measure( go );
		// shortcut: one item's bounds volume × volumeMultiply against a fixed cap, not the convex volume against the free room; model maxVol if the pockets matter.
		if ( CatalogProp( go ) is { } prop )
			return Unreal.ActorRules.PropRules( false, prop.Heavy, prop.CanHold, prop.CanCollect ).Collect
				&& volume * (prop.VolumeMultiply > 0 ? prop.VolumeMultiply : 1) <= MaxCollectVolume;
		return volume <= MaxCollectVolume && mass <= MaxCollectMass;
	}

	/// <summary>The check for a <see cref="CollectFor"/> mode: into the hand (1 hold, 3 use) or the pockets (0 collect, 2 wear).</summary>
	internal static bool CanTake( GameObject go, int mode ) => mode is 1 or 3 ? CanHold( go ) : CanCollect( go );

	/// <summary>The list_props row of a VotV prop, or null for anything else.</summary>
	internal static Unreal.VotvCatalog.Prop CatalogProp( GameObject go )
		=> go.GetComponent<VotvPropMeta>()?.PropId is { Length: > 0 } id && VotvPropCatalog.Catalog?.Props.TryGetValue( id, out var prop ) == true ? prop : null;

	/// <summary>
	/// VotV's mass (kg): the body (which the mount caps at <see cref="VotvModel.MaxPropMass"/> for the engine) times the
	/// list_props massMultiply_ the game applies on top (fridge 10, barrel 5, wbox 2, boulder 25).
	/// </summary>
	internal static float VotvMass( GameObject go )
	{
		if ( string.Equals( go.GetComponent<VotvPropMeta>( true )?.PropId, "orderBox", StringComparison.OrdinalIgnoreCase ) )
			return Measure( go ).Mass;
		return Measure( go ).Mass * (CatalogProp( go )?.MassMultiply ?? 1);
	}

	/// <summary>
	/// mainPlayer pickupObject (@101065) drags a list_props heavy_ prop with its heavy-drag joint (grabsHeavy) instead of the
	/// grab handle. Only that flag: no mass rule (a delivery crate, orderBox, is heavy_ and drags).
	/// </summary>
	internal static bool IsHeavy( GameObject go ) => CatalogProp( go ) is { Heavy: true };

	/// <summary>I1 propInventory.init: container capacity from mesh bounds × list_props.VolumeMultiply² (litres).</summary>
	internal static float ContainerVolume( GameObject go, VotvPropMeta meta )
	{
		if ( meta.IsValid() && meta.ContainerCapacity > 0 && MathF.Abs( meta.ContainerCapacity - 100f ) > .1f ) return meta.ContainerCapacity;
		if ( !go.IsValid() ) return 100f;
		var (vol, _) = Measure( go );
		var mult = CatalogProp( go )?.VolumeMultiply ?? 1f;
		if ( mult <= 0 ) mult = 1f;
		return Math.Clamp( vol * mult * mult, 15f, 1500f );
	}

	internal static VotvItem Describe( GameObject go )
	{
		var meta = go.GetComponent<VotvPropMeta>( true );
		var model = ModelOf( go );
		var (volume, mass) = Measure( go );
		var kind = meta.IsValid() ? meta.Kind : VotvItem.InferKind( go.Name, model?.ResourcePath );
		// The map translation files some tools and modules as plain or generic tools; their names say which.
		if ( meta.IsValid() && kind is VotvItemKind.Generic or VotvItemKind.Tool
			&& VotvItem.InferKind( meta.ActorClass, model?.ResourcePath ) is var named
			&& named is VotvItemKind.Wrench or VotvItemKind.Crowbar or VotvItemKind.Hammer or VotvItemKind.Module
				or VotvItemKind.MetalDetector or VotvItemKind.TrashBag or VotvItemKind.Sponge or VotvItemKind.GasCan )
			kind = named;
		var item = new VotvItem
		{
			DisplayName = Name( go ),
			Kind = kind,
			ModuleId = meta?.ModuleId ?? 0,
			ModelPath = string.IsNullOrEmpty( meta?.ModelPath ) ? model?.ResourcePath : meta.ModelPath,
			ActorName = meta?.ActorName ?? go.Name,
			ActorClass = meta?.ActorClass,
			NoteTitle = meta?.NoteTitle,
			NoteText = meta?.NoteText,
			Weight = mass,
			Volume = volume,
			PropId = meta?.PropId,
			ContainerLocked = meta?.ContainerLocked == true,
			UsesLeft = meta?.UsesLeft ?? 0,
			Opened = meta?.Opened == true,
			Stashed = go,
			ValidForRedemption = meta?.ValidForRedemption ?? true,
			NoCollect = meta?.CanCollect == false
		};
		if ( meta.IsValid() )
		{
			item.ContainerCapacity = ContainerVolume( go, meta );
			// A sealed crate's loot list is left exactly as it was, for whatever smashes it.
			if ( item.Kind == VotvItemKind.Container && !meta.ContainerLocked ) item.Contents = VotvStorage.ContentsOf( meta );
			item.ContainerItems = meta.ContainerItems?.ToList() ?? new();
		}
		return item;
	}

	public static string Name( GameObject go )
	{
		var meta = go.GetComponent<VotvPropMeta>();
		if ( !string.IsNullOrEmpty( meta?.DisplayName ) ) return meta.DisplayName;
		// Placement objects are named after their Unreal actor; the model name usually says more.
		return VotvItem.PrettyName( ModelOf( go )?.ResourcePath ?? go.Name );
	}

	/// <summary>The object's metadata, added from what its names suggest when translation left it without.</summary>
	public static VotvPropMeta EnsureMeta( GameObject go )
	{
		var meta = go.GetComponent<VotvPropMeta>();
		if ( meta.IsValid() ) return meta;
		var item = Describe( go );
		meta = go.AddComponent<VotvPropMeta>();
		Fill( meta, item );
		return meta;
	}

	static void Fill( VotvPropMeta meta, VotvItem item )
	{
		meta.ActorName = item.ActorName;
		meta.ActorClass = item.ActorClass;
		meta.DisplayName = item.DisplayName;
		meta.Kind = item.Kind;
		meta.ModuleId = item.ModuleId;
		meta.ModelPath = item.ModelPath;
		meta.NoteTitle = item.NoteTitle;
		meta.NoteText = item.NoteText;
		meta.ContainerItems = item.Contents?.Select( i => i.Token ).ToList() ?? item.ContainerItems?.ToList() ?? new();
		meta.ContainerCapacity = item.ContainerCapacity;
		meta.Weight = item.Weight;
		meta.CanCollect = !item.NoCollect;
		if ( !string.IsNullOrEmpty( item.PropId ) ) meta.PropId = item.PropId;
		meta.UsesLeft = item.UsesLeft;
		meta.Opened = item.Opened;
		meta.ValidForRedemption = item.ValidForRedemption;
		// Only ever set: a drop request must not be able to unseal a crate.
		if ( item.ContainerLocked ) meta.ContainerLocked = true;
		if ( item.Contents != null ) VotvStorage.Remember( meta, item.Contents );
	}

	/// <summary>Pockets a prop into the backpack.</summary>
	public VotvItem Collect( GameObject go )
		=> CollectFor( go, 0 );

	/// <summary>Takes a prop straight into the hand and a free hotbar slot; with a full hotbar it goes to the backpack.</summary>
	public VotvItem Hold( GameObject go )
		=> CollectFor( go, 1 );

	internal void Receive( VotvItem item, int mode )
	{
		Items.Add( item );
		switch ( mode )
		{
			case 0: system.Toast( "Collected " + item.DisplayName ); break;
			case 1:
				var slot = FreeSlot();
				Equip( item );
				system.Toast( slot >= 0 ? $"Holding {item.DisplayName}  [{slot + 1}]" : $"Hotbar full: {item.DisplayName} went to your inventory" );
				break;
			case 2: system.Equipment.Equip( item ); break;
			case 3: Use( item ); break;
			case 4: MoveToHotbar( item ); break;
		}
		system.RebuildModal();
	}

	/// <summary>Takes a prop out of the world as an item; the caller files it.</summary>
	internal VotvItem CollectFor( GameObject go, int mode )
	{
		if ( !CanTake( go, mode ) ) { system.Toast( mode is 1 or 3 ? "You can't hold that." : "That won't fit in your inventory." ); return null; }
		var sync = VotvWorldSync.Find( system.Scene );
		if ( sync.IsValid() )
		{
			if ( Networking.IsHost ) return sync.HostCollect( go.Id, mode );
			sync.RequestCollect( go.Id, mode );
			return null;
		}
		if ( sync is null && !Networking.IsHost ) { system.Toast( "Only the host can pick things up here." ); return null; }
		var item = Describe( go );
		VotvAudio.PlayNetworked( "pickup", go.WorldPosition );
		go.Enabled = false;
		Receive( item, mode );
		return item;
	}

	// ---------------------------------------------------------------- item → world

	/// <summary>Gives a prop a dynamic body, e.g. a note that translation left as static scenery.</summary>
	public static Rigidbody MakeDynamic( GameObject go, float mass )
	{
		var body = go.GetComponent<Rigidbody>( true );
		if ( body.IsValid() )
		{
			body.Enabled = true;
			return body;
		}
		var solid = false;
		foreach ( var collider in go.Components.GetAll<Collider>( FindMode.EverythingInSelf ).ToArray() )
		{
			if ( collider.IsTrigger ) continue;
			// Dynamic bodies can't use mesh collision.
			if ( collider is ModelCollider mc && (mc.Model?.Physics is null || mc.Model.Physics.Parts.Any( p => p.Meshes.Count > 0 )) )
			{
				collider.Destroy();
				continue;
			}
			collider.Static = false;
			collider.Enabled = true;
			solid = true;
		}
		if ( !solid )
		{
			var bounds = ModelOf( go )?.Bounds ?? BBox.FromPositionAndSize( Vector3.Zero, 8 );
			var box = go.AddComponent<BoxCollider>();
			box.Center = bounds.Center;
			box.Scale = Vector3.Max( bounds.Size, Vector3.One );
		}
		body = go.AddComponent<Rigidbody>();
		body.MassOverride = MathF.Max( mass, .5f );
		return body;
	}

	/// <summary>Puts a carried item back into the world in front of the player.</summary>
	public bool Drop( VotvItem item )
	{
		var player = system.Player;
		if ( !player.IsValid() || !Has( item ) ) return false;
		var sync = VotvWorldSync.Find( system.Scene );
		if ( sync is null && !Networking.IsHost ) { system.Toast( "Only the host can drop things here." ); return false; }
		var eye = player.EyeTransform;
		var trace = system.Scene.Trace.Ray( eye.Position, eye.Position + eye.Forward * 48 ).Radius( 6 )
			.IgnoreGameObjectHierarchy( player.GameObject ).Run();
		var position = trace.Hit ? trace.EndPosition : eye.Position + eye.Forward * 48;
		var rotation = Rotation.FromYaw( eye.Rotation.Yaw() );

		var velocity = player.Velocity + eye.Forward * 60;
		return DropAt( item, position, rotation, velocity );
	}

	internal bool DropAt( VotvItem item, Vector3 position, Rotation rotation, Vector3 velocity )
	{
		if ( !Has( item ) ) return false;
		if ( item.InventoryId == Guid.Empty && Networking.IsHost ) item.InventoryId = Guid.NewGuid();
		if ( VotvWorldSync.Find( system.Scene ) is { } sync )
		{
			if ( Networking.IsHost ) return sync.HostDropItem( item.InventoryId, position, rotation, velocity );
			sync.RequestDropItem( item.InventoryId, position, rotation, velocity );
			return true;
		}
		if ( !Networking.IsHost || !Spawn( item, position, rotation, velocity ).IsValid() ) return false;
		Remove( item );
		VotvAudio.PlayNetworked( "throw", position );
		return true;
	}

	/// <summary>Puts an item that isn't in any list into the world, its model centred on <paramref name="position"/>. Host only.</summary>
	public static GameObject Spawn( VotvItem item, Vector3 position, Rotation rotation, Vector3 velocity, Guid restoredId = default, Transform? restoredPose = null )
	{
		var go = item.Stashed;
		var fresh = !go.IsValid();
		if ( fresh )
		{
			var model = string.IsNullOrEmpty( item.ModelPath ) ? null : Model.Load( item.ModelPath );
			if ( (model is null || model.IsError) && item.Kind == VotvItemKind.Poster ) model = Model.Load( VotvDecal.RolledPosterModel );
			var fallback = model is null || model.IsError;
			if ( fallback ) model = Model.Load( "models/dev/box.vmdl" );
			go = new GameObject( false, item.DisplayName ) { NetworkMode = NetworkMode.Object };
			if ( restoredId != Guid.Empty ) VotvSave.MarkId( go, restoredId );
			// Whoever grabs, carries or hooks it must be able to own it.
			go.Network.SetOwnerTransfer( OwnerTransfer.Takeover );
			// Destroy is the engine default: a prop would vanish when the client who last moved it leaves.
			go.Network.SetOrphanedMode( NetworkOrphaned.Host );
			if ( fallback ) go.WorldScale = 8f / MathF.Max( 1, model.Bounds.Size.x );
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = model;
			if ( !VotvPropCatalog.CastsShadow( item.PropId ) ) renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			go.AddComponent<ModelCollider>().Model = model;
		}
		item.Stashed = null;
		go.WorldRotation = rotation;
		// Put the model's middle at the point; many prop pivots sit at a corner or the base.
		var center = ModelOf( go )?.Bounds.Center ?? Vector3.Zero;
		go.WorldPosition = position - rotation * (center * go.WorldScale);
		if ( restoredPose is { } pose ) go.WorldTransform = pose;
		go.Enabled = true;
		Fill( go.GetComponent<VotvPropMeta>() ?? go.AddComponent<VotvPropMeta>(), item );
		// Delivery crates (orderBox), loot, gibs and dug-up finds keep their list_breakableProps health and loot.
		VotvPropCatalog.AddBreakable( go, item.PropId );
		var body = MakeDynamic( go, item.Weight );
		// A fresh bought / dropped copy gets the same per-class component as a placed actor (workbench, microwave, radio, pot).
		if ( fresh ) VotvPropCatalog.AttachDevice( go, item.PropId );
		go.Transform.ClearInterpolation();
		// Every drop and host spawn comes through here; added before NetworkSpawn so clients get it too.
		VotvPhysicsAudio.Attach( body );
		if ( fresh && Networking.IsActive ) go.NetworkSpawn();
		body.Velocity = velocity;
		body.AngularVelocity = Vector3.Zero;
		body.Sleeping = false;
		return go;
	}

	// ---------------------------------------------------------------- actions on carried items

	public void Read( VotvItem item ) => VotvPaperUi.Open( system, item.NoteTitle ?? item.DisplayName, item.NoteText );

	public void Open( VotvItem item )
	{
		if ( item.ContainerLocked ) system.Toast( "It's sealed. Drop it and smash it open with a crowbar." );
		else VotvContainerUi.Open( system, VotvStorage.Of( item ), null );
	}

	/// <summary>The item's default action: eat, read, open, switch on, or take in hand.</summary>
	public void Use( VotvItem item )
	{
		switch ( item.Kind )
		{
			case VotvItemKind.Food: system.Tools.Eat( item ); break;
			case VotvItemKind.Paper: Read( item ); break;
			case VotvItemKind.Container: Open( item ); break;
			case VotvItemKind.Flashlight:
				if ( Equipped != item ) Equip( item );
				system.Tools.ToggleHandLight();
				break;
			default: Equip( item ); break;
		}
	}
}

static class VotvInventoryUi
{
	public static void Open( VotvPlayerSystem system ) => system.OpenModal( "inventory", root => Build( system, root ) );

	static void Build( VotvPlayerSystem system, Panel root )
	{
		var inventory = system.Inventory;
		var window = VotvUi.Window( root, "INVENTORY", system.CloseModal );
		var summary = window.Add.Panel( "row" );
		summary.Add.Label( $"{inventory.Carried.Count()} items   {inventory.Carried.Sum( i => i.Volume ):0.#} L   {inventory.Carried.Sum( i => i.Weight ):0.#} kg{(system.Equipment.ExtraCarryBonus > 0 ? $" (+{system.Equipment.ExtraCarryBonus:0} cap)" : "")}", "name dim" );
		VotvUi.Button( summary, "+ VotV Kit", () => { inventory.AddKit(); system.RebuildModal(); } );
		VotvUi.Button( summary, "Spawn ATV", () => { system.CloseModal(); VotvAtv.SpawnInFront(); } );
		VotvUi.Button( summary, "Spawn Kerfur", () => { system.CloseModal(); VotvRobots.SpawnInFront( false, 0 ); } );
		VotvUi.Button( summary, "Spawn Kerfur-O", () => { system.CloseModal(); VotvRobots.SpawnInFront( true, 0 ); } );
		VotvContainerUi.HotbarStrip( system, window );
		if ( system.Equipment.Worn.Count > 0 )
		{
			var eqRow = window.Add.Panel( "row" );
			eqRow.Add.Label( "EQUIPPED:", "dim" );
			foreach ( var worn in system.Equipment.Worn.ToList() )
			{
				var w = worn;
				VotvUi.Button( eqRow, $"{w.DisplayName} [x]", () => { system.Equipment.Unequip( w ); system.RebuildModal(); } );
			}
		}
		var list = window.Add.Panel( "list" );
		if ( inventory.Items.Count == 0 ) list.Add.Label( "Your bag is empty. Look at a small object and pick Collect.", "dim" );
		foreach ( var item in inventory.Items )
		{
			var entry = item;
			var row = VotvUi.ItemRow( list, entry );
			if ( inventory.Equipped == entry ) row.Add.Label( "IN HAND", "dim" );
			VotvUi.Button( row, "Hold", () => { inventory.Equip( entry ); system.CloseModal(); } );
			if ( VotvEquipment.IsWearable( entry ) )
				VotvUi.Button( row, "Wear", () => { system.Equipment.Equip( entry ); system.RebuildModal(); } );
			if ( VotvSurvival.Medical( entry.PropId, entry.ActorClass ) != null )
				VotvUi.Button( row, "Use", () => { system.Survival.Heal( entry ); system.RebuildModal(); } );
			VotvUi.Button( row, "To Hotbar", () => { inventory.MoveToHotbar( entry ); system.RebuildModal(); }, inventory.FreeSlot() >= 0 );
			if ( entry.Kind == VotvItemKind.Paper ) VotvUi.Button( row, "Read", () => inventory.Read( entry ) );
			if ( entry.Kind == VotvItemKind.Container ) VotvUi.Button( row, "Open", () => inventory.Open( entry ) );
			if ( entry.Kind == VotvItemKind.Food )
			{
				var left = entry.UsesLeft > 0 ? entry.UsesLeft : VotvSurvival.BitesFor( entry.Token, entry.DisplayName );
				var mre = VotvTools.Mre( entry.Token, entry.ActorClass ) is not null;
				VotvUi.Button( row, mre ? "Unpack" : $"Eat ({left})", () => { inventory.Use( entry ); system.RebuildModal(); } );
			}
			else if ( entry.Kind == VotvItemKind.Flashlight )
				VotvUi.Button( row, "Use", () => { inventory.Use( entry ); system.RebuildModal(); } );
			VotvUi.Button( row, "Drop", () => { inventory.Drop( entry ); system.RebuildModal(); } );
		}
	}
}
