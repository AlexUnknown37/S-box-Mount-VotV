using System;
using System.Collections.Generic;
using System.Linq;
using static Votv.Unreal.KismetVm;

namespace Votv.Unreal;

// Batch 4 (world queries, decals and dynamic materials, JSON trigger data, procedural state): transform and rotator math,
// property setters, actor and component transforms, dynamic material instances, runtime-added components, instanced
// meshes, traces and overlaps against the VM's actors (the host swaps in scene queries), the JSONParser plugin and the
// interpretable mainGamemode bridges. Pure: no scene. The host (VotvKismetShims.B4) wraps the ones with a visible effect.
public static partial class KismetLib
{
	// ---- FTransform math (rotation quat x, y, z, w; translation; scale), as FTransform's non-vectorised code does it ----

	static float[] T( KCall c, int i ) => c.Args[i] is float[] { Length: 10 } t ? t : IdentityTransform();
	static float[] Conj( float[] q ) => new[] { -q[0], -q[1], -q[2], q[3] };
	static float[] Make( float[] q, float[] loc, float[] s ) => new[] { q[0], q[1], q[2], q[3], loc[0], loc[1], loc[2], s[0], s[1], s[2] };
	static float SafeRecip( float s ) => MathF.Abs( s ) <= 1e-8f ? 0 : 1 / s; // FTransform::GetSafeScaleReciprocal (SMALL_NUMBER)

	/// <summary>FTransform A * B (UKismetMathLibrary::ComposeTransforms): A applied first, then B.</summary>
	public static float[] Compose( float[] a, float[] b )
	{
		var (qa, qb) = (a[..4], b[..4]);
		var scaled = new[] { a[4] * b[7], a[5] * b[8], a[6] * b[9] };
		return Make( QMul( qb, qa ), Add3( Rotate( qb, scaled ), b[4..7] ), new[] { a[7] * b[7], a[8] * b[8], a[9] * b[9] } );
	}

	/// <summary>FTransform::GetRelativeTransform (UKismetMathLibrary::MakeRelativeTransform): A in Other's space.</summary>
	public static float[] RelativeTo( float[] a, float[] other )
	{
		var inv = Conj( other[..4] );
		var recip = new[] { SafeRecip( other[7] ), SafeRecip( other[8] ), SafeRecip( other[9] ) };
		var t = Rotate( inv, Sub3( a[4..7], other[4..7] ) );
		return Make( QMul( inv, a[..4] ), new[] { t[0] * recip[0], t[1] * recip[1], t[2] * recip[2] }, new[] { a[7] * recip[0], a[8] * recip[1], a[9] * recip[2] } );
	}

	/// <summary>FTransform::TransformPosition: scale, rotate, translate.</summary>
	public static float[] TransformPosition( float[] t, float[] v ) => Add3( Rotate( t[..4], new[] { v[0] * t[7], v[1] * t[8], v[2] * t[9] } ), t[4..7] );

	/// <summary>FTransform::InverseTransformPosition: untranslate, unrotate, unscale (safe reciprocal).</summary>
	public static float[] InverseTransformPosition( float[] t, float[] v )
	{
		var r = Rotate( Conj( t[..4] ), Sub3( v, t[4..7] ) );
		return new[] { r[0] * SafeRecip( t[7] ), r[1] * SafeRecip( t[8] ), r[2] * SafeRecip( t[9] ) };
	}

	/// <summary>FRotator::NormalizeAxis: into (-180, 180].</summary>
	public static float NormalizeAxis( float a )
	{
		a %= 360;
		if ( a < 0 ) a += 360;
		return a > 180 ? a - 360 : a;
	}

	/// <summary>FVector::Rotation (Conv_VectorToRotator): yaw and pitch toward the vector, no roll.</summary>
	public static float[] VectorRotation( float[] v ) => new[]
	{
		MathF.Atan2( v[2], MathF.Sqrt( v[0] * v[0] + v[1] * v[1] ) ) * 180 / MathF.PI, MathF.Atan2( v[1], v[0] ) * 180 / MathF.PI, 0f,
	};

	/// <summary>The relative transform of a component as the VM keeps it (@RelativeLocation, @RelativeRotation, @RelativeScale3D).</summary>
	static float[] RelativeOf( KObject comp ) => Make( Quat( comp.Vars.GetValueOrDefault( "RelativeRotation" ) as float[] ?? new float[3] ),
		comp.Vars.GetValueOrDefault( "RelativeLocation" ) as float[] ?? new float[3], comp.Vars.GetValueOrDefault( "RelativeScale3D" ) as float[] ?? new[] { 1f, 1f, 1f } );

	/// <summary>Calls a native as the host would (through whatever shim is registered now, so the host's effect wrappers apply).</summary>
	static object Native( KCall c, string key, KObject self, params object[] args ) =>
		c.Vm.Natives.TryGetValue( key, out var n ) ? n( new KCall { Vm = c.Vm, Key = key, Self = self, Caller = c.Caller, Args = args, Exprs = Array.Empty<KExpr>() } ) : null;

