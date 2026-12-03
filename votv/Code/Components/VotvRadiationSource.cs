using System;

namespace Votv;

#if VOTV_TRUSTED
// The client DLL build doesn't run s&box's source generator, so tick subscription is declared by hand (see VotvCaveGenerator).
public sealed partial class VotvRadiationSource : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// comp_radiation on a cave crystal: Geiger clicks (mainPlayer.radiationDetected's geiger1-3, chance (1 - d/radius)^3)
/// and radiation damage up close, plus the crystal's glow, culled by distance and put out when the crystal breaks.
/// Runs on every client for its own camera, so each player hears and takes only their own dose.
/// </summary>
[Title( "VotV Radiation Source" ), Category( "Voices of the Void" ), Icon( "warning" )]
public sealed partial class VotvRadiationSource : Component
{
	/// <summary>comp_radiation strength (prop_radCrystal 0.04, shard 0.01); 0 = glow only.</summary>
	[Property] public float Strength { get; set; } = 0.075f;
	/// <summary>comp_radiation radius, 5000 cm, in inches.</summary>
	[Property] public float Radius { get; set; } = 5000 * UnrealSpace.Scale;
	/// <summary>Within this many inches the dose hurts.</summary>
	[Property] public float DamageRadius { get; set; } = 120;
	/// <summary>Glow lights farther than this from the camera are off.</summary>
	[Property] public float LightDistance { get; set; } = 1400;

	/// <summary>Health per second at contact per unit of strength (prop_radCrystal: 2 HP/s).</summary>
	const float DamageRate = 50;
	const float Interval = 0.1f;

	TimeUntil _next;

	public float DoseAt( Vector3 pos )
	{
		if ( Strength <= 0 || GetComponent<VotvBreakable>() is { Broken: true } ) return 0f;
		var d = pos.Distance( WorldPosition );
		if ( d >= Radius ) return 0f;
		return Strength * (1f - d / Radius);
	}

	protected override void OnUpdate()
	{
		if ( _next > 0 ) return;
		_next = Interval;
		var camera = Scene.Camera;
		if ( !camera.IsValid() ) return;
		var broken = GetComponent<VotvBreakable>() is { Broken: true };
		// shortcut: the camera stands in for the local player (third person reads a little farther); use the local PlayerController if that matters.
		var distance = camera.WorldPosition.Distance( WorldPosition );

		var light = Components.Get<PointLight>( FindMode.EverythingInDescendants );
		if ( light.IsValid() ) light.Enabled = !broken && distance < LightDistance;
		if ( broken || Strength <= 0 || distance >= Radius ) return;

		var near = 1 - distance / Radius;
		if ( Random.Shared.NextSingle() < near * near * near )
			VotvAudio.Play( "/Game/audio/effects/geiger" + Random.Shared.Next( 1, 4 ), camera.WorldPosition, 0.5f );
		if ( distance < DamageRadius )
			VotvShared.DamagePlayer?.Invoke( Strength * DamageRate * (1 - distance / DamageRadius) * Interval, "Radiation" );
	}
}
