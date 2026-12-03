using System;

namespace Votv.Unreal;

/// <summary>
/// Bends a static mesh along a <see cref="WorldData.SplineMesh"/> as USplineMeshComponent does on the GPU
/// (UE4.27 SplineMeshComponent.cpp CalcSliceTransformAtSplineOffset), then applies the component's world transform.
/// </summary>
public static class SplineMeshDeformer
{
	/// <summary>Deformed world-space (Unreal cm) positions and normals, xyz per vertex, same order as the mesh's.</summary>
	public static (float[] Positions, float[] Normals) Deform( MeshData mesh, WorldData.SplineMesh s )
	{
		var axis = s.ForwardAxis;
		// Lateral axes in the order the slice frame scales them (ESplineMeshAxis: X -> (Y, Z), Y -> (Z, X), Z -> (X, Y))
		int a1 = axis == 0 ? 1 : axis == 1 ? 2 : 0, a2 = axis == 0 ? 2 : axis == 1 ? 0 : 1;
		float min = s.BoundaryMin, max = s.BoundaryMax;
		if ( min == max )
		{
			min = float.MaxValue; max = float.MinValue;
			for ( var i = 0; i < mesh.VertexCount; i++ ) { var v = mesh.Positions[i * 3 + axis]; min = MathF.Min( min, v ); max = MathF.Max( max, v ); }
		}
		var length = MathF.Max( max - min, 1e-4f );

		var positions = new float[mesh.VertexCount * 3];
		var normals = new float[mesh.VertexCount * 3];
		var t = s.Transform;
		for ( var i = 0; i < mesh.VertexCount; i++ )
		{
			var alpha = (mesh.Positions[i * 3 + axis] - min) / length;
			var (pos, dir, x, y, sx, sy) = Slice( s, alpha );
			float l1 = mesh.Positions[i * 3 + a1] * sx, l2 = mesh.Positions[i * 3 + a2] * sy;
			float px = pos.X + x.X * l1 + y.X * l2, py = pos.Y + x.Y * l1 + y.Y * l2, pz = pos.Z + x.Z * l1 + y.Z * l2;
			positions[i * 3] = px * t.M00 + py * t.M10 + pz * t.M20 + t.TX;
			positions[i * 3 + 1] = px * t.M01 + py * t.M11 + pz * t.M21 + t.TY;
			positions[i * 3 + 2] = px * t.M02 + py * t.M12 + pz * t.M22 + t.TZ;

			// Inverse-transpose of the slice scale for the normal; the component's scale is assumed uniform enough.
			float n0 = mesh.Normals[i * 3 + axis], n1 = mesh.Normals[i * 3 + a1] / MathF.Max( MathF.Abs( sx ), 1e-4f ) * MathF.Sign( sx == 0 ? 1 : sx ),
				n2 = mesh.Normals[i * 3 + a2] / MathF.Max( MathF.Abs( sy ), 1e-4f ) * MathF.Sign( sy == 0 ? 1 : sy );
			float nx = dir.X * n0 + x.X * n1 + y.X * n2, ny = dir.Y * n0 + x.Y * n1 + y.Y * n2, nz = dir.Z * n0 + x.Z * n1 + y.Z * n2;
			float wx = nx * t.M00 + ny * t.M10 + nz * t.M20, wy = nx * t.M01 + ny * t.M11 + nz * t.M21, wz = nx * t.M02 + ny * t.M12 + nz * t.M22;
			var len = MathF.Max( MathF.Sqrt( wx * wx + wy * wy + wz * wz ), 1e-8f );
			normals[i * 3] = wx / len; normals[i * 3 + 1] = wy / len; normals[i * 3 + 2] = wz / len;
		}
		return (positions, normals);
	}

	public readonly record struct V3( float X, float Y, float Z )
	{
		public static V3 operator +( V3 a, V3 b ) => new( a.X + b.X, a.Y + b.Y, a.Z + b.Z );
		public static V3 operator -( V3 a, V3 b ) => new( a.X - b.X, a.Y - b.Y, a.Z - b.Z );
		public static V3 operator *( V3 a, float s ) => new( a.X * s, a.Y * s, a.Z * s );
		public static V3 Cross( V3 a, V3 b ) => new( a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X );
		public V3 Normal { get { var l = MathF.Sqrt( X * X + Y * Y + Z * Z ); return l < 1e-8f ? new V3( 0, 0, 0 ) : this * (1 / l); } }
		public static V3 Of( float[] v ) => new( v[0], v[1], v[2] );
	}

	/// <summary>The slice frame at alpha: position, spline direction, the two rolled lateral axes and their scales.</summary>
	public static (V3 Pos, V3 Dir, V3 X, V3 Y, float SX, float SY) Slice( WorldData.SplineMesh s, float alpha )
	{
		var h = s.SmoothInterpRollScale ? alpha * alpha * (3 - 2 * alpha) : alpha;
		V3 p0 = V3.Of( s.StartPos ), t0 = V3.Of( s.StartTangent ), p1 = V3.Of( s.EndPos ), t1 = V3.Of( s.EndTangent );
		float a2 = alpha * alpha, a3 = a2 * alpha;
		var pos = p0 * (2 * a3 - 3 * a2 + 1) + t0 * (a3 - 2 * a2 + alpha) + t1 * (a3 - a2) + p1 * (-2 * a3 + 3 * a2);
		var dir = (p0 * (6 * a2 - 6 * alpha) + t0 * (3 * a2 - 4 * alpha + 1) + t1 * (3 * a2 - 2 * alpha) + p1 * (-6 * a2 + 6 * alpha)).Normal;
		var baseX = V3.Cross( V3.Of( s.UpDir ), dir ).Normal;
		var baseY = V3.Cross( dir, baseX ).Normal;
		pos = pos + baseX * Lerp( s.StartOffset[0], s.EndOffset[0], h ) + baseY * Lerp( s.StartOffset[1], s.EndOffset[1], h );
		var roll = Lerp( s.StartRoll, s.EndRoll, h );
		float c = MathF.Cos( roll ), sn = MathF.Sin( roll );
		var x = baseX * c - baseY * sn;
		var y = baseY * c + baseX * sn;
		return (pos, dir, x, y, Lerp( s.StartScale[0], s.EndScale[0], h ), Lerp( s.StartScale[1], s.EndScale[1], h ));
	}

	static float Lerp( float a, float b, float t ) => a + (b - a) * t;
}
