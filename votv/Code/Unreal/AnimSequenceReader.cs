using System;
using System.Collections.Generic;
using System.IO;
using UeQuat = System.Numerics.Quaternion;
using UeVector = System.Numerics.Vector3;

namespace Votv.Unreal;

public enum AnimKeyEncoding : byte { ConstantKeyLerp, VariableKeyLerp, PerTrackCompression }
public enum AnimCompressionFormat : byte { None, Float96NoW, Fixed48NoW, IntervalFixed32NoW, Fixed32NoW, Float32NoW, Identity }

/// <summary>A cooked sequence of parent-relative bone transforms. Track indices address the USkeleton asset.</summary>
public sealed record AnimSequenceData(
	int FrameCount, float Duration, string SkeletonPath, IReadOnlyList<AnimSequenceData.Track> Tracks,
	AnimKeyEncoding KeyEncoding, AnimCompressionFormat TranslationFormat, AnimCompressionFormat RotationFormat, AnimCompressionFormat ScaleFormat,
	bool StepInterpolation, string AdditiveType )
{
	public sealed record Track( int SkeletonBoneIndex, Keys<UeVector> Translation, Keys<UeQuat> Rotation, Keys<UeVector> Scale );

	public sealed record Keys<T>( T[] Values, ushort[] Frames )
	{
		internal (T First, T Second, float Alpha) At( float fraction, int frameCount )
		{
			if ( Values.Length == 1 ) return (Values[0], Values[0], 0);
			if ( Frames is null )
			{
				var key = fraction * (Values.Length - 1);
				var low = (int)key;
				return (Values[low], Values[Math.Min( low + 1, Values.Length - 1 )], key - low);
			}

			var frame = fraction * (frameCount - 1);
			if ( frame <= Frames[0] ) return (Values[0], Values[0], 0);
			if ( frame >= Frames[^1] ) return (Values[^1], Values[^1], 0);
			var first = 0;
			var last = Frames.Length - 1;
			while ( last - first > 1 )
			{
				var mid = (first + last) / 2;
				if ( Frames[mid] <= frame ) first = mid;
				else last = mid;
			}
			return (Values[first], Values[last], (frame - Frames[first]) / (Frames[last] - Frames[first]));
		}
	}

	public BonePose Sample( Track track, float seconds, BonePose fallback )
	{
		var fraction = Duration > 0 && float.IsFinite( seconds ) ? Math.Clamp( seconds / Duration, 0, 1 ) : 0;
		var translation = VectorAt( track.Translation, fallback.Translation, fraction );
		var scale = VectorAt( track.Scale, fallback.Scale, fraction );
		if ( track.Rotation is null ) return new( fallback.Rotation, translation, scale );
		var (a, b, alpha) = track.Rotation.At( fraction, FrameCount );
		// UE uses normalized, hemisphere-correct linear interpolation for compressed rotations.
		return new( StepInterpolation ? a : UeQuat.Lerp( a, b, alpha ), translation, scale );
	}

	UeVector VectorAt( Keys<UeVector> keys, UeVector fallback, float fraction )
	{
		if ( keys is null ) return fallback;
		var (a, b, alpha) = keys.At( fraction, FrameCount );
		return StepInterpolation ? a : UeVector.Lerp( a, b, alpha );
	}
}

/// <summary>Reads UE4.27's cooked FUECompressedAnimData bone stream.</summary>
public static class AnimSequenceReader
{
	enum Channel { Translation, Rotation, Scale }

