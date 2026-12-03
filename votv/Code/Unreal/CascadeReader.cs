using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using Vec3 = System.Numerics.Vector3;

namespace Votv.Unreal;

public sealed record CascadeSystem( string Path, IReadOnlyList<CascadeEmitter> Emitters );
public sealed record CascadeBurst( int Count, int CountLow, float Time );
public sealed record CascadeMaterial( string Path, string DiffuseTexture, string EmissiveTexture, string BlendMode,
	int AtlasColumns = 1, int AtlasRows = 1, int AtlasFrames = 0 );

/// <summary>A cooked float or vector distribution. Scalar values are replicated across the three channels.</summary>
public sealed class CascadeDistribution
{
	internal readonly record struct Entry( Vec3 A, Vec3 B, Vec3 Arrive = default, Vec3 Leave = default, string Mode = null, float Time = 0 );
	readonly Entry[] _entries;
	readonly float _timeScale, _timeBias;
	readonly byte _op, _lock;
	readonly bool _keyed;

	public Vec3 Min { get; }
	public Vec3 Max { get; }

	internal CascadeDistribution( Entry[] entries, float timeScale = 0, float timeBias = 0, byte op = 1, byte axisLock = 0, bool keyed = false )
	{
		(_entries, _timeScale, _timeBias, _op, _lock, _keyed) = (entries, timeScale, timeBias, op, axisLock, keyed);
		var min = new Vec3( float.PositiveInfinity );
		var max = new Vec3( float.NegativeInfinity );
		foreach ( var entry in entries )
		{
			min = Vec3.Min( min, Vec3.Min( entry.A, entry.B ) );
			max = Vec3.Max( max, Vec3.Max( entry.A, entry.B ) );
		}
		(Min, Max) = (min, max);
	}

	internal static CascadeDistribution Constant( Vec3 value ) => new( new[] { new Entry( value, value ) } );

	public Vec3 Sample( float time, Vec3 random )
	{
		var i = 0;
		var blend = 0f;
		if ( _entries.Length > 1 && _keyed )
		{
			while ( i < _entries.Length - 1 && time >= _entries[i + 1].Time ) i++;
			if ( i < _entries.Length - 1 && _entries[i + 1].Time > _entries[i].Time )
				blend = Math.Clamp( (time - _entries[i].Time) / (_entries[i + 1].Time - _entries[i].Time), 0, 1 );
		}
		else if ( _entries.Length > 1 )
		{
			var index = Math.Clamp( (time - _timeBias) * _timeScale, 0, _entries.Length - 1 );
			i = (int)index;
			blend = index - i;
		}

		var a = _entries[i];
		var b = _entries[Math.Min( i + 1, _entries.Length - 1 )];
		if ( _op == 1 )
		{
			var mode = a.Mode is { } m && m.LastIndexOf( "::", StringComparison.Ordinal ) is >= 0 and var sep ? m[(sep + 2)..] : a.Mode;
			if ( !_keyed || mode == "CIM_Linear" ) return Vec3.Lerp( a.A, b.A, blend );
			if ( mode is "CIM_Constant" or null ) return a.A;
			var t2 = blend * blend;
			var t3 = t2 * blend;
			var span = b.Time - a.Time;
			return (2 * t3 - 3 * t2 + 1) * a.A + (t3 - 2 * t2 + blend) * span * a.Leave
				+ (-2 * t3 + 3 * t2) * b.A + (t3 - t2) * span * b.Arrive;
		}

		var low = Vec3.Lerp( a.A, b.A, blend );
		var high = Vec3.Lerp( a.B, b.B, blend );
		if ( _op == 3 ) return random.X < .5f ? low : high;
		random = _lock switch
		{
			1 => new( random.X, random.X, random.Z ),
			2 => new( random.X, random.Y, random.X ),
			3 => new( random.X, random.Y, random.Y ),
			4 => new( random.X ),
			_ => random
		};
		return low + (high - low) * random;
	}
}

