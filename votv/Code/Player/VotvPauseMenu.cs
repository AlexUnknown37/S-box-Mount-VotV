using System;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

/// <summary>
/// VotV-mode Pause &amp; Settings menu (opened with ESC while in VotV mode, or <c>votv_menu</c>).
/// Offers quick Resume, tabbed Camera / Audio / Interface / Controls settings with live draggable sliders
/// persisted via <see cref="VotvSettings"/>, quick jump to Co-op Admin (F7), and Exit VotV Mode.
/// </summary>
static class VotvPauseMenu
{
	public const string Kind = "pause";

	enum Tab { Camera, Audio, Interface, Controls, Help }

	static Tab _tab = Tab.Camera;
	static string _openHelpId;

	public static void Open( VotvPlayerSystem system )
	{
		if ( system.ModalKind == Kind ) { system.CloseModal(); return; }
		PlayUi( system, "/Game/audio/ui/buttonclick", .45f );
		system.OpenModal( Kind, root => Build( system, root ) );
	}

	[ConCmd( "votv_menu" )]
	public static void MenuCommand()
	{
		var system = Game.ActiveScene?.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( system is null ) return;
		Open( system );
	}

	[ConCmd( "votv_settings" )]
	public static void SettingsCommand() => MenuCommand();

	static void PlayUi( VotvPlayerSystem system, string sound, float vol = .4f )
	{
		var at = system.Scene?.Camera?.WorldPosition ?? system.Player?.EyePosition ?? Vector3.Zero;
		VotvAudio.Play( sound, at, vol, 1f, 5000f );
	}

	static void Build( VotvPlayerSystem system, Panel root )
	{
		// Soft dim backdrop behind the pause window so the live scene remains visible while adjusting FOV/brightness.
		var backdrop = root.Add.Panel( "pause-bg" );
		var win = backdrop.Add.Panel( "pause-win" );

		// Header
		var head = win.Add.Panel( "head" );
		var clock = VotvDayNight.Find( system.Scene );
		var titleBox = head.Add.Panel( "pause-title-box" );
		titleBox.Add.Label( "VOICES OF THE VOID  ·  PAUSED" );
		if ( clock.IsValid() )
			titleBox.Add.Label( clock.Tracker, "dim" );
		VotvUi.Button( head, "RESUME [ESC]", () =>
		{
			PlayUi( system, "/Game/audio/ui/buttonclick" );
			system.CloseModal();
		} );

		var body = win.Add.Panel( "cols" );

		// Left navigation rail (VotV ui_menu style)
		var rail = body.Add.Panel( "pause-rail" );
		NavAction( rail, "RESUME GAME", () => { PlayUi( system, "/Game/audio/ui/buttonclick" ); system.CloseModal(); }, primary: true );

		rail.Add.Label( "SETTINGS", "pause-sec" );
		NavTab( rail, "Camera & View", Tab.Camera, system );
		NavTab( rail, "Audio Channels", Tab.Audio, system );
		NavTab( rail, "Interface & HUD", Tab.Interface, system );
		NavTab( rail, "Controls", Tab.Controls, system );
		NavTab( rail, "Help Manual", Tab.Help, system );

		rail.Add.Label( "SESSION", "pause-sec" );
		if ( Networking.IsHost )
			NavAction( rail, "Save Game", () =>
			{
				PlayUi( system, "/Game/audio/ui/buttonclick" );
				VotvSave.Save( system.Scene, out var msg );
				system.Toast( msg );
				system.RebuildModal();
			} );
		if ( VotvSave.HasSave )
		{
			NavAction( rail, "Load Game", () =>
			{
				PlayUi( system, "/Game/audio/ui/buttonclick" );
				VotvSave.Load( system.Scene, out var msg );
				system.Toast( msg );
				system.CloseModal();
			} );
		}
		NavAction( rail, "Co-op Admin [F7]", () =>
		{
			PlayUi( system, "/Game/audio/ui/buttonclick" );
			VotvAdminMenu.Toggle( system );
		} );
		NavAction( rail, "Exit VotV Mode [P]", () =>
		{
			PlayUi( system, "/Game/audio/ui/buttonclick" );
			system.CloseModal();
			system.ExitVotvMode();
			system.Toast( "Returned to Sandbox mode — press ESC for s&box menu, P for VotV mode." );
		} );

		// Right content pane
		var pane = body.Add.Panel( "pause-pane" );
		var list = pane.Add.Panel( "list" );

		switch ( _tab )
		{
			case Tab.Camera: BuildCamera( list, system ); break;
			case Tab.Audio: BuildAudio( list, system ); break;
			case Tab.Interface: BuildInterface( list, system ); break;
			case Tab.Controls: BuildControls( list ); break;
			case Tab.Help: BuildHelp( list, system ); break;
		}

		// Footer bar with Reset Defaults
		var foot = pane.Add.Panel( "pause-foot" );
		foot.Add.Label( "Changes apply immediately and are saved automatically.", "dim" );
		if ( _tab is not (Tab.Controls or Tab.Help) )
		{
			VotvUi.Button( foot, "Reset Defaults", () =>
			{
				PlayUi( system, "/Game/audio/ui/buttonclick" );
				VotvSettings.ResetDefaults();
				system.RebuildModal();
				system.Toast( "VotV settings reset to defaults." );
			} );
		}
	}

