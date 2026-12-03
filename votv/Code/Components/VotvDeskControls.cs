using System;
using System.Collections.Generic;
using Votv.Signals;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvDeskControl : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// One physical VotV control (button, knob, lid, lever) as a local hitbox. Press = VotV's use (E); scroll controls
/// also step while use is held and the mouse wheel turns, like VotV's isScrollButton / scroll_* bindings.
/// </summary>
[Title( "VotV Desk Control" ), Category( "Voices of the Void" ), Icon( "touch_app" )]
public sealed partial class VotvDeskControl : Component, Component.IPressable
{
	internal VotvComputer Computer;
	internal string Label, Icon = "radio_button_checked";
	internal Func<string> Value;
	internal Action Click;
	/// <summary>Called with +1 / -1 per wheel notch while use is held.</summary>
	internal Action<int> Scroll;
	/// <summary>Per-frame hook for the control's visual and hitbox.</summary>
	internal Action Tick;
	internal Action Restore;
	internal BoxCollider Box;
	/// <summary>The local player who last pressed this.</summary>
	internal PlayerController Presser;
	bool scrolled;

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e )
	{
		var value = Value?.Invoke();
		var hint = Scroll != null ? "Press, or hold use and scroll" : null;
		return new( Label, Icon, value == null ? hint ?? "Press" : hint == null ? value : $"{value}  ·  {hint}" );
	}

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } player ) return false;
		Presser = player;
		scrolled = false;
		if ( Scroll == null ) Click?.Invoke();
		return true;
	}

	public bool Pressing( Component.IPressable.Event e )
	{
		if ( Scroll == null || e.Source != Presser ) return false;
		var wheel = Input.MouseWheel.y;
		if ( wheel != 0 )
		{
			scrolled = true;
			Scroll( wheel > 0 ? 1 : -1 );
		}
		return true;
	}

	public void Release( Component.IPressable.Event e )
	{
		if ( Scroll != null && e.Source == Presser && !scrolled ) Click?.Invoke();
	}

	protected override void OnUpdate() => Tick?.Invoke();
	protected override void OnDestroy() => Restore?.Invoke();
}

/// <summary>
/// Builds the physical controls of each station from the cooked Blueprint components (docs/computers.md §7, §8.2, §10
/// and powerControl). Offsets are the components' world origins in the station mesh's local space (Unreal cm),
/// measured from untitled_1 (analogDScreenTest_2, panel_radar_2, droneConsole_2, powerControl_5).
/// </summary>
static class VotvDeskControls
{
	public static void Build( VotvComputer c )
	{
		switch ( c.Station )
		{
			case "Download": Download( c, VotvDeskVisuals.For( c ) ); break;
			case "Playback": Playback( c, VotvDeskVisuals.For( c ) ); break;
			case "Processing": Processing( c, VotvDeskVisuals.For( c ) ); break;
			case "Coordinates": Coordinates( c ); break;
			case "Radar": Radar( c ); break;
			case "Drone": Drone( c ); break;
			case "Power": Power( c ); break;
		}
	}

	static VotvReceiver socketsReceiver;

	/// <summary>
	/// Whether the 53 base wall sockets are live (powerControl press_light → setActiveTrigger on gamemode.baseSockets):
	/// the Lights breaker is on and no transformer has tripped (generator_C.break calls powerControl.solar, which turns
	/// every breaker off). A scene without the base desk has nothing to cut the power.
	/// </summary>
	public static bool AreSocketsPowered( Scene scene )
	{
		if ( !socketsReceiver.IsValid() || socketsReceiver.Scene != scene ) socketsReceiver = VotvReceiver.Of( scene );
		if ( socketsReceiver is not { } r ) return true;
		if ( !r.LightingOn ) return false;
		if ( r.Controls.Transformers is { } transformers )
			foreach ( var charge in transformers )
				if ( charge <= 0 ) return false;
		return true;
	}

	static DeskState S( VotvComputer c ) => c.Receiver?.Desk ?? VotvReceiver.EmptyDesk;
	static DeskLists L( VotvComputer c ) => c.Receiver?.Lists ?? VotvReceiver.EmptyLists;
	static void Sound( VotvComputer c, string sound, float volume = .5f, float pitch = 1f ) => VotvAudio.Play( sound, c.WorldPosition, volume, pitch, 500 );

	/// <summary>Adds a hitbox at Unreal mesh-local (x, y, z) with half extent (ex, ey, ez) cm at world scale <paramref name="scale"/>.</summary>
	static VotvDeskControl Add( VotvComputer c, string label, (float X, float Y, float Z) at, (float X, float Y, float Z) extent, float scale = 1f )
	{
		var go = new GameObject( c.GameObject, true, $"Control: {label}" ) { NetworkMode = NetworkMode.Never };
		go.Tags.Add( "votv-control" );
		go.LocalPosition = new Vector3( at.X, -at.Y, at.Z ) * UnrealSpace.Scale;
		go.WorldScale = Vector3.One;
		var box = go.AddComponent<BoxCollider>();
		box.Scale = Size( extent, scale );
		box.Static = true;
		var control = go.AddComponent<VotvDeskControl>();
		control.Computer = c;
		control.Label = label;
		control.Box = box;
		return control;
	}

