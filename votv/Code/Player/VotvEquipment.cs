using System;
using System.Collections.Generic;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

/// <summary>
/// VotV's wearable equipment system driven by <c>list_equipment</c> (34 wearables):
/// Night Vision Glasses (N toggle), Hazmat Suit, Fire Suit, Fall Boots, Scuba Mask,
/// Body/Limb Armor, Bike Helmet, Jetpack, Backpack/Fanny Pack, Geiger/EMF/Compass/Watches.
/// </summary>
sealed class VotvEquipment( VotvPlayerSystem system )
{
	public readonly List<VotvItem> Worn = new();
	public bool NvgActive { get; private set; }
	float jetFuel = 1f;

	GameObject nvgLightGo, hudGo;
	PointLight nvgLight;
	Panel nvgOverlay;
	Label hudReadout;

	PlayerController Player => system.Player;
	Scene Scene => system.Scene;

	public static bool IsWearable( VotvItem item ) =>
		item != null && IsWearable( item.PropId, item.ActorClass, item.DisplayName );

	public static bool IsWearable( string propId, string actorClass, string displayName = null )
	{
		var cat = VotvPropCatalog.Catalog;
		if ( !string.IsNullOrEmpty( propId ) && cat?.Equipments.ContainsKey( propId ) == true ) return true;
		var key = $"{propId} {actorClass} {displayName}".ToLowerInvariant();
		return key.Contains( "equipment_" ) || key.Contains( "nightglasses" ) || key.Contains( "hazmat" )
			|| key.Contains( "fallboots" ) || key.Contains( "scuba" ) || key.Contains( "jetpack" )
			|| key.Contains( "fannypack" ) || key.Contains( "bikehelmet" ) || key.Contains( "firesuit" )
			|| key.Contains( "bodyprotection" ) || key.Contains( "limbprotection" ) || key.Contains( "woolboots" )
			|| key.Contains( "tinhat" ) || key.Contains( "weldmask" );
	}

	bool Wearing( params string[] tokens )
	{
		foreach ( var w in Worn )
		{
			var s = $"{w.PropId} {w.ActorClass} {w.DisplayName}".ToLowerInvariant();
			foreach ( var t in tokens ) if ( s.Contains( t ) ) return true;
		}
		return false;
	}

	public bool HasNightVision => Wearing( "nightglasses", "nvg" );
	public bool HasHazmat => Wearing( "hazmat" );
	public bool HasFireSuit => Wearing( "firesuit" );
	public bool HasFallBoots => Wearing( "fallboots" );
	public bool HasScuba => Wearing( "scuba" );
	public bool HasJetpack => Wearing( "jetpack" );
	public bool HasGeiger => Wearing( "geiger", "raddetec" );
	public bool HasEmf => Wearing( "emf" );
	public bool HasCompass => Wearing( "compass" );
	public bool HasWatches => Wearing( "watch" );

	public float DamageMultiplier
	{
		get
		{
			var mult = 1f;
			if ( Wearing( "bodyprotection" ) ) mult *= .65f;
			if ( Wearing( "limbprotection" ) ) mult *= .80f;
			if ( Wearing( "bikehelmet", "weldmask" ) ) mult *= .82f;
			if ( HasHazmat || HasFireSuit ) mult *= .85f;
			return mult;
		}
	}

	public float ExtraCarryBonus =>
		(Wearing( "backpack" ) ? 60f : 0f) + (Wearing( "fannypack" ) ? 30f : 0f);

	public bool Equip( VotvItem item )
	{
		if ( !IsWearable( item ) ) return false;
		// Replace any existing item with the same PropId or matching singular equipment slot.
		var id = item.PropId ?? item.DisplayName;
		var existing = Worn.FirstOrDefault( w => string.Equals( w.PropId ?? w.DisplayName, id, StringComparison.OrdinalIgnoreCase ) );
		if ( existing != null ) Unequip( existing );
		if ( system.Inventory.Has( item ) ) system.Inventory.Remove( item );
		Worn.Add( item );
		VotvAudio.Play( "/Game/audio/effects/physics/impact/impact_cloth_0001", Player.IsValid() ? Player.EyePosition : Vector3.Zero, .6f );
		system.Toast( $"Equipped {item.DisplayName}" );
		return true;
	}

	public void Unequip( VotvItem item )
	{
		if ( !Worn.Remove( item ) ) return;
		if ( !HasNightVision ) NvgActive = false;
		system.Inventory.Items.Add( item );
		system.Toast( $"Unequipped {item.DisplayName}" );
	}

	public void Clear()
	{
		NvgActive = false;
		DestroyVisuals();
	}

	public void Update( bool free )
	{
		if ( !system.IsVotvMode || !Player.IsValid() )
		{
			NvgActive = false;
			DestroyVisuals();
			return;
		}

		if ( free && HasNightVision && Input.Keyboard.Pressed( "n" ) )
		{
			NvgActive = !NvgActive;
			VotvAudio.Play( NvgActive ? "/Game/audio/effects/turnon" : "/Game/audio/effects/turnoff", Player.EyePosition, .55f );
			system.Toast( NvgActive ? "Night Vision: ON (N)" : "Night Vision: OFF" );
		}
		if ( !HasNightVision ) NvgActive = false;

		// Jetpack thrust when holding Jump in mid-air
		if ( HasJetpack && Player.Body.IsValid() )
		{
			if ( Player.IsOnGround ) jetFuel = MathF.Min( 1f, jetFuel + Time.Delta * .45f );
			else if ( free && Input.Down( "jump" ) && jetFuel > 0f )
			{
				jetFuel = MathF.Max( 0f, jetFuel - Time.Delta * .35f );
				var vel = Player.Body.Velocity;
				vel.z = MathF.Min( vel.z + 950f * Time.Delta, 320f );
				Player.Body.Velocity = vel;
			}
		}

		UpdateVisuals();
	}