	/// <summary>
	/// A component's new relative transform, through the relative-transform shims (VM vars and, on the host, the
	/// <c>.pos</c>/<c>.rot</c>/<c>.scale</c> effects). The scale is only set when it changes.
	/// </summary>
	static void SetRelative( KCall c, KObject comp, float[] rel )
	{
		if ( comp == null ) return;
		var oldScale = comp.Vars.GetValueOrDefault( "RelativeScale3D" ) as float[] ?? new[] { 1f, 1f, 1f };
		Native( c, "SceneComponent.K2_SetRelativeLocation", comp, rel[4..7], false, null, false );
		Native( c, "SceneComponent.K2_SetRelativeRotation", comp, Rotator( rel[..4] ), false, null, false );
		if ( !oldScale.SequenceEqual( rel[7..10] ) ) Native( c, "SceneComponent.SetRelativeScale3D", comp, rel[7..10] );
	}

	/// <summary>
	/// A component's new world transform as a relative one: its parent's world transform is its current world pose with its
	/// current relative transform taken out (World = Relative * Parent).
	/// </summary>
	// shortcut: the parent is derived from the component's own pose, so a component whose pose is stale this frame (an effect not applied yet) gets a stale parent; fine for one move per frame (every B4 caller)
	static void SetWorld( KCall c, KObject comp, float[] world )
	{
		if ( comp == null ) return;
		var parent = Compose( RelativeTo( IdentityTransform(), RelativeOf( comp ) ), PoseOf( comp ) );
		SetRelative( c, comp, RelativeTo( world, parent ) );
	}

	// ---- collision object types and the VM-side queries ----

	/// <summary>
	/// EObjectTypeQuery (ObjectTypeQuery1 = 0, ...) to ECollisionChannel, from VotV's DefaultEngine.ini: the engine object
	/// channels WorldStatic, WorldDynamic, Pawn, PhysicsBody, Vehicle, Destructible, then VotV's object channels "trigger"
	/// (GameTraceChannel2) and "portalFrame" (GameTraceChannel3). lib_obj_C.obj_static is [0], obj_trigger [6].
	/// </summary>
	public static readonly int[] ObjectTypeChannels = { 0, 1, 2, 5, 6, 7, 15, 16 };

	/// <summary>The collision channels a query's ObjectTypes array asks for.</summary>
	public static HashSet<int> QueryChannels( object objectTypes ) =>
		(objectTypes as List<object> ?? new List<object>()).Select( I ).Where( i => i >= 0 && i < ObjectTypeChannels.Length ).Select( i => ObjectTypeChannels[i] ).ToHashSet();

	static int ChannelByName( string s ) => s switch
	{
		null => -1,
		_ when s.StartsWith( "ECC_GameTraceChannel" ) && int.TryParse( s[20..], out var g ) => 13 + g,
		_ when s.StartsWith( "ECC_EngineTraceChannel" ) && int.TryParse( s[22..], out var e ) => 7 + e,
		"ECC_WorldStatic" or "WorldStatic" => 0, "ECC_WorldDynamic" or "WorldDynamic" => 1, "ECC_Pawn" or "Pawn" => 2, "ECC_Visibility" => 3,
		"ECC_Camera" => 4, "ECC_PhysicsBody" or "PhysicsBody" => 5, "ECC_Vehicle" or "Vehicle" => 6, "ECC_Destructible" or "Destructible" => 7,
		_ => -1,
	};

	/// <summary>
	/// A primitive component's object type: the last SetCollisionObjectType, else its template BodyInstance (ObjectType for a
	/// Custom profile, else the named profile's type), else the class default: shapes are OverlapAllDynamic and meshes
	/// BlockAllDynamic, both WorldDynamic.
	/// </summary>
	public static int ObjectChannel( KObject comp )
	{
		if ( comp?.Vars.GetValueOrDefault( "@ObjectType" ) is byte set ) return set;
		if ( comp?.Vars.GetValueOrDefault( "BodyInstance" ) is PropertyBag body )
		{
			var profile = body.Get<string>( "CollisionProfileName" );
			var byProfile = profile switch
			{
				"NoCollision" or "OverlapAll" or "BlockAll" or "InvisibleWall" => 0,
				"Pawn" or "Spectator" or "CharacterMesh" => 2,
				"Ragdoll" or "PhysicsActor" => 5,
				null or "Custom" => -1,
				_ => 1,
			};
			if ( byProfile >= 0 ) return byProfile;
			if ( ChannelByName( body.Get<object>( "ObjectType" )?.ToString() ) is var named and >= 0 ) return named;
		}
		return 1;
	}

