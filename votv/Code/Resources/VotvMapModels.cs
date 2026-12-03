using System;
using Votv.Unreal;

namespace Votv;

/// <summary>Shared mesh building for the map's child models, which are baked in world space (s&box inches).</summary>
static class WorldMesh
{
	public static Material Load( VotvMount host, string objectPath )
	{
		var url = objectPath is null ? null : host.MountUrl( objectPath, ".vmat" );
		var material = url is null ? null : Material.Load( url );
		return material is { IsError: false } ? material : Material.Load( "materials/default.vmat" );
	}

	/// <summary>One mesh from Unreal-space arrays (positions/normals/tangents xyz, uvs xy).</summary>
	public static Mesh Build( Material material, IReadOnlyList<float> positions, IReadOnlyList<float> normals, IReadOnlyList<float> tangents, IReadOnlyList<float> uvs, IReadOnlyList<int> indices, out Vector3[] points )
	{
		var count = positions.Count / 3;
		points = new Vector3[count];
		var vertices = new List<Vertex>( count );
		for ( var i = 0; i < count; i++ )
		{
			points[i] = new Vector3( positions[i * 3], -positions[i * 3 + 1], positions[i * 3 + 2] ) * UnrealSpace.Scale;
			var t = tangents is null ? Vector3.Forward : new Vector3( tangents[i * 3], -tangents[i * 3 + 1], tangents[i * 3 + 2] );
			vertices.Add( new Vertex
			{
				Position = points[i],
				Normal = new Vector3( normals[i * 3], -normals[i * 3 + 1], normals[i * 3 + 2] ),
				Tangent = new Vector4( t, 1 ),
				TexCoord0 = new Vector4( uvs[i * 2], uvs[i * 2 + 1], 0, 0 ),
				Color = Color32.White,
			} );
		}
		var mesh = new Mesh( material );
		mesh.CreateVertexBuffer( vertices.Count, vertices );
		mesh.CreateIndexBuffer( indices.Count, indices.ToList() );
		mesh.Bounds = VotvModel.Pad( BBox.FromPoints( points ) );
		return mesh;
	}
}

/// <summary>
/// A static mesh mirrored across its local Y, for placements whose world transform mirrors it: drawing those with a
/// negative scale flips winding and culling bounds, so they flicker or vanish. "{map}/mirror/{i}" indexes
/// <see cref="VotvMap.MirroredMeshes"/>.
/// </summary>
class VotvMirrorModel( string mapPakPath, int index ) : ResourceLoader<VotvMount>
{
	protected override object Load()
	{
		var meshes = VotvMap.MirroredMeshes( Host.LoadWorld( mapPakPath ).World );
		if ( index < 0 || index >= meshes.Count || VotvMount.ToPakPath( meshes[index] ) is not { } pak ) return null;
		var pkg = Host.Open( pak );
		return VotvModel.Build( Host, pkg, StaticMeshReader.Read( pkg ), Path, pak, mirror: true, collision: true );
	}
}

/// <summary>
/// A <see cref="WorldData.SkeletalMeshes"/> entry (garage shutter, wall button) drawn rigidly in its bind pose, which
/// is the closed/idle pose; the components animate the whole model. "{map}/skel/{i}.vmdl".
/// </summary>
class VotvSkeletalModel( string mapPakPath, int index ) : ResourceLoader<VotvMount>
{
	protected override object Load()
	{
		var world = Host.LoadWorld( mapPakPath ).World;
		if ( index < 0 || index >= world.SkeletalMeshes.Count || VotvMount.ToPakPath( world.SkeletalMeshes[index].Mesh ) is not { } pak ) return null;
		var pkg = Host.Open( pak );
		return VotvModel.Build( Host, pkg, SkeletalMeshReader.Read( pkg ), Path, pak, mirror: false, collision: false );
	}
}

