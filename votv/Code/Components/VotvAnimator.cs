using System;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvAnimator : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>Plays a mounted UE4.27 bone animation on a VotV skeletal mesh.</summary>
public sealed partial class VotvAnimator : Component
{
	const string DefaultMesh = "/Game/meshes/antibreather/antibreather_LOW_test";
	const string DefaultAnim = "/Game/meshes/antibreather/anim/antibreather_anim1_idle";

	[Property] public string MeshPath { get; set; }
	[Property] public string AnimPath { get; set; }
	/// <summary>Optional Unreal material path to override material slot 0 (e.g. Kerfur colour skins).</summary>
	[Property] public string MaterialOverride { get; set; }
	[Property] public bool Loop { get; set; } = true;
	[Property] public float PlaybackRate { get; set; } = 1f;
	[Property] public float BlendDuration { get; set; }

	/// <summary>Playback position in seconds.</summary>
	public float Time
	{
		get => _time;
		set { _time = float.IsFinite( value ) ? value : 0; _seek = true; _startAtEnd = false; }
	}

	public int BoneCount => _model?.Skeleton.Bones.Count ?? 0;
	public int FrameCount => _sequence?.FrameCount ?? 0;
	public float Duration => _sequence?.Duration ?? 0;

	VotvSkinnedModel _model;
	AnimSequenceData _sequence;
	AnimSequenceData.Track[] _tracks;
	string _loadedMesh, _loadedMaterial, _loadedAnimation;
	float _time;
	bool _seek = true;
	bool _startAtEnd;
	bool _needsUpdate = true;
	float _lastTime;
	Transform _lastTransform;
	BonePose[] _blendFrom;
	TimeSince _blendAge;
	float _lastBlend = 1;

	/// <summary>Transforms a bind-pose Unreal-cm point bound to <paramref name="boneName"/> into world space.</summary>
	public bool TryTransformBindPoint( string boneName, Vector3 unrealBindPos, out Transform worldTransform )
	{
		if ( _model is not null ) return _model.TryTransformBindPoint( boneName, unrealBindPos, out worldTransform );
		worldTransform = default;
		return false;
	}

	public void Play( string animPath, bool loop = true, float rate = 1f )
	{
		AnimPath = animPath;
		Loop = loop;
		PlaybackRate = rate;
		Time = 0;
		_startAtEnd = rate < 0;
		if ( _sequence is null ) _loadedAnimation = null;
	}

	protected override void OnUpdate()
	{
		if ( Sandbox.Mounting.Directory.Get( "votv" ) is not VotvMount { Pak: not null } mount ) return;
		if ( MeshPath != _loadedMesh || MaterialOverride != _loadedMaterial )
		{
			_loadedMesh = MeshPath;
			_loadedMaterial = MaterialOverride;
			_model?.Dispose();
			_model = null;
			_sequence = null;
			_tracks = null;
			_blendFrom = null;
			_lastBlend = 1;
			_loadedAnimation = null;
			if ( !string.IsNullOrWhiteSpace( MeshPath ) )
			{
				try
				{
					_model = new( Scene, mount, SkeletalMeshReader.ReadSkinned( Open( mount, MeshPath ) ), MaterialOverride );
					_needsUpdate = true;
				}
				catch ( Exception e ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( e, $"Could not load skeletal mesh {MeshPath}" ); }
			}
		}
		if ( _model is null ) return;
		if ( AnimPath != _loadedAnimation )
		{
			_loadedAnimation = AnimPath;
			if ( BlendDuration > 0 && _sequence is not null )
			{
				_blendFrom ??= new BonePose[BoneCount];
				for ( var i = 0; i < BoneCount; i++ )
				{
					var bind = _model.Skeleton.Bones[i].BindPose;
					var pose = _tracks[i] is { } track ? _sequence.Sample( track, _lastTime, bind ) : bind;
					_blendFrom[i] = _lastBlend < 1 ? VotvSkinnedModel.Blend( _blendFrom[i], pose, _lastBlend ) : pose;
				}
				_blendAge = 0;
			}
			_sequence = null;
			_tracks = null;
			_needsUpdate = true;
			if ( !string.IsNullOrWhiteSpace( AnimPath ) )
			{
				try { LoadAnimation( mount ); }
				catch ( Exception e ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( e, $"Could not load animation {AnimPath}" ); }
			}
			if ( !_seek ) _time = 0;
			_seek = true;
		}

		var duration = Duration;
		if ( _startAtEnd ) _time = duration;
		_startAtEnd = false;
		if ( duration > 0 )
		{
			var next = _seek || !float.IsFinite( PlaybackRate ) ? _time : _time + Sandbox.Time.Delta * PlaybackRate;
			if ( !float.IsFinite( next ) ) next = 0;
			_time = Loop && !(_seek && next == duration) ? next % duration : Math.Clamp( next, 0, duration );
			if ( _time < 0 ) _time += duration;
		}
		else _time = 0;

		_seek = false;
		var transform = WorldTransform;
		var blend = _blendFrom is not null && BlendDuration > 0 ? Math.Clamp( (float)_blendAge / BlendDuration, 0, 1 ) : 1;
		blend = blend * blend * (3 - 2 * blend);
		if ( !_needsUpdate && _time == _lastTime && transform == _lastTransform && blend == _lastBlend ) return;
		_model.Update( transform, _sequence, _tracks, _time, _blendFrom, blend );
		_lastBlend = blend;
		_lastTime = _time;
		_lastTransform = transform;
		_needsUpdate = false;
	}

