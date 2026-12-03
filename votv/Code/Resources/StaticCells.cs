using System;
using System.Runtime.CompilerServices;
using Votv.Unreal;

namespace Votv;

/// <summary>
/// Groups the map's purely static meshes (foliage, instanced clutter, StaticMeshActors, fences) into ~200 m cells. Each
/// cell becomes one GameObject: <see cref="VotvInstances"/> draw its meshes as plain scene objects (no GameObject per
/// tree) and one static collider uses the cell's merged collision model (<see cref="VotvCellModel"/>).
/// </summary>
/// <remarks>
/// The grouping depends only on <see cref="WorldData"/>, so the scene build and the child model loader
/// ("{map}/cells/{x}_{y}.vmdl") agree on what each cell holds.
/// </remarks>
static class StaticCells
{
	/// <summary>Cell edge, Unreal cm.</summary>
	public const float CellSize = 20000;

	static readonly ConditionalWeakTable<WorldData, Dictionary<(int X, int Y), List<(WorldData.Placement Placement, UMatrix Transform)>>> Cache = new();

	public static Dictionary<(int X, int Y), List<(WorldData.Placement Placement, UMatrix Transform)>> Of( WorldData world ) => Cache.GetValue( world, Plan );

	static Dictionary<(int X, int Y), List<(WorldData.Placement Placement, UMatrix Transform)>> Plan( WorldData world ) =>
		CellPlan.Plan( world, CellSize, VotvMap.MaxCoordinate );

	/// <summary>Adds a model's physics shapes, placed by <paramref name="t"/>, to a collision-only model.</summary>
	public static bool AddShapes( ModelBuilder builder, PhysicsGroupDescription physics, Transform t )
	{
		var added = false;
		var lateral = MathF.Max( MathF.Abs( t.Scale.x ), MathF.Abs( t.Scale.y ) );
		var uniform = MathF.Max( lateral, MathF.Abs( t.Scale.z ) );
		var mirrored = t.Scale.x * t.Scale.y * t.Scale.z < 0;
		foreach ( var part in physics.Parts )
		{
			var pt = t.ToWorld( part.Transform );
			foreach ( var hull in part.Hulls )
			{
				var points = hull.GetPoints().Select( p => pt.PointToWorld( p ) ).ToList();
				if ( points.Count >= 4 ) { builder.AddCollisionHull( points ); added = true; }
			}
			foreach ( var sphere in part.Spheres )
			{
				builder.AddCollisionSphere( sphere.Sphere.Radius * uniform, pt.PointToWorld( sphere.Sphere.Center ) );
				added = true;
			}
			foreach ( var capsule in part.Capsules )
			{
				// shortcut: radius scales by the larger horizontal scale; exact for VotV's upright, uniformly scaled trunks
				builder.AddCollisionCapsule( pt.PointToWorld( capsule.Capsule.CenterA ), pt.PointToWorld( capsule.Capsule.CenterB ), capsule.Capsule.Radius * lateral );
				added = true;
			}
			foreach ( var mesh in part.Meshes )
			{
				var vertices = mesh.GetVertices().Select( v => pt.PointToWorld( v ) ).ToList();
				var indices = mesh.GetIndices().ToList();
				if ( mirrored )
					for ( var i = 0; i + 2 < indices.Count; i += 3 ) (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
				if ( indices.Count >= 3 ) { builder.AddCollisionMesh( vertices, indices ); added = true; }
			}
		}
		return added;
	}
}
