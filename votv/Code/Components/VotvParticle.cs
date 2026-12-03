using System;
using Votv.Unreal;
using Vec3 = System.Numerics.Vector3;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvParticle : Sandbox.Internal.IUpdateSubscriber { }
#endif

[Title( "VotV Particle" ), Category( "Voices of the Void" ), Icon( "auto_awesome" )]
public sealed partial class VotvParticle : Component
{
	[Property] public string AssetPath { get; set; }
	[Property] public bool AutoDestroy { get; set; } = true;
	[Property] public float Scale { get; set; } = 1f;

	Emitter[] _emitters;
	Texture _fallback;
	float _age;
	float _maxLifetime;
	bool _ownsObject;

	/// <summary>Creates a local effect in the supplied scene. A nonpositive maxLifetime disables the time limit.</summary>
	public static VotvParticle Spawn( Scene scene, string assetPath, Vector3 position, Rotation rotation = default, float scale = 1f, float maxLifetime = 10f )
	{
		if ( !scene.IsValid() || string.IsNullOrWhiteSpace( assetPath ) ) return null;
		var go = scene.CreateObject( false );
		go.Name = "VotV Particle";
		go.NetworkMode = NetworkMode.Never;
		go.Flags |= GameObjectFlags.NotSaved;
		go.WorldPosition = position;
		go.WorldRotation = rotation == default ? Rotation.Identity : rotation;
		var effect = go.AddComponent<VotvParticle>();
		effect.AssetPath = assetPath;
		effect.Scale = scale;
		effect._maxLifetime = maxLifetime;
		effect._ownsObject = true;
		go.Enabled = true;
		return effect;
	}

	[ConCmd( "votv_fx" )]
	public static void SpawnCommand( string assetPath )
	{
		var scene = Game.ActiveScene;
		if ( scene?.Camera is not { } camera || !camera.IsValid() ) return;
		Spawn( scene, assetPath, camera.WorldPosition + camera.WorldRotation.Forward * 120f, camera.WorldRotation );
	}

	protected override void OnEnabled()
	{
		if ( Scene.IsEditor ) return;
		_age = 0;
		var mount = Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount;
		var system = CascadeReader.TryRead( mount?.Pak, AssetPath );
		if ( system is null )
		{
			Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"Cascade particle package unavailable: {AssetPath}" );
			_emitters = Array.Empty<Emitter>();
			return;
		}