	static void Rotate( VotvDeskControl control, ModelRenderer part, Vector3 axis, Func<float> target, bool wrap = false )
	{
		if ( !part.IsValid() ) return;
		var angle = target();
		part.LocalRotation = Rotation.FromAxis( axis, angle );
		control.Tick += () =>
		{
			var goal = target();
			if ( wrap ) goal = angle + MathF.IEEERemainder( goal - angle, 360 );
			if ( angle == goal || !part.IsValid() ) return;
			angle = angle.Approach( goal, Time.Delta * 540 );
			part.LocalRotation = Rotation.FromAxis( axis, angle );
		};
	}

	static void Push( VotvDeskControl control, ModelRenderer part, Vector3 normal )
	{
		if ( !part.IsValid() ) return;
		var click = control.Click;
		var rest = part.LocalPosition;
		float time = .18f;
		control.Click = () => { time = 0; click?.Invoke(); };
		control.Tick += () =>
		{
			if ( time >= .18f || !part.IsValid() ) return;
			time = MathF.Min( .18f, time + Time.Delta );
			var travel = MathF.Max( 0, MathF.Min( time / .045f, (.18f - time) / .135f ) );
			part.LocalPosition = rest - normal * (.16f * UnrealSpace.Scale * travel);
		};
	}

	static void Move( VotvDeskControl control, (float X, float Y, float Z) at, (float X, float Y, float Z) extent )
	{
		control.LocalPosition = new Vector3( at.X, -at.Y, at.Z ) * UnrealSpace.Scale;
		control.Box.Scale = Size( extent, 1 );
	}

	/// <summary>Box size in inches: slightly generous and never under 1 in, so small knobs are easy to aim at.</summary>
	static Vector3 Size( (float X, float Y, float Z) extent, float scale )
	{
		var k = 2 * scale * UnrealSpace.Scale * 1.15f;
		return new Vector3( MathF.Max( extent.X * k, 1 ), MathF.Max( extent.Y * k, 1 ), MathF.Max( extent.Z * k, 1 ) );
	}

	static VotvDeskControl Command( VotvComputer c, string label, (float, float, float) at, (float, float, float) extent, string command,
		Func<bool> ok = null, string sound = "click", Func<string> value = null )
	{
		var control = Add( c, label, at, extent );
		control.Value = value;
		control.Click = () =>
		{
			// A refused press still goes to the host, which answers with why (no drive, nothing downloaded yet, ...).
			if ( ok?.Invoke() == false ) Sound( c, "deny", .6f );
			else Sound( c, sound );
			c.SendCommand( command );
		};
		return control;
	}

	// ---------------------------------------------------------------- download (buttonsRoot3)

	static void Download( VotvComputer c, VotvDeskVisuals desk )
	{
		// D1: the knobs set each filter's sweep speed, the toggles run the sweep (offset += speed * dt); crouch + use on a knob stops it.
		Filter( c, "Toggle Polarity", (-31.89f, 115.76f, -95.48f), desk?.Part( "psweep" ), "psweep", () => S( c ).PSweep );
		Filter( c, "Toggle Frequency", (17.20f, 115.76f, -95.48f), desk?.Part( "fsweep" ), "fsweep", () => S( c ).FSweep );
		string Pol() => $"Speed {S( c ).PSpeed:+0;-0;0}/s  ·  {S( c ).Polarity:F0}°";
		string Freq() => $"Speed {S( c ).FSpeed:+0;-0;0}/s  ·  {S( c ).Frequency:F0}";
		Knob( c, "+1 polarity", (-22.94f, 115.40f, -96.90f), desk, "ptune", 1, Pol );
		Knob( c, "+5 polarity", (-16.65f, 115.32f, -96.90f), desk, "ptune", 5, Pol );
		Knob( c, "+15 polarity", (-10.36f, 115.24f, -96.90f), desk, "ptune", 15, Pol );
		Knob( c, "+1 frequency", (26.12f, 114.78f, -96.90f), desk, "ftune", 1, Freq );
		Knob( c, "+10 frequency", (32.41f, 114.70f, -96.90f), desk, "ftune", 10, Freq );
		Knob( c, "+100 frequency", (38.70f, 114.62f, -96.90f), desk, "ftune", 100, Freq );
		var dir = Add( c, "Switch polarity direction", (35.41f, 91.87f, -88.79f), (4, 4, 4) );
		dir.Value = () => S( c ).Direction switch { 0 => "Right", 1 => "Linear", _ => "Left" };
		dir.Click = () => { Sound( c, "tick" ); Sound( c, "click" ); c.SendCommand( "direction" ); };
		// The cooked pointer faces LIN. Project the three lens centers onto its tilted face for the detents.
		Rotate( dir, desk?.Part( "direction" ), new Vector3( .2207f, -.0761f, .9724f ).Normal,
			() => S( c ).Direction switch { 0 => -52, 1 => 0, _ => 54 } );
		if ( desk.IsValid() )
		{
			void UpdateLamps()
			{
				var s = S( c );
				desk.SetDownloadLamps( s.Direction, VotvScreens.Powered( "Download", s ), VotvShared.HasModule?.Invoke( 4 ) == true, s.CanSave );
			}
			UpdateLamps();
			dir.Tick += UpdateLamps;
		}

		var save = Command( c, "Save signal", (-4.5f, 92.93f, -89f), (5, 5, 5), "save", () => S( c ).CanSave,
			value: () => S( c ).Signal == null ? "No signal" : S( c ).CanSave ? S( c ).Signal : $"Downloaded {S( c ).Downloaded * 100:F0}%" );
		Push( save, desk?.Part( "save" ), Vector3.Up );

		// The red [[[Delete signal]]] button only collides while the flip-up cap is open.
		var delete = Command( c, "[[[Delete signal]]]", (-22.14f, 93.41f, -89f), (3, 3, 3), "discard", () => S( c ).Signal != null );
		delete.Icon = "delete_forever";
		Push( delete, desk?.Part( "discard" ), new Vector3( -.0506f, .0195f, .9985f ).Normal );
		var cap = Add( c, "Open lid", (-22.13f, 92f, -89f), (4, 5, 3) );
		cap.Icon = "expand_less";
		cap.Click = () => { c.SendCommand( "cap" ); Sound( c, "switch", .6f ); };
		var lid = FindPart( c, "newdeskDelCap", 60 )?.GetComponent<ModelRenderer>();
		var lidBind = lid?.LocalRotation ?? Rotation.Identity;
		var bounds = lid?.Model.Bounds;
		float lidOpen = c.CapOpen ? 1 : 0;
		void PoseLid()
		{
			if ( lid.IsValid() && bounds is { } box )
			{
				var eased = lidOpen * lidOpen * (3 - 2 * lidOpen);
				lid.LocalRotation = lidBind * Rotation.FromRoll( -90 * eased );
				cap.WorldPosition = lid.WorldTransform.PointToWorld( box.Center );
				cap.WorldRotation = lid.WorldRotation;
			}
			cap.Label = c.CapOpen ? "Close lid" : "Open lid";
			delete.Box.Enabled = c.CapOpen && lidOpen >= .75f;
		}
		if ( bounds is { } capBounds ) cap.Box.Scale = capBounds.Size;
		PoseLid();
		cap.Tick = () =>
		{
			var target = c.CapOpen ? 1f : 0f;
			if ( lidOpen == target ) return;
			lidOpen = lidOpen.Approach( target, Time.Delta * 4 );
			PoseLid();
		};
		cap.Restore = () => { if ( lid.IsValid() ) lid.LocalRotation = lidBind; };

		var phone = Add( c, "Doesn't work", (-59.49f, 48.46f, -77.26f), (7, 8, 4) );
		phone.Icon = "call";
		phone.Click = () => { Sound( c, "click" ); c.Flash( "The red phone doesn't work" ); };
	}