	void UpdateVisuals()
	{
		// Night vision soft local illumination cone
		if ( NvgActive && !system.Dream.Active )
		{
			if ( !nvgLightGo.IsValid() )
			{
				nvgLightGo = new GameObject( true, "VotV NVG light" ) { NetworkMode = NetworkMode.Never };
				nvgLight = nvgLightGo.AddComponent<PointLight>();
				nvgLight.LightColor = new Color( .28f, .95f, .38f ) * 1.45f;
				nvgLight.Radius = 1100f;
				nvgLight.Attenuation = .75f;
				nvgLight.Shadows = false;
			}
			nvgLightGo.WorldPosition = Player.EyePosition + Player.EyeTransform.Forward * 24f;
		}
		else if ( nvgLightGo.IsValid() ) { nvgLightGo.Destroy(); nvgLightGo = null; nvgLight = null; }

		var needHud = NvgActive || HasCompass || HasWatches || HasGeiger || HasEmf || HasJetpack;
		if ( !needHud )
		{
			if ( hudGo.IsValid() ) { hudGo.Destroy(); hudGo = null; nvgOverlay = null; hudReadout = null; }
			return;
		}

		if ( !hudGo.IsValid() )
		{
			hudGo = new GameObject( true, "VotV Equipment HUD" ) { NetworkMode = NetworkMode.Never };
			var sp = hudGo.AddComponent<ScreenPanel>();
			sp.ZIndex = 44;
			var root = sp.GetPanel();
			nvgOverlay = root.Add.Panel();
			nvgOverlay.Style.Position = PositionMode.Absolute;
			(nvgOverlay.Style.Left, nvgOverlay.Style.Top, nvgOverlay.Style.Width, nvgOverlay.Style.Height) = (0, 0, Length.Percent( 100 ), Length.Percent( 100 ));
			nvgOverlay.Style.PointerEvents = PointerEvents.None;
			nvgOverlay.Style.BackgroundColor = new Color( .04f, .32f, .08f, .24f );
			nvgOverlay.Style.BoxShadow = new ShadowList { new Shadow { OffsetX = 0, OffsetY = 0, Blur = 140, Spread = 18, Color = new Color( 0f, .08f, .02f, .7f ), Inset = true } };

			hudReadout = root.Add.Label( "" );
			hudReadout.Style.Position = PositionMode.Absolute;
			hudReadout.Style.Left = Length.Pixels( 20 );
			hudReadout.Style.Top = Length.Pixels( 16 );
			hudReadout.Style.FontFamily = "Consolas";
			hudReadout.Style.FontSize = Length.Pixels( 14 );
			hudReadout.Style.FontColor = new Color( .85f, 1f, .88f );
			hudReadout.Style.BackgroundColor = new Color( 0f, 0f, 0f, .55f );
			hudReadout.Style.PaddingLeft = Length.Pixels( 10 );
			hudReadout.Style.PaddingRight = Length.Pixels( 10 );
			hudReadout.Style.PaddingTop = Length.Pixels( 4 );
			hudReadout.Style.PaddingBottom = Length.Pixels( 4 );
			hudReadout.Style.PointerEvents = PointerEvents.None;
		}

		nvgOverlay.Style.Display = NvgActive ? DisplayMode.Flex : DisplayMode.None;
		var parts = new List<string>();
		if ( HasCompass )
		{
			var yaw = ((Player.EyeAngles.yaw % 360f) + 360f) % 360f;
			var dirs = new[] { "N", "NW", "W", "SW", "S", "SE", "E", "NE" };
			var dir = dirs[(int)MathF.Round( yaw / 45f ) % 8];
			parts.Add( $"COMPASS {dir} ({yaw:0}°)" );
		}
		if ( HasWatches && VotvDayNight.Find( Scene ) is { } clk )
			parts.Add( $"WATCH {clk.Clock}" );
		if ( HasGeiger )
		{
			var rad = 0f;
			foreach ( var s in Scene.GetAllComponents<VotvRadiationSource>() )
				if ( s.IsValid() ) rad += s.DoseAt( Player.WorldPosition );
			parts.Add( $"GEIGER {rad * 100f:0.0} uSv" );
		}
		if ( HasEmf )
		{
			var dir = VotvEventDirector.Find( Scene );
			var emf = dir.IsValid() && dir.ActiveEvent.Length > 0 ? 4 : 1;
			parts.Add( $"EMF LVL {emf}" );
		}
		if ( HasJetpack ) parts.Add( $"JETPACK {jetFuel * 100f:0}%" );
		if ( NvgActive ) parts.Add( "NVG ON [N]" );
		hudReadout.Style.Display = parts.Count > 0 ? DisplayMode.Flex : DisplayMode.None;
		if ( parts.Count > 0 ) VotvUi.Set( hudReadout, string.Join( "   ·   ", parts ) );
	}

	void DestroyVisuals()
	{
		if ( nvgLightGo.IsValid() ) { nvgLightGo.Destroy(); nvgLightGo = null; nvgLight = null; }
		if ( hudGo.IsValid() ) { hudGo.Destroy(); hudGo = null; nvgOverlay = null; hudReadout = null; }
	}
}
