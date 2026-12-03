using System;
using System.Linq;
using Votv.Unreal;
using UeMatrix = System.Numerics.Matrix4x4;
using UeQuat = System.Numerics.Quaternion;
using UeVector = System.Numerics.Vector3;

namespace Votv;

/// <summary>CPU skinning with an owned dynamic vertex buffer and one shared index buffer.</summary>
internal sealed class VotvSkinnedModel : IDisposable
{
	readonly SkinnedMeshData _mesh;
	readonly (MeshData.Section Section, Material Material, bool Translucent)[] _draws;
	readonly Vertex[] _vertices;
	readonly BonePose[] _componentPose;
	readonly UeMatrix[] _inverseBind, _skin, _normals;
	readonly object _renderLock = new();
	SceneCustomObject _object;
	GpuBuffer<Vertex> _vertexBuffer;
	GpuBuffer<int> _indexBuffer;
	bool _hasPose;

	public ReferenceSkeleton Skeleton => _mesh.Skeleton;

	public VotvSkinnedModel( Scene scene, VotvMount mount, SkinnedMeshData mesh, string materialOverride = null )
	{
		_mesh = mesh;
		var geometry = mesh.Geometry;
		_vertices = new Vertex[geometry.VertexCount];
		for ( var i = 0; i < _vertices.Length; i++ )
		{
			_vertices[i].TexCoord0 = new Vector4( geometry.UVs[i * 2], geometry.UVs[i * 2 + 1], 0, 0 );
			_vertices[i].Color = Color32.White;
		}
		var overrideUrl = string.IsNullOrWhiteSpace( materialOverride ) ? null : mount.MountUrl( materialOverride, ".vmat" );
		var overrideMat = overrideUrl is null ? null : Material.Load( overrideUrl );
		if ( overrideMat is { IsError: true } ) overrideMat = null;
		_draws = geometry.Sections.Where( s => s.NumTriangles > 0 ).Select( s =>
		{
			var material = s.MaterialIndex == 0 ? overrideMat : null;
			if ( material is null )
			{
				var slot = geometry.Materials.FirstOrDefault( m => m.MaterialIndex == s.MaterialIndex );
				var url = mount.MountUrl( slot?.MaterialPackage, ".vmat" );
				material = url is null ? null : Material.Load( url );
			}
			material = material is { IsError: false } ? material : Material.Load( "materials/default.vmat" );
			return (s, material, material.Flags.IsTranslucent);
		} ).ToArray();

		var count = Skeleton.Bones.Count;
		_componentPose = new BonePose[count];
		_inverseBind = new UeMatrix[count];
		_skin = new UeMatrix[count];
		_normals = new UeMatrix[count];
		for ( var i = 0; i < count; i++ )
		{
			SetComponentPose( i, Skeleton.Bones[i].BindPose );
			if ( !UeMatrix.Invert( Matrix( _componentPose[i] ), out _inverseBind[i] ) )
				throw new InvalidDataException( $"Singular bind transform for {Skeleton.Bones[i].Name}" );
		}

		try
		{
			_vertexBuffer = new( geometry.VertexCount, GpuBuffer.UsageFlags.Vertex );
			_indexBuffer = new( geometry.Indices.Length, GpuBuffer.UsageFlags.Index );
			_indexBuffer.SetData( geometry.Indices.AsSpan() );
			_object = new( scene.SceneWorld ) { RenderOverride = Render, RenderingEnabled = false };
			_object.Flags.IsOpaque = _draws.Any( d => !d.Translucent );
			_object.Flags.IsTranslucent = _draws.Any( d => d.Translucent );
			_object.Flags.CastShadows = _object.Flags.IsOpaque;
			_object.Flags.WantsPrePass = _object.Flags.IsOpaque;
		}
		catch
		{
			Dispose();
			throw;
		}
	}