	public static AnimSequenceData Read( UnrealPackage pkg )
	{
		var export = pkg.FindExport( "AnimSequence" ) ?? throw new InvalidDataException( $"{pkg.Path}: no AnimSequence export" );
		var r = pkg.ExportReader( export );
		var properties = PropertyReader.ReadTagged( pkg, r );
		var frameCount = properties.Get<int>( "NumFrames" );
		var duration = properties.Get<float>( "SequenceLength" );
		if ( frameCount < 0 || !float.IsFinite( duration ) || duration < 0 )
			throw new InvalidDataException( $"{pkg.Path}: invalid sequence timing" );
		var skeleton = SkeletonReader.SkeletonPath( pkg, properties );
		var step = (properties.Get<string>( "Interpolation" ) ?? "").EndsWith( "Step", StringComparison.Ordinal );
		var additive = properties.Get<string>( "AdditiveAnimType" );

		PropertyReader.SkipObjectGuid( r );
		r.Skip( 16 ); // UAnimationAsset's SkeletonVirtualBoneGuid.
		if ( (r.U16() & 1) == 0 || !r.Bool32() ) throw new InvalidDataException( $"{pkg.Path}: no cooked animation stream" );
		r.Skip( 4 ); // CompressedRawDataSize
		// The native compressed map is authoritative. The similarly named tagged map describes the raw tracks.
		var map = Ints( r, SkeletonReader.Count( r, 4 ) );
		r.Skip( SkeletonReader.Count( r, 8 ) * 8 ); // CompressedCurveNames, FSmartName's serialized DisplayName.
		var size = r.I32();
		var payload = r.Bool32() ? pkg.ReadBulkData( r ) : r.Bytes( size );
		if ( payload?.Length != size ) throw new InvalidDataException( $"{pkg.Path}: invalid animation bulk payload" );
		var codec = r.FString();
		r.FString(); // Curve codec
		r.Skip( SkeletonReader.Count( r, 1 ) );
		if ( map.Length == 0 && size == 0 )
			return new( frameCount, duration, skeleton, Array.Empty<AnimSequenceData.Track>(), default, default, default, default, step, additive );
		if ( !codec.StartsWith( "AnimCompress_", StringComparison.Ordinal ) )
			throw new InvalidDataException( $"{pkg.Path}: unsupported bone codec {codec}" );

		if ( r.I32() != frameCount || frameCount == 0 ) throw new InvalidDataException( $"{pkg.Path}: invalid compressed frame count" );
		var encoding = (AnimKeyEncoding)r.U8();
		var translation = (AnimCompressionFormat)r.U8();
		var rotation = (AnimCompressionFormat)r.U8();
		var scale = (AnimCompressionFormat)r.U8();
		var streamSize = r.I32();
		var trackCount = r.I32();
		var scaleCount = r.I32();
		var scaleStride = r.I32();
		if ( r.Bool32() || encoding > AnimKeyEncoding.PerTrackCompression || translation > AnimCompressionFormat.Identity ||
			rotation > AnimCompressionFormat.Identity || scale > AnimCompressionFormat.Identity )
			throw new InvalidDataException( $"{pkg.Path}: unsupported compressed animation format" );

		var perTrack = encoding == AnimKeyEncoding.PerTrackCompression;
		var stride = perTrack ? 2 : 4;
		if ( trackCount != (long)map.Length * stride || streamSize < 0 || scaleCount < 0 ||
			(scaleCount != 0 && (scaleStride != stride / 2 || scaleCount != (long)map.Length * scaleStride)) ||
			(trackCount + (long)scaleCount) * 4 + streamSize != payload.Length )
			throw new InvalidDataException( $"{pkg.Path}: inconsistent animation offset tables" );

		var data = new ByteReader( payload );
		var offsets = Ints( data, trackCount );
		var scales = Ints( data, scaleCount );
		var keys = new ByteReader( data.Bytes( streamSize ) );
		var tracks = new AnimSequenceData.Track[map.Length];
		var seen = new HashSet<int>();
		for ( var i = 0; i < tracks.Length; i++ )
		{
			if ( map[i] < 0 || !seen.Add( map[i] ) ) throw new InvalidDataException( $"{pkg.Path}: invalid compressed track map" );
			var t = ReadChannel( keys, offsets, i * stride, encoding, frameCount, translation, Channel.Translation );
			var q = ReadChannel( keys, offsets, i * stride + stride / 2, encoding, frameCount, rotation, Channel.Rotation );
			var s = scaleCount == 0 ? default : ReadChannel( keys, scales, i * scaleStride, encoding, frameCount, scale, Channel.Scale );
			tracks[i] = new( map[i], t.Vectors, q.Rotations, s.Vectors );
		}
		return new( frameCount, duration, skeleton, tracks, encoding, translation, rotation, scale, step, additive );
	}

	static int[] Ints( ByteReader r, int count )
	{
		var values = new int[count];
		for ( var i = 0; i < count; i++ ) values[i] = r.I32();
		return values;
	}

