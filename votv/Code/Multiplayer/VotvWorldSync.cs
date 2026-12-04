using System;
using System.Collections.Generic;
using System.Globalization;

namespace Votv;

/// <summary>
/// Host-owned, networked hub for VotV player world actions. Clients ask the host (<c>Request*</c>), the host checks the
/// caller is near and applies, and broadcasts what every machine must mirror locally: props hidden by a pickup, container
/// contents, smashed crates and tied ropes. Objects are named by GameObject id, which is the same on every machine because
/// the map's scene is built with deterministic ids. Spawned by <see cref="SpawnSystems"/> on the host.
/// </summary>
[Title( "VotV World Sync" ), Category( "Voices of the Void" ), Icon( "sync" )]
public sealed partial class VotvWorldSync : Component
{
	public const string SystemsName = "VotV Multiplayer Systems";
	const float ActionReach = 250;

	public static VotvWorldSync Find( Scene scene ) => scene.IsValid() ? scene.GetAllComponents<VotvWorldSync>().FirstOrDefault() : null;

	/// <summary>Host: one networked object carrying the world sync, event director and NPC sync, unless the scene has it.</summary>
	internal static void SpawnSystems( Scene scene )
	{
		if ( !Networking.IsHost || !scene.IsValid() || scene.IsEditor || Find( scene ) is not null ) return;
		using var scope = scene.Push();
		var go = new GameObject( false, SystemsName ) { NetworkMode = NetworkMode.Object };
		go.AddComponent<VotvWorldSync>();
		go.AddComponent<VotvEventDirector>();
		go.AddComponent<VotvNpcSync>();
		go.AddComponent<VotvMannequinDirector>();
		go.AddComponent<VotvAdvancements>();
		go.Enabled = true;
		go.NetworkSpawn();
	}

	GameObject Obj( Guid id ) => id == Guid.Empty ? null : Scene.Directory.FindByGuid( id );

	Func<string, Vector3, Rotation, Vector3, GameObject> spawnHook;

	protected override void OnEnabled() => VotvShared.SpawnCatalogProp = spawnHook = SpawnCatalog;

	protected override void OnDisabled()
	{
		// A later scene's sync may already own the hook.
		if ( VotvShared.SpawnCatalogProp == spawnHook ) VotvShared.SpawnCatalogProp = null;
	}

	/// <summary><see cref="VotvShared.SpawnCatalogProp"/>: host only; null for an id the catalog doesn't know.</summary>
	GameObject SpawnCatalog( string id, Vector3 position, Rotation rotation, Vector3 velocity )
	{
		if ( !Networking.IsHost || !this.IsValid() ) return null;
		var row = VotvItem.SplitCount( id ).Id;
		if ( string.IsNullOrEmpty( row ) || VotvShared.ResolvePropId?.Invoke( row ) is null ) return null;
		using var scope = Scene.Push();
		return HostSpawn( VotvItem.FromName( row ), position, rotation, velocity.ClampLength( 1500 ) );
	}

#if VOTV_TRUSTED
	// The standalone DLL has no RPC source rewriter: build the WrappedMethod it would, as VotvComputer.SendCommand does.
	static readonly Attribute[] ToHost = { new Rpc.HostAttribute() };
	static readonly Attribute[] FromHost = { new Rpc.BroadcastAttribute( NetFlags.HostOnly | NetFlags.Reliable ) };
	static readonly Attribute[] ToAll = { new Rpc.BroadcastAttribute() };
	static bool relayWarned;

	/// <summary>Sends (or, for the receiver, resumes) the RPC; false when TypeLibrary can't see the method.</summary>
	bool Relay( string method, Attribute[] attributes, Action resume, params object[] args )
	{
		var description = Game.TypeLibrary.GetType<VotvWorldSync>()?.GetMethod( method );
		if ( description == null )
		{
			// Falling back to a local call means peers never hear about it: say so once rather than desync silently.
			if ( !relayWarned ) Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"VotV world sync: TypeLibrary can't see {nameof( VotvWorldSync )}.{method}; RPCs run locally only" );
			relayWarned = true;
			return false;
		}
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = description.Identity, MethodName = method, TypeName = typeof( VotvWorldSync ).FullName,
			Attributes = attributes, Resume = resume
		};
		__rpc_Wrapper( in wrapped, args );
		return true;
	}
#endif

	/// <summary>Host: a toast on the calling player's screen only.</summary>
	internal void Tell( PlayerController caller, string message )
	{
		var connection = caller.IsValid() ? caller.Network.Owner : null;
		if ( connection == null || connection == Connection.Local ) { VotvShared.ShowToast( message ); return; }
		using ( Rpc.FilterInclude( connection ) ) Notify( message );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void Notify( string message )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( Notify ), FromHost, () => VotvShared.ShowToast( message ), message ) ) return;
#endif
		VotvShared.ShowToast( message );
	}

	// ---------------------------------------------------------------- collect / drop

	[Rpc.Host]
	public void RequestDiscardWorld( Guid id )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestDiscardWorld ), ToHost, () => HostDiscardWorld( id ), id ) ) return;
