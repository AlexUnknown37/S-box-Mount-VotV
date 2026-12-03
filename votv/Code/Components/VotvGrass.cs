using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Votv.Unreal;

namespace Votv;

/// <summary>
/// VotV's landscape grass (LandscapeGrassType sprites, tall weeds, wildflowers) batched into ONE merged Model/SceneObject
/// per (cell, distance tier). Respects VotV's exact 5-tier EndCullDistance hierarchy (31.25m, 50m, 62.5m, 100m, 125m, 250-500m)
/// so grass extends smoothly out to ~140 m at lush VotV density without per-tuft SceneObject overhead or a harsh cutoff circle.
/// </summary>
[Title( "VotV Grass" ), Category( "Voices of the Void" ), Icon( "grass" )]
public sealed class VotvGrass : Component
{
	/// <summary>The map whose landscape this grows on, e.g. "VotV/Content/maps/untitled_1".</summary>
	[Property] public string MapPakPath { get; set; }
	/// <summary>Maximum draw radius in inches (~5500 in ≈ 140 m; near tiers cull earlier at their real VotV EndCullDistance).</summary>
	[Property] public float DrawDistance { get; set; } = 5500f;
	/// <summary>Share of VotV's raw GrassDensity (VotV default runtime multiplier is 0.4; 0.35 matches the real game closely).</summary>
	[Property] public float DensityScale { get; set; } = 0.35f;

	internal static readonly HashSet<VotvGrass> Live = new();

	const int CellQuads = 6;
	const int MaxCellsPerTick = 14;
	const int MaxTuftsPerCellTier = 1200;
	const float MinNormalZ = 0.7f;

	// VotV grass_grass cull tiers in inches: 31.25m (~1230), 62.5m (~2460), 125m (~4920), 250-500m (capped at DrawDistance).
	static readonly float[] TierMaxDist = { 1350f, 2600f, 5100f, 20000f };

	static VotvMount Mount => Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount;

	sealed class SubMesh
	{
		public Material Material;
		public Vertex[] Vertices;
		public int[] Indices;
	}

	sealed class Variety
	{
		public LoadedMap.GrassVariety Data;
		public int Tier;
		public SubMesh[] SubMeshes;
		public bool Loaded;
	}

	sealed class Patch
	{
		public WorldData.Landscape Component;
		public int Index;
		public BBox Bounds;
		public LandscapeGrid Grid;
		public byte[][] Density;
		public Dictionary<string, byte[]> Layers;
		public bool Loading;
		public volatile bool Loaded;
	}

	LoadedMap _map;
	List<Variety> _varieties;
	List<Patch> _patches;
	Task _loading;
	bool _failed;
	List<(Transform World, BBox Box)> _water;
	readonly Dictionary<(int Patch, int X, int Y, int Tier), SceneObject> _cells = new();

	static int TierFor( float endCullCm )
	{
		var inches = endCullCm * UnrealSpace.Scale;
		for ( int i = 0; i < TierMaxDist.Length - 1; i++ )
			if ( inches <= TierMaxDist[i] + 150f ) return i;
		return TierMaxDist.Length - 1;
	}

	float TierRadius( int tier ) => MathF.Min( DrawDistance, TierMaxDist[tier] );

	protected override void OnEnabled()
	{
		if ( string.IsNullOrEmpty( MapPakPath ) || Mount is not { } mount ) return;
		Live.Add( this );
		var path = MapPakPath;
		_loading = GameTask.RunInThreadAsync( () =>
		{
			var map = mount.LoadWorld( path );
			var varieties = map.GrassVarieties( mount ).Select( v => new Variety { Data = v, Tier = TierFor( v.EndCullDistance ) } ).ToList();
			var patches = map.World.LandscapeComponents.Select( ( c, i ) => new Patch { Component = c, Index = i, Bounds = FlatBounds( c ) } ).ToList();
			(_map, _varieties, _patches) = (map, varieties, patches);
		} );
	}

	protected override void OnDisabled()
	{
		Live.Remove( this );
		foreach ( var obj in _cells.Values ) obj?.Delete();
		_cells.Clear();
	}