	public void Update( Transform world, AnimSequenceData sequence, AnimSequenceData.Track[] tracks, float seconds, BonePose[] blendFrom, float blend )
	{
		var rotation = world.Rotation;
		var placement = UeMatrix.CreateScale( ToNumerics( world.Scale ) )
			* UeMatrix.CreateFromQuaternion( new UeQuat( rotation.x, rotation.y, rotation.z, rotation.w ) )
			* UeMatrix.CreateTranslation( ToNumerics( world.Position ) );
		var unrealToWorld = UeMatrix.CreateScale( UnrealSpace.Scale, -UnrealSpace.Scale, UnrealSpace.Scale ) * placement;
		for ( var i = 0; i < _skin.Length; i++ )
		{
			var bind = Skeleton.Bones[i].BindPose;
			var track = tracks?[i];
			var pose = track is null ? bind : sequence.Sample( track, seconds, bind );
			SetComponentPose( i, blendFrom is not null && blend < 1 ? Blend( blendFrom[i], pose, blend ) : pose );
			_skin[i] = _inverseBind[i] * Matrix( _componentPose[i] ) * unrealToWorld;
			_normals[i] = UeMatrix.Invert( _skin[i], out var inverse ) ? UeMatrix.Transpose( inverse ) : _skin[i];
		}

		var geometry = _mesh.Geometry;
		var mins = new UeVector( float.PositiveInfinity );
		var maxs = new UeVector( float.NegativeInfinity );
		for ( var i = 0; i < _vertices.Length; i++ )
		{
			var point = VectorAt( geometry.Positions, i * 3 );
			var normal = VectorAt( geometry.Normals, i * 3 );
			var tangent = VectorAt( geometry.Tangents, i * 4 );
			var p = UeVector.Zero;
			var n = UeVector.Zero;
			var t = UeVector.Zero;
			foreach ( var (bone, weight) in _mesh.Weights[i] )
			{
				p += UeVector.Transform( point, _skin[bone] ) * weight;
				n += UeVector.TransformNormal( normal, _normals[bone] ) * weight;
				t += UeVector.TransformNormal( tangent, _skin[bone] ) * weight;
			}
			mins = UeVector.Min( mins, p );
			maxs = UeVector.Max( maxs, p );
			var unitNormal = ToSandbox( n ).Normal;
			var unitTangent = (ToSandbox( t ) - unitNormal * UeVector.Dot( ToNumerics( unitNormal ), t )).Normal;
			_vertices[i].Position = ToSandbox( p );
			_vertices[i].Normal = unitNormal;
			_vertices[i].Tangent = new Vector4( unitTangent, geometry.Tangents[i * 4 + 3] );
		}
		lock ( _renderLock ) _vertexBuffer.SetData( _vertices.AsSpan() );
		_hasPose = true;
		_object.Bounds = VotvModel.Pad( new BBox( ToSandbox( mins ), ToSandbox( maxs ) ) );
		_object.RenderingEnabled = true;
	}

	/// <summary>Transforms a bind-pose Unreal-cm point and (+Y forward, +Z up) orientation bound to <paramref name="boneName"/> into world space.</summary>
	public bool TryTransformBindPoint( string boneName, Vector3 unrealBindPos, out Transform worldTransform )
	{
		worldTransform = default;
		if ( !_hasPose || string.IsNullOrEmpty( boneName ) || !Skeleton.NameToIndex.TryGetValue( boneName, out var index ) )
			return false;
		var skin = _skin[index];
		var pos = ToSandbox( UeVector.Transform( ToNumerics( unrealBindPos ), skin ) );
		var fwd = ToSandbox( UeVector.TransformNormal( new UeVector( 0, 1, 0 ), skin ) ).Normal;
		var up = ToSandbox( UeVector.TransformNormal( new UeVector( 0, 0, 1 ), skin ) ).Normal;
		if ( fwd.LengthSquared < 0.001f || up.LengthSquared < 0.001f ) return false;
		worldTransform = new Transform( pos, Rotation.LookAt( fwd, up ) );
		return true;
	}

	internal static BonePose Blend( BonePose from, BonePose to, float fraction ) => new(
		UeQuat.Slerp( from.Rotation, to.Rotation, fraction ),
		UeVector.Lerp( from.Translation, to.Translation, fraction ),
		UeVector.Lerp( from.Scale, to.Scale, fraction ) );

	void SetComponentPose( int index, BonePose local )
	{
		var parent = Skeleton.Bones[index].ParentIndex;
		if ( parent < 0 )
		{
			_componentPose[index] = local;
			return;
		}
		var above = _componentPose[parent];
		_componentPose[index] = new(
			UeQuat.Normalize( above.Rotation * local.Rotation ),
			UeVector.Transform( local.Translation * above.Scale, above.Rotation ) + above.Translation,
			local.Scale * above.Scale );
	}

	static UeMatrix Matrix( BonePose pose ) => UeMatrix.CreateScale( pose.Scale )
		* UeMatrix.CreateFromQuaternion( pose.Rotation ) * UeMatrix.CreateTranslation( pose.Translation );

	static UeVector VectorAt( float[] values, int i ) => new( values[i], values[i + 1], values[i + 2] );
	static Vector3 ToSandbox( UeVector v ) => new( v.X, v.Y, v.Z );
	static UeVector ToNumerics( Vector3 v ) => new( v.x, v.y, v.z );

	void Render( SceneObject obj )
	{
		lock ( _renderLock )
		{
			if ( _vertexBuffer is null ) return;
			Graphics.SetupLighting( obj );
			var translucentPass = Graphics.LayerType == SceneLayerType.Translucent;
			foreach ( var (section, material, translucent) in _draws )
				if ( translucent == translucentPass )
					Graphics.Draw( _vertexBuffer, _indexBuffer, material, section.FirstIndex, section.NumTriangles * 3 );
		}
	}

	public void Hide()
	{
		if ( _object.IsValid() ) _object.RenderingEnabled = false;
	}

	public void Dispose()
	{
		if ( _object.IsValid() )
		{
			_object.RenderOverride = null;
			_object.Delete();
		}
		_object = null;
		lock ( _renderLock )
		{
			_vertexBuffer?.Dispose();
			_indexBuffer?.Dispose();
			_vertexBuffer = null;
			_indexBuffer = null;
		}
	}
}