#endif
		HostDiscardWorld( id );
	}

	void HostDiscardWorld( Guid id )
	{
		var go = CollectibleNearCaller( id );
		if ( !go.IsValid() ) return;
		SetHidden( id, true );
		if ( !go.Tags.Has( VotvMap.PlacementTag ) ) go.Destroy();
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void SetHidden( Guid id, bool hidden )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( SetHidden ), FromHost, () => ApplyHidden( id, hidden ), id, hidden ) ) return;
#endif
		ApplyHidden( id, hidden );
	}

	void ApplyHidden( Guid id, bool hidden )
	{
		if ( Obj( id ) is { } go && go.IsValid() ) go.Enabled = !hidden;
	}

	internal void ConsumeWorldProp( VotvPropMeta prop )
	{
		if ( !Networking.IsHost || !prop.IsValid() ) return;
		SetHidden( prop.GameObject.Id, true );
		if ( !prop.GameObject.Tags.Has( VotvMap.PlacementTag ) ) prop.GameObject.Destroy();
	}

	// Producer output (fishing, crafting, and empty food packaging). Carried drops use RequestDropItem.
	[Rpc.Host]
	public void RequestLooseOutput( string packed, Vector3 position, Rotation rotation, Vector3 velocity )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestLooseOutput ), ToHost, () => HostLooseOutput( packed, position, rotation, velocity ), packed, position, rotation, velocity ) ) return;
#endif
		HostLooseOutput( packed, position, rotation, velocity );
	}

	void HostLooseOutput( string packed, Vector3 position, Rotation rotation, Vector3 velocity )
	{
		if ( !Networking.IsHost || packed is not { Length: <= 8000 } || !VotvRpcGuard.CallerNear( Scene, position, ActionReach )
			|| Unpack( packed ) is not { } item ) return;
		item.ValidForRedemption = Rpc.Caller == Connection.Local || Rpc.Caller == null;
		HostSpawn( item, position, rotation, velocity.ClampLength( 1500 ) );
	}

	/// <summary>
	/// Host: puts an item into the world for everyone. A hidden networked object comes back as itself; a non-networked
	/// one (scenery only this machine could move) is left hidden and replaced by a networked copy.
	/// </summary>
	internal GameObject HostSpawn( VotvItem item, Vector3 position, Rotation rotation, Vector3 velocity, Guid restoredId = default, Transform? restoredPose = null )
	{
		// A collected food prop's opened, temperature and cooked state, in case it comes back as a new copy.
		var was = item.Stashed.IsValid() ? item.Stashed.GetComponent<VotvPropMeta>( true ) : null;
		if ( item.Stashed.IsValid() && Networking.IsActive && !item.Stashed.Network.Active ) item.Stashed = null;
		// A poster taken off a wall is only a decal: it lands as its prop mesh, and the wall one stays hidden.
		if ( item.Stashed.IsValid() && item.Stashed.GetComponent<VotvDecal>( true ) is not null ) item.Stashed = null;
		var reused = item.Stashed;
		// Last carried by a client, it's still theirs to simulate: the host's velocity would be ignored.
		if ( reused.IsValid() && reused.Network.Active && reused.IsProxy ) reused.Network.DropOwnership();
		var go = VotvInventory.Spawn( item, position, rotation, velocity, restoredId, restoredPose );
		if ( reused.IsValid() ) SetHidden( reused.Id, false );
		// A fresh floppy or CCTV camera gets its data / head here; it was already network-spawned, so resend it.
		if ( go.GetComponent<VotvPropMeta>() is { } spawned && VotvPropCatalog.AttachKind( go, spawned.Kind, spawned.PropId, spawned.ActorClass ) && go.Network.Active )
			go.Network.Refresh();
		if ( go.GetComponent<VotvPropMeta>() is { } meta && (meta.Kind == VotvItemKind.Food || was.IsValid()) )
		{
			if ( was.IsValid() ) (meta.Temperature, meta.Cooked) = (was.Temperature, was.Cooked);
			// A reused prop's bites and state are only up to date here: the clients' copies need them.
			SyncFood( meta );
		}
		if ( go.GetComponent<VotvPropMeta>() is { Kind: VotvItemKind.Container, ContainerLocked: false } container
			&& item.Contents != null )
			RestoreContainer( go.Id, container, item.Contents );
		return go;
	}

	// ---------------------------------------------------------------- floppy slots (server racks, SAT consoles, the laptop)

	/// <summary>
	/// The local player puts the floppy in hand into <paramref name="target"/> (a <see cref="VotvServerRack"/>, a SAT console or the
	/// laptop). The item leaves the hand at once; the host takes the hidden disc it was collected from (or a blank copy) and either
	/// slots it or drops it at the slot with the refusal hint. False when nothing floppy is in hand.
	/// </summary>
	internal static bool InsertHeldFloppy( GameObject target )
	{
		if ( !target.IsValid() || Find( target.Scene ) is not { } sync ) return false;
		var inventory = target.Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault()?.Inventory;
		if ( inventory?.Equipped is not { Kind: VotvItemKind.Floppy } item ) return false;
		if ( Networking.IsHost && item.InventoryId == Guid.Empty ) item.InventoryId = Guid.NewGuid();
		VotvAudio.Play( "drive_in", target.WorldPosition, .7f, 1, 400 );
		sync.RequestFloppy( target.Id, item.InventoryId );
		return true;
	}

	[Rpc.Host]
	public void RequestFloppy( Guid target, Guid item )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestFloppy ), ToHost, () => HostFloppy( target, item ), target, item ) ) return;
