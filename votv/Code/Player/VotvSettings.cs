using System;

namespace Votv;

/// <summary>
/// Local player preferences for VotV mode (persisted across sessions via s&box <see cref="Cookie"/>).
/// Mirrors VotV's real <c>ui_settings</c> controls that apply to this mount: FOV, panel FOV, headbob,
/// strafe tilt, view punch, exposure/brightness, audio channel volumes, HUD visibility, and flashlight gain.
/// </summary>
static class VotvSettings
{
	const string Prefix = "votv.settings.";
	static bool _loaded;

	// Camera & view
	static float _fov = 110f;
	static float _panelFov = 50f;
	static float _headbob = 1f;
	static float _strafeTilt = 1f;
	static float _viewPunch = 1f;
	static float _brightness = 1f;
	static float _flashlight = 1f;

	// Audio
	static float _masterVol = 1f;
	static float _effectsVol = 1f;
	static float _ambienceVol = 1f;
	static float _weatherVol = 1f;

	// Interface
	static float _crosshairOpacity = 0.8f;
	static bool _showCrosshair = true;
	static bool _showHints = true;
	static bool _showHotbar = true;
	static bool _showStats = true;

	static T Read<T>( string key, T fallback )
	{
		try { return Game.Cookies != null ? Game.Cookies.Get( Prefix + key, fallback ) : fallback; }
		catch { return fallback; }
	}

	static void Save<T>( string key, T value )
	{
		try { Game.Cookies?.Set( Prefix + key, value ); }
		catch { }
	}

	static void EnsureLoaded()
	{
		if ( _loaded ) return;
		_loaded = true;
		_fov = Math.Clamp( Read( "fov", 110f ), 60f, 120f );
		_panelFov = Math.Clamp( Read( "panelfov", 50f ), 35f, 85f );
		_headbob = Math.Clamp( Read( "headbob", 1f ), 0f, 2f );
		_strafeTilt = Math.Clamp( Read( "tilt", 1f ), 0f, 2f );
		_viewPunch = Math.Clamp( Read( "punch", 1f ), 0f, 2f );
		_brightness = Math.Clamp( Read( "brightness", 1f ), 0.6f, 1.8f );
		_flashlight = Math.Clamp( Read( "flashlight", 1f ), 0.4f, 2f );
		_masterVol = Math.Clamp( Read( "vol.master", 1f ), 0f, 1f );
		_effectsVol = Math.Clamp( Read( "vol.effects", 1f ), 0f, 1f );
		_ambienceVol = Math.Clamp( Read( "vol.ambience", 1f ), 0f, 1f );
		_weatherVol = Math.Clamp( Read( "vol.weather", 1f ), 0f, 1f );
		_crosshairOpacity = Math.Clamp( Read( "crosshair.opacity", 0.8f ), 0f, 1f );
		_showCrosshair = Read( "crosshair.show", true );
		_showHints = Read( "hud.hints", true );
		_showHotbar = Read( "hud.hotbar", true );
		_showStats = Read( "hud.stats", true );
	}

	static float Set( ref float field, string key, float value, float min, float max )
	{
		EnsureLoaded();
		var clamped = Math.Clamp( value, min, max );
		if ( MathF.Abs( field - clamped ) < 1e-4f ) return field;
		field = clamped;
		Save( key, clamped );
		return field;
	}

	static bool Set( ref bool field, string key, bool value )
	{
		EnsureLoaded();
		if ( field == value ) return field;
		field = value;
		Save( key, value );
		return field;
	}

	public static float Fov { get { EnsureLoaded(); return _fov; } set => Set( ref _fov, "fov", value, 60f, 120f ); }
	public static float PanelFov { get { EnsureLoaded(); return _panelFov; } set => Set( ref _panelFov, "panelfov", value, 35f, 85f ); }
	public static float Headbob { get { EnsureLoaded(); return _headbob; } set => Set( ref _headbob, "headbob", value, 0f, 2f ); }
	public static float StrafeTilt { get { EnsureLoaded(); return _strafeTilt; } set => Set( ref _strafeTilt, "tilt", value, 0f, 2f ); }
	public static float ViewPunch { get { EnsureLoaded(); return _viewPunch; } set => Set( ref _viewPunch, "punch", value, 0f, 2f ); }
	public static float Brightness { get { EnsureLoaded(); return _brightness; } set => Set( ref _brightness, "brightness", value, 0.6f, 1.8f ); }
	public static float FlashlightBrightness { get { EnsureLoaded(); return _flashlight; } set => Set( ref _flashlight, "flashlight", value, 0.4f, 2f ); }

	public static float MasterVolume { get { EnsureLoaded(); return _masterVol; } set => Set( ref _masterVol, "vol.master", value, 0f, 1f ); }
	public static float EffectsVolume { get { EnsureLoaded(); return _effectsVol; } set => Set( ref _effectsVol, "vol.effects", value, 0f, 1f ); }
	public static float AmbienceVolume { get { EnsureLoaded(); return _ambienceVol; } set => Set( ref _ambienceVol, "vol.ambience", value, 0f, 1f ); }
	public static float WeatherVolume { get { EnsureLoaded(); return _weatherVol; } set => Set( ref _weatherVol, "vol.weather", value, 0f, 1f ); }

	public static float EffectiveEffects => MasterVolume * EffectsVolume;
	public static float EffectiveAmbience => MasterVolume * AmbienceVolume;
	public static float EffectiveWeather => MasterVolume * WeatherVolume;

	public static float CrosshairOpacity { get { EnsureLoaded(); return _crosshairOpacity; } set => Set( ref _crosshairOpacity, "crosshair.opacity", value, 0f, 1f ); }
	public static bool ShowCrosshair { get { EnsureLoaded(); return _showCrosshair; } set => Set( ref _showCrosshair, "crosshair.show", value ); }
	public static bool ShowHints { get { EnsureLoaded(); return _showHints; } set => Set( ref _showHints, "hud.hints", value ); }
	public static bool ShowHotbar { get { EnsureLoaded(); return _showHotbar; } set => Set( ref _showHotbar, "hud.hotbar", value ); }
	public static bool ShowStats { get { EnsureLoaded(); return _showStats; } set => Set( ref _showStats, "hud.stats", value ); }

	public static void ResetDefaults()
	{
		Fov = 110f;
		PanelFov = 50f;
		Headbob = 1f;
		StrafeTilt = 1f;
		ViewPunch = 1f;
		Brightness = 1f;
		FlashlightBrightness = 1f;
		MasterVolume = 1f;
		EffectsVolume = 1f;
		AmbienceVolume = 1f;
		WeatherVolume = 1f;
		CrosshairOpacity = 0.8f;
		ShowCrosshair = true;
		ShowHints = true;
		ShowHotbar = true;
		ShowStats = true;
	}
}
