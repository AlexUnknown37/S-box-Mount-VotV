using System;

namespace Votv;

/// <summary>
/// VotV's explosive props (<c>prop_bombBarrel_C</c>, <c>prop_pipebomb*</c>, <c>prop_grenade*</c>, <c>prop_landmine</c>).
/// Detonates when struck/damaged (via <see cref="Damage"/> or hard impact), launching nearby rigidbodies,
/// damaging breakables and players within blast radius, playing explosion audio, and spawning a brief blast flash.
/// </summary>
[Title( "VotV Explosive" ), Category( "Voices of the Void" ), Icon( "local_fire_department" )]
public sealed class VotvExplosive : Component, Component.ICollisionListener
{
	[Property] public float BlastRadius { get; set; } = 320f;
	[Property] public float BlastDamage { get; set; } = 65f;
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
		var pos = WorldPosition;
		BroadcastBlast( pos );
		// Physics impulse + chain detonation + breakable damage on host
		foreach ( var body in Scene.GetAllComponents<Rigidbody>() )
		{
			if ( !body.IsValid() || !body.MotionEnabled || body.GameObject == GameObject ) continue;
			var delta = body.WorldPosition - pos;
			var dist = delta.Length;
			if ( dist > BlastRadius || dist < 1f ) continue;
			var falloff = 1f - dist / BlastRadius;
			body.Sleeping = false;
			body.Velocity += (delta / dist + Vector3.Up * .45f).Normal * (520f * falloff);
		}
		foreach ( var other in Scene.GetAllComponents<VotvExplosive>().ToList() )
			if ( other.IsValid() && other != this && other.WorldPosition.Distance( pos ) < BlastRadius * .85f )
				other.Damage( BlastDamage );
		foreach ( var brk in Scene.GetAllComponents<VotvBreakable>().ToList() )
			if ( brk.IsValid() && brk.GameObject != GameObject && brk.WorldPosition.Distance( pos ) < BlastRadius * .85f )
				brk.RequestDamage( BlastDamage, pos );
		GameObject.Destroy();
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void BroadcastBlast( Vector3 pos )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvExplosive>()?.GetMethod( nameof( BroadcastBlast ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = this, MethodIdentity = method.Identity, MethodName = nameof( BroadcastBlast ), TypeName = typeof( VotvExplosive ).FullName,
				Attributes = new Attribute[] { new Rpc.BroadcastAttribute( NetFlags.HostOnly | NetFlags.Reliable ) }, Resume = () => DoBlastVisual( pos )
			};
			__rpc_Wrapper( in wrapped, pos );
			return;
		}
#endif
		DoBlastVisual( pos );
	}

	void DoBlastVisual( Vector3 pos )
	{
		VotvAudio.Play( "/Game/audio/effects/explosion", pos, 1.15f, Random.Shared.Float( .9f, 1.1f ), 3200f );
		// Local player blast damage & knockback
		var local = Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => p.IsValid() && !p.IsProxy );
		if ( local.IsValid() )
		{
			var dist = local.WorldPosition.Distance( pos );
			if ( dist < BlastRadius )
			{
				var falloff = 1f - dist / BlastRadius;
				VotvShared.DamagePlayer?.Invoke( BlastDamage * falloff, "Explosion" );
				if ( local.Body.IsValid() )
					local.Body.Velocity += ((local.WorldPosition - pos).Normal + Vector3.Up * .45f).Normal * (380f * falloff);
			}
		}
	}
}
