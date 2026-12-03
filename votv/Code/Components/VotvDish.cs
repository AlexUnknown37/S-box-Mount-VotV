using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvDish : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// Slews one dish toward the receiver's target with VotV 0.9.0n's staggered per-dish delay (Random(1,12) + Random(2,4) s),
/// per-dish speed (Random(4.5, 5.5) deg/s) with ramp, and calibration loss while rotating with LosePrec armed.
/// </summary>
[Title( "VotV Satellite" )]
public sealed partial class VotvDish : Component
{
	[Property] public GameObject Antenna { get; set; }
	/// <summary>NATO name from dish_C.key, e.g. "BRAVO".</summary>
	[Property] public string Callsign { get; set; }
	/// <summary>untitled_1 actor name, e.g. "dish6".</summary>
	[Property] public string Actor { get; set; }
	Rotation antennaBind;
	Vector3 antennaOffset;
	float yaw, roll, targetYaw, targetRoll;
	int lastAcquisition;
	float delay, slewSpeed, ramp, calibrationLoss, lossTimer;
	enum Phase { Idle, WaitForHum, WaitForMotor, Yaw, Pause, Pitch, Shutdown }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] int TrackingPhase { get; set; }
	Phase phase { get => (Phase)TrackingPhase; set => TrackingPhase = (int)value; }
	SoundHandle hum, motor;

	protected override void OnUpdate()
	{
		var near = Scene.Camera.IsValid() && Scene.Camera.WorldPosition.Distance( WorldPosition ) < 2500;
		var humming = near && phase is >= Phase.WaitForMotor and <= Phase.Pitch;
		var turning = near && phase is Phase.Yaw or Phase.Pitch;
		if ( humming ) hum ??= VotvAudio.Loop( "/Game/audio/effects/satellite/satellite_Cue", WorldPosition, .7f, 2500 );
		else if ( hum != null ) { hum.Stop(); hum = null; }
		if ( turning ) motor ??= VotvAudio.Loop( "/Game/audio/effects/satellite/satellite_move_Cue", WorldPosition, .7f, 2500 );
		else if ( motor != null ) { motor.Stop(); motor = null; }
	}

	protected override void OnDisabled()
	{
		hum?.Stop();
		motor?.Stop();
		hum = motor = null;
	}
	internal bool Moving => phase is >= Phase.WaitForHum and <= Phase.Pitch;
	internal bool TrackingActive => phase != Phase.Idle;

	protected override void OnStart()
	{
		if ( !Networking.IsHost || !Antenna.IsValid() ) return;
		var bind = WorldRotation;
		var relative = bind.Inverse * Antenna.WorldRotation;
		// axis_Y has 135? roll in the dish template. The reflector mesh contributes -90? of its own.
		antennaBind = Rotation.FromRoll( -135 ) * relative;
		antennaOffset = bind.Inverse * (Antenna.WorldPosition - WorldPosition);
		yaw = Range( 0, 360 );
		roll = Range( 90, 135 );
		ApplyPose();
	}

	static float Range( float min, float max ) => min + (max - min) * Random.Shared.NextSingle();

	internal float Alignment
	{
		get
		{
			const float radians = MathF.PI / 180;
			var aimRoll = lastAcquisition == 0 ? 0 : targetRoll * radians;
			var aimYaw = (lastAcquisition == 0 ? -90 : targetYaw) * radians;
			var elevation = roll * radians;
			return MathF.Abs( MathF.Sin( elevation ) * MathF.Sin( aimRoll )
				+ MathF.Cos( elevation ) * MathF.Cos( aimRoll ) * MathF.Cos( yaw * radians - aimYaw ) );
		}
	}

	void ApplyPose()
	{
		WorldRotation = Rotation.FromYaw( yaw );
		Antenna.WorldPosition = WorldPosition + WorldRotation * antennaOffset;
		Antenna.WorldRotation = WorldRotation * Rotation.FromRoll( roll ) * antennaBind;
	}

	internal void Track( Signals.SignalReceiver receiver, Signals.Dish data, float dt )
	{
		if ( !Antenna.IsValid() ) { phase = Phase.Idle; return; }
		if ( (lossTimer -= dt) <= 0 )
		{
			lossTimer = Range( .5f, 2 );
			if ( data != null && data.LosePrec ) data.LosePrec = Random.Shared.NextSingle() < .25f;
		}
		if ( receiver.Acquisition != lastAcquisition )
		{
			lastAcquisition = receiver.Acquisition;
			if ( !Moving )
			{
				var pitch = receiver.Elevation * MathF.PI / 180;
				var aim = MathF.Atan2( MathF.Sin( pitch ) * 100000 + 3000 - 2172.54f, MathF.Cos( pitch ) * 100000 );
				targetYaw = -receiver.Azimuth - 90;
				targetRoll = 20 + 70 * (aim / (MathF.PI / 2));
				phase = Phase.WaitForHum;
				delay = Range( 1, 12 );
				slewSpeed = Range( 4.5f, 5.5f );
				calibrationLoss = Range( .5f, 1.5f );
			}
		}
		if ( phase == Phase.Idle || (delay -= dt) > 0 ) return;
		switch ( phase )
		{
			case Phase.WaitForHum:
				phase = Phase.WaitForMotor;
				delay = Range( 2, 4 );
				return;
			case Phase.WaitForMotor:
				phase = Phase.Yaw;
				ramp = 0;
				return;
			case Phase.Pause:
				phase = Phase.Pitch;
				ramp = 0;
				return;
			case Phase.Shutdown:
				VotvAudio.PlayNetworked( "/Game/audio/effects/satellite/satellite_stop", WorldPosition, .65f, 1, 2500 );
				phase = Phase.Idle;
				return;
		}

		ref var angle = ref (phase == Phase.Yaw ? ref yaw : ref roll);
		var target = phase == Phase.Yaw ? targetYaw : targetRoll;
		var delta = MathF.IEEERemainder( target - angle, 360 );
		var speed = ramp == 0 ? .01f : .1f + (slewSpeed - .1f) * Math.Min( ramp / 3, 1 );
		ramp += dt;
		angle += Math.Clamp( delta, -speed * dt, speed * dt );
		ApplyPose();
		if ( data != null && data.LosePrec )
		{
			var r = Random.Shared.NextSingle();
			data.Calibration = Math.Max( 0, data.Calibration - dt / 5 * r * r * r * calibrationLoss );
		}
		if ( Math.Abs( MathF.IEEERemainder( target - angle, 360 ) ) > 1 ) return;
		VotvAudio.PlayNetworked( "/Game/audio/effects/satellite/satellite_moveStop", WorldPosition, .65f, 1, 2500 );
		var wasYaw = phase == Phase.Yaw;
		phase = wasYaw ? Phase.Pause : Phase.Shutdown;
		delay = wasYaw ? Range( 1.5f, 3 ) : 1;
	}

}

