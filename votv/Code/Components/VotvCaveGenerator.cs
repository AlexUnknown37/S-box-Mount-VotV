using System;
using Votv.Caves;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
// s&box's source generator adds this subscriber interface in editor builds; the client DLL build doesn't run the
// generator, and without it the scene never puts the component on its fixed-update list.
public sealed partial class VotvCaveGenerator : Sandbox.Internal.IFixedUpdateSubscriber, Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's caveSplineMaster: grows the cave network near players at runtime. The host grows it (Votv.Caves.CaveGrower);
/// every client builds the same tunnels from the synced node list, so all players see and collide with one cave.
/// </summary>
[Title( "VotV Cave Generator" ), Category( "Voices of the Void" ), Icon( "landscape" )]
public sealed partial class VotvCaveGenerator : Component
{
	/// <summary>Where this area sits relative to its Unreal coordinates (the sub-area offset), in s&box units.</summary>
	[Property] public Vector3 AreaOffset { get; set; }

	/// <summary>Start junction in Unreal space (cm, rotator degrees) and its scale, from the master's gen arrow.</summary>
	[Property] public Vector3 Origin { get; set; } = new( 2600, 1300, 0 );
	[Property] public Angles OriginRotation { get; set; }
	[Property] public float OriginScale { get; set; } = 2.5f;

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Property, Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int Seed { get; set; }

	/// <summary>Host-authored nodes, serialized; clients rebuild when it changes.</summary>
	// shortcut: the whole node list is resent on every change (~100 bytes per node); send deltas if caves get large.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string Snapshot { get; set; }
#pragma warning restore CS0618

	CaveGrower _grower;
	Dictionary<string, CaveRow> _rows;
	MeshData _straight;
	readonly Dictionary<int, GameObject> _built = new();
	string _builtSnapshot;
	/// <summary>+1 if the tunnel mesh's normals face into the tunnel, -1 if out.</summary>
	float _inward = 1;
	/// <summary>stalagSpawner's stalag_L/M/S/XS.</summary>
	Model[] _stalags;
	/// <summary>Host: nodes whose crystals and veins are already spawned (networked, so spawned once).</summary>
	readonly HashSet<int> _scattered = new();

	VotvMount Mount => Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount;

