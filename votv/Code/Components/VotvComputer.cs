using System;
using System.Collections.Generic;
using Sandbox.UI;
using Votv.Signals;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvComputer : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// One base screen or console. The host owns all state (see <see cref="VotvReceiver"/>); this component shows it on
/// world-space monitors and forwards the operator's commands to the host. Using the PC, a SAT terminal, the coordinates
/// or the radar moves the view onto that monitor (VotV's makeLookAt / Enter Interface) and makes it clickable in place.
/// </summary>
public sealed partial class VotvComputer : Component, Component.IPressable, ICameraModifier
{
	[Property] public string Station { get; set; }
#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string Track { get; set; }
	/// <summary>Terminal log, or the inserted drive's content for drive slots.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string Readout { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string Title { get; set; }
	/// <summary>"serial|text": the latest host status line for this station, shown as a flash and a toast nearby.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string Notice { get; set; }
	/// <summary>Laptop disc slots, one line each (floppy, then ZIP): "tier|read-writes|name US name...", empty when the slot is empty.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string FloppyView { get; set; }
#pragma warning restore CS0618
	internal VotvComputer Dock, Inserted;
	internal PlayerController Carrier;
	/// <summary>This drive's recording. It stays on the drive object through every carry, slot and eject.</summary>
	internal SignalReceiver.Drive Media { get; } = new();

	// Per-viewer UI state (not networked).
	internal int Tab, OpenEmail = -1, OpenSignal = -1;
	internal bool Dirty, Booted;
	/// <summary>This station's status lines, newest last (the coordinates log and the processing console show it).</summary>
	internal string ScreenLog = "";
	// Per-viewer desk controls (VotvDeskControls): filter toggles, delete-signal lid, playback volume, visualiser, SARV.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool CapOpen { get; set; }
	internal bool Spectrogram = true;
	internal float Volume = 1f, SarvMin = -10f, SarvMax = 10f;
	internal string FlashText;
	internal RealTimeUntil FlashTime;
	/// <summary>Laptop Cams tab (per viewer): the rows genCams listed and the camera whose feed is shown.</summary>
	internal List<VotvSecurityCamera> CamList = new();
	internal VotvSecurityCamera Cam;

	/// <summary>Shows a short status line on this station's screens (VotV hint texts like "Doesn't work").</summary>
	internal void Flash( string text )
	{
		FlashText = text;
		FlashTime = 4;
		Log( text );
	}

	/// <summary>Appends a line to <see cref="ScreenLog"/>, keeping the last 1000 characters like VotV's screen logs.</summary>
	internal void Log( string text )
	{
		ScreenLog = ScreenLog.Length == 0 ? text : ScreenLog + "\n" + text;
		if ( ScreenLog.Length > 1000 ) ScreenLog = ScreenLog[^1000..];
		Dirty = true;
	}

	static int notices;
	/// <summary>Host: a status line for whoever stands at this station (flash on its screens, toast for nearby players).</summary>
	internal void Notify( string text )
	{
		if ( Networking.IsHost ) Notice = $"{++notices}|{text}";
	}

	VotvReceiver receiver;
	internal VotvReceiver Receiver => receiver.IsValid() ? receiver : (receiver = Scene.GetAllComponents<VotvReceiver>().FirstOrDefault());

	string lastTrack, shownNotice;
	SoundHandle audio, pingLoop;
	RealTimeSince trackStarted;
	internal bool AudioPlaying => audio != null && audio.IsPlaying;

	// Focus (zoomed onto this monitor): local to the operator's machine.
	bool focused;
	float focusBlend;
	Transform? focusView;
	GameObject inputRouter;
	TextEntry entry;
	PlayerController operatorPlayer;
	MouseVisibility previousMouse;
	bool inputEnabled, lookEnabled;
	(float Walk, float Run, float Duck, float Jump)? savedSpeeds;
	internal bool Focused => focused;
	Vector2 lastSteer;
	float steerRefresh;
	/// <summary>An inventory drive sent to this slot, awaiting the host (<see cref="VotvDriveSlot.SettleHeldInsert"/>).</summary>
	internal RealTimeUntil? HeldInsert;

	readonly List<(GameObject Root, Sandbox.WorldPanel Surface, VotvScreens.Face Face, ScreenView View)> glass = new();
	DeskState shownState;
	DeskLists shownLists;
	string shownReadout, shownFloppy;