	/// <summary>A sweep toggle: <paramref name="command"/> (fsweep / psweep) flips whether that filter moves at its speed.</summary>
	static void Filter( VotvComputer c, string label, (float, float, float) at, ModelRenderer part, string command, Func<bool> running )
	{
		var toggle = Add( c, label, at, (2.5f, 4, 6) );
		toggle.Icon = "toggle_on";
		toggle.Value = () => running() ? "Sweep ON" : "Sweep OFF";
		toggle.Click = () =>
		{
			if ( VotvScreens.Powered( "Download", S( c ) ) )
				Sound( c, running() ? "/Game/audio/effects/button_computer_turnoff" : "/Game/audio/effects/button_computer_turnon" );
			c.SendCommand( command );
		};
		Rotate( toggle, part, new Vector3( .382f, .924f, 0 ).Normal, () => running() ? 40 : 0 );
	}

	/// <summary>A speed knob: +step per press or wheel notch (ftune / ptune); crouch + use zeroes the speed (fstop / pstop).</summary>
	static void Knob( VotvComputer c, string label, (float, float, float) at, VotvDeskVisuals desk, string command, int step, Func<string> value )
	{
		var knob = Add( c, label, at, (2.3f, 2.3f, 3) );
		knob.Icon = "tune";
		knob.Value = () => $"{value()}  ·  Crouch+Use: stop";
		float angle = 0;
		void Turn( int sign )
		{
			Sound( c, "/Game/audio/effects/tick1", .25f );
			angle -= 30 * sign;
			c.SendCommand( $"{command} {step * sign}" );
		}
		knob.Click = () =>
		{
			if ( !Input.Down( "duck" ) ) { Turn( 1 ); return; }
			Sound( c, "click", .4f );
			c.SendCommand( command == "ftune" ? "fstop" : "pstop" );
		};
		knob.Scroll = Turn;
		Rotate( knob, desk?.Part( $"{command} {step}" ), Vector3.Up, () => angle );
	}

	// ---------------------------------------------------------------- playback (buttonsRoot2)

