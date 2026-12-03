using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvDroneConsole : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's droneConsole_C (droneConsole_2), from ExecuteUbergraph_droneConsole (docs/computers.md §10). button_door
/// plays audio_door and timeline "a" (1 s, linear) turns doorAx from yaw 0 to 135, then @opened flips and
/// setButtonsCollision lets the call / timer buttons collide only while open. button_call runs drone.triggerFly
/// (audio_accept, else audio_deny); button_changeLeave toggles drone.leaveAfter5min (audio_change).
/// </summary>
/// <remarks>Status reads OFFLINE while the radio tower is down (chagedTower). shortcut: the blink lights are left out.</remarks>
[Title( "VotV Drone Console" ), Category( "Voices of the Void" ), Icon( "flight_land" )]
public sealed partial class VotvDroneConsole : Component, IVotvActivatable
{
	/// <summary>The hinged cover (droneconsole2_consoleDoor) and its doorAx pivot (world, inches).</summary>
	[Property] public GameObject Door { get; set; }
	[Property] public Vector3 Hinge { get; set; }
	[Property] public GameObject CallButton { get; set; }
	[Property] public GameObject TimerButton { get; set; }
	[Property] public string AcceptSound { get; set; } = "/Game/audio/effects/button_keypad_success";
	[Property] public string DenySound { get; set; } = "/Game/audio/effects/button_keypad_deny";
	[Property] public string ChangeSound { get; set; } = "/Game/audio/effects/button_keypad_modify";
	[Property] public string DoorSound { get; set; } = "/Game/audio/effects/door0_open";

	/// <summary>Timeline "a": doorAx relative yaw 135 (Unreal) when open, -135 about up after the Y mirror.</summary>
	public const float OpenYaw = -135, OpenTime = 1;

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Opened { get; set; }
#pragma warning restore CS0618

	Transform doorClosed;
	float open = -1;

	protected override void OnStart()
	{
		if ( Door.IsValid() ) doorClosed = Door.WorldTransform;
	}

	VotvDrone Drone => VotvDrone.Of( Scene );

	public string ActivationLabel( string pointName ) => pointName switch
	{
		"button_door" => Opened ? "Close" : "Open",
		"button_call" => Drone is not { } d || VotvShared.TowerHealth?.Invoke().Radio < 0 ? "Status: OFFLINE"
			: $"Status: {(d.State == VotvDrone.Phase.Idle ? "Online" : "Active")} · Drone distance - {d.Distance * .0254f:0}m · "
				+ d.State switch { VotvDrone.Phase.Idle => "Call drone", VotvDrone.Phase.Hovering => "Send the drone off", _ => "Drone is active" },
		"button_changeLeave" => $"Drone timer: {(Drone?.LeaveAfter5Min != false ? "Leave after 5 minutes" : "Stay indefinitely")}",
		_ => pointName,
	};

	public bool CanActivate( string pointName ) => pointName == "button_door" || (Opened && pointName is "button_call" or "button_changeLeave");

	public void Activate( string pointName, PlayerController player ) => RequestUse( pointName );

	[Rpc.Host]
	public void RequestUse( string point )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvDroneConsole>()?.GetMethod( nameof( RequestUse ) );
		if ( method == null ) { if ( Networking.IsHost ) HostUse( point ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestUse ), TypeName = typeof( VotvDroneConsole ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostUse( point )
		};
		__rpc_Wrapper( in wrapped, point );
#else
		HostUse( point );
#endif
	}

	void HostUse( string point )
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 300 ) ) return;
		var at = CallButton.IsValid() ? CallButton.WorldPosition : WorldPosition;
		switch ( point )
		{
			case "button_door":
				Opened = !Opened;
				VotvAudio.PlayNetworked( DoorSound, Door.IsValid() ? Door.WorldPosition : WorldPosition, .25f );
				break;
			case "button_call" when Opened:
				VotvAudio.PlayNetworked( Drone?.RequestCall() == true ? AcceptSound : DenySound, at );
				break;
			case "button_changeLeave" when Opened:
				Drone?.ToggleLeave();
				VotvAudio.PlayNetworked( ChangeSound, at );
				break;
		}
	}

	protected override void OnUpdate()
	{
		// Every machine swings the cover from the synced flag; the buttons collide only while it is open.
		var target = Opened ? 1f : 0f;
		if ( open == target ) return;
		open = open < 0 ? target : open.Approach( target, Time.Delta / OpenTime );
		foreach ( var button in new[] { CallButton, TimerButton } )
			if ( button.IsValid() && button.Components.Get<Collider>( FindMode.EverythingInSelf ) is { } c ) c.Enabled = open > .5f;
		if ( !Door.IsValid() ) return;
		var turn = Rotation.FromAxis( Vector3.Up, OpenYaw * open );
		Door.WorldTransform = doorClosed.WithPosition( Hinge + turn * (doorClosed.Position - Hinge) ).WithRotation( turn * doorClosed.Rotation );
	}
}
