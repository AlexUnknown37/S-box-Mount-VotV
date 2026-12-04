using System;
using System.Runtime.CompilerServices;
using Votv.Unreal;

namespace Votv;

/// <summary>Converts a UStaticMesh (LOD0, simple collision) into an s&box model.</summary>
class VotvModel( string pakPath ) : ResourceLoader<VotvMount>
{
	public string PakPath { get; } = pakPath;

	protected override object Load()
	{
		var pkg = Host.Open( PakPath );
		return Build( Host, pkg, StaticMeshReader.Read( pkg ), Path, PakPath, mirror: false, collision: true );
	}

	/// <summary>Heaviest mass a mesh gets, kg: loose props stay liftable by Sandbox's hands and VotV's grab.</summary>
	internal const float MaxPropMass = 35;

	/// <summary>Draw bounds are at least this thick (inches) on every axis: flat paper quads have zero, which culls them.</summary>
	const float MinBoundsSize = 2;
	sealed record ImpactBounds( float RadiusCm );
	static readonly ConditionalWeakTable<Model, ImpactBounds> RoundedBounds = new();

	internal static float RoundedImpactRadius( Model model )
		=> model is not null && RoundedBounds.TryGetValue( model, out var bounds ) ? bounds.RadiusCm : 0;

	/// <summary>Material slot 0's package ("/Game/...") per built model; physical material name per material package (null = none).</summary>
	static readonly ConditionalWeakTable<Model, string> SlotZeroMaterials = new();
	static readonly Dictionary<string, string> PhysicalMaterials = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// The physical material name of the model's material slot 0 (comp_physicsImpact.getComponentPhysmat: GetMaterial(0)
	/// → GetPhysicalMaterial), read from the pak once per material; null name = the engine default. False: not a VotV mesh.
	/// shortcut: UE override materials and a Blueprint's physmat_override / BodyInstance override are not read.
	/// </summary>
	internal static bool PhysicalMaterial( Model model, out string name )
	{
		name = null;
		if ( model is null || !SlotZeroMaterials.TryGetValue( model, out var material ) ) return false;
		lock ( PhysicalMaterials )
		{
			if ( PhysicalMaterials.TryGetValue( material, out name ) ) return true;
			try { name = Sandbox.Mounting.Directory.Get( "votv" ) is VotvMount { Pak: { } pak } ? WaterBuoyancy.PhysicalMaterial( pak, WaterBuoyancy.PakPath( material ) ) : null; }
			catch ( Exception ) { name = null; }
			PhysicalMaterials[material] = name;
			return true;
		}
	}

	/// <summary>lib.physSound for the model: its list_physSound row, else VotV's default (silent but for footsteps).</summary>
	internal static VotvCatalog.PhysSound PhysSound( Model model )
		=> PhysicalMaterial( model, out var name ) && name is not null && VotvPropCatalog.Catalog?.PhysSounds.GetValueOrDefault( name ) is { } row
			? row : VotvCatalog.DefaultPhysSound;

