using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Votv;

public sealed class VotvSaveIdentity : Component
{
	[Property] public Guid Key { get; set; }
}

static partial class VotvSave
{
	sealed class SavedProp
	{
		public Guid Id { get; set; }
		public bool Placement { get; set; }
		public bool Enabled { get; set; }
		public Transform Pose { get; set; }
		public SavedItem Data { get; set; }
		public float Temperature { get; set; } = 293;
		public bool Cooked { get; set; }
	}

	sealed class SavedAtv
	{
		public Guid Id { get; set; }
		public bool Placement { get; set; }
		public Transform Pose { get; set; }
		public float Fuel { get; set; }
		public float Battery { get; set; }
		public float Health { get; set; }
		public long Upgrades { get; set; }
		public bool Lights { get; set; }
		public bool Brake { get; set; }
		public List<SavedItem> Cargo { get; set; }
	}

	sealed class SavedDevice
	{
		public Guid Id { get; set; }
		public string Kind { get; set; }
		public bool On { get; set; }
		public bool Auxiliary { get; set; }
		public bool Infrared { get; set; }
		public float TimeLeft { get; set; }
		public float Gas { get; set; }
		/// <summary>A safe's password (prop_safe.getData strings slot 0); On is @locked, Auxiliary its door open.</summary>
		public string Password { get; set; }
	}

	static bool Placement( GameObject go ) => go.Tags.TryGetAll( includeAncestors: false ).Contains( VotvMap.PlacementTag );

	/// <summary>
	/// A saved storage item of a class VotV makes an open container (prop_garbageContainer_C, prop_openContainer_*): older
	/// builds gave those a storage window, so a save from then gets what they held put back out where they stand.
	/// </summary>
	static bool OpenContainer( VotvItem item ) => item is { Kind: VotvItemKind.Container, ActorClass: { } c }
		&& (c.StartsWith( "prop_garbageContainer", StringComparison.OrdinalIgnoreCase ) || c.StartsWith( "prop_openContainer", StringComparison.OrdinalIgnoreCase ));

	internal static void MarkId( GameObject go, Guid id ) => go.AddComponent<VotvSaveIdentity>().Key = id;

	static Guid SaveId( GameObject go ) => go.GetComponent<VotvSaveIdentity>( true ) is { Key: var id } && id != Guid.Empty ? id : go.Id;

	static GameObject FindBySaveId( Scene scene, Guid id )
	{
		return scene.Directory.FindByGuid( id ) ?? scene.GetAllObjects( enabled: false ).FirstOrDefault( go => go.IsValid() && SaveId( go ) == id );
	}

	internal static bool NeedsPlacementId( GameObject go ) => IsProp( go )
		|| go.GetComponent<VotvAtv>( true ) != null || go.GetComponent<VotvLightSwitch>( true ) != null
		|| go.GetComponent<VotvToggleProp>( true ) != null || go.GetComponent<VotvKitchen>( true ) != null
		|| go.GetComponent<VotvFixture>( true ) != null || go.GetComponent<VotvMicrowave>( true ) != null
		|| go.GetComponent<VotvSecurityCamera>( true ) != null || go.GetComponent<VotvKerfur>( true ) != null
		|| go.GetComponent<VotvTapeUnit>( true ) != null || go.GetComponent<VotvCremator>( true ) != null
		|| go.GetComponent<VotvSafe>( true ) != null;

	static bool IsProp( GameObject go ) =>
		go.IsValid() && go.GetComponentInParent<VotvAtv>( true ) == null &&
		// A bought microwave's door is re-hung by the microwave on load (VotvMap.HangBoughtDoor); saved, it would come back loose.
		go.GetComponent<VotvHingeDoor>( true )?.Frame?.GetComponent<VotvMicrowave>( true ) is not { Bought: true } &&
		(go.GetComponent<VotvPropMeta>( true ) is { } meta
			? go.GetComponent<Rigidbody>( true ) != null || meta.CanCollect || meta.Kind == VotvItemKind.Container
			: Placement( go ) && go.GetComponent<Rigidbody>( true ) != null && !VotvInventory.IsHinged( go ));