#endif
		HostFloppy( target, item );
	}

	void HostFloppy( Guid target, Guid id )
	{
		var slot = Obj( target );
		if ( InventoryCaller() is not { } caller || !slot.IsValid() || !slot.Active
			|| !VotvRpcGuard.CallerNear( Scene, slot.WorldPosition, ActionReach )
			|| FindCarried( caller, id ) is not { Kind: VotvItemKind.Floppy } item ) return;
		var computer = slot.GetComponent<VotvComputer>();
		if ( computer?.Station is not ("PC" or "Terminal") && slot.GetComponent<VotvServerRack>() is null ) return;
		var packed = Pack( item );
		var disc = HostSpawn( item, slot.WorldPosition + Vector3.Up * 6, slot.WorldRotation, Vector3.Zero );
		if ( !disc.IsValid() ) return;
		Revoke( caller, item );
		string hint;
		if ( computer.IsValid() && computer.Station == "PC" ) hint = computer.HostLoadFloppy( disc, packed );
		else
		{
			// A SAT console serves its own dish ("CONSOLE: BRAVO"); a server rack the dish whose hut it stands in.
			var dish = computer.IsValid() && computer.Station == "Terminal" ? computer.Title?.Replace( "CONSOLE:", "" ).Trim()
				: Scene.GetAllComponents<VotvDish>().Where( d => d.WorldPosition.Distance( slot.WorldPosition ) < 1200 ).MinBy( d => d.WorldPosition.Distance( slot.WorldPosition ) )?.Actor;
			hint = VotvReceiver.Of( Scene ) is { } receiver ? receiver.HostInsertFloppy( dish, disc ) : "Server not found";
		}
		Tell( caller, hint ?? "Floppy inserted" );
	}

	// ---------------------------------------------------------------- drive slots (the desk's processing and playback ports, the drone console)

	/// <summary>
	/// The local player puts the drive in hand into the slot station <paramref name="station"/> (driveSlot playerUsedOn @1098:
	/// simulateDrop at the port, then putDriveIn). The host brings back the very drive it was collected from, so its
	/// recording comes along. False when no drive is in hand.
	/// </summary>
	internal static bool InsertHeldDrive( GameObject station )
	{
		if ( !station.IsValid() || Find( station.Scene ) is not { } sync ) return false;
		var inventory = station.Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault()?.Inventory;
		if ( inventory?.Equipped is not { Kind: VotvItemKind.Drive } item ) return false;
		if ( Networking.IsHost && item.InventoryId == Guid.Empty ) item.InventoryId = Guid.NewGuid();
		sync.RequestDrive( station.Id, item.InventoryId );
		return true;
	}

	[Rpc.Host]
	public void RequestDrive( Guid station, Guid item )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestDrive ), ToHost, () => HostDrive( station, item ), station, item ) ) return;
#endif
		HostDrive( station, item );
	}

	void HostDrive( Guid target, Guid id )
	{
		if ( InventoryCaller() is not { } caller || Obj( target )?.GetComponent<VotvComputer>() is not { Station: "Processing" or "Playback" or "Drone" } station
			|| !station.Active || station.Inserted.IsValid() || !VotvRpcGuard.CallerNear( Scene, station.WorldPosition, ActionReach )
			|| FindCarried( caller, id ) is not { Kind: VotvItemKind.Drive } item ) return;
		var port = Scene.GetAllComponents<VotvDriveSlot>().FirstOrDefault( s => s.Station == station )?.WorldTransform
			?? new Transform( station.WorldPosition + Vector3.Up * 6, station.WorldRotation );
		using var scope = Scene.Push();
		var go = HostSpawn( item, port.Position, port.Rotation, Vector3.Zero );
		if ( !go.IsValid() ) return;
		Revoke( caller, item );
		// A drive with no recording object (one that never was a world drive) is only put down, as VotV's cast fails.
		if ( go.GetComponent<VotvComputer>() is { Station: "Drive" } drive ) VotvReceiver.Of( Scene )?.Insert( station, drive );
		else Tell( caller, "drive insert error" );
	}

	// ---------------------------------------------------------------- food state

	/// <summary>After this machine ate from or opened a world prop: gets the host to show everyone the same.</summary>
	internal static void SendFood( VotvPropMeta meta )
	{
		if ( !meta.IsValid() || Find( meta.Scene ) is not { } sync ) return;
		if ( Networking.IsHost ) sync.SyncFood( meta );
		else sync.RequestFood( meta.GameObject.Id, meta.UsesLeft, meta.Opened );
	}

	/// <summary>Host: sends a food prop's bites, opened, temperature and cooked state to everyone.</summary>
	internal void SyncFood( VotvPropMeta meta )
	{
		if ( Networking.IsHost && meta.IsValid() )
			FoodChanged( meta.GameObject.Id, meta.UsesLeft, meta.Opened, meta.Temperature, meta.Cooked, meta.PropId ?? "" );
	}

	/// <summary>A client's bite or opening. Heat is the host's alone (<see cref="VotvMicrowave"/>).</summary>
	[Rpc.Host]
	public void RequestFood( Guid id, int usesLeft, bool opened )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestFood ), ToHost, () => HostFood( id, usesLeft, opened ), id, usesLeft, opened ) ) return;