	/// <summary>A VM actor's primitive components that collide (its SCS components; NoCollision ones are skipped).</summary>
	static IEnumerable<KObject> Primitives( KObject actor ) => actor is not BpInstance bi ? Enumerable.Empty<KObject>()
		: bi.Class.Chain().SelectMany( k => k.Components ).Where( v => v.Var != null ).Select( v => bi.Vars.GetValueOrDefault( v.Var ) as KObject )
			.Where( o => o != null && o.IsA( "PrimitiveComponent" ) && CollisionEnabled( o ) != 0 );

	/// <summary>A shape's local half extent (box: BoxExtent; sphere: SphereRadius on every axis), or null for a shape the VM has no geometry for.</summary>
	static float[] Extent( KObject comp ) =>
		comp.IsA( "BoxComponent" ) ? comp.Vars.GetValueOrDefault( "BoxExtent" ) as float[] ?? new[] { 32f, 32f, 32f }
		: comp.IsA( "SphereComponent" ) ? Enumerable.Repeat( comp.Vars.GetValueOrDefault( "SphereRadius" ) is { } r ? F( r ) : 32f, 3 ).ToArray()
		: null;

	/// <summary>
	/// A ray or sphere sweep against the VM actors' box and sphere components (headless; the host traces the scene):
	/// the nearest blocking hit on the asked channels, or null.
	/// </summary>
	// shortcut: only box and sphere components have VM geometry (spheres are tested as boxes, a sweep inflates the box by the radius); meshes and the level need the host's scene trace
	public static PropertyBag TraceActors( KismetVm vm, float[] start, float[] end, float radius, HashSet<int> channels, ICollection<KObject> ignore )
	{
		PropertyBag best = null;
		var bestT = float.MaxValue;
		foreach ( var a in vm.Actors.Where( a => !a.Destroyed && !ignore.Contains( a ) ) )
			foreach ( var comp in Primitives( a ).Where( p => channels.Contains( ObjectChannel( p ) ) ) )
			{
				if ( Extent( comp ) is not { } e ) continue;
				var pose = PoseOf( comp );
				var (s, d) = (InverseTransformPosition( pose, start ), Sub3( InverseTransformPosition( pose, end ), InverseTransformPosition( pose, start ) ));
				float tmin = 0, tmax = 1;
				var axis = -1;
				var ok = true;
				for ( var i = 0; i < 3 && ok; i++ )
				{
					var half = e[i] + radius * SafeRecip( MathF.Abs( pose[7 + i] ) );
					if ( MathF.Abs( d[i] ) < 1e-8f ) { ok = MathF.Abs( s[i] ) <= half; continue; }
					var (t1, t2) = ((-half - s[i]) / d[i], (half - s[i]) / d[i]);
					if ( t1 > t2 ) (t1, t2) = (t2, t1);
					if ( t1 > tmin ) (tmin, axis) = (t1, i);
					tmax = MathF.Min( tmax, t2 );
					ok = tmin <= tmax;
				}
				if ( !ok || tmin >= bestT ) continue;
				bestT = tmin;
				var n = new float[3];
				if ( axis >= 0 ) n[axis] = d[axis] > 0 ? -1 : 1; // the face the trace entered
				var normal = Rotate( pose[..4], n );
				var at = Add3( start, Mul3( Sub3( end, start ), tmin ) );
				best = HitResult( a, comp, at, normal, start, end );
				best["ImpactPoint"] = Sub3( at, Mul3( normal, radius ) );
				best["bStartPenetrating"] = axis < 0;
			}
		return best;
	}

	/// <summary>The VM actors with a box or sphere component on the asked channels within the sphere (headless; the host asks the scene).</summary>
	public static IEnumerable<KObject> OverlapActors( KismetVm vm, float[] center, float radius, HashSet<int> channels ) =>
		vm.Actors.Where( a => !a.Destroyed && Primitives( a ).Any( comp =>
		{
			if ( !channels.Contains( ObjectChannel( comp ) ) || Extent( comp ) is not { } e ) return false;
			var pose = PoseOf( comp );
			var local = InverseTransformPosition( pose, center );
			var closest = TransformPosition( pose, new[] { Math.Clamp( local[0], -e[0], e[0] ), Math.Clamp( local[1], -e[1], e[1] ), Math.Clamp( local[2], -e[2], e[2] ) } );
			var off = Sub3( closest, center );
			return Dot3( off, off ) <= radius * radius;
		} ) );

	/// <summary>The actors a query leaves out: ActorsToIgnore, plus, with bIgnoreSelf, the world context object's actor (a component's owner).</summary>
	static HashSet<KObject> Ignored( KCall c, int list, bool self )
	{
		var set = (c.Args[list] as List<object> ?? new List<object>()).OfType<KObject>().ToHashSet();
		var context = c.Args[0] as KObject ?? c.Caller;
		if ( self && context != null ) set.Add( context.Vars.GetValueOrDefault( "@Owner" ) as KObject ?? context );
		return set;
	}

