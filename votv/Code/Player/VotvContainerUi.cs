using System;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

/// <summary>The split storage window: the container on the left, the player's inventory on the right.</summary>
static class VotvContainerUi
{
	const float Reach = 160;

	public static void Open( VotvPlayerSystem system, VotvPropMeta meta )
	{
		if ( !meta.IsValid() || !system.Player.IsValid() ) return;
		if ( meta.ContainerLocked ) { system.Toast( "It's sealed. Smash it open with a crowbar." ); return; }
		// Walking away, losing the container or a new lock closes the window.
		var start = system.Player.WorldPosition;
		system.OpenModal( "container", root => Build( system, VotvStorage.Of( meta ), root ),
			() => meta.IsValid() && meta.Active && !meta.ContainerLocked && system.Player.IsValid()
				&& system.Player.WorldPosition.Distance( start ) < Reach );
		VotvAudio.PlayNetworked( "container", system.Player.EyePosition );
	}

	public static void Open( VotvPlayerSystem system, VotvStorage storage, Func<bool> valid )
	{
		if ( !system.Player.IsValid() ) return;
		system.OpenModal( "container", root => Build( system, storage, root ), valid );
		VotvAudio.PlayNetworked( "container", system.Player.EyePosition );
	}

	static void Build( VotvPlayerSystem system, VotvStorage storage, Panel root )
	{
		var inventory = system.Inventory;
		var window = VotvUi.Window( root, storage.Title.ToUpperInvariant(), system.CloseModal );
		var columns = window.Add.Panel( "cols" );
		var sync = VotvWorldSync.Find( system.Scene );
		var revision = storage.Self?.StorageRevision ?? storage.Revision;

		bool Transfer( VotvItem item, int index )
		{
			if ( !sync.IsValid() ) return !Networking.IsHost;
			// Capture the revision in the open UI so a second click can't act on a changed row.
			if ( Networking.IsHost )
			{
				if ( item != null && item.InventoryId == Guid.Empty ) item.InventoryId = Guid.NewGuid();
				if ( storage.Self is { } self && self.InventoryId == Guid.Empty ) self.InventoryId = Guid.NewGuid();
			}
			var meta = storage.WorldContainer;
			var world = meta.IsValid() ? meta.GetComponentInParent<VotvAtv>()?.GameObject.Id ?? meta.GameObject.Id : Guid.Empty;
			sync.RequestStorage( world, storage.Self?.InventoryId ?? Guid.Empty, revision, item?.InventoryId ?? Guid.Empty, index );
			return true;
		}

		var left = columns.Add.Panel( "col" );
		var top = left.Add.Panel( "row" );
		top.Add.Label( $"CONTAINER  {storage.Items.Sum( i => i.Volume ):0.#} / {storage.Capacity:0} L", "name" );
		VotvUi.Button( top, "Take All", () =>
		{
			if ( Transfer( null, -2 ) ) return;
			inventory.Items.AddRange( storage.Items );
			storage.Items.Clear();
			Moved( system, storage );
		}, storage.Items.Count > 0 );
		var contents = left.Add.Panel( "list" );
		if ( storage.Items.Count == 0 ) contents.Add.Label( "Empty", "dim" );
		for ( var i = 0; i < storage.Items.Count; i++ )
		{
			var (entry, index) = (storage.Items[i], i);
			VotvUi.Button( VotvUi.ItemRow( contents, entry ), "Take", () =>
			{
				if ( Transfer( null, index ) ) return;
				if ( !storage.Items.Remove( entry ) ) return;
				inventory.Items.Add( entry );
				Moved( system, storage );
			} );
		}

		var right = columns.Add.Panel( "col" );
		right.Add.Panel( "row" ).Add.Label( "YOUR INVENTORY", "name" );
		var own = right.Add.Panel( "list" );
		var carried = inventory.Carried.Where( i => i != storage.Self ).ToList();
		if ( carried.Count == 0 ) own.Add.Label( "Nothing to store", "dim" );
		foreach ( var item in carried )
		{
			var entry = item;
			var row = VotvUi.ItemRow( own, entry );
			if ( inventory.SlotOf( entry ) is >= 0 and var slot ) row.Add.Label( $"[{slot + 1}]", "dim" );
			VotvUi.Button( row, "Store", () =>
			{
				if ( !inventory.Has( entry ) ) return;
				if ( !VotvItem.Fits( storage.Items, entry, storage.Capacity ) )
				{
					system.Toast( "No room in the container." );
					return;
				}
				if ( Transfer( entry, -1 ) ) return;
				inventory.Remove( entry );
				storage.Items.Add( entry );
				Moved( system, storage );
			}, VotvItem.Fits( storage.Items, entry, storage.Capacity ) );
		}
	}

	/// <summary>The nine hotbar slots at the top of the Tab inventory, each with To Bag and Drop.</summary>
	public static void HotbarStrip( VotvPlayerSystem system, Panel window )
	{
		var inventory = system.Inventory;
		window.Add.Label( "HOTBAR  ·  keys 1-9", "dim" );
		var strip = window.Add.Panel( "row" );
		strip.Style.Set( "align-items", "stretch" );
		strip.Style.Set( "gap", "4px" );
		for ( var i = 0; i < VotvInventory.HotbarSize; i++ )
		{
			var slot = i;
			var item = inventory.Hotbar[slot];
			var tile = strip.Add.Panel( "col" );
			tile.Style.Set( "align-items", "center" );
			tile.Style.Set( "padding", "4px" );
			tile.Style.Set( "overflow", "hidden" );
			tile.Style.Set( "background-color", "#00000066" );
			tile.Style.Set( "border", slot == inventory.ActiveSlot ? "2px solid #FF8900" : "2px solid #8a8f8255" );
			tile.Add.Label( $"{slot + 1}", "dim" );
			var name = tile.Add.Label( item?.DisplayName ?? "-", item == null ? "dim" : null );
			name.Style.Set( "height", "36px" );
			name.Style.Set( "overflow", "hidden" );
			name.Style.Set( "text-align", "center" );
			name.Style.Set( "font-size", "12px" );
			if ( item == null ) continue;
			VotvUi.Button( tile, "To Bag", () => { inventory.MoveToInventory( slot ); system.RebuildModal(); } );
			VotvUi.Button( tile, "Drop", () => { inventory.Drop( item ); system.RebuildModal(); } );
		}
	}

	static void Moved( VotvPlayerSystem system, VotvStorage storage )
	{
		storage.Changed?.Invoke();
		if ( system.Player.IsValid() ) VotvAudio.PlayNetworked( "container", system.Player.EyePosition );
		system.RebuildModal();
	}
}