	static IEnumerable<GameObject> Props( Scene scene ) => scene.GetAllObjects( enabled: false ).Where( IsProp );

	static void CaptureWorld( Scene scene, SaveData data )
	{
		data.Props = Props( scene ).Select( go =>
		{
			var item = VotvInventory.Describe( go );
			item.Stashed = null;
			var meta = go.GetComponent<VotvPropMeta>( true );
			return new SavedProp
			{
				Id = SaveId( go ), Placement = Placement( go ), Enabled = go.Enabled, Pose = go.WorldTransform,
				Data = SavedItem.Capture( item ), Temperature = meta?.Temperature ?? 293, Cooked = meta?.Cooked == true
			};
		} ).ToList();
		data.Atvs = scene.GetAllComponents<VotvAtv>().Select( atv => new SavedAtv
		{
			Id = SaveId( atv.GameObject ), Placement = Placement( atv.GameObject ), Pose = atv.WorldTransform,
			Fuel = atv.Fuel, Battery = atv.Battery, Health = atv.Health, Upgrades = atv.InstalledUpgrades,
			Lights = atv.LightsOn, Brake = atv.Brake,
			Cargo = atv.Has( 12 ) ? VotvStorage.ContentsOf( VotvInteract.Trunk( atv ) ).Select( SavedItem.Capture ).ToList() : null
		} ).ToList();
		data.Devices = Devices( scene ).Select( c =>
		{
			var state = new SavedDevice { Id = SaveId( c.GameObject ) };
			(state.Kind, state.On, state.Auxiliary, state.Infrared, state.TimeLeft) = c switch
			{
				VotvLightSwitch a => ("switch", a.On, false, false, 0f),
				VotvToggleProp a => ("toggle", a.On, false, false, 0f),
				VotvKitchen a => ("kitchen", a.Running, false, false, 0f),
				VotvFixture a => ("fixture", a.Running, false, false, 0f),
				VotvMicrowave a => ("microwave", a.Running, false, false, a.TimeLeft),
				VotvSecurityCamera a => ("camera", a.Active, a.FlashlightOn, a.IrOn, 0f),
				VotvKerfur a => ("kerfur", a.IsOn, false, false, 0f),
				VotvTapeUnit a => ("tape", a.Recording, false, false, 0f),
				VotvCremator a => ("cremator", a.Burning, a.Closed, a.Pouring, a.Windup),
				VotvSafe a => ("safe", a.Locked, a.Door?.Open == true, false, 0f),
				_ => throw new InvalidOperationException( "Unknown device." )
			};
			if ( c is VotvCremator cremator ) state.Gas = cremator.GasAmount;
			if ( c is VotvSafe safe ) state.Password = safe.Password;
			return state;
		} ).ToList();
		data.Breakers = VotvReceiver.Of( scene )?.Simulation?.ExportBreakerStates();
	}

	static IEnumerable<Component> Devices( Scene scene ) =>
		scene.GetAllComponents<VotvLightSwitch>().Cast<Component>()
			.Concat( scene.GetAllComponents<VotvToggleProp>() )
			.Concat( scene.GetAllComponents<VotvKitchen>() )
			.Concat( scene.GetAllComponents<VotvFixture>() )
			.Concat( scene.GetAllComponents<VotvMicrowave>() )
			.Concat( scene.GetAllComponents<VotvSecurityCamera>().Where( c => !c.IsRobotCamera ) )
			.Concat( scene.GetAllComponents<VotvKerfur>() )
			.Concat( scene.GetAllComponents<VotvTapeUnit>() )
			.Concat( scene.GetAllComponents<VotvCremator>() )
			.Concat( scene.GetAllComponents<VotvSafe>() );

	static bool Finite( Transform pose ) => float.IsFinite( pose.Position.Length )
		&& float.IsFinite( pose.Scale.Length ) && float.IsFinite( pose.Rotation.x + pose.Rotation.y + pose.Rotation.z + pose.Rotation.w );