#endif
		HostFood( id, usesLeft, opened );
	}

	void HostFood( Guid id, int usesLeft, bool opened )
	{
		var go = Obj( id );
		if ( !Networking.IsHost || !go.IsValid() || !go.Active || go.GetComponent<VotvPropMeta>() is not { } meta
			|| !VotvRpcGuard.CallerNear( Scene, go.WorldPosition, ActionReach ) ) return;
		// Bites only ever run down.
		var most = meta.UsesLeft > 0 ? meta.UsesLeft : VotvSurvival.BitesFor( meta.PropId, meta.DisplayName, meta.ActorClass );
		if ( usesLeft > 0 ) meta.UsesLeft = Math.Min( usesLeft, most );
		meta.Opened |= opened;
		SyncFood( meta );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void FoodChanged( Guid id, int usesLeft, bool opened, float temperature, bool cooked, string propId )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( FoodChanged ), FromHost, () => ApplyFood( id, usesLeft, opened, temperature, cooked, propId ),
			id, usesLeft, opened, temperature, cooked, propId ) ) return;
#endif
		ApplyFood( id, usesLeft, opened, temperature, cooked, propId );
	}

	void ApplyFood( Guid id, int usesLeft, bool opened, float temperature, bool cooked, string propId )
	{
		if ( Obj( id ) is not { } go || !go.IsValid() || go.GetComponent<VotvPropMeta>( true ) is not { } meta ) return;
		if ( cooked && !string.IsNullOrEmpty( propId ) && propId != meta.PropId ) Become( meta, propId );
		(meta.UsesLeft, meta.Opened, meta.Temperature, meta.Cooked) = (usesLeft, opened, temperature, cooked);
	}

	/// <summary>
	/// Turns a food prop into another list_props row (cooking): its name, values and look.
	/// shortcut: the raw mesh's collision stays; swap the collider too if a cooked shape ever differs much.
	/// </summary>
	internal static void Become( VotvPropMeta meta, string id )
	{
		meta.PropId = meta.ActorClass = id;
		meta.Kind = VotvItemKind.Food;
		if ( VotvShared.ResolvePropId?.Invoke( id ) is not { } prop ) return;
		meta.DisplayName = prop.DisplayName;
		meta.ModelPath = prop.ModelUrl;
		var renderer = meta.GameObject.GetComponentInChildren<ModelRenderer>( true );
		if ( renderer.IsValid() && Model.Load( prop.ModelUrl ) is { IsError: false } model ) renderer.Model = model;
	}

	// ---------------------------------------------------------------- posters

	/// <summary>
	/// A player stuck a poster (<paramref name="texture"/>, a meshes/poster/tex_poster_N) on a wall: the host spawns a
	/// networked wall poster. <paramref name="stashed"/> is the object it was taken from; a networked one (put up earlier,
	/// or dropped as a prop) goes, a map poster stays hidden.
	/// shortcut: hidden map posters and placed ones reach late joiners only as far as networked objects do (placed yes,
	/// taken-down map posters no), like every pickup here.
	/// </summary>
	[Rpc.Host]
	public void RequestPoster( Guid id, Vector3 position, Rotation rotation )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestPoster ), ToHost, () => HostPoster( id, position, rotation ), id, position, rotation ) ) return;