	/// <summary>Field of view while zoomed onto a monitor (configured via VotV Settings).</summary>
	static float FocusFov => VotvSettings.PanelFov;

	/// <summary>
	/// Only the keyboard terminals, the PC and the coordinates and radar screens enter a focus view, as in VotV; the
	/// download, playback, processing and power stations are worked through their physical controls (VotvDeskControls).
	/// </summary>
	bool Focusable => Station is "Terminal" or "PC" or "Coordinates" or "Radar";

	static bool HoldingFloppy => VotvShared.HeldItemKind?.Invoke() == VotvItemKind.Floppy;

	public bool CanPress( Component.IPressable.Event e ) => Focusable || Station is "Drive" or "Drone";

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) => Station switch
	{
		"Drive" => new( "Drive", "save", string.IsNullOrEmpty( Readout ) || Readout == "Empty" ? "Pick up / put down (blank)" : $"{Readout}  ·  Pick up / put down" ),
		"Terminal" => new( Title ?? "Console", "terminal", HoldingFloppy ? "Insert floppy into the server" : "Use console" ),
		"PC" => new( "Laptop", "computer", HoldingFloppy ? "Insert floppy" : "Use laptop" ),
		"Drone" => new( "Drone console", "flight", string.IsNullOrEmpty( Readout ) ? "Insert a carried drive" : $"{Readout}  ·  Eject drive" ),
		_ when Focusable => new( Station, "computer", "Use " + Station.ToLowerInvariant() ),
		_ => null
	};

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController player || player.IsProxy || focused ) return false;
		if ( Station == "Drive" ) { SendCommand( "take" ); return true; }
		// The laptop's floppy / ZIP slot and a SAT console's server box take the disc in hand.
		if ( Station is "PC" or "Terminal" && HoldingFloppy ) return VotvWorldSync.InsertHeldFloppy( GameObject );
		if ( Station == "Drone" ) return VotvDriveSlot.Use( this );
		return Focusable && Focus( player );
	}

	protected override void OnStart()
	{
		shownNotice = Notice;
		VotvDeskControls.Build( this );
	}

	/// <summary>Zooms the local player's view onto this monitor and makes it clickable (and typeable for terminals).</summary>
	internal bool Focus( PlayerController player )
	{
		if ( !player.IsValid() || player.IsProxy || focused || VotvScreens.Faces( Station ).Length == 0 ) return false;
		if ( Scene.GetAllComponents<VotvComputer>().Any( s => s.focused ) ) return false;
		operatorPlayer = player;
		previousMouse = Mouse.Visibility;
		Mouse.Visibility = MouseVisibility.Visible;
		inputEnabled = player.UseInputControls;
		lookEnabled = player.UseLookControls;
		player.UseInputControls = player.UseLookControls = false;
		// Sandbox's own player re-enables UseInputControls every frame, so also stop it walking (or jumping on space) while typing.
		savedSpeeds = (player.WalkSpeed, player.RunSpeed, player.DuckedSpeed, player.JumpSpeed);
		player.WalkSpeed = player.RunSpeed = player.DuckedSpeed = player.JumpSpeed = 0;
		focused = true;
		// WorldPanels only take clicks through a WorldInput; with the cursor visible it rays from Scene.Camera.
		inputRouter = new GameObject( true, "VotV monitor input" ) { NetworkMode = NetworkMode.Never };
		inputRouter.AddComponent<Sandbox.WorldInput>();
		ClearGlass(); // the main face rebuilds as the interactive page next frame
		return true;
	}

	[Rpc.Host]
	public void SendCommand( string command )
	{
#if VOTV_TRUSTED
		// The standalone DLL is compiled without the s&box RPC source rewriter, so do its job: Rpc.OnCallInstanceRpc sends
		// to the host from a client, and on the host (local call, or the incoming message re-invoking this method) runs Resume.
		var method = Game.TypeLibrary.GetType<VotvComputer>()?.GetMethod( nameof( SendCommand ) );
		if ( method == null ) { if ( Networking.IsHost ) Execute( command ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( SendCommand ), TypeName = typeof( VotvComputer ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => Execute( command )
		};
		__rpc_Wrapper( in wrapped, command );
#else
		Execute( command );
#endif
	}

	void Execute( string command )
	{
		if ( !Networking.IsHost || command == null || command.Length > 80 ) return;
		var player = VotvRpcGuard.Caller( Scene );
		// Station origins sit up to ~50 in from their outermost controls.
		if ( !player.IsValid() || player.EyePosition.Distance( WorldPosition ) > 220 ) return;
		if ( Station == "PC" && command.StartsWith( "floppy " ) ) { HostFloppyCommand( command ); return; }
		Receiver?.Interact( this, player, command );
	}

	void UpdateGlass()
	{
		var camera = Scene.Camera;
		var faces = VotvScreens.Faces( Station );
		if ( faces.Length == 0 || !camera.IsValid() ) return;
		// VotV's widget ticker refreshes within 25 m of the desk and 10 m of a terminal.
		var range = (Station == "Terminal" ? 1000f : 2500f) * UnrealSpace.Scale;
		var distance = camera.WorldPosition.Distance( WorldPosition );
		var keep = focused || focusBlend > 0;
		if ( distance > range + 100f && !keep ) { ClearGlass(); return; }
		if ( glass.Count == 0 && (distance < range || keep) )
			foreach ( var f in faces )
			{
				var root = new GameObject( GameObject, true, $"Display {f.Page}" ) { NetworkMode = NetworkMode.Never };
				// Screens face +Y in Unreal mesh space, which UnrealSpace mirrors to -Y; a WorldPanel faces its +X.
				// Sit 0.8 cm (~0.3 in) in front of the most forward point of the screen glass.
				root.LocalPosition = new Vector3( f.X, -(f.Y + .8f), f.Z ) * UnrealSpace.Scale;
				// A crop the mesh UVs lay on its side (Rot, clockwise as seen) rolls about the panel normal (+X): panel up → mesh +X.
				root.LocalRotation = Rotation.FromYaw( -90 ) * Rotation.FromAxis( Vector3.Forward, -f.Rot );
				var surface = root.AddComponent<Sandbox.WorldPanel>();
				surface.InteractionRange = 0;
				surface.Lighting = false;
				glass.Add( (root, surface, f, null) );
			}
		if ( glass.Count == 0 ) return;
		var frustum = camera.GetFrustum();
		for ( int i = 0; i < glass.Count; i++ )
		{
			var g = glass[i];
			if ( g.Surface.GetPanel() is not RootPanel panel ) continue;
			var center = g.Root.WorldPosition;
			var scale = WorldScale;
			var radius = MathF.Max( g.Face.Across, g.Face.Down ) * UnrealSpace.Scale * scale.Length + 6f;
			var visible = keep || frustum.IsInside( center, radius, partially: true )
				&& Vector3.Dot( camera.WorldPosition - center, g.Root.WorldRotation.Forward ) >= -1f;
			var display = visible ? DisplayMode.Flex : DisplayMode.None;
			if ( panel.Style.Display != display ) panel.Style.Display = display;
			if ( g.View != null ) { g.View.SetVisible( visible ); continue; }
			if ( !visible ) continue;
			var live = focused && g.Face.Page == "main";
			// World panels lay out at RootPanel.Scale (2) panel units per CSS px. The crop's own width keeps UMG text at
			// scale 1; the height follows the glass, so UmgPanel stretches the crop onto it as the mesh UVs do.
			var design = new Vector2( g.Face.AW, g.Face.AW * g.Face.Down / g.Face.Across );
			g.Surface.PanelSize = design * panel.Scale;
			g.Root.LocalScale = Vector3.One * (g.Face.Across * UnrealSpace.Scale / (g.Surface.PanelSize.x * Sandbox.UI.WorldPanel.ScreenToWorldScale));
			// Clicks reach a world panel only inside its interaction range; passive screens take none.
			g.Surface.InteractionRange = live ? 300 : 0;
			var view = new ScreenView( this, live );
			var typed = VotvScreens.Glass( view, panel, g.Face );
			if ( live ) entry = typed;
			view.Refresh();
			glass[i] = g with { View = view };
		}
	}

	void ClearGlass()
	{
		foreach ( var g in glass ) if ( g.Root.IsValid() ) g.Root.Destroy();
		glass.Clear();
		entry = null;
	}

	/// <summary>Camera pose that frames the station cleanly (~90% of viewport height) across 16:9 and ultrawide.</summary>
	Transform? FocusPose()
	{
		var face = glass.FirstOrDefault( g => g.Face.Page == "main" );
		if ( !face.Root.IsValid() ) return focusView;
		var scale = UnrealSpace.Scale * WorldScale.x;
		// Coordinates and Radar carry side logs/tubes alongside the main CRT: frame the whole console panel like VotV.
		float across = face.Face.Across, down = face.Face.Down;
		var targetPos = face.Root.WorldPosition;
		if ( Station == "Coordinates" )
		{
			across = 192f;
			down = 108f;
			targetPos = WorldTransform.PointToWorld( new Vector3( 0, -6f, 0 ) * UnrealSpace.Scale );
		}
		else if ( Station == "Radar" )
		{
			across = 160f;
			down = 94f;
			targetPos = WorldTransform.PointToWorld( new Vector3( -8f, -10f, 0 ) * UnrealSpace.Scale );
		}
		// A vertical-axis camera's FieldOfView is already vertical; a horizontal one scales by 1/Aspect.
		var vertical = Scene.Camera is { } cam && cam.FovAxis == CameraComponent.Axis.Vertical;
		var aspect = MathF.Max( 1f, Screen.Aspect );
		var tanV = MathF.Tan( FocusFov * MathF.PI / 360f ) * (vertical ? 1f : 1f / aspect);
		var tanH = tanV * aspect;
		var distance = MathF.Max( down * scale * 0.5f / tanV, across * scale * 0.5f / tanH ) * 1.12f;
		var forward = face.Root.WorldRotation.Forward;
		return new Transform( targetPos + forward * distance, Rotation.LookAt( -forward, Vector3.Up ) );
	}

	int ICameraModifier.CameraOrder => 500;

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( focusBlend <= 0 || focusView is not { } target || camera != Scene.Camera ) return;
		var t = focusBlend * focusBlend * (3 - 2 * focusBlend);
		view.Position = Vector3.Lerp( view.Position, target.Position, t );
		view.Rotation = Rotation.Slerp( view.Rotation, target.Rotation, t );
		view.FieldOfView = view.FieldOfView + (FocusFov - view.FieldOfView) * t;
		// WorldInput rays from the camera's own transform, so keep it on the composed view.
		camera.WorldPosition = view.Position;
		camera.WorldRotation = view.Rotation;
		camera.FieldOfView = view.FieldOfView;
	}

	protected override void OnUpdate()
	{
		UpdateGlass();
		VotvDriveSlot.SettleHeldInsert( this );
		var state = Receiver?.Desk;
		var lists = Receiver?.Lists;
		// Drive slots click as a drive goes in or comes out (driveSlot driveIn_* / driveOut_*), for everyone nearby.
		if ( Readout != shownReadout && shownReadout != null && Station is "Processing" or "Playback" or "Drone"
			&& string.IsNullOrEmpty( shownReadout ) != string.IsNullOrEmpty( Readout ) )
			VotvAudio.Play( string.IsNullOrEmpty( Readout ) ? "drive_out" : "drive_in", WorldPosition, .6f, 1, 500 );
		if ( Notice != shownNotice )
		{
			shownNotice = Notice;
			var text = Notice?[(Notice.IndexOf( '|' ) + 1)..];
			if ( !string.IsNullOrEmpty( text ) )
			{
				Flash( text );
				if ( Scene.Camera.IsValid() && Scene.Camera.WorldPosition.Distance( WorldPosition ) < 300 ) VotvShared.ShowToast( text );
			}
		}
		if ( state != shownState || lists != shownLists || Readout != shownReadout || FloppyView != shownFloppy || Dirty )
		{
			(shownState, shownLists, shownReadout, shownFloppy, Dirty) = (state, lists, Readout, FloppyView, false);
			foreach ( var g in glass ) g.View?.Refresh();
		}
		foreach ( var g in glass )
		{
			g.View?.Frame();
			g.View?.RenderFrame();
		}
		if ( Station == "Coordinates" && state is { Ping: > 0 } && VotvScreens.Powered( Station, state ) )
			pingLoop ??= VotvAudio.Loop( "coord_background", WorldPosition, .3f, 350 );
		else if ( pingLoop != null ) { pingLoop.Stop(); pingLoop = null; }
		UpdateAudio();
		if ( FlashText != null && FlashTime ) { FlashText = null; Dirty = true; }
		// Host: a carried drive rides at the carrier's lower right every frame.
		if ( Carrier.IsValid() && Networking.IsHost )
		{
			var eyes = Carrier.EyeAngles.ToRotation();
			WorldPosition = Carrier.EyePosition + eyes.Right * 16 + eyes.Forward * 6 + Vector3.Down * 18;
			WorldRotation = Rotation.FromYaw( Carrier.EyeAngles.yaw );
		}

		focusBlend = focusBlend.Approach( focused ? 1 : 0, Time.Delta * 3 );
		if ( focusBlend > 0 ) focusView = FocusPose();
		if ( !focused ) return;
		if ( Input.EscapePressed || Input.Keyboard.Pressed( "escape" ) )
		{
			Input.EscapePressed = false;
			Close();
			return;
		}
		if ( !operatorPlayer.IsValid() || operatorPlayer.EyePosition.Distance( WorldPosition ) > 250 ) { Close(); return; }
		Mouse.Visibility = MouseVisibility.Visible;
		// TextEntry blurs itself after Enter; the console keeps its prompt focused like VotV's Enter() loop.
		if ( entry != null && !entry.HasFocus ) entry.Focus();
		if ( Station == "Coordinates" ) CoordinateKeys();
		if ( Station == "Radar" ) RadarKeys();
		if ( Station == "PC" && Tab == 5 ) CamKeys();
	}

	static float Axis( string plus, string minus ) => (Input.Keyboard.Down( plus ) ? 1 : 0) - (Input.Keyboard.Down( minus ) ? 1 : 0);

	Vector3 heldMove;
	RealTimeSince lastHeld;

	/// <summary>Accumulates a held-key rate and hands out steps at the given interval (default 10 Hz; Coordinates uses 25 Hz).</summary>
	bool Held( Vector3 rate, out Vector3 steps, bool whole = true, float interval = .1f )
	{
		steps = default;
		if ( rate == Vector3.Zero ) { heldMove = default; return false; }
		heldMove += rate * MathF.Min( Time.Delta, .1f );
		if ( lastHeld < interval ) return false;
		lastHeld = 0;
		steps = whole ? new Vector3( MathF.Truncate( heldMove.x ), MathF.Truncate( heldMove.y ), MathF.Truncate( heldMove.z ) ) : heldMove;
		heldMove -= steps;
		return steps != Vector3.Zero;
	}

	/// <summary>ui_radar keys: W/A/S/D pan at 64 px/s (128 with mod 24) over zoom, E/Q zoom (dt/3, dt with mod 24), Shift resets, Enter targets.</summary>
	void RadarKeys()
	{
		var s = Receiver?.Desk ?? VotvReceiver.EmptyDesk;
		var hasRadius = Receiver?.Controls.Modules?.Contains( 24 ) == true;
		if ( Input.Keyboard.Pressed( "ENTER" ) ) { VotvAudio.Play( "click", WorldPosition, .35f, 1, 300 ); SendCommand( "target" ); }
		if ( Input.Keyboard.Pressed( "SHIFT" ) ) { VotvAudio.Play( "click", WorldPosition, .35f, 1, 300 ); SendCommand( "reset" ); }
		var speed = (hasRadius ? 128f : 64f) / MathF.Max( .5f, s.RadarZoom );
		// The canvas offset moves opposite to the view: D looks east (screen right), W looks up the screen.
		var rate = new Vector3( -Axis( "d", "a" ) * speed, Axis( "w", "s" ) * speed, Axis( "e", "q" ) * (hasRadius ? 100f : 100f / 3f) );
		if ( !Held( rate, out var step ) ) return;
		if ( step.x != 0 || step.y != 0 ) SendCommand( $"pan {(int)step.x} {(int)step.y}" );
		if ( step.z != 0 ) SendCommand( $"zoom {(int)step.z}" );
	}

	RealTimeSince lastRcSend;
	bool rcSentMoving;

	/// <summary>
	/// ui_laptop keyboardRC: while Button_camC is on for a Kerfur/Omega, WASD/Space/Shift drives the robot directly;
	/// otherwise addAngle((D-A)*30, (W-S)*30, (E-Q)*30) per second on the camera (needs module 7).
	/// </summary>
	void CamKeys()
	{
		if ( !Cam.IsValid() ) { heldMove = default; return; }
		if ( Cam.RemoteControlActive )
		{
			var fwd = Axis( "w", "s" );
			var turn = Axis( "d", "a" );
			var jump = Input.Keyboard.Pressed( "SPACE" );
			var sprint = Input.Keyboard.Down( "SHIFT" );
			var moving = fwd != 0 || turn != 0 || jump;
			if ( moving || rcSentMoving )
			{
				if ( jump || lastRcSend >= .07f || (!moving && rcSentMoving) )
				{
					lastRcSend = 0;
					rcSentMoving = moving;
					if ( Cam.Kerfur is { } k && k.IsValid() ) k.RequestRemoteInput( fwd, turn, jump );
					else if ( Cam.KerfurOmega is { } o && o.IsValid() ) o.RequestRemoteInput( fwd, turn, jump, sprint );
				}
			}
			return;
		}
		var rate = new Vector3( Axis( "d", "a" ), Axis( "w", "s" ), Axis( "e", "q" ) ) * 30;
		if ( rate == Vector3.Zero ) { heldMove = default; return; }
		if ( Receiver?.Controls.Modules is { } modules && !modules.Contains( 7 ) )
		{
			if ( FlashText == null ) Flash( "Remote Keybord Control module is missing!" );
			return;
		}
		if ( Held( rate, out var step, whole: false ) ) Cam.RequestControl( step.x, step.y, step.z );
	}

	void ReleaseRobotControl()
	{
		if ( !Cam.IsValid() || !Cam.RemoteControlActive ) return;
		if ( Cam.Kerfur is { } k && k.IsValid() ) k.RequestRemoteControl( false );
		else if ( Cam.KerfurOmega is { } o && o.IsValid() ) o.RequestRemoteControl( false );
		rcSentMoving = false;
	}

	void UpdateAudio()
	{
		if ( Track != lastTrack )
		{
			audio?.Stop();
			audio = null;
			lastTrack = Track;
			trackStarted = 0;
			if ( Track != null && Sandbox.Mounting.Directory.Get( "votv" ) is VotvMount mount && mount.SignalSound( Track ) is { } file )
				audio = VotvAudio.PlayRaw( file, WorldPosition, Volume, 650, VotvAudio.DefaultAttenuation );
		}
		if ( audio != null ) audio.Volume = Volume * VotvSettings.EffectiveEffects;
		// A new handle can report not playing for its first frames, which used to end playback the moment it began.
		if ( Track != null && Networking.IsHost && trackStarted > 1.5f && (audio == null || !audio.IsPlaying) )
			Receiver?.Simulation?.FinishPlayback();
	}

	/// <summary>
	/// ui_coordinates keys: W/A/S/D move the selected vertex (or the view in explore mode), Left Alt cycles the target,
	/// Left Shift quick-scans, Enter pings. 1/2/3 select radar vertex 1/2/3 here. VotV's own list_keybinds puts
	/// "Bring radar 1/2/3" (coord_bringTarget_1..3) on those keys, so bringing a vertex to the view (needs tower
	/// cr1/cr2/cr3) is Ctrl+1/2/3 in this port.
	/// </summary>
	void CoordinateKeys()
	{
		if ( Input.Keyboard.Pressed( "ENTER" ) ) SendCommand( "ping" );
		for ( int n = 1; n <= 3; n++ )
			if ( Input.Keyboard.Pressed( n.ToString() ) ) SendCommand( Input.Keyboard.Down( "CTRL" ) ? $"bringkey {n - 1}" : $"target {n - 1}" );
		if ( Input.Keyboard.Pressed( "ALT" ) ) SendCommand( "target" );
		if ( Input.Keyboard.Pressed( "SHIFT" ) ) SendCommand( "quick" );
		var steer = new Vector2( Axis( "d", "a" ), Axis( "s", "w" ) );
		steerRefresh -= Time.Delta;
		if ( steer == lastSteer && (steer == Vector2.Zero || steerRefresh > 0) ) return;
		lastSteer = steer;
		steerRefresh = .1f;
		SendCommand( $"steer {(int)steer.x} {(int)steer.y}" );
	}

	void Close()
	{
		if ( !focused ) return;
		if ( Station == "Coordinates" && lastSteer != Vector2.Zero )
		{
			lastSteer = default;
			SendCommand( "steer 0 0" );
		}
		ReleaseRobotControl();
		focused = false;
		if ( operatorPlayer.IsValid() )
		{
			Mouse.Visibility = previousMouse;
			operatorPlayer.UseInputControls = inputEnabled;
			operatorPlayer.UseLookControls = lookEnabled;
			if ( savedSpeeds is { } s ) (operatorPlayer.WalkSpeed, operatorPlayer.RunSpeed, operatorPlayer.DuckedSpeed, operatorPlayer.JumpSpeed) = s;
		}
		savedSpeeds = null;
		operatorPlayer = null;
		entry?.Blur();
		if ( inputRouter.IsValid() ) inputRouter.Destroy();
		inputRouter = null;
		ClearGlass(); // back to the passive page
	}

	protected override void OnDisabled()
	{
		if ( Cam.IsValid() && VotvSecurityCamera.Watched == Cam ) VotvSecurityCamera.ReleaseFeed();
		audio?.Stop();
		pingLoop?.Stop();
		pingLoop = null;
		lastTrack = null;
		Close();
		focusBlend = 0;
		ClearGlass();
	}

	// ---------------------------------------------------------------- laptop floppy / ZIP slots (host)

	/// <summary>Host: the hidden discs in the laptop's floppy and ZIP slots and the item data they came in with (to eject them as themselves).</summary>
	GameObject floppyDisc, zipDisc;
	string floppyPacked, zipPacked;

	/// <summary>Host: laptop.insertFloppy. Null when the disc went in (it hides in the slot), else the hint; a refused disc stays where it lies.</summary>
	internal string HostLoadFloppy( GameObject disc, string packed )
	{
		if ( !Networking.IsHost || disc.GetComponent<VotvFloppy>() is not { } floppy ) return "This is not a floppy disc";
		if ( (floppy.IsZip ? zipDisc : floppyDisc).IsValid() ) return "Floppy disc slot is busy";
		if ( floppy.IsZip ) (zipDisc, zipPacked) = (disc, packed);
		else (floppyDisc, floppyPacked) = (disc, packed);
		VotvWorldSync.Find( Scene )?.SetHidden( disc.Id, true );
		PublishFloppies();
		return null;
	}

	static VotvFloppy DiscOf( GameObject go ) => go.IsValid() ? go.GetComponent<VotvFloppy>( true ) : null;

	/// <summary>Host: "floppy eject", "floppy ejectzip", "floppy copy i" (block i onto the ZIP disc), "floppy erase i".</summary>
	void HostFloppyCommand( string command )
	{
		var args = command.Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		var index = args.Length > 2 && int.TryParse( args[2], out var i ) ? i : -1;
		var floppy = DiscOf( floppyDisc );
		switch ( args.Length > 1 ? args[1] : "" )
		{
			case "eject": Eject( ref floppyDisc, ref floppyPacked ); break;
			case "ejectzip": Eject( ref zipDisc, ref zipPacked ); break;
			case "copy" when floppy.IsValid():
				// laptop addFloppyBuffer + transferBuffer: one read-write on each disc.
				var zip = DiscOf( zipDisc );
				if ( !zip.IsValid() ) Notify( "No floppy" );
				else if ( floppy.Remaining <= 0 || zip.Remaining <= 0 ) Notify( "Floppy ran out of read-writes" );
				else if ( index >= 0 && index < floppy.Entries.Count && zip.Contains( floppy.Entries[index].Hashcode ) ) Notify( "UID conflict" );
				else if ( !floppy.CopyTo( zip, index ) ) Notify( "Floppy read-write error" );
				break;
			case "erase" when floppy.IsValid():
				if ( !floppy.Remove( index ) ) Notify( "Floppy ran out of read-writes" );
				break;
		}
		PublishFloppies();
	}

	void Eject( ref GameObject disc, ref string packed )
	{
		if ( disc.IsValid() && VotvWorldSync.Find( Scene ) is { } sync && VotvWorldSync.Unpack( packed ) is { } item )
		{
			item.Stashed = disc;
			sync.HostSpawn( item, WorldPosition + Vector3.Up * 8 + WorldRotation.Forward * 6, WorldRotation, WorldRotation.Forward * 30 );
			VotvAudio.PlayNetworked( "drive_out", WorldPosition, .7f, 1, 400 );
		}
		(disc, packed) = (null, null);
	}

	void PublishFloppies()
	{
		static string Line( VotvFloppy f ) => !f.IsValid() ? "" : $"{f.Tier}|{f.Remaining}|{string.Join( '\u001f', f.Entries.Select( e => e.SatelliteName ) )}";
		FloppyView = Line( DiscOf( floppyDisc ) ) + "\n" + Line( DiscOf( zipDisc ) );
	}
}
