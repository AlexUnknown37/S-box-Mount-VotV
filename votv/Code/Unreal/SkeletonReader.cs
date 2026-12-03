using System;
using System.Collections.Generic;
using System.IO;
using UeQuat = System.Numerics.Quaternion;
using UeVector = System.Numerics.Vector3;

namespace Votv.Unreal;

/// <summary>A parent-relative UE transform in centimetres, in Unreal coordinates.</summary>
public readonly record struct BonePose( UeQuat Rotation, UeVector Translation, UeVector Scale );

public sealed class ReferenceSkeleton
{
	public readonly record struct Bone( string Name, int ParentIndex, BonePose BindPose );

	public IReadOnlyList<Bone> Bones { get; }
	public IReadOnlyDictionary<string, int> NameToIndex { get; }

	internal ReferenceSkeleton( Bone[] bones, Dictionary<string, int> nameToIndex )
	{
		Bones = bones;
		NameToIndex = nameToIndex;
	}
}

/// <summary>Reads the cooked USkeleton reference hierarchy used by animation track maps.</summary>
public static class SkeletonReader
{
	public static ReferenceSkeleton Read( UnrealPackage pkg )
	{
		var export = pkg.FindExport( "Skeleton" ) ?? throw new InvalidDataException( $"{pkg.Path}: no Skeleton export" );
		var r = pkg.ExportReader( export );
		PropertyReader.ReadTagged( pkg, r );
		PropertyReader.SkipObjectGuid( r );
		return ReadReference( pkg, r );
	}

	internal static ReferenceSkeleton ReadReference( UnrealPackage pkg, ByteReader r )
	{
		var count = Count( r, 12 );
		var bones = new ReferenceSkeleton.Bone[count];
		for ( var i = 0; i < count; i++ )
		{
			var name = pkg.Name( r );
			var parent = r.I32();
			if ( i == 0 ? parent != -1 : parent < 0 || parent >= i )
				throw new InvalidDataException( $"{pkg.Path}: invalid parent {parent} for bone {name}" );
			bones[i] = new( name, parent, default );
		}

		if ( Count( r, 40 ) != count ) throw new InvalidDataException( $"{pkg.Path}: reference pose count differs from bone count" );
		for ( var i = 0; i < count; i++ )
		{
			var rotation = Unit( new( r.F32(), r.F32(), r.F32(), r.F32() ) );
			bones[i] = bones[i] with { BindPose = new( rotation, ReadVector( r ), ReadVector( r ) ) };
		}

		if ( Count( r, 12 ) != count ) throw new InvalidDataException( $"{pkg.Path}: reference name map count differs from bone count" );
		var names = new Dictionary<string, int>( count, StringComparer.OrdinalIgnoreCase );
		for ( var i = 0; i < count; i++ )
		{
			var name = pkg.Name( r );
			var index = r.I32();
			if ( (uint)index >= count || name != bones[index].Name || !names.TryAdd( name, index ) )
				throw new InvalidDataException( $"{pkg.Path}: invalid reference name map entry {name} ({index})" );
		}
		return new( bones, names );
	}

	internal static int Count( ByteReader r, int elementSize )
	{
		var count = r.I32();
		if ( count < 0 || (long)count * elementSize > r.Length - r.Position )
			throw new InvalidDataException( $"Invalid array count {count} at {r.Position - 4}" );
		return count;
	}

	internal static UeVector ReadVector( ByteReader r ) => Finite( new( r.F32(), r.F32(), r.F32() ) );

	internal static UeVector Finite( UeVector value )
	{
		if ( !float.IsFinite( value.X ) || !float.IsFinite( value.Y ) || !float.IsFinite( value.Z ) )
			throw new InvalidDataException( "Non-finite bone vector" );
		return value;
	}

	internal static UeQuat Unit( UeQuat value )
	{
		var lengthSquared = value.LengthSquared();
		if ( !float.IsFinite( lengthSquared ) || lengthSquared < 1e-8f )
			throw new InvalidDataException( "Invalid bone quaternion" );
		return UeQuat.Normalize( value );
	}

	internal static string SkeletonPath( UnrealPackage pkg, PropertyBag properties ) =>
		pkg.ImportPackagePath( properties.Get<ObjectRef>( "Skeleton" ).Index );
}
