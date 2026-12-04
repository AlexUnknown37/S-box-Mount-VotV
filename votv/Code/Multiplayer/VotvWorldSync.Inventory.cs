using System;
using System.Collections.Generic;

namespace Votv;

public sealed partial class VotvWorldSync
{
	internal sealed class Peer
	{
		public List<VotvItem> Items = new();
		public float Health = 100, Food = 100, Sleep = 100;
		public Guid[] Hotbar = Array.Empty<Guid>(), Worn = Array.Empty<Guid>();
		public int ActiveSlot = -1;
		public Guid ConnectionId;
		public Guid Epoch;
	}

	internal Dictionary<ulong, Peer> Peers { get; } = new();
	VotvPlayerSystem LocalSystem => Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
	VotvInventory LocalInventory => LocalSystem?.Inventory;
	static bool LocalCaller => Rpc.Caller == null || Rpc.Caller == Connection.Local;

	Peer FindPeer( PlayerController caller )
	{
		var connection = caller.Network.Owner;
		return connection != null && Peers.TryGetValue( connection.SteamId, out var peer ) && peer.ConnectionId == connection.Id ? peer : null;
	}

	PlayerController InventoryCaller()
	{
		if ( !Networking.IsHost || VotvRpcGuard.Caller( Scene ) is not { } caller || !caller.IsValid() ) return null;
		return LocalCaller ? LocalInventory != null ? caller : null : FindPeer( caller ) != null ? caller : null;
	}

	IEnumerable<VotvItem> Carried( PlayerController caller )
	{
		if ( !caller.IsProxy ) return LocalInventory.Carried;
		var peer = FindPeer( caller );
		return peer.Items.Where( i => !peer.Worn.Contains( i.InventoryId ) );
	}

	GameObject CollectibleNearCaller( Guid id, int mode = 0 )
	{
		var go = Obj( id );
		return Networking.IsHost && go.IsValid() && go.Active && VotvInventory.CanTake( go, mode )
			&& VotvRpcGuard.CallerNear( Scene, go.WorldPosition, ActionReach ) ? go : null;
	}

	[Rpc.Host]
	public void RequestCollect( Guid id, int mode )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestCollect ), ToHost, () => HostCollect( id, mode ), id, mode ) ) return;
#endif
		HostCollect( id, mode );
	}

	internal VotvItem HostCollect( Guid id, int mode )
	{
		if ( InventoryCaller() is not { } caller || mode is < 0 or > 3 ) return null;
		var go = CollectibleNearCaller( id, mode );
		if ( !go.IsValid() ) { Tell( caller, "That item is no longer available." ); return null; }

		var item = VotvInventory.Describe( go );
		var position = go.WorldPosition;
		if ( go.Network.Active && go.IsProxy ) go.Network.DropOwnership();
		SetHidden( id, true );
		Grant( caller, item, mode );
		VotvAudio.PlayNetworked( "pickup", position );
		// prop_burger playerGrabbed (15): progressAdvancement('burger') (21 burgers; the grab turns it into burger_c). Collecting
		// stands in for the grab; only the map's own burgers (placement-tagged), not a bought or dropped one. Shared progress:
		// advancements are the base's, not a player's. A dropped item reuses this object, so the tag stands in for burger_c.
		// shortcut: the counted tag isn't saved, so a map burger dropped elsewhere can count once more after a reload; save it if that matters.
		if ( go.Tags.Has( VotvMap.PlacementTag ) && !go.Tags.Has( "votv_burger_counted" )
			&& (string.Equals( item.ActorClass, "prop_burger_C", StringComparison.OrdinalIgnoreCase ) || string.Equals( item.PropId, "burger", StringComparison.OrdinalIgnoreCase )) )
		{
			go.Tags.Add( "votv_burger_counted" );
			VotvAdvancements.Record( Scene, "burger" );
		}
		return item;
	}

	/// <summary>
	/// Host: a translated Blueprint's hand bridge (mainPlayer_C."Hold Object", pickupObjectDirect) puts a world prop into a
	/// given player's hand. The caller comes from the VM's acting player, not Rpc.Caller (it can run from a Delay).
	/// </summary>
	internal VotvItem HostGive( PlayerController caller, GameObject go, int mode )
	{
		if ( !Networking.IsHost || !caller.IsValid() || !go.IsValid() || !go.Active || !VotvInventory.CanTake( go, mode ) ) return null;
		if ( caller.IsProxy ? FindPeer( caller ) is null : LocalInventory is null ) return null;
		var item = VotvInventory.Describe( go );
		var position = go.WorldPosition;
		if ( go.Network.Active && go.IsProxy ) go.Network.DropOwnership();
		SetHidden( go.Id, true );
		Grant( caller, item, mode );
		VotvAudio.PlayNetworked( "pickup", position );
		return item;
	}

	[Rpc.Host]
	public void RequestDropItem( Guid item, Vector3 position, Rotation rotation, Vector3 velocity )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestDropItem ), ToHost, () => HostDropItem( item, position, rotation, velocity ), item, position, rotation, velocity ) ) return;