	bool Ready()
	{
		if ( _failed || _loading is null || !_loading.IsCompleted ) return false;
		if ( _loading.IsFaulted || _patches is null )
		{
			_failed = true;
			Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"VotV grass for {MapPakPath} failed: {_loading.Exception?.GetBaseException().Message}" );
			return false;
		}
		return true;
	}

	/// <summary>Streams batched (cell, tier) meshes in around <paramref name="eye"/> and drops out-of-range tiers.</summary>
	internal void Cull( Vector3 eye )
	{
		if ( !Ready() ) return;
		_water ??= Scene.FindAllWithTag( "water" ).Select( go => go.GetComponent<BoxCollider>() ).Where( b => b.IsValid() )
			.Select( b => (b.GameObject.WorldTransform, BBox.FromPositionAndSize( b.Center, b.Scale )) ).ToList();

		var underground = eye.z < -10000;
		var hysteresis = CellQuads * 220f * UnrealSpace.Scale;
		foreach ( var key in _cells.Keys.Where( k => underground || CellCentre( _patches[k.Patch], k.X, k.Y ).WithZ( eye.z ).Distance( eye ) > TierRadius( k.Tier ) + hysteresis ).ToList() )
		{
			_cells[key]?.Delete();
			_cells.Remove( key );
		}
		if ( underground ) return;

		var wanted = new List<(float Score, Patch Patch, int X, int Y, int Tier)>();
		var flatEye = eye.WithZ( 0 );
		var maxRadius = DrawDistance;
		foreach ( var patch in _patches )
		{
			if ( patch.Bounds.ClosestPoint( flatEye ).Distance( flatEye ) > maxRadius ) continue;
			if ( !patch.Loaded ) { Load( patch ); continue; }
			var t = patch.Component.Transform;
			var cells = (patch.Grid.Size - 1 + CellQuads - 1) / CellQuads;
			var (lx, ly) = ToLocal( t, eye );
			var reach = maxRadius / (UnrealSpace.Scale * MathF.Abs( t.M00 )) / CellQuads + 1;
			for ( var y = Math.Max( 0, (int)(ly / CellQuads - reach) ); y < Math.Min( cells, (int)(ly / CellQuads + reach) + 1 ); y++ )
				for ( var x = Math.Max( 0, (int)(lx / CellQuads - reach) ); x < Math.Min( cells, (int)(lx / CellQuads + reach) + 1 ); x++ )
				{
					var distance = CellCentre( patch, x, y ).WithZ( eye.z ).Distance( eye );
					if ( distance > maxRadius ) continue;
					for ( var tier = 0; tier < TierMaxDist.Length; tier++ )
					{
						if ( distance > TierRadius( tier ) || _cells.ContainsKey( (patch.Index, x, y, tier) ) ) continue;
						// Nearest cells first so grass immediately around the player always builds first.
						wanted.Add( (distance + tier * 250f, patch, x, y, tier) );
					}
				}
		}
		foreach ( var (_, patch, x, y, tier) in wanted.OrderBy( w => w.Score ).Take( MaxCellsPerTick ) )
			_cells[(patch.Index, x, y, tier)] = GrowBatch( patch, x, y, tier );
	}

	void Load( Patch patch )
	{
		if ( patch.Loading ) return;
		patch.Loading = true;
		var map = _map;
		var varieties = _varieties;
		_ = GameTask.RunInThreadAsync( () =>
		{
			try
			{
				var grid = map.Landscape( patch.Component );
				var weights = map.GrassWeights( patch.Component );
				patch.Density = varieties.Select( v => weights?.GetValueOrDefault( v.Data.Type ) ).ToArray();
				patch.Layers = map.LayerWeights( patch.Component );
				patch.Grid = grid;
				patch.Loaded = true;
			}
			catch ( Exception ex )
			{
				Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"VotV grass: landscape component {patch.Index}: {ex.Message}" );
			}
		} );
	}

	void EnsureVarietyMesh( Variety variety )
	{
		if ( variety.Loaded ) return;
		variety.Loaded = true;
		var mount = Mount;
		if ( mount is null || string.IsNullOrEmpty( variety.Data.Mesh ) ) return;
		var pakPath = VotvMount.ToPakPath( variety.Data.Mesh );
		if ( pakPath is null ) return;
		try
		{
			var pkg = mount.Open( pakPath );
			var mesh = StaticMeshReader.Read( pkg );
			if ( mesh.VertexCount <= 0 || mesh.Indices is not { Length: >= 3 } ) return;
			var allVerts = new Vertex[mesh.VertexCount];
			for ( var i = 0; i < mesh.VertexCount; i++ )
			{
				allVerts[i] = new Vertex
				{
					Position = UnrealSpace.Point( mesh.Positions, i ),
					Normal = UnrealSpace.Direction( mesh.Normals, i ),
					Tangent = new Vector4( UnrealSpace.Direction( mesh.Tangents, i, 4 ), mesh.Tangents[i * 4 + 3] ),
					TexCoord0 = new Vector4( mesh.UVs[i * 2], mesh.UVs[i * 2 + 1], 0, 0 ),
					Color = Color32.White,
				};
			}
			var subs = new List<SubMesh>();
			foreach ( var sec in mesh.Sections )
			{
				if ( sec.NumTriangles <= 0 ) continue;
				var slot = mesh.Materials.FirstOrDefault( m => m.MaterialIndex == sec.MaterialIndex );
				var matUrl = slot?.MaterialPackage is { } mp ? mount.MountUrl( mp, ".vmat" ) : null;
				var mat = matUrl is null ? null : Material.Load( matUrl );
				if ( mat is null || mat.IsError ) mat = Material.Load( "materials/default.vmat" );

				var remap = new Dictionary<int, int>();
				var vList = new List<Vertex>();
				var iList = new List<int>( sec.NumTriangles * 3 );
				for ( var k = sec.FirstIndex; k < sec.FirstIndex + sec.NumTriangles * 3 && k < mesh.Indices.Length; k++ )
				{
					var idx = mesh.Indices[k];
					if ( !remap.TryGetValue( idx, out var mapped ) )
					{
						mapped = vList.Count;
						remap[idx] = mapped;
						vList.Add( allVerts[idx] );
					}
					iList.Add( mapped );
				}
				if ( iList.Count >= 3 ) subs.Add( new SubMesh { Material = mat, Vertices = vList.ToArray(), Indices = iList.ToArray() } );
			}
			variety.SubMeshes = subs.Count > 0 ? subs.ToArray() : null;
		}
		catch { }
	}

	/// <summary>Builds ONE merged Model/SceneObject for all tufts in (patch, cx, cy, tier), grouped by Material.</summary>
	SceneObject GrowBatch( Patch patch, int cx, int cy, int tier )
	{
		var t = patch.Component.Transform;
		var grid = patch.Grid;
		var last = grid.Size - 1;
		float x0 = cx * CellQuads, y0 = cy * CellQuads, x1 = Math.Min( x0 + CellQuads, last ), y1 = Math.Min( y0 + CellQuads, last );
		var quadArea = MathF.Abs( t.M00 * t.M11 ) / 10000f;

		var batches = new Dictionary<Material, (List<Vertex> Verts, List<int> Indices)>();
		int placed = 0;

		for ( var vi = 0; vi < _varieties.Count && placed < MaxTuftsPerCellTier; vi++ )
		{
			var variety = _varieties[vi];
			if ( variety.Tier != tier ) continue;
			var density = patch.Density[vi];
			var perQuad = variety.Data.PerSquareMeter * DensityScale * quadArea;
			if ( density is null || perQuad <= 0 ) continue;
			EnsureVarietyMesh( variety );
			if ( variety.SubMeshes is not { Length: > 0 } subs ) continue;

			var spacing = 1f / MathF.Sqrt( perQuad );
			for ( var j = (int)MathF.Ceiling( y0 / spacing ); j * spacing < y1 && placed < MaxTuftsPerCellTier; j++ )
				for ( var i = (int)MathF.Ceiling( x0 / spacing ); i * spacing < x1 && placed < MaxTuftsPerCellTier; i++ )
				{
					var hash = Hash( patch.Index, vi, i, j );
					var px = Math.Clamp( (i + (Unit( hash, 0 ) - 0.5f) * variety.Data.Jitter) * spacing, 0, last - 0.001f );
					var py = Math.Clamp( (j + (Unit( hash, 1 ) - 0.5f) * variety.Data.Jitter) * spacing, 0, last - 0.001f );
					if ( Unit( hash, 2 ) * 255f >= Bilinear( density, grid.Size, px, py ) ) continue;
					if ( grid.Holes is not null && NearHole( grid, px, py ) ) continue;
					if ( Surface( patch, px, py ) is not { } surface || surface.Normal.z < MinNormalZ ) continue;
					if ( Underwater( surface.Position ) ) continue;

					var scale = variety.Data.ScaleMin + (variety.Data.ScaleMax - variety.Data.ScaleMin) * Unit( hash, 3 );
					var rot = Rotation.FromYaw( Unit( hash, 4 ) * 360f );
					var pos = surface.Position;
					placed++;

					foreach ( var sub in subs )
					{
						if ( !batches.TryGetValue( sub.Material, out var batch ) )
							batches[sub.Material] = batch = (new List<Vertex>( 512 ), new List<int>( 768 ));
						int vBase = batch.Verts.Count;
						for ( int k = 0; k < sub.Vertices.Length; k++ )
						{
							var sv = sub.Vertices[k];
							var p = pos + rot * (sv.Position * scale);
							var n = rot * sv.Normal;
							var tg = rot * new Vector3( sv.Tangent.x, sv.Tangent.y, sv.Tangent.z );
							batch.Verts.Add( new Vertex
							{
								Position = p,
								Normal = n,
								Tangent = new Vector4( tg, sv.Tangent.w ),
								TexCoord0 = sv.TexCoord0,
								Color = sv.Color,
							} );
						}
						for ( int k = 0; k < sub.Indices.Length; k++ )
							batch.Indices.Add( vBase + sub.Indices[k] );
					}
				}
		}

		if ( batches.Count == 0 ) return null;
		// Anchor the merged cell at its own world-space center so light probes & shadow cascades sample locally, not at (0,0,0).
		var worldBounds = BBox.FromPoints( batches.Values.SelectMany( b => b.Verts ).Select( v => v.Position ) );
		var origin = worldBounds.Center;
		var builder = Model.Builder.WithName( $"votv_grass_{patch.Index}_{cx}_{cy}_t{tier}" );
		var any = false;
		foreach ( var (mat, (verts, indices)) in batches )
		{
			if ( verts.Count == 0 || indices.Count < 3 ) continue;
			for ( int k = 0; k < verts.Count; k++ )
			{
				var v = verts[k];
				v.Position -= origin;
				verts[k] = v;
			}
			var m = new Mesh( mat );
			m.CreateVertexBuffer( verts.Count, verts );
			m.CreateIndexBuffer( indices.Count, indices );
			m.Bounds = VotvModel.Pad( BBox.FromPoints( verts.Select( v => v.Position ) ) );
			builder.AddMesh( m );
			any = true;
		}
		if ( !any ) return null;
		var model = builder.Create();
		var obj = new SceneObject( Scene.SceneWorld, model, new Transform( origin ) );
		obj.Flags.CastShadows = false;
		return obj;
	}

	static (Vector3 Position, Vector3 Normal)? Surface( Patch patch, float px, float py )
	{
		var grid = patch.Grid;
		var step = grid.Holes is null ? VotvLandscapeModel.Step : 1;
		var last = grid.Size - 1;
		int qx = Math.Min( (int)(px / step) * step, last - step ), qy = Math.Min( (int)(py / step) * step, last - step );
		if ( qx < 0 || qy < 0 ) return null;
		float u = (px - qx) / step, v = (py - qy) / step;
		Vector3 P( int x, int y ) => World( patch.Component.Transform, x, y, grid.Heights[y * grid.Size + x] );
		Vector3 a = P( qx, qy ), b = P( qx + step, qy ), c = P( qx, qy + step ), d = P( qx + step, qy + step );
		var (position, normal) = u + v <= 1
			? (a + (b - a) * u + (c - a) * v, Vector3.Cross( b - a, c - a ))
			: (d + (c - d) * (1 - u) + (b - d) * (1 - v), Vector3.Cross( c - d, b - d ));
		normal = normal.Normal;
		return (position, normal.z < 0 ? -normal : normal);
	}

	static Vector3 World( UMatrix t, float x, float y, float h ) => UnrealSpace.Point( new[]
	{
		x * t.M00 + y * t.M10 + h * t.M20 + t.TX,
		x * t.M01 + y * t.M11 + h * t.M21 + t.TY,
		x * t.M02 + y * t.M12 + h * t.M22 + t.TZ,
	} );

	static (float X, float Y) ToLocal( UMatrix t, Vector3 point )
	{
		float ux = point.x / UnrealSpace.Scale - t.TX, uy = -point.y / UnrealSpace.Scale - t.TY;
		var det = t.M00 * t.M11 - t.M10 * t.M01;
		return ((ux * t.M11 - uy * t.M10) / det, (uy * t.M00 - ux * t.M01) / det);
	}

	static BBox FlatBounds( WorldData.Landscape c )
	{
		var q = c.ComponentSizeQuads;
		var t = c.Transform;
		return BBox.FromPoints( new[] { World( t, 0, 0, 0 ), World( t, q, 0, 0 ), World( t, 0, q, 0 ), World( t, q, q, 0 ) }.Select( p => p.WithZ( 0 ) ) );
	}

	static Vector3 CellCentre( Patch patch, int x, int y ) =>
		World( patch.Component.Transform, (x + 0.5f) * CellQuads, (y + 0.5f) * CellQuads, 0 ).WithZ( 0 );

	static float Bilinear( byte[] values, int size, float x, float y )
	{
		int ix = (int)x, iy = (int)y;
		int ix1 = Math.Min( ix + 1, size - 1 ), iy1 = Math.Min( iy + 1, size - 1 );
		float fx = x - ix, fy = y - iy;
		float top = values[iy * size + ix] * (1 - fx) + values[iy * size + ix1] * fx;
		float bottom = values[iy1 * size + ix] * (1 - fx) + values[iy1 * size + ix1] * fx;
		return top * (1 - fy) + bottom * fy;
	}

	static bool NearHole( LandscapeGrid grid, float x, float y )
	{
		int ix = (int)x, iy = (int)y, n = grid.Size;
		int ix1 = Math.Min( ix + 1, n - 1 ), iy1 = Math.Min( iy + 1, n - 1 );
		return grid.Holes[iy * n + ix] || grid.Holes[iy * n + ix1] || grid.Holes[iy1 * n + ix] || grid.Holes[iy1 * n + ix1];
	}

	bool Underwater( Vector3 position )
	{
		foreach ( var (world, box) in _water )
			if ( box.Contains( world.PointToLocal( position ) ) ) return true;
		return false;
	}

	static uint Hash( int a, int b, int c, int d )
	{
		unchecked
		{
			var h = 2166136261u;
			h = (h ^ (uint)a) * 16777619u; h ^= h >> 15;
			h = (h ^ (uint)b) * 16777619u; h ^= h >> 15;
			h = (h ^ (uint)c) * 16777619u; h ^= h >> 15;
			h = (h ^ (uint)d) * 16777619u; h ^= h >> 15;
			return h;
		}
	}

	static float Unit( uint hash, int k )
	{
		unchecked
		{
			var x = hash + (uint)k * 0x9E3779B9u;
			x ^= x >> 16; x *= 0x7FEB352Du; x ^= x >> 15; x *= 0x846CA68Bu; x ^= x >> 16;
			return (x >> 8) / 16777216f;
		}
	}

	internal static string GroundLayer( Scene scene, Vector3 point )
	{
		foreach ( var grass in Live )
		{
			if ( grass.Scene != scene || !grass.Ready() ) continue;
			var flat = point.WithZ( 0 );
			foreach ( var patch in grass._patches )
			{
				if ( !patch.Bounds.Grow( 1 ).Contains( flat ) ) continue;
				if ( !patch.Loaded ) { grass.Load( patch ); return null; }
				var (x, y) = ToLocal( patch.Component.Transform, point );
				var n = patch.Grid.Size;
				var v = Math.Clamp( (int)MathF.Round( y ), 0, n - 1 ) * n + Math.Clamp( (int)MathF.Round( x ), 0, n - 1 );
				var best = patch.Layers.Where( l => l.Value.Length > v ).OrderByDescending( l => l.Value[v] ).FirstOrDefault();
				return best.Key?.Replace( "_LayerInfo", "", StringComparison.OrdinalIgnoreCase );
			}
		}
		return null;
	}

	internal static bool InWater( Scene scene, Vector3 point ) =>
		Live.Any( g => g.Scene == scene && g._water is not null && g.Underwater( point ) );
}