public sealed record CascadeLocation( CascadeDistribution Offset, CascadeDistribution Radius, CascadeDistribution Height,
	int HeightAxis, bool SurfaceOnly, Vec3 PositiveAxes, Vec3 NegativeAxes, CascadeDistribution VelocityScale, bool RadialVelocity );

public sealed class CascadeEmitter
{
	internal static readonly CascadeDistribution Zero = CascadeDistribution.Constant( Vec3.Zero );
	internal static readonly CascadeDistribution One = CascadeDistribution.Constant( Vec3.One );

	public string Name { get; internal set; }
	public bool Enabled { get; internal set; }
	public string TypeData { get; internal set; }
	public CascadeMaterial Material { get; internal set; }
	public float Duration { get; internal set; }
	public float DurationLow { get; internal set; }
	public bool RecalculateDuration { get; internal set; }
	public float Delay { get; internal set; }
	public float DelayLow { get; internal set; }
	public bool DelayFirstLoopOnly { get; internal set; }
	public int Loops { get; internal set; }
	public int SubImagesHorizontal { get; internal set; }
	public int SubImagesVertical { get; internal set; }
	public string ScreenAlignment { get; internal set; }
	public string SubUvInterpolation { get; internal set; }
	public int RandomImageChanges { get; internal set; }
	public float RandomImageTime { get; internal set; }
	public string AxisLock { get; internal set; }
	public bool UseLocalSpace { get; internal set; }
	public int PeakParticles { get; internal set; }
	public int MaxDrawCount { get; internal set; }
	public CascadeDistribution Rate { get; internal set; } = Zero;
	public CascadeDistribution RateScale { get; internal set; } = One;
	public CascadeDistribution BurstScale { get; internal set; } = One;
	public IReadOnlyList<CascadeBurst> Bursts { get; internal set; } = Array.Empty<CascadeBurst>();
	// Cascade keeps particles with a zero lifetime until the emitter is stopped.
	public CascadeDistribution Lifetime { get; internal set; } = Zero;
	public CascadeDistribution StartVelocity { get; internal set; } = Zero;
	public CascadeDistribution RadialVelocity { get; internal set; } = Zero;
	public bool VelocityInWorldSpace { get; internal set; }
	public CascadeDistribution VelocityOverLife { get; internal set; }
	public bool AbsoluteVelocityOverLife { get; internal set; }
	public CascadeDistribution StartSize { get; internal set; } = One;
	public CascadeDistribution SizeScale { get; internal set; } = One;
	public CascadeDistribution SizeMultiplyLife { get; internal set; } = One;
	public CascadeDistribution StartColor { get; internal set; } = One;
	public CascadeDistribution StartAlpha { get; internal set; } = One;
	public CascadeDistribution ColorOverLife { get; internal set; }
	public CascadeDistribution AlphaOverLife { get; internal set; }
	public CascadeDistribution ColorScaleOverLife { get; internal set; } = One;
	public CascadeDistribution AlphaScaleOverLife { get; internal set; } = One;
	public bool ColorScaleUsesEmitterTime { get; internal set; }
	public CascadeDistribution StartLocation { get; internal set; } = Zero;
	public CascadeLocation Primitive { get; internal set; }
	public CascadeDistribution Acceleration { get; internal set; } = Zero;
	public CascadeDistribution AccelerationOverLife { get; internal set; } = Zero;
	public bool AccelerationInWorldSpace { get; internal set; }
	public bool AccelerationOverLifeInWorldSpace { get; internal set; }
	public CascadeDistribution Drag { get; internal set; } = Zero;
	public CascadeDistribution Rotation { get; internal set; } = Zero;
	public CascadeDistribution RotationRate { get; internal set; } = Zero;
	public CascadeDistribution SubImageIndex { get; internal set; }
}

/// <summary>Reads LOD 0 of UE4.27 Cascade assets without taking a dependency on the host engine.</summary>
public static class CascadeReader
{
	sealed class PakCache
	{
		public readonly Dictionary<string, CascadeSystem> Systems = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, CascadeMaterial> Materials = new( StringComparer.OrdinalIgnoreCase );
	}