#endif
		HostDropItem( item, position, rotation, velocity );
	}

	internal bool HostDropItem( Guid id, Vector3 position, Rotation rotation, Vector3 velocity )
	{
		if ( InventoryCaller() is not { } caller || !VotvRpcGuard.CallerNear( Scene, position, ActionReach )
			|| !float.IsFinite( velocity.Length ) || !float.IsFinite( rotation.x + rotation.y + rotation.z + rotation.w )
			|| FindCarried( caller, id ) is not { } item || (item.Stashed.IsValid() && item.Stashed.Active) ) return false;

		using var scope = Scene.Push();
		if ( !HostSpawn( item, position, rotation, velocity.ClampLength( 1500 ) ).IsValid() ) return false;
		Revoke( caller, item );
		VotvAudio.PlayNetworked( "throw", position );
		return true;
	}

	[Rpc.Host]
	public void RequestConsumeItem( Guid id )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestConsumeItem ), ToHost, () => HostConsumeItem( id ), id ) ) return;
#endif
		HostConsumeItem( id );
	}

	void HostConsumeItem( Guid id )
	{
		if ( InventoryCaller() is not { } caller || FindCarried( caller, id ) is not { } item ) return;
		Revoke( caller, item );
		if ( item.Stashed.IsValid() && !item.Stashed.Active && !item.Stashed.Tags.Has( VotvMap.PlacementTag ) ) item.Stashed.Destroy();
	}

	[Rpc.Host]
	public void ReportItemUse( Guid id, int remaining, bool opened )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( ReportItemUse ), ToHost, () => StoreItemUse( id, remaining, opened ), id, remaining, opened ) ) return;
#endif
		StoreItemUse( id, remaining, opened );
	}

	void StoreItemUse( Guid id, int remaining, bool opened )
	{
		if ( InventoryCaller() is not { } caller || FindCarried( caller, id ) is not { } item || remaining < 0 ) return;
		var limit = item.UsesLeft > 0 || item.Opened && item.Kind == VotvItemKind.GasCan ? item.UsesLeft
			: item.Kind == VotvItemKind.GasCan ? 100 : Math.Max( VotvSurvival.BitesFor( item.Token, item.DisplayName, item.ActorClass ), VotvEffects.PuffsFor( item ) );
		if ( remaining > limit ) return;
		item.UsesLeft = remaining;
		item.Opened |= opened;
	}

	[Rpc.Host]
	public void RequestKit()
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestKit ), ToHost, HostKit ) ) return;
#endif
		HostKit();
	}

	void HostKit()
	{
		if ( InventoryCaller() is not { } caller ) return;
		foreach ( var (item, hotbar) in VotvInventory.MissingKit( Carried( caller ).ToArray() ) )
			Grant( caller, item, hotbar ? 4 : 5 );
	}

	VotvItem FindCarried( PlayerController caller, Guid id ) =>
		id == Guid.Empty ? null : Carried( caller ).FirstOrDefault( item => item.InventoryId == id );

	void Grant( PlayerController caller, VotvItem item, int mode )
	{
		item.InventoryId = Guid.NewGuid();
		// Nested RPCs can change Rpc.Caller. Use the player authenticated at entry.
		if ( !caller.IsProxy ) LocalInventory.Receive( item, mode );
		else
		{
			FindPeer( caller ).Items.Add( item );
			SendItem( caller.Network.Owner, item, mode );
		}
	}

	void Revoke( PlayerController caller, VotvItem item )
	{
		if ( !caller.IsProxy ) LocalInventory.Remove( item );
		else
		{
			FindPeer( caller ).Items.Remove( item );
			SendItem( caller.Network.Owner, item, -1 );
		}
	}

	void SendItem( Connection connection, VotvItem item, int mode )
	{
		using ( Rpc.FilterInclude( connection ) )
			InventoryChanged( connection.Id, item.InventoryId, mode, mode < 0 ? "" : VotvSave.EncodeItem( item ) );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void InventoryChanged( Guid connection, Guid id, int mode, string data )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( InventoryChanged ), FromHost, () => ApplyInventory( connection, id, mode, data ), connection, id, mode, data ) ) return;