	void LoadAnimation( VotvMount mount )
	{
		var sequence = AnimSequenceReader.Read( Open( mount, AnimPath ) );
		if ( sequence.AdditiveType is not (null or "AAT_None" or "EAdditiveAnimationType::AAT_None") )
			throw new InvalidDataException( "An additive animation requires a base pose" );
		var tracks = new AnimSequenceData.Track[BoneCount];
		if ( sequence.Tracks.Count != 0 )
		{
			var source = SkeletonReader.Read( Open( mount, sequence.SkeletonPath ) );
			var matches = 0;
			foreach ( var track in sequence.Tracks )
			{
				if ( (uint)track.SkeletonBoneIndex >= source.Bones.Count ) throw new InvalidDataException( "Animation track exceeds its skeleton" );
				var bone = source.Bones[track.SkeletonBoneIndex];
				if ( !_model.Skeleton.NameToIndex.TryGetValue( bone.Name, out var target ) ) continue;
				var targetParent = _model.Skeleton.Bones[target].ParentIndex;
				var sourceParent = bone.ParentIndex;
				if ( (sourceParent < 0) != (targetParent < 0) ||
					(sourceParent >= 0 && !string.Equals( source.Bones[sourceParent].Name, _model.Skeleton.Bones[targetParent].Name, StringComparison.OrdinalIgnoreCase )) )
					continue;
				tracks[target] = track;
				matches++;
			}
			if ( matches == 0 ) throw new InvalidDataException( "Animation tracks do not match the mesh skeleton" );
		}
		_tracks = tracks;
		_sequence = sequence;
	}

	static UnrealPackage Open( VotvMount mount, string objectPath )
	{
		var dot = objectPath?.LastIndexOf( '.' ) ?? -1;
		if ( dot >= 0 && dot > objectPath.LastIndexOf( '/' ) ) objectPath = objectPath[..dot];
		var path = VotvMount.ToPakPath( objectPath ) ?? throw new InvalidDataException( $"Invalid Unreal package path {objectPath}" );
		return mount.Open( path );
	}

	protected override void OnDisabled()
	{
		_model?.Hide();
		_needsUpdate = true;
	}

	protected override void OnDestroy()
	{
		_model?.Dispose();
		_model = null;
	}

	[ConCmd( "votv_anim_test" )]
	public static void SpawnTest( string meshPath = DefaultMesh, string animPath = DefaultAnim )
	{
		var scene = Game.ActiveScene;
		var player = scene?.GetAllComponents<PlayerController>().FirstOrDefault( p => p.IsValid() && p.Active && !p.IsProxy );
		if ( !player.IsValid() )
		{
			Sandbox.Internal.GlobalGameNamespace.Log.Warning( "votv_anim_test: no local player" );
			return;
		}
		var eye = player.EyeTransform;
		var forward = eye.Forward.WithZ( 0 ).Normal;
		if ( forward.LengthSquared < 0.01f ) forward = player.WorldRotation.Forward.WithZ( 0 ).Normal;
		var point = eye.Position + forward * 110;
		var ground = scene.Trace.Ray( point, point + Vector3.Down * 400 ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
		var go = new GameObject( false, "VotV Animation Test" ) { NetworkMode = NetworkMode.Never };
		go.WorldPosition = ground.Hit ? ground.HitPosition : point;
		go.WorldRotation = Rotation.FromYaw( eye.Rotation.Yaw() + 180 );
		var animator = go.AddComponent<VotvAnimator>();
		animator.MeshPath = meshPath;
		animator.AnimPath = animPath;
		go.Enabled = true;
	}
}