	/// <summary>mainPlayer_C.isExhausted's rule (saveSlot health ≤ 25, sleep ≤ 15 or food ≤ 10) and the hint it shows: injured, then hungry, then tired.</summary>
	public static (bool Exhausted, string Hint) Exhausted( float health, float sleep, float food ) =>
		(health <= 25 || sleep <= 15 || food <= 10, health <= 25 ? "I'm too injured" : food <= 10 ? (sleep <= 15 ? "I'm too exhausted" : "I'm too hungry") : "I'm too tired");

	static void RegisterB4( KismetVm vm )
	{
		var n = vm.Natives;
		void M( string name, KNative f ) => n["KismetMathLibrary." + name] = f;

		// ---- math ----
		M( "Conv_VectorToLinearColor", c => { var v = Vec( c, 0 ); return new[] { v[0], v[1], v[2], 1f }; } );
		M( "Conv_ByteToFloat", c => (float)I( c.Args[0] ) );
		M( "Conv_VectorToRotator", c => VectorRotation( Vec( c, 0 ) ) );
		M( "BreakTransform", c => { var t = T( c, 0 ); c.Out( 1, t[4..7] ); c.Out( 2, Rotator( t[..4] ) ); c.Out( 3, t[7..10] ); return null; } );
		M( "ComposeTransforms", c => Compose( T( c, 0 ), T( c, 1 ) ) );
		M( "MakeRelativeTransform", c => RelativeTo( T( c, 0 ), T( c, 1 ) ) );
		M( "TransformLocation", c => TransformPosition( T( c, 0 ), Vec( c, 1 ) ) );
		// UKismetMathLibrary::ComposeRotators: FRotator(BQuat * AQuat), A applied first
		M( "ComposeRotators", c => Rotator( QMul( Quat( Vec( c, 1 ) ), Quat( Vec( c, 0 ) ) ) ) );
		// UKismetMathLibrary::TLerp(A, B, Alpha, InterpMode): QuatInterp (0) blends with FQuat::FastLerp (sign-corrected,
		// renormalised) and lerps translation and scale; EulerInterp (1) lerps the rotators
		// shortcut: DualQuatInterp (2) is blended as QuatInterp; no VotV caller uses it
		M( "TLerp", c =>
		{
			var (a, b, t) = (T( c, 0 ), T( c, 1 ), F( c.Args[2] ));
			float[] L( float[] x, float[] y ) => x.Zip( y, ( p, q ) => p + (q - p) * t ).ToArray();
			if ( I( c.Arg<object>( 3, 0 ) ) == 1 ) return Make( Quat( L( Rotator( a[..4] ), Rotator( b[..4] ) ) ), L( a[4..7], b[4..7] ), L( a[7..10], b[7..10] ) );
			var (qa, qb) = (a[..4], b[..4]);
			var bias = qa[0] * qb[0] + qa[1] * qb[1] + qa[2] * qb[2] + qa[3] * qb[3] >= 0 ? 1 : -1;
			var q = Enumerable.Range( 0, 4 ).Select( i => qb[i] * t + qa[i] * bias * (1 - t) ).ToArray();
			var len = MathF.Sqrt( q.Sum( x => x * x ) );
			return Make( len > 1e-8f ? q.Select( x => x / len ).ToArray() : new[] { 0f, 0, 0, 1 }, L( a[4..7], b[4..7] ), L( a[7..10], b[7..10] ) );
		} );
		// FMath::RInterpConstantTo: the current rotator when DeltaTime is 0 or it is there, the target at speed <= 0, else each
		// axis of the normalised difference clamped to speed * dt, the result normalised
		M( "RInterpTo_Constant", c =>
		{
			var (cur, target, dt, speed) = (Vec( c, 0 ), Vec( c, 1 ), F( c.Args[2] ), F( c.Args[3] ));
			if ( dt == 0 || cur.SequenceEqual( target ) ) return (float[])cur.Clone();
			if ( speed <= 0 ) return (float[])target.Clone();
			var step = speed * dt;
			return Enumerable.Range( 0, 3 ).Select( i => NormalizeAxis( cur[i] + Math.Clamp( NormalizeAxis( target[i] - cur[i] ), -step, step ) ) ).ToArray();
		} );
		// FRotator::Equals(R, Tolerance): every axis's normalised difference within the tolerance
		M( "EqualEqual_RotatorRotator", c =>
		{
			var (a, b, tol) = (Vec( c, 0 ), Vec( c, 1 ), F( c.Arg<object>( 2, 1e-4f ) ));
			return Enumerable.Range( 0, 3 ).All( i => MathF.Abs( NormalizeAxis( a[i] - b[i] ) ) <= tol );
		} );
		// IsPointInBoxWithTransform(Point, BoxWorldTransform, BoxExtent): the point in the box's space inside or on the extent
		M( "IsPointInBoxWithTransform", c =>
		{
			var (p, e) = (InverseTransformPosition( T( c, 1 ), Vec( c, 0 ) ), Vec( c, 2 ));
			return Enumerable.Range( 0, 3 ).All( i => p[i] >= -e[i] && p[i] <= e[i] );
		} );
		n["KismetStringLibrary.ToLower"] = c => (c.Args[0]?.ToString() ?? "").ToLowerInvariant();
		// UKismetTextLibrary::Conv_ObjectToText: the object's name, "None" without one
		n["KismetTextLibrary.Conv_ObjectToText"] = c => c.Args[0] is KObject o ? o.Name ?? "None" : "None";

		// ---- K2_Set*PropertyByName ----
		n["KismetSystemLibrary.SetBytePropertyByName"] = c => SetByName( c, (byte)I( c.Args[2] ) );
		n["KismetSystemLibrary.SetIntPropertyByName"] = c => SetByName( c, I( c.Args[2] ) );
		n["KismetSystemLibrary.SetFloatPropertyByName"] = c => SetByName( c, F( c.Args[2] ) );
		n["KismetSystemLibrary.SetObjectPropertyByName"] = c => SetByName( c, c.Args[2] as KObject );
		n["KismetSystemLibrary.SetClassPropertyByName"] = c => SetByName( c, c.Args[2] as KObject );
		n["KismetArrayLibrary.SetArrayPropertyByName"] = c => SetByName( c, Copy( c.Args[2] as List<object> ?? new List<object>() ) );

		// ---- actor and component transforms ----
		n["Actor.GetActorScale3D"] = c => PoseOf( c.Self )[7..10];
		n["Actor.GetActorForwardVector"] = c => Rotate( PoseOf( c.Self )[..4], new[] { 1f, 0f, 0f } );
		n["SceneComponent.K2_GetComponentRotation"] = c => Rotator( PoseOf( c.Self )[..4] );
		// K2_SetActorLocation(NewLocation, bSweep, out SweepHitResult, bTeleport) / K2_SetActorRotation(NewRotation, bTeleportPhysics):
		// the new pose through K2_SetActorTransform, whose host shim moves the scene actor, prop or player
		// shortcut: sweep is ignored (no B4 caller sweeps); the hit result stays empty
		n["Actor.K2_SetActorLocation"] = c =>
		{
			c.Out( 2, HitResult() );
			if ( c.Self == null ) return false;
			var t = (float[])PoseOf( c.Self ).Clone();
			Array.Copy( Vec( c, 0 ), 0, t, 4, 3 );
			Native( c, "Actor.K2_SetActorTransform", c.Self, t, false, null, false );
			return true;
		};
		n["Actor.K2_SetActorRotation"] = c =>
		{
			if ( c.Self == null ) return false;
			var t = (float[])PoseOf( c.Self ).Clone();
			Array.Copy( Quat( Vec( c, 0 ) ), t, 4 );
			Native( c, "Actor.K2_SetActorTransform", c.Self, t, false, null, false );
			return true;
		};
		n["SceneComponent.K2_SetRelativeTransform"] = c => { c.Out( 2, HitResult() ); SetRelative( c, c.Self, (float[])T( c, 0 ).Clone() ); return null; };
		n["SceneComponent.K2_SetWorldTransform"] = c => { c.Out( 2, HitResult() ); SetWorld( c, c.Self, (float[])T( c, 0 ).Clone() ); return null; };
		n["SceneComponent.K2_SetWorldRotation"] = c =>
		{
			c.Out( 2, HitResult() );
			if ( c.Self == null ) return null;
			var world = (float[])PoseOf( c.Self ).Clone();
			Array.Copy( Quat( Vec( c, 0 ) ), world, 4 );
			SetWorld( c, c.Self, world );
			return null;
		};
		// USceneComponent::ToggleVisibility(bPropagateToChildren): SetVisibility(!bVisible), the template's bVisible (default true) until bytecode sets it
		n["SceneComponent.ToggleVisibility"] = c =>
		{
			if ( c.Self == null ) return null;
			var on = c.Self.Vars.GetValueOrDefault( "bVisible" ) is not false;
			c.Self.Vars["bVisible"] = !on;
			return Native( c, "SceneComponent.SetVisibility", c.Self, !on, B( c.Arg<object>( 0, false ) ) );
		};

		// ---- dynamic materials: a MID keeps its parent, its parameters and the components that use it ----
		var mids = 0;
		n["KismetMaterialLibrary.CreateDynamicMaterialInstance"] = c => c.Args[1] is KObject parent
			? new KObject { Name = $"MID_{parent.Name}_{++mids}", ClassName = "MaterialInstanceDynamic", Also = new[] { "MaterialInstance", "MaterialInterface", "Object" }, Vars = { ["Parent"] = parent, ["@users"] = new List<object>() } }
			: null; // UE: no parent, no instance
		n["MaterialInstanceDynamic.SetScalarParameterValue"] = c => { if ( c.Self != null ) c.Self.Vars["@p." + (c.Args[0]?.ToString() ?? "None")] = F( c.Args[1] ); return null; };
		n["MaterialInstanceDynamic.SetVectorParameterValue"] = c => { if ( c.Self != null ) c.Self.Vars["@c." + (c.Args[0]?.ToString() ?? "None")] = (float[])(c.Args[1] as float[] ?? new float[4]).Clone(); return null; };
		n["DecalComponent.SetDecalMaterial"] = c =>
		{
			if ( c.Self == null ) return null;
			c.Self.Vars["DecalMaterial"] = c.Args[0];
			if ( c.Args[0] is KObject { ClassName: "MaterialInstanceDynamic" } mid && mid.Vars.GetValueOrDefault( "@users" ) is List<object> users && !users.Contains( c.Self ) ) users.Add( c.Self );
			return null;
		};
		// UStaticMesh::GetMaterial(MaterialIndex): the mesh's StaticMaterials slot, None out of range
		n["StaticMesh.GetMaterial"] = c => c.Self is KAsset mesh && MeshSlots( c.Vm, mesh ) is var slots && I( c.Args[0] ) is var i && i >= 0 && i < slots.Count ? slots[i] : null;

		// ---- runtime components (Actor.AddComponent from the class's NODE_Add* templates) and instanced meshes ----
		var cleanComponents = new Dictionary<BpClass, bool>();
		n["Actor.AddComponent"] = c =>
		{
			var (template, rel, deferred) = (c.Args[0]?.ToString(), (float[])T( c, 2 ).Clone(), B( c.Arg<object>( 4, false ) ));
			var owner = c.Self;
			if ( owner is not BpInstance bi || template == null ) return null;
			foreach ( var k in bi.Class.Chain() )
			{
				var i = k.Pkg.Exports.FindIndex( e => e.ObjectName == template );
				if ( i < 0 ) continue;
				var e = k.Pkg.Exports[i];
				var name = $"{owner.Name}.{template}";
				KObject comp;
				var classPath = e.ClassIndex < 0 ? k.Pkg.ImportPackagePath( e.ClassIndex ) : null;
				if ( classPath != null && !classPath.StartsWith( "/Script/" ) ) comp = c.Vm.Spawn( c.Vm.Load( classPath ), name );
				else comp = new KObject { Name = name, ClassName = e.ClassName };
				try { foreach ( var kv in (PropertyBag)c.Vm.Resolve( k.Pkg, PropertyReader.ReadTagged( k.Pkg, k.Pkg.ExportReader( e ) ) ) ) if ( !kv.Key.Contains( '[' ) ) comp.Vars[kv.Key] = Copy( kv.Value ); }
				catch ( Exception ex ) { c.Vm.Log( $"[kismet] {name}: template unreadable ({ex.Message})" ); }
				comp.Vars["@Owner"] = owner;
				comp.Vars["RelativeLocation"] = rel[4..7];
				comp.Vars["RelativeRotation"] = Rotator( rel[..4] );
				comp.Vars["RelativeScale3D"] = rel[7..10];
				comp.Pose = () => Compose( RelativeOf( comp ), PoseOf( owner ) );
				if ( !deferred ) FinishComponent( c.Vm, comp, cleanComponents );
				return comp;
			}
			c.Vm.Unbound["Actor.AddComponent (no template " + template + ")"] = c.Vm.Unbound.GetValueOrDefault( "Actor.AddComponent (no template " + template + ")" ) + 1;
			return null;
		};
		n["Actor.FinishAddComponent"] = c => { if ( c.Args[0] is KObject comp ) FinishComponent( c.Vm, comp, cleanComponents ); return null; };
		// UInstancedStaticMeshComponent::AddInstance(InstanceTransform, component space): the new index; ClearInstances empties the list
		n["HierarchicalInstancedStaticMeshComponent.AddInstance"] = c =>
		{
			if ( c.Self == null ) return -1;
			if ( c.Self.Vars.GetValueOrDefault( "@Instances" ) is not List<object> list ) c.Self.Vars["@Instances"] = list = new List<object>();
			list.Add( (float[])T( c, 0 ).Clone() );
			return list.Count - 1;
		};
		n["HierarchicalInstancedStaticMeshComponent.ClearInstances"] = c => { c.Self?.Vars.Remove( "@Instances" ); return null; };

		// ---- traces and overlaps (VM actors headless; the host's TraceHook/OverlapHook ask the scene) ----
		object Trace( KCall c, float radius, int types, int ignore, int self, int outHit )
		{
			var (start, end) = (Vec( c, 1 ), Vec( c, 2 ));
			var (channels, skip) = (QueryChannels( c.Args[types] ), Ignored( c, ignore, B( c.Arg<object>( self, true ) ) ));
			var hit = c.Vm.TraceHook != null ? c.Vm.TraceHook( start, end, radius, channels, skip ) : TraceActors( c.Vm, start, end, radius, channels, skip );
			c.Out( outHit, hit ?? HitResult() );
			return hit != null;
		}
		// LineTraceSingleForObjects(WorldContext, Start, End, ObjectTypes, bTraceComplex, ActorsToIgnore, DrawDebugType, out OutHit, bIgnoreSelf, ...)
		n["KismetSystemLibrary.LineTraceSingleForObjects"] = c => Trace( c, 0, 3, 5, 8, 7 );
		// SphereTraceSingleForObjects(WorldContext, Start, End, Radius, ObjectTypes, bTraceComplex, ActorsToIgnore, DrawDebugType, out OutHit, bIgnoreSelf, ...)
		n["KismetSystemLibrary.SphereTraceSingleForObjects"] = c => Trace( c, F( c.Args[3] ), 4, 6, 9, 8 );
		// SphereOverlapActors(WorldContext, SpherePos, SphereRadius, ObjectTypes, ActorClassFilter, ActorsToIgnore, out OutActors): true when any
		n["KismetSystemLibrary.SphereOverlapActors"] = c =>
		{
			var (center, radius, channels) = (Vec( c, 1 ), F( c.Args[2] ), QueryChannels( c.Args[3] ));
			var skip = Ignored( c, 5, false );
			var cls = (c.Args[4] as KObject)?.Name;
			var found = (c.Vm.OverlapHook != null ? c.Vm.OverlapHook( center, radius, channels ) : OverlapActors( c.Vm, center, radius, channels ))
				.Where( a => !skip.Contains( a ) && (cls == null || a.IsA( cls )) ).Distinct().Cast<object>().ToList();
			c.Out( 6, found );
			return found.Count > 0;
		};

		// ---- JSONParser plugin (VotV's save strings for grime, chip piles and server floppies) ----
		void J( string name, KNative f ) => n["JSONParserBPLibrary." + name] = f;
		J( "MakeJson_Object", c => KismetJson.Make( c.Args ) );
		J( "BreakJson_Object", c =>
		{
			var outs = KismetJson.Break( c.Args[0] as KJson );
			for ( var i = 0; i < outs.Length; i++ ) c.Out( i + 1, outs[i] );
			return null;
		} );
		// JsonObjectToString(out successful, JsonObject, bPretty, ...): VotV saves pretty strings
		J( "JsonObjectToString", c =>
		{
			c.Out( 0, c.Args[1] is KJson );
			return c.Args[1] is KJson j ? KismetJson.Write( j.Value, B( c.Arg<object>( 2, true ) ) ) : "";
		} );
		// JsonStringToObject(String, ..., out successful): a malformed string fails (grime then hints "Convertion from JSON: failed!")
		J( "JsonStringToObject", c =>
		{
			var ok = KismetJson.TryParse( c.Args[0]?.ToString(), out var v ) && v is List<KeyValuePair<string, object>> or List<object>;
			c.Out( 2, ok );
			return ok ? new KJson { Value = v } : new KJson();
		} );
		// StructToJsonObject(Struct): the struct's members by authored name; the struct type comes from the argument's declaration
		J( "StructToJsonObject", c =>
		{
			var (pkg, f) = c.ArgField( 0 );
			return new KJson { Value = KismetJson.StructToJson( c.Vm, pkg, f?.Ref ?? 0, c.Args[0] as PropertyBag ) };
		} );
		// PrepareStructToFillItWithJson(Struct) hands back a handle to the struct (by reference); FillStructWithJson(handle, JsonObject) fills it
		var pending = new Dictionary<string, (PropertyBag Bag, UnrealPackage Pkg, int Ref)>();
		J( "PrepareStructToFillItWithJson", c =>
		{
			var (pkg, f) = c.ArgField( 0 );
			if ( c.Args[0] is not PropertyBag bag || f == null ) return "";
			pending.Clear(); // the plugin keeps one pending struct; the next Fill takes it
			var handle = "struct:" + bag.StructName;
			pending[handle] = (bag, pkg, f.Ref);
			return handle;
		} );
		J( "FillStructWithJson", c =>
		{
			if ( c.Args[0] is string handle && pending.Remove( handle, out var p ) && c.Args[1] is KJson j ) KismetJson.FillStruct( c.Vm, p.Pkg, p.Ref, p.Bag, j.Value );
			return null;
		} );

		// ---- mainGamemode bridges that run on the gamemode bridge object ----
		// itemBuried(actor, dirthole): @theItemWasBuried.Broadcast(dirthole, actor)
		n["mainGamemode_C.itemBuried"] = c =>
		{
			if ( c.Self?.Vars.GetValueOrDefault( "theItemWasBuried" ) is List<KDelegate> list )
				foreach ( var d in list.ToList() ) c.Vm.Call( d.Target, d.Function, c.Arg<object>( 1 ), c.Arg<object>( 0 ) );
			return null;
		};
		// calcServerEff / getRandomServerMinigameType: mainGamemode's own bytecode run with the bridge object as self (they read
		// only @servers, lib_C.countServerEff and @gameInstance.@gameRules)
		BpClass Gamemode( KCall c ) { try { return c.Vm.Load( "VotV/Content/main/mainGamemode" ); } catch { return null; } }
		n["mainGamemode_C.calcServerEff"] = c => { if ( c.Self != null && Gamemode( c ) is { } gm ) c.Vm.CallAs( c.Self, gm, "calcServerEff" ); return null; };
		n["mainGamemode_C.getRandomServerMinigameType"] = c =>
		{
			var locals = c.Self != null && Gamemode( c ) is { } gm ? c.Vm.CallAs( c.Self, gm, "getRandomServerMinigameType" ) : null;
			c.Out( 0, locals?.GetValueOrDefault( "minigame" ) ?? -1 );
			c.Out( 1, locals?.GetValueOrDefault( "skip" ) ?? true );
			return null;
		};
		// checkFordDishes: while any dish still moves, nothing; else @dishesStop.Broadcast(), then mainGamemode renders the
		// signal it found (space renderer, object renderer, signalFound), which the hand-ported receiver does its own way
		n["mainGamemode_C.checkFordDishes"] = c =>
		{
			if ( c.Self == null || (c.Self.Vars.GetValueOrDefault( "activeDishes" ) as List<object>)?.Any( B ) == true ) return null;
			if ( c.Self.Vars.GetValueOrDefault( "dishesStop" ) is List<KDelegate> list ) foreach ( var d in list.ToList() ) c.Vm.Call( d.Target, d.Function );
			c.Vm.Unbound["mainGamemode_C.checkFordDishes (signal render: hand-port receiver)"] = c.Vm.Unbound.GetValueOrDefault( "mainGamemode_C.checkFordDishes (signal render: hand-port receiver)" ) + 1;
			return null;
		};
	}