#endif
		HostPoster( id, position, rotation );
	}

	void HostPoster( Guid id, Vector3 position, Rotation rotation )
	{
		if ( InventoryCaller() is not { } caller || !VotvRpcGuard.CallerNear( Scene, position, ActionReach )
			|| FindCarried( caller, id ) is not { Kind: VotvItemKind.Poster } item
			|| VotvDecal.PosterTexture( item ) is not { } texture || !VotvDecal.IsPosterTexture( texture ) ) return;
		var go = VotvDecal.CreatePoster( texture, position, rotation );
		if ( Networking.IsActive ) go.NetworkSpawn();
		Revoke( caller, item );
		var old = item.Stashed;
		if ( old.IsValid() && !old.Active && old.Network.Active ) old.Destroy();
	}

	// ---------------------------------------------------------------- containers (briefcase, crate, ATV trunk)

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void ContainerChanged( Guid id, int revision, string names )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( ContainerChanged ), FromHost, () => ApplyContainer( id, revision, names ), id, revision, names ) ) return;
#endif
		ApplyContainer( id, revision, names );
	}

	void ApplyContainer( Guid id, int revision, string names )
	{
		// VotvStorage rebuilds an open window's list when the names stop matching what it holds.
		if ( ContainerOf( Obj( id ) ) is { } meta && meta.IsValid() )
		{
			meta.ContainerRevision = revision;
			meta.ContainerItems = (names ?? "").Split( '\n', StringSplitOptions.RemoveEmptyEntries ).ToList();
			if ( LocalSystem is { ModalKind: "container" } system ) system.RebuildModal();
		}
	}

	static VotvPropMeta ContainerOf( GameObject go )
	{
		if ( !go.IsValid() ) return null;
		if ( go.GetComponent<VotvAtv>() is { } atv ) return atv.Has( 12 ) ? VotvInteract.Trunk( atv ) : null;
		var meta = go.GetComponent<VotvPropMeta>();
		return meta.IsValid() && meta.Kind == VotvItemKind.Container ? meta : null;
	}

	[Rpc.Broadcast]
	public void MeleeContact( Guid target, Vector3 point, Vector3 normal, string surface )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( MeleeContact ), ToAll, () => PlayMeleeContact( target, point, normal, surface ), target, point, normal, surface ) ) return;
#endif
		PlayMeleeContact( target, point, normal, surface );
	}

	void PlayMeleeContact( Guid target, Vector3 point, Vector3 normal, string surface )
	{
		var caller = VotvRpcGuard.Caller( Scene );
		if ( !caller.IsValid() || !(point.Distance( caller.EyePosition ) <= 165f) || !(normal.LengthSquared is >= .5f and <= 1.5f) ) return;
		VotvTools.PlayMeleeContact( Obj( target ), point, normal.Normal, (point - caller.EyePosition).Normal, surface );
	}

	[Rpc.Host]
	public void RequestMeleeImpulse( Vector3 from, Vector3 to, Guid target, float speed, float explosiveDamage )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestMeleeImpulse ), ToHost, () => HostMeleeImpulse( from, to, target, speed, explosiveDamage ), from, to, target, speed, explosiveDamage ) ) return;
#endif
		HostMeleeImpulse( from, to, target, speed, explosiveDamage );
	}

	void HostMeleeImpulse( Vector3 from, Vector3 to, Guid target, float speed, float explosiveDamage )
	{
		if ( !Networking.IsHost || !float.IsFinite( speed ) || !float.IsFinite( explosiveDamage ) ) return;
		var caller = VotvRpcGuard.Caller( Scene );
		var swing = to - from;
		if ( !caller.IsValid() || !(from.Distance( caller.EyePosition ) <= 48f) || !(swing.Length > 0 && swing.Length <= 106f)
			|| Vector3.Dot( swing.Normal, caller.EyeTransform.Forward ) < .5f ) return;

		var hit = VotvTools.TraceMelee( caller, from, to );
		var struck = hit.Collider?.GameObject ?? hit.GameObject;
		if ( !hit.Hit || !struck.IsValid() || struck.Id != target ) return;
		if ( speed > 0 && VotvTools.BodyOf( hit ) is { IsValid: true, MotionEnabled: true, IsProxy: false } body )
			VotvTools.ApplyKnock( body, hit.HitPosition, swing.Normal, Math.Clamp( speed, 0, 240 ) );
		if ( explosiveDamage > 0 )
			struck.GetComponentInParent<VotvExplosive>()?.Damage( Math.Clamp( explosiveDamage, 0, 15 ) );
	}

	// ---------------------------------------------------------------- crates (crowbar)

	readonly Dictionary<GameObject, int> _crateHits = new();

	/// <summary>A crowbar swing along <paramref name="from"/> → <paramref name="to"/>; the host traces it again and counts the hit.</summary>
	[Rpc.Host]
	public void RequestSmash( Vector3 from, Vector3 to )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestSmash ), ToHost, () => HostSmash( from, to ), from, to ) ) return;
