using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvCargoLift : Sandbox.Internal.IUpdateSubscriber, Sandbox.Internal.IFixedUpdateSubscriber { }
#endif

/// <summary>
/// VotV's cargoLift_C. Any of its buttons (buttonsElev on the platform, buttonsElev1 below, buttonsElev2 above) starts
/// a trip when idle: @dir flips, the "move" timeline ramps @spd 0..1 over 2 s, and each tick @alpha += dt / @speed (12)
/// * ±1 * @spd until it leaves 0..1; the platform sits at Ease(EaseInOut, exponent 2) of @alpha along 0..500 cm up.
/// The press plays buttonmetallic2 (volume 5, 2D). The host moves the platform (a keyframed collider, never a loose
/// prop); its transform is networked, and every machine keeps its own player standing on it riding along.
/// </summary>
/// <remarks>
/// shortcut: VotV reverses when the physics platform lags the target by 10 cm (blocked); this platform is keyframed and
/// can't be blocked, so that branch is left out.
/// </remarks>
[Title( "VotV Cargo Lift" ), Category( "Voices of the Void" ), Icon( "elevator" )]
public sealed partial class VotvCargoLift : Component, IVotvActivatable
{
	public const float Travel = 500, Speed = 12, RampTime = 2;
	const string ButtonSound = "/Game/audio/sort/buttonmetallic2";

	[Property] public GameObject Platform { get; set; }
	/// <summary>The platform's world position at @alpha 0 (as placed).</summary>
	[Property] public Vector3 Bottom { get; set; }
	[Property] public Vector3 Up { get; set; } = Vector3.Up;

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Moving { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool GoingUp { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Alpha { get; set; }
#pragma warning restore CS0618

	TimeSince _started;
	Vector3 _seen;

	protected override void OnStart() => _seen = Platform.IsValid() ? Platform.WorldPosition : Bottom;

	public string ActivationLabel( string pointName ) => Moving ? "[Currently active]" : "Move";
	public bool CanActivate( string pointName ) => true;
	public void Activate( string pointName, PlayerController player ) => RequestUse( pointName );

	/// <summary>UE Ease(EaseInOut, 2): InterpEaseInOut.</summary>
	public static float Ease( float a ) => a < 0.5f ? 0.5f * MathF.Pow( 2 * a, 2 ) : 1 - 0.5f * MathF.Pow( 2 * (1 - a), 2 );

	Vector3 PlatformAt( float alpha ) => Bottom + Up * (Ease( Math.Clamp( alpha, 0, 1 ) ) * Travel * UnrealSpace.Scale);

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || !Moving || !Platform.IsValid() ) return;
		var spd = MathF.Min( _started / RampTime, 1 );
		var alpha = Alpha + Time.Delta / Speed * (GoingUp ? 1 : -1) * spd;
		if ( alpha < 0 || alpha > 1 ) Moving = false;
		Alpha = Math.Clamp( alpha, 0, 1 );
		// Loose props ride on contact: at most 500 cm / 12 s, gravity keeps them down and the keyframed body lifts them
		Platform.WorldPosition = PlatformAt( Alpha );
	}

	protected override void OnUpdate()
	{
		if ( !Platform.IsValid() ) return;
		var delta = Platform.WorldPosition - _seen;
		_seen = Platform.WorldPosition;
		if ( delta.IsNearlyZero() ) return;
		// Each machine carries its own player (only the owner can move it), unless the controller already rides the
		// platform's keyframed velocity (PlayerController.GroundVelocity), which would move it twice.
		foreach ( var player in Scene.GetAllComponents<PlayerController>() )
			if ( !player.IsProxy && player.GroundObject == Platform && player.GroundVelocity.IsNearZeroLength ) player.WorldPosition += delta;
	}

	[Rpc.Host]
	public void RequestUse( string point )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvCargoLift>()?.GetMethod( nameof( RequestUse ) );
		if ( method == null ) { if ( Networking.IsHost ) HostUse( point ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestUse ), TypeName = typeof( VotvCargoLift ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostUse( point )
		};
		__rpc_Wrapper( in wrapped, point );
#else
		HostUse( point );
#endif
	}

	void HostUse( string point )
	{
		var at = Platform.IsValid() ? Platform.WorldPosition : Bottom;
		// The call buttons sit a floor apart, so the range covers the whole shaft.
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, at, 1000 ) ) return;
		// Pressed while moving: nothing happens, not even the click (ExecuteUbergraph_cargoLift @1649).
		if ( Moving ) return;
		VotvAudio.PlayNetworked( ButtonSound, VotvRpcGuard.Caller( Scene )?.WorldPosition ?? at, 1f );
		GoingUp = !GoingUp;
		Moving = true;
		_started = 0;
	}
}
