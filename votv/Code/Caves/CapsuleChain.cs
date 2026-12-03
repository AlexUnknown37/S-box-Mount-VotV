using System;

namespace Votv.Caves;

internal sealed class CapsuleChain
{
	readonly Capsule[] _capsules;
	public int Start { get; }
	public int End { get; }

	public CapsuleChain( CaveNode start, CaveNode end )
	{
		Start = start.Id;
		End = end.Id;
		var spline = new CaveSpline( start, end );
		var a = spline.Position( 0 );
		var length = 0f;
		for ( var i = 1; i <= 32; i++ )
		{
			var b = spline.Position( i / 32f );
			length += (b - a).Length;
			a = b;
		}
		_capsules = new Capsule[Math.Max( 2, (int)(length / 2000f) )];
		a = spline.Position( 0 );
		for ( var i = 0; i < _capsules.Length; i++ )
		{
			var b = spline.Position( (i + 1f) / _capsules.Length );
			var radius = 200f * spline.Scale( (i + 0.5f) / _capsules.Length );
			var chord = b - a;
			var center = a + chord * 0.5f;
			// Capsule height includes the hemispheres. Short chords clamp to a sphere.
			var halfAxis = chord.Unit( default ) * MathF.Max( chord.Length * 0.5f - 25f - radius, 0f );
			_capsules[i] = new Capsule( center - halfAxis, center + halfAxis, radius );
			a = b;
		}
	}

	public bool Overlaps( CapsuleChain other )
	{
		foreach ( var a in _capsules )
			foreach ( var b in other._capsules )
			{
				var radius = a.Radius + b.Radius;
				if ( DistanceSquared( a, b ) < radius * radius ) return true;
			}
		return false;
	}

	readonly record struct Capsule( CaveVector A, CaveVector B, float Radius );

	static float DistanceSquared( Capsule a, Capsule b )
	{
		const float epsilon = 1e-6f;
		var u = a.B - a.A;
		var v = b.B - b.A;
		var w = a.A - b.A;
		var uu = u.LengthSquared;
		var vv = v.LengthSquared;
		var vw = v.Dot( w );
		var s = 0f;
		var t = 0f;
		if ( uu <= epsilon )
		{
			if ( vv > epsilon ) t = ClampUnit( vw / vv );
		}
		else
		{
			var uw = u.Dot( w );
			if ( vv <= epsilon ) s = ClampUnit( -uw / uu );
			else
			{
				var uv = u.Dot( v );
				var determinant = uu * vv - uv * uv;
				if ( determinant > epsilon ) s = ClampUnit( (uv * vw - uw * vv) / determinant );
				var projected = (uv * s + vw) / vv;
				t = ClampUnit( projected );
				if ( t != projected ) s = ClampUnit( (uv * t - uw) / uu );
			}
		}
		return (w + u * s - v * t).LengthSquared;
	}

	static float ClampUnit( float value ) => Math.Clamp( value, 0f, 1f );
}