	static void Playback( VotvComputer c, VotvDeskVisuals desk )
	{
		Command( c, "Play/Stop", (-36.43f, 109.19f, -96.10f), (5, 6, 5), "play", () => L( c ).Archive.Count > 0,
			value: () => S( c ).PlayingStation == "Playback" ? $"Playing {S( c ).Playing}" : "Stopped" ).Icon = "play_arrow";
		Command( c, "Import/Export", (33.00f, 78.73f, -88.51f), (8, 5, 6), "transfer", () => !string.IsNullOrEmpty( c.Readout ),
			value: () => string.IsNullOrEmpty( c.Readout ) ? "No drive" : c.Readout ).Icon = "swap_vert";

		var list = Add( c, "Scroll signal list", (25.25f, 120.26f, -97.15f), (11, 3, 4) );
		list.Icon = "list";
		list.Value = () => L( c ).Archive.Count == 0 ? "Archive empty" : $"{S( c ).Selected + 1}/{L( c ).Archive.Count}  {L( c ).Archive[Math.Clamp( S( c ).Selected, 0, L( c ).Archive.Count - 1 )].Name}";
		list.Click = () => { Sound( c, "tick", .3f ); c.SendCommand( "next" ); };
		list.Scroll = sign =>
		{
			var count = L( c ).Archive.Count;
			if ( count == 0 ) return;
			Sound( c, "tick", .25f );
			c.SendCommand( $"select {((S( c ).Selected - sign) % count + count) % count}" );
		};
		Rotate( list, desk?.Part( "list" ), new Vector3( -.3845f, .9231f, 0 ).Normal, () => -36 * S( c ).Selected, wrap: true );

		var volume = Add( c, "Playback volume", (-17.24f, 115.53f, -99.93f), (4, 4, 6) );
		volume.Icon = "volume_up";
		volume.Value = () => $"{c.Volume * 100:F0}%";
		volume.Click = () => { c.Volume = c.Volume >= 1 ? .2f : MathF.Min( 1, c.Volume + .2f ); c.Dirty = true; Sound( c, "tick", .3f ); };
		volume.Scroll = sign => { c.Volume = Math.Clamp( c.Volume + .05f * sign, 0, 1 ); c.Dirty = true; Sound( c, "tick", .2f ); };
		Rotate( volume, desk?.Part( "volume" ), Vector3.Up, () => 270 * (1 - c.Volume) );

		Command( c, "Save signal", (51.47f, 120.41f, -96.70f), (4, 3, 4), "savepc",
			() => L( c ).Archive.Count > 0 && !L( c ).Database.Any( d => d.Name == L( c ).Archive[Math.Clamp( S( c ).Selected, 0, L( c ).Archive.Count - 1 )].Name ) ).Icon = "save";

		var vis = Add( c, "Toggle spectrogram", (51.03f, 96.94f, -92.42f), (4, 4, 4) );
		vis.Icon = "graphic_eq";
		vis.Value = () => VotvShared.HasModule?.Invoke( 2 ) == true ? (c.Spectrogram ? "Spectrogram" : "Waveform") : "Waveform (needs Spectrogram module)";
		vis.Click = () =>
		{
			if ( VotvShared.HasModule?.Invoke( 2 ) != true ) { Sound( c, "deny", .5f ); c.Flash( "Spectrogram visualisation module required" ); return; }
			c.Spectrogram = !c.Spectrogram;
			c.Dirty = true;
			Sound( c, "click" );
		};

		Sarv( c, "SARV: min", (-22.24f, 104.66f, -96.40f), desk?.Part( "sarv min" ), -10, () => c.SarvMin, v => c.SarvMin = MathF.Min( v, c.SarvMax - .5f ) );
		Sarv( c, "SARV: max", (-12.24f, 104.66f, -96.40f), desk?.Part( "sarv max" ), 10, () => c.SarvMax, v => c.SarvMax = MathF.Max( v, c.SarvMin + .5f ) );
	}

	static void Sarv( VotvComputer c, string label, (float, float, float) at, ModelRenderer part, float initial, Func<float> get, Action<float> set )
	{
		var knob = Add( c, label, at, (2, 2, 6) );
		knob.Icon = "tune";
		knob.Value = () => $"[{c.SarvMin:F2}]:[{c.SarvMax:F2}]";
		knob.Click = () => { set( get() >= 10 ? -10 : get() + 1 ); c.Dirty = true; Sound( c, "tick", .25f ); };
		knob.Scroll = sign => { set( Math.Clamp( get() + .25f * sign, -10, 10 ) ); c.Dirty = true; Sound( c, "tick", .2f ); };
		Rotate( knob, part, Vector3.Up, () => -13.5f * (get() - initial) );
	}

	// ---------------------------------------------------------------- processing (buttonsRoot)

	static void Processing( VotvComputer c, VotvDeskVisuals desk )
	{
		Command( c, "Import\\Export", (-24.20f, 65.16f, -80.91f), (7, 5, 4), "transfer", () => !S( c ).Processing && !string.IsNullOrEmpty( c.Readout ),
			value: () => string.IsNullOrEmpty( c.Readout ) ? "No drive in slot"
				: S( c ).Processor != null ? $"Export {S( c ).Processor} Lv{S( c ).ProcLevel} → {c.Readout}"
				: $"Upload {c.Readout} → processor" ).Icon = "swap_vert";
		Command( c, "Start", (-15.25f, 112.28f, -95.12f), (4, 4, 5), "start",
			() => !S( c ).Processing && S( c ).Processor != null && S( c ).LevelCap > 0 && S( c ).ProcLevel < Math.Min( 3, S( c ).LevelCap ),
			value: () => S( c ).Processor is { } p ? $"{p} LV{S( c ).ProcLevel}" : "Processor empty" ).Icon = "play_arrow";
		Command( c, "Stop", (2.72f, 112.28f, -95.12f), (4, 4, 5), "stop", () => S( c ).Processing,
			value: () => S( c ).Processing ? $"{S( c ).ProcProgress:F0}%" : "Idle" ).Icon = "stop";
		var level = Add( c, "Change max computing level", (-17.47f, 88.30f, -86.57f), (4, 4, 4) );
		level.Icon = "stacked_bar_chart";
		level.Value = () => $"LV{S( c ).TargetLevel} (cap LV{S( c ).LevelCap})";
		level.Click = () => { Sound( c, "tick", .25f, 1.5f ); c.SendCommand( "level" ); };
		Rotate( level, desk?.Part( "level" ), Vector3.Up, () => 45 * (1 - S( c ).TargetLevel) );
	}

