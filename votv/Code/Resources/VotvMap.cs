using System;
using Votv.Unreal;

namespace Votv;

/// <summary>
/// Builds an s&box scene from a .umap: placed and instanced static meshes, the landscape with collision,
/// a sun and sky, and markers for actors we know. Gameplay actors (Blueprints) aren't run.
/// </summary>
/// <remarks>
/// Sandbox serializes the built scene and loads it back, so everything in it must be a resource path: landscape
/// components are child resources of the map ("{map}/landscape/{n}.vmdl"), built on demand.
/// </remarks>
class VotvMap( string pakPath, string title ) : SceneLoader<VotvMount>
{
	public string PakPath { get; } = pakPath;
	public override string Title => title;
	protected override Texture GetThumbnail()
	{
		var bytes = VotvMount.ReadThumbnail( PakPath[(PakPath.LastIndexOf( '/' ) + 1)..] );
		if ( bytes is null ) return null;
		using var bitmap = Bitmap.CreateFromBytes( bytes );
		return bitmap?.ToTexture();
	}

	/// <summary>Objects parked this far out (cm) are hidden templates, not part of the playable world.</summary>
	internal const float MaxCoordinate = 600_000;

	protected override void BuildScene()
	{
		var map = Host.LoadWorld( PakPath );
		foreach ( var warning in map.Warnings.Take( 10 ) ) Log.Warning( $"{PakPath}: {warning}" );
		// Before meshes: CellPlan keeps the translated actors' meshes out of merged cells
		_kismet = VotvKismet.Preflight( map.World );

		BuildEnvironment( map.World );
		BuildLandscape( map.World );
		BuildBsp( map.World );
		BuildSplineMeshes( map.World );
		BuildMeshes( map.World, new GameObject( true, "Meshes" ), Vector3.Zero );
		BuildWater( map.World );
		BuildDecals( map.World, new GameObject( true, "Decals" ), Vector3.Zero );
		var switched = map.World.Controls.Where( c => c.Class == "lightswitch_C" ).SelectMany( c => c.Targets ).ToHashSet( StringComparer.OrdinalIgnoreCase );
		// Lamps a wall switch doesn't already drive get their own use toggle (VotvToggleProp)
		var lamps = map.World.Lights.Where( l => LampClasses.Contains( l.OwnerClass ?? "" ) && !switched.Contains( l.Owner ) && !_kismet.ContainsKey( l.Owner ) ).Select( l => l.Owner ).ToHashSet( StringComparer.OrdinalIgnoreCase );
		var holders = BuildLights( map.World, new GameObject( true, "Lights" ), Vector3.Zero, switched.Union( lamps ).Union( _kismet.Keys ).ToHashSet( StringComparer.OrdinalIgnoreCase ) );
		BuildInteractives( map.World, holders );
		BuildTexts( map.World ); // before BuildBlueprints: a translated actor's text renders bind to their signs (K2_SetText)
		BuildBlueprints( map.World, holders );
		BuildMarkers( map.World );
		BuildPickups( map.World );
		BuildGarbagePiles( map.World );
		BuildTrash( map.World );
		VotvPropCatalog.Register();
		BuildBrokenProps( map.World );
		BuildSeats( map.World );
		BuildDigSpots( map.World );
		BuildToggles( map.World, holders, lamps );
		// Before BuildHinges: the physics-hinged doors it must skip get their Rigidbody here
		BuildMachines( map.World );
		BuildDens( map.World );
		BuildHinges( map.World );
		BuildPower( map.World );
		BuildLadders( map.World );
		BuildAmbience( map.World );
		BuildAreas( map.World );
		BuildEcology( map.World );
		var culling = new GameObject( true, "Culling" );
		culling.AddComponent<VotvLightCuller>();
		new GameObject( true, "VotV Player System" ).AddComponent<VotvPlayerSystem>();
		SetPlacementIds( culling.Scene, PakPath );
		TagMapObjectsAsWorld( culling.Scene );
	}

	internal const string PlacementTag = "votv-placement";

	static void SetPlacementIds( GameObject parent, string path )
	{
		var siblings = new Dictionary<string, int>( StringComparer.Ordinal );
		foreach ( var child in parent.Children )
		{
			var index = siblings.GetValueOrDefault( child.Name );
			siblings[child.Name] = index + 1;
			var key = $"{path}/{child.Name.Length}:{child.Name}#{index}";
			child.Tags.Add( PlacementTag );
			if ( VotvSave.NeedsPlacementId( child ) ) VotvSave.MarkId( child, key.ToGuid() );
			SetPlacementIds( child, key );
		}
	}

	/// <summary>
	/// Marks map-built scenery, fixtures and clutter with Sandbox's "world" tag (leaving the ATV and player-spawned props
	/// untagged) so holding C (Sandbox's PipOverlay inspect menu) doesn't create hundreds of UI pips and drop to 2 FPS.
	/// Physgun, Rope, Weld, VotV Grab/Use/Collect and Sandbox tools that attach to world geometry still work normally.
	/// </summary>
	static void TagMapObjectsAsWorld( Scene scene )
	{
		if ( !scene.IsValid() ) return;
		foreach ( var go in scene.GetAllObjects( false ) )
		{
			if ( !go.IsValid() || go is Scene ) continue;
			if ( go.GetComponentInParent<VotvAtv>() is not null ) continue;
			if ( go.Parent == scene || go.NetworkMode == NetworkMode.Object )
				go.Tags.Add( "world" );
		}
	}

	/// <summary>
	/// Landscape grass (grown per machine from the pak, so the scene stores only the map path) and the host's mushrooms
	/// and falling pinecones.
	/// </summary>
	void BuildEcology( WorldData world )
	{
		if ( world.LandscapeComponents.Count == 0 ) return;
		var go = new GameObject( true, "Forest" );
		go.AddComponent<VotvGrass>().MapPakPath = PakPath;
		go.AddComponent<VotvEcology>();
	}

	/// <summary>The level's BSP brushes, e.g. the alpha bunker's rooms under the base (no static meshes there).</summary>
	void BuildBsp( WorldData world )
	{
		if ( world.BspModel <= 0 ) return;
		var model = Model.Load( $"{Path}/bsp.vmdl" );
		if ( model is null || model.IsError ) return;
		var go = new GameObject( true, "BSP" );
		go.AddComponent<ModelRenderer>().Model = model;
		var collider = go.AddComponent<ModelCollider>();
		collider.Model = model;
		collider.Static = true;
	}

	/// <summary>
	/// The level's decals (murals, posters, signs, graffiti, grime) as <see cref="VotvDecal"/>s, for the materials that
	/// can be drawn as a picture (<see cref="DecalTexture"/>).
	/// </summary>
	void BuildDecals( WorldData world, GameObject root, Vector3 offset )
	{
		var materials = new Dictionary<string, MaterialInfo>( StringComparer.OrdinalIgnoreCase );
		foreach ( var d in world.Decals )
		{
			if ( MathF.Abs( d.Transform.TX ) > MaxCoordinate || MathF.Abs( d.Transform.TY ) > MaxCoordinate || MathF.Abs( d.Transform.TZ ) > MaxCoordinate ) continue;
			var pak = VotvMount.ToPakPath( d.Material );
			if ( pak is null ) continue;
			if ( !materials.TryGetValue( pak, out var info ) ) materials[pak] = info = MaterialInfo.Read( Host, pak );
			var texture = DecalTexture( d, info.Root, info.BaseColor );
			if ( texture is null || d.Opacity <= 0 || Host.MountUrl( texture, ".vtex" ) is not { } url ) continue;

			var (transform, size, depth) = DecalBox( d );
			if ( size.x <= 0 || size.y <= 0 || depth <= 0 ) continue;
			var go = new GameObject( root, true, $"Decal {d.Owner}" );
			go.WorldPosition = transform.Position + offset;
			go.WorldRotation = transform.Rotation;
			var decal = go.AddComponent<VotvDecal>( false );
			(decal.TextureUrl, decal.Size, decal.Depth, decal.Opacity) = (url, size, depth, d.Opacity);
			if ( info.Tint is { } tint ) decal.Tint = new Color( tint[0], tint[1], tint[2] );
			decal.SortLayer = Math.Clamp( d.SortOrder + 128, 0, 255 );
			decal.Enabled = true;
			if ( d.Component is not null ) _components.TryAdd( $"{d.Owner}|{d.Component}", go ); // a translated grime_C binds its Decal here
			if ( d.OwnerClass == "poster_C" ) VotvDecal.MakePoster( go, url );
		}
	}