	/// <summary>
	/// The model of <paramref name="mesh"/>. <paramref name="mirror"/> negates local Y (winding and tangent frames
	/// follow) so a mirrored placement can use positive scale; see <see cref="VotvMap.BuildMeshes"/>.
	/// </summary>
	internal static Model Build( VotvMount host, UnrealPackage pkg, MeshData mesh, string name, string pakPath, bool mirror, bool collision )
	{
		Vector3 M( Vector3 v ) => mirror ? v.WithY( -v.y ) : v;
		var positions = new Vector3[mesh.VertexCount];
		var vertices = new Vertex[mesh.VertexCount];
		for ( var i = 0; i < mesh.VertexCount; i++ )
		{
			positions[i] = M( UnrealSpace.Point( mesh.Positions, i ) );
			var tangent = M( UnrealSpace.Direction( mesh.Tangents, i, 4 ) );
			vertices[i] = new Vertex
			{
				Position = positions[i],
				Normal = M( UnrealSpace.Direction( mesh.Normals, i ) ),
				Tangent = new Vector4( tangent, mirror ? -mesh.Tangents[i * 4 + 3] : mesh.Tangents[i * 4 + 3] ),
				TexCoord0 = new Vector4( mesh.UVs[i * 2], mesh.UVs[i * 2 + 1], 0, 0 ),
				Color = Color32.White,
			};
		}

		var builder = Model.Builder.WithName( name );
		var indices = mirror ? Flip( mesh.Indices ) : mesh.Indices;

		foreach ( var section in mesh.Sections )
		{
			if ( section.NumTriangles == 0 ) continue;
			var slot = mesh.Materials.FirstOrDefault( m => m.MaterialIndex == section.MaterialIndex );
			builder.AddMesh( BuildSection( indices, vertices, section, LoadMaterial( host, pakPath, slot ) ) );
		}

		if ( collision ) AddCollision( builder, pkg, mesh, positions, indices, M );
		builder.AddTraceMesh( positions, indices );
		var model = builder.Create();
		if ( model is not null && WaterBuoyancy.SlotZero( mesh ) is { } slotZero ) SlotZeroMaterials.GetValue( model, _ => slotZero );
		if ( collision && model is not null && positions.Length > 0 )
		{
			// Reconstruct UE's asset-space box and sphere from LOD0 positions.
			var box = BBox.FromPoints( positions );
			var center = box.Center;
			var radiusSquared = 0f;
			foreach ( var position in positions )
				radiusSquared = MathF.Max( radiusSquared, (position - center).LengthSquared );
			var radius = MathF.Sqrt( radiusSquared ) / UnrealSpace.Scale;
			var extent = box.Size / (2 * UnrealSpace.Scale);
			var x = MathF.Abs( radius - extent.x ) <= 2;
			var y = MathF.Abs( radius - extent.y ) <= 2;
			var z = MathF.Abs( radius - extent.z ) <= 2;
			if ( (x && y) || (x && z) || (y && z) )
				RoundedBounds.GetValue( model, _ => new ImpactBounds( radius ) );
		}
		return model;
	}

	/// <summary>Reverses each triangle's winding (for mirrored geometry).</summary>
	static int[] Flip( int[] indices )
	{
		var flipped = indices.ToArray();
		for ( var i = 0; i + 2 < flipped.Length; i += 3 ) (flipped[i + 1], flipped[i + 2]) = (flipped[i + 2], flipped[i + 1]);
		return flipped;
	}

	/// <summary>A box grown to at least <see cref="MinBoundsSize"/> on each axis.</summary>
	internal static BBox Pad( BBox box )
	{
		var grow = Vector3.Max( Vector3.Zero, (Vector3.One * MinBoundsSize - box.Size) * 0.5f );
		return new BBox( box.Mins - grow, box.Maxs + grow );
	}

	static Mesh BuildSection( int[] allIndices, Vertex[] all, MeshData.Section section, Material material )
	{
		// Each section gets only the vertices it uses
		var remap = new Dictionary<int, int>();
		var verts = new List<Vertex>();
		var indices = new int[section.NumTriangles * 3];
		for ( var i = 0; i < indices.Length; i++ )
		{
			var source = allIndices[section.FirstIndex + i];
			if ( !remap.TryGetValue( source, out var index ) )
			{
				index = verts.Count;
				remap[source] = index;
				verts.Add( all[source] );
			}
			indices[i] = index;
		}

		var m = new Mesh( material );
		m.CreateVertexBuffer( verts.Count, verts );
		m.CreateIndexBuffer( indices.Length, indices );
		m.Bounds = Pad( BBox.FromPoints( verts.Select( v => v.Position ) ) );
		return m;
	}

	/// <summary>The signal room's wipeable panes (d_window) cook with WorldGridMaterial; the Blueprint assigns glass at runtime.</summary>
	const string RuntimeGlassMeshes = "/newbaseWindow2_sig2_";
	const string RuntimeGlass = "/Game/materials/basic/inst_newwindow";

	static Material LoadMaterial( VotvMount host, string pakPath, MeshData.MaterialSlot slot )
	{
		var source = pakPath.Contains( RuntimeGlassMeshes, StringComparison.OrdinalIgnoreCase ) ? RuntimeGlass : slot?.MaterialPackage;
		var url = source is null ? null : host.MountUrl( source, ".vmat" );
		var material = url is null ? null : Material.Load( url );
		return material is { IsError: false } ? material : Material.Load( "materials/default.vmat" );
	}