	static readonly ConditionalWeakTable<UnrealPak, PakCache> Caches = new();
	static readonly string[] DiffuseNames = { "tex", "texture", "diffuse", "basecolor", "albedo", "color", "colortexture", "sprite", "subuv" };
	static readonly string[] EmissiveNames = { "emissive", "tex_emissive", "tex_emit", "tex_glow", "emissivetexture" };

	/// <summary>Returns null when the package is absent, unreadable, or has no ParticleSystem export.</summary>
	public static CascadeSystem TryRead( UnrealPak pak, string gamePath )
	{
		var path = PakPath( gamePath );
		if ( pak is null || path is null || !pak.Files.ContainsKey( path + ".uasset" ) ) return null;
		var cache = Caches.GetValue( pak, _ => new PakCache() );
		lock ( cache )
		{
			if ( cache.Systems.TryGetValue( path, out var result ) ) return result;
			try { result = Read( new UnrealPackage( pak, path ) ); }
			catch ( Exception ex ) when ( Unreadable( ex ) ) { }
			cache.Systems[path] = result;
			return result;
		}
	}

	public static CascadeSystem Read( UnrealPackage pkg )
	{
		if ( pkg?.FindExport( "ParticleSystem" ) is not { } export || Properties( pkg, export ) is not { } system ) return null;

		var emitters = new List<CascadeEmitter>();
		foreach ( var reference in system.Array( "Emitters" ).OfType<ObjectRef>() )
		{
			var emitterExport = Export( pkg, reference );
			if ( emitterExport?.ClassName is not ("ParticleSpriteEmitter" or "ParticleEmitter") ) continue;
			if ( Properties( pkg, emitterExport ) is not { } emitter ) continue;
			var levels = emitter.Array( "LODLevels" );
			if ( levels.Count == 0 || levels[0] is not ObjectRef lodRef || Properties( pkg, lodRef ) is not { } lod ) continue;
			var required = Properties( pkg, lod.Get<ObjectRef>( "RequiredModule" ) ) ?? new PropertyBag();
			var spawn = Properties( pkg, lod.Get<ObjectRef>( "SpawnModule" ) );
			var mode = emitter.Get( "EmitterRenderMode", "ERM_Normal" );
			var duration = required.Get( "EmitterDuration", 1f );
			var delay = required.Get( "EmitterDelay", 0f );
			var fx = new CascadeEmitter
			{
				Name = emitter.Get( "EmitterName", emitterExport.ObjectName ),
				TypeData = Export( pkg, lod.Get<ObjectRef>( "TypeDataModule" ) )?.ClassName,
				Enabled = lod.Get( "bEnabled", true ) && required.Get( "bEnabled", true ) && mode is not ("ERM_None" or "ERM_LightsOnly"),
				Material = ReadMaterial( pkg.Pak, pkg.ImportPackagePath( required.Get<ObjectRef>( "Material" ).Index ) ),
				Duration = duration,
				DurationLow = required.Get( "bEmitterDurationUseRange", false ) ? required.Get<float>( "EmitterDurationLow" ) : duration,
				RecalculateDuration = required.Get( "bDurationRecalcEachLoop", false ),
				Delay = delay,
				DelayLow = required.Get( "bEmitterDelayUseRange", false ) ? required.Get<float>( "EmitterDelayLow" ) : delay,
				DelayFirstLoopOnly = required.Get( "bDelayFirstLoopOnly", false ),
				Loops = Math.Max( 0, required.Get<int>( "EmitterLoops" ) ),
				SubImagesHorizontal = Math.Clamp( required.Get( "SubImages_Horizontal", 1 ), 1, 256 ),
				SubImagesVertical = Math.Clamp( required.Get( "SubImages_Vertical", 1 ), 1, 256 ),
				ScreenAlignment = required.Get( "ScreenAlignment", "PSA_Square" ),
				SubUvInterpolation = required.Get( "InterpolationMethod", "PSUVIM_None" ),
				RandomImageChanges = required.Get<int>( "RandomImageChanges" ),
				RandomImageTime = required.Get( "RandomImageTime", 1f ),
				UseLocalSpace = required.Get<bool>( "bUseLocalSpace" ),
				PeakParticles = lod.Get<int>( "PeakActiveParticles" ),
				MaxDrawCount = required.Get( "bUseMaxDrawCount", true ) ? Math.Max( 0, required.Get( "MaxDrawCount", 500 ) ) : -1
			};
			if ( spawn is null )
				fx.Rate = Distribution( pkg, required, "SpawnRate" ) ?? CascadeEmitter.Zero;
			else if ( spawn.Get( "bEnabled", true ) )
			{
				if ( spawn.Get( "bProcessSpawnRate", true ) )
				{
					fx.Rate = Distribution( pkg, spawn, "Rate" ) ?? CascadeEmitter.Zero;
					fx.RateScale = Distribution( pkg, spawn, "RateScale" ) ?? CascadeEmitter.One;
				}
				fx.BurstScale = Distribution( pkg, spawn, "BurstScale" ) ?? CascadeEmitter.One;
				if ( spawn.Get( "bProcessBurstList", true ) )
					fx.Bursts = spawn.Array( "BurstList" ).OfType<PropertyBag>()
						.Select( b => new CascadeBurst( b.Get<int>( "Count" ), b.Get( "CountLow", -1 ), b.Get<float>( "Time" ) ) )
						.OrderBy( b => b.Time ).ToArray();
			}

			foreach ( var module in lod.Array( "Modules" ).OfType<ObjectRef>() )
				ReadModule( pkg, module, fx );
			emitters.Add( fx );
		}
		return new CascadeSystem( pkg.Path, emitters.AsReadOnly() );
	}