	/// <summary>
	/// VotV's trash piles (<see cref="WorldData.GarbagePiles"/>, all 871 on untitled_1) as networked
	/// <see cref="VotvGarbagePile"/>s, resting as VotV placed them: kinematic mounds with VotV's garbageCollider dome, so
	/// overlapping neighbours and passing players never move them.
	/// </summary>
	void BuildGarbagePiles( WorldData world )
	{
		if ( world.GarbagePiles.Count == 0 ) return;
		var root = new GameObject( true, "Garbage piles" );
		var ball = Host.MountUrl( VotvGarbagePile.BallMesh, ".vmdl" );
		var collider = Host.MountUrl( VotvGarbagePile.ColliderMesh, ".vmdl" );
		var materials = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var group in world.GarbagePiles.GroupBy( p => p.Owner ) )
		{
			var k = 0;
			foreach ( var pile in group )
			{
				var t = pile.Transform;
				if ( Parked( t ) ) continue;
				if ( !materials.TryGetValue( pile.Mesh, out var material ) ) materials[pile.Mesh] = material = FirstMaterial( pile.Mesh );
				VotvGarbagePile.Create( root, $"Trash pile {pile.Owner} {k++}", ToTransform( t ), Host.MountUrl( pile.Mesh, ".vmdl" ), ball, collider,
					material, ActorRules.ChipPileName( pile.Type ), pile.Owner );
			}
		}
	}

	/// <summary>
	/// trashBitsPile_C junk heaps as walk-through <see cref="VotvTrashBits"/> you pull loose trash out of, and the
	/// trasher_C scatters as host-run <see cref="VotvTrasher"/>s.
	/// </summary>
	void BuildTrash( WorldData world )
	{
		if ( world.TrashBits.Count == 0 && world.Trashers.Count == 0 ) return;
		var root = new GameObject( true, "Trash heaps" );
		var models = new Dictionary<string, Model>( StringComparer.OrdinalIgnoreCase );
		foreach ( var heap in world.TrashBits )
		{
			if ( Parked( heap.Transform ) ) continue;
			if ( !models.TryGetValue( heap.Mesh, out var model ) ) models[heap.Mesh] = model = Host.MountUrl( heap.Mesh, ".vmdl" ) is { } url && Model.Load( url ) is { IsError: false } m ? m : null;
			if ( model is null ) continue;
			var transform = ToTransform( heap.Transform );
			var go = new GameObject( root, true, $"Trash heap {heap.Owner}" ) { WorldTransform = transform };
			Networked( go );
			go.AddComponent<ModelRenderer>().Model = model;
			// An interact-only trigger: players walk through the heap as in VotV (its mesh has no collision there).
			var box = go.AddComponent<BoxCollider>();
			(box.Center, box.Scale, box.IsTrigger, box.Static) = (model.Bounds.Center, Vector3.Max( model.Bounds.Size, Vector3.One * 4 ), true, true);
			var names = new[] { heap.TypeA, heap.TypeB }.Where( t => t > 0 && t < VotvTrashBits.TypeNames.Length ).Select( t => VotvTrashBits.TypeNames[t] ).Distinct();
			var meta = go.AddComponent<VotvPropMeta>();
			(meta.ActorName, meta.ActorClass, meta.DisplayName, meta.Kind, meta.CanCollect, meta.Weight) =
				(heap.Owner, "trashBitsPile_C", $"Trash heap ({string.Join( ", ", names )})", VotvItemKind.TrashHeap, false, 0);
			var bits = go.AddComponent<VotvTrashBits>();
			(bits.TypeA, bits.TypeB, bits.AmountA, bits.AmountB, bits.Key) = (heap.TypeA, heap.TypeB, heap.AmountA, heap.AmountB, heap.Key);
		}
		foreach ( var t in world.Trashers )
		{
			if ( Parked( t.Transform ) ) continue;
			var go = new GameObject( root, true, $"Trasher {t.Owner}" ) { WorldPosition = ToTransform( t.Transform ).Position };
			var trasher = go.AddComponent<VotvTrasher>();
			(trasher.Amount, trasher.Force, trasher.Kinds) = (t.Amount, t.Force, t.Spawn.ToList());
		}
	}

	/// <summary>Mount URL of a mesh's first material slot, or null.</summary>
	string FirstMaterial( string mesh )
	{
		try { return Host.MountUrl( StaticMeshReader.Read( Host.Open( VotvMount.ToPakPath( mesh ) ) ).Materials.FirstOrDefault()?.MaterialPackage, ".vmat" ); }
		catch ( Exception ) { return null; }
	}

	/// <summary>
	/// The picture a decal shows, or null for ones a texture alone can't draw: the darkness volumes (they only darken
	/// tunnels), pure-graph materials (oil stain, rorGraf), the unset poster placeholder, mat_bloodDecal2 (its graph picks
	/// one frame of an 8-frame strip) and mat_dynamicWallDirt, whose graph tiles and masks its overlay (stretched over the
	/// 4 m box it is a hard-edged grey square).
	/// </summary>
	static string DecalTexture( WorldData.Decal d, string root, string baseColor )
	{
		var texture = d.Texture ?? baseColor;
		if ( texture is null || root is "mat_dynamicwalldirt" or "mat_blooddecal2" || d.Material.Contains( "darkness", StringComparison.OrdinalIgnoreCase ) ) return null;
		return texture.EndsWith( "/00000000texture", StringComparison.OrdinalIgnoreCase ) || texture.EndsWith( "/tex_target", StringComparison.OrdinalIgnoreCase )
			? null : texture;
	}

	/// <summary>
	/// A UE decal box as an s&box Decal: transform, picture size and full depth, in inches. UE maps the texture's U to the
	/// box's +Z and V to its +Y; s&box projects along +X with the picture's right on -Y and its top on +Z. So the right
	/// is UE +Z, the top UE -Y, and forward follows from those two (UE +X, unless the transform mirrors: with no angle
	/// fade both sides are painted, so the picture still reads as in UE).
	/// </summary>
	static (Transform Transform, Vector2 Size, float Depth) DecalBox( WorldData.Decal d )
	{
		var m = d.Transform;
		var x = new Vector3( m.M00, -m.M01, m.M02 );
		var up = -new Vector3( m.M10, -m.M11, m.M12 ) * (d.Size[1] < 0 ? -1 : 1);
		var right = new Vector3( m.M20, -m.M21, m.M22 ) * (d.Size[2] < 0 ? -1 : 1);
		var forward = Vector3.Cross( -right.Normal, up.Normal );
		var position = new Vector3( m.TX, -m.TY, m.TZ ) * UnrealSpace.Scale;
		var size = new Vector2( MathF.Abs( d.Size[2] ) * right.Length, MathF.Abs( d.Size[1] ) * up.Length ) * 2 * UnrealSpace.Scale;
		return (new Transform( position, Rotation.LookAt( forward.Normal, up.Normal ) ), size, MathF.Abs( d.Size[0] ) * x.Length * 2 * UnrealSpace.Scale);
	}

	/// <summary>Spline meshes (the river ribbon on Landscape_0), each a world-space child model.</summary>
	void BuildSplineMeshes( WorldData world )
	{
		if ( world.SplineMeshes.Count == 0 ) return;
		var root = new GameObject( true, "Spline meshes" );
		for ( var i = 0; i < world.SplineMeshes.Count; i++ )
		{
			var model = Model.Load( $"{Path}/spline/{i}.vmdl" );
			if ( model is null || model.IsError ) continue;
			var go = new GameObject( root, true, $"{world.SplineMeshes[i].Owner} spline {i}" );
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = model;
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
			if ( model.Physics is null ) continue;
			var collider = go.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = true;
		}
	}

	/// <summary>
	/// VotV water volumes as s&box water: a "water" tagged trigger box (the player controller swims in those); the root's
	/// VotvBuoyancy floats bodies in them (VotV's per-material rule for props, s&box's WaterVolume buoyancy for the rest).
	/// VotV draws the surfaces itself (river ribbon, lake planes), so no WaterBody.
	/// </summary>
	static void BuildWater( WorldData world )
	{
		if ( world.WaterVolumes.Count == 0 ) return;
		var root = new GameObject( true, "Water" );
		foreach ( var w in world.WaterVolumes )
		{
			if ( MathF.Abs( w.Box.TX ) > MaxCoordinate || MathF.Abs( w.Box.TY ) > MaxCoordinate || MathF.Abs( w.Box.TZ ) > MaxCoordinate ) continue;
			var go = new GameObject( root, true, $"{w.Class} {w.Name}" );
			go.WorldTransform = ToTransform( w.Box );
			go.Tags.Add( "water" );
			var box = go.AddComponent<BoxCollider>();
			box.Scale = new Vector3( w.Extent[0], w.Extent[1], w.Extent[2] ) * 2 * UnrealSpace.Scale;
			box.IsTrigger = true;
			box.Static = true;
		}
		root.AddComponent<VotvBuoyancy>();
	}

	/// <summary>
	/// Where sub-areas (VotV streams them in as separate levels around the origin) go in this scene: far below the
	/// terrain, so they can share the scene and every player can move between areas on their own.
	/// </summary>
	static readonly Vector3 AreaOffset = new( 0, 0, -30000 );

	/// <summary>Sub-area maps this scene parsed, released with it.</summary>
	readonly List<string> _areaPaks = new();

	protected override void OnSceneUnloaded()
	{
		Host.Evict( PakPath );
		foreach ( var area in _areaPaks ) Host.Evict( area );
		_areaPaks.Clear();
	}

	/// <summary>Builds each sub-area the map's transitions lead to, and wires transitions both ways.</summary>
	void BuildAreas( WorldData world )
	{
		var mapName = PakPath[(PakPath.LastIndexOf( '/' ) + 1)..];
		foreach ( var area in world.Transitions.Select( t => t.Area ).Where( a => a.Length > 0 && !a.Equals( mapName, StringComparison.OrdinalIgnoreCase ) ).Distinct() )
		{
			var areaPak = Host.Pak.Files.Keys.FirstOrDefault( k => k.EndsWith( $"/{area}.umap", StringComparison.OrdinalIgnoreCase ) );
			if ( areaPak is null ) { Log.Warning( $"{PakPath}: sub-area {area} not found" ); continue; }

			_areaPaks.Add( areaPak[..^".umap".Length] );
			var areaWorld = Host.LoadWorld( areaPak[..^".umap".Length] ).World;
			var root = new GameObject( true, $"Area {area}" );
			BuildMeshes( areaWorld, root, AreaOffset );
			BuildDecals( areaWorld, root, AreaOffset );
			BuildLights( areaWorld, root, AreaOffset );
			BuildCaveGenerators( areaWorld, root );

			var entrances = world.Transitions.Where( t => t.Area == area ).ToList();
			// The way back names this map as its sub-area
			var exits = areaWorld.Transitions.Where( t => t.Area.Equals( mapName, StringComparison.OrdinalIgnoreCase ) ).ToList();
			if ( entrances.Count == 0 || exits.Count == 0 ) continue;

			// VotV opens the area with its authored pawn (sl_caves: mainPlayer_2 at -300,0,-100, facing down the tunnel)
			var pawn = areaWorld.Actors.FirstOrDefault( a => a.Class == "mainPlayer_C" );
			var arriveInArea = pawn.Class is not null ? Spot( root, "Arrive " + area, ToTransform( pawn.Transform ), AreaOffset ) : Arrival( exits[0], areaWorld, AreaOffset, root, "Arrive " + area );
			var outside = OutsideSpots( entrances[0], root, "Arrive back from " + area );
			foreach ( var t in entrances ) Trigger( t, Vector3.Zero, area, arriveInArea );
			foreach ( var t in exits )
			{
				var exit = Trigger( t, AreaOffset, mapName, outside[0] );
				exit.Exit = true;
				exit.Fallbacks = outside;
				exit.FallbackOrigin = ToTransform( entrances[0].Box ).Position;
			}
		}
	}

	/// <summary>A marker at a transform's position (plus offset), facing its yaw.</summary>
	static GameObject Spot( GameObject parent, string name, Transform t, Vector3 offset )
	{
		var go = new GameObject( parent, true, name );
		go.WorldPosition = t.Position + offset;
		go.WorldRotation = Rotation.FromYaw( t.Rotation.Angles().yaw );
		return go;
	}

	/// <summary>
	/// Fallback returns for players with no saved overworld spot: just clear of the entrance box on both sides of its
	/// thinnest horizontal axis, facing away. The transition picks the first one with ground and a clear view of the box.
	/// </summary>
	static List<GameObject> OutsideSpots( WorldData.Transition t, GameObject parent, string name )
	{
		var box = ToTransform( t.Box );
		var half = new Vector3( t.Extent[0] * MathF.Abs( box.Scale.x ), t.Extent[1] * MathF.Abs( box.Scale.y ), 0 ) * UnrealSpace.Scale;
		var axis = (half.x < half.y ? box.Rotation.Forward : box.Rotation.Left).WithZ( 0 ).Normal;
		var reach = MathF.Min( half.x, half.y ) + 60;
		return new[] { 1f, -1f }.Select( ( side, i ) =>
		{
			var go = new GameObject( parent, true, $"{name} {i + 1}" );
			go.WorldPosition = box.Position + axis * side * reach;
			go.WorldRotation = Rotation.LookAt( axis * side );
			return go;
		} ).ToList();
	}

	/// <summary>
	/// VotV's caveSplineMaster grows the cave network at runtime; its gen arrow starts the first junction at the master's
	/// position with scale 2.5 (docs/cave-generator.md). Networked so the host's growth reaches every client.
	/// </summary>
	static void BuildCaveGenerators( WorldData world, GameObject root )
	{
		foreach ( var (_, name, t) in world.Actors.Where( a => a.Class == "caveSplineMaster_C" ) )
		{
			var go = new GameObject( root, true, name );
			go.NetworkMode = NetworkMode.Object;
			var generator = go.AddComponent<VotvCaveGenerator>();
			generator.AreaOffset = AreaOffset;
			generator.Origin = new Vector3( t.TX, t.TY, t.TZ );
			generator.OriginScale = 2.5f;
		}
	}

	readonly Dictionary<string, Material> _overrideMaterials = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>A component's OverrideMaterials entry as a mount material, or null to keep the mesh's own.</summary>
	Material OverrideMaterial( string objectPath )
	{
		if ( objectPath is null ) return null;
		if ( _overrideMaterials.TryGetValue( objectPath, out var cached ) ) return cached;
		var url = Host.MountUrl( objectPath, ".vmat" );
		var material = url is null ? null : Material.Load( url );
		return _overrideMaterials[objectPath] = material is { IsError: false } ? material : null;
	}

	/// <summary>
	/// s&box light colour per unit of Unreal brightness. Sandbox's sun is about 4 and exposure is fixed (as VotV's), so
	/// outdoor lamps (peak ~1) sit at about half the sun and room lamps a little lower, where they light small spaces.
	/// </summary>
	const float LightScale = 2f, IndoorLightScale = 1.4f;
	/// <summary>No single light outshines the sun at its bulb (e.g. the red radio tower rect, 32 cd).</summary>
	const float MaxLightColor = 4f;

	/// <summary>
	/// The map's lights. Lights of actors in <paramref name="switched"/> (a light switch's room) sit on a holder child the
	/// switch toggles; returns those holders by actor.
	/// </summary>
	static Dictionary<string, List<GameObject>> BuildLights( WorldData world, GameObject root, Vector3 offset, HashSet<string> switched = null )
	{
		var holders = new Dictionary<string, List<GameObject>>( StringComparer.OrdinalIgnoreCase );
		foreach ( var l in world.Lights )
		{
			// The drone's lights ride the drone (BuildDrone), not its parking spot. ambientLight_C fills are hidden unless
			// VotV's enableAmbientLight setting is on, and it is off by default.
			if ( l.Intensity <= 0 || l.OwnerClass is "drone_C" or "ambientLight_C" ) continue;
			// Parked templates, e.g. the sky UFOs at 40 km
			if ( MathF.Abs( l.Transform.TX ) > MaxCoordinate || MathF.Abs( l.Transform.TY ) > MaxCoordinate || MathF.Abs( l.Transform.TZ ) > MaxCoordinate ) continue;
			var transform = ToTransform( l.Transform );
			var go = new GameObject( root, true, $"{l.Type} light ({l.Owner})" );
			go.WorldPosition = transform.Position + offset;
			go.WorldRotation = transform.Rotation;
			// Base power drives the base's and basement's lamps and the freezer light.
			var zone = offset == Vector3.Zero ? VotvZones.OfLight( go.WorldPosition ) : VotvZones.Zone.Outdoor;
			if ( (zone != VotvZones.Zone.Outdoor && LampClasses.Contains( l.OwnerClass ?? "" ) && !VotvZones.Bunker.Contains( go.WorldPosition ))
				|| string.Equals( l.Owner, "PointLight3_3", StringComparison.OrdinalIgnoreCase ) )
				go.Tags.Add( "votv-base-light" );
			if ( l.Owner is not null && switched?.Contains( l.Owner ) == true )
			{
				// VotvReceiver's power toggles the tagged object, the switch this holder, VotvLightCuller the Light itself
				var holder = new GameObject( go, true, "Switched" );
				if ( !holders.TryGetValue( l.Owner, out var list ) ) holders[l.Owner] = list = new();
				list.Add( holder );
				go = holder;
			}

			var (peak, attenuation) = Falloff( l );
			var color = new Color( l.Color[0], l.Color[1], l.Color[2] ) * MathF.Min( peak * (zone == VotvZones.Zone.Outdoor ? LightScale : IndoorLightScale), MaxLightColor );
			var radius = l.Radius * UnrealSpace.Scale;
			if ( l.Type != "Point" )
			{
				// shortcut: rect lights become 89° spots, close to their cosine spread; add an area light if s&box gets one
				var rect = l.Type == "Rect";
				var spot = go.AddComponent<SpotLight>();
				spot.LightColor = color;
				spot.Radius = radius;
				spot.Attenuation = attenuation;
				spot.ConeOuter = rect ? 89 : MathF.Min( l.OuterCone, 89 );
				spot.ConeInner = rect ? 0 : MathF.Min( l.InnerCone, spot.ConeOuter );
				spot.Shadows = l.Shadows;
			}
			else
			{
				var point = go.AddComponent<PointLight>();
				point.LightColor = color;
				point.Radius = radius;
				point.Attenuation = attenuation;
				point.Shadows = l.Shadows;
			}
		}
		return holders;
	}

	/// <summary>
	/// s&box lights shine colour * min(1, 10000 / (Attenuation * d²)) with d in inches. Returns the Unreal brightness the
	/// colour should carry and the Attenuation that follows Unreal's falloff.
	/// </summary>
	static (float Peak, float Attenuation) Falloff( WorldData.Light l )
	{
		// Inverse-squared: cd / d(m)², which is exactly s&box's curve beyond 100 in when the colour is cd / 2.54²
		if ( l.InverseSquared ) return (l.Intensity / (2.54f * 2.54f), 1f);
		// Legacy: I * (1 - (d/R)²)^E. Hold I out to 3/4 of its half-brightness distance, then fall as 1/d²: within about
		// 0.1 * I of Unreal's curve for E = 2..16 (checked numerically), and s&box cuts off at the radius too.
		var exponent = MathF.Max( l.FalloffExponent, 0.01f );
		var knee = 0.75f * l.Radius * UnrealSpace.Scale * MathF.Sqrt( 1 - MathF.Pow( 0.5f, 1 / exponent ) );
		return (l.Intensity, 10000f / MathF.Max( knee * knee, 1f ));
	}

	static VotvAreaTransition Trigger( WorldData.Transition t, Vector3 offset, string area, GameObject destination )
	{
		var transform = ToTransform( t.Box );
		var go = new GameObject( true, $"Transition {t.Name} -> {area}" );
		go.WorldTransform = transform.WithPosition( transform.Position + offset );
		// Positive scale only: a mirrored trigger turns its box inside out
		go.WorldScale = new Vector3( MathF.Abs( transform.Scale.x ), MathF.Abs( transform.Scale.y ), MathF.Abs( transform.Scale.z ) );
		var box = go.AddComponent<BoxCollider>();
		box.Scale = new Vector3( t.Extent[0], t.Extent[1], t.Extent[2] ) * 2 * UnrealSpace.Scale;
		box.IsTrigger = true;
		var transition = go.AddComponent<VotvAreaTransition>();
		transition.Area = area;
		transition.Destination = destination;
		return transition;
	}

	/// <summary>
	/// A spot just clear of a transition's trigger, on the side where that area's geometry is (into the tunnel or room),
	/// facing away from the trigger.
	/// </summary>
	static GameObject Arrival( WorldData.Transition t, WorldData world, Vector3 offset, GameObject parent, string name )
	{
		var box = ToTransform( t.Box );
		var center = box.Position + offset;
		var nearby = world.Meshes.SelectMany( m => m.Transforms ).Select( m => ToTransform( m ).Position + offset )
			.Where( p => p.Distance( center ) < 1200 ).ToList();
		var inward = nearby.Count > 0 ? (nearby.Aggregate( Vector3.Zero, ( a, b ) => a + b ) / nearby.Count - center).WithZ( 0 ).Normal : box.Rotation.Forward;
		var reach = new Vector3( t.Extent[0] * box.Scale.x, t.Extent[1] * box.Scale.y, 0 ).Length * UnrealSpace.Scale;

		var go = new GameObject( parent, true, name );
		go.WorldPosition = center + inward * (reach + 60) + Vector3.Up * 16;
		go.WorldRotation = Rotation.LookAt( inward );
		return go;
	}

	/// <summary>
	/// Child models, built on demand from the parsed map: "landscape/{i}", "spline/{i}" (spline meshes), "bsp" (BSP
	/// brushes) and "cells/{x}_{y}" (a static cell's merged collision, see <see cref="StaticCells"/>), all ".vmdl".
	/// </summary>
	protected override ResourceLoader ResolveChild( string name, out ResourceType type )
	{
		type = ResourceType.Model;
		if ( !name.EndsWith( ".vmdl" ) ) return null;
		var stem = name[..^5];
		if ( stem == "bsp" ) return new VotvBspModel( PakPath );
		var slash = stem.IndexOf( '/' );
		if ( slash < 0 ) return null;
		var (kind, id) = (stem[..slash], stem[(slash + 1)..]);
		if ( kind == "landscape" && int.TryParse( id, out var index ) ) return new VotvLandscapeModel( PakPath, index );
		if ( kind == "spline" && int.TryParse( id, out var spline ) ) return new VotvSplineModel( PakPath, spline );
		if ( kind == "mirror" && int.TryParse( id, out var mirror ) ) return new VotvMirrorModel( PakPath, mirror );
		if ( kind == "skel" && int.TryParse( id, out var skeletal ) ) return new VotvSkeletalModel( PakPath, skeletal );
		var parts = id.Split( '_' );
		if ( kind == "cells" && parts.Length == 2 && int.TryParse( parts[0], out var x ) && int.TryParse( parts[1], out var y ) ) return new VotvCellModel( PakPath, x, y );
		return null;
	}

	/// <summary>
	/// Daylight as in Sandbox's own outdoor scenes: a warm sun of ~4. VotV's sun comes from a day-cycle Blueprint that
	/// isn't in the map; <see cref="VotvDayNight"/> drives it. Ambient is per surface, not global (docs/audit-player-lighting.md
	/// §2.4): flat-colour boxed probes (outdoors, base rooms, underground; caves get none, so black), no sky cubemap, and
	/// fixed exposure as in VotV, so dark rooms stay dark instead of being lifted up to 3x.
	/// </summary>
	static void BuildEnvironment( WorldData world )
	{
		var env = new GameObject( true, "Environment" );
		var sun = new GameObject( env, true, "Sun" );
		sun.WorldRotation = Rotation.From( 50, 30, 0 );
		var light = sun.AddComponent<DirectionalLight>();
		light.LightColor = new Color( 4f, 3.67f, 3.16f );
		light.SkyColor = Color.Transparent;
		light.Shadows = true;
		// The sky stays visible but lights nothing: its infinite cubemap would put sky sheen on every basement wall.
		env.AddComponent<SkyBox2D>().SkyIndirectLighting = false;
		// Transparent: any alpha would override the probes on every pixel (AmbientLight.hlsl lerps by it).
		env.AddComponent<AmbientLight>().Color = Color.Transparent;
		// The host's clock and coop rules: networked so every player shares the same sun and admin switches.
		Networked( env );
		var dayNight = env.AddComponent<VotvDayNight>();
		// Capture the map's outdoor sleepCam CameraActor (untitled_1: UE 1790.9, 520.6, 6265 rot 30,170,0, FOV 120).
		var sleepCam = world.Actors.FirstOrDefault( a => string.Equals( a.Name, "sleepCam", StringComparison.OrdinalIgnoreCase ) );
		if ( sleepCam.Name is not null )
		{
			var t = ToTransform( sleepCam.Transform );
			dayNight.HasSleepCam = true;
			dayNight.SleepCamPosition = t.Position;
			dayNight.SleepCamRotation = t.Rotation;
			dayNight.SleepCamFov = 120f;
		}
		// Rain, fog, wind and lightning; VotvDayNight reads it, and it makes its own Fog component here on Environment.
		env.AddComponent<VotvWeather>();

		// Fixed exposure (VotV: r.DefaultFeature.AutoExposure=False). A global volume replaces Sandbox's own tonemapping.
		var exposure = new GameObject( env, true, "Exposure" );
		exposure.AddComponent<PostProcessVolume>().SceneVolume = new Sandbox.Volumes.SceneVolume { Type = Sandbox.Volumes.SceneVolume.VolumeTypes.Infinite };
		var tonemapping = exposure.AddComponent<Tonemapping>();
		(tonemapping.Mode, tonemapping.AutoExposureEnabled, tonemapping.MinimumExposure, tonemapping.MaximumExposure) = (Tonemapping.TonemappingMode.AgX, true, 1f, 1f);

		// Ambient probes: VotvDayNight gives them their white cube and drives their tints (priority picks the layer).
		var ambient = new GameObject( env, true, "Ambient" );
		void Probe( string name, BBox box, int priority )
		{
			var go = new GameObject( ambient, true, name ) { WorldPosition = box.Center };
			var probe = go.AddComponent<EnvmapProbe>();
			probe.Mode = EnvmapProbe.EnvmapProbeMode.CustomTexture;
			probe.Projection = SceneCubemap.ProjectionMode.Box;
			probe.Bounds = BBox.FromPositionAndSize( Vector3.Zero, box.Size );
			probe.Priority = priority;
			probe.Feathering = 2;
			probe.TintColor = Color.Black;
		}
		// Outdoors: everything above the caves (they sit at z -30000).
		Probe( "Ambient outdoor", new BBox( new Vector3( -100000, -100000, -2000 ), new Vector3( 100000, 100000, 30000 ) ), 0 );
		// The Alpha base's rooms only exist on the main map (its ambLigh_ fill lights mark it).
		if ( !world.Lights.Any( l => l.OwnerClass == "ambientLight_C" ) ) return;
		foreach ( var (box, i) in VotvZones.Base.Select( ( b, i ) => (b, i) ) ) Probe( $"Ambient base {i}", box.Grow( -6 ), 10 );
		foreach ( var (box, i) in VotvZones.Underground.Append( VotvZones.Bunker ).Select( ( b, i ) => (b, i) ) ) Probe( $"Ambient underground {i}", box.Grow( -6 ), 20 );
	}

	void BuildLandscape( WorldData world )
	{
		var root = new GameObject( true, "Landscape" );
		for ( var i = 0; i < world.LandscapeComponents.Count; i++ )
		{
			var model = Model.Load( $"{Path}/landscape/{i}.vmdl" );
			if ( model is null || model.IsError ) continue;
			var go = new GameObject( root, true, $"Landscape {i}" );
			go.AddComponent<ModelRenderer>().Model = model;
			var collider = go.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = true;
		}
	}

	void BuildMeshes( WorldData world, GameObject root, Vector3 offset )
	{
		var models = new Dictionary<string, Model>( StringComparer.OrdinalIgnoreCase );
		Model LoadModel( string mesh )
		{
			if ( models.TryGetValue( mesh, out var m ) ) return m;
			var url = Host.MountUrl( mesh, ".vmdl" );
			return models[mesh] = url is null ? null : Model.Load( url );
		}

		// Static scenery of the main map goes into cells (scene objects + merged collision); sub-areas stay per object
		var cells = offset == Vector3.Zero ? StaticCells.Of( world ) : null;
		var merged = cells is null ? new HashSet<WorldData.Placement>() : cells.Values.SelectMany( c => c.Select( i => i.Placement ) ).ToHashSet();
		if ( cells is not null ) BuildCells( cells, LoadModel );

		var vehicles = new Dictionary<string, GameObject>();
		bool hasReceiver = false;
		var mounts = new Dictionary<string,VotvDish>();
		var antennas = new Dictionary<string,GameObject>();
		var dishTerminals = new List<GameObject>();
		foreach ( var body in world.Meshes.Where( m => m.Mesh.EndsWith( "/newAtv_body", StringComparison.OrdinalIgnoreCase ) && m.Owner is not null && m.Transforms.Count == 1 ) )
		{
			var t = ToTransform( body.Transforms[0] );
			var vehicle = new GameObject( root, true, body.Owner );
			vehicle.WorldTransform = t.WithPosition( t.Position + offset );
			vehicle.NetworkMode = NetworkMode.Object;
			vehicle.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
			vehicles[body.Owner] = vehicle;
			var physics = vehicle.AddComponent<Rigidbody>();
			physics.MassOverride = 600;
			physics.OverrideMassCenter = true;
			physics.MassCenterOverride = Vector3.Down * 4;
			physics.LinearDamping = 0.25f;
			physics.AngularDamping = 0.8f;
			physics.StartAsleep = true;
			var chair = vehicle.AddComponent<BaseChair>();
			chair.SeatPosition = new GameObject( vehicle, true, "Saddle" );
			chair.SeatPosition.LocalPosition = new Vector3( -10, 0, 35 );
			chair.EyePosition = new GameObject( vehicle, true, "Rider eyes" );
			chair.EyePosition.LocalPosition = new Vector3( -10, 0, 53 );
			var left = new GameObject( vehicle, true, "Dismount left" );
			left.LocalPosition = new Vector3( 0, 48, 8 );
			var right = new GameObject( vehicle, true, "Dismount right" );
			right.LocalPosition = new Vector3( 0, -48, 8 );
			chair.ExitPoints = new[] { left, right };
			chair.TooltipTitle = "Ride ATV";
			chair.TooltipDescription = "Move to drive, sprint for turbo, jump to toggle the handbrake.";
			vehicle.AddComponent<VotvAtv>();
			var meta = vehicle.AddComponent<VotvPropMeta>();
			(meta.ActorName, meta.ActorClass, meta.DisplayName, meta.Kind, meta.CanCollect, meta.Weight) = (body.Owner, "ATV_C", "ATV", VotvItemKind.Atv, false, 600);
			meta.ModelPath = Host.MountUrl( body.Mesh, ".vmdl" );
		}
		var doors = BuildDoors( world, root, offset );
		var mirrored = MirroredMeshes( world );
		var described = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var wiredDevices = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		var vendingCabinets = new Dictionary<string, GameObject>( StringComparer.OrdinalIgnoreCase );
		var vendingRows = new List<(string Owner, GameObject Row)>();

		var pinned = PinnedProps( world, merged, vehicles, LoadModel );
		foreach ( var placement in world.Meshes )
		{
			if ( merged.Contains( placement ) ) continue;
			// VotV's sky dome (newwsky) is a huge collidable sphere; s&box's own sky replaces it
			if ( placement.Owner?.Contains( "sky", StringComparison.OrdinalIgnoreCase ) == true ) continue;
			// A pot's dirt / soil layer is drawn by its VotvFarmPot, on the pot, so it moves with it and follows the dirt level.
			if ( placement.Component is "dirt" or "soil" && PotSoil( placement.OwnerClass ) ) continue;

			var model = LoadModel( placement.Mesh );
			if ( model is null || model.IsError ) continue;
			// Hidden placements are only there to collide
			if ( !placement.Visible && model.Physics is null ) continue;
			// A mirroring transform draws a mirrored copy at positive scale (negative scale flips winding and culling bounds)
			var mirror = placement.Transforms.Count == 1 && Det( placement.Transforms[0] ) < 0 && Model.Load( $"{Path}/mirror/{mirrored.FindIndex( m => m.Equals( placement.Mesh, StringComparison.OrdinalIgnoreCase ) )}.vmdl" ) is { IsError: false } flipped ? flipped : null;
			if ( mirror is not null ) model = mirror;
			doors.TryGetValue( placement.Owner ?? "", out var door );
			bool? leftLeaf = door is null ? null : placement.Component switch { "door_L" or "doorshadow_L" => true, "door_R" or "doorshadow_R" => false, _ => null };

			// Everything rooted at the ATV, including child actors like its radio, rides on it; only the chassis collides
			vehicles.TryGetValue( placement.Root ?? placement.Owner ?? "", out var vehicle );
			var chassis = placement.Mesh.EndsWith( "/newAtv_body", StringComparison.OrdinalIgnoreCase );
			if ( vehicle is not null && !chassis && !placement.Visible ) continue;
			var vendingStock = CellPlan.IsVendingStock( placement );
			var vendingMachine = CellPlan.IsVendingMachine( placement.OwnerClass );
			var vendingCabinet = vendingMachine && placement.Component == "StaticMesh";
			var group = vehicle ?? (vendingStock || placement.Transforms.Count > 1 ? new GameObject( root, true, model.ResourceName ) : root);
			if ( vendingStock ) vendingRows.Add( (placement.Owner, group) );
			var station = Station( placement );
			foreach ( var t in placement.Transforms )
			{
				if ( MathF.Abs( t.TX ) > MaxCoordinate || MathF.Abs( t.TY ) > MaxCoordinate || MathF.Abs( t.TZ ) > MaxCoordinate ) continue;

				var go = chassis && vehicle is not null ? vehicle : new GameObject( group, true, vehicle is null ? placement.Owner ?? model.ResourceName : model.ResourceName );
				if ( vehicle != null && placement.Mesh.Contains( "/newAtv_parts_wheel_", StringComparison.OrdinalIgnoreCase ) ) go.Tags.Add( "atv-wheel" );
				if ( vehicle != null && placement.Mesh.EndsWith( "/newAtv_parts_handle", StringComparison.OrdinalIgnoreCase ) ) go.Tags.Add( "atv-handle" );
				var transform = ToTransform( t );
				if ( mirror is not null ) transform = transform.WithScale( new Vector3( MathF.Abs( transform.Scale.x ), MathF.Abs( transform.Scale.y ), MathF.Abs( transform.Scale.z ) ) );
				go.WorldTransform = transform.WithPosition( transform.Position + offset );
				if ( leftLeaf is { } left )
				{
					go.SetParent( door.GameObject, true );
					(left ? door.LeftLeaves : door.RightLeaves).Add( go );
				}
				if ( placement.OwnerClass is "passwordLock_C" or "lightswitch_C" && placement.Owner is { } part )
				{
					if ( !_parts.TryGetValue( part, out var list ) ) _parts[part] = list = new();
					list.Add( (go, placement.Component, model) );
				}
				// VotV hides helper meshes (e.g. radiotower "rend", a 90 m cube) with the "invisible" material
				// shortcut: only skips when every overridden slot is invisible; partial slots still render
				if ( placement.Visible && !Invisible( placement ) )
				{
					var renderer = go.AddComponent<ModelRenderer>();
					renderer.Model = model;
					if ( !placement.CastShadow || LampClasses.Contains( placement.OwnerClass ?? "" )
						|| placement.Mesh.Contains( "/newlights/", StringComparison.OrdinalIgnoreCase )
						|| placement.Mesh.Contains( "/ceilLamp/", StringComparison.OrdinalIgnoreCase ) )
						renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
					for ( var slot = 0; slot < (placement.Materials?.Count ?? 0); slot++ )
						if ( OverrideMaterial( placement.Materials[slot] ) is { } material ) renderer.Materials.SetOverride( slot, material );
				}
				if ( vendingStock ) continue;
				if ( vendingCabinet && placement.Owner is { } machine ) vendingCabinets.TryAdd( machine, go );
				if ( placement.Owner?.StartsWith( "dish", StringComparison.OrdinalIgnoreCase ) == true )
				{
					if ( placement.Mesh.EndsWith( "/prot_satellite_rotat" ) )
					{
						go.NetworkMode = NetworkMode.Object;
						var dish = go.AddComponent<VotvDish>();
						dish.Actor = placement.Owner;
						var index = Array.FindIndex( Signals.SignalReceiver.DishActors, a => a.Equals( placement.Owner, StringComparison.OrdinalIgnoreCase ) );
						dish.Callsign = index < 0 ? placement.Owner : Signals.SignalReceiver.DishKeys[index]["dish_".Length..].ToUpperInvariant();
						mounts[placement.Owner] = dish;
					}
					if ( placement.Mesh.EndsWith( "/prot_satellite_dish" ) )
					{
						go.NetworkMode = NetworkMode.Object;
						antennas[placement.Owner] = go;
					}
				}
				// Coordinate radar towers cr1/cr2/cr3: rot_Z (coordinateRadar_top) tracks scanning points 0/1/2 live.
				if ( placement.OwnerClass == "coordRadarDish_C"
					&& (string.Equals( placement.Component, "rot_Z", StringComparison.OrdinalIgnoreCase )
						|| placement.Mesh.EndsWith( "/coordinateRadar_top", StringComparison.OrdinalIgnoreCase ))
					&& placement.Owner switch { "coordRadarDish_2" => 0, "coordRadarDish2" => 1, "coordRadarDish3" => 2, _ => -1 } is var towerIdx
					&& towerIdx >= 0 )
				{
					go.AddComponent<VotvCoordTower>().Index = towerIdx;
				}
				// Digital clocks (clocks2_5 on the signal desk, clocks_2 upstairs, clocks3_3): live HH:MM readout.
				if ( placement.OwnerClass == "clocks_C"
					&& (placement.Mesh.EndsWith( "/clock2", StringComparison.OrdinalIgnoreCase )
						|| placement.Mesh.EndsWith( "/clocks", StringComparison.OrdinalIgnoreCase )) )
				{
					go.AddComponent<VotvClock>().TiltedFace = placement.Mesh.EndsWith( "/clocks", StringComparison.OrdinalIgnoreCase );
				}
				// Wind turbines: spin rotor/blade sub-mesh with weather wind.
				if ( placement.OwnerClass == "windturbine_C"
					&& (placement.Mesh.Contains( "blade", StringComparison.OrdinalIgnoreCase )
						|| placement.Mesh.Contains( "rotor", StringComparison.OrdinalIgnoreCase )
						|| placement.Component.Contains( "blade", StringComparison.OrdinalIgnoreCase )) )
				{
					go.AddComponent<VotvWindTurbine>();
				}
				// Interactive world devices & gameplay fixtures (one component per actor).
				if ( offset == Vector3.Zero && vehicle is null && placement.Owner is { } devOwner && placement.OwnerClass is { } devCls
					&& (!vendingMachine || vendingCabinet)
					&& wiredDevices.Add( devOwner ) )
				{
					AttachWorldDevice( go, devCls );
					if ( go.GetComponent<VotvFarmPot>() is { NeedsDirt: true } emptyPot && world.Props.TryGetValue( devOwner, out var potProp ) )
						emptyPot.DirtLevel = potProp.DirtLevel;
					if ( go.GetComponent<VotvSafe>() is { } safe && world.Props.TryGetValue( devOwner, out var safeProp ) )
						(safe.Locked, safe.Password, safe.Objects) = (safeProp.Locked, safeProp.Password, safeProp.Objects);
				}
				if ( station != null && placement.Visible && offset == Vector3.Zero )
				{
					if ( !hasReceiver )
					{
						var runtime = new GameObject( true, "Signal receiver" );
						runtime.NetworkMode = NetworkMode.Object;
						runtime.AddComponent<VotvReceiver>();
						hasReceiver = true;
					}
					go.NetworkMode = NetworkMode.Object;
					go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
					go.AddComponent<VotvComputer>().Station = station;
					if ( station == "Terminal" ) dishTerminals.Add( go );
					if ( !placement.Collision || model.Physics == null )
					{
						var surface = go.AddComponent<BoxCollider>();
						surface.Center = model.Bounds.Center;
						surface.Scale = model.Bounds.Size;
						surface.Static = true;
					}
				}
				if ( (vehicle is null ? placement.Collision : chassis) && model.Physics is not null )
				{
					var falls = FallsAfterBreak( world, t );
					// A drive is a prop_drive like any other (VotvDriveSlot takes it in by touch); the other stations are desk parts.
					var loose = vehicle is null && (station is null or "Drive") && (falls || VotvMannequin.IsStandingProp( placement.OwnerClass ) || !pinned.Contains( placement )) && IsLooseProp( placement, model, transform );
					var collider = go.AddComponent<ModelCollider>();
					collider.Model = model;
					// Door leaves are keyframed: they slide with their object and push players
					collider.Static = vehicle is null && !loose && leftLeaf is null;
					if ( loose )
					{
						// Host-simulated and networked like Sandbox's spawned props; asleep until touched, so loading doesn't settle ~1800 bodies.
						// Takeover: a client grabbing, carrying, throwing or hooking it must own it to move it.
						go.NetworkMode = NetworkMode.Object;
						go.Network.SetOwnerTransfer( OwnerTransfer.Takeover );
						go.Network.SetOrphanedMode( NetworkOrphaned.Host );
						var body = go.AddComponent<Rigidbody>();
						body.StartAsleep = !falls;
						if ( placement.MassKg > 0 ) body.MassOverride = MathF.Min( placement.MassKg, VotvModel.MaxPropMass );
						if ( placement.Owner is { } propOwner && world.Props.TryGetValue( propOwner, out var looseProp )
							&& go.GetComponent<ModelRenderer>() is { } renderer )
						{
							var casts = looseProp.ShadowOverride ?? (placement.CastShadow && VotvPropCatalog.CastsShadow( looseProp.PropId ));
							renderer.RenderType = casts ? ModelRenderer.ShadowRenderType.On : ModelRenderer.ShadowRenderType.Off;
						}
					}
					if ( !loose && VotvMannequin.IsStandingProp( placement.OwnerClass ) ) Networked( go );
					if ( placement.Component is "door_L" or "door_R" && leftLeaf is not null ) go.AddComponent<VotvDoorLeaf>();
					// customWall_C: breakable concrete, e.g. what the basement secret wall slab hides.
					if ( placement.OwnerClass == "customWall_C" && !loose ) VotvBreakable.Wall( go, transform.Scale );
					if ( vehicle is null && placement.Owner is { } owner && world.Props.TryGetValue( owner, out var prop ) && described.Add( owner ) )
						Describe( go, prop, placement, model, loose );
				}
				// The actor's main object (first with a collider) for the gameplay pass: seats, lamps, hinges, radios
				if ( offset == Vector3.Zero && vehicle is null && placement.Owner is { } actor && go != root )
				{
					(go.GetComponent<Collider>() is not null ? _owners : _ownersAny).TryAdd( actor, go );
					if ( placement.Transforms.Count == 1 ) _components.TryAdd( $"{actor}|{placement.Component}", go );
				}
				if ( offset == Vector3.Zero && placement.Visible ) DeskPart( go, placement, LoadModel );
			}
		}
		// Display rows can appear before their cabinet in the cooked exports.
		foreach ( var (owner, row) in vendingRows )
		{
			if ( vendingCabinets.TryGetValue( owner, out var cabinet ) ) row.SetParent( cabinet, true );
			else row.Destroy();
		}
		foreach ( var (owner, dish) in mounts )
			if ( antennas.TryGetValue( owner, out var antenna ) ) dish.Antenna = antenna;
		// S2: Each dish hut has a server box beside its SAT terminal so all 54 servers (30 base + 24 dish) can fail & be repaired.
		foreach ( var term in dishTerminals )
		{
			var dish = mounts.Values.Where( d => d.WorldPosition.Distance( term.WorldPosition ) < 1500 ).MinBy( d => d.WorldPosition.Distance( term.WorldPosition ) );
			if ( dish == null ) continue;
			var srv = new GameObject( root, true, $"Server ({dish.Callsign})" );
			srv.WorldPosition = term.WorldPosition + term.WorldRotation.Right * (55 * UnrealSpace.Scale);
			srv.WorldRotation = term.WorldRotation;
			srv.AddComponent<VotvServerRack>().Name = dish.Callsign;
		}
	}

	/// <summary>
	/// The per-class component of a placed actor (<paramref name="spawned"/> false, from the map pass) or of a bought / dropped copy
	/// (<see cref="VotvPropCatalog.AttachDevice"/>). A spawned prop is already a Takeover network object, so it is never made
	/// Fixed here; the cases marked <c>when spawned</c> are classes the map wires through another pass or not at all.
	/// </summary>
	internal static void AttachWorldDevice( GameObject go, string cls, bool spawned = false )
	{
		switch ( cls )
		{
			// A bought or dropped prop_drive (and its _ae / _explosive / _unbreakable kin) carries its own recording, as a placed one does.
			case not null when spawned && cls.StartsWith( "prop_drive_", StringComparison.OrdinalIgnoreCase ):
				go.AddComponent<VotvComputer>().Station = "Drive";
				break;
			// BuildToggles (placed radios): switch with use, looped radionoise, off to start.
			case not null when spawned && cls.StartsWith( "prop_radio", StringComparison.OrdinalIgnoreCase ):
				var radio = go.AddComponent<VotvToggleProp>();
				radio.Title = "Radio";
				RadioToggle( radio );
				break;
			// BuildMachines' BuildMicrowave needs the placed actor's parts; a spawned one copies them from a placed microwave.
			case "prop_microwave_C" when spawned:
				BuildBoughtMicrowave( go );
				break;
			// Dirt-filled pots, plantable. Blueprint soil mesh: fpot_0 dirt compostLayer_5 x(.85,.85,.858); fpot_1 soil compostLayer_1 z 6 x.555.
			case "prop_farmPot_C" or "prop_farmPot_flat_C" or "prop_farmPot_small_C":
				Net( go, spawned );
				var farmPot = go.AddComponent<VotvFarmPot>();
				(farmPot.SoilLayer, farmPot.SoilHeight, farmPot.SoilScale) = cls switch
				{
					"prop_farmPot_flat_C" => (5, 0f, new Vector3( .85f, .85f, .858f )),
					"prop_farmPot_small_C" => (1, 6f, new Vector3( .555f )),
					_ => (0, 0f, Vector3.One)
				};
				break;
			case "prop_workbench_C" or "prop_workbench_portable_C" or "prop_workbench_cuttingboard_C":
				go.AddComponent<VotvWorkbench>();
				break;
			case "kitchen_C":
				Net( go, spawned );
				go.AddComponent<VotvKitchen>();
				break;
			case "prop_vending_C" or "prop_vending_soda_C" or "prop_coffeevending_C":
				Net( go, spawned );
				var vend = go.AddComponent<VotvVending>();
				vend.Kind = cls.Contains( "coffee", StringComparison.OrdinalIgnoreCase ) ? "coffee"
					: cls.Contains( "soda", StringComparison.OrdinalIgnoreCase ) ? "soda" : "snack";
				break;
			case "prop_shower_C":
				Net( go, spawned );
				var shower = go.AddComponent<VotvFixture>();
				(shower.Shower, shower.Sound, shower.SoundPosition, shower.Volume, shower.Pitch) =
					(true, "/Game/audio/effects/waterRiverLoop", go.WorldPosition, 0.25f, 1.85f);
				break;
			case "atm_C":
				Net( go, spawned );
				go.AddComponent<VotvAtm>();
				break;
			case "prop_safe_C" or "prop_safe_maid_C":
				Net( go, spawned );
				go.AddComponent<VotvSafe>();
				break;
			case "bunkerHatch_C":
				Net( go, spawned );
				go.AddComponent<VotvBunkerHatch>();
				break;
			case "telescope_C":
				go.AddComponent<VotvTelescope>();
				break;
			// Empty pots take dirt, not seeds. Blueprint defaults: replacePotWith, addDirt, dirtCollide (z, radius cm), dirt mesh scale.
			case "prop_emptyFillablePot_C" or "prop_emptyFillablePot_small_C":
				Net( go, spawned );
				var emptyPot = go.AddComponent<VotvFarmPot>();
				(emptyPot.FilledId, emptyPot.AddDirt, emptyPot.DirtCollide, emptyPot.SoilScale) = cls == "prop_emptyFillablePot_C"
					? ("fpot_0", 3, new Vector2( 25, 15 ), new Vector3( .85f, .85f, .858f ))
					: ("fpot_1", 5, new Vector2( 10, 8 ), new Vector3( .45f, .45f, .318f ));
				break;
			case "prop_bombBarrel_C" or "prop_pipebomb_C" or "prop_pipebomb_sticky_C" or "prop_grenade_C" or "prop_landmine_C":
				Net( go, spawned );
				go.AddComponent<VotvExplosive>();
				break;
			// The dumpster (prop_garbageContainer_C, a prop_openContainer_C) gets nothing: what lands in it just lies in it.
			case "prop_garbageBin_C" or "prop_garbageBin_blue_C" or "prop_garbageBin_brown_C"
				or "prop_garbageBin_green_C" or "prop_garbageBin_yellow_C" or "prop_garbageBin_black_C":
				if ( !spawned ) go.NetworkMode = NetworkMode.Object;
				go.AddComponent<VotvGarbageBin>();
				break;
			case "alarmLamp_C":
				go.AddComponent<VotvAlarmLamp>();
				break;
		}
	}

	/// <summary>
	/// The main desk's back panels (lid1..4) and module slots (mod1..12), and the radar console's meshslot1..4, measured in
	/// untitled_1 (analogDScreenTest_2, panel_radar_2; docs/computers.md §7.1, §8.4). The radar's module cards (meshmodule1..4)
	/// are hidden until filled, so each slot gets a physmodule card of its own.
	/// </summary>
	static void DeskPart( GameObject go, WorldData.Placement p, Func<string, Model> load )
	{
		var c = p.Component ?? "";
		if ( p.OwnerClass == "analogDScreenTest_C" && c.StartsWith( "lid" ) && c.Length > 3 && char.IsDigit( c[3] ) )
			go.AddComponent<VotvBackPanel>().Index = c[3] - '1';
		else if ( p.OwnerClass == "analogDScreenTest_C" && c.StartsWith( "mod" ) && int.TryParse( c[3..], out var mod ) )
		{
			var slot = go.AddComponent<VotvModuleSlot>();
			(slot.Index, slot.Card) = (mod - 1, go.GetComponent<ModelRenderer>());
		}
		else if ( p.OwnerClass == "panel_radar_C" && c.StartsWith( "meshslot" ) && int.TryParse( c[8..], out var r ) )
		{
			var card = new GameObject( go, true, "Module card" );
			var renderer = card.AddComponent<ModelRenderer>();
			renderer.Model = load( VotvModuleSlot.ModuleMesh );
			var slot = go.AddComponent<VotvModuleSlot>();
			(slot.Index, slot.Card) = (Signals.SignalReceiver.DeskSlots + r - 1, renderer);
		}
	}

	/// <summary>
	/// Pickups beside the base PC so the module loop can be tried at once (VotV sells these; untitled_1 places none):
	/// two desk modules, a radar module and a wrench, on the PC table (laptop_3 stands at 320, 1800, 6352.5).
	/// </summary>
	void BuildPickups( WorldData world )
	{
		if ( !world.Meshes.Any( m => m.Owner == "laptop_3" ) ) return;
		Model Load( string mesh ) => Host.MountUrl( mesh, ".vmdl" ) is { } url ? Model.Load( url ) : null;
		static Transform At( float x, float y, float z ) => new( new Vector3( x, -y, z ) * UnrealSpace.Scale );
		var module = Load( VotvModuleSlot.ModuleMesh );
		foreach ( var (id, y) in new[] { (27, 1640f), (3, 1660f), (24, 1680f) } )
			VotvModuleSlot.Prop( module, At( 320, y, 6362 ), $"Module: {VotvModuleSlot.ModuleName( id )}", VotvItemKind.Module, id, spawn: false );
		VotvModuleSlot.Prop( Load( "/Game/meshes/tools/tools_wrench" ), At( 320, 1700, 6362 ), "Wrench", VotvItemKind.Wrench, spawn: false );
	}

	/// <summary>Actor name to its main built object (first with a collider, else any), main map only.</summary>
	readonly Dictionary<string, GameObject> _owners = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, GameObject> _ownersAny = new( StringComparer.OrdinalIgnoreCase );

	GameObject OwnerObject( string owner ) => owner is null ? null : _owners.GetValueOrDefault( owner ) ?? _ownersAny.GetValueOrDefault( owner );

	/// <summary>"actor|component" to the object built for that static mesh component (single placements, main map).</summary>
	readonly Dictionary<string, GameObject> _components = new( StringComparer.OrdinalIgnoreCase );

	static bool Parked( UMatrix t ) => MathF.Abs( t.TX ) > MaxCoordinate || MathF.Abs( t.TY ) > MaxCoordinate || MathF.Abs( t.TZ ) > MaxCoordinate;

	/// <summary>Light owners use can switch on and off (when no wall switch already drives them).</summary>
	static readonly HashSet<string> LampClasses = new( StringComparer.OrdinalIgnoreCase ) { "lampPost_C", "ceilingLamp_C", "ceilingLamp_hanging_C", "prop_lamp_C", "lightOut_ceil_C", "lightOut_floor_C", "lightOut_wall_C" };

	/// <summary>
	/// Visible TextRenderComponents as <see cref="VotvTextSign"/>s. UE text faces local +X and reads along local -Y;
	/// after the Y mirror of <see cref="ToTransform"/> that is s&box +X / +Y, and TextRenderer faces -X reading along -Y,
	/// so the sign turns 180° about its up axis. XScale/YScale stretch the text's width (local Y) and height (local Z).
	/// </summary>
	void BuildTexts( WorldData world )
	{
		if ( world.Texts.Count == 0 ) return;
		var root = new GameObject( true, "Text signs" );
		foreach ( var t in world.Texts )
		{
			if ( Parked( t.Transform ) ) continue;
			var transform = ToTransform( t.Transform );
			var go = new GameObject( root, true, $"Text {t.Owner} {t.Component}" );
			go.WorldPosition = transform.Position;
			go.WorldRotation = transform.Rotation * Rotation.FromYaw( 180 );
			go.WorldScale = new Vector3( 1, MathF.Abs( transform.Scale.y ) * t.XScale, MathF.Abs( transform.Scale.z ) * t.YScale );
			_components.TryAdd( $"{t.Owner}|{t.Component}", go );
			var sign = go.AddComponent<VotvTextSign>( false );
			sign.Text = t.Text;
			sign.Color = new Color( t.Color[0], t.Color[1], t.Color[2], t.Color.Length > 3 ? t.Color[3] : 1 );
			sign.Size = t.WorldSize * UnrealSpace.Scale;
			sign.HorizontalAlignment = t.HAlign switch { 0 => TextRenderer.HAlignment.Left, 1 => TextRenderer.HAlignment.Center, _ => TextRenderer.HAlignment.Right };
			sign.VerticalAlignment = t.VAlign switch { 0 => TextRenderer.VAlignment.Top, 1 => TextRenderer.VAlignment.Center, _ => TextRenderer.VAlignment.Bottom };
			sign.Enabled = true;
		}
	}

	/// <summary>
	/// Props VotV breaks at BeginPlay (prop_cubicle6_11 @instaBreak): their list_breakableProps gibs, placed by each gib's
	/// relativeTransform and awake, so the ceiling cubicle comes down as its 7 wall panels (cubicleP_0..2).
	/// </summary>
	static void BuildBrokenProps( WorldData world )
	{
		if ( world.Broken.Count == 0 || VotvPropCatalog.Catalog is not { } catalog ) return;
		var root = new GameObject( true, "Broken props" );
		foreach ( var (name, transform) in world.Broken )
		{
			if ( Parked( transform ) || !world.Props.TryGetValue( name, out var prop ) || catalog.Breakables.GetValueOrDefault( prop.PropId ?? "" ) is not { } row ) continue;
			foreach ( var (gib, relative) in row.Gibs )
				VotvPropCatalog.Build( gib, ToTransform( relative.Then( transform ) ).WithScale( 1 ), awake: true )?.SetParent( root, true );
		}
	}

	/// <summary>
	/// Each sitBox_C as a <see cref="VotvSeat"/> on its own child of the chair (so a bench's three seats are picked by
	/// where you look), with a small box for the use trace. Seats ride along with loose chairs.
	/// </summary>
	void BuildSeats( WorldData world )
	{
		if ( world.Seats.Count == 0 ) return;
		var root = new GameObject( true, "Seats" );
		foreach ( var s in world.Seats )
		{
			if ( Parked( s.Transform ) ) continue;
			var t = ToTransform( s.Transform );
			var chair = OwnerObject( s.Root );
			var go = new GameObject( chair ?? root, true, $"Seat {s.Name}" );
			go.WorldPosition = t.Position;
			go.WorldRotation = Rotation.FromYaw( t.Rotation.Angles().yaw );
			var moving = chair?.Components.Get<Rigidbody>( FindMode.EverythingInSelfAndAncestors ) is not null;
			var box = go.AddComponent<BoxCollider>();
			(box.Center, box.Scale, box.Static) = (Vector3.Down * 2, new Vector3( 16, 16, 4 ), !moving);
			if ( !moving && chair?.NetworkMode != NetworkMode.Object ) Networked( go );
			var seat = go.AddComponent<VotvSeat>();
			seat.EyeOffset = new Vector3( s.Location[0], -s.Location[1], s.Location[2] ) * UnrealSpace.Scale;
			seat.TooltipTitle = "Sit";
		}
	}

	/// <summary>
	/// dirthole_item_C buried items as networked <see cref="VotvDigSpot"/>s, and dirthole_rake_C patches as local spots with
	/// nothing in them (digging there only plays the dig sound).
	/// </summary>
	static void BuildDigSpots( WorldData world )
	{
		if ( world.DigSpots.Count == 0 ) return;
		var root = new GameObject( true, "Dig spots" );
		foreach ( var d in world.DigSpots )
		{
			if ( Parked( d.Transform ) ) continue;
			var go = new GameObject( root, true, $"{d.Class} {d.Name}" ) { WorldPosition = ToTransform( d.Transform ).Position };
			if ( d.Item is not null ) Networked( go );
			go.AddComponent<VotvDigSpot>().ItemId = d.Item ?? "";
		}
	}

	/// <summary>
	/// Use toggles: lamps (their light holders, <paramref name="lamps"/>) and radios (prop_radio_*, VotV's radionoise loop),
	/// on the actor's own object, given a box when it has no collider of its own.
	/// </summary>
	void BuildToggles( WorldData world, Dictionary<string, List<GameObject>> holders, HashSet<string> lamps )
	{
		VotvToggleProp Add( string owner, string title )
		{
			var go = OwnerObject( owner );
			if ( go is null || go.GetComponent<VotvToggleProp>() is not null ) return null;
			if ( go.GetComponent<Collider>() is null )
			{
				var bounds = go.GetComponent<ModelRenderer>()?.Model?.Bounds ?? BBox.FromPositionAndSize( Vector3.Zero, 8 );
				var box = go.AddComponent<BoxCollider>();
				(box.Center, box.Scale, box.Static) = (bounds.Center, Vector3.Max( bounds.Size, Vector3.One * 4 ), true);
			}
			if ( go.NetworkMode != NetworkMode.Object ) Networked( go );
			var toggle = go.AddComponent<VotvToggleProp>();
			toggle.Title = title;
			return toggle;
		}
		foreach ( var owner in lamps )
		{
			var cls = world.Lights.First( l => string.Equals( l.Owner, owner, StringComparison.OrdinalIgnoreCase ) ).OwnerClass;
			if ( Add( owner, cls == "lampPost_C" ? "Lamp post" : cls.StartsWith( "ceilingLamp" ) ? "Ceiling lamp" : "Lamp" ) is { } lamp )
				lamp.Targets = holders.GetValueOrDefault( owner ) ?? new();
		}
		foreach ( var prop in world.Props.Values.Where( p => p.Class.StartsWith( "prop_radio", StringComparison.OrdinalIgnoreCase ) ) )
			if ( Add( prop.Name, "Radio" ) is { } radio ) RadioToggle( radio );
	}

	static void RadioToggle( VotvToggleProp radio ) => (radio.LoopSound, radio.On) = ("/Game/audio/effects/radionoise", false);

	static void Net( GameObject go, bool spawned )
	{
		if ( !spawned ) Networked( go );
	}

	/// <summary>Pot classes whose dirt / soil mesh component <see cref="VotvFarmPot"/> draws.</summary>
	static bool PotSoil( string cls ) => cls is "prop_emptyFillablePot_C" or "prop_emptyFillablePot_small_C" or "prop_farmPot_flat_C" or "prop_farmPot_small_C";

	/// <summary>
	/// prop_swinger_C parts as <see cref="VotvHingeProp"/>s (docs/swinger-doors.md): pivot @axisLocation, swinging about the
	/// part's own @axis from <see cref="WorldData.Prop.HingeClosed"/> to <see cref="WorldData.Prop.HingeOpen"/>.
	/// </summary>
	void BuildHinges( WorldData world )
	{
		// A swinger is a child actor of the prop it hangs on (prop_garbageBin's cap ChildActorComponent on its StaticMesh).
		var roots = world.Meshes.Where( m => m.Owner != null && m.Root != null && m.Root != m.Owner )
			.GroupBy( m => m.Owner ).ToDictionary( g => g.Key, g => g.First().Root );
		foreach ( var prop in world.Props.Values.Where( p => p.HingeAxis is not null ) )
		{
			var go = OwnerObject( prop.Name );
			if ( go is null || go.Components.Get<Rigidbody>( FindMode.EverythingInSelfAndAncestors ) is not null ) continue;
			foreach ( var collider in go.Components.GetAll<Collider>() ) collider.Static = false; // keyframed, pushes players
			// On a loose prop (the wheelie bins) it rides that body instead of hanging where the prop was placed. Colliders
			// only look for a parent Rigidbody when enabled, so re-enable them to join it; the prop's network object syncs it.
			if ( roots.TryGetValue( prop.Name, out var root ) && OwnerObject( root )?.GetComponent<Rigidbody>() is { } body )
			{
				go.SetParent( body.GameObject, true );
				foreach ( var collider in go.Components.GetAll<Collider>() )
				{
					collider.Enabled = false;
					collider.Enabled = true;
				}
			}
			else if ( go.NetworkMode != NetworkMode.Object ) Networked( go );
			var hinge = go.AddComponent<VotvHingeProp>();
			var l = prop.HingeLocation;
			hinge.Pivot = new Vector3( l[0], -l[1], l[2] ) * UnrealSpace.Scale;
			(hinge.Axis, hinge.ClosedAngle, hinge.OpenAngle) = (HingeAxis( prop.HingeAxis ), prop.HingeClosed, prop.HingeOpen);
			(hinge.OpenSound, hinge.CloseSound) = (prop.HingeOpenSound, prop.HingeCloseSound);
			hinge.Title = VotvPropCatalog.Resolve( prop.PropId )?.DisplayName is { Length: > 0 } title && title != prop.PropId ? title : "Door";
			// prop_safeDoor_C.ReceiveBeginPlay @119-@214: safe = GetParentActor()
			if ( root is not null ) hinge.Safe = OwnerObject( root )?.GetComponent<VotvSafe>();
		}
	}

	/// <summary>
	/// The s&amp;box local axis whose <see cref="Rotation.FromAxis"/> turn by θ equals Unreal's MakeRotator roll (X), pitch (Y)
	/// or yaw (Z) by θ after <see cref="ToTransform"/>'s Y mirror.
	/// </summary>
	static Vector3 HingeAxis( string axis ) => axis switch { "X" => Vector3.Forward, "Y" => Vector3.Right, _ => Vector3.Down };

	/// <summary>
	/// Pass 9A machines from <see cref="WorldData.MachineParts"/>: the cargo lift, cremator, microwave, sinks, toilets and
	/// lockers. Their use boxes become <see cref="VotvActivationPoint"/>s and their hinged doors <see cref="VotvHingeDoor"/>s.
	/// </summary>
	void BuildMachines( WorldData world )
	{
		if ( world.MachineParts.Count == 0 ) return;
		var root = new GameObject( true, "Machines" );
		GameObject Part( string owner, string component ) => owner is null ? null : _components.GetValueOrDefault( $"{owner}|{component}" );
		foreach ( var group in world.MachineParts.Where( p => !Parked( p.Transform ) ).GroupBy( p => p.Root ) )
		{
			var parts = group.ToList();
			WorldData.MachinePart Named( string component, string owner ) => parts.FirstOrDefault( p => p.Owner == (owner ?? group.Key) && p.Component == component );
			string ChildActor( string cls ) => world.Meshes.FirstOrDefault( m => m.Root == group.Key && m.OwnerClass == cls )?.Owner;
			try
			{
				switch ( parts[0].RootClass )
				{
					case "cargoLift_C": BuildCargoLift( root, group.Key, Named, Part( ChildActor( "prop_cargolift_C" ), "StaticMesh" ) ); break;
					case "cremator_C": BuildCremator( root, group.Key, Named, Part, world, ChildActor( "prop_swinger_crematorDoor_C" ) ); break;
					case "prop_microwave_C": BuildMicrowave( group.Key, Named, Part, world, ChildActor( "prop_microwaveDoor_C" ) ); break;
					case "sink_C" or "toilet_C": BuildFixture( group.Key, parts[0].RootClass == "toilet_C", Named, Part ); break;
					case "drone_C": BuildDrone( root, group.Key, Named, Part, world ); break;
					case "droneConsole_C": BuildDroneConsole( root, group.Key, Named, Part ); break;
					// coordinate radar towers cr1..cr3 (by actor, docs/spec-cctv-towers-weather.md §2.1) and the radio tower: the panel billboards.
					case "coordRadarDish_C" when group.Key switch { "coordRadarDish_2" => "cr1", "coordRadarDish2" => "cr2", "coordRadarDish3" => "cr3", _ => null } is { } tower:
						BuildTowerPanel( root, tower, Named( "panel", null ) ?? Named( "fusesRoot", null ) );
						break;
					case "radiotower_C": BuildTowerPanel( root, "radio", Named( "puzzleRoot", null ) ?? Named( "fusesRoot", null ) ); break;
					case "wallunit_tapes_C": BuildTapeUnit( root, group.Key, Named( "reelbox_use", null ), Named( "reelbox_small", null ) ); break;
					case "locker_C" or "locker_personal_C":
						// locker: timeline "a" (0.5 s) turns the "axis" arrow, which holds the door, from yaw 0 to -100
						if ( Named( "axis", null ) is { } axis )
							HingeDoor( root, Part( group.Key, "door" ), Part( group.Key, "StaticMesh" ), ToTransform( axis.Transform ).Position, 100, "Locker",
								"/Game/audio/effects/locker_open", "/Game/audio/effects/locker_close" );
						break;
				}
			}
			catch ( Exception ex ) { Log.Warning( $"{PakPath}: machine {group.Key}: {ex.Message}" ); }
		}
	}

	/// <summary>
	/// antibreatherSPawner_C (untitled_1: antibreatherSPawner_2) as a networked <see cref="VotvAntibreatherDen"/>. Its blockRock and
	/// blockRock1 (exports #39121/#39122) are single placed meshes built above, never merged into a static cell (see CellPlan.Mergeable).
	/// </summary>
	void BuildDens( WorldData world )
	{
		foreach ( var owner in world.Meshes.Where( m => m.OwnerClass == "antibreatherSPawner_C" ).Select( m => m.Owner ).Distinct() )
		{
			// renderCheck_spawn (an invisible sphere) sits at the actor root with no relative transform.
			if ( _components.GetValueOrDefault( $"{owner}|renderCheck_spawn" ) is not { } at ) continue;
			var go = new GameObject( true, $"{owner} den" ) { WorldTransform = at.WorldTransform.WithScale( 1 ) };
			Networked( go );
			var den = go.AddComponent<VotvAntibreatherDen>();
			den.Rock = _components.GetValueOrDefault( $"{owner}|blockRock" );
			den.Nest = _components.GetValueOrDefault( $"{owner}|blockRock1" );
			// shortcut: untitled_1's caveEntryCheck/musicTrigger world centres (probe near), read the sphere components if another den appears.
			den.EntryCenter = new Vector3( -65600, 56826, 8248 ) * UnrealSpace.Scale;
			den.MusicCenter = new Vector3( -65450, 60031, 9147 ) * UnrealSpace.Scale;
		}
	}

	/// <summary>A tower's control panel (<see cref="VotvTowerPanel"/>), pressable around its panel billboard; local on every machine.</summary>
	static void BuildTowerPanel( GameObject root, string tower, WorldData.MachinePart at )
	{
		if ( at is null ) return;
		var go = new GameObject( root, true, $"Tower panel {tower}" ) { WorldTransform = ToTransform( at.Transform ).WithScale( 1 ) };
		go.AddComponent<VotvTowerPanel>().TowerId = tower;
	}

	/// <summary>
	/// wallunit_tapes_C: one networked <see cref="VotvTapeUnit"/> whose box spans both reel slots (reelbox_use and reelbox_small,
	/// as placed: wallunit_tapes_2 at UE (60, 2415, 6255), yaw 180), standing a little proud of the wall so the use trace finds it.
	/// </summary>
	static void BuildTapeUnit( GameObject root, string actor, WorldData.MachinePart big, WorldData.MachinePart small )
	{
		var boxes = new[] { big, small }.Where( p => p?.Extent is { Length: 3 } ).ToList();
		if ( boxes.Count == 0 ) return;
		var points = boxes.SelectMany( p =>
		{
			var t = ToTransform( p.Transform );
			var e = new Vector3( p.Extent[0], p.Extent[1], p.Extent[2] ) * UnrealSpace.Scale;
			return new BBox( -e, e ).Corners.Select( c => t.PointToWorld( c ) );
		} ).ToList();
		var bounds = BBox.FromPoints( points );
		var go = new GameObject( root, true, $"Log tape recorder ({actor})" ) { WorldPosition = bounds.Center, WorldRotation = ToTransform( boxes[0].Transform ).Rotation };
		Networked( go );
		var local = BBox.FromPoints( points.Select( p => go.WorldTransform.PointToLocal( p ) ) );
		var box = go.AddComponent<BoxCollider>();
		(box.Center, box.Scale, box.Static) = (local.Center, Vector3.Max( local.Size, new Vector3( 6, 6, 6 ) ) + Vector3.One * 2, true);
		go.AddComponent<VotvTapeUnit>();
	}

	/// <summary>
	/// cordSocket_C outlets (a small use box at the plug's "dir" spot) and the visible cord_C plugs on their appliances
	/// (docs/brains-and-power.md §1). Nothing starts plugged in: the map saves no socket links.
	/// </summary>
	void BuildPower( WorldData world )
	{
		if ( world.Sockets.Count == 0 && world.Cords.Count == 0 ) return;
		var root = new GameObject( true, "Power" );
		foreach ( var s in world.Sockets )
		{
			if ( Parked( s.Transform ) ) continue;
			var go = new GameObject( root, true, s.Name ) { WorldTransform = ToTransform( s.Transform ).WithScale( 1 ) };
			go.Tags.Add( "votv-usable" );
			go.Tags.Add( "votv-socket" );
			var socket = go.AddComponent<VotvPowerSocket>();
			(socket.AlwaysPowered, socket.Generator) = (!s.Base && !s.Child, s.Child);
			var box = go.AddComponent<BoxCollider>();
			(box.Center, box.Scale, box.IsTrigger, box.Static) = (go.WorldTransform.PointToLocal( socket.SocketPosition ), new Vector3( 3 ), true, true);
		}
		foreach ( var c in world.Cords )
		{
			if ( Parked( c.Transform ) || (_components.GetValueOrDefault( $"{c.Appliance}|StaticMesh" ) ?? OwnerObject( c.Appliance )) is not { } appliance ) continue;
			var t = ToTransform( c.Transform );
			VotvPowerCord.Create( appliance, t.Position, t.Rotation, c.MaxLength * UnrealSpace.Scale ).GameObject.SetParent( root, true );
		}
	}

	/// <summary>
	/// The 29 ladder_C / ladder_old_C / ladder_wood_C actors as "ladder" triggers (s&amp;box's MoveModeLadder climbs those),
	/// spanning their segment meshes (@length of them, 100 cm apart in untitled_1) plus the top one, deep and wide enough to stand in.
	/// </summary>
	static void BuildLadders( WorldData world )
	{
		if ( world.Ladders.Count == 0 ) return;
		var root = new GameObject( true, "Ladders" );
		var rungs = world.Meshes.Where( m => ActorRules.IsLadder( m.OwnerClass ) && m.Component?.StartsWith( "segment", StringComparison.OrdinalIgnoreCase ) == true )
			.GroupBy( m => m.Owner, StringComparer.OrdinalIgnoreCase ).ToDictionary( g => g.Key, g => g.SelectMany( m => m.Transforms ).ToList(), StringComparer.OrdinalIgnoreCase );
		foreach ( var l in world.Ladders )
		{
			if ( Parked( l.Transform ) ) continue;
			var frame = ToTransform( l.Transform ).WithScale( 1 );
			var local = rungs.TryGetValue( l.Name, out var segments ) && segments.Count > 0
				? BBox.FromPoints( segments.Select( m => frame.PointToLocal( ToTransform( m ).Position ) ) )
				: new BBox( new Vector3( 15, 0, 0 ) * UnrealSpace.Scale, new Vector3( 15, 0, 100 * (Math.Max( l.Length, 1 ) - 1) ) * UnrealSpace.Scale );
			local = new BBox( local.Mins - new Vector3( 8, 12, 0 ), local.Maxs + new Vector3( 8, 12, 100 * UnrealSpace.Scale ) );
			var go = new GameObject( root, true, $"{l.Class} {l.Name}" ) { WorldTransform = frame };
			go.Tags.Add( "ladder" );
			var box = go.AddComponent<BoxCollider>();
			(box.Center, box.Scale, box.IsTrigger, box.Static) = (local.Center, local.Size, true, true);
		}
	}

	/// <summary>A pak box as a use trigger at its world transform and extent (inches).</summary>
	static VotvActivationPoint ActivationPoint( GameObject parent, WorldData.MachinePart box, string label, bool moves )
	{
		var t = ToTransform( box.Transform );
		var go = new GameObject( parent, true, $"Use {box.Component}" ) { WorldPosition = t.Position, WorldRotation = t.Rotation };
		var size = new Vector3( box.Extent[0] * MathF.Abs( t.Scale.x ), box.Extent[1] * MathF.Abs( t.Scale.y ), box.Extent[2] * MathF.Abs( t.Scale.z ) ) * 2 * UnrealSpace.Scale;
		return ActivationPoint( go, box.Component, label, size, Vector3.Zero, moves );
	}

	static VotvActivationPoint ActivationPoint( GameObject go, string name, string label, Vector3 size, Vector3 center, bool moves )
	{
		go.Tags.Add( "votv-usable" );
		var collider = go.AddComponent<BoxCollider>();
		(collider.Center, collider.Scale, collider.IsTrigger, collider.Static) = (center, Vector3.Max( size, Vector3.One ), true, !moves);
		var point = go.AddComponent<VotvActivationPoint>();
		(point.PointName, point.Label) = (name, label);
		return point;
	}

	static GameObject MachineObject( GameObject parent, string name, UMatrix transform )
	{
		var go = new GameObject( parent, true, name ) { WorldTransform = ToTransform( transform ).WithScale( 1 ) };
		Networked( go );
		return go;
	}

	/// <summary>A machine light (hidden in the pak until switched on) on its own disabled object, lit as BuildLights would.</summary>
	static (PointLight Light, Color Full, float Gain) MachineLight( GameObject parent, WorldData.Light l )
	{
		var go = new GameObject( parent, false, $"Light ({l.Owner})" ) { WorldTransform = ToTransform( l.Transform ).WithScale( 1 ) };
		var (peak, attenuation) = Falloff( l );
		var full = MathF.Min( peak * LightScale, MaxLightColor );
		var light = go.AddComponent<PointLight>();
		(light.LightColor, light.Radius, light.Attenuation, light.Shadows) = (new Color( l.Color[0], l.Color[1], l.Color[2] ) * full, l.Radius * UnrealSpace.Scale, attenuation, false);
		return (light, light.LightColor, peak * LightScale / MathF.Max( full, 1e-4f ));
	}

	/// <summary>
	/// A door on a HingeJoint to its frame: dynamic and convex (its hulls, else its bounds' box), not colliding with the
	/// frame (VotV's constraints set bDisableCollision), grabbable but never collectable. <paramref name="openAngle"/> is
	/// about the door's own up axis in the s&amp;box sense (Unreal yaw +θ is -θ after the Y mirror).
	/// </summary>
	static VotvHingeDoor HingeDoor( GameObject root, GameObject door, GameObject frame, Vector3 pivot, float openAngle, string title, string openSound, string closeSound, bool lockable = false )
	{
		if ( !door.IsValid() || door.GetComponent<Rigidbody>() is not null || door.GetComponent<ModelRenderer>()?.Model is not { IsError: false } model ) return null;
		var mesh = door.GetComponent<ModelCollider>();
		if ( model.Physics is null || model.Physics.Parts.Any( p => p.Meshes.Count > 0 ) )
		{
			mesh?.Destroy();
			var box = door.AddComponent<BoxCollider>();
			// A little clearance so a shut door doesn't rub its neighbours
			(box.Center, box.Scale) = (model.Bounds.Center, Vector3.Max( model.Bounds.Size - 1, 0.5f ));
		}
		else if ( mesh is not null ) mesh.Static = false;
		else door.AddComponent<ModelCollider>().Model = model;
		door.SetParent( root, true );
		// Takeover, so a client can take it over to swing it by hand
		door.NetworkMode = NetworkMode.Object;
		door.Network.SetOwnerTransfer( OwnerTransfer.Takeover );
		door.Network.SetOrphanedMode( NetworkOrphaned.Host );
		door.Tags.Add( "votv-hinge-door" );

		var size = model.Bounds.Size * door.WorldScale / UnrealSpace.Scale;
		var body = door.AddComponent<Rigidbody>();
		body.MassOverride = MathF.Min( VotvModel.MaxPropMass, MathF.Max( 1, MathF.Pow( MathF.Abs( size.x * size.y * size.z ) * 0.75f * 0.001f, 0.75f ) ) );
		(body.StartAsleep, body.AngularDamping, body.LinearDamping) = (true, 2, 0.5f);

		var at = new Transform( pivot, door.WorldRotation );
		var joint = door.AddComponent<HingeJoint>();
		joint.Attachment = Joint.AttachmentMode.LocalFrames;
		joint.LocalFrame1 = door.WorldTransform.WithScale( 1 ).ToLocal( at );
		// The frame's side sits half-open, so ±half the swing spans closed..open whatever the joint's sign convention:
		// shut stops flush at the frame (prop_swinger's limit), never past it into the body.
		var middle = at.WithRotation( Rotation.FromAxis( door.WorldRotation.Up, openAngle / 2 ) * door.WorldRotation );
		// A frame with no physics of its own (or above it) leaves the joint on the world, whose frame is world space.
		var anchored = frame.IsValid() && (frame.Components.Get<Rigidbody>( FindMode.EverythingInSelfAndAncestors ) is not null
			|| frame.Components.Get<Collider>( FindMode.EverythingInSelfAndAncestors ) is not null);
		joint.LocalFrame2 = anchored ? frame.WorldTransform.WithScale( 1 ).ToLocal( middle ) : middle;
		joint.Body = frame;
		joint.EnableCollision = false;
		joint.LimitEnabled = true;
		var half = MathF.Abs( openAngle ) / 2;
		// prop_swinger set(): a lockable door starts with its constraint locked at the closed stop until opened.
		(joint.MinAngle, joint.MaxAngle) = lockable ? (openAngle / 2, openAngle / 2) : (-half, half);

		var swing = door.AddComponent<VotvHingeDoor>();
		(swing.Title, swing.Frame, swing.Axis, swing.OpenAngle, swing.OpenSound, swing.CloseSound, swing.Lockable) = (title, frame, Vector3.Up, openAngle, openSound, closeSound, lockable);
		swing.ClosedRotation = (frame.IsValid() ? frame.WorldRotation.Inverse : Rotation.Identity) * door.WorldRotation;
		swing.ClosedLocal = frame.IsValid() ? frame.WorldTransform.ToLocal( door.WorldTransform ) : door.WorldTransform;
		var meta = door.GetComponent<VotvPropMeta>() ?? door.AddComponent<VotvPropMeta>();
		(meta.DisplayName, meta.CanCollect, meta.ActorName, meta.Weight) = (title, false, door.Name, body.MassOverride);
		return swing;
	}

	/// <summary>
	/// prop_swinger on a physics hinge (cremator, microwave): shut at <see cref="WorldData.Prop.HingeClosed"/> (the placed
	/// pose for both) and open 2 · @swingLimitAngle about @axis Z, Unreal yaw + unless @isBackwards (s&amp;box − about up).
	/// </summary>
	static VotvHingeDoor SwingerDoor( GameObject root, WorldData world, string owner, GameObject door, GameObject frame, string title, string openSound, string closeSound )
	{
		if ( owner is null || !world.Props.TryGetValue( owner, out var prop ) || prop.HingeAxis != "Z" || prop.HingeClosed != 0 || !door.IsValid() ) return null;
		var l = prop.HingeLocation;
		var pivot = door.WorldTransform.PointToWorld( new Vector3( l[0], -l[1], l[2] ) * UnrealSpace.Scale );
		return HingeDoor( root, door, frame, pivot, -prop.HingeOpen, title, openSound ?? prop.HingeOpenSound, closeSound ?? prop.HingeCloseSound, prop.HingeLockable );
	}

	/// <summary>cargoLift_C: the prop_cargolift platform and its three buttons (buttonsElev rides the platform).</summary>
	static void BuildCargoLift( GameObject root, string name, Func<string, string, WorldData.MachinePart> named, GameObject platform )
	{
		if ( !platform.IsValid() || named( "DefaultSceneRoot", null ) is not { } origin ) return;
		foreach ( var collider in platform.Components.GetAll<Collider>() ) collider.Static = false; // keyframed: pushes what stands on it
		Networked( platform );
		var go = MachineObject( root, name, origin.Transform );
		var lift = go.AddComponent<VotvCargoLift>();
		(lift.Platform, lift.Bottom, lift.Up) = (platform, platform.WorldPosition, go.WorldRotation.Up);
		foreach ( var button in new[] { "buttonsElev", "buttonsElev1", "buttonsElev2" } )
			if ( named( button, null ) is { Extent: not null } box )
				ActivationPoint( button == "buttonsElev" ? platform : go, box, "Cargo lift", button == "buttonsElev" ).Target = go;
	}

	static void BuildCremator( GameObject root, string name, Func<string, string, WorldData.MachinePart> named, Func<string, string, GameObject> part, WorldData world, string doorOwner )
	{
		if ( named( "DefaultSceneRoot", null ) is not { } origin ) return;
		var go = MachineObject( root, name, origin.Transform );
		var cremator = go.AddComponent<VotvCremator>();
		cremator.Door = SwingerDoor( root, world, doorOwner, part( doorOwner, "StaticMesh" ), part( name, "body" ), "Cremator door", null,
			named( "crematorDoorClose", null )?.Sound );
		foreach ( var point in new[] { "gasValve", "info" } )
			if ( named( point, null ) is { Extent: not null } box ) ActivationPoint( go, box, "Cremator", false );
		// The handle mesh itself is the use target (QueryOnly on the usable channel); it turns, so its trigger rides it
		if ( part( name, "handle" ) is { } handle && handle.GetComponent<ModelRenderer>()?.Model is { IsError: false } model )
		{
			cremator.Handle = handle;
			ActivationPoint( new GameObject( handle, true, "Use handle" ), "handle", "Cremator", model.Bounds.Size, model.Bounds.Center, true ).Target = go;
		}
		if ( named( "firelight", null )?.Light is { } l ) (cremator.Fire, cremator.FireColor, cremator.FireGain) = MachineLight( go, l );
		if ( named( "burning", null ) is { Extent: not null } burning )
		{
			var t = ToTransform( burning.Transform );
			cremator.Chamber = t.WithScale( 1 );
			cremator.ChamberExtents = new Vector3( burning.Extent[0] * MathF.Abs( t.Scale.x ), burning.Extent[1] * MathF.Abs( t.Scale.y ), burning.Extent[2] * MathF.Abs( t.Scale.z ) ) * UnrealSpace.Scale;
		}
		cremator.BurnSoundPosition = named( "audio_burn", null ) is { } burn ? ToTransform( burn.Transform ).Position : go.WorldPosition;
		cremator.Nozzle = named( "nozzlePour", null ) is { } nozzle ? ToTransform( nozzle.Transform ).Position : go.WorldPosition;
	}

	/// <summary>prop_microwave_C: everything rides the microwave body (it can be a loose prop).</summary>
	static void BuildMicrowave( string name, Func<string, string, WorldData.MachinePart> named, Func<string, string, GameObject> part, WorldData world, string doorOwner )
	{
		if ( part( name, "StaticMesh" ) is not { } body ) return;
		if ( body.NetworkMode != NetworkMode.Object ) Networked( body );
		var rigidbody = body.GetComponent<Rigidbody>();
		var moves = rigidbody is not null;
		// list_props microwave2_0 is heavy_ False, so VotV carries it (VotvInventory.IsHeavy reads only heavy_); its hulls' mass
		// (capped 35) × massMultiply 2 would make the carry crawl.
		// shortcut: a fixed 15 kg (30 kg VotV mass) rather than the cooked mass × MassScale 10; use the real mass if the carry feels off.
		if ( moves ) rigidbody.MassOverride = 15;
		var microwave = body.AddComponent<VotvMicrowave>();
		microwave.Door = SwingerDoor( body.Parent, world, doorOwner, part( doorOwner, "StaticMesh" ), body, "Microwave door",
			named( "audio_open", doorOwner )?.Sound, named( "audio_close", doorOwner )?.Sound );
		if ( named( "Box", null ) is { Extent: not null } box )
		{
			ActivationPoint( body, box, "Microwave", moves );
			var t = ToTransform( box.Transform );
			microwave.Box = body.WorldTransform.WithScale( 1 ).ToLocal( t.WithScale( 1 ) );
			microwave.BoxExtents = new Vector3( box.Extent[0], box.Extent[1], box.Extent[2] ) * UnrealSpace.Scale;
		}
		if ( named( "PointLight", null )?.Light is { } l ) microwave.Light = MachineLight( body, l ).Light;
		if ( part( name, "plate" ) is { } plate )
		{
			foreach ( var collider in plate.Components.GetAll<Collider>() ) collider.Static = false;
			plate.SetParent( body, true );
			microwave.Plate = plate;
		}
	}

	/// <summary>The placed microwave a bought one copies its parts from (the Blueprint's component data only exists in map data).</summary>
	static VotvMicrowave MicrowaveTemplate( GameObject except )
		=> except.Scene.GetAllComponents<VotvMicrowave>().FirstOrDefault( m => !m.Bought && m.Door.IsValid() && m.GameObject != except );

	/// <summary>
	/// <see cref="BuildMicrowave"/> for a bought copy (before it is network-spawned): the same mass, use box, light and plate, copied
	/// from a placed microwave. Its door hangs on the host once the body is spawned (<see cref="HangBoughtDoor"/>). Without a placed
	/// microwave in the scene (another map) the copy stays a plain prop.
	/// shortcut: parts come from the first placed microwave, so a map with none gives a dead bought one; read the class's CDO if that matters.
	/// </summary>
	static void BuildBoughtMicrowave( GameObject body )
	{
		if ( MicrowaveTemplate( body ) is not { } source ) return;
		var rigidbody = body.GetComponent<Rigidbody>();
		var moves = rigidbody is not null;
		if ( moves ) rigidbody.MassOverride = 15;
		var microwave = body.AddComponent<VotvMicrowave>();
		(microwave.Bought, microwave.Box, microwave.BoxExtents) = (true, source.Box, source.BoxExtents);
		if ( source.GameObject.Components.Get<VotvActivationPoint>( FindMode.EverythingInDescendants ) is { } point
			&& point.GetComponent<BoxCollider>() is { } size )
		{
			var use = new GameObject( body, true, point.GameObject.Name ) { LocalTransform = point.GameObject.LocalTransform };
			ActivationPoint( use, point.PointName, point.Label, size.Scale, size.Center, moves );
		}
		if ( source.Light.IsValid() )
		{
			var l = source.Light;
			var go = new GameObject( body, false, l.GameObject.Name ) { LocalTransform = l.GameObject.LocalTransform };
			var light = go.AddComponent<PointLight>();
			(light.LightColor, light.Radius, light.Attenuation, light.Shadows) = (l.LightColor, l.Radius, l.Attenuation, false);
			microwave.Light = light;
		}
		if ( source.Plate.IsValid() && source.Plate.GetComponent<ModelRenderer>()?.Model is { IsError: false } model )
		{
			var plate = new GameObject( body, true, source.Plate.Name ) { LocalTransform = source.Plate.LocalTransform };
			plate.AddComponent<ModelRenderer>().Model = model;
			if ( source.Plate.GetComponent<ModelCollider>() is { } hull ) plate.AddComponent<ModelCollider>().Model = hull.Model;
			foreach ( var collider in plate.Components.GetAll<Collider>() ) collider.Static = false;
			microwave.Plate = plate;
		}
	}

	/// <summary>
	/// Host: the door of a bought microwave, hung as <see cref="SwingerDoor"/> hangs a placed one (same model, pivot, swing, sounds
	/// and latch, from the placed microwave), then network-spawned. After the body's own spawn, so the joint's frame exists on clients.
	/// </summary>
	internal static VotvHingeDoor HangBoughtDoor( GameObject body )
	{
		if ( MicrowaveTemplate( body ) is not { } source || source.Door is not { } from
			|| from.GetComponent<ModelRenderer>()?.Model is not { IsError: false } model || from.GetComponent<HingeJoint>() is not { } joint ) return null;
		var door = new GameObject( true, from.GameObject.Name ) { WorldTransform = body.WorldTransform.ToWorld( from.ClosedLocal ) };
		door.AddComponent<ModelRenderer>().Model = model;
		var pivot = door.WorldTransform.WithScale( 1 ).PointToWorld( joint.LocalFrame1.Position );
		var hinge = HingeDoor( body.Parent ?? body.Scene, door, body, pivot, from.OpenAngle, from.Title, from.OpenSound, from.CloseSound, from.Lockable );
		if ( hinge is not null && Networking.IsActive ) door.NetworkSpawn();
		return hinge;
	}

	/// <summary>sink_C / toilet_C: the "Cube" mesh is the use target; its AudioComponent (Audio / yoilet) is the sound.</summary>
	static void BuildFixture( string name, bool toilet, Func<string, string, WorldData.MachinePart> named, Func<string, string, GameObject> part )
	{
		if ( part( name, "Cube" ) is not { } go ) return;
		if ( go.GetComponent<Collider>() is null && go.GetComponent<ModelRenderer>()?.Model is { IsError: false } model )
		{
			var box = go.AddComponent<BoxCollider>();
			(box.Center, box.Scale, box.Static) = (model.Bounds.Center, model.Bounds.Size, true);
		}
		if ( go.NetworkMode != NetworkMode.Object ) Networked( go );
		var fixture = go.AddComponent<VotvFixture>();
		fixture.Toilet = toilet;
		if ( named( toilet ? "yoilet" : "Audio", null ) is { Sound: not null } audio )
			(fixture.Sound, fixture.SoundPosition, fixture.Volume, fixture.Pitch) = (audio.Sound, ToTransform( audio.Transform ).Position, audio.Volume, audio.Pitch);
	}

	/// <summary>
	/// drone_C (drone_2, parked far off the map): its body and rotors move onto a <see cref="VotvDrone"/> that flies
	/// droneSpline_C's spline_2 (sampled Hermite, as SplineComponent evaluates it) down to droneSellLocation_C's loc.
	/// The hidden box / dbox components become the carried order and sale boxes.
	/// </summary>
	void BuildDrone( GameObject root, string name, Func<string, string, WorldData.MachinePart> named, Func<string, string, GameObject> part, WorldData world )
	{
		var spline = world.DroneSpline;
		var loc = world.MachineParts.FirstOrDefault( p => p.RootClass == "droneSellLocation_C" && p.Component == "loc" );
		var pad = world.MachineParts.FirstOrDefault( p => p.RootClass == "droneSellLocation_C" && p.Component == "DefaultSceneRoot" );
		if ( spline.Count < 2 || loc is null || named( "forward", null ) is not { } origin ) return;
		static Vector3 V( float x, float y, float z ) => new Vector3( x, -y, z ) * UnrealSpace.Scale;
		var path = new List<Vector3>();
		for ( var i = 0; i < spline.Count - 1; i++ )
		{
			var (a, b) = (spline[i], spline[i + 1]);
			for ( var k = 0; k < 16; k++ )
			{
				float t = k / 16f, t2 = t * t, t3 = t2 * t, h00 = 2 * t3 - 3 * t2 + 1, h10 = t3 - 2 * t2 + t, h01 = -2 * t3 + 3 * t2, h11 = t3 - t2;
				float C( int n ) => h00 * a.Position[n] + h10 * a.Leave[n] + h01 * b.Position[n] + h11 * b.Arrive[n];
				path.Add( V( C( 0 ), C( 1 ), C( 2 ) ) );
			}
		}
		path.Add( V( spline[^1].Position[0], spline[^1].Position[1], spline[^1].Position[2] ) );
		path.Add( ToTransform( loc.Transform ).Position );

		var go = MachineObject( root, name, origin.Transform );
		go.WorldRotation = Rotation.Identity;
		var drone = go.AddComponent<VotvDrone>( false );
		(drone.Path, drone.Pad) = (path, ToTransform( (pad ?? loc).Transform ).Position);
		if ( part( name, "droneBody" ) is { } body )
		{
			body.SetParent( go, true );
			foreach ( var collider in body.Components.GetAll<Collider>() ) collider.Static = false; // keyframed with the drone
		}
		var blades = world.SkeletalMeshes.FindIndex( m => m.Owner == name && m.Component == "newdroneBlades_spinning" );
		if ( blades >= 0 && Model.Load( $"{Path}/skel/{blades}.vmdl" ) is { IsError: false } rotor )
			new GameObject( go, true, "Rotors" ) { WorldTransform = ToTransform( world.SkeletalMeshes[blades].Transforms[0] ) }.AddComponent<ModelRenderer>().Model = rotor;
		var grab = named( "grab", null ) is { } g ? go.WorldTransform.PointToLocal( ToTransform( g.Transform ).Position ) : drone.Grab;
		drone.Grab = grab;
		GameObject Carried( string label, string mesh, float lift )
		{
			if ( Host.MountUrl( mesh, ".vmdl" ) is not { } url || Model.Load( url ) is not { IsError: false } model ) return null;
			var box = new GameObject( go, false, label ) { LocalPosition = grab + Vector3.Up * lift * UnrealSpace.Scale };
			box.AddComponent<ModelRenderer>().Model = model;
			return box;
		}
		drone.OrderVisual = Carried( "Order box", "/Game/meshes/supplyCrateBarrelCrate/deliveryBox2", 0 );
		drone.SaleVisual = Carried( "Sale box", "/Game/meshes/drivebox2/drivebox2_full", 25 );
		if ( named( "PointLight", null )?.Light is { } glow ) MachineLight( go, glow ).Light.GameObject.Enabled = true;
		if ( named( "light_alarm", null )?.Light is { } alarm ) drone.AlarmLight = MachineLight( go, alarm ).Light.GameObject;
		foreach ( var (component, set) in new (string, Action<string>)[] { ("blades", s => drone.BladesSound = s), ("blades_distant", s => drone.DistantSound = s), ("audio_alarm", s => drone.AlarmSound = s) } )
			if ( named( component, null )?.Sound is { } sound ) set( sound );
		drone.Enabled = true;
	}

	/// <summary>droneConsole_C: the door rides doorAx; button_door rides the door, the call and timer buttons the body.</summary>
	static void BuildDroneConsole( GameObject root, string name, Func<string, string, WorldData.MachinePart> named, Func<string, string, GameObject> part )
	{
		if ( part( name, "StaticMesh" ) is not { } body ) return;
		var go = new GameObject( root, true, name ) { WorldTransform = body.WorldTransform.WithScale( 1 ) };
		Networked( go );
		var console = go.AddComponent<VotvDroneConsole>( false );
		var door = part( name, "door" );
		(console.Door, console.Hinge) = (door, named( "doorAx", null ) is { } ax ? ToTransform( ax.Transform ).Position : door?.WorldPosition ?? go.WorldPosition);
		foreach ( var (component, set) in new (string, Action<string>)[] { ("audio_accept", s => console.AcceptSound = s), ("audio_deny", s => console.DenySound = s),
			("audio_change", s => console.ChangeSound = s), ("audio_door", s => console.DoorSound = s) } )
			if ( named( component, null )?.Sound is { } sound ) set( sound );
		GameObject Button( string component, GameObject parent, bool moves )
		{
			if ( named( component, null ) is not { Extent: not null } box ) return null;
			var point = ActivationPoint( parent, box, "Drone console", moves );
			point.Target = go;
			return point.GameObject;
		}
		Button( "button_door", door ?? go, door is not null );
		console.CallButton = Button( "button_call", go, false );
		console.TimerButton = Button( "button_changeLeave", go, false );
		console.Enabled = true;
	}

	/// <summary>indoorAmbienceVolume_C boxes as <see cref="VotvAmbienceZone"/>s (bounds only, no collider).</summary>
	static void BuildAmbience( WorldData world )
	{
		if ( world.AmbienceZones.Count == 0 ) return;
		var root = new GameObject( true, "Ambience zones" );
		foreach ( var z in world.AmbienceZones )
		{
			if ( Parked( z.Box ) ) continue;
			var t = ToTransform( z.Box );
			var go = new GameObject( root, true, $"Ambience {z.Room} {z.Name}" ) { WorldPosition = t.Position, WorldRotation = t.Rotation };
			var zone = go.AddComponent<VotvAmbienceZone>();
			zone.Room = z.Room;
			zone.Extents = new Vector3( z.Extent[0] * MathF.Abs( t.Scale.x ), z.Extent[1] * MathF.Abs( t.Scale.y ), z.Extent[2] * MathF.Abs( t.Scale.z ) ) * UnrealSpace.Scale;
			zone.Sound = z.Sound;
			zone.Volume = z.Volume;
			zone.Pitch = z.Pitch;
			zone.Priority = z.Priority;
			zone.VolumePriority = z.VolumePriority;
		}
	}

	/// <summary>Determinant sign of an Unreal transform's axes: negative when it mirrors.</summary>
	static float Det( UMatrix m ) => m.M00 * (m.M11 * m.M22 - m.M12 * m.M21) - m.M01 * (m.M10 * m.M22 - m.M12 * m.M20) + m.M02 * (m.M10 * m.M21 - m.M11 * m.M20);

	/// <summary>Meshes placed with a mirroring transform; "{map}/mirror/{i}.vmdl" is a mirrored copy of entry i.</summary>
	internal static List<string> MirroredMeshes( WorldData world ) =>
		world.Meshes.Where( p => p.Transforms.Any( t => Det( t ) < 0 ) ).Select( p => p.Mesh ).Distinct( StringComparer.OrdinalIgnoreCase ).ToList();

	/// <summary>Keypad and light switch parts by actor (object, component name, model), for <see cref="BuildInteractives"/>.</summary>
	readonly Dictionary<string, List<(GameObject Go, string Component, Model Model)>> _parts = new( StringComparer.OrdinalIgnoreCase );
	readonly List<VotvDoor> _doors = new();

	/// <summary>One networked <see cref="VotvDoor"/> per door_C actor; its leaves are parented to it as meshes are built.</summary>
	Dictionary<string, VotvDoor> BuildDoors( WorldData world, GameObject root, Vector3 offset )
	{
		var doors = new Dictionary<string, VotvDoor>( StringComparer.OrdinalIgnoreCase );
		foreach ( var d in world.Doors )
		{
			if ( MathF.Abs( d.Transform.TX ) > MaxCoordinate || MathF.Abs( d.Transform.TY ) > MaxCoordinate || MathF.Abs( d.Transform.TZ ) > MaxCoordinate ) continue;
			var t = ToTransform( d.Transform );
			var go = new GameObject( root, true, d.Name );
			go.WorldPosition = t.Position + offset;
			go.WorldRotation = t.Rotation;
			go.NetworkMode = NetworkMode.Object;
			go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
			var door = go.AddComponent<VotvDoor>();
			// Alpha Root Base's front entrance door starts locked (keypad code 1111) as in a new VotV save.
			var unlocked = d.Active && !string.Equals( d.Key, "basedoor_entrance", StringComparison.OrdinalIgnoreCase );
			(door.Key, door.Unlocked, door.Autoclose, door.Jammed, door.Keycard) = (d.Key, unlocked, d.Autoclose, d.Jammed, d.Keycard);
			door.Slide = go.WorldRotation.Inverse * (new Vector3( d.SlideL[0], -d.SlideL[1], d.SlideL[2] ) * UnrealSpace.Scale);
			var sensor = ToTransform( d.Sensor );
			door.SensorCenter = go.WorldTransform.PointToLocal( sensor.Position + offset );
			// The sensor box's half size along the door's axes (its bounding box there, should it be turned)
			var relative = go.WorldRotation.Inverse * sensor.Rotation;
			var e = new Vector3( d.SensorExtent[0] * MathF.Abs( sensor.Scale.x ), d.SensorExtent[1] * MathF.Abs( sensor.Scale.y ), d.SensorExtent[2] * MathF.Abs( sensor.Scale.z ) ) * UnrealSpace.Scale;
			door.SensorExtents = Abs( relative.Forward ) * e.x + Abs( relative.Left ) * e.y + Abs( relative.Up ) * e.z;
			doors[d.Name] = door;
			_doors.Add( door );
		}
		return doors;
	}

	static Vector3 Abs( Vector3 v ) => new( MathF.Abs( v.x ), MathF.Abs( v.y ), MathF.Abs( v.z ) );

	/// <summary>
	/// Keypads (linked to their door by key), light switches (on their plate, driving the room's light holders) and the
	/// garage shutter with its wall button. Main map only.
	/// </summary>
	void BuildInteractives( WorldData world, Dictionary<string, List<GameObject>> holders )
	{
		var root = new GameObject( true, "Interactives" );

		foreach ( var k in world.Keypads )
		{
			var door = _doors.FirstOrDefault( d => d.Key == k.DoorKey );
			if ( door is null || _kismet.ContainsKey( k.Name ) ) continue; // a translated passwordLock_C is its own VotvBlueprintActor (BuildBlueprints)
			var meshPart = _parts.TryGetValue( k.Name, out var kparts ) ? kparts.FirstOrDefault().Go : null;
			var go = new GameObject( root, true, k.Name );
			go.WorldTransform = meshPart.IsValid() ? meshPart.WorldTransform : ToTransform( k.Transform );
			Networked( go );
			var keypad = go.AddComponent<VotvKeypad>();
			(keypad.Password, keypad.Door) = (k.Password, door);
		}

		var on = Model.Load( Host.MountUrl( "/Game/meshes/lightswitch/lswitch_on", ".vmdl" ) ?? "" );
		var off = Model.Load( Host.MountUrl( "/Game/meshes/lightswitch/lswitch_off", ".vmdl" ) ?? "" );
		Material LampMaterial( string path ) => Host.MountUrl( path, ".vmat" ) is { } url && Material.Load( url ) is { IsError: false } m ? m : null;
		var (lampOn, lampOff) = (LampMaterial( "/Game/meshes/newlights/inst_lightInt_on" ), LampMaterial( "/Game/meshes/newlights/inst_lightInt_off" ));
		foreach ( var c in world.Controls.Where( c => c.Class == "lightswitch_C" ) )
		{
			var lights = c.Targets.SelectMany( t => holders.TryGetValue( t, out var list ) ? list : new() ).ToList();
			var translated = _kismet.ContainsKey( c.Name );
			if ( lights.Count == 0 && !translated ) continue; // switches of rooms whose lights we don't build
			var plate = _parts.TryGetValue( c.Name, out var parts ) ? parts.FirstOrDefault( p => p.Component == "Cube" ).Go : null;
			var go = plate ?? new GameObject( root, true, c.Name ) { WorldPosition = ToTransform( c.Transform ).Position };
			Networked( go );
			if ( go.GetComponent<Collider>() is null )
			{
				var box = go.AddComponent<BoxCollider>();
				var bounds = plate?.GetComponent<ModelRenderer>()?.Model?.Bounds ?? BBox.FromPositionAndSize( Vector3.Zero, 4 );
				(box.Center, box.Scale, box.Static) = (bounds.Center, Vector3.Max( bounds.Size, Vector3.One * 2 ), true);
			}
			if ( translated ) { _owners[c.Name] = go; continue; } // BuildBlueprints puts its VotvBlueprintActor on this pressable plate instead
			var lightSwitch = go.AddComponent<VotvLightSwitch>();
			lightSwitch.Lights = lights;
			lightSwitch.Plate = plate;
			lightSwitch.OnModel = on is { IsError: false } ? on : null;
			lightSwitch.OffModel = off is { IsError: false } ? off : null;
			lightSwitch.Lamps = c.Targets.Select( OwnerObject ).Where( g => g is not null ).Distinct().ToList();
			(lightSwitch.LampOn, lightSwitch.LampOff) = (lampOn, lampOff);
		}

		var garages = new Dictionary<string, VotvGarageDoor>( StringComparer.OrdinalIgnoreCase );
		foreach ( var g in world.Garages )
		{
			var box = ToTransform( g.Box );
			var go = new GameObject( root, true, g.Name );
			go.WorldPosition = box.Position;
			go.WorldRotation = box.Rotation;
			Networked( go );
			var half = new Vector3( g.Extent[0] * MathF.Abs( box.Scale.x ), g.Extent[1] * MathF.Abs( box.Scale.y ), g.Extent[2] * MathF.Abs( box.Scale.z ) ) * UnrealSpace.Scale;
			var index = world.SkeletalMeshes.FindIndex( s => s.Owner == g.Name );
			var model = index < 0 ? null : Model.Load( $"{Path}/skel/{index}.vmdl" );
			var hasModel = model is { IsError: false };
			var shutter = hasModel ? ToTransform( world.SkeletalMeshes[index].Transforms[0] ) : box;
			// Pivot at the shutter's top edge (above the opening, in the lintel), so squashing it toward there rolls it up out of sight
			var top = hasModel ? shutter.PointToWorld( Vector3.Up * model.Bounds.Maxs.z ).z : box.Position.z + half.z;
			var roll = new GameObject( go, true, "Roll" );
			roll.WorldPosition = box.Position.WithZ( MathF.Max( top, box.Position.z + half.z ) );
			roll.WorldRotation = box.Rotation;
			var blocker = new GameObject( roll, true, "Shutter collision" );
			blocker.WorldPosition = box.Position;
			blocker.WorldRotation = box.Rotation;
			var collider = blocker.AddComponent<BoxCollider>();
			collider.Scale = half * 2;
			collider.Static = false;
			if ( hasModel )
			{
				var visual = new GameObject( roll, true, "Shutter" );
				visual.WorldTransform = shutter;
				visual.AddComponent<ModelRenderer>().Model = model;
			}
			var garage = go.AddComponent<VotvGarageDoor>();
			garage.Key = g.Key;
			garage.Roll = roll;
			garages[g.Name] = garage;
		}

		foreach ( var c in world.Controls.Where( c => c.Class == "buttons_C" ) )
		{
			var target = c.Targets.Select( t => garages.GetValueOrDefault( t ) ).FirstOrDefault( t => t is not null );
			if ( target is null ) continue;
			var index = world.SkeletalMeshes.FindIndex( s => s.Owner == c.Name );
			var model = index < 0 ? null : Model.Load( $"{Path}/skel/{index}.vmdl" );
			var hasModel = model is { IsError: false };
			var go = new GameObject( root, true, c.Name );
			go.WorldTransform = index < 0 ? ToTransform( c.Transform ) : ToTransform( world.SkeletalMeshes[index].Transforms[0] );
			var bounds = hasModel ? model.Bounds : BBox.FromPositionAndSize( Vector3.Zero, 8 );
			if ( hasModel ) go.AddComponent<ModelRenderer>().Model = model;
			var box = go.AddComponent<BoxCollider>();
			(box.Center, box.Scale, box.Static) = (bounds.Center, Vector3.Max( bounds.Size, Vector3.One * 2 ), true);
			go.AddComponent<VotvGarageButton>().Target = target;
		}
	}

	/// <summary>Placed actors that run their own Blueprint in the Kismet VM (preflight passed), by actor name.</summary>
	Dictionary<string, BpClass> _kismet = new();

	/// <summary>
	/// A <see cref="VotvBlueprintActor"/> per translated actor, on its main built object (a switch's plate, a lamp's mesh),
	/// its <see cref="VotvDoor"/> object (a door, which becomes a facade), or a new object at the actor for one with nothing
	/// built (a light root, a trigger). Its SCS component variables bind to objects: meshes by "actor|component", light
	/// components to the actor's switched light holder, and from the map's component data (WorldData.Part) shapes (a solid
	/// box when the shape blocks players and binds no overlap; overlap-bound ones are host sensors), audio components, and
	/// on an actor's own object every other scene component as a pivot, with the parts re-hung as Unreal attaches them so
	/// a relative move (door leaf roots) carries its children.
	/// </summary>
	void BuildBlueprints( WorldData world, Dictionary<string, List<GameObject>> holders )
	{
		GameObject root = null;
		static bool Under( GameObject a, GameObject b ) { for ( var x = a; x is not null; x = x.Parent ) if ( x == b ) return true; return false; }
		foreach ( var b in world.Blueprints )
		{
			if ( !_kismet.TryGetValue( b.Name, out var cls ) ) continue;
			var door = _doors.FirstOrDefault( d => d.IsValid() && string.Equals( d.GameObject.Name, b.Name, StringComparison.OrdinalIgnoreCase ) );
			var go = door?.GameObject ?? OwnerObject( b.Name );
			var own = door is not null; // the actor's own object: parts may hang under pivots without moving the object a press or light lives on
			if ( go is null )
			{
				root ??= new GameObject( true, "Blueprints" );
				go = new GameObject( root, true, b.Name ) { WorldTransform = ToTransform( b.Transform ) };
				own = true;
			}
			if ( go.NetworkMode != NetworkMode.Object ) Networked( go );
			var actor = go.AddComponent<VotvBlueprintActor>();
			(actor.ClassPath, actor.ActorName, actor.MapPath, actor.Export) = (b.ClassPath, b.Name, PakPath, b.Export);
			var m = b.Transform;
			actor.ActorMatrix = new() { m.M00, m.M01, m.M02, m.M10, m.M11, m.M12, m.M20, m.M21, m.M22, m.TX, m.TY, m.TZ };
			if ( door is not null ) door.Translated = true;
			foreach ( var p in b.Parts ) // every scene component's placed world matrix: the pose of one that binds no object
			{
				actor.PartVars.Add( p.Var );
				actor.PartWorld.AddRange( new[] { p.World.M00, p.World.M01, p.World.M02, p.World.M10, p.World.M11, p.World.M12, p.World.M20, p.World.M21, p.World.M22, p.World.TX, p.World.TY, p.World.TZ } );
			}
			var parts = b.Parts.GroupBy( p => p.Var, StringComparer.OrdinalIgnoreCase ).ToDictionary( g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase );
			var sensors = cls.Chain().SelectMany( c => c.Bindings ).Select( x => x.Component ).ToHashSet( StringComparer.OrdinalIgnoreCase );
			var light = holders.GetValueOrDefault( b.Name )?.FirstOrDefault();
			var objects = new Dictionary<string, GameObject>( StringComparer.OrdinalIgnoreCase );
			foreach ( var (v, type) in cls.Chain().SelectMany( c => c.Components ) )
			{
				// shortcut: world.Lights has no component name, so every light variable binds the actor's first holder; record names in ReadLight when an actor has two
				if ( v is null || objects.ContainsKey( v ) ) continue;
				var part = parts.GetValueOrDefault( v );
				if ( type?.EndsWith( "LightComponent" ) == true && light is not null )
				{
					actor.Bind( v, light, world.Lights.First( l => string.Equals( l.Owner, b.Name, StringComparison.OrdinalIgnoreCase ) ).Authored, part );
					continue;
				}
				var obj = _components.GetValueOrDefault( $"{b.Name}|{v}" );
				if ( obj is null && part is not null && (part.Extent is not null || part.Sound is not null || own) )
				{
					obj = new GameObject( go, true, v ) { WorldTransform = ToTransform( part.World ) };
					// on the actor's own object only: a part-hosted actor (a switch plate, a lamp) keeps the colliders it was built with
					if ( own && part.Extent is { } e && part.Blocks && !sensors.Contains( v ) )
					{
						// shortcut: spheres and capsules block as their bounding box; no translated blocking shape is round on untitled_1
						var box = obj.AddComponent<BoxCollider>();
						(box.Scale, box.Static) = (new Vector3( e[0], e[1], e[2] ) * 2 * UnrealSpace.Scale, true);
						if ( door is not null ) obj.AddComponent<VotvDoorLeaf>(); // a shut door's blocking box is what a press hits
					}
				}
				if ( obj is null ) continue;
				objects[v] = obj;
				actor.Bind( v, obj, 0, part );
			}
			if ( own )
				foreach ( var (v, obj) in objects )
					if ( obj != go && parts.GetValueOrDefault( v )?.Parent is { } parent && objects.GetValueOrDefault( parent ) is { } pivot && pivot != obj && !Under( pivot, obj ) )
						obj.SetParent( pivot, true );
			actor.RecordRest();
		}
	}

	static void Networked( GameObject go )
	{
		go.NetworkMode = NetworkMode.Object;
		go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
	}

	/// <summary>World bounds of an actor's captured parts (see <see cref="_parts"/>), or null.</summary>
	BBox? PartBounds( string owner )
	{
		if ( !_parts.TryGetValue( owner, out var parts ) || parts.Count == 0 ) return null;
		var boxes = parts.Select( p => (p.Model?.Bounds ?? BBox.FromPositionAndSize( Vector3.Zero, 4 )).Transform( p.Go.WorldTransform ) ).ToList();
		return BBox.FromPoints( boxes.SelectMany( b => new[] { b.Mins, b.Maxs } ) );
	}

	/// <summary>
	/// <see cref="VotvPropMeta"/> for a placed prop actor (loose props and anything with a gameplay kind), and a
	/// <see cref="VotvPropUse"/> so papers read and containers open on use. Flat papers lift off the floor they lie on.
	/// </summary>
	void Describe( GameObject go, WorldData.Prop prop, WorldData.Placement placement, Model model, bool loose )
	{
		VotvPropCatalog.AddBreakable( go, prop.PropId );
		// Nailed planks, screwed vents and the basement secret wall come off with tools (pinned ones only).
		if ( !loose ) VotvBreakable.Pinned( go, prop.Class, prop.PropId );
		var kind = KindOf( prop );
		// prop_C.init leaves a @frozen or wall-stuck prop without physics until the player takes it (playerGrabbed_pre wakes
		// it): no body here, but grab (VotvInventory.MakeDynamic), hand and stash work as on a loose one (ActorRules.PropRules).
		var takeable = loose || (prop.Frozen && !prop.Static);
		if ( kind == VotvItemKind.Generic && !takeable && !VotvMannequin.IsStandingProp( prop.Class ) ) return;
		var meta = go.AddComponent<VotvPropMeta>();
		meta.ActorName = prop.Name;
		meta.ActorClass = prop.Class;
		meta.PropId = prop.PropId;
		meta.ContainerLocked = prop.Locked;
		meta.DisplayName = DisplayName( prop.Class );
		meta.Kind = kind;
		meta.ModelPath = Host.MountUrl( placement.Mesh, ".vmdl" );
		// Whether it may be taken at all. init swaps propData for the list_props row, so a row's own flags decide hand and stash
		// (VotvInventory.CanHold / CanCollect); the placed propData.canCollect only counts for a prop without a row.
		meta.CanCollect = takeable && (prop.CanCollect || VotvPropCatalog.Catalog?.Props.ContainsKey( prop.PropId ?? "" ) == true);
		var size = model.Bounds.Size / UnrealSpace.Scale;
		meta.Weight = placement.MassKg > 0 ? MathF.Min( placement.MassKg, VotvModel.MaxPropMass )
			: MathF.Min( VotvModel.MaxPropMass, MathF.Max( 0.1f, MathF.Pow( size.x * size.y * size.z * 0.75f * 0.001f, 0.75f ) ) );
		if ( kind == VotvItemKind.Paper )
		{
			var text = prop.Text ?? "";
			var first = text.Split( '\n' ).Select( l => l.Trim() ).FirstOrDefault( l => l.Length > 0 ) ?? "";
			meta.NoteTitle = first.Length is > 0 and <= 40 ? first : meta.DisplayName;
			meta.NoteText = text;
			// VotV's paper sheet (paperShit) is a zero-thickness quad; lift it off whatever it lies on so it can't z-fight
			if ( prop.Class.Contains( "paper", StringComparison.OrdinalIgnoreCase ) ) go.WorldPosition += Vector3.Up * 0.15f;
		}
		if ( kind == VotvItemKind.Container ) meta.ContainerItems = prop.Items.ToList();
		if ( kind == VotvItemKind.Module ) meta.ModuleId = VotvModuleSlot.ModuleOfClass( prop.Class );
		if ( kind is VotvItemKind.Paper or VotvItemKind.Container ) go.AddComponent<VotvPropUse>();
		// Floppy data and CCTV heads carry synced state, so even a pinned one must be a network object.
		if ( kind is VotvItemKind.Floppy or VotvItemKind.SecurityCamera && go.NetworkMode != NetworkMode.Object ) Networked( go );
		VotvPropCatalog.AttachKind( go, kind, prop.PropId ?? prop.Name, prop.Class );
	}

	/// <summary>The VotV player layer's item kind of a prop class.</summary>
	internal static VotvItemKind KindOf( WorldData.Prop prop )
	{
		var c = prop.Class.ToLowerInvariant();
		bool Has( params string[] s ) => s.Any( c.Contains );
		var id = (prop.PropId ?? prop.Name ?? "").ToLowerInvariant();
		// Empty wrappers, seeds and the party toy sit in list_props' food tab but aren't edible (docs/audit-food-trash-gaps.md §1.4).
		if ( NotFood( id ) ) return VotvItemKind.Generic;
		if ( !id.EndsWith( "_e" ) && !Has( "cabinet", "holder", "wall" ) && (Has( "prop_medkit" ) || id.StartsWith( "medkit" ) || id.StartsWith( "bandage" ) || id.StartsWith( "pills" )) )
			return VotvItemKind.Medkit;
		// Any list_food row spawns as prop_food_C in VotV (Prop To Object), so it's edible wherever it comes from.
		if ( VotvPropCatalog.IsFoodRow( id ) ) return VotvItemKind.Food;
		// list_props fuse / fuse_0, floppy_0..6 (floppy_4 is the ZIP disc), reel_0 / reel_1 log tapes and the cam_h_* / cam_s CCTV cameras.
		if ( id is "fuse" or "fuse_0" || Has( "prop_fuse" ) ) return VotvItemKind.Fuse;
		if ( id.StartsWith( "floppy_" ) || Has( "prop_floppydisc" ) ) return VotvItemKind.Floppy;
		if ( id is "reel_0" or "reel_1" || Has( "prop_reel_", "logtape", "tape_reel" ) ) return VotvItemKind.LogTape;
		if ( id.StartsWith( "cam_h_" ) || id == "cam_s" || Has( "prop_camera" ) ) return VotvItemKind.SecurityCamera;
		if ( prop.Text is not null || Has( "notebook", "paper", "clipbook", "cookingbook", "blueprint" ) ) return VotvItemKind.Paper;
		// prop_garbageBin_*_C derive prop_container_C (storage); prop_garbageContainer_C and prop_openContainer_* derive
		// prop_openContainer_C, which only holds what physically lies in its Box (no propInventory).
		// Not prop_safe_C: it holds nothing, opened() spawns @objects (VotvSafe).
		if ( prop.Loot is not null || (Has( "container", "briefcase", "toolbox", "suitcase" ) || c.StartsWith( "prop_garbagebin_" ))
			&& !Has( "prop_opencontainer", "prop_garbagecontainer" ) ) return VotvItemKind.Container;
		if ( Has( "shovel" ) ) return VotvItemKind.Shovel;
		if ( Has( "hook" ) ) return VotvItemKind.Hook;
		if ( Has( "rope", "string" ) ) return VotvItemKind.String;
		if ( Has( "flashlight", "minelight", "glowstick", "lighter" ) ) return VotvItemKind.Flashlight;
		if ( Has( "prop_drive", "floppy", "disc" ) ) return VotvItemKind.Drive;
		// Tools the world controls ask for: wrench / power tool (back panels), crowbar (jammed doors), hammer, desk modules.
		if ( Has( "keycard" ) ) return VotvItemKind.Keycard;
		if ( Has( "physmodule" ) ) return VotvItemKind.Module;
		if ( Has( "wrench", "tool_w", "powertool" ) ) return VotvItemKind.Wrench;
		if ( Has( "crowbar" ) || prop.Name?.Contains( "crowbar", StringComparison.OrdinalIgnoreCase ) == true ) return VotvItemKind.Crowbar;
		if ( Has( "hammer" ) ) return VotvItemKind.Hammer;
		// Not "donut": prop_donut_C is the backrooms exit, not food.
		if ( Has( "food", "mre", "burger", "snack", "canned", "pizza", "banana", "choco", "shrimp", "coffee", "honey", "mushroom", "pumpkin" ) ) return VotvItemKind.Food;
		if ( Has( "screwdriver", "axe", "saw", "pipe", "broom", "plunger", "crowbar", "detec", "wrench", "hammer", "knife", "rifle", "fireext", "weld", "bucket", "watercan", "sponge" ) ) return VotvItemKind.Tool;
		return VotvItemKind.Generic;
	}

	/// <summary>list_props ids in the food tab that are trash or not eaten: empty bags, seeds, the party demon.</summary>
	internal static bool NotFood( string id ) =>
		id.StartsWith( "e_candy_", StringComparison.OrdinalIgnoreCase ) || id.StartsWith( "e_chips_", StringComparison.OrdinalIgnoreCase )
		|| id.EndsWith( "_seed", StringComparison.OrdinalIgnoreCase ) || id.Equals( "partydemon", StringComparison.OrdinalIgnoreCase );

	/// <summary>"prop_container_oldCrate_S_C" to "Container old crate s".</summary>
	static string DisplayName( string cls )
	{
		var name = cls.StartsWith( "prop_", StringComparison.OrdinalIgnoreCase ) ? cls[5..] : cls;
		if ( name.EndsWith( "_C" ) ) name = name[..^2];
		var words = System.Text.RegularExpressions.Regex.Replace( name.Replace( '_', ' ' ), "(?<=[a-z])(?=[A-Z])", " " ).ToLowerInvariant().Trim();
		return words.Length == 0 ? cls : char.ToUpperInvariant( words[0] ) + words[1..];
	}

	/// <summary>The VotvComputer station a placement's mesh is, or null.</summary>
	internal static string Station( WorldData.Placement placement ) => ActorRules.Station( placement.Mesh, placement.Owner );

	/// <summary>Every overridden slot uses VotV's "invisible" material: a collision-only helper.</summary>
	static bool Invisible( WorldData.Placement p ) => p.Materials is { Count: > 0 } mats && mats.All( m => m?.Contains( "/invisible", StringComparison.OrdinalIgnoreCase ) == true );

	/// <summary>
	/// One GameObject per static cell: a <see cref="VotvInstances"/> per mesh and one static collider with the cell's
	/// merged collision. Tiny plants cast no shadows and are drawn near the camera only; trees and buildings go far.
	/// </summary>
	void BuildCells( Dictionary<(int X, int Y), List<(WorldData.Placement Placement, UMatrix Transform)>> cells, Func<string, Model> load )
	{
		var root = new GameObject( true, "Static cells" );
		foreach ( var ((x, y), items) in cells )
		{
			var cell = new GameObject( root, true, $"Cell {x},{y}" );
			foreach ( var group in items.Where( i => i.Placement.Visible ).GroupBy( i => (Mesh: i.Placement.Mesh.ToLowerInvariant(),
				Shadow: i.Placement.CastShadow && !LampClasses.Contains( i.Placement.OwnerClass ?? "" )
					&& !i.Placement.Mesh.Contains( "/newlights/", StringComparison.OrdinalIgnoreCase )
					&& !i.Placement.Mesh.Contains( "/ceilLamp/", StringComparison.OrdinalIgnoreCase )) ) )
			{
				var model = load( group.First().Placement.Mesh );
				if ( model is null || model.IsError ) continue;
				var transforms = group.Select( i => ToTransform( i.Transform ) ).ToList();
				var scale = transforms.Average( t => MathF.Abs( t.Scale.x ) );
				var size = MathF.Max( model.Bounds.Size.x, MathF.Max( model.Bounds.Size.y, model.Bounds.Size.z ) ) * scale;
				var set = cell.AddComponent<VotvInstances>();
				set.Model = model;
				set.Instances = transforms;
				// inches: under ~1.5 m (flowers, grass, small rocks), under ~4 m (bushes), larger (trees, fences), huge (cliffs)
				(set.CastShadows, set.DrawDistance) = size switch
				{
					< 60 => (false, 3000f),
					< 160 => (false, 8000f),
					< 2000 => (true, 30000f),
					_ => (true, 0f),
				};
				if ( !group.Key.Shadow ) set.CastShadows = false;
			}
			// VotvCellModel returns null unless a colliding placement's model has physics; loading those logs a 'File not found' per cell
			if ( !items.Any( i => i.Placement.Collision && load( i.Placement.Mesh ) is { IsError: false, Physics: not null } ) ) continue;
			var collision = Model.Load( $"{Path}/cells/{x}_{y}.vmdl" );
			if ( collision is null || collision.IsError || collision.Physics is null ) continue;
			var collider = cell.AddComponent<ModelCollider>();
			collider.Model = collision;
			collider.Static = true;
		}
	}

	/// <summary>
	/// Loose-prop candidates that start inside another body's convex collision: VotV packs props into cubicles, shelves,
	/// desks and couches whose hulls enclose them, and when touched the physics engine shoots them apart. Such a prop and
	/// its enclosing (simulated) host stay static, as they effectively are in VotV until the player moves them.
	/// </summary>
	static HashSet<WorldData.Placement> PinnedProps( WorldData world, HashSet<WorldData.Placement> merged, Dictionary<string, GameObject> vehicles, Func<string, Model> load )
	{
		const float Grid = 256; // inches
		var pinned = new HashSet<WorldData.Placement>();
		var guests = new List<(WorldData.Placement P, BBox Box)>();
		var hulls = new Dictionary<(int, int, int), List<(WorldData.Placement P, BBox Box)>>();
		static (int, int, int) Key( Vector3 v ) => ((int)MathF.Floor( v.x / Grid ), (int)MathF.Floor( v.y / Grid ), (int)MathF.Floor( v.z / Grid ));
		foreach ( var p in world.Meshes )
		{
			if ( merged.Contains( p ) || !p.Collision || p.Transforms.Count != 1 || vehicles.ContainsKey( p.Root ?? p.Owner ?? "" ) ) continue;
			var model = load( p.Mesh );
			if ( model is null || model.IsError || model.Physics is null ) continue;
			var t = ToTransform( p.Transforms[0] );
			if ( (Station( p ) is null or "Drive") && IsLooseProp( p, model, t ) ) guests.Add( (p, model.Bounds.Transform( t )) );
			foreach ( var part in model.Physics.Parts )
				foreach ( var hull in part.Hulls )
				{
					var box = hull.Bounds.Transform( t.ToWorld( part.Transform ) );
					var (x0, y0, z0) = Key( box.Mins );
					var (x1, y1, z1) = Key( box.Maxs );
					// shortcut: hulls spanning more than 8 grid cells per axis (rooms, terrain pieces) can't enclose a loose prop meaningfully
					if ( x1 - x0 > 8 || y1 - y0 > 8 || z1 - z0 > 8 ) continue;
					for ( var gx = x0; gx <= x1; gx++ )
						for ( var gy = y0; gy <= y1; gy++ )
							for ( var gz = z0; gz <= z1; gz++ )
							{
								if ( !hulls.TryGetValue( (gx, gy, gz), out var list ) ) hulls[(gx, gy, gz)] = list = new();
								list.Add( (p, box) );
							}
				}
		}
		foreach ( var (guest, box) in guests )
		{
			var volume = box.Volume;
			if ( volume <= 0 || !hulls.TryGetValue( Key( box.Center ), out var near ) ) continue;
			foreach ( var (host, hull) in near )
			{
				if ( host == guest ) continue;
				var lo = Vector3.Max( box.Mins, hull.Mins );
				var hi = Vector3.Min( box.Maxs, hull.Maxs );
				if ( MathF.Max( 0, hi.x - lo.x ) * MathF.Max( 0, hi.y - lo.y ) * MathF.Max( 0, hi.z - lo.z ) < 0.5f * volume ) continue;
				pinned.Add( guest );
				if ( host.SimulatePhysics ) pinned.Add( host );
			}
		}
		return pinned;
	}

	/// <summary>
	/// Whether a placement stood on or in a prop that breaks at BeginPlay (<see cref="WorldData.Broken"/>): it starts awake
	/// and falls, as in VotV (prop_cubicle6_11's desk, chair, wastebasket and PC parts, 2.7 m above the floor).
	/// </summary>
	static bool FallsAfterBreak( WorldData world, UMatrix t ) => world.Broken.Any( b =>
		(b.Transform.TX - t.TX) * (b.Transform.TX - t.TX) + (b.Transform.TY - t.TY) * (b.Transform.TY - t.TY) < 160 * 160 && t.TZ > b.Transform.TZ - 10 );

	/// <summary>Largest loose prop, cm: garbage containers, hanging carcasses and scaled tunnel rocks stay put.</summary>
	const float MaxLoosePropSize = 300;

	/// <summary>
	/// A placement VotV simulates (bSimulatePhysics) that can be an s&box rigidbody: not hinged (doors, lids and curtains
	/// hang on constraints we don't build), not huge, and with convex collision only (dynamic bodies can't use meshes).
	/// </summary>
	static bool IsLooseProp( WorldData.Placement placement, Model model, Transform transform )
	{
		if ( !placement.SimulatePhysics || placement.Transforms.Count != 1 ) return false;
		var owner = placement.Owner ?? "";
		// The cargo lift platform rides its shaft (VotvCargoLift): never a loose prop
		if ( owner.Contains( "door", StringComparison.OrdinalIgnoreCase ) || owner.Contains( "swinger", StringComparison.OrdinalIgnoreCase ) || owner.Contains( "prop_cargolift", StringComparison.OrdinalIgnoreCase )
			|| owner.Contains( "hanging", StringComparison.OrdinalIgnoreCase )
			|| owner.Contains( "inventoryContainer_atv", StringComparison.OrdinalIgnoreCase ) ) return false;
		var size = model.Bounds.Size * new Vector3( MathF.Abs( transform.Scale.x ), MathF.Abs( transform.Scale.y ), MathF.Abs( transform.Scale.z ) );
		if ( MathF.Max( size.x, MathF.Max( size.y, size.z ) ) > MaxLoosePropSize * UnrealSpace.Scale ) return false;
		return model.Physics.Parts.All( p => p.Meshes.Count == 0 );
	}

	static void BuildMarkers( WorldData world )
	{
		var root = new GameObject( true, "Markers" );
		foreach ( var (cls, name, t) in world.Actors )
		{
			var go = new GameObject( root, true, name );
			var markerTransform = ToTransform( t );
			go.WorldTransform = cls == "wMannequinSpawn_C" ? markerTransform : markerTransform.WithScale( 1 );
			go.Tags.Add( cls.ToLowerInvariant() );
			if ( cls == "PlayerStart" ) go.AddComponent<SpawnPoint>();
			// Pass 4A world controls (WorldReader.ReadWorldControl): generator reset buttons, server racks, desk drive ports.
			if ( cls == "generator_C" && name.StartsWith( "generator" ) && int.TryParse( name["generator".Length..], out var tr ) )
				go.AddComponent<VotvTransformer>().Index = tr - 1;
			if ( cls == "serverBox_C" ) go.AddComponent<VotvServerRack>().Name = name;
			if ( cls == "driveSlot_C" && (name.StartsWith( "driveSlot_comp" ) || name.StartsWith( "driveSlot_play" )) )
				go.AddComponent<VotvDriveSlot>().StationName = name.StartsWith( "driveSlot_comp" ) ? "Processing" : "Playback";
		}

		if ( world.Actors.Any( a => a.Class == "PlayerStart" ) ) return;
		var pawn = world.Actors.FirstOrDefault( a => a.Class == "mainPlayer_C" );
		if ( pawn.Class is not null )
		{
			var t = ToTransform( pawn.Transform );
			var spawn = new GameObject( root, true, $"Spawn ({pawn.Name})" );
			spawn.WorldPosition = t.Position + Vector3.Up * 2f;
			spawn.WorldRotation = Rotation.FromYaw( t.Rotation.Angles().yaw );
			spawn.AddComponent<SpawnPoint>();
			return;
		}
		var transition = world.Actors.FirstOrDefault( a => a.Class == "subAreaTransition_C" );
		var spots = world.Actors.Where( a => a.Class.StartsWith( "cheat_place" ) ).ToList();
		if ( transition.Class is null || spots.Count == 0 ) return;

		var target = ToTransform( transition.Transform ).Position;
		var spot = spots.OrderBy( s => ToTransform( s.Transform ).Position.Distance( target ) ).First();
		var fallback = new GameObject( root, true, "Spawn (cave mouth)" );
		fallback.WorldPosition = ToTransform( spot.Transform ).Position;
		fallback.WorldRotation = Rotation.LookAt( (target - fallback.WorldPosition).WithZ( 0 ) );
		fallback.AddComponent<SpawnPoint>();
	}

	/// <summary>Unreal world matrix to an s&box transform: mirror Y on both sides (SÂ·MÂ·S) and convert cm to inches.</summary>
	public static Transform ToTransform( UMatrix m )
	{
		var x = new Vector3( m.M00, -m.M01, m.M02 );
		var y = new Vector3( -m.M10, m.M11, -m.M12 );
		var z = new Vector3( m.M20, -m.M21, m.M22 );
		var scale = new Vector3( x.Length, y.Length, z.Length );
		if ( Vector3.Dot( Vector3.Cross( x, y ), z ) < 0 ) scale.y = -scale.y;
		var rotation = Rotation.LookAt( x.Normal, z.Normal );
		return new Transform( new Vector3( m.TX, -m.TY, m.TZ ) * UnrealSpace.Scale, rotation, scale );
	}
}