#endif
		HostSmash( from, to );
	}

	void HostSmash( Vector3 from, Vector3 to )
	{
		if ( !Networking.IsHost ) return;
		var caller = VotvRpcGuard.Caller( Scene );
		// The caller's eye as the host last saw it; a running player is a little ahead of that.
		if ( !caller.IsValid() || from.Distance( caller.EyePosition ) > 120 || from.Distance( to ) > 130 ) return;
		var hit = VotvTools.TraceMelee( caller, from, to );
		if ( !hit.Hit ) return;
		var struck = hit.Collider?.GameObject ?? hit.GameObject;
		if ( struck.IsValid() && VotvShared.DamageProp?.Invoke( struck, VotvTools.CrowbarDamage, hit.HitPosition ) == true ) return;
		if ( VotvTools.Breakable( hit ) is not { } crate ) return;
		var point = hit.HitPosition;

		var count = _crateHits.GetValueOrDefault( crate ) + 1;
		if ( count < VotvTools.CrateHits )
		{
			_crateHits[crate] = count;
			VotvAudio.PlayNetworked( VotvTools.CrateHitSound + Game.Random.Int( 1, 5 ), point );
			var body = crate.GetComponent<Rigidbody>();
			if ( body.IsValid() && body.MotionEnabled && !body.IsProxy )
			{
				body.Sleeping = false;
				body.ApplyImpulseAt( point, (to - from).Normal * 90 * MathF.Min( body.Mass, 60 ) );
			}
			Tell( caller, $"Cracking crate ({count}/{VotvTools.CrateHits})..." );
			return;
		}

		_crateHits.Remove( crate );
		foreach ( var gone in _crateHits.Keys.Where( k => !k.IsValid() ).ToList() ) _crateHits.Remove( gone );
		VotvAudio.PlayNetworked( VotvTools.CrateBreakSound + Game.Random.Int( 1, 4 ), point );
		var model = VotvInventory.ModelOf( crate );
		var centre = model is null ? crate.WorldPosition : crate.WorldTransform.PointToWorld( model.Bounds.Center );
		var items = new List<VotvItem>();
		var meta = crate.GetComponent<VotvPropMeta>();
		if ( meta.IsValid() )
		{
			var contents = VotvStorage.ContentsOf( meta );
			items.AddRange( contents );
			contents.Clear();
			meta.ContainerItems = new();
		}
		// Hidden first everywhere, so the contents don't spawn inside its collision.
		Smashed( crate.Id );
		var scrap = items.Count == 0;
		if ( scrap ) items.Add( new VotvItem { DisplayName = "Wooden scrap", Weight = 1 } );
		for ( var i = 0; i < items.Count; i++ )
		{
			var spawned = HostSpawn( items[i], centre + Vector3.Up * (i * 7), Rotation.FromYaw( i * 67 ), Vector3.Up * 40 );
			if ( scrap && spawned.GetComponent<ModelRenderer>() is { } renderer ) renderer.Tint = new Color( .4f, .26f, .13f );
		}
		Tell( caller, scrap ? "Crate smashed." : $"Crate smashed: {items.Count} item{(items.Count == 1 ? "" : "s")} fell out." );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void Smashed( Guid id )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( Smashed ), FromHost, () => ApplySmashed( id ), id ) ) return;
#endif
		ApplySmashed( id );
	}

	void ApplySmashed( Guid id )
	{
		if ( Obj( id ) is not { } crate || !crate.IsValid() ) return;
		crate.Enabled = false;
		// A networked crate goes with the host's destroy; scenery each machine removes itself.
		if ( Networking.IsHost || !crate.Network.Active ) crate.Destroy();
	}

	// ---------------------------------------------------------------- ropes (String tool)

	/// <summary>Ties a rope on every machine (ends on objects are in their local space). Each simulates the bodies it owns.</summary>
	internal static void Rope( Scene scene, GameObject a, Vector3 pointA, GameObject b, Vector3 pointB, float length )
	{
		if ( Find( scene ) is { } sync ) sync.TieRope( a?.Id ?? Guid.Empty, pointA, b?.Id ?? Guid.Empty, pointB, length );
		else scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault()?.Tools.AddRope( a, pointA, b, pointB, length );
	}

	[Rpc.Broadcast]
	public void TieRope( Guid a, Vector3 pointA, Guid b, Vector3 pointB, float length )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( TieRope ), ToAll, () => ApplyRope( a, pointA, b, pointB, length ), a, pointA, b, pointB, length ) ) return;
#endif
		ApplyRope( a, pointA, b, pointB, length );
	}

	void ApplyRope( Guid a, Vector3 pointA, Guid b, Vector3 pointB, float length )
	{
		if ( length is not (> 0 and <= 400) ) return;
		var objectA = Obj( a );
		var objectB = Obj( b );
		if ( (a != Guid.Empty && !objectA.IsValid()) || (b != Guid.Empty && !objectB.IsValid()) ) return;
		Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault()?.Tools.AddRope( objectA, pointA, objectB, pointB, length );
	}

	// ---------------------------------------------------------------- hook tethers

	/// <summary>Ties a hook tether on every machine, like <see cref="Rope"/>, named so it can be reeled or taken back.</summary>
	internal static void HookTie( Scene scene, Guid rope, GameObject a, Vector3 pointA, GameObject b, Vector3 pointB, float length )
	{
		if ( Find( scene ) is { } sync ) sync.TieHook( rope, a?.Id ?? Guid.Empty, pointA, b?.Id ?? Guid.Empty, pointB, length );
		else scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault()?.Tools.AddRope( a, pointA, b, pointB, length, rope );
	}

	/// <summary>Reels a hook tether; zero takes it down.</summary>
	internal static void HookRope( Scene scene, Guid rope, float length )
	{
		if ( Find( scene ) is { } sync ) sync.SetHookRope( rope, length );
		else scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault()?.Tools.SetTether( rope, length );
	}

	[Rpc.Broadcast]
	public void TieHook( Guid rope, Guid a, Vector3 pointA, Guid b, Vector3 pointB, float length )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( TieHook ), ToAll, () => ApplyHook( rope, a, pointA, b, pointB, length ), rope, a, pointA, b, pointB, length ) ) return;