	static void ReadModule( UnrealPackage pkg, ObjectRef reference, CascadeEmitter fx )
	{
		var export = Export( pkg, reference );
		if ( export is null || Properties( pkg, export ) is not { } module || !module.Get( "bEnabled", true ) ) return;
		CascadeDistribution D( string key ) => Distribution( pkg, module, key );
		switch ( export.ClassName )
		{
			case "ParticleModuleLifetime":
				fx.Lifetime = D( "Lifetime" ) ?? fx.Lifetime;
				break;
			case "ParticleModuleVelocity":
				fx.StartVelocity = D( "StartVelocity" ) ?? fx.StartVelocity;
				fx.RadialVelocity = D( "StartVelocityRadial" ) ?? fx.RadialVelocity;
				fx.VelocityInWorldSpace = module.Get<bool>( "bInWorldSpace" );
				break;
			case "ParticleModuleVelocityOverLifetime":
				fx.VelocityOverLife = D( "VelOverLife" );
				fx.AbsoluteVelocityOverLife = module.Get<bool>( "Absolute" );
				break;
			case "ParticleModuleSize":
				fx.StartSize = D( "StartSize" ) ?? fx.StartSize;
				break;
			case "ParticleModuleSizeScale":
				fx.SizeScale = D( "SizeScale" ) ?? fx.SizeScale;
				break;
			case "ParticleModuleSizeMultiplyLife":
				fx.SizeMultiplyLife = D( "LifeMultiplier" ) ?? fx.SizeMultiplyLife;
				break;
			case "ParticleModuleColor":
				fx.StartColor = D( "StartColor" ) ?? fx.StartColor;
				fx.StartAlpha = D( "StartAlpha" ) ?? fx.StartAlpha;
				break;
			case "ParticleModuleColorOverLife":
				fx.ColorOverLife = D( "ColorOverLife" );
				fx.AlphaOverLife = D( "AlphaOverLife" );
				break;
			case "ParticleModuleColorScaleOverLife":
				fx.ColorScaleOverLife = D( "ColorScaleOverLife" ) ?? fx.ColorScaleOverLife;
				fx.AlphaScaleOverLife = D( "AlphaScaleOverLife" ) ?? fx.AlphaScaleOverLife;
				fx.ColorScaleUsesEmitterTime = module.Get<bool>( "bEmitterTime" );
				break;
			case "ParticleModuleLocation":
				fx.StartLocation = D( "StartLocation" ) ?? fx.StartLocation;
				break;
			case "ParticleModuleLocationPrimitiveSphere":
			case "ParticleModuleLocationPrimitiveCylinder":
				var cylinder = export.ClassName.EndsWith( "Cylinder", StringComparison.Ordinal );
				Vec3 Axes( string prefix ) => new( module.Get( prefix + "_X", true ) ? 1 : 0,
					module.Get( prefix + "_Y", true ) ? 1 : 0, module.Get( prefix + "_Z", true ) ? 1 : 0 );
				fx.Primitive = new( D( "StartLocation" ) ?? CascadeEmitter.Zero, D( "StartRadius" ) ?? CascadeEmitter.Zero,
					cylinder ? D( "StartHeight" ) ?? CascadeEmitter.Zero : null,
					module.Get<string>( "HeightAxis" ) switch { "PMLPC_HEIGHTAXIS_X" => 0, "PMLPC_HEIGHTAXIS_Y" => 1, _ => 2 },
					module.Get<bool>( "SurfaceOnly" ), Axes( "Positive" ), Axes( "Negative" ),
					module.Get<bool>( "Velocity" ) ? D( "VelocityScale" ) ?? CascadeEmitter.One : null,
					module.Get( "RadialVelocity", true ) );
				break;
			case "ParticleModuleAcceleration":
			case "ParticleModuleAccelerationConstant":
				fx.Acceleration = D( "Acceleration" ) ?? fx.Acceleration;
				fx.AccelerationInWorldSpace = module.Get<bool>( "bAlwaysInWorldSpace" );
				break;
			case "ParticleModuleAccelerationOverLifetime":
				fx.AccelerationOverLife = D( "AccelOverLife" ) ?? fx.AccelerationOverLife;
				fx.AccelerationOverLifeInWorldSpace = module.Get<bool>( "bAlwaysInWorldSpace" );
				break;
			case "ParticleModuleDrag":
			case "ParticleModuleAccelerationDrag":
				fx.Drag = D( "DragCoefficientRaw" ) ?? D( "DragCoefficient" ) ?? fx.Drag;
				break;
			case "ParticleModuleRotation":
				fx.Rotation = D( "StartRotation" ) ?? fx.Rotation;
				break;
			case "ParticleModuleRotationRate":
				fx.RotationRate = D( "StartRotationRate" ) ?? fx.RotationRate;
				break;
			case "ParticleModuleSubUV":
				fx.SubImageIndex = D( "SubImageIndex" );
				break;
			case "ParticleModuleOrientationAxisLock":
				fx.AxisLock = module.Get<string>( "LockAxisFlags" );
				break;
		}
	}