/// <summary>
/// Use on a paper or container prop in Sandbox: reads the note or opens the container through the VotV player UI
/// (<see cref="VotvShared"/>). In VotV mode the player layer handles use itself.
/// </summary>
[Title( "VotV Prop Use" ), Category( "Voices of the Void" ), Icon( "pan_tool" )]
public sealed class VotvPropUse : Component, Component.IPressable
{
	VotvPropMeta Meta => GetComponent<VotvPropMeta>();

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) => Meta switch
	{
		{ Kind: VotvItemKind.Paper } m => new( m.NoteTitle ?? m.DisplayName, "description", "Read" ),
		{ Kind: VotvItemKind.Container, ContainerLocked: true } m => new( m.DisplayName, "lock", "Sealed: break it open" ),
		{ Kind: VotvItemKind.Container } m => new( m.DisplayName, "inventory_2", m.ContainerItems.Count > 0 ? "Open" : "Open (empty)" ),
		_ => null,
	};

	public bool CanPress( Component.IPressable.Event e ) => VotvShared.IsVotvMode?.Invoke() != true;

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } || Meta is not { } meta ) return false;
		if ( meta.Kind == VotvItemKind.Paper && VotvShared.OpenPaper is { } read ) { read( meta.NoteTitle, meta.NoteText ); return true; }
		// Sealed supply crates (prop_container_sbox_C @locked) only open by breaking them (VotvBreakable)
		if ( meta.Kind == VotvItemKind.Container && meta.ContainerLocked ) { VotvShared.ShowToast( "Sealed. Break it open." ); return true; }
		if ( meta.Kind == VotvItemKind.Container && VotvShared.OpenContainer is { } open ) { open( meta ); return true; }
		return false;
	}
}