	// ---------------------------------------------------------------- coordinates (buttonsRoot1 + screen buttons)

	static void Coordinates( VotvComputer c )
	{
		var use = Add( c, "Use coordinates", (0f, 69.89f, -86.67f), (35, 25, 5) );
		use.Icon = "my_location";
		use.Click = () => { Sound( c, "click" ); c.Focus( use.Presser ); };

		// screenbutton_* under the coordinates screen (2.5 x 5 x 2.5 at the screen's 0.7 scale).
		(string Label, float X, int Cursor, int Bring)[] row =
		{
			("Select center", -40.40f, 4, 0), ("Select coordinate 1", -32.50f, 1, 0), ("Select coordinate 2", -24.60f, 2, 0),
			("Select coordinate 3", -16.70f, 3, 0), ("Bring coordinate 1", -1.50f, 0, 1), ("Bring coordinate 2", 6.40f, 0, 2),
			("Bring coordinate 3", 14.30f, 0, 3),
		};
		foreach ( var b in row )
		{
			var button = Add( c, b.Label, (b.X, 10f, -22f), (2.5f, 5f, 2.5f), .7f );
			button.Icon = b.Cursor > 0 ? "ads_click" : "open_with";
			if ( b.Cursor > 0 )
			{
				// The host's selected target: 0-2 a vertex, 3 the view (centre button).
				var target = b.Cursor % 4;
				button.Value = () => S( c ).CoordTarget == target ? "Selected" : null;
				button.Click = () => { c.SendCommand( $"target {target}" ); };
			}
			else
			{
				button.Value = () => S( c ).TowerHealth is { Length: > 2 } towers && towers[b.Bring - 1] < 0
					? $"Coordinate radar cr{b.Bring} is offline" : "Moves the coordinate to the view cursor";
				button.Click = () => c.SendCommand( $"bring {b.Bring - 1}" );
			}
		}
	}


	// ---------------------------------------------------------------- radar (panel_radar)

	static void Radar( VotvComputer c )
	{
		var lever = Add( c, "Stop alarm", (40f, 8f, -41.33f), (15, 5, 8) );
		lever.Icon = "notifications_off";
		lever.Value = () => S( c ).RadarAlarm ? "ALARM ACTIVE — pull to silence" : "Standby";
		lever.Click = () => { Sound( c, "lever", .6f ); c.SendCommand( "alarm" ); };
		var panel = Add( c, "Use radar", (0f, 40.29f, -75.57f), (55, 20, 5) );
		panel.Icon = "radar";
		panel.Click = () => { Sound( c, "radar_beep", .5f ); c.Focus( panel.Presser ); };
	}

	// ---------------------------------------------------------------- drone console (droneConsole, scale 0.75)

	static void Drone( VotvComputer c )
	{
		var door = Add( c, "Open", (0f, 31f, 0f), (50, 2, 75), .75f );
		door.Icon = "door_front";
		door.Click = () => { Sound( c, "door_open", .6f ); c.SendCommand( "door" ); };
		var call = Command( c, "Call drone", (11f, 27f, -15f), (30, 2, 20), "call", () => S( c ).DroneOpen && S( c ).Delivery <= 0, "success",
			() => S( c ).Delivery > 0 ? $"Drone is active  {S( c ).Delivery:F0}s" : "Status: Online" );
		call.Icon = "flight";
		var timer = Command( c, "Drone timer", (-31f, 25f, -15f), (15, 10, 15), "timer", null, "modify",
			() => S( c ).LeaveAfter ? "Leave after 5 minutes" : "Stay indefinitely" );
		timer.Icon = "timer";
		var leaf = FindPart( c, "droneconsole2_consoledoor", 60 );
		var bind = leaf?.LocalRotation ?? Rotation.Identity;
		float open = 0;
		bool? doorShown = null;
		door.Tick = () =>
		{
			var opened = S( c ).DroneOpen;
			if ( doorShown != opened )
			{
				doorShown = opened;
				door.Label = opened ? "Close" : "Open";
				// Buttons only collide while the door is open (setButtonsCollision); the open door keeps a strip at its hinge.
				call.Box.Enabled = timer.Box.Enabled = opened;
				if ( opened ) Move( door, (-53.43f, 31f, 0f), (6 * .75f, 2 * .75f, 75 * .75f) );
				else Move( door, (0f, 31f, 0f), (50 * .75f, 2 * .75f, 75 * .75f) );
			}
			if ( open == (opened ? 1f : 0f) ) return;
			open = open.Approach( opened ? 1 : 0, Time.Delta * 2.5f );
			// shortcut: hinge is doorAx (vertical, at the door origin); flip the sign if the door swings into the body.
			if ( leaf.IsValid() ) leaf.LocalRotation = bind * Rotation.FromYaw( 100 * open );
		};
	}

