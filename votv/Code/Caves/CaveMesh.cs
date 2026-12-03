using System;
using System.Collections.Generic;
using Votv.Unreal;

namespace Votv.Caves;

public static class CaveMesh
{
	const string MeshFolder = "/Game/meshes/caves/";
	const string Seam = MeshFolder + "2/caveSplineSeam";
	static readonly UMatrix[] Arrows =
	{
		Local( 250, -250, -90 ),
		Local( 500, 0, 0 ),
		Local( 250, 250, 90 ),
	};

	/// <summary>Deform the straight tunnel and its shading basis into Unreal world space.</summary>
	public static MeshData BendSegment( MeshData straight, CaveNode a, CaveNode b )
	{
		var result = new MeshData
		{
			VertexCount = straight.VertexCount, Positions = new float[straight.VertexCount * 3],
			Normals = new float[straight.VertexCount * 3],
			Tangents = straight.Tangents is null ? null : new float[straight.VertexCount * 4],
			UVs = straight.UVs, Indices = straight.Indices, UVChannels = straight.UVChannels,
			Colors = straight.Colors, Sections = straight.Sections, Materials = straight.Materials,
		};
		if ( straight.VertexCount == 0 ) return result;

		var input = straight.Positions;
		var minX = input[0];
		var maxX = input[0];
		for ( var i = 1; i < straight.VertexCount; i++ )
		{
			minX = MathF.Min( minX, input[3 * i] );
			maxX = MathF.Max( maxX, input[3 * i] );
		}
		var span = maxX - minX;
		var spline = new CaveSpline( a, b );
		var start = CaveTransform.Rotation( a.Rotation );
		var end = CaveTransform.Rotation( b.Rotation );
		var chord = (CaveVector.Read( b.Position ) - CaveVector.Read( a.Position )).Unit( CaveTransform.Forward( start ) );
		var local = CaveTransform.Rotation( CaveTransform.Angles( chord ) );
		var localUp = Up( local );
		var localSide = CaveTransform.Side( local );
		var startTwist = Twist( start, localUp, localSide );
		var endTwist = Twist( end, localUp, localSide );
		var twistSpan = MathF.IEEERemainder( endTwist - startTwist, 2f * MathF.PI );

		for ( var i = 0; i < straight.VertexCount; i++ )
		{
			var xyz = i * 3;
			var vertex = CaveVector.Read( input, xyz );
			var t = span > 0f ? (vertex.X - minX) / span : 0f;
			var f = spline.Tangent( t ).Unit( chord );
			CaveVector side;
			// Use the same pose on both rims of a shared node, regardless of each edge's look-at frame.
			if ( t == 0f ) { f = CaveTransform.Forward( start ); side = CaveTransform.Side( start ); }
			else if ( t == 1f ) { f = CaveTransform.Forward( end ); side = CaveTransform.Side( end ); }
			else
			{
				var untwisted = SplineSide( f, localUp, localSide );
				var twist = startTwist + twistSpan * t;
				side = untwisted * MathF.Cos( twist ) + f.Cross( untwisted ) * MathF.Sin( twist );
			}
			var up = f.Cross( side );
			(spline.Position( t ) + (side * vertex.Y + up * vertex.Z) * spline.Scale( t )).Write( result.Positions, xyz );
			if ( straight.Normals is not null )
				Rotate( CaveVector.Read( straight.Normals, xyz ), f, side, up ).Write( result.Normals, xyz );
			if ( straight.Tangents is not null )
			{
				var xyzw = i * 4;
				Rotate( CaveVector.Read( straight.Tangents, xyzw ), f, side, up ).Write( result.Tangents, xyzw );
				result.Tangents[xyzw + 3] = straight.Tangents[xyzw + 3];
			}
		}
		if ( straight.Normals is null ) RecomputeNormals( result );
		return result;
	}

	public static List<(string Mesh, UMatrix Transform)> Parts( CaveNode node )
	{
		var parts = new List<(string Mesh, UMatrix Transform)>();
		var world = NodeTransform( node );
		switch ( node.Kind )
		{
			case CaveNodeKind.Split:
				parts.Add( (MeshFolder + "caveSegment_cross", Local( 250, 0, 0, 1.25f ).Then( world )) );
				parts.Add( (MeshFolder + "3/newCaveSegment1_cross", world) );
				parts.Add( (Seam, world) );
				foreach ( var arrow in Arrows ) parts.Add( (Seam, arrow.Then( world )) );
				break;
			case CaveNodeKind.Cap:
				parts.Add( (MeshFolder + "caveSegment_deadend", Local( 100, 0, 0 ).Then( world )) );
				break;
			case CaveNodeKind.Point when !node.NoSeam && node.Next >= 0:
				var seam = CaveTransform.FromTRS( new( 0, 0, 5 ), new float[3], new( 1, 1.15f, 1.15f ) );
				parts.Add( (Seam, seam.Then( world )) );
				break;
		}
		return parts;
	}

	internal static UMatrix NodeTransform( CaveNode node ) => CaveTransform.FromTRS( CaveVector.Read( node.Position ), node.Rotation, new( node.Scale, node.Scale, node.Scale ) );
	internal static UMatrix SplitArrow( int i ) => Arrows[i];
	static UMatrix Local( float x, float y, float yaw, float scale = 1f ) => CaveTransform.FromTRS( new( x, y, 0 ), new[] { 0f, yaw, 0f }, new( scale, scale, scale ) );
	static CaveVector Up( UMatrix m ) => new( m.M20, m.M21, m.M22 );
	static CaveVector Rotate( CaveVector input, CaveVector f, CaveVector side, CaveVector up ) => f * input.X + side * input.Y + up * input.Z;
	static CaveVector SplineSide( CaveVector f, CaveVector up, CaveVector side ) => up.Cross( f ).Unit( (side - f * f.Dot( side )).Unit( side ) );

	static float Twist( UMatrix endpoint, CaveVector localUp, CaveVector localSide )
	{
		var f = CaveTransform.Forward( endpoint );
		var side = SplineSide( f, localUp, localSide );
		var target = CaveTransform.Side( endpoint );
		return MathF.Atan2( f.Cross( side ).Dot( target ), side.Dot( target ) );
	}

	static void RecomputeNormals( MeshData mesh )
	{
		for ( var i = 0; i < mesh.Indices.Length; i += 3 )
		{
			var a = mesh.Indices[i] * 3;
			var b = mesh.Indices[i + 1] * 3;
			var c = mesh.Indices[i + 2] * 3;
			var p = CaveVector.Read( mesh.Positions, a );
			var normal = (CaveVector.Read( mesh.Positions, c ) - p).Cross( CaveVector.Read( mesh.Positions, b ) - p );
			(normal + CaveVector.Read( mesh.Normals, a )).Write( mesh.Normals, a );
			(normal + CaveVector.Read( mesh.Normals, b )).Write( mesh.Normals, b );
			(normal + CaveVector.Read( mesh.Normals, c )).Write( mesh.Normals, c );
		}
		for ( var i = 0; i < mesh.Normals.Length; i += 3 )
			CaveVector.Read( mesh.Normals, i ).Unit( default ).Write( mesh.Normals, i );
	}
}