/// <summary>
/// The s&box side of <see cref="VotvCatalog"/>: resolves list_props ids to mount models
/// (<see cref="VotvShared.ResolvePropId"/>) and builds real pak props (loot, gibs, dug-up items).
/// </summary>
static class VotvPropCatalog
{
	static VotvMount Mount => Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount;

	/// <summary>The pak's tables, or null without the game mounted.</summary>
	public static VotvCatalog Catalog => Mount?.Pak is { } pak ? VotvCatalog.For( pak ) : null;

	// prop_C.shadows chooses the settings by list_props heavy_; use big shadows on and small shadows off.
	internal static bool CastsShadow( string id ) => id is not null && Catalog?.Props.GetValueOrDefault( id ) is { Heavy: true };

	/// <summary>The laptop store (list_store), or null without the game mounted.</summary>
	public static VotvStore Store
	{
		get
		{
			var store = Mount?.Pak is { } pak ? VotvStore.For( pak ) : null;
			if ( store is not null && !storeLogged )
			{
				storeLogged = true;
				if ( store.Hidden > 0 ) Sandbox.Internal.GlobalGameNamespace.Log.Info( $"VotV store: {store.Hidden} unported rows hidden (docs/store-parity.md)" );
			}
			return store;
		}
	}

	static bool storeLogged;

