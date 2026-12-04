using System;

namespace Votv;

/// <summary>
/// VotV's explosive props (<c>prop_bombBarrel_C</c>, <c>prop_pipebomb*</c>, <c>prop_grenade*</c>, <c>prop_landmine</c>).
/// Detonates when struck/damaged (via <see cref="Damage"/> or hard impact) as VotV's <c>explosion_C</c>; anything else
/// that blows up (gas cans, the ATV) calls <see cref="Explode"/> directly. See docs/explosions.md.
/// </summary>
[Title( "VotV Explosive" ), Category( "Voices of the Void" ), Icon( "local_fire_department" )]
public sealed class VotvExplosive : Component, Component.ICollisionListener
{
	[Property] public float Health { get; set; } = 25f;

	bool _exploded;

	public void Damage( float amount )
	{
		if ( _exploded ) return;
		Health -= amount;
		if ( Health <= 0f ) RequestDetonate();
	}

	public void OnCollisionStart( Collision c )
	{
		if ( _exploded || !Networking.IsHost ) return;
		var speed = c.Contact.Speed.Length;
		if ( speed > 380f ) HostDetonate();
	}

	[Rpc.Host]
	public void RequestDetonate()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvExplosive>()?.GetMethod( nameof( RequestDetonate ) );
		if ( method == null ) { if ( Networking.IsHost ) HostDetonate(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestDetonate ), TypeName = typeof( VotvExplosive ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostDetonate
		};
		__rpc_Wrapper( in wrapped );
#else
		HostDetonate();
#endif
	}

	void HostDetonate()
	{
		if ( !Networking.IsHost || _exploded ) return;
		_exploded = true;
		var pos = GameObject.GetBounds().Center;
		// Each Blueprint's explosion_C spawn: prop_pipebomb sets force 2500, radius 1500, damage 100; prop_bombBarrel adds
		// fireStrength .5 / fireFuel 20; prop_grenade (Force 10000, Damage 50) and prop_landmine keep explosion_C's defaults.
		var cls = GetComponent<VotvPropMeta>()?.ActorClass;
		if ( cls is "prop_pipebomb_C" or "prop_pipebomb_sticky_C" ) Explode( Scene, pos, 2500, 1500, 100, ignore: GameObject );
		else if ( cls == "prop_bombBarrel_C" ) Explode( Scene, pos, fireStrength: .5f, fireFuel: 20, ignore: GameObject );
		else Explode( Scene, pos, ignore: GameObject );
		GameObject.Destroy();
	}

	/// <summary>
	/// Host: VotV's explosion_C at <paramref name="pos"/>, with its spawn values in Unreal units (force kg·cm/s, radius cm;
	/// defaults are explosion_C's own). <paramref name="scale"/> is the spawned actor's scale, which widens radius and force.
	/// Pushes bodies, damages breakables and explosives, and tells every machine to show it and hurt its own player.
	/// The caller removes its own object (<paramref name="ignore"/>), which the blast skips.
	/// </summary>
	public static void Explode( Scene scene, Vector3 pos, float force = 10000, float radius = 1000, float damage = 50,
		float fireStrength = 0, float fireFuel = 0, float scale = 1, GameObject ignore = null )
	{
		if ( !Networking.IsHost || scene is null || !float.IsFinite( pos.x + pos.y + pos.z ) ) return;
		var range = radius * scale * UnrealSpace.Scale;
		force *= scale;
		if ( Networking.IsActive ) Blast( pos, range, force, damage, fireStrength, fireFuel );
		else LocalBlast( pos, range, force, damage, fireStrength, fireFuel );
		if ( !(range > 0) ) return;
		bool Skip( GameObject go ) => ignore.IsValid() && (go == ignore || ignore.IsDescendant( go ));

		// RadialForce.FireImpulse: linear falloff, not a velocity change, so Δv = force·(1 − d/R) / mass in cm/s.
		foreach ( var body in scene.GetAllComponents<Rigidbody>() )
		{
			if ( !body.IsValid() || !body.MotionEnabled || body.IsProxy || Skip( body.GameObject ) ) continue;
			var delta = body.WorldPosition - pos;
			var reach = 1 - delta.Length / range;
			if ( reach <= 0 || delta.Length < .01f ) continue;
			body.Sleeping = false;
			// shortcut: launch speed capped at 3000 in/s so light props don't tunnel through walls; raise if VotV parity matters more.
			body.Velocity += delta.Normal * MathF.Min( force * reach / MathF.Max( body.Mass, .1f ) * UnrealSpace.Scale, 3000 );
		}

		// explosion_C: each int_objects actor in range with nothing in between takes damage·clamp(1 − d/R)³, d from its closest point.
		float Hurt( GameObject go )
		{
			var bounds = go.GetBounds();
			var reach = Math.Clamp( 1 - bounds.ClosestPoint( pos ).Distance( pos ) / range, 0, 1 );
			return reach > 0 && Clear( scene, pos, bounds.Center, go, ignore ) ? damage * reach * reach * reach : 0;
		}
		foreach ( var other in scene.GetAllComponents<VotvExplosive>().ToList() )
			if ( other.IsValid() && !other._exploded && !Skip( other.GameObject ) && Hurt( other.GameObject ) is > 0f and var hit ) other.Damage( hit );
		foreach ( var brk in scene.GetAllComponents<VotvBreakable>().ToList() )
			if ( brk.IsValid() && !brk.Broken && !Skip( brk.GameObject ) && Hurt( brk.GameObject ) is > 0f and var hit ) brk.HostDamage( hit, pos );
	}