	static void ValidateWorld( SaveData data )
	{
		if ( data.Props == null || data.Atvs == null || data.Devices == null || data.Players == null
			|| data.Breakers is { Length: not 5 } ) throw new JsonException( "Missing world state." );
		var ids = new HashSet<Guid>();
		foreach ( var prop in data.Props )
		{
			if ( prop == null || prop.Id == Guid.Empty || !ids.Add( prop.Id ) || !Finite( prop.Pose ) || !float.IsFinite( prop.Temperature ) )
				throw new JsonException( "Invalid saved prop." );
			(prop.Data ?? throw new JsonException( "Missing prop data." )).Validate();
		}
		foreach ( var atv in data.Atvs )
		{
			if ( atv == null || atv.Id == Guid.Empty || !ids.Add( atv.Id ) || !Finite( atv.Pose )
				|| !float.IsFinite( atv.Fuel + atv.Battery + atv.Health ) ) throw new JsonException( "Invalid saved ATV." );
			ValidateItems( atv.Cargo );
		}
		if ( data.Devices.Any( d => d == null || d.Id == Guid.Empty || !float.IsFinite( d.TimeLeft + d.Gas ) ) )
			throw new JsonException( "Invalid saved device." );
		foreach ( var peer in data.Players.Values ) (peer ?? throw new JsonException( "Missing player data." )).Validate();
	}

