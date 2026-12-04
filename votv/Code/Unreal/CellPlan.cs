using System;
using System.Collections.Generic;
using System.Linq;

namespace Votv.Unreal;

/// <summary>
/// Which placed meshes are plain static scenery, and the square cells they are merged into (the map builder draws a
/// cell's copies as scene objects and gives it one merged collider). Engine-independent so tools/probe counts the same.
/// </summary>
public static class CellPlan
{
	/// <summary>Blueprint actors that are only decoration (no Pass 2 behaviour), safe to merge.</summary>
	static readonly HashSet<string> DecorClasses = new( StringComparer.OrdinalIgnoreCase )
	{
		"InstancedFoliageActor", "StaticMeshActor", "logFence_C", "borderFence_C", "splineFence_C", "instancedArray_C",
	};

	/// <summary>
	/// Static, unscripted, without per-slot material overrides (scene objects take one material for all slots), and
	/// not something the map builder gives behaviour (stations, dishes, vehicles, the sky dome).
	/// </summary>
	public static bool Mergeable( WorldData.Placement p ) =>
		!p.SimulatePhysics
		&& !IsVendingStock( p )
		&& (p.Transforms.Count > 1 || DecorClasses.Contains( p.OwnerClass ?? "" ))
		&& (p.Materials is null || p.Materials.All( m => m is null ))
		&& ActorRules.Station( p.Mesh, p.Owner ) is null
		&& p.Owner?.StartsWith( "dish", StringComparison.OrdinalIgnoreCase ) != true
		&& p.Owner?.Contains( "sky", StringComparison.OrdinalIgnoreCase ) != true
		&& !p.Mesh.Contains( "newAtv_", StringComparison.OrdinalIgnoreCase );

	/// <summary>The stocked display rows move with their vending cabinet.</summary>
	public static bool IsVendingStock( WorldData.Placement p ) =>
		p.Owner is not null && IsVendingMachine( p.OwnerClass )
		&& p.Component?.StartsWith( "instanced_snack", StringComparison.OrdinalIgnoreCase ) == true;

	public static bool IsVendingMachine( string ownerClass ) =>
		ownerClass is "prop_vending_C" or "prop_vending_soda_C" or "prop_coffeevending_C";

	/// <summary>Mergeable instances by cell (floor of x and y over <paramref name="cellSize"/>, Unreal cm).</summary>
	public static Dictionary<(int X, int Y), List<(WorldData.Placement Placement, UMatrix Transform)>> Plan( WorldData world, float cellSize, float maxCoordinate )
	{
		var cells = new Dictionary<(int X, int Y), List<(WorldData.Placement, UMatrix)>>();
		foreach ( var p in world.Meshes.Where( p => Mergeable( p ) && !world.Interpreted.Contains( p.Owner ?? "" ) ) ) // a VM actor's components stay its own objects
			foreach ( var t in p.Transforms )
			{
				if ( MathF.Abs( t.TX ) > maxCoordinate || MathF.Abs( t.TY ) > maxCoordinate || MathF.Abs( t.TZ ) > maxCoordinate ) continue;
				var key = ((int)MathF.Floor( t.TX / cellSize ), (int)MathF.Floor( t.TY / cellSize ));
				if ( !cells.TryGetValue( key, out var list ) ) cells[key] = list = new();
				list.Add( (p, t) );
			}
		return cells;
	}
}