#endif
		ApplyHook( rope, a, pointA, b, pointB, length );
	}

	void ApplyHook( Guid rope, Guid a, Vector3 pointA, Guid b, Vector3 pointB, float length )
	{
		if ( rope == Guid.Empty || length is not (> 0 and <= VotvHook.Reach) ) return;
		var objectA = Obj( a );
		var objectB = Obj( b );
		if ( (a != Guid.Empty && !objectA.IsValid()) || (b != Guid.Empty && !objectB.IsValid()) ) return;
		Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault()?.Tools.AddRope( objectA, pointA, objectB, pointB, length, rope );
	}

	[Rpc.Broadcast]
	public void SetHookRope( Guid rope, float length )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( SetHookRope ), ToAll, () => ApplyHookLength( rope, length ), rope, length ) ) return;
#endif
		ApplyHookLength( rope, length );
	}

	void ApplyHookLength( Guid rope, float length )
	{
		if ( !(length <= VotvHook.Reach) ) return;
		Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault()?.Tools.SetTether( rope, length );
	}

	// ---------------------------------------------------------------- shovel, trash bags, sponge

	/// <summary>A client's shovel stroke: the host digs for buried spots there and tells them what came up, else leaves a dirt clump on plain ground.</summary>
	[Rpc.Host]
	public void RequestDig( Vector3 point )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestDig ), ToHost, () => HostDig( point ), point ) ) return;
#endif
		HostDig( point );
	}

	void HostDig( Vector3 point )
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, point, ActionReach ) ) return;
		var caller = VotvRpcGuard.Caller( Scene );
		if ( VotvShared.DigAt?.Invoke( point, 48 ) is { } found ) { Tell( caller, found ); return; }
		// Plain ground only, as VotvTools.ResolveDig checks on the digger's side: not a wall, a prop or a pile.
		var ground = Scene.Trace.Ray( point + Vector3.Up * 4, point + Vector3.Down * 4 ).WithoutTags( "trigger" ).Run();
		if ( !ground.Hit || ground.Normal.z < .5f || ground.GameObject?.GetComponentInParent<Rigidbody>() is not null ) return;
		using var scope = Scene.Push();
		VotvGarbagePile.SpawnDirt( point );
	}

	/// <summary>The trash bag roll on a pile: the host removes the pile for everyone and leaves a filled bag.</summary>
	[Rpc.Host]
	public void RequestBag( Guid pile )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestBag ), ToHost, () => HostBag( pile ), pile ) ) return;
#endif
		HostBag( pile );
	}

	void HostBag( Guid id )
	{
		var go = Obj( id );
		if ( !Networking.IsHost || !go.IsValid() || !go.Active || go.GetComponent<VotvGarbagePile>() is not { } pile
			|| !VotvRpcGuard.CallerNear( Scene, go.WorldPosition, ActionReach ) ) return;
		var caller = VotvRpcGuard.Caller( Scene );
		const string mesh = "mount://votv/meshes/chipsPile/garbageBag.vmdl";
		var item = new VotvItem
		{
			DisplayName = string.IsNullOrEmpty( pile.PileType ) ? "Trash bag" : $"Trash bag ({pile.PileType})",
			PropId = VotvInventory.BagPropId, ActorClass = VotvInventory.BagPropId, ModelPath = mesh, Weight = 10, Volume = 60
		};
		var at = go.WorldPosition;
		// Gone first, so the bag doesn't start inside the pile's collision.
		Smashed( id );
		using var scope = Scene.Push();
		// The spawn point is the model's middle.
		var lift = Model.Load( mesh ) is { IsError: false } model ? model.Bounds.Size.z / 2 + 2 : 14;
		HostSpawn( item, at + Vector3.Up * lift, Rotation.FromYaw( Game.Random.Float( 0, 360 ) ), Vector3.Zero );
		VotvAudio.PlayNetworked( VotvTools.BagSound, at );
		Tell( caller, "Bagged up the trash." );
	}

	/// <summary>Each wipe takes this much of a grime decal's opacity.</summary>
	const float ScrubStep = .34f;

	[Rpc.Host]
	public void RequestScrub( Guid id, Vector3 point )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestScrub ), ToHost, () => HostScrub( id, point ), id, point ) ) return;