	static CascadeDistribution Distribution( UnrealPackage pkg, PropertyBag module, string key )
	{
		var value = module.Get<object>( key );
		if ( value is float or float[] ) return CascadeDistribution.Constant( Vector( value ) );
		var raw = value as PropertyBag;
		var channels = raw?.StructName == "RawDistributionVector" ? 3 : 1;
		if ( raw?.Struct( "Table" ) is { } table )
		{
			var values = table.Array( "Values" );
			var op = table.Get<byte>( "Op" );
			int count = table.Get<byte>( "EntryCount" ), stride = table.Get<byte>( "EntryStride" );
			int sub = op is 2 or 3 ? table.Get( "SubEntryStride", (byte)channels ) : 0;
			if ( op is >= 1 and <= 3 && count > 0 && stride >= sub + channels && values.Count >= count * stride )
			{
				float At( int index ) => values[index] is float f && float.IsFinite( f ) ? f : 0;
				Vec3 EntryAt( int index ) => channels == 1 ? new( At( index ) ) : new( At( index ), At( index + 1 ), At( index + 2 ) );
				var entries = new CascadeDistribution.Entry[count];
				for ( var i = 0; i < count; i++ )
					entries[i] = new( EntryAt( i * stride ), EntryAt( i * stride + sub ) );
				return new( entries, table.Get<float>( "TimeScale" ), table.Get<float>( "TimeBias" ), op, table.Get<byte>( "LockFlag" ) );
			}
		}

		var reference = value is ObjectRef direct ? direct : raw?.Get<ObjectRef>( "Distribution" ) ?? default;
		if ( Export( pkg, reference ) is { } export && Properties( pkg, export ) is { } dist )
		{
			switch ( export.ClassName )
			{
				case "DistributionFloatConstant":
				case "DistributionVectorConstant":
				case "DistributionFloatParticleParameter":
				case "DistributionVectorParticleParameter":
					return CascadeDistribution.Constant( Vector( dist.Get<object>( "Constant" ) ) );
				case "DistributionFloatUniform":
				case "DistributionVectorUniform":
					return new( new[] { new CascadeDistribution.Entry( Vector( dist.Get<object>( "Min" ) ), Vector( dist.Get<object>( "Max" ) ) ) }, op: 2 );
				case "DistributionFloatConstantCurve":
				case "DistributionVectorConstantCurve":
					var entries = dist.Struct( "ConstantCurve" )?.Array( "Points" ).OfType<PropertyBag>()
						.Select( p => new CascadeDistribution.Entry( Vector( p.Get<object>( "OutVal" ) ), Vector( p.Get<object>( "OutVal" ) ),
							Vector( p.Get<object>( "ArriveTangent" ) ), Vector( p.Get<object>( "LeaveTangent" ) ),
							p.Get( "InterpMode", "CIM_Linear" ), p.Get<float>( "InVal" ) ) ).OrderBy( p => p.Time ).ToArray();
					if ( entries is { Length: > 0 } ) return new( entries, keyed: true );
					break;
			}
		}

		var minKey = channels == 3 ? "MinValueVec" : "MinValue";
		var maxKey = channels == 3 ? "MaxValueVec" : "MaxValue";
		if ( raw is null || (!raw.ContainsKey( minKey ) && !raw.ContainsKey( maxKey )) ) return null;
		var min = Vector( raw.Get<object>( minKey ) );
		var max = Vector( raw.Get<object>( maxKey ) );
		return new( new[] { new CascadeDistribution.Entry( min, max ) }, op: 2 );
	}