	// ---------------------------------------------------------------- power box (powerControl / powerblock2)

	static readonly (string Label, string Command, int Index, float Z)[] Breakers =
	{
		// power_* boxes (12 x 5 x 12) in powerblock-local space.
		("Computers", "processing", 0, 185.3f), ("Download", "download", 1, 153.633f), ("Coordinates", "coordinates", 2, 121.967f),
		("Playback", "playback", 3, 90.3f), ("Lights", "lights", 4, 58.633f),
	};

	static void Power( VotvComputer c )
	{
		// The cooked lever_N meshes are their own placements; find them by height to flip the real ones.
		var levers = c.Scene.GetAllComponents<ModelRenderer>()
			.Where( r => r.GameObject.Name == c.GameObject.Name && r.Model?.ResourcePath?.EndsWith( "/powerblock2lever.vmdl", StringComparison.OrdinalIgnoreCase ) == true && r.WorldPosition.Distance( c.WorldPosition ) < 150 )
			.Select( r => r.GameObject ).ToList();

		foreach ( var b in Breakers )
		{
			var control = Add( c, b.Label, (-44.283f, 88f, b.Z), (12, 5, 12) );
			control.Icon = "power_settings_new";
			bool On() => S( c ).Power is not { Length: 5 } p || p[b.Index];
			control.Value = () => On() ? "ON" : "OFF";
			control.Click = () => c.SendCommand( b.Command );

			var lever = levers.FirstOrDefault( l => MathF.Abs( c.WorldTransform.PointToLocal( l.WorldPosition ).z - b.Z * UnrealSpace.Scale ) < UnrealSpace.Scale );
			var bind = lever?.LocalRotation ?? Rotation.Identity;
			control.Restore = () => { if ( lever.IsValid() ) lever.LocalRotation = bind; };
			// Status glow in front of each lever (powerControl eff_*_on / eff_*_off: green / red flares).
			var glow = new GameObject( control.GameObject, true, $"Breaker glow: {b.Label}" ) { NetworkMode = NetworkMode.Never };
			var light = glow.AddComponent<PointLight>();
			light.Radius = 7f;
			light.Attenuation = 10000f / (1.5f * 1.5f);
			light.Shadows = false;
			bool? shown = null;
			var posed = false;
			float t = On() ? 1 : 0;
			control.Tick = () =>
			{
				var on = On();
				if ( shown != on )
				{
					// Everyone near the box hears the clunk when the host state flips (powerControl.playSND).
					if ( shown != null ) VotvAudio.Play( on ? "breaker_on" : "breaker_off", control.WorldPosition, .5f, 1, 600 );
					shown = on;
					// eff_*_on sits 5 cm above the lever, eff_*_off 5 cm below, just in front of the panel.
					glow.WorldPosition = c.WorldTransform.PointToWorld( new Vector3( -26.3f, -92f, b.Z + (on ? 5 : -5) ) * UnrealSpace.Scale );
					light.LightColor = (on ? new Color( .1f, 1f, .2f ) : new Color( 1f, .08f, .05f )) * 1.2f;
				}
				if ( t == (on ? 1f : 0f) && shown == on && posed ) return;
				posed = true;
				t = t.Approach( on ? 1 : 0, Time.Delta * 4 ); // MoveComponentTo over 0.25 s
				if ( lever.IsValid() ) lever.WorldRotation = c.WorldRotation * Rotation.FromRoll( 45 - 90 * t );
			};
		}
	}

	/// <summary>A cooked mesh placement near the station by model name (lids, doors), or null.</summary>
	static GameObject FindPart( VotvComputer c, string mesh, float range ) => c.Scene.GetAllComponents<ModelRenderer>()
		.Where( r => r.GameObject.Name == c.GameObject.Name && r.Model?.ResourcePath?.EndsWith( $"/{mesh}.vmdl", StringComparison.OrdinalIgnoreCase ) == true && r.WorldPosition.Distance( c.WorldPosition ) < range )
		.MinBy( r => r.WorldPosition.Distance( c.WorldPosition ) )?.GameObject;
}

/// <summary>Separates the moving triangles and lamp lenses from the cooked desk mesh, sharing the original collision.</summary>
public sealed class VotvDeskVisuals : Component
{
	const string DeskMesh = "/Game/meshes/deskPanels2/newnewdesk";
	const string PolarityMaterial = "/Game/meshes/deskPanels2/inst_deskpanels2_polarity";
	const string ProcessMaterial = "/Game/meshes/deskPanels2/inst_deskpanels2_process";

