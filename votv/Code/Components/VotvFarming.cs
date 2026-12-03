using System;
using System.Collections.Generic;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvFarmPot : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's farming system driven by <c>list_farmPlants</c> (57 plants).
/// Attached to <c>prop_emptyFillablePot*</c> and spawned for outdoor planted plots.
/// Supports planting any seed from <c>list_farmPlants</c>, watering (rain also waters outdoor plots),
/// growth progression scaled by <c>growRate</c>/<c>nocturnal</c>/<c>maxDryness</c>, and harvesting the real <c>drop</c> prop.
/// </summary>
[Title( "VotV Farm Plot" ), Category( "Voices of the Void" ), Icon( "eco" )]
public sealed partial class VotvFarmPot : Component, Component.IPressable
{
	/// <summary>Growth pace multiplier so crops mature cleanly during a co-op session (real growRate is 3600s).</summary>
	const float GrowthPace = 12f;

#pragma warning disable CS0618
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string PlantId { get; set; } = "";
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Progress { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Water { get; set; } = 0.5f;
#pragma warning restore CS0618

	[Property] public bool OutdoorSoil { get; set; }

	GameObject _sprout;
	string _shownPlant;
	bool _shownRipe;

	Unreal.VotvCatalog.FarmPlant Def =>
		!string.IsNullOrEmpty( PlantId ) && VotvPropCatalog.Catalog?.FarmPlants.TryGetValue( PlantId, out var p ) == true ? p : null;

	public bool HasPlant => !string.IsNullOrEmpty( PlantId );
	public bool Ripe => HasPlant && Progress >= 1f;

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e )
	{
		if ( !HasPlant ) return new( "Plant Pot", "eco", "Hold a seed pack & LMB to plant · E to water" );
		var name = Def?.DisplayName ?? VotvItem.PrettyName( PlantId );
		if ( Ripe ) return new( $"Harvest {name}", "eco", "Ready! Press E to harvest" );
		return new( name, "eco", $"Growing {Progress * 100f:0}%  ·  Water {Water * 100f:0}%  ·  E to water" );
	}

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		if ( Ripe ) { RequestHarvest(); return true; }
		if ( !HasPlant )
		{
			var heldName = VotvShared.HeldItemName?.Invoke() ?? "";
			if ( ResolveSeed( heldName ) is { } seedId )
			{
				VotvShared.ConsumeHeldItem?.Invoke();
				RequestPlant( seedId );
				return true;
			}
			VotvShared.ShowToast( "Hold a seed pack (or buy seeds on the PC Store) to plant here." );
			return true;
		}
		RequestWater( 0.5f );
		VotvShared.ShowToast( $"Watered {Def?.DisplayName ?? PlantId}." );
		return true;
	}

	public static string ResolveSeed( string propId )
	{
		if ( string.IsNullOrWhiteSpace( propId ) || VotvPropCatalog.Catalog is not { } cat ) return null;
		if ( cat.FarmPlants.ContainsKey( propId ) ) return propId;
		foreach ( var kv in cat.FarmPlants )
			if ( propId.Contains( kv.Key, StringComparison.OrdinalIgnoreCase ) || kv.Key.Contains( propId, StringComparison.OrdinalIgnoreCase ) )
				return kv.Key;
		if ( propId.Contains( "seed", StringComparison.OrdinalIgnoreCase ) && cat.FarmPlants.Count > 0 )
			return cat.FarmPlants.Keys.First();
		return null;
	}

	public static bool TryPlantOnGround( Scene scene, Vector3 pos, string seedId )
	{
		if ( !Networking.IsHost ) return false;
		if ( VotvPropCatalog.Catalog?.FarmPlants.TryGetValue( seedId, out var def ) != true || !def.CanGrowInGround ) return false;
		var go = new GameObject( false, $"FarmPlot ({def.DisplayName})" ) { NetworkMode = NetworkMode.Object, WorldPosition = pos };
		var pot = go.AddComponent<VotvFarmPot>();
		pot.OutdoorSoil = true;
		pot.PlantId = seedId;
		pot.Water = 0.85f;
		var box = go.AddComponent<BoxCollider>();
		(box.Center, box.Scale, box.Static) = (Vector3.Up * 6f, new Vector3( 16, 16, 12 ), true);
		go.Enabled = true;
		if ( Networking.IsActive ) go.NetworkSpawn();
		VotvAudio.PlayNetworked( "/Game/audio/effects/physics/footsteps/dirt_1", pos, .7f );
		return true;
	}

	[Rpc.Host]
	public void RequestPlant( string seedId )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvFarmPot>()?.GetMethod( nameof( RequestPlant ) );
		if ( method == null ) { if ( Networking.IsHost ) HostPlant( seedId ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestPlant ), TypeName = typeof( VotvFarmPot ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostPlant( seedId )
		};
		__rpc_Wrapper( in wrapped, seedId ?? "" );
#else
		HostPlant( seedId );
#endif
	}

	void HostPlant( string seedId )
	{
		if ( !Networking.IsHost || HasPlant || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 220 ) ) return;
		if ( ResolveSeed( seedId ) is not { } resolved ) return;
		PlantId = resolved;
		Progress = 0.05f;
		Water = MathF.Max( Water, 0.7f );
		VotvAudio.PlayNetworked( "/Game/audio/effects/physics/footsteps/dirt_1", WorldPosition, .7f );
	}

	[Rpc.Host]
	public void RequestWater( float amount )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvFarmPot>()?.GetMethod( nameof( RequestWater ) );
		if ( method == null ) { if ( Networking.IsHost ) HostWater( amount ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestWater ), TypeName = typeof( VotvFarmPot ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostWater( amount )
		};
		__rpc_Wrapper( in wrapped, amount );
#else
		HostWater( amount );
#endif
	}

	void HostWater( float amount )
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 240 ) ) return;
		Water = Math.Clamp( Water + amount, 0f, 1f );
		VotvAudio.PlayNetworked( "/Game/audio/effects/physics/footsteps/wade_1", WorldPosition, .55f );
	}

	[Rpc.Host]
	public void RequestHarvest()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvFarmPot>()?.GetMethod( nameof( RequestHarvest ) );
		if ( method == null ) { if ( Networking.IsHost ) HostHarvest(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestHarvest ), TypeName = typeof( VotvFarmPot ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostHarvest
		};
		__rpc_Wrapper( in wrapped );
#else
		HostHarvest();
#endif
	}

	void HostHarvest()
	{
		if ( !Networking.IsHost || !Ripe || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 220 ) ) return;
		var def = Def;
		var dropId = !string.IsNullOrEmpty( def?.Drop ) ? def.Drop : "potato";
		var count = def != null ? Random.Shared.Next( def.MinAmount, def.MaxAmount + 1 ) : 1;
		for ( var i = 0; i < count; i++ )
			VotvPropCatalog.Spawn( dropId, WorldPosition + Vector3.Up * (16f + i * 5f), Rotation.Random, Vector3.Up * 35f );
		VotvAudio.PlayNetworked( "/Game/audio/effects/physics/footsteps/grass_1", WorldPosition, .75f );
		VotvAdvancements.Record( Scene, "farm", 1 );
		PlantId = "";
		Progress = 0f;
		if ( OutdoorSoil ) GameObject.Destroy();
	}

	protected override void OnUpdate()
	{
		if ( Networking.IsHost && HasPlant )
		{
			var def = Def;
			var dt = Time.Delta;
			// Outdoor rain naturally waters outdoor plots.
			if ( OutdoorSoil && VotvWeather.Find( Scene ) is { Rain: > 0.25f } )
				Water = MathF.Min( 1f, Water + dt * 0.05f );
			else
				Water = MathF.Max( 0f, Water - dt / MathF.Max( 300f, (def?.MaxDryness ?? 7200f) / GrowthPace ) );

			if ( Progress < 1f && Water > 0.02f )
			{
				var clk = VotvDayNight.Find( Scene );
				var night = clk.IsValid() && (clk.TimeOfDay < .22f || clk.TimeOfDay > .80f);
				var mult = (def?.Nocturnal == true ? (night ? 1.4f : 0.6f) : (night ? 0.5f : 1.2f)) * (0.4f + 0.6f * Water);
				Progress = MathF.Min( 1f, Progress + dt * mult * GrowthPace / MathF.Max( 60f, def?.GrowRate ?? 3600f ) );
			}
		}
		UpdateVisual();
	}

	void UpdateVisual()
	{
		if ( !HasPlant )
		{
			if ( _sprout.IsValid() ) { _sprout.Destroy(); _sprout = null; }
			_shownPlant = null;
			return;
		}
		var ripe = Ripe;
		if ( !_sprout.IsValid() || _shownPlant != PlantId || _shownRipe != ripe )
		{
			if ( _sprout.IsValid() ) _sprout.Destroy();
			_shownPlant = PlantId;
			_shownRipe = ripe;
			var def = Def;
			var mount = Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount;
			var meshPath = ripe ? (def?.RipeMesh ?? def?.GrowMesh) : def?.GrowMesh;
			var model = !string.IsNullOrEmpty( meshPath ) && mount?.MountUrl( meshPath, ".vmdl" ) is { } url
				? Model.Load( url ) : null;
			if ( model is null || model.IsError )
				model = mount?.MountUrl( "/Game/meshes/food/shroom1", ".vmdl" ) is { } fb ? Model.Load( fb ) : Model.Load( "models/dev/box.vmdl" );
			_sprout = new GameObject( GameObject, true, "Plant sprout" ) { NetworkMode = NetworkMode.Never, LocalPosition = Vector3.Up * (OutdoorSoil ? 0f : 10f) };
			var mr = _sprout.AddComponent<ModelRenderer>();
			mr.Model = model;
			if ( !ripe ) mr.Tint = new Color( .75f, .95f, .72f );
		}
		var s = MathX.Lerp( .25f, 1f, Progress );
		var sz = Def?.Size ?? new[] { 1f, 1f, 1f };
		_sprout.LocalScale = new Vector3( sz[0] * s, sz[1] * s, sz[2] * s );
	}
}
