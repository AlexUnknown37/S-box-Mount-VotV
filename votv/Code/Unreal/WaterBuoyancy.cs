using System;
using System.Collections.Generic;
using System.Linq;

namespace Votv.Unreal;

/// <summary>
/// VotV's water buoyancy per physical material, and the physical material an Unreal material resolves to.
/// See docs/water.md for how the native float force uses it.
/// </summary>
public static class WaterBuoyancy
{
	/// <summary>The map literal in lib.getBoyoancy (VotV/Content/main/lib); any other physical material gets 0 and sinks.</summary>
	static readonly Dictionary<string, float> Table = new( StringComparer.OrdinalIgnoreCase )
	{
		["paper"] = 0.5f, ["wood"] = 1.2f, ["ball"] = 3, ["plastic"] = 0.75f, ["cup"] = 1, ["bag"] = 1, ["metal_barrel"] = 2,
		["vehicle_floatie"] = 2, ["rubber"] = 0.6f, ["concrete_massive_float"] = 1, ["concrete_float"] = 1, ["plastic_hollow"] = 2.5f,
		["wood_crate"] = 1.2f, ["wood_log"] = 1.2f, ["cardboard"] = 0.5f, ["drywall"] = 1, ["fruit"] = 1, ["rock_float"] = 1,
		["flesh"] = 0.5f, ["body"] = 0.5f,
	};

	/// <summary>lib.getBoyoancy for a physical material's object name (e.g. "wood_crate"); null or unknown is 0.</summary>
	public static float Of( string physicalMaterial ) => physicalMaterial is not null && Table.TryGetValue( physicalMaterial, out var b ) ? b : 0;

	/// <summary>
	/// The physical material a material package ("VotV/Content/...") resolves to, as UMaterialInstance::GetPhysicalMaterial
	/// does: the instance's own PhysMaterial, else its parent's, up to the base UMaterial. Null means the engine default.
	/// </summary>
	public static string PhysicalMaterial( UnrealPak pak, string pakPath )
	{
		for ( var depth = 0; pakPath is not null && depth < 8 && pak.Exists( pakPath + ".uasset" ); depth++ )
		{
			var pkg = new UnrealPackage( pak, pakPath );
			var export = pkg.Exports.FirstOrDefault( e => e.ClassName is "MaterialInstanceConstant" or "Material" );
			if ( export is null ) return null;
			var props = PropertyReader.ReadTagged( pkg, pkg.ExportReader( export ) );
			if ( props.Get<ObjectRef>( "PhysMaterial" ).Index is not 0 and var physical ) return pkg.ObjectName( physical );
			if ( export.ClassName == "Material" ) return null;
			pakPath = PakPath( pkg.ImportPackagePath( props.Get<ObjectRef>( "Parent" ).Index ) );
		}
		return null;
	}

	/// <summary>The package of a mesh's material index 0, what UPrimitiveComponent::GetMaterial(0) gives without an override.</summary>
	public static string SlotZero( MeshData mesh ) => mesh?.Materials.FirstOrDefault( m => m.MaterialIndex == 0 )?.MaterialPackage;

	/// <summary>"/Game/x" → "VotV/Content/x", "/Engine/x" → "Engine/Content/x".</summary>
	public static string PakPath( string objectPath ) =>
		objectPath is null ? null
		: objectPath.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) ? "VotV/Content/" + objectPath[6..]
		: objectPath.StartsWith( "/Engine/", StringComparison.OrdinalIgnoreCase ) ? "Engine/Content/" + objectPath[8..]
		: null;
}