	/// <summary>
	/// FinishAddComponent: a Blueprint component begins play (UActorComponent::BeginPlay runs ReceiveBeginPlay) when its
	/// class's census is clean; otherwise it stays inert and is counted as an unbound component, like a narrow spawn.
	/// </summary>
	// shortcut: a component's tick uses the actor tick rules (PrimaryComponentTick is not read separately); check when a translated component ticks
	static void FinishComponent( KismetVm vm, KObject comp, Dictionary<BpClass, bool> clean )
	{
		if ( comp is not BpInstance bi || vm.Actors.Contains( bi ) ) return;
		if ( !clean.TryGetValue( bi.Class, out var ok ) )
		{
			try { ok = KCensus.Run( vm, bi.Class, Array.Empty<string>() ).Clean; } catch { ok = false; }
			clean[bi.Class] = ok;
		}
		if ( ok ) vm.BeginPlay( bi );
		else vm.Unbound["unbound component " + bi.ClassName] = vm.Unbound.GetValueOrDefault( "unbound component " + bi.ClassName ) + 1;
	}

	/// <summary>A static mesh asset's material slots (StaticMaterials), cached per mesh.</summary>
	static List<object> MeshSlots( KismetVm vm, KAsset mesh )
	{
		if ( vm.MeshSlotCache.TryGetValue( mesh.Path, out var slots ) ) return slots;
		slots = new List<object>();
		try
		{
			var pkg = vm.Open( PakPath( mesh.Path ) );
			var bag = PropertyReader.ReadTagged( pkg, pkg.ExportReader( pkg.FindExport( "StaticMesh" ) ) );
			slots = bag.Array( "StaticMaterials" ).OfType<PropertyBag>().Select( m => vm.Resolve( pkg, m.Get<object>( "MaterialInterface" ) ) ).ToList();
		}
		catch ( Exception ex ) { vm.Log( $"[kismet] {mesh.Path}: material slots unreadable ({ex.Message})" ); }
		return vm.MeshSlotCache[mesh.Path] = slots;
	}
}

public sealed partial class KismetVm
{
	/// <summary>Host: a scene trace (start, end, sweep radius, collision channels, actors to ignore) giving the nearest hit or null; null runs the VM-only KismetLib.TraceActors.</summary>
	public Func<float[], float[], float, HashSet<int>, ICollection<KObject>, PropertyBag> TraceHook;
	/// <summary>Host: the actors in the scene overlapping a sphere on the channels; null runs the VM-only KismetLib.OverlapActors.</summary>
	public Func<float[], float, HashSet<int>, IEnumerable<KObject>> OverlapHook;
	internal readonly Dictionary<string, List<object>> MeshSlotCache = new( StringComparer.OrdinalIgnoreCase );
}