	// Alpha 0.9.0n LOD0. Starts and counts are triangles (not indices), measured from the cooked mesh.
	// Pivots are in desk-local Unreal cm. The switch bezels, button collars and lamp housings stay in the shell.
	static readonly (string Name, Vector3 Pivot, (int First, int Count)[] Ranges)[] Parts =
	[
		("psweep", new( -115.32f, -33.17f, 55.66f ), [(2471, 16), (4893, 48), (6075, 16), (6435, 8), (7069, 48)]),
		("fsweep", new( -102.62f, -65.07f, 55.66f ), [(2295, 16), (4845, 48), (5955, 16), (6427, 8), (7021, 48)]),
		("ptune 1", new( -112.41f, -38.65f, 54.52f ), [(2487, 24), (5315, 66), (6091, 24), (6549, 24)]),
		("ptune 5", new( -110.78f, -42.74f, 54.52f ), [(2511, 24), (4749, 48), (5381, 18), (6115, 24), (6573, 24)]),
		("ptune 15", new( -109.15f, -46.84f, 54.52f ), [(2535, 24), (4797, 48), (5435, 18), (6139, 24), (6597, 24)]),
		("ftune 1", new( -99.71f, -70.56f, 54.52f ), [(2311, 24), (4653, 48), (5261, 18), (5971, 24), (6477, 24)]),
		("ftune 10", new( -98.08f, -74.65f, 54.52f ), [(2335, 24), (5279, 18), (5471, 48), (5995, 24), (6501, 24)]),
		("ftune 100", new( -96.45f, -78.74f, 54.52f ), [(2359, 24), (4701, 48), (5297, 18), (6019, 24), (6525, 24)]),
		("direction", new( -112.057f, -82.695f, 60.067f ), [(7919, 24), (8571, 18), (8721, 20), (8781, 18), (8973, 24), (10533, 48)]),
		// The three red dome indicator bulbs below the R / LIN / L labels (section mat 3 = inst_deskpanels2_process).
		("right lamp", new( -110.68f, -87.20f, 60.44f ), [(9361, 20), (10225, 20), (10749, 40)]),
		("linear lamp", new( -116.22f, -84.33f, 61.48f ), [(9341, 20), (10205, 20), (10709, 40)]),
		("left lamp", new( -114.09f, -78.45f, 60.53f ), [(9381, 20), (10245, 20), (10909, 40)]),
		("save", new( -122.02f, -56.58f, 61.78f ), [(7279, 90)]),
		("discard", new( -126.48f, -45.19f, 61.28f ), [(7189, 90)]),
		("list", new( 109.102f, -35.205f, 54.299f ), [(12709, 96), (14053, 288), (14605, 96), (15585, 144)]),
		("volume", new( 100.414f, -64.423f, 56.656f ), [(11229, 16), (11647, 32), (14589, 16), (15025, 8)]),
		("sarv min", new( 106.02f, -70.62f, 56.66f ), [(11261, 16), (11711, 32), (15041, 8), (15281, 16)]),
		("sarv max", new( 108.76f, -64.03f, 56.66f ), [(11245, 16), (11679, 32), (15033, 8), (15265, 16)]),
		("level", new( 127.926f, 31.963f, 65.054f ), [(7411, 7), (8167, 24), (8698, 23), (8765, 16), (10581, 48)]),
	];

	readonly Dictionary<string, ModelRenderer> parts = new();
	ModelRenderer source;
	Model original, shell;
	Material litRed, litSave;
	int lampMask = -1;