		var emitters = new List<Emitter>();
		foreach ( var template in system.Emitters )
		{
			// Beam, ribbon and mesh emitters require geometry other than sprite quads.
			if ( !template.Enabled || template.MaxDrawCount == 0 || template.TypeData is not (null or "ParticleModuleTypeDataGpu") ) continue;
			var material = template.Material;
			var additive = material?.BlendMode == "BLEND_Additive";
			var texture = LoadTexture( mount, additive ? material?.EmissiveTexture : material?.DiffuseTexture )
				?? LoadTexture( mount, additive ? material?.DiffuseTexture : material?.EmissiveTexture )
				?? (_fallback ??= MakeFallback());
			emitters.Add( new Emitter( Scene.SceneWorld, template, texture, additive ) );
		}
		_emitters = emitters.ToArray();
	}

	static Texture LoadTexture( VotvMount mount, string path ) =>
		path is not null && mount.MountUrl( path, ".vtex" ) is { } url
			&& Texture.Load( url, false ) is { IsValid: true, IsError: false } texture ? texture : null;

	static Texture MakeFallback()
	{
		const int size = 32;
		var pixels = new Color32[size * size];
		for ( var y = 0; y < size; y++ )
		for ( var x = 0; x < size; x++ )
		{
			var dx = (x + .5f) * (2f / size) - 1f;
			var dy = (y + .5f) * (2f / size) - 1f;
			var alpha = MathF.Max( 0, 1f - dx * dx - dy * dy );
			pixels[y * size + x] = new( 255, 255, 255, (byte)(255 * alpha * alpha) );
		}
		return Texture.Create( size, size ).WithData<Color32>( pixels ).WithMips().Finish();
	}

	protected override void OnUpdate()
	{
		if ( _emitters is null ) return;
		var elapsed = Time.Delta;
		_age += elapsed;
		if ( _maxLifetime > 0 && _age >= _maxLifetime )
		{
			Finish();
			return;
		}

		var active = false;
		var scale = float.IsFinite( Scale ) ? MathF.Abs( Scale ) * UnrealSpace.Scale : 0;
		var transform = WorldTransform;
		foreach ( var emitter in _emitters )
			active |= emitter.Tick( elapsed, transform, scale );
		if ( !active ) Finish();
	}

	void Finish()
	{
		if ( !AutoDestroy ) { Enabled = false; return; }
		if ( _ownsObject ) GameObject.Destroy();
		else Destroy();
	}

	protected override void OnDisabled() => Release();
	protected override void OnDestroy() => Release();

	void Release()
	{
		if ( _emitters is not null )
			foreach ( var emitter in _emitters ) emitter.Release();
		_emitters = null;
		_fallback?.Dispose();
		_fallback = null;
	}

	struct Particle
	{
		public Vector3 Position, Velocity, Acceleration, Size, DrawPosition, DrawVelocity;
		public Vec3 Color, Random;
		public float Age, Lifetime, Alpha, Angle, Spin;
	}

	sealed class Emitter : SceneCustomObject
	{
		readonly CascadeEmitter _data;
		readonly Material _material;
		readonly RenderAttributes _attributes = new();
		readonly Particle[] _particles;
		readonly Vertex[] _vertices;
		readonly float[] _depths;
		readonly int[] _order;
		readonly bool _additive;
		readonly bool _hasRate;
		readonly int _columns, _rows, _frames;
		readonly Vector2 _uvInset;
		readonly object _sync = new();

		int _count, _loop, _nextBurst;
		float _time, _duration, _delay, _delayRemaining, _carry, _scale;

		public Emitter( SceneWorld world, CascadeEmitter data, Texture texture, bool additive ) : base( world )
		{
			_data = data;
			_additive = additive;
			_hasRate = data.Rate.Max.X > 0 && data.RateScale.Max.X > 0;
			_material = Material.FromShader( "shaders/sprite.shader" );
			_attributes.Set( "BaseTexture", texture );
			_attributes.SetCombo( "D_BLEND", additive );
			Flags.IsOpaque = false;
			Flags.IsTranslucent = true;
			Flags.CastShadows = false;
			Flags.WantsPrePass = false;

			var peak = data.PeakParticles > 0 ? data.PeakParticles : 128;
			var capacity = Math.Clamp( peak * 2, 32, 4096 );
			_particles = new Particle[capacity];
			_vertices = new Vertex[capacity * 6];
			_depths = new float[capacity];
			_order = new int[capacity];

			_columns = data.SubImagesHorizontal;
			_rows = data.SubImagesVertical;
			_frames = _columns * _rows;
			if ( _frames == 1 && data.Material is { AtlasFrames: > 1 } atlas )
				(_columns, _rows, _frames) = (atlas.AtlasColumns, atlas.AtlasRows, atlas.AtlasFrames);
			if ( _frames > 1 )
				_uvInset = new( MathF.Min( .5f / texture.Width, .25f / _columns ), MathF.Min( .5f / texture.Height, .25f / _rows ) );
			_duration = ChooseDuration();
			_delay = _delayRemaining = MathF.Max( 0, Between( data.DelayLow, data.Delay ) );
			RenderingEnabled = false;
		}

		bool Emitting => (_data.Loops == 0 || _loop < _data.Loops)
			&& (_hasRate || _nextBurst < _data.Bursts.Count || (_duration > 0 && _data.Bursts.Count > 0));

		public void Release()
		{
			lock ( _sync )
			{
				_count = 0;
				_attributes.Clear();
			}
			Delete();
		}

		float ChooseDuration()
		{
			var duration = Between( _data.DurationLow, _data.Duration );
			return duration > 0 ? MathF.Max( .001f, duration ) : 0;
		}

		public bool Tick( float dt, Transform transform, float scale )
		{
			lock ( _sync )
			{
				_scale = scale;
				for ( var i = _count - 1; i >= 0; i-- )
				{
					ref var p = ref _particles[i];
					if ( p.Age + dt >= p.Lifetime )
					{
						p = _particles[--_count];
						continue;
					}
					Advance( ref p, dt, transform.Rotation );
				}

				Emit( dt, transform );
				var min = new Vector3( float.MaxValue );
				var max = new Vector3( float.MinValue );
				for ( var i = 0; i < _count; i++ )
				{
					ref var p = ref _particles[i];
					p.DrawPosition = _data.UseLocalSpace ? transform.Position + transform.Rotation * p.Position : p.Position;
					p.DrawVelocity = _data.UseLocalSpace ? transform.Rotation * p.DrawVelocity : p.DrawVelocity;
					var size = DrawSize( in p );
					var extent = new Vector3( size.Length * .5f );
					min = Vector3.Min( min, p.DrawPosition - extent );
					max = Vector3.Max( max, p.DrawPosition + extent );
				}
				if ( _count > 0 ) Bounds = new BBox( min, max );
				if ( RenderingEnabled != (_count > 0) ) RenderingEnabled = _count > 0;
				return Emitting || _count > 0;
			}
		}

		void Emit( float remaining, Transform transform )
		{
			while ( remaining > 0 && Emitting )
			{
				if ( _delayRemaining > 0 )
				{
					var delay = MathF.Min( _delayRemaining, remaining );
					_delayRemaining -= delay;
					remaining -= delay;
					if ( remaining <= 0 ) break;
				}

				var step = _duration > 0 ? MathF.Min( remaining, _duration - _time ) : remaining;
				var end = _time + step;

				while ( _nextBurst < _data.Bursts.Count )
				{
					var burst = _data.Bursts[_nextBurst];
					var when = MathF.Max( 0, burst.Time );
					if ( when > end ) break;
					_nextBurst++;
					var n = burst.Count;
					if ( burst.CountLow >= 0 && burst.CountLow < n )
						n = Random.Shared.Next( burst.CountLow, n + 1 );
					var total = MathF.Ceiling( n * _data.BurstScale.Sample( when, RandomVector() ).X );
					for ( var i = 0; i < total && _count < _particles.Length; i++ )
						Birth( when, remaining - MathF.Max( 0, when - _time ), transform );
				}

				if ( _hasRate )
				{
					var rate = _data.Rate.Sample( end, RandomVector() ).X * _data.RateScale.Sample( end, RandomVector() ).X;
					var wanted = _carry + MathF.Max( 0, rate ) * step;
					var count = MathF.Floor( wanted );
					for ( var i = 0; i < count && _count < _particles.Length; i++ )
					{
						var offset = Math.Clamp( (i + 1f - _carry) / rate, 0, step );
						Birth( _time + offset, remaining - offset, transform );
					}
					_carry = wanted - count;
				}

				remaining -= step;
				_time = end;
				if ( _duration == 0 )
				{
					if ( _data.Loops > 0 ) _loop = _data.Loops;
					break;
				}
				if ( _time < _duration ) break;
				_loop++;
				if ( !Emitting ) break;
				_time = 0;
				_nextBurst = 0;
				_delayRemaining = _data.DelayFirstLoopOnly ? 0 : _delay;
				if ( _data.RecalculateDuration ) _duration = ChooseDuration();
			}
		}

		void Birth( float time, float age, Transform transform )
		{
			var lifetime = _data.Lifetime.Sample( time, RandomVector() ).X;
			if ( lifetime <= 0 ) lifetime = float.PositiveInfinity;
			if ( lifetime <= age || float.IsNaN( lifetime ) ) return;

			var location = _data.StartLocation.Sample( time, RandomVector() );
			var velocity = _data.StartVelocity.Sample( time, RandomVector() );
			if ( _data.VelocityInWorldSpace )
				velocity = ToUnrealDirection( transform.Rotation.Inverse * ToDirection( velocity ) );
			if ( _data.Primitive is { } shape )
			{
				var offset = ShapeOffset( shape, time );
				location += shape.Offset.Sample( time, RandomVector() ) + offset;
				if ( shape.VelocityScale is { } speed )
				{
					if ( shape.Height is not null && shape.RadialVelocity )
						offset = WithHeight( offset, shape.HeightAxis, 0 );
					velocity += offset * speed.Sample( time, RandomVector() ).X;
				}
			}
			if ( location.LengthSquared() > 0 )
				velocity += Vec3.Normalize( location ) * _data.RadialVelocity.Sample( time, RandomVector() ).X;

			var p = new Particle
			{
				Lifetime = lifetime,
				Position = ToDirection( location ) * _scale,
				Velocity = ToDirection( velocity ) * _scale,
				Acceleration = ToDirection( _data.Acceleration.Sample( time, RandomVector() ) ) * _scale,
				Size = ToSize( _data.StartSize.Sample( time, RandomVector() ) ) * _scale,
				Color = _data.StartColor.Sample( time, RandomVector() ),
				Alpha = _data.StartAlpha.Sample( time, RandomVector() ).X,
				Angle = -_data.Rotation.Sample( time, RandomVector() ).X * MathF.Tau,
				Spin = -_data.RotationRate.Sample( time, RandomVector() ).X * MathF.Tau,
				Random = RandomVector()
			};
			if ( !_data.UseLocalSpace )
			{
				p.Position = transform.Position + transform.Rotation * p.Position;
				p.Velocity = transform.Rotation * p.Velocity;
				if ( !_data.AccelerationInWorldSpace ) p.Acceleration = transform.Rotation * p.Acceleration;
			}
			Advance( ref p, age, transform.Rotation );
			_particles[_count++] = p;
		}

		void Advance( ref Particle p, float dt, Rotation rotation )
		{
			p.Age += dt;
			var life = p.Age / p.Lifetime;
			var acceleration = p.Acceleration;
			if ( _data.UseLocalSpace && _data.AccelerationInWorldSpace ) acceleration = rotation.Inverse * acceleration;
			var extra = ToDirection( _data.AccelerationOverLife.Sample( life, p.Random ) ) * _scale;
			if ( !_data.UseLocalSpace && !_data.AccelerationOverLifeInWorldSpace ) extra = rotation * extra;
			if ( _data.UseLocalSpace && _data.AccelerationOverLifeInWorldSpace ) extra = rotation.Inverse * extra;
			p.Velocity += (acceleration + extra) * dt;
			p.Velocity *= MathF.Exp( -MathF.Max( 0, _data.Drag.Sample( life, p.Random ).X ) * dt );
			var velocity = p.Velocity;
			if ( _data.VelocityOverLife is { } overLife )
			{
				var value = overLife.Sample( life, p.Random );
				velocity = _data.AbsoluteVelocityOverLife
					? ToDirection( value ) * _scale : velocity * ToSize( value );
				if ( _data.AbsoluteVelocityOverLife && !_data.UseLocalSpace ) velocity = rotation * velocity;
			}
			p.Position += velocity * dt;
			p.DrawVelocity = velocity;
			p.Angle += p.Spin * dt;
		}

		Vector2 DrawSize( in Particle p )
		{
			var life = p.Age / p.Lifetime;
			var size = p.Size * ToSize( _data.SizeScale.Sample( life, p.Random ) * _data.SizeMultiplyLife.Sample( life, p.Random ) );
			return new( MathF.Abs( size.x ), MathF.Abs( _data.ScreenAlignment == "PSA_Square" ? size.x : size.y ) );
		}

		Color32 DrawColor( in Particle p )
		{
			var life = p.Age / p.Lifetime;
			var scaleTime = _data.ColorScaleUsesEmitterTime ? _time : life;
			var rgb = (_data.ColorOverLife?.Sample( life, p.Random ) ?? p.Color) * _data.ColorScaleOverLife.Sample( scaleTime, p.Random );
			var alpha = (_data.AlphaOverLife?.Sample( life, p.Random ).X ?? p.Alpha) * _data.AlphaScaleOverLife.Sample( scaleTime, p.Random ).X;
			static byte Channel( float value ) => (byte)(Math.Clamp( value, 0, 1 ) * 255f + .5f);
			return new( Channel( rgb.X ), Channel( rgb.Y ), Channel( rgb.Z ), Channel( alpha ) );
		}

		int Frame( in Particle p )
		{
			if ( _frames == 1 ) return 0;
			var life = p.Age / p.Lifetime;
			if ( _data.SubUvInterpolation is "PSUVIM_Random" or "PSUVIM_Random_Blend" )
			{
				var interval = _data.RandomImageChanges > 0 ? 1f / (_data.RandomImageChanges + 1) : _data.RandomImageTime;
				var step = (int)(life / MathF.Max( .001f, interval ));
				var hash = unchecked((uint)(p.Random.X * 16777216f) + (uint)step * 2654435761u);
				hash ^= hash >> 16;
				hash = unchecked(hash * 2246822519u);
				return (int)(hash % (uint)_frames);
			}
			if ( _data.SubImageIndex is { } index && _data.SubUvInterpolation != "PSUVIM_None" )
				return Math.Clamp( (int)index.Sample( life, p.Random ).X, 0, _frames - 1 );
			// Cooked material atlases can animate even when the emitter itself has no SubUV module.
			return Math.Clamp( (int)(life * _frames), 0, _frames - 1 );
		}

		public override void RenderSceneObject()
		{
			lock ( _sync )
			{
				if ( _count == 0 ) return;
				var camera = Graphics.CameraRotation;
				var eye = Graphics.CameraPosition;
				for ( var i = 0; i < _count; i++ )
				{
					_order[i] = i;
					_depths[i] = -Vector3.Dot( _particles[i].DrawPosition - eye, camera.Forward );
				}
				if ( !_additive ) Array.Sort( _depths, _order, 0, _count );

				var vertexCount = 0;
				var drawLimit = _data.MaxDrawCount >= 0 ? _data.MaxDrawCount : _count;
				for ( var i = 0; i < _count && vertexCount / 6 < drawLimit; i++ )
				{
					ref var p = ref _particles[_order[i]];
					var color = DrawColor( in p );
					var size = DrawSize( in p );
					if ( color.a == 0 || size.x <= 0 || size.y <= 0 ) continue;

					var right = camera.Right;
					var up = camera.Up;
					if ( _data.AxisLock == "EPAL_ROTATE_Z" )
					{
						up = Vector3.Up;
						var axis = Vector3.Cross( up, eye - p.DrawPosition );
						if ( axis.LengthSquared > .001f ) right = axis.Normal;
					}
					else if ( _data.ScreenAlignment == "PSA_Velocity" )
					{
						var projected = p.DrawVelocity - camera.Forward * Vector3.Dot( p.DrawVelocity, camera.Forward );
						if ( projected.LengthSquared > .001f )
						{
							up = projected.Normal;
							right = Vector3.Cross( camera.Forward, up ).Normal;
						}
					}
					else if ( _data.ScreenAlignment == "PSA_FacingCameraPosition" )
					{
						var axis = Vector3.Cross( camera.Up, eye - p.DrawPosition );
						if ( axis.LengthSquared > .001f )
						{
							right = axis.Normal;
							up = Vector3.Cross( (eye - p.DrawPosition).Normal, right );
						}
					}
					var (sin, cos) = MathF.SinCos( p.Angle );
					var x = (right * cos + up * sin) * (size.x * .5f);
					var y = (up * cos - right * sin) * (size.y * .5f);
					var frame = Frame( in p );
					var u0 = (float)(frame % _columns) / _columns + _uvInset.x;
					var v0 = (float)(frame / _columns) / _rows + _uvInset.y;
					var u1 = u0 + 1f / _columns - 2 * _uvInset.x;
					var v1 = v0 + 1f / _rows - 2 * _uvInset.y;
					var a = new Vertex( p.DrawPosition - x + y, new Vector4( u0, v0, 0, 0 ), color );
					var b = new Vertex( p.DrawPosition + x + y, new Vector4( u1, v0, 0, 0 ), color );
					var c = new Vertex( p.DrawPosition + x - y, new Vector4( u1, v1, 0, 0 ), color );
					var d = new Vertex( p.DrawPosition - x - y, new Vector4( u0, v1, 0, 0 ), color );
					_vertices[vertexCount++] = a;
					_vertices[vertexCount++] = b;
					_vertices[vertexCount++] = c;
					_vertices[vertexCount++] = a;
					_vertices[vertexCount++] = c;
					_vertices[vertexCount++] = d;
				}
				if ( vertexCount > 0 ) Graphics.Draw( _vertices.AsSpan(), vertexCount, _material, _attributes );
			}
		}
	}

	static Vec3 ShapeOffset( CascadeLocation shape, float time )
	{
		var random = RandomVector();
		var radius = MathF.Abs( shape.Radius.Sample( time, RandomVector() ).X );
		var angle = random.X * MathF.Tau;
		var (sin, cos) = MathF.SinCos( angle );
		Vec3 offset;
		if ( shape.Height is { } height )
		{
			var r = shape.SurfaceOnly ? radius : radius * MathF.Sqrt( random.Y );
			var z = (random.Z - .5f) * height.Sample( time, RandomVector() ).X;
			offset = shape.HeightAxis switch
			{
				0 => new( z, r * cos, r * sin ),
				1 => new( r * cos, z, r * sin ),
				_ => new( r * cos, r * sin, z )
			};
		}
		else
		{
			var z = 2 * random.Y - 1;
			var ring = MathF.Sqrt( MathF.Max( 0, 1 - z * z ) );
			var r = shape.SurfaceOnly ? radius : radius * MathF.Cbrt( random.Z );
			offset = r * new Vec3( ring * cos, ring * sin, z );
		}
		static float Restrict( float v, float positive, float negative ) =>
			positive == 0 ? -MathF.Abs( v ) * negative : negative == 0 ? MathF.Abs( v ) : v;
		return new( Restrict( offset.X, shape.PositiveAxes.X, shape.NegativeAxes.X ),
			Restrict( offset.Y, shape.PositiveAxes.Y, shape.NegativeAxes.Y ),
			Restrict( offset.Z, shape.PositiveAxes.Z, shape.NegativeAxes.Z ) );
	}

	static Vec3 WithHeight( Vec3 value, int axis, float height ) => axis switch
	{
		0 => new( height, value.Y, value.Z ),
		1 => new( value.X, height, value.Z ),
		_ => new( value.X, value.Y, height )
	};

	static float Between( float a, float b ) => a + (b - a) * Random.Shared.NextSingle();
	static Vec3 RandomVector() => new( Random.Shared.NextSingle(), Random.Shared.NextSingle(), Random.Shared.NextSingle() );
	static Vector3 ToDirection( Vec3 v ) => new( v.X, -v.Y, v.Z );
	static Vec3 ToUnrealDirection( Vector3 v ) => new( v.x, -v.y, v.z );
	static Vector3 ToSize( Vec3 v ) => new( v.X, v.Y, v.Z );
}