/// <summary>The level's BSP brushes (e.g. the alpha bunker under the base and the bunkerHatch rooms) with collision.</summary>
class VotvBspModel( string mapPakPath ) : ResourceLoader<VotvMount>
{
	protected override object Load()
	{
		var map = Host.LoadWorld( mapPakPath );
		if ( map.World.BspModel <= 0 ) return null;
		BspData bsp;
		lock ( map.Package ) bsp = BspReader.Read( map.Package, map.Package.Exports[map.World.BspModel - 1] );

		var builder = Model.Builder.WithName( Path );
		foreach ( var s in bsp.Sections )
			builder.AddMesh( WorldMesh.Build( WorldMesh.Load( Host, s.Material ), s.Positions, s.Normals, s.Tangents, s.UVs, s.Indices, out _ ) );
		var collision = new List<Vector3>( bsp.CollisionPositions.Count / 3 );
		for ( var i = 0; i < bsp.CollisionPositions.Count; i += 3 )
			collision.Add( new Vector3( bsp.CollisionPositions[i], -bsp.CollisionPositions[i + 1], bsp.CollisionPositions[i + 2] ) * UnrealSpace.Scale );
		if ( bsp.CollisionIndices.Count > 0 ) builder.AddCollisionMesh( collision, bsp.CollisionIndices ).AddTraceMesh( collision, bsp.CollisionIndices );
		return builder.Create();
	}
}

/// <summary>One <see cref="WorldData.SplineMesh"/> bent into world space; water and decal ribbons don't collide.</summary>
class VotvSplineModel( string mapPakPath, int index ) : ResourceLoader<VotvMount>
{
	protected override object Load()
	{
		var map = Host.LoadWorld( mapPakPath );
		if ( index < 0 || index >= map.World.SplineMeshes.Count ) return null;
		var s = map.World.SplineMeshes[index];
		var pak = VotvMount.ToPakPath( s.Mesh );
		if ( pak is null ) return null;
		var mesh = StaticMeshReader.Read( Host.Open( pak ) );
		var (positions, normals) = SplineMeshDeformer.Deform( mesh, s );

		var builder = Model.Builder.WithName( Path );
		var all = new List<Vector3>();
		foreach ( var section in mesh.Sections )
		{
			if ( section.NumTriangles == 0 ) continue;
			var slot = mesh.Materials.FindIndex( m => m.MaterialIndex == section.MaterialIndex );
			var material = slot >= 0 && slot < (s.Materials?.Count ?? 0) && s.Materials[slot] is { } over ? over : mesh.Materials.ElementAtOrDefault( slot )?.MaterialPackage;
			var indices = mesh.Indices.Skip( section.FirstIndex ).Take( section.NumTriangles * 3 ).ToList();
			builder.AddMesh( WorldMesh.Build( WorldMesh.Load( Host, material ), positions, normals, null, mesh.UVs, indices, out var points ) );
			if ( all.Count == 0 ) all.AddRange( points );
		}
		if ( s.Collision && !IsSurface( s, mesh ) && all.Count > 0 ) builder.AddCollisionMesh( all, mesh.Indices.ToList() );
		return builder.Create();
	}

	/// <summary>Water and decal strips are surfaces to look at, not floors (the river is swum in its water volumes).</summary>
	static bool IsSurface( WorldData.SplineMesh s, MeshData mesh ) =>
		(s.Materials ?? new()).Concat( mesh.Materials.Select( m => m.MaterialPackage ) )
			.Any( m => m?.Contains( "water", StringComparison.OrdinalIgnoreCase ) == true || m?.Contains( "decal", StringComparison.OrdinalIgnoreCase ) == true );
}

/// <summary>
/// The merged static collision of one <see cref="StaticCells"/> cell: every colliding instance's physics shapes, moved
/// to world space, in one model so a whole 200 m cell of trees, rocks and fences needs one static collider.
/// </summary>
class VotvCellModel( string mapPakPath, int x, int y ) : ResourceLoader<VotvMount>
{
	protected override object Load()
	{
		var map = Host.LoadWorld( mapPakPath );
		if ( !StaticCells.Of( map.World ).TryGetValue( (x, y), out var items ) ) return null;
		var builder = Model.Builder.WithName( Path );
		var models = new Dictionary<string, Model>( StringComparer.OrdinalIgnoreCase );
		var any = false;
		foreach ( var (placement, t) in items )
		{
			if ( !placement.Collision ) continue;
			if ( !models.TryGetValue( placement.Mesh, out var model ) )
			{
				var url = Host.MountUrl( placement.Mesh, ".vmdl" );
				models[placement.Mesh] = model = url is null ? null : Model.Load( url );
			}
			if ( model is null || model.IsError || model.Physics is null ) continue;
			any |= StaticCells.AddShapes( builder, model.Physics, VotvMap.ToTransform( t ) );
		}
		return any ? builder.Create() : null;
	}
}