	static void NavAction( Panel parent, string label, Action click, bool primary = false )
	{
		var btn = parent.Add.Label( label, primary ? "pause-nav primary" : "pause-nav" );
		btn.AddEventListener( "onclick", click );
	}

	static void NavTab( Panel parent, string label, Tab tab, VotvPlayerSystem system )
	{
		var active = _tab == tab;
		var btn = parent.Add.Label( active ? $"> {label}" : $"  {label}", active ? "pause-nav active" : "pause-nav" );
		btn.AddEventListener( "onclick", () =>
		{
			if ( _tab == tab ) return;
			_tab = tab;
			PlayUi( system, "/Game/audio/ui/buttonclick", .35f );
			system.RebuildModal();
		} );
	}

	static void BuildCamera( Panel list, VotvPlayerSystem system )
	{
		Section( list, "FIELD OF VIEW" );
		VotvUi.Slider( list, "Field of View (FOV)", 60f, 120f, 1f, () => VotvSettings.Fov, v => VotvSettings.Fov = v, v => $"{v:0}°" );
		VotvUi.Slider( list, "Computer / Monitor FOV", 35f, 85f, 1f, () => VotvSettings.PanelFov, v => VotvSettings.PanelFov = v, v => $"{v:0}°" );

		Section( list, "CAMERA MOTION" );
		VotvUi.Slider( list, "Head Bobbing", 0f, 2f, 0.05f, () => VotvSettings.Headbob, v => VotvSettings.Headbob = v, v => $"{v * 100:0}%" );
		VotvUi.Slider( list, "Strafe Camera Tilt", 0f, 2f, 0.05f, () => VotvSettings.StrafeTilt, v => VotvSettings.StrafeTilt = v, v => $"{v * 100:0}%" );
		VotvUi.Slider( list, "Melee View Punch", 0f, 2f, 0.05f, () => VotvSettings.ViewPunch, v => VotvSettings.ViewPunch = v, v => $"{v * 100:0}%" );

		Section( list, "LIGHTING & DISPLAY" );
		VotvUi.Slider( list, "Gamma / Brightness", 0.6f, 1.8f, 0.05f, () => VotvSettings.Brightness, v => VotvSettings.Brightness = v, v => $"{v:0.00}x" );
		VotvUi.Slider( list, "Flashlight Brightness", 0.4f, 2.0f, 0.05f, () => VotvSettings.FlashlightBrightness, v =>
		{
			VotvSettings.FlashlightBrightness = v;
			system.Movement.RefreshFlashlight();
		}, v => $"{v * 100:0}%" );
	}

	static void BuildAudio( Panel list, VotvPlayerSystem system )
	{
		Section( list, "AUDIO CHANNELS" );
		VotvUi.Slider( list, "Master Volume", 0f, 1f, 0.05f, () => VotvSettings.MasterVolume, v => VotvSettings.MasterVolume = v, v => $"{v * 100:0}%" );
		VotvUi.Slider( list, "Effects (Tools, Doors, Steps)", 0f, 1f, 0.05f, () => VotvSettings.EffectsVolume, v => VotvSettings.EffectsVolume = v, v => $"{v * 100:0}%" );
		VotvUi.Slider( list, "Ambience (Forest, River, Base)", 0f, 1f, 0.05f, () => VotvSettings.AmbienceVolume, v => VotvSettings.AmbienceVolume = v, v => $"{v * 100:0}%" );
		VotvUi.Slider( list, "Weather (Rain, Wind, Thunder)", 0f, 1f, 0.05f, () => VotvSettings.WeatherVolume, v => VotvSettings.WeatherVolume = v, v => $"{v * 100:0}%" );

		var testRow = list.Add.Panel( "row" );
		testRow.Add.Label( "Sound Check", "name" );
		VotvUi.Button( testRow, "Test Beep", () => PlayUi( system, "beep", .8f ) );
	}

