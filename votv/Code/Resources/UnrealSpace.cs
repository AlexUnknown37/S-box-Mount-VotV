using System;
using Votv.Unreal;

namespace Votv;

/// <summary>
/// Unreal (centimetres, left-handed, +Y right) to s&box (inches, right-handed, +Y left).
/// Mirroring Y flips triangle winding, which turns Unreal's front faces (clockwise from the viewer) into
/// s&box's (counter-clockwise), so indices stay as-is.
/// </summary>
static class UnrealSpace
{
	public const float Scale = 1f / 2.54f;

	public static Vector3 Point( float[] p, int i = 0, int stride = 3 ) => new( p[i * stride] * Scale, -p[i * stride + 1] * Scale, p[i * stride + 2] * Scale );
	public static Vector3 Direction( float[] d, int i = 0, int stride = 3 ) => new( d[i * stride], -d[i * stride + 1], d[i * stride + 2] );

	public static float[] Add( float[] a, float[] b ) => new[] { a[0] + b[0], a[1] + b[1], a[2] + b[2] };

	/// <summary>Rotates an Unreal-space vector by an FRotator (pitch, yaw, roll degrees), as FRotationMatrix does.</summary>
	public static float[] Rotate( float[] rotator, float[] v )
	{
		float p = rotator[0] * MathF.PI / 180, y = rotator[1] * MathF.PI / 180, r = rotator[2] * MathF.PI / 180;
		float sp = MathF.Sin( p ), cp = MathF.Cos( p ), sy = MathF.Sin( y ), cy = MathF.Cos( y ), sr = MathF.Sin( r ), cr = MathF.Cos( r );
		float[] ax = { cp * cy, cp * sy, sp };
		float[] ay = { sr * sp * cy - cr * sy, sr * sp * sy + cr * cy, -sr * cp };
		float[] az = { -(cr * sp * cy + sr * sy), cy * sr - cr * sp * sy, cr * cp };
		return new[]
		{
			v[0] * ax[0] + v[1] * ay[0] + v[2] * az[0],
			v[0] * ax[1] + v[1] * ay[1] + v[2] * az[1],
			v[0] * ax[2] + v[1] * ay[2] + v[2] * az[2],
		};
	}

	/// <summary>Builds an Unreal-space point transform from a tagged FTransform (Rotation quat, Translation, Scale3D).</summary>
	public static Func<float[], float[]> Transform( PropertyBag t )
	{
		if ( t is null ) return v => v;
		var q = t.Get<float[]>( "Rotation" ) ?? new[] { 0f, 0f, 0f, 1f };
		var tr = t.Get<float[]>( "Translation" ) ?? new float[3];
		var s = t.Get<float[]>( "Scale3D" ) ?? new[] { 1f, 1f, 1f };
		return v =>
		{
			float x = v[0] * s[0], y = v[1] * s[1], z = v[2] * s[2];
			// v' = v + 2w(q x v) + 2 q x (q x v)
			float cx = q[1] * z - q[2] * y, cy = q[2] * x - q[0] * z, cz = q[0] * y - q[1] * x;
			float ccx = q[1] * cz - q[2] * cy, ccy = q[2] * cx - q[0] * cz, ccz = q[0] * cy - q[1] * cx;
			return new[]
			{
				x + 2 * (q[3] * cx + ccx) + tr[0],
				y + 2 * (q[3] * cy + ccy) + tr[1],
				z + 2 * (q[3] * cz + ccz) + tr[2],
			};
		};
	}
}