#endif
		HostScrub( id, point );
	}

	void HostScrub( Guid id, Vector3 point )
	{
		var go = Obj( id );
		// Only grime, and only where the caller stands: not any decal by id.
		if ( !Networking.IsHost || !go.IsValid() || !go.Active || go.GetComponent<VotvDecal>() is not { } decal
			|| !VotvTools.IsGrime( decal ) || !VotvTools.Covers( decal, point ) || !VotvRpcGuard.CallerNear( Scene, point, ActionReach ) ) return;
		var caller = VotvRpcGuard.Caller( Scene );
		var left = decal.Opacity - ScrubStep;
		Tell( caller, left > .05f ? "Scrubbing..." : "Grime scrubbed away." );
		Scrubbed( id, left > .05f ? left : 0 );
	}

	/// <summary>shortcut: late joiners see scrubbed grime again, as they do taken-down map posters.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void Scrubbed( Guid id, float opacity )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( Scrubbed ), FromHost, () => ApplyScrub( id, opacity ), id, opacity ) ) return;
#endif
		ApplyScrub( id, opacity );
	}

	void ApplyScrub( Guid id, float opacity )
	{
		if ( Obj( id ) is not { } go || !go.IsValid() || go.GetComponent<VotvDecal>() is not { } decal ) return;
		// Kept on VotvDecal too, so it stays faded if the object is re-enabled.
		decal.Opacity = opacity;
		if ( opacity <= 0 ) go.Enabled = false;
		// Disabled ones too: far decals are culled by switching the engine decal off.
		else if ( go.GetComponent<Decal>( true ) is { } drawn ) drawn.ColorTint = decal.Tint.WithAlpha( opacity );
	}

	// ---------------------------------------------------------------- ATV spawning

	[Rpc.Host]
	public void RequestSpawnAtv( Vector3 point, float yaw )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestSpawnAtv ), ToHost, () => HostSpawnAtv( point, yaw ), point, yaw ) ) return;
#endif
		HostSpawnAtv( point, yaw );
	}

	void HostSpawnAtv( Vector3 point, float yaw )
	{
		if ( !Networking.IsHost ) return;
		var caller = VotvRpcGuard.Caller( Scene );
		if ( !caller.IsValid() || caller.WorldPosition.Distance( point ) > 400 ) return;
		Tell( caller, VotvAtv.HostSpawn( Scene, point, yaw ) is null ? "The host couldn't spawn an ATV (no model, or too many ATVs)." : "Spawned ATV" );
	}

	// ---------------------------------------------------------------- item wire format

	const char Field = '\u001f', Entry = '\u001e';

	/// <summary>An item's data as one string, for an RPC argument.</summary>
	internal static string Pack( VotvItem item )
	{
		var contents = item.Contents?.Select( i => i.Token ) ?? item.ContainerItems ?? Enumerable.Empty<string>();
		string F( float v ) => v.ToString( CultureInfo.InvariantCulture );
		return string.Join( Field, item.DisplayName ?? "", item.ModelPath ?? "", item.ActorName ?? "", item.ActorClass ?? "",
			item.NoteTitle ?? "", item.NoteText ?? "", ((int)item.Kind).ToString( CultureInfo.InvariantCulture ),
			item.ModuleId.ToString( CultureInfo.InvariantCulture ), F( item.Weight ), F( item.Volume ), F( item.ContainerCapacity ),
			string.Join( Entry, contents ), item.PropId ?? "", item.ContainerLocked ? "1" : "", item.NoCollect ? "1" : "",
			item.UsesLeft.ToString( CultureInfo.InvariantCulture ) );
	}

	/// <summary>The item <see cref="Pack"/> wrote, or null if it's malformed.</summary>
	internal static VotvItem Unpack( string packed )
	{
		var f = packed?.Split( Field );
		if ( f is not { Length: 15 or 16 } ) return null;
		static string S( string v ) => v.Length == 0 ? null : v;
		static float N( string v ) => float.TryParse( v, NumberStyles.Float, CultureInfo.InvariantCulture, out var x ) && float.IsFinite( x ) ? x : 1;
		if ( !int.TryParse( f[6], CultureInfo.InvariantCulture, out var kind ) || !Enum.IsDefined( typeof( VotvItemKind ), kind ) ) kind = 0;
		int.TryParse( f[7], CultureInfo.InvariantCulture, out var module );
		var usesLeft = f.Length >= 16 && int.TryParse( f[15], CultureInfo.InvariantCulture, out var u ) ? Math.Clamp( u, 0, 100 ) : 0;
		// Never more than a prop's worth of mass, whatever a client claims.
		return new VotvItem
		{
			DisplayName = S( f[0] ) ?? "Object", ModelPath = S( f[1] ), ActorName = S( f[2] ), ActorClass = S( f[3] ),
			NoteTitle = S( f[4] ), NoteText = S( f[5] ), Kind = (VotvItemKind)kind, ModuleId = module,
			Weight = Math.Clamp( N( f[8] ), .1f, 80 ), Volume = Math.Clamp( N( f[9] ), .1f, 150 ), ContainerCapacity = Math.Clamp( N( f[10] ), 1, 500 ),
			ContainerItems = f[11].Split( Entry, StringSplitOptions.RemoveEmptyEntries ).Take( 64 ).ToList(),
			PropId = S( f[12] ), ContainerLocked = f[13] == "1", NoCollect = f[14] == "1", UsesLeft = usesLeft
		};
	}
}