	static void BuildInterface( Panel list, VotvPlayerSystem system )
	{
		Section( list, "CROSSHAIR" );
		Toggle( list, "Show Crosshair Dot", () => VotvSettings.ShowCrosshair, v => VotvSettings.ShowCrosshair = v, system );
		VotvUi.Slider( list, "Crosshair Opacity", 0f, 1f, 0.05f, () => VotvSettings.CrosshairOpacity, v => VotvSettings.CrosshairOpacity = v, v => $"{v * 100:0}%" );

		Section( list, "HUD ELEMENTS" );
		Toggle( list, "Top-Right Controls Bar", () => VotvSettings.ShowHints, v => VotvSettings.ShowHints = v, system );
		Toggle( list, "Hotbar (1-9)", () => VotvSettings.ShowHotbar, v => VotvSettings.ShowHotbar = v, system );
		Toggle( list, "Survival Stats & Clock", () => VotvSettings.ShowStats, v => VotvSettings.ShowStats = v, system );
	}

	static void BuildControls( Panel list )
	{
		Section( list, "GENERAL" );
		Bind( list, "ESC", "VotV Pause & Settings Menu (Exit VotV Mode for s&box menu)" );
		Bind( list, "P", "Toggle VotV Mode / Sandbox Mode" );
		Bind( list, "TAB", "Open Inventory & Backpack" );
		Bind( list, "1 - 9", "Select Hotbar Slot" );
		Bind( list, "F7", "Co-op Admin Menu (Time, Weather, Survival Rules)" );

		Section( list, "MOVEMENT & INTERACTION" );
		Bind( list, "E / Wheel", "Interact / Cycle Action Menu" );
		Bind( list, "RMB (Hold)", "Grab / Drag Props  ·  Hold RMB + Mouse: Rotate" );
		Bind( list, "LMB", "Use / Swing Equipped Tool  ·  Throw Grabbed Prop" );
		Bind( list, "F / X / N", "Personal Flashlight / Zoom View / Night Vision (when worn)" );
		Bind( list, "SPACE (Mid-Air)", "Mantle / Climb Ledge  ·  Stand Up From Chair  ·  Jetpack" );
		Bind( list, "C", "Ragdoll / Tumble" );

		Section( list, "SIGNAL SCANNER (COORDINATES)" );
		Bind( list, "W A S D", "Move Selected Vertex or View Cursor" );
		Bind( list, "LEFT ALT", "Cycle Target: Vertex 0 → 1 → 2 → View" );
		Bind( list, "1 / 2 / 3", "Select Radar Vertex 1/2/3" );
		Bind( list, "CTRL + 1 / 2 / 3", "Bring Radar Vertex 1/2/3 to View Cursor" );
		Bind( list, "LEFT SHIFT", "Quick Scan (Directional Signal Arrows)" );
		Bind( list, "ENTER", "Ping Inside Triangle to Lock Signal" );
	}

	static void BuildHelp( Panel list, VotvPlayerSystem system )
	{
		var topics = VotvPropCatalog.Catalog?.HelpTopics;
		if ( topics == null || topics.Count == 0 )
		{
			list.Add.Label( "Help topics unavailable (list_help not loaded).", "dim" );
			return;
		}
		if ( !string.IsNullOrEmpty( _openHelpId ) && topics.FirstOrDefault( t => t.Id == _openHelpId ) is { } open )
		{
			var top = list.Add.Panel( "row" );
			VotvUi.Button( top, "◀ Back to Topics", () => { _openHelpId = null; system.RebuildModal(); } );
			top.Add.Label( open.SubCategory, "dim" );
			Section( list, open.Name );
			var body = list.Add.Label( open.Description );
			body.Style.WhiteSpace = WhiteSpace.PreWrap;
			body.Style.FlexShrink = 0;
			return;
		}
		foreach ( var group in topics.Where( t => !t.Spoiler ).GroupBy( t => string.IsNullOrWhiteSpace( t.SubCategory ) ? "General" : t.SubCategory ) )
		{
			Section( list, group.Key.ToUpperInvariant() );
			foreach ( var topic in group )
			{
				var t = topic;
				var row = list.Add.Panel( "row" );
				row.Add.Label( t.Name, "name" );
				VotvUi.Button( row, "Read", () =>
				{
					PlayUi( system, "/Game/audio/ui/buttonclick", .35f );
					_openHelpId = t.Id;
					system.RebuildModal();
				} );
			}
		}
	}

	static void Section( Panel parent, string title )
	{
		parent.Add.Label( title, "pause-sec" );
	}

	static void Toggle( Panel parent, string label, Func<bool> get, Action<bool> set, VotvPlayerSystem system )
	{
		var row = parent.Add.Panel( "row" );
		row.Add.Label( label, "name" );
		var btn = row.Add.Label( get() ? "ON" : "OFF", "btn" );
		btn.AddEventListener( "onclick", () =>
		{
			var next = !get();
			set( next );
			btn.Text = next ? "ON" : "OFF";
			PlayUi( system, "/Game/audio/ui/buttonclick", .35f );
		} );
	}

	static void Bind( Panel parent, string key, string desc )
	{
		var row = parent.Add.Panel( "row" );
		row.Add.Label( key, "pause-key" );
		row.Add.Label( desc, "name" );
	}
}