	static void RestoreWorld( Scene scene, VotvWorldSync sync, SaveData data )
	{
		using var scope = scene.Push();
		var objects = scene.GetAllObjects( enabled: false ).Where( go => go.IsValid() ).ToDictionary( SaveId );
		var propIds = data.Props.Select( p => p.Id ).ToHashSet();
		foreach ( var obj in Props( scene ).ToArray() )
		{
			if ( propIds.Contains( SaveId( obj ) ) ) continue;
			sync.SetHidden( obj.Id, true );
			if ( !Placement( obj ) ) obj.Destroy();
		}
		foreach ( var prop in data.Props )
		{
			var go = objects.GetValueOrDefault( prop.Id );
			if ( !go.IsValid() )
			{
				// The map's dumpsters are no longer saved props: an older save's entry must not spawn a second one.
				if ( prop.Placement && OpenContainer( prop.Data.Item ) ) continue;
				go = sync.HostSpawn( prop.Data.Item, prop.Pose.Position, prop.Pose.Rotation, Vector3.Zero, prop.Id, prop.Pose );
				if ( !go.IsValid() ) continue;
				if ( prop.Placement ) go.Tags.Add( VotvMap.PlacementTag );
				objects[prop.Id] = go;
			}
			Place( go, prop.Pose );
			if ( go.Enabled != prop.Enabled ) sync.SetHidden( go.Id, !prop.Enabled );
		}
		// Restore contents after every prop exists, so stored items can refer to their original object.
		foreach ( var prop in data.Props )
		{
			var go = objects.GetValueOrDefault( prop.Id );
			var meta = go.IsValid() ? go.GetComponent<VotvPropMeta>( true ) : null;
			if ( OpenContainer( prop.Data.Item ) && meta?.Kind != VotvItemKind.Container )
			{
				var held = prop.Data.Restore( scene );
				var at = (go.IsValid() ? go.WorldPosition : prop.Pose.Position) + Vector3.Up * 48;
				foreach ( var stored in held.Contents ?? VotvItem.FromNames( held.ContainerItems ) )
					sync.HostSpawn( stored, at, Rotation.Identity, Vector3.Zero );
				continue;
			}
			if ( !meta.IsValid() ) continue;
			var item = prop.Data.Restore( scene );
			if ( prop.Cooked && item.PropId != meta.PropId && item.PropId != null ) VotvWorldSync.Become( meta, item.PropId );
			(meta.ContainerLocked, meta.UsesLeft, meta.Opened, meta.Temperature, meta.Cooked) =
				(item.ContainerLocked, item.UsesLeft, item.Opened, prop.Temperature, prop.Cooked);
			if ( item.Kind == VotvItemKind.Container )
			{
				var contents = item.Contents ?? VotvItem.FromNames( item.ContainerItems );
				sync.RestoreContainer( go.Id, meta, contents );
			}
			if ( item.Kind == VotvItemKind.Food ) sync.SyncFood( meta );
		}
		var atvIds = data.Atvs.Select( a => a.Id ).ToHashSet();
		foreach ( var atv in scene.GetAllComponents<VotvAtv>().ToArray() )
			if ( !atvIds.Contains( SaveId( atv.GameObject ) ) && !Placement( atv.GameObject ) ) atv.GameObject.Destroy();
		foreach ( var entry in data.Atvs )
		{
			var go = objects.GetValueOrDefault( entry.Id );
			if ( !go.IsValid() ) go = VotvAtv.SpawnAt( scene, entry.Pose.Position, entry.Pose.Rotation, entry.Id );
			if ( !go.IsValid() || go.GetComponent<VotvAtv>( true ) is not { } atv ) continue;
			if ( entry.Placement ) go.Tags.Add( VotvMap.PlacementTag );
			var seat = go.GetComponent<BaseChair>();
			if ( seat?.GetOccupant() is { } rider && rider.IsValid() ) seat.Eject( rider );
			Place( go, entry.Pose );
			(atv.Fuel, atv.Battery, atv.Health, atv.InstalledUpgrades, atv.LightsOn, atv.Brake) =
				(entry.Fuel, entry.Battery, entry.Health, entry.Upgrades, entry.Lights, entry.Brake);
			if ( atv.Has( 12 ) ) sync.RestoreContainer( go.Id, VotvInteract.Trunk( atv ), RestoreItems( entry.Cargo, scene ) ?? new() );
		}
		foreach ( var state in data.Devices )
		{
			var go = objects.GetValueOrDefault( state.Id );
			if ( !go.IsValid() ) continue;
			switch ( state.Kind )
			{
				case "switch" when go.GetComponent<VotvLightSwitch>( true ) is { } a: a.On = state.On; break;
				case "toggle" when go.GetComponent<VotvToggleProp>( true ) is { } a: a.On = state.On; break;
				case "kitchen" when go.GetComponent<VotvKitchen>( true ) is { } a: a.Running = state.On; break;
				case "fixture" when go.GetComponent<VotvFixture>( true ) is { } a: a.Running = state.On; break;
				case "microwave" when go.GetComponent<VotvMicrowave>( true ) is { } a: (a.Running, a.TimeLeft) = (state.On, state.TimeLeft); break;
				case "camera" when go.GetComponent<VotvSecurityCamera>( true ) is { } a: (a.Active, a.FlashlightOn, a.IrOn) = (state.On, state.Auxiliary, state.Infrared); break;
				case "kerfur" when go.GetComponent<VotvKerfur>( true ) is { } a: a.IsOn = state.On; break;
				case "tape" when go.GetComponent<VotvTapeUnit>( true ) is { } a: a.Recording = state.On; break;
				case "cremator" when go.GetComponent<VotvCremator>( true ) is { } a:
					(a.Burning, a.Closed, a.Pouring, a.Windup, a.GasAmount) = (state.On, state.Auxiliary, state.Infrared, state.TimeLeft, state.Gas);
					break;
				// prop_safe.loadData: @locked, then @password
				case "safe" when go.GetComponent<VotvSafe>( true ) is { } a:
					a.Locked = state.On;
					if ( !string.IsNullOrEmpty( state.Password ) ) a.Password = state.Password;
					if ( a.Door is { } door ) door.Open = state.Auxiliary;
					break;
			}
		}
		if ( data.Breakers != null && VotvReceiver.Of( scene ) is { Simulation: { } sim } receiver )
		{
			sim.ImportBreakerStates( data.Breakers );
			receiver.MarkDirty();
		}
	}

	static void Place( GameObject go, Transform pose )
	{
		if ( go.WorldTransform == pose ) return;
		if ( go.Network.Active && go.IsProxy ) go.Network.DropOwnership();
		go.WorldTransform = pose;
		go.Transform.ClearInterpolation();
		if ( go.GetComponent<Rigidbody>( true ) is { } body )
		{
			body.Velocity = Vector3.Zero;
			body.AngularVelocity = Vector3.Zero;
		}
	}
}