	internal static VotvDeskVisuals For( VotvComputer station )
	{
		bool SameDesk( GameObject go ) => go.Name == station.GameObject.Name && go.WorldPosition.Distance( station.WorldPosition ) < 160;
		var scene = station.Scene;
		if ( scene.GetAllComponents<VotvDeskVisuals>().FirstOrDefault( v => SameDesk( v.GameObject ) ) is { } built )
			return built.shell is null ? null : built;
		if ( Sandbox.Mounting.Directory.Get( "votv" ) is not VotvMount mount ) return null;
		var renderer = scene.GetAllComponents<ModelRenderer>().FirstOrDefault( r => SameDesk( r.GameObject )
			&& r.Model?.ResourcePath?.EndsWith( "/deskPanels2/newnewdesk.vmdl", StringComparison.OrdinalIgnoreCase ) == true );
		if ( !renderer.IsValid() ) return null;

		var visuals = renderer.GameObject.AddComponent<VotvDeskVisuals>();
		try
		{
			visuals.Split( mount, renderer );
			return visuals;
		}
		catch ( Exception ex )
		{
			Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"Could not animate the VotV desk mesh: {ex.Message}" );
			visuals.Destroy();
			return null;
		}
	}

	internal ModelRenderer Part( string name ) => parts.GetValueOrDefault( name );

	internal void SetDownloadLamps( int direction, bool powered, bool automatic, bool canSave )
	{
		if ( !IsValid || litRed is null ) return;
		var mask = powered ? (automatic ? 7 : 1 << direction) | (canSave ? 8 : 0) : 0;
		if ( lampMask == mask ) return;
		lampMask = mask;
		SetLamp( "right lamp", 1, litRed );
		SetLamp( "linear lamp", 2, litRed );
		SetLamp( "left lamp", 4, litRed );
		SetLamp( "save", 8, litSave );

		void SetLamp( string name, int flag, Material mat )
		{
			var lamp = Part( name );
			if ( lamp.IsValid() ) lamp.MaterialOverride = (mask & flag) != 0 ? mat : null;
		}
	}

	void Split( VotvMount mount, ModelRenderer renderer )
	{
		var pakPath = VotvMount.ToPakPath( DeskMesh );
		var package = mount.Open( pakPath );
		var mesh = StaticMeshReader.Read( package );
		uint layout = 2166136261;
		foreach ( var i in mesh.Indices ) layout = unchecked((layout ^ (uint)i) * 16777619);
		if ( mesh.VertexCount != 23720 || layout != 0x2a01b9ca )
			throw new InvalidOperationException( "Unexpected newnewdesk LOD0 triangle layout" );

		var moved = new bool[mesh.Indices.Length / 3];
		var cutouts = new List<(string Name, Vector3 Pivot, Model Model)>();
		foreach ( var (name, pivot, ranges) in Parts )
		{
			var triangles = ranges.SelectMany( r => Enumerable.Range( r.First, r.Count ) ).ToArray();
			foreach ( var t in triangles )
			{
				if ( moved[t] ) throw new InvalidOperationException( $"Overlapping triangle ranges for {name}" );
				moved[t] = true;
			}
			cutouts.Add( (name, pivot.WithY( -pivot.y ) * UnrealSpace.Scale, Slice( name, pivot, triangles )) );
		}
		var body = Slice( "body", Vector3.Zero, Enumerable.Range( 0, moved.Length ).Where( t => !moved[t] ) );

		source = renderer;
		original = renderer.Model;
		foreach ( var (name, pivot, model) in cutouts )
		{
			var go = new GameObject( GameObject, true, name ) { NetworkMode = NetworkMode.Never, Flags = GameObjectFlags.NotSaved };
			go.LocalPosition = pivot;
			var part = go.AddComponent<ModelRenderer>();
			parts.Add( name, part );
			part.Model = model;
			part.RenderType = renderer.RenderType;
		}

		// Build lit overrides from the emissive template so g_tSelfIllumMask is declared, keeping each part's own texture.
		Material MakeLit( string ueMat, Vector4 tint, float brightness )
		{
			var tex = MaterialInfo.Read( mount, VotvMount.ToPakPath( ueMat ) ).BaseColor is { } colorPath
				&& mount.MountUrl( colorPath, ".vtex" ) is { } colorUrl ? Texture.Load( colorUrl ) : null;
			var mat = Material.Load( "materials/dev/primary_white_emissive.vmat" ).CreateCopy();
			mat.Set( "g_tColor", tex is { IsValid: true, IsError: false } ? tex : Texture.White );
			mat.SetFeature( "F_SELF_ILLUM", 1 );
			mat.Set( "g_tSelfIllumMask", Texture.White );
			mat.Set( "g_flSelfIllumAlbedoFactor", 1f );
			mat.Set( "g_vSelfIllumTint", tint );
			mat.Set( "g_flSelfIllumScale", 1f );
			mat.Set( "g_flSelfIllumBrightness", brightness );
			return mat;
		}
		litRed = MakeLit( ProcessMaterial, new Vector4( 1f, 0.18f, 0.12f, 1f ), 1.6f );
		litSave = MakeLit( PolarityMaterial, new Vector4( 1f, 1f, 1f, 1f ), 1.4f );
		renderer.Model = shell = body;

		Model Slice( string name, Vector3 pivot, IEnumerable<int> triangles )
		{
			var selected = triangles.ToHashSet();
			var indices = new List<int>();
			var vertices = new Dictionary<int, int>();
			var positions = new List<float>();
			var normals = new List<float>();
			var tangents = new List<float>();
			var uvs = new List<float>();
			var slice = new MeshData { Materials = mesh.Materials };
			foreach ( var section in mesh.Sections )
			{
				var first = indices.Count;
				for ( var t = section.FirstIndex / 3; t < section.FirstIndex / 3 + section.NumTriangles; t++ )
				{
					if ( !selected.Contains( t ) ) continue;
					for ( var corner = 0; corner < 3; corner++ )
					{
						var vertex = mesh.Indices[3 * t + corner];
						if ( !vertices.TryGetValue( vertex, out var slot ) )
						{
							vertices[vertex] = slot = vertices.Count;
							positions.Add( mesh.Positions[3 * vertex] - pivot.x );
							positions.Add( mesh.Positions[3 * vertex + 1] - pivot.y );
							positions.Add( mesh.Positions[3 * vertex + 2] - pivot.z );
							normals.AddRange( mesh.Normals.AsSpan( 3 * vertex, 3 ) );
							tangents.AddRange( mesh.Tangents.AsSpan( 4 * vertex, 4 ) );
							uvs.AddRange( mesh.UVs.AsSpan( 2 * vertex, 2 ) );
						}
						indices.Add( slot );
					}
				}
				if ( indices.Count > first ) slice.Sections.Add( new() { FirstIndex = first, NumTriangles = (indices.Count - first) / 3, MaterialIndex = section.MaterialIndex } );
			}
			if ( indices.Count != selected.Count * 3 ) throw new InvalidOperationException( $"Unexpected material sections for {name}" );
			slice.VertexCount = vertices.Count;
			slice.Positions = positions.ToArray();
			slice.Normals = normals.ToArray();
			slice.Tangents = tangents.ToArray();
			slice.UVs = uvs.ToArray();
			slice.Indices = indices.ToArray();
			var model = VotvModel.Build( mount, package, slice, $"votv_desk_{name}", pakPath, mirror: false, collision: false );
			return model is { IsError: false } ? model : throw new InvalidOperationException( $"Could not build {name}" );
		}
	}

	protected override void OnDestroy()
	{
		if ( source.IsValid() && source.Model == shell ) source.Model = original;
		foreach ( var part in parts.Values )
		{
			if ( !part.IsValid() ) continue;
			part.MaterialOverride = null;
			part.GameObject.Destroy();
		}
		parts.Clear();
		litRed = null;
		litSave = null;
	}
}
