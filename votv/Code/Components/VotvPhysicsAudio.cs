using System;
using Votv.Unreal;

namespace Votv;

/// <summary>
/// Real VotV impact sounds for a prop or hinged door that's in play. Attached lazily (grabbed, dropped, spawned, knocked),
/// so the map's sleeping props carry nothing; it has no per-frame work. Whoever simulates the body plays for everyone.
/// The sound is the list_physSound row of the mesh's slot-0 physical material (comp_physicsImpact; docs/physics-sounds.md).
/// shortcut: collision events only, so a door stopped purely by its joint limit is silent; watch its angular velocity if needed.
/// </summary>
[Title( "VotV Physics Audio" ), Category( "Voices of the Void" ), Icon( "volume_up" )]
public sealed class VotvPhysicsAudio : Component, Component.ICollisionListener
{
	/// <summary>Closing speeds in in/s: quieter than the first is silent, the second is full volume. canHit_0 re-arms after 0.1 s.</summary>
	const float MinSpeed = 45, FullSpeed = 350, Interval = .1f;

	TimeSince _sinceSound = 1;
	TimeSince _sinceImpact = 1;
	VotvCatalog.PhysSound _row;

	public static void Attach( Rigidbody body )
	{
		// The ATV has its own audio, and ragdolls aren't props.
		if ( !body.IsValid() || body.GameObject.GetComponentInParent<VotvAtv>().IsValid()
			|| body.GameObject.GetComponentInParent<PlayerController>().IsValid() ) return;
		body.GameObject.GetOrAddComponent<VotvPhysicsAudio>();
	}

	void ICollisionListener.OnCollisionStart( Collision collision )
	{
		if ( Networking.IsHost && GetComponent<VotvPropMeta>().IsValid() && !GetComponent<VotvBreakable>().IsValid() )
			VotvBreakable.ProcessImpact( collision, null, ref _sinceImpact );
		var speed = MathF.Abs( collision.Contact.NormalSpeed );
		if ( IsProxy || !(speed >= MinSpeed) || _sinceSound < Interval ) return;
		// Bumping into whoever carries it isn't an impact.
		var other = collision.Other.GameObject;
		if ( other.IsValid() && other.GetComponentInParent<PlayerController>().IsValid() ) return;
		_sinceSound = 0;
		_row ??= VotvModel.PhysSound( VotvInventory.ModelOf( GameObject ) );
		var hard = Math.Clamp( (speed - MinSpeed) / (FullSpeed - MinSpeed), 0, 1 );
		var at = collision.Contact.Point;
		Play( _row.Impact, at, .25f + .75f * hard );
		// staticSound: striking something that isn't simulating also plays that surface's own row impact, at full volume.
		if ( _row.StaticSound && other.IsValid() && collision.Other.Body is not { BodyType: PhysicsBodyType.Dynamic }
			&& VotvModel.PhysSound( (collision.Other.Collider as ModelCollider)?.Model ).Impact is { } surface )
			Play( surface, at, 1 );
	}

	/// <summary>Pitch 1 and att_default as in VotV; the cue does its own randomising.</summary>
	void Play( string sound, Vector3 at, float volume )
	{
		if ( sound is null ) return;
		// A body that isn't networked is simulated separately on every machine, so each hears only its own.
		if ( GameObject.Network.Active ) VotvAudio.PlayNetworked( sound, at, volume, 1, 900, VotvAudio.DefaultAttenuation );
		else VotvAudio.Play( sound, at, volume, 1, 900, VotvAudio.DefaultAttenuation );
	}
}