#endif
		ApplyInventory( connection, id, mode, data );
	}

	void ApplyInventory( Guid connection, Guid id, int mode, string data )
	{
		if ( Connection.Local?.Id != connection || LocalInventory is not { } inventory ) return;
		var existing = inventory.Carried.FirstOrDefault( i => i.InventoryId == id );
		if ( mode < 0 )
		{
			if ( existing != null ) inventory.Remove( existing );
		}
		else if ( mode == 6 && existing != null )
		{
			var updated = VotvSave.DecodeItem( data, Scene );
			existing.StorageRevision = updated.StorageRevision;
			existing.ContainerItems = updated.ContainerItems;
			existing.Contents ??= new();
			existing.Contents.Clear();
			if ( updated.Contents != null ) existing.Contents.AddRange( updated.Contents );
		}
		else if ( existing == null && mode != 6 )
		{
			var item = VotvSave.DecodeItem( data, Scene );
			if ( mode == 7 ) LocalSystem.Equipment.Worn.Add( item );
			else if ( mode >= 10 && mode < 10 + VotvInventory.HotbarSize ) inventory.Hotbar[mode - 10] = item;
			else inventory.Receive( item, mode );
		}
		LocalSystem.RebuildModal();
	}

	// index -1 stores a carried item, -2 takes all, other indices take one from this revision.
	[Rpc.Host]
	public void RequestStorage( Guid world, Guid container, int revision, Guid item, int index )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestStorage ), ToHost, () => HostStorage( world, container, revision, item, index ), world, container, revision, item, index ) ) return;
#endif
		HostStorage( world, container, revision, item, index );
	}

	void HostStorage( Guid world, Guid container, int revision, Guid id, int index )
	{
		if ( InventoryCaller() is not { } caller ) return;
		var meta = world == Guid.Empty ? null : ContainerOf( Obj( world ) );
		var carried = world == Guid.Empty ? FindCarried( caller, container ) : null;
		VotvStorage storage;
		if ( world != Guid.Empty )
		{
			if ( !meta.IsValid() || !meta.Active || meta.ContainerLocked || !VotvRpcGuard.CallerNear( Scene, meta.WorldPosition, ActionReach ) ) return;
			storage = VotvStorage.Of( meta );
		}
		else
		{
			if ( carried is not { Kind: VotvItemKind.Container, ContainerLocked: false } ) return;
			storage = VotvStorage.Of( carried );
		}
		if ( revision != storage.Revision ) { Tell( caller, "The container changed. Reopen it and try again." ); return; }
		if ( index == -1 )
		{
			if ( FindCarried( caller, id ) is not { } item || item == carried || ContainsItem( item, carried )
				|| !VotvItem.Fits( storage.Items, item, storage.Capacity ) ) return;
			storage.Items.Add( item );
			Revoke( caller, item );
		}
		else if ( index == -2 || (index >= 0 && index < storage.Items.Count) )
		{
			var taken = index == -2 ? storage.Items.ToArray() : new[] { storage.Items[index] };
			foreach ( var item in taken )
			{
				storage.Items.Remove( item );
				Grant( caller, item, 5 );
			}
		}
		else return;

		storage.Changed?.Invoke();
		if ( meta.IsValid() )
		{
			RestoreContainer( world, meta, storage.Items );
		}
		else
		{
			carried.StorageRevision++;
			if ( caller.IsProxy ) SendItem( caller.Network.Owner, carried, 6 );
		}
		if ( !caller.IsProxy ) LocalSystem?.RebuildModal();
	}

	internal void RestoreContainer( Guid world, VotvPropMeta meta, List<VotvItem> contents )
	{
		if ( !Networking.IsHost || !meta.IsValid() ) return;
		VotvStorage.Remember( meta, contents );
		meta.ContainerItems = contents.Select( item => item.Token ).ToList();
		meta.ContainerRevision++;
		storageEdits[world] = meta.ContainerRevision;
		ContainerChanged( world, meta.ContainerRevision, string.Join( "\n", meta.ContainerItems ) );
	}

	static bool ContainsItem( VotvItem root, VotvItem item ) =>
		item != null && root.Contents?.Any( child => child == item || ContainsItem( child, item ) ) == true;
	[Rpc.Host]
	public void RequestPeerRestore()
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestPeerRestore ), ToHost, HostPeerRestore ) ) return;
#endif
		HostPeerRestore();
	}

	void HostPeerRestore()
	{
		if ( !Networking.IsHost || LocalCaller || VotvRpcGuard.Caller( Scene ) is not { } player || !player.IsValid()
			|| player.Network.Owner is not { } connection ) return;
		if ( !Peers.TryGetValue( connection.SteamId, out var peer ) )
			Peers[connection.SteamId] = peer = new();
		if ( peer.ConnectionId != connection.Id ) SendPeer( connection, peer );
	}

	internal void SendPeer( Connection connection, Peer peer )
	{
		peer.ConnectionId = connection.Id;
		peer.Epoch = Guid.NewGuid();
		using ( Rpc.FilterInclude( connection ) )
			PeerRestored( connection.Id, peer.Health, peer.Food, peer.Sleep );
		foreach ( var item in peer.Items )
		{
			var slot = Array.IndexOf( peer.Hotbar, item.InventoryId );
			SendItem( connection, item, slot >= 0 ? 10 + slot : peer.Worn.Contains( item.InventoryId ) ? 7 : 5 );
		}
		foreach ( var (world, revision) in storageEdits.ToArray() )
			if ( ContainerOf( Obj( world ) ) is { } meta && meta.IsValid() )
				using ( Rpc.FilterInclude( connection ) )
					ContainerChanged( world, revision, string.Join( "\n", meta.ContainerItems ) );
		using ( Rpc.FilterInclude( connection ) )
			PeerReady( connection.Id, peer.Epoch, peer.ActiveSlot );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void PeerRestored( Guid connection, float health, float food, float sleep )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( PeerRestored ), FromHost, () => ApplyPeerRestore( connection, health, food, sleep ), connection, health, food, sleep ) ) return;