	/// <summary>explosion_C's wall check: a trace from the blast to the target that hits world geometry blocks it.</summary>
	static bool Clear( Scene scene, Vector3 from, Vector3 to, GameObject target, GameObject source = null )
	{
		var trace = scene.Trace.Ray( from, to ).IgnoreDynamic().IgnoreGameObjectHierarchy( target );
		return !(source.IsValid() ? trace.IgnoreGameObjectHierarchy( source ) : trace).Run().Hit;
	}

	/// <summary>Every machine shows the blast and applies it to its own player.</summary>
	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public static void Blast( Vector3 pos, float range, float force, float damage, float fireStrength, float fireFuel )
	{
#if VOTV_TRUSTED
		// No RPC source rewriter in the standalone DLL: a static RPC goes through Rpc.OnCallRpc (incoming calls re-enter here).
		var method = Game.TypeLibrary.GetType<VotvExplosive>()?.GetMethod( nameof( Blast ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = null, MethodIdentity = method.Identity, MethodName = nameof( Blast ), TypeName = typeof( VotvExplosive ).FullName,
				Attributes = new Attribute[] { new Rpc.BroadcastAttribute( NetFlags.HostOnly | NetFlags.Reliable ) },
				Resume = () => LocalBlast( pos, range, force, damage, fireStrength, fireFuel )
			};
			Rpc.OnCallRpc( wrapped, pos, range, force, damage, fireStrength, fireFuel );
			return;
		}
#endif
		LocalBlast( pos, range, force, damage, fireStrength, fireFuel );
	}

	static void LocalBlast( Vector3 pos, float range, float force, float damage, float fireStrength, float fireFuel )
	{
		if ( !float.IsFinite( pos.x + pos.y + pos.z ) || !float.IsFinite( range ) || !float.IsFinite( force ) || !float.IsFinite( damage )
			|| !float.IsFinite( fireStrength ) || !float.IsFinite( fireFuel ) || Game.ActiveScene is not { } scene ) return;
		(range, force, damage) = (Math.Clamp( range, 0, 20000 ), Math.Clamp( force, 0, 1e6f ), Math.Clamp( damage, 0, 1000 ));
		// explosion_C's two audio components (explosionEcho at 0.75 volume) and its PointLight (color 1, .718, .247; 2000 cm).
		VotvAudio.Play( "/Game/audio/effects/explosion_Cue", pos, 1f, 1f, 3200f );
		VotvAudio.Play( "/Game/audio/effects/explosionEcho_Cue", pos, .75f, 1f, 25000 * UnrealSpace.Scale );
		var flash = new GameObject( true, "Explosion flash" ) { WorldPosition = pos, NetworkMode = NetworkMode.Never };
		var light = flash.AddComponent<PointLight>();
		(light.LightColor, light.Radius) = (new Color( 1f, .718f, .247f ) * 12f, 2000 * UnrealSpace.Scale);
		flash.AddComponent<TemporaryEffect>().DestroyAfterSeconds = .75f;

		if ( !(range > 0) || scene.GetAllComponents<PlayerController>().FirstOrDefault( p => p.IsValid() && !p.IsProxy ) is not { } local ) return;
		var feet = local.WorldPosition;
		var closest = feet.WithZ( Math.Clamp( pos.z, feet.z, feet.z + local.BodyHeight ) );
		var reach = Math.Clamp( 1 - MathF.Max( 0, closest.Distance( pos ) - local.BodyRadius ) / range, 0, 1 );
		if ( reach <= 0 ) return;
		// RadialForce also reaches pawns: CharacterMovement (Mass 60) takes force·(1 − d/R)/60 cm/s.
		if ( local.Body.IsValid() ) local.Body.Velocity += (closest - pos).Normal * (force * reach / 60 * UnrealSpace.Scale);
		if ( !Clear( scene, pos, feet + Vector3.Up * (local.BodyHeight * .5f), local.GameObject ) ) return;
		var falloff = reach * reach * reach;
		// mainPlayer.addDamage takes the damage as is; ignite(fuel) sets burningTime = max(fuel, burningTime).
		if ( damage > 0 ) VotvShared.DamagePlayer?.Invoke( damage * falloff, "Explosion" );
		if ( Random.Shared.Float( 0, 1 ) < falloff * fireStrength ) VotvShared.IgniteLocal?.Invoke( falloff * fireFuel );
	}
}
