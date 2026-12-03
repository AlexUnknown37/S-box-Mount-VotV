using System;
using Votv.Unreal;

namespace Votv.Caves;

internal readonly record struct CaveVector( float X, float Y, float Z )
{
	public static readonly CaveVector Up = new( 0, 0, 1 );
	public static CaveVector Read( float[] values, int i = 0 ) => new( values[i], values[i + 1], values[i + 2] );
	public float[] ToArray() => new[] { X, Y, Z };
	public void Write( float[] values, int i ) { values[i] = X; values[i + 1] = Y; values[i + 2] = Z; }
	public static CaveVector operator +( CaveVector a, CaveVector b ) => new( a.X + b.X, a.Y + b.Y, a.Z + b.Z );
	public static CaveVector operator -( CaveVector a, CaveVector b ) => new( a.X - b.X, a.Y - b.Y, a.Z - b.Z );
	public static CaveVector operator *( CaveVector v, float s ) => new( v.X * s, v.Y * s, v.Z * s );
	public float Dot( CaveVector v ) => X * v.X + Y * v.Y + Z * v.Z;
	public CaveVector Cross( CaveVector v ) => new( Y * v.Z - Z * v.Y, Z * v.X - X * v.Z, X * v.Y - Y * v.X );
	public float LengthSquared => Dot( this );
	public float Length => MathF.Sqrt( LengthSquared );
	public CaveVector Unit( CaveVector fallback ) => LengthSquared > 1e-12f ? this * (1f / Length) : fallback;
}

internal static class CaveTransform
{
	const float Degrees = 180f / MathF.PI;
	public static CaveVector Forward( UMatrix m ) => new( m.M00, m.M01, m.M02 );
	public static CaveVector Side( UMatrix m ) => new( m.M10, m.M11, m.M12 );
	public static CaveVector Position( UMatrix m ) => new( m.TX, m.TY, m.TZ );
	public static CaveVector Direction( UMatrix m, CaveVector v ) => Forward( m ) * v.X + Side( m ) * v.Y + new CaveVector( m.M20, m.M21, m.M22 ) * v.Z;
	public static UMatrix Rotation( float[] angles ) => FromTRS( default, angles, new( 1, 1, 1 ) );

	public static UMatrix FromTRS( CaveVector position, float[] angles, CaveVector scale )
	{
		var m = UMatrix.FromTRS( position.ToArray(), angles, scale.ToArray() );
		// Correct the roll sign in UMatrix's up axis so rolled junction transforms stay orthogonal.
		var pitch = angles[0] / Degrees;
		var yaw = angles[1] / Degrees;
		var roll = angles[2] / Degrees;
		m.M20 = (MathF.Sin( roll ) * MathF.Sin( yaw ) - MathF.Cos( roll ) * MathF.Sin( pitch ) * MathF.Cos( yaw )) * scale.Z;
		return m;
	}

	public static float[] Angles( CaveVector forward ) => new[]
	{
		MathF.Atan2( forward.Z, MathF.Sqrt( forward.X * forward.X + forward.Y * forward.Y ) ) * Degrees,
		MathF.Atan2( forward.Y, forward.X ) * Degrees,
		0f,
	};

	public static float[] Angles( UMatrix m )
	{
		var angles = Angles( Forward( m ) );
		var yaw = angles[1] / Degrees;
		var neutralSide = new CaveVector( -MathF.Sin( yaw ), MathF.Cos( yaw ), 0 );
		angles[2] = MathF.Atan2( neutralSide.Dot( new( m.M20, m.M21, m.M22 ) ), neutralSide.Dot( Side( m ) ) ) * Degrees;
		return angles;
	}
}

internal readonly struct CaveSpline
{
	readonly CaveVector _start, _end, _delta, _startTangent, _endTangent;
	readonly float _startScale, _endScale;

	public CaveSpline( CaveNode a, CaveNode b )
	{
		_start = CaveVector.Read( a.Position );
		_end = CaveVector.Read( b.Position );
		_delta = _end - _start;
		_startTangent = CaveTransform.Forward( CaveTransform.Rotation( a.Rotation ) ) * (a.TangentStrength * 500f);
		_endTangent = CaveTransform.Forward( CaveTransform.Rotation( b.Rotation ) ) * (b.TangentStrength * 500f);
		_startScale = a.Scale;
		_endScale = b.Scale;
	}

	public CaveVector Position( float t )
	{
		if ( t == 1f ) return _end;
		var t2 = t * t;
		return _start + _delta * (t2 * (3f - 2f * t)) + _startTangent * (t * (1f - t) * (1f - t))
			+ _endTangent * (t2 * (t - 1f));
	}

	public CaveVector Tangent( float t ) => _delta * (6f * t * (1f - t))
		+ _startTangent * ((1f - t) * (1f - 3f * t)) + _endTangent * (t * (3f * t - 2f));

	public float Scale( float t ) => (1f - t) * _startScale + t * _endScale;
}