	static CascadeMaterial ReadMaterial( UnrealPak pak, string path )
	{
		if ( path is null ) return null;
		var cache = Caches.GetValue( pak, _ => new PakCache() );
		lock ( cache )
		{
			if ( !cache.Materials.TryGetValue( path, out var material ) )
				cache.Materials[path] = material = TraceMaterial( pak, path );
			return material;
		}
	}

	static CascadeMaterial TraceMaterial( UnrealPak pak, string materialPath )
	{
		string blend = null, referenced = null;
		var emissiveOnly = false;
		var textures = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
		var scalars = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );
		var visited = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		for ( var path = materialPath; PakPath( path ) is { } file && visited.Add( path ); )
		{
			try
			{
				var pkg = new UnrealPackage( pak, file );
				var export = pkg.FindExport( "MaterialInstanceConstant" ) ?? pkg.FindExport( "Material" );
				if ( export is null || Properties( pkg, export ) is not { } props ) break;
				var overrides = props.Struct( "BasePropertyOverrides" );
				if ( overrides?.Get<bool>( "bOverride_BlendMode" ) == true )
					blend ??= overrides.Get<string>( "BlendMode" );
				if ( export.ClassName == "Material" )
				{
					blend ??= props.Get( "BlendMode", "BLEND_Opaque" );
					emissiveOnly = props.ContainsKey( "EmissiveColor" ) && !props.ContainsKey( "BaseColor" );
				}

				string TexturePath( ObjectRef reference ) => pkg.ClassName( reference.Index ) == "Texture2D"
					? pkg.ImportPackagePath( reference.Index ) : null;
				var cached = props.Struct( "CachedExpressionData" );
				var parameters = cached?.Struct( "Parameters" );
				foreach ( var (name, value) in Parameters( props, parameters, "Texture", "RuntimeEntries[2]" ) )
					if ( value is ObjectRef reference && TexturePath( reference ) is { } texture ) textures.TryAdd( name, texture );
				foreach ( var (name, value) in Parameters( props, parameters, "Scalar", "RuntimeEntries" ) )
					if ( value is float scalar ) scalars.TryAdd( name, scalar );

				referenced ??= cached?.Array( "ReferencedTextures" ).OfType<ObjectRef>().Select( TexturePath ).FirstOrDefault( t => t is not null );
				for ( var i = 0; referenced is null && i < pkg.Imports.Count; i++ )
					referenced = TexturePath( new ObjectRef( -i - 1 ) );
				path = pkg.ImportPackagePath( props.Get<ObjectRef>( "Parent" ).Index );
			}
			catch ( Exception ex ) when ( Unreadable( ex ) ) { break; }
		}
		string First( IEnumerable<string> names ) => names.Select( n => textures.GetValueOrDefault( n ) ).FirstOrDefault( t => t is not null );
		var opacity = First( new[] { "opacity", "alpha", "mask", "tex_mask" } );
		var diffuse = First( DiffuseNames );
		var emissive = First( EmissiveNames );
		if ( emissiveOnly )
		{
			emissive ??= diffuse ?? referenced;
			diffuse = null;
		}
		if ( emissive is null ) diffuse ??= referenced ?? opacity;
		var columns = Math.Clamp( (int)scalars.GetValueOrDefault( "size_x", 1 ), 1, 256 );
		var rows = Math.Clamp( (int)scalars.GetValueOrDefault( "size_y", 1 ), 1, 256 );
		var frames = Math.Clamp( (int)scalars.GetValueOrDefault( "maxframe" ), 0, columns * rows );
		// The fire material drives its atlas in the graph even when the emitter has SubUV disabled.
		return new( materialPath, diffuse, emissive, (blend ?? "BLEND_Translucent").Replace( "EBlendMode::", "" ),
			frames > 1 ? columns : 1, frames > 1 ? rows : 1, frames );
	}

	static IEnumerable<(string Name, object Value)> Parameters( PropertyBag props, PropertyBag cached, string kind, string entry )
	{
		foreach ( var parameter in props.Array( kind + "ParameterValues" ).OfType<PropertyBag>() )
			if ( parameter.Struct( "ParameterInfo" )?.Get<string>( "Name" ) is { } name )
				yield return (name, parameter.Get<object>( "ParameterValue" ));

		if ( cached?.Struct( entry ) is not { } data ) yield break;
		var names = data.Array( "ParameterInfos" );
		var values = cached.Array( kind + "Values" );
		for ( var i = 0; i < Math.Min( names.Count, values.Count ); i++ )
			if ( names[i] is PropertyBag parameter && parameter.Get<string>( "Name" ) is { } name )
				yield return (name, values[i]);
	}

	static string PakPath( string path )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return null;
		path = path.Trim().Replace( '\\', '/' );
		var dot = path.IndexOf( '.', path.LastIndexOf( '/' ) + 1 );
		if ( dot >= 0 ) path = path[..dot];
		if ( path.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) ) return "VotV/Content/" + path[6..];
		if ( path.StartsWith( "/Engine/", StringComparison.OrdinalIgnoreCase ) ) return "Engine/Content/" + path[8..];
		return path.TrimStart( '/' );
	}

	static UnrealPackage.Export Export( UnrealPackage pkg, ObjectRef reference ) =>
		reference.Index > 0 && reference.Index <= pkg.Exports.Count ? pkg.Exports[reference.Index - 1] : null;

	static PropertyBag Properties( UnrealPackage pkg, ObjectRef reference ) => Properties( pkg, Export( pkg, reference ) );

	static PropertyBag Properties( UnrealPackage pkg, UnrealPackage.Export export )
	{
		if ( export is null ) return null;
		try { return PropertyReader.ReadTagged( pkg, pkg.ExportReader( export ) ); }
		catch ( Exception ex ) when ( Unreadable( ex ) ) { return null; }
	}

	static bool Unreadable( Exception ex ) => ex is IOException or InvalidDataException or ArgumentException
		or IndexOutOfRangeException or ArithmeticException or NotSupportedException or ObjectDisposedException;

	static Vec3 Vector( object value ) => value switch
	{
		float f => new( f ),
		float[] a when a.Length >= 3 => new( a[0], a[1], a[2] ),
		_ => Vec3.Zero
	};
}