	static void AddCollision( ModelBuilder builder, UnrealPackage pkg, MeshData mesh, Vector3[] renderPositions, int[] renderIndices, Func<Vector3, Vector3> mirror )
	{
		var volume = 0f; // cm³
		var hasBody = mesh.BodySetupIndex > 0 && mesh.BodySetupIndex <= pkg.Exports.Count;
		try
		{
			if ( hasBody )
			{
				var body = PropertyReader.ReadTagged( pkg, pkg.ExportReader( pkg.Exports[mesh.BodySetupIndex - 1] ) );

				// Tunnels, buildings and terrain pieces collide with their render triangles; that only works for static use
				if ( (body.Get<string>( "CollisionTraceFlag" ) ?? "").EndsWith( "CTF_UseComplexAsSimple" ) )
				{
					var complex = mesh.Sections.Where( s => s.EnableCollision )
						.SelectMany( s => renderIndices.Skip( s.FirstIndex ).Take( s.NumTriangles * 3 ) ).ToArray();
					if ( complex.Length > 0 ) builder.AddCollisionMesh( renderPositions, complex );
					return;
				}

				// An empty AggGeom means the mesh was authored without collision (doorways, walk-through props)
				AddSimpleCollision( builder, body.Struct( "AggGeom" ), ref volume, mirror );
			}
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't read collision of {pkg.Path}" );
		}

		// No BodySetup at all: one hull around the whole mesh keeps it a usable physics prop
		if ( !hasBody && renderPositions.Length >= 4 )
		{
			builder.AddCollisionHull( Thick( renderPositions.ToList() ) );
			var size = BBox.FromPoints( renderPositions ).Size / UnrealSpace.Scale;
			volume = size.x * size.y * size.z * 0.75f;
		}

		if ( volume > 0 ) builder.WithMass( MathF.Min( UnrealMass( volume ), MaxPropMass ) );
	}

	/// <summary>Unreal's default body mass: volume at 1 g/cm³ (its default density), raised to the 0.75 power.</summary>
	static float UnrealMass( float volumeCm3 ) => MathF.Max( 0.1f, MathF.Pow( volumeCm3 * 0.001f, 0.75f ) );

	/// <summary>Thinnest physics shape, inches: sheet-thin hulls (paper, ~0.4 in) tunnel through floors when they wake.</summary>
	const float MinHullThickness = 0.8f;

	/// <summary>A hull's points, doubled out along any axis thinner than <see cref="MinHullThickness"/>.</summary>
	static List<Vector3> Thick( List<Vector3> points )
	{
		var size = BBox.FromPoints( points ).Size;
		foreach ( var (extent, axis) in new[] { (size.x, Vector3.Forward), (size.y, Vector3.Left), (size.z, Vector3.Up) } )
		{
			if ( extent >= MinHullThickness ) continue;
			var offset = axis * ((MinHullThickness - extent) * 0.5f);
			points = points.Select( p => p - offset ).Concat( points.Select( p => p + offset ) ).ToList();
		}
		return points;
	}

	/// <summary>42-vertex subdivided icosahedron on the unit sphere: convex hulls scale non-uniformly on every axis, whereas Rubikon spheres/capsules scale uniformly by max(sx,sy,sz).</summary>
	static readonly Vector3[] UnitSphere = BuildUnitSphere();

	static Vector3[] BuildUnitSphere()
	{
		var t = (1 + MathF.Sqrt( 5 )) * 0.5f;
		var verts = new List<Vector3>
		{
			new( -1, t, 0 ), new( 1, t, 0 ), new( -1, -t, 0 ), new( 1, -t, 0 ),
			new( 0, -1, t ), new( 0, 1, t ), new( 0, -1, -t ), new( 0, 1, -t ),
			new( t, 0, -1 ), new( t, 0, 1 ), new( -t, 0, -1 ), new( -t, 0, 1 ),
		};
		for ( var i = 0; i < verts.Count; i++ ) verts[i] = verts[i].Normal;
		var baseCount = verts.Count;
		for ( var i = 0; i < baseCount; i++ )
			for ( var j = i + 1; j < baseCount; j++ )
				if ( Vector3.Dot( verts[i], verts[j] ) > 0.4f )
					verts.Add( (verts[i] + verts[j]).Normal );
		return verts.ToArray();
	}