	protected override void OnStart()
	{
		if ( Mount?.Pak is null ) return;
		_rows = CaveTable.Read( Mount.Pak );
		_straight = StaticMeshReader.Read( Mount.Open( "VotV/Content/meshes/caves/3/newCaveSegment1_straight" ) );
		// The straight tunnel runs along X around the origin, so (0, y, z) points out of it
		var outward = 0f;
		for ( var i = 0; _straight.Normals is not null && i < _straight.VertexCount; i++ )
			outward += _straight.Normals[3 * i + 1] * _straight.Positions[3 * i + 1] + _straight.Normals[3 * i + 2] * _straight.Positions[3 * i + 2];
		_inward = outward > 0 ? -1 : 1;
		_stalags = new[] { "L", "M", "S", "XS" }.Select( s => Mount.MountUrl( "/Game/meshes/caves/meshes/stalags/stalag_stalag_" + s, ".vmdl" ) )
			.Select( url => url is null ? null : Model.Load( url ) ).ToArray();
		if ( !IsProxy )
		{
			if ( Seed == 0 ) Seed = Game.Random.Int( 1, 1_000_000_000 );
			_grower = new CaveGrower( _rows, Seed, new[] { Origin.x, Origin.y, Origin.z }, new[] { OriginRotation.pitch, OriginRotation.yaw, OriginRotation.roll }, OriginScale );
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( _rows is null ) return;

		if ( !IsProxy && _grower is not null )
		{
			var viewers = Scene.GetAllComponents<PlayerController>()
				.Select( p => ToUnreal( p.WorldPosition ) ).ToList();
			// A few steps per tick keeps generation ahead of walking speed without hitches
			var grew = false;
			for ( var i = 0; i < 2 && _grower.Step( viewers ); i++ ) grew = true;
			if ( grew ) Snapshot = Serialize( _grower.Nodes );
		}

		if ( Snapshot != _builtSnapshot ) Rebuild();
	}

	/// <summary>
	/// VotV's caves are pitch black: only their own lights, crystals, glowsticks and the player's flashlight light them.
	/// While this client's camera is in the cave area, switch off the sun (its shadows don't reach 760 m down), the
	/// outdoor ambient and the sky. Purely local: every client decides for its own camera.
	/// </summary>
	protected override void OnUpdate()
	{
		var camera = Scene.Camera;
		if ( camera.IsValid() ) SetDark( camera.WorldPosition.z < AreaOffset.z * 0.5f );
	}

	readonly List<Component> _darkened = new();
	bool _dark;
	/// <summary>The camera whose clear colour went black, and that colour, to put back on the way out.</summary>
	(CameraComponent Camera, Color Color)? _background;

	void SetDark( bool dark )
	{
		if ( dark == _dark ) return;
		_dark = dark;
		if ( dark )
		{
			_darkened.AddRange( Scene.GetAllComponents<DirectionalLight>().Where( c => c.Enabled ) );
			_darkened.AddRange( Scene.GetAllComponents<AmbientLight>().Where( c => c.Enabled ) );
			_darkened.AddRange( Scene.GetAllComponents<SkyBox2D>().Where( c => c.Enabled ) );
			foreach ( var c in _darkened ) c.Enabled = false;
			// With the sky gone the camera clears to Sandbox's blue-grey, which shows through any gap in the cave mesh.
			if ( Scene.Camera is { } camera && camera.IsValid() )
			{
				_background = (camera, camera.BackgroundColor);
				camera.BackgroundColor = Color.Black;
			}
			return;
		}
		// Only what this generator switched off, so a disabled component found later isn't turned on
		foreach ( var c in _darkened ) if ( c.IsValid() ) c.Enabled = true;
		_darkened.Clear();
		if ( _background is { } saved && saved.Camera.IsValid() ) saved.Camera.BackgroundColor = saved.Color;
		_background = null;
	}

	protected override void OnDisabled() => SetDark( false );

	float[] ToUnreal( Vector3 p )
	{
		var local = (p - AreaOffset) / UnrealSpace.Scale;
		return new[] { local.x, -local.y, local.z };
	}

	void Rebuild()
	{
		_builtSnapshot = Snapshot;
		var nodes = Deserialize( Snapshot );
		var byId = nodes.ToDictionary( n => n.Id );
		foreach ( var node in nodes )
		{
			var key = $"{node.Id}:{node.Kind}:{node.Next}";
			// shortcut: nodes are keyed by id+kind+next, so a node is only rebuilt when it changes shape
			if ( _built.TryGetValue( node.Id, out var existing ) )
			{
				if ( existing.Name == key ) continue;
				existing.Destroy();
			}
			_built[node.Id] = BuildNode( node, byId, key );
		}
	}

	GameObject BuildNode( CaveNode node, Dictionary<int, CaveNode> byId, string key )
	{
		var go = new GameObject( GameObject, true, key );
		go.NetworkMode = NetworkMode.Never;
		var material = RowMaterial( node.Row );

		if ( node.Kind == CaveNodeKind.Point && node.Next >= 0 && byId.TryGetValue( node.Next, out var next ) )
		{
			var bent = CaveMesh.BendSegment( _straight, node, next );
			var model = BuildModel( bent, material );
			go.AddComponent<ModelRenderer>().Model = model;
			var collider = go.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = true;

			var pointClass = _rows.GetValueOrDefault( node.Row ?? "" )?.PointClass ?? "";
			pointClass = pointClass[(pointClass.LastIndexOf( '/' ) + 1)..];
			// caveSplinePoint.spawned() places a stalagSpawner; its subclasses override spawned() with an object scatter
			if ( pointClass == "caveSplinePoint" ) AddStalags( go, bent, node, material );
			if ( !IsProxy && Scatters.TryGetValue( pointClass, out var scatter ) && _scattered.Add( node.Id ) )
				SpawnScatter( bent, scatter, new Random( unchecked(Seed * 7919 + node.Id) ) );
		}

		foreach ( var (mesh, transform) in CaveMesh.Parts( node ) )
		{
			var url = Mount.MountUrl( mesh, ".vmdl" );
			var model = url is null ? null : Model.Load( url );
			if ( model is null || model.IsError ) continue;
			var part = new GameObject( go, true, mesh );
			var t = VotvMap.ToTransform( transform );
			part.WorldTransform = t.WithPosition( t.Position + AreaOffset );
			var renderer = part.AddComponent<ModelRenderer>();
			renderer.Model = model;
			if ( material is not null ) renderer.MaterialOverride = material;
			var collider = part.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = true;
		}
		return go;
	}

	/// <summary>A random tunnel vertex in s&amp;box space and the surface normal facing into the tunnel.</summary>
	(Vector3 Position, Vector3 Normal) Surface( MeshData bent, Random rng )
	{
		var i = rng.Next( bent.VertexCount );
		return (UnrealSpace.Point( bent.Positions, i ) + AreaOffset, (UnrealSpace.Direction( bent.Normals, i ) * _inward).Normal);
	}

	/// <summary>
	/// stalagSpawner (amount 5, subAmount 4): ~30 tries per segment; floors and ceilings only (|n.z| ≥ 0.5), picked
	/// L/M/S/XS by weight 100/75/50/25, sunk 10–25 cm, pointing straight up or down, length ×1–5, girth ×1–5.
	/// Local and seeded from Seed + node id, so every client grows the same ones.
	/// </summary>
	// shortcut: random mesh vertices stand in for stalagSpawner's line traces; trace the tunnel if spacing looks off.
	void AddStalags( GameObject parent, MeshData bent, CaveNode node, Material material )
	{
		var rng = new Random( unchecked(Seed * 397 ^ node.Id) );
		for ( var k = 0; k < 30 && bent.VertexCount > 0; k++ )
		{
			var (p, n) = Surface( bent, rng );
			var pick = rng.Next( 250 );
			var sink = (10 + rng.NextSingle() * 15) * UnrealSpace.Scale;
			var (spin, length, girth) = (rng.NextSingle() * 360, 1 + rng.NextSingle() * 4, 1 + rng.NextSingle() * 4);
			var model = _stalags[pick < 100 ? 0 : pick < 175 ? 1 : pick < 225 ? 2 : 3];
			if ( MathF.Abs( n.z ) < 0.5f || model is null || model.IsError ) continue;

			var up = n.z > 0 ? Vector3.Up : Vector3.Down;
			var go = new GameObject( parent, true, "stalag" );
			go.WorldPosition = p - n * sink;
			go.WorldRotation = Rotation.FromAxis( up, spin ) * Rotation.LookAt( up, Vector3.Forward );
			go.WorldScale = new Vector3( length, girth, girth );
			var renderer = go.AddComponent<ModelRenderer>();
			renderer.Model = model;
			if ( material is not null ) renderer.MaterialOverride = material;
			var collider = go.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = true;
		}
	}

	/// <summary>One caveSplineObjectScatter, as each caveSplinePoint_* subclass configures it in spawned().</summary>
	/// <param name="AlongX">normalAxis X (veins) rather than the default Z (crystals).</param>
	/// <param name="HitsMin">Crowbar hits to break (VotV counts pickaxe hits); 0 = unbreakable.</param>
	/// <param name="Glow">PointLight colour; GlowIntensity/GlowRadius are Unreal intensity and attenuation radius (cm).</param>
	/// <param name="Radiation">comp_radiation strength; 0 for none.</param>
	readonly record struct Scatter( string Prop, string Name, int Min, int Max, bool AlongX, string Drop, int DropMin, int DropMax,
		int HitsMin, int HitsMax, Color Glow = default, float GlowIntensity = 0, float GlowRadius = 0, float Radiation = 0 );

	static readonly Color RadGlow = new( 149 / 255f, 1f, 0f ), LifeGlow = new( 1f, 156 / 255f, 1f );

	/// <summary>
	/// prop_radCrystal (1–3 "radCrystal" shards), prop_radCrystal_quartz, prop_lifeCrystal, prop_coalVein (hitsRange
	/// 2–4, coalsRange 3–6 of coal_s) and prop_ironVein (hitsRange 4–8, ironOre).
	/// </summary>
	static readonly Dictionary<string, Scatter> Scatters = new()
	{
		["caveSplinePoint_coal"] = new( "coalvein", "Coal vein", 1, 3, true, "coal_s", 3, 6, 2, 4 ),
		["caveSplinePoint_iron"] = new( "ironVein", "Iron vein", 1, 3, true, "ironOre", 3, 6, 4, 8 ),
		["caveSplinePoint_darkRad"] = new( "radCrystalC_0", "Radioactive crystal", 1, 4, false, "radCrystal", 1, 3, 3, 3, RadGlow, 2, 2500, 0.04f ),
		["caveSplinePoint_darkBigRad"] = new( "radCrystalC_0", "Radioactive crystal", 20, 20, false, "radCrystal", 1, 3, 3, 3, RadGlow, 2, 2500, 0.04f ),
		["caveSplinePoint_lifeCrys"] = new( "lifeCrystalC", "Life crystal", 1, 1, false, null, 0, 0, 0, 0, LifeGlow, 10, 5000 ),
		["caveSplinePoint_quartz"] = new( "quartzCrystalC_0", "Quartz crystal", 2, 3, false, "quartzCrystal", 1, 3, 3, 3 ),
		["caveSplinePoint_quartz_big"] = new( "quartzCrystalC_0", "Quartz crystal", 20, 24, false, "quartzCrystal", 1, 3, 3, 3 ),
	};

	/// <summary>VotvTools' crowbar damage per hit.</summary>
	const float CrowbarDamage = 55;

	/// <summary>
	/// Host: caveSplineObjectScatter's static props on the tunnel wall, facing out of it. Networked, so breaking one
	/// breaks it for everyone, and its drops (<see cref="VotvPropMeta.ContainerItems"/>) come out as real props.
	/// </summary>
	void SpawnScatter( MeshData bent, Scatter s, Random rng )
	{
		if ( bent.VertexCount == 0 || VotvPropCatalog.Resolve( s.Prop ) is not { } info || Model.Load( info.ModelUrl ) is not { IsError: false } model ) return;
		for ( int k = 0, count = rng.Next( s.Min, s.Max + 1 ); k < count; k++ )
		{
			var (p, n) = Surface( bent, rng );
			var across = Vector3.Cross( n, MathF.Abs( n.z ) < 0.9f ? Vector3.Up : Vector3.Forward ).Normal;
			var go = new GameObject( true, s.Name )
			{
				WorldTransform = new Transform( p, s.AlongX ? Rotation.LookAt( n, across ) : Rotation.LookAt( across, n ) ),
				NetworkMode = NetworkMode.Object,
			};
			go.AddComponent<ModelRenderer>().Model = model;
			var collider = go.AddComponent<ModelCollider>();
			collider.Model = model;
			collider.Static = true;

			var meta = go.AddComponent<VotvPropMeta>();
			(meta.ActorName, meta.DisplayName, meta.ModelPath, meta.PropId, meta.CanCollect) = (s.Prop, s.Name, info.ModelUrl, s.Prop, false);
			if ( s.HitsMax > 0 )
			{
				if ( s.Drop is not null ) meta.ContainerItems.Add( $"{s.Drop} x{rng.Next( s.DropMin, s.DropMax + 1 )}" );
				var breakable = go.AddComponent<VotvBreakable>();
				// Tools only: VotV's veins and crystals break to the pickaxe, never to things bumping into them
				(breakable.PropId, breakable.Health, breakable.ImpactResistance) = (s.Prop, rng.Next( s.HitsMin, s.HitsMax + 1 ) * CrowbarDamage, float.MaxValue);
			}

			if ( s.GlowRadius > 0 )
			{
				var glow = new GameObject( go, true, "Glow" ) { LocalPosition = Vector3.Up * 50 * UnrealSpace.Scale };
				var light = glow.AddComponent<PointLight>();
				var radius = s.GlowRadius * UnrealSpace.Scale;
				// VotvMap.Falloff for a legacy (not inverse-squared) light at Unreal's default exponent 8
				var knee = 0.75f * radius * MathF.Sqrt( 1 - MathF.Pow( 0.5f, 1 / 8f ) );
				(light.LightColor, light.Radius, light.Attenuation, light.Shadows) = (s.Glow * MathF.Min( s.GlowIntensity * 2, 4 ), radius, 10000f / (knee * knee), false);
			}
			if ( s.GlowRadius > 0 || s.Radiation > 0 ) go.AddComponent<VotvRadiationSource>().Strength = s.Radiation;

			if ( Networking.IsActive )
			{
				go.Network.SetOwnerTransfer( OwnerTransfer.Fixed );
				go.NetworkSpawn();
			}
		}
	}

	readonly Dictionary<string, Material> _materials = new();

	/// <summary>The row's mat_object_splineMesh instance as votv_triplanar: its real world-aligned rock textures and tile size.</summary>
	Material RowMaterial( string row )
	{
		if ( row is null || !_rows.TryGetValue( row, out var r ) || r.Material is null ) return null;
		if ( _materials.TryGetValue( r.Material, out var m ) ) return m;
		_materials[r.Material] = null; // one that fails to build stays untextured instead of failing every node

		Texture Load( string path ) => path is not null && Mount.MountUrl( path, ".vtex" ) is { } url && Texture.Load( url ) is { IsValid: true, IsError: false } t ? t : null;
		var (sideTexture, topTexture, size) = CaveTable.ReadTriplanar( Mount.Pak, r.Material );
		var side = Load( sideTexture ) ?? Load( MaterialInfo.Read( Mount, VotvMount.ToPakPath( r.Material ) ).BaseColor ) ?? Texture.White;
		// Material.Create validates the name against ".vmat"
		m = Material.Create( $"votv_cave_{r.Material[(r.Material.LastIndexOf( '/' ) + 1)..]}.vmat", "shaders/votv_triplanar.shader" );
		if ( m is null || m.IsError ) return null;
		m.Set( "g_tColor", side );
		m.Set( "g_tTop", Load( topTexture ) ?? side );
		m.Set( "g_flTileScale", 1f / MathF.Max( size * UnrealSpace.Scale, 1f ) );
		return _materials[r.Material] = m;
	}

	Model BuildModel( MeshData mesh, Material material )
	{
		var vertices = new Vertex[mesh.VertexCount];
		var positions = new Vector3[mesh.VertexCount];
		for ( var i = 0; i < mesh.VertexCount; i++ )
		{
			positions[i] = UnrealSpace.Point( mesh.Positions, i ) + AreaOffset;
			// votv_triplanar textures in world space, so the bent tunnel needs no UVs
			vertices[i] = new Vertex
			{
				Position = positions[i],
				Normal = UnrealSpace.Direction( mesh.Normals, i ),
				Tangent = new Vector4( 1, 0, 0, 1 ),
				Color = Color32.White,
			};
		}
		var m = new Mesh( material ?? Material.Load( "materials/default.vmat" ) );
		m.CreateVertexBuffer( vertices.Length, vertices.ToList() );
		m.CreateIndexBuffer( mesh.Indices.Length, mesh.Indices );
		m.Bounds = BBox.FromPoints( positions );
		return Model.Builder.AddMesh( m ).AddCollisionMesh( positions, mesh.Indices ).Create();
	}

	// Compact text snapshot: one node per line
	static string Serialize( IReadOnlyList<CaveNode> nodes ) => string.Join( "\n", nodes.Select( n =>
		FormattableString.Invariant( $"{n.Id};{n.Parent};{n.Next};{(int)n.Kind};{n.Row};{n.Position[0]};{n.Position[1]};{n.Position[2]};{n.Rotation[0]};{n.Rotation[1]};{n.Rotation[2]};{n.Scale};{n.TangentStrength};{(n.NoSeam ? 1 : 0)}" ) ) );

	static List<CaveNode> Deserialize( string text )
	{
		var list = new List<CaveNode>();
		if ( string.IsNullOrEmpty( text ) ) return list;
		foreach ( var line in text.Split( '\n' ) )
		{
			var f = line.Split( ';' );
			float F( int i ) => float.Parse( f[i], System.Globalization.CultureInfo.InvariantCulture );
			list.Add( new CaveNode
			{
				Id = int.Parse( f[0] ), Parent = int.Parse( f[1] ), Next = int.Parse( f[2] ), Kind = (CaveNodeKind)int.Parse( f[3] ), Row = f[4],
				Position = new[] { F( 5 ), F( 6 ), F( 7 ) }, Rotation = new[] { F( 8 ), F( 9 ), F( 10 ) },
				Scale = F( 11 ), TangentStrength = F( 12 ), NoSeam = f[13] == "1",
			} );
		}
		return list;
	}
}