#endif
		ApplyPeerRestore( connection, health, food, sleep );
	}

	void ApplyPeerRestore( Guid connection, float health, float food, float sleep )
	{
		if ( Connection.Local?.Id != connection || LocalSystem is not { } system ) return;
		system.RestoredPeerEpoch = Guid.Empty;
		system.CloseModal();
		system.Survival.SetStats( health, food, sleep );
		system.Tools.Unequip();
		system.Inventory.Items.Clear();
		Array.Clear( system.Inventory.Hotbar );
		system.Equipment.Worn.Clear();
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void PeerReady( Guid connection, Guid epoch, int slot )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( PeerReady ), FromHost, () => ApplyPeerReady( connection, epoch, slot ), connection, epoch, slot ) ) return;
#endif
		ApplyPeerReady( connection, epoch, slot );
	}

	void ApplyPeerReady( Guid connection, Guid epoch, int slot )
	{
		if ( Connection.Local?.Id != connection || LocalSystem is not { } system ) return;
		system.Inventory.SelectSlot( slot );
		system.RestoredPeerEpoch = epoch;
	}

	[Rpc.Host]
	public void ReportPeer( Guid epoch, float health, float food, float sleep, int slot, string hotbar, string worn )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( ReportPeer ), ToHost, () => StorePeerReport( epoch, health, food, sleep, slot, hotbar, worn ),
			epoch, health, food, sleep, slot, hotbar, worn ) ) return;
#endif
		StorePeerReport( epoch, health, food, sleep, slot, hotbar, worn );
	}

	void StorePeerReport( Guid epoch, float health, float food, float sleep, int slot, string hotbar, string worn )
	{
		if ( !Networking.IsHost || LocalCaller || VotvRpcGuard.Caller( Scene ) is not { } player || !player.IsValid()
			|| FindPeer( player ) is not { } peer || peer.Epoch != epoch || !float.IsFinite( health + food + sleep )
			|| hotbar is not { Length: <= 333 } || worn is not { Length: <= 4096 } ) return;
		(peer.Health, peer.Food, peer.Sleep) = (Math.Clamp( health, 0, 100 ), Math.Clamp( food, 0, 100 ), Math.Clamp( sleep, 0, 100 ));
		peer.ActiveSlot = Math.Clamp( slot, -1, VotvInventory.HotbarSize - 1 );
		var owned = peer.Items.Select( i => i.InventoryId ).ToHashSet();
		Guid Read( string id ) => Guid.TryParse( id, out var guid ) && owned.Remove( guid ) ? guid : Guid.Empty;
		peer.Hotbar = hotbar.Split( ',' ).Take( VotvInventory.HotbarSize ).Select( Read ).ToArray();
		peer.Worn = worn.Split( ',' ).Select( Read ).Where( id => id != Guid.Empty ).ToArray();
	}

	readonly Dictionary<Guid, int> storageEdits = new();
}
