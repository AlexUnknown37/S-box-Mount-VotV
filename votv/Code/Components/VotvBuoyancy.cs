using System;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvBuoyancy : Sandbox.Internal.IFixedUpdateSubscriber { }
#endif

/// <summary>
/// Floats or sinks the bodies in the map's water boxes (its child "water" triggers) by VotV's rule: waterFloatMaster.addObj
/// sets water damping, makeBoyancy reads lib.getBoyoancy for the physical material of material slot 0, and the native
/// bpCodeLib.boyoancy pushes up at the mesh's 8 bounds corners by how deep each is (docs/water.md). Only VotV static-mesh
/// props get that; players, NPCs, skinned bodies, the ATV and non-pak models keep s&amp;box's legacy WaterVolume buoyancy.
/// Runs wherever the body is simulated (skips proxies), and only for bodies touching a water box.
/// </summary>
[Title( "VotV Buoyancy" ), Category( "Voices of the Void" ), Icon( "water" )]
public sealed partial class VotvBuoyancy : Component
{
	// waterFloatMaster tick → bpCodeLib.boyoancy( ..., powerDepth 3, maxPower 300, ... )
	const float PowerDepth = 3, MaxPower = 300;
	// waterFloatMaster.addObj on entering (Remove Obj sets 0.01 / 0 on leaving; we put back what the body had)
	const float WetLinearDamping = 2, WetAngularDamping = 3;
	/// <summary>UE's gravity, cm/s²: VotV's forces are given in its units and scaled to the scene's gravity (docs/water.md).</summary>
	const float VotvGravity = 980;

	/// <summary>A body touching water: its VotV buoyancy (NaN = s&amp;box's buoyancy), dry damping, and this tick's highest surface.</summary>
	record struct Wet( float B, float Linear, float Angular, int Tick, int Box, float Surface );

	readonly List<BoxCollider> _boxes = new();
	readonly Dictionary<Rigidbody, Wet> _wet = new();
	readonly List<Rigidbody> _left = new();
	int _tick;

	protected override void OnStart()
	{
		foreach ( var box in GetComponentsInChildren<BoxCollider>() )
			if ( box.IsTrigger && box.Tags.Has( "water" ) ) _boxes.Add( box );
	}

	protected override void OnDisabled()
	{
		foreach ( var (body, wet) in _wet ) Dry( body, wet );
		_wet.Clear();
	}

	protected override void OnFixedUpdate()
	{
		var dt = Time.Delta;
		if ( dt <= 0 ) return;
		_tick++;
		var up = -Scene.PhysicsWorld.Gravity.Normal;
		for ( var i = 0; i < _boxes.Count; i++ )
		{
			var box = _boxes[i];
			if ( !box.IsValid() ) continue;
			var plane = new Plane( box.WorldPosition, up ); // where WaterVolume put its surface
			var top = box.WorldTransform.PointToWorld( box.Center + Vector3.Up * (box.Scale.z * 0.5f) ).z; // VotV's @depth_w
			foreach ( var touching in box.Touching )
			{
				var body = touching.IsValid() ? touching.GetComponentInParent<Rigidbody>() : null;
				if ( !body.IsValid() || body.IsProxy || !body.PhysicsBody.IsValid() || body.PhysicsBody.BodyType != PhysicsBodyType.Dynamic ) continue;
				var wet = _wet.TryGetValue( body, out var known ) ? known : Enter( body );
				if ( wet.Tick == _tick && wet.Box == i ) continue; // another collider of a body already seen in this box
				var first = wet.Tick != _tick;
				if ( float.IsNaN( wet.B ) ) body.ApplyBuoyancy( plane, dt ); // s&box's WaterVolume defaults, as before
				_wet[body] = wet with { Tick = _tick, Box = i, Surface = first ? top : MathF.Max( wet.Surface, top ) };
			}
		}

		_left.Clear();
		foreach ( var (body, wet) in _wet )
		{
			if ( wet.Tick != _tick ) _left.Add( body );
			else if ( !float.IsNaN( wet.B ) ) Float( body, wet.B, wet.Surface );
		}
		foreach ( var body in _left )
		{
			Dry( body, _wet[body] );
			_wet.Remove( body );
		}
	}

	Wet Enter( Rigidbody body )
	{
		var wet = new Wet( Buoyancy( body ), body.LinearDamping, body.AngularDamping, 0, -1, 0 );
		if ( !float.IsNaN( wet.B ) ) (body.LinearDamping, body.AngularDamping) = (WetLinearDamping, WetAngularDamping);
		return wet;
	}

	static void Dry( Rigidbody body, Wet wet )
	{
		if ( body.IsValid() && !float.IsNaN( wet.B ) ) (body.LinearDamping, body.AngularDamping) = (wet.Linear, wet.Angular);
	}

	/// <summary>
	/// bpCodeLib.boyoancyForce for a static mesh: at each corner of the mesh bounds, d = surface - corner z (cm),
	/// F = clamp(floor(clamp(floor(d³/3²), 0, 300) + d) · b · m, 0, floor(100 m)) · (b + 1), pushed up if F &gt; 1.
	/// b = 0 gets no force (bpCodeLib.boyoancy skips it), only the water damping.
	/// </summary>
	void Float( Rigidbody body, float b, float surface )
	{
		if ( b <= 0 || body.GetComponent<ModelRenderer>()?.Model is not { } model ) return;
		var mass = body.Mass;
		var toScene = Scene.PhysicsWorld.Gravity.Length / VotvGravity; // kg·cm/s² → kg·in/s² at the scene's gravity
		var bounds = model.Bounds;
		var transform = body.WorldTransform;
		for ( var corner = 0; corner < 8; corner++ )
		{
			var local = new Vector3( (corner & 1) == 0 ? bounds.Mins.x : bounds.Maxs.x, (corner & 2) == 0 ? bounds.Mins.y : bounds.Maxs.y,
				(corner & 4) == 0 ? bounds.Mins.z : bounds.Maxs.z );
			var point = transform.PointToWorld( local );
			var depth = (surface - point.z) / UnrealSpace.Scale;
			var power = MathF.Floor( Math.Clamp( depth * depth * depth / (PowerDepth * PowerDepth), 0, MaxPower ) ) + depth;
			var force = MathF.Floor( Math.Clamp( power * b * mass, 0, MathF.Floor( 100 * mass ) ) ) * (b + 1);
			if ( force > 1 ) body.ApplyForceAt( point, Vector3.Up * (force * toScene) );
		}
	}

	/// <summary>
	/// makeBoyancy: lib.getBoyoancy for material slot 0's physical material. NaN for bodies VotV's rule doesn't cover here.
	/// shortcut: a Blueprint's BodyInstance.PhysMaterialOverride (sled, scrapbox, laptop, roomba...) is not read; read the
	/// actor's root component template if one of those floats wrong.
	/// </summary>
	static float Buoyancy( Rigidbody body )
	{
		if ( body.GetComponent<VotvAtv>() is not null ) return float.NaN; // keeps s&box buoyancy for its floaties (VotvAtv)
		var renderer = body.GetComponent<ModelRenderer>();
		if ( renderer is null or SkinnedModelRenderer || renderer.Model is null ) return float.NaN; // players, NPCs, ragdolls
		// The mesh's slot 0 as the mount built it (shared with the physics sounds); a non-pak model keeps s&box buoyancy.
		return VotvModel.PhysicalMaterial( renderer.Model, out var physical ) ? WaterBuoyancy.Of( physical ) : float.NaN;
	}
}