#if VOTV_TRUSTED
public sealed partial class VotvCoordTower : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// One coordinate radar tower's rotating head (coordRadarDish_C.rot_Z for cr1/cr2/cr3).
/// Mirrors ui_coordinates.updCursorLocations -> getHorizontalAngle(vert[i]) -> setRot(angle),
/// rotating smoothly in real time as scanning point 0, 1, or 2 moves across the sky map.
/// </summary>
[Title( "VotV Coordinate Radar Tower" ), Category( "Voices of the Void" ), Icon( "radar" )]
public sealed partial class VotvCoordTower : Component
{
	/// <summary>0 = cr1 (coordRadarDish_2), 1 = cr2 (coordRadarDish2), 2 = cr3 (coordRadarDish3).</summary>
	[Property] public int Index { get; set; }

	float? lastYaw;
	VotvReceiver receiver;

	protected override void OnUpdate()
	{
		if ( Index is < 0 or > 2 ) return;
		if ( !receiver.IsValid() ) receiver = VotvReceiver.Of( Scene );
		if ( !receiver.IsValid() || receiver.Desk?.Vertices is not { Length: 6 } verts ) return;
		// The sky widget already slews the vertex. setRot directly applies that position's world azimuth.
		var yaw = -(verts[Index * 2] / Signals.SignalReceiver.SkyWidth * 360);
		if ( lastYaw == yaw ) return;
		lastYaw = yaw;
		WorldRotation = Rotation.FromYaw( yaw );
	}
}