	public static void Register() => VotvShared.ResolvePropId ??= Resolve;

	public static (string ModelUrl, string DisplayName, float Weight, bool CanCollect, VotvItemKind Kind)? Resolve( string id )
	{
		if ( string.IsNullOrEmpty( id ) || Catalog?.Props.GetValueOrDefault( id ) is not { Mesh: not null } p || Mount.MountUrl( p.Mesh, ".vmdl" ) is not { } url ) return null;
		var name = string.IsNullOrWhiteSpace( p.DisplayName ) ? id : p.DisplayName;
		return (url, name, Weight( p, Model.Load( url ) ), p.CanCollect, KindOf( p ));
	}

	/// <summary>
	/// The kind follows the Blueprint it spawns as (list_food rows, medkits and food-tab trash included); anything else in
	/// list_props category 4, VotV's food tab, is food.
	/// </summary>
	static VotvItemKind KindOf( VotvCatalog.Prop p )
	{
		var kind = VotvMap.KindOf( new WorldData.Prop { Name = p.Id, Class = p.Class ?? p.Id } );
		return kind == VotvItemKind.Generic && p.Category == 4 && !VotvMap.NotFood( p.Id ?? "" ) ? VotvItemKind.Food : kind;
	}

	static HashSet<string> foodRows;