	static (AnimSequenceData.Keys<UeVector> Vectors, AnimSequenceData.Keys<UeQuat> Rotations) ReadChannel(
		ByteReader r, int[] offsets, int index, AnimKeyEncoding encoding, int frames, AnimCompressionFormat format, Channel channel )
	{
		var perTrack = encoding == AnimKeyEncoding.PerTrackCompression;
		var isRotation = channel == Channel.Rotation;
		var offset = offsets[index];
		var count = perTrack ? 1 : offsets[index + 1];
		var mask = 7;
		var frameTable = encoding == AnimKeyEncoding.VariableKeyLerp;
		if ( offset < -1 || offset > r.Length || count < 0 || count > frames )
			throw new InvalidDataException( $"Invalid {channel} key offset/count {offset}/{count}" );
		if ( !perTrack && count == 0 ) return default;
		if ( offset == -1 )
			return isRotation ? (null, new( new[] { UeQuat.Identity }, null )) : (new( new[] { UeVector.Zero }, null ), null);

		r.Position = offset;
		if ( perTrack )
		{
			var header = r.U32();
			format = (AnimCompressionFormat)(header >> 28);
			mask = (int)(header >> 24) & 7;
			frameTable = (header & 0x08000000) != 0;
			count = (int)(header & 0x00FFFFFF);
			if ( count <= 0 || count > frames ) throw new InvalidDataException( $"Invalid {channel} per-track key count {count}" );
		}
		else if ( count == 1 )
		{
			format = AnimCompressionFormat.Float96NoW; // Single conventional keys always use three floats.
		}
		if ( format == AnimCompressionFormat.Identity )
			return isRotation ? (null, new( new[] { UeQuat.Identity }, null )) : (new( new[] { UeVector.Zero }, null ), null);

		var min = UeVector.Zero;
		var range = UeVector.Zero;
		if ( format == AnimCompressionFormat.IntervalFixed32NoW )
		{
			if ( perTrack )
			{
				for ( var axis = 0; axis < 3; axis++ )
				{
					if ( (mask & (1 << axis)) == 0 ) continue;
					min[axis] = r.F32();
					range[axis] = r.F32();
				}
			}
			else
			{
				min = SkeletonReader.ReadVector( r );
				range = SkeletonReader.ReadVector( r );
			}
		}
		if ( count > (r.Length - r.Position) / 2 ) throw new InvalidDataException( $"Truncated {channel} key stream" );
		var vectors = isRotation ? null : new UeVector[count];
		var rotations = isRotation ? new UeQuat[count] : null;
		for ( var i = 0; i < count; i++ )
		{
			var xyz = ReadKey( r, format, mask, isRotation, perTrack, min, range );
			if ( !isRotation ) vectors[i] = SkeletonReader.Finite( xyz );
			else
			{
				var w = format == AnimCompressionFormat.None ? r.F32() : MathF.Sqrt( MathF.Max( 0, 1 - xyz.LengthSquared() ) );
				rotations[i] = SkeletonReader.Unit( new( xyz, w ) );
			}
		}

		ushort[] times = null;
		if ( frameTable && count > 1 )
		{
			r.Skip( (-r.Position) & 3 );
			times = new ushort[count];
			for ( var i = 0; i < count; i++ )
			{
				times[i] = frames <= 255 ? r.U8() : r.U16();
				if ( times[i] >= frames || (i > 0 && times[i] <= times[i - 1]) )
					throw new InvalidDataException( $"Invalid {channel} key frame {times[i]}" );
			}
		}
		return isRotation ? (null, new( rotations, times )) : (new( vectors, times ), null);
	}

	static UeVector ReadKey( ByteReader r, AnimCompressionFormat format, int mask, bool rotation, bool perTrack, UeVector min, UeVector range )
	{
		switch ( format )
		{
			case AnimCompressionFormat.None:
			case AnimCompressionFormat.Float96NoW:
				if ( rotation || mask == 0 || format == AnimCompressionFormat.None ) return SkeletonReader.ReadVector( r );
				return new( (mask & 1) != 0 ? r.F32() : 0, (mask & 2) != 0 ? r.F32() : 0, (mask & 4) != 0 ? r.F32() : 0 );
			case AnimCompressionFormat.Fixed48NoW:
				if ( mask == 0 ) mask = 7;
				var xyz = UeVector.Zero;
				for ( var axis = 0; axis < 3; axis++ )
				{
					if ( (mask & (1 << axis)) == 0 ) continue;
					var value = r.U16();
					xyz[axis] = rotation ? (value - 32767) / 32767f : perTrack ? value - 255 : (value - 32767) * (128f / 32767);
				}
				return xyz;
			case AnimCompressionFormat.Fixed32NoW when rotation:
			case AnimCompressionFormat.IntervalFixed32NoW:
				var packed = r.U32();
				var unit = rotation
					? new UeVector( ((int)(packed >> 21) - 1023) / 1023f, ((int)(packed >> 10 & 2047) - 1023) / 1023f, ((int)(packed & 1023) - 511) / 511f )
					: new UeVector( ((int)(packed & 1023) - 511) / 511f, ((int)(packed >> 10 & 2047) - 1023) / 1023f, ((int)(packed >> 21) - 1023) / 1023f );
				return format == AnimCompressionFormat.IntervalFixed32NoW ? min + unit * range : unit;
			case AnimCompressionFormat.Float32NoW when rotation:
				var floating = r.U32();
				return new( PackedFloat( floating >> 21, 7 ), PackedFloat( floating >> 10 & 2047, 7 ), PackedFloat( floating & 1023, 6 ) );
			default:
				throw new InvalidDataException( $"Unsupported {(rotation ? "rotation" : "vector")} compression format {format}" );
		}
	}

	static float PackedFloat( uint value, int mantissaBits )
	{
		if ( value == 0 ) return 0;
		var sign = value >> (mantissaBits + 3);
		var exponent = (value >> mantissaBits & 7) + 123; // Three exponent bits, UE's minimum exponent is -4.
		var mantissa = value & ((1u << mantissaBits) - 1);
		return BitConverter.Int32BitsToSingle( (int)((sign << 31) | (exponent << 23) | (mantissa << (23 - mantissaBits))) );
	}
}