	static int AddSimpleCollision( ModelBuilder builder, PropertyBag agg, ref float volume, Func<Vector3, Vector3> mirror )
	{
		if ( agg is null ) return 0;
		var count = 0;

		foreach ( var item in agg.Array( "ConvexElems" ) )
		{
			if ( item is not PropertyBag convex ) continue;
			var transform = UnrealSpace.Transform( convex.Struct( "Transform" ) );
			var local = convex.Array( "VertexData" ).OfType<float[]>().Select( transform ).ToList();
			if ( local.Count < 4 ) continue;
			builder.AddCollisionHull( Thick( local.Select( v => mirror( UnrealSpace.Point( v ) ) ).ToList() ) );
			// shortcut: 3/4 of the hull's bounding box (cooked IndexData isn't a closed mesh); compute a real hull volume if masses look off.
			var lo = new[] { local.Min( p => p[0] ), local.Min( p => p[1] ), local.Min( p => p[2] ) };
			var hi = new[] { local.Max( p => p[0] ), local.Max( p => p[1] ), local.Max( p => p[2] ) };
			volume += (hi[0] - lo[0]) * (hi[1] - lo[1]) * (hi[2] - lo[2]) * 0.75f;
			count++;
		}

		foreach ( var item in agg.Array( "BoxElems" ) )
		{
			if ( item is not PropertyBag box ) continue;
			var center = box.Get<float[]>( "Center" ) ?? new float[3];
			var rotation = box.Get<float[]>( "Rotation" ) ?? new float[3];
			float hx = box.Get( "X", 0f ) / 2, hy = box.Get( "Y", 0f ) / 2, hz = box.Get( "Z", 0f ) / 2;
			var corners = new List<Vector3>();
			for ( var c = 0; c < 8; c++ )
			{
				var local = new[] { (c & 1) == 0 ? -hx : hx, (c & 2) == 0 ? -hy : hy, (c & 4) == 0 ? -hz : hz };
				corners.Add( mirror( UnrealSpace.Point( UnrealSpace.Add( UnrealSpace.Rotate( rotation, local ), center ) ) ) );
			}
			builder.AddCollisionHull( Thick( corners ) );
			volume += 8 * hx * hy * hz;
			count++;
		}

		foreach ( var item in agg.Array( "SphereElems" ) )
		{
			if ( item is not PropertyBag sphere ) continue;
			var radius = sphere.Get( "Radius", 0f );
			if ( radius <= 0 ) continue;
			var center = sphere.Get<float[]>( "Center" ) ?? new float[3];
			var pts = new List<Vector3>( UnitSphere.Length );
			foreach ( var u in UnitSphere )
				pts.Add( mirror( UnrealSpace.Point( new[] { center[0] + u.x * radius, center[1] + u.y * radius, center[2] + u.z * radius } ) ) );
			builder.AddCollisionHull( Thick( pts ) );
			volume += 4f / 3f * MathF.PI * radius * radius * radius;
			count++;
		}

		foreach ( var item in agg.Array( "SphylElems" ) )
		{
			if ( item is not PropertyBag sphyl ) continue;
			var radius = sphyl.Get( "Radius", 0f );
			if ( radius <= 0 ) continue;
			var center = sphyl.Get<float[]>( "Center" ) ?? new float[3];
			var rotation = sphyl.Get<float[]>( "Rotation" ) ?? new float[3];
			var half = sphyl.Get( "Length", 0f ) / 2;
			var pts = new List<Vector3>( 34 );
			void AddLocal( float x, float y, float z ) =>
				pts.Add( mirror( UnrealSpace.Point( UnrealSpace.Add( UnrealSpace.Rotate( rotation, new[] { x, y, z } ), center ) ) ) );
			AddLocal( 0, 0, half + radius );
			AddLocal( 0, 0, -(half + radius) );
			const float diag = 0.70710678f;
			for ( var i = 0; i < 8; i++ )
			{
				var ang = i * (MathF.PI * 0.25f);
				float cx = MathF.Cos( ang ) * radius, sy = MathF.Sin( ang ) * radius;
				AddLocal( cx, sy, half );
				AddLocal( cx, sy, -half );
				AddLocal( cx * diag, sy * diag, half + radius * diag );
				AddLocal( cx * diag, sy * diag, -(half + radius * diag) );
			}
			builder.AddCollisionHull( Thick( pts ) );
			volume += MathF.PI * radius * radius * (2 * half + 4f / 3f * radius);
			count++;
		}

		return count;
	}
}