	/// <summary>Whether <paramref name="id"/> is a main/datatables/list_food row (155 of them).</summary>
	public static bool IsFoodRow( string id )
	{
		if ( string.IsNullOrEmpty( id ) ) return false;
		if ( foodRows is null )
		{
			if ( Mount?.Pak is not { } pak ) return false;
			foodRows = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
			try { foreach ( var (name, _) in WorldReader.DataTableRows( new UnrealPackage( pak, "VotV/Content/main/datatables/list_food" ) ) ) foodRows.Add( name ); }
			catch ( Exception ex ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"VotV list_food: {ex.Message}" ); }
		}
		return foodRows.Contains( id );
	}

	/// <summary>The map builder's size-based mass estimate (kg), times the row's massMultiply.</summary>
	static float Weight( VotvCatalog.Prop p, Model model )
	{
		var size = model is { IsError: false } ? model.Bounds.Size / UnrealSpace.Scale : new Vector3( 10 );
		var kg = MathF.Max( 0.1f, MathF.Pow( size.x * size.y * size.z * 0.75f * 0.001f, 0.75f ) ) * MathF.Max( p.MassMultiply, 0.05f );
		return MathF.Min( kg, VotvModel.MaxPropMass );
	}

	/// <summary>A <see cref="VotvBreakable"/> with its list_breakableProps row, when <paramref name="id"/> has one.</summary>
	public static VotvBreakable AddBreakable( GameObject go, string id )
	{
		if ( id is null || go.GetComponent<VotvBreakable>() is not null || Catalog?.Breakables.GetValueOrDefault( id ) is not { } row ) return null;
		if ( go.NetworkMode != NetworkMode.Object )
		{
			go.NetworkMode = NetworkMode.Object;
			go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
		}
		var breakable = go.AddComponent<VotvBreakable>();
		(breakable.PropId, breakable.Health, breakable.ImpactResistance, breakable.DamageResistance) = (id, MathF.Max( row.Health, 1 ), row.ImpactResistance, row.DamageResistance);
		return breakable;
	}

	/// <summary>
	/// A loose, networked-mode pak prop for a list_props id (not yet network-spawned): model, collision, rigidbody,
	/// <see cref="VotvPropMeta"/> and, if the id breaks, a <see cref="VotvBreakable"/>. Null if the id has no mesh.
	/// </summary>
	public static GameObject Build( string id, Transform at, bool awake )
	{
		if ( Resolve( id ) is not { } info || Model.Load( info.ModelUrl ) is not { IsError: false } model ) return null;
		var go = new GameObject( true, info.DisplayName ) { WorldTransform = at, NetworkMode = NetworkMode.Object };
		go.Network.SetOwnerTransfer( OwnerTransfer.Takeover );
		go.Network.SetOrphanedMode( NetworkOrphaned.Host );
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = model;
		if ( !CastsShadow( id ) ) renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		// Dynamic bodies can't use triangle-mesh collision
		if ( model.Physics is null || model.Physics.Parts.Any( p => p.Meshes.Count > 0 ) )
		{
			var box = go.AddComponent<BoxCollider>();
			(box.Center, box.Scale) = (model.Bounds.Center, Vector3.Max( model.Bounds.Size, Vector3.One ));
		}
		else go.AddComponent<ModelCollider>().Model = model;
		var body = go.AddComponent<Rigidbody>();
		(body.StartAsleep, body.MassOverride) = (!awake, info.Weight);
		var meta = go.AddComponent<VotvPropMeta>();
		var p = Catalog.Props[id];
		(meta.ActorName, meta.ActorClass, meta.DisplayName, meta.Kind, meta.ModelPath, meta.Weight, meta.CanCollect, meta.PropId) =
			(id, p.Class ?? "prop_C", info.DisplayName, info.Kind, info.ModelUrl, info.Weight, true, id); // the row decides hand and stash
		if ( VotvCatalog.ModuleOf( id ) is > 0 and var module ) (meta.Kind, meta.ModuleId) = (VotvItemKind.Module, module);
		AttachKind( go, meta.Kind, id, p.Class );
		AttachDevice( go, id );
		AddBreakable( go, id );
		return go;
	}

	/// <summary>
	/// The one seam for runtime-spawned copies of a list_props row (<see cref="Build"/> and <c>VotvInventory.Spawn</c>, so store
	/// orders, drone drops, admin spawns and loot): the per-class component the map pass gives a placed actor of the same Blueprint
	/// (<see cref="VotvMap.AttachWorldDevice"/>). Call it before the object is network-spawned; it never changes the network mode.
	/// </summary>
	public static void AttachDevice( GameObject go, string id )
	{
		if ( go.IsValid() && id is not null && Catalog?.Props.GetValueOrDefault( id ) is { Class: { } cls } ) VotvMap.AttachWorldDevice( go, cls, spawned: true );
	}

	static readonly string[] FloppyTiers = { "red", "green", "yellow", "data", "zip", "blue", "orange" };

	/// <summary>lib.floppyFromType: floppy_N is type N; else the Blueprint's colour suffix (prop_floppyDisc_R/G/Y/Bl/Wh/B/O_C).</summary>
	static string FloppyTier( string id, string cls )
	{
		id = (id ?? "").ToLowerInvariant();
		if ( id.StartsWith( "floppy_" ) && int.TryParse( id["floppy_".Length..], out var type ) && type >= 0 && type < FloppyTiers.Length ) return FloppyTiers[type];
		var c = (cls ?? "").ToLowerInvariant();
		return c.Contains( "_wh_" ) ? "zip" : c.Contains( "_bl_" ) ? "data" : c.Contains( "_b_" ) ? "blue" : c.Contains( "_o_" ) ? "orange"
			: c.Contains( "_g_" ) ? "green" : c.Contains( "_y_" ) ? "yellow" : "red";
	}

	/// <summary>
	/// The gameplay component a prop kind carries: <see cref="VotvFloppy"/> (tier, full read-writes) or <see cref="VotvSecurityCamera"/>
	/// (tier from cam_h_0..3 / the Blueprint name; the host names it CAM_nnnn). Add it before the object is network-spawned, or
	/// refresh the object after. True when one was added.
	/// </summary>
	public static bool AttachKind( GameObject go, VotvItemKind kind, string id, string cls )
	{
		if ( !go.IsValid() ) return false;
		if ( id == "mann_w" && go.GetComponent<VotvMannequin>( true ) is null )
		{
			go.AddComponent<VotvMannequin>();
			return true;
		}
		if ( kind == VotvItemKind.Floppy && go.GetComponent<VotvFloppy>( true ) is null )
		{
			var disc = go.AddComponent<VotvFloppy>();
			disc.Tier = FloppyTier( id, cls );
			disc.UsesLeft = VotvFloppy.Capacity( disc.Tier );
			return true;
		}
		if ( kind == VotvItemKind.SecurityCamera && go.GetComponent<VotvSecurityCamera>( true ) is null )
		{
			var key = $"{id} {cls}".ToLowerInvariant();
			go.AddComponent<VotvSecurityCamera>().Tier = key.Contains( "ultra" ) || key.Contains( "cam_h_3" ) ? "ultra"
				: key.Contains( "good" ) || key.Contains( "cam_h_2" ) ? "good" : key.Contains( "bad" ) || key.Contains( "cam_h_0" ) ? "bad" : "med";
			return true;
		}
		return false;
	}

	/// <summary>
	/// Host: a real networked pak prop at runtime (loot, gibs, dug-up items), through VotvWorldSync's spawner when it is
	/// registered, else built here.
	/// </summary>
	public static GameObject Spawn( string id, Vector3 position, Rotation rotation, Vector3 velocity )
	{
		if ( VotvShared.SpawnCatalogProp is { } spawn )
		{
			try { if ( spawn( id, position, rotation, velocity ) is { } spawned && spawned.IsValid() ) return spawned; }
			catch ( Exception ex ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"SpawnCatalogProp {id}: {ex.Message}" ); }
		}
		var go = Build( id, new Transform( position, rotation ), awake: true );
		if ( go is null ) return null;
		if ( Networking.IsActive ) go.NetworkSpawn();
		if ( go.GetComponent<Rigidbody>() is { } body ) body.Velocity = velocity;
		return go;
	}
}
