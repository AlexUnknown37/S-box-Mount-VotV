using System;
using System.Collections.Generic;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvKeypad : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's diegetic 3D passwordLock_C keypad: zero 2D GUI popup.
/// - 12 physical clickable 3D buttons (exact Unreal BoxComponent coordinates from passwordLock.uasset)
/// - Live 3D WorldPanel LCD strip sitting right over keypad2's mat_passwordNumbersMat display face
/// - Looking at the keypad also lets you type directly on your Numpad (or keyboard digits/letters for bunker codes)
/// </summary>
[Title( "VotV Keypad" ), Category( "Voices of the Void" ), Icon( "dialpad" )]
public sealed partial class VotvKeypad : Component
{
	[Property] public string Password { get; set; } = "1111";
	[Property] public VotvDoor Door { get; set; }

#pragma warning disable CS0618
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string Display { get; set; } = "";
#pragma warning restore CS0618

	/// <summary>Exact button local positions (Unreal cm) from passwordLock.uasset.</summary>
	static readonly (string Code, string Label, float X, float Y, float Z)[] Keys =
	{
		("1", "Key 1", -4f, 5.5f,  1.736f), ("2", "Key 2", 0f, 5.5f,  1.736f), ("3", "Key 3", 4f, 5.5f,  1.736f),
		("4", "Key 4", -4f, 5.5f, -2.264f), ("5", "Key 5", 0f, 5.5f, -2.264f), ("6", "Key 6", 4f, 5.5f, -2.264f),
		("7", "Key 7", -4f, 5.5f, -6.264f), ("8", "Key 8", 0f, 5.5f, -6.264f), ("9", "Key 9", 4f, 5.5f, -6.264f),
		("OK", "Enter", -4f, 5.5f, -10.264f),
		("0", "0", 0f, 5.5f, -10.264f),
		("CLR", "Clear / Lock", 4f, 5.5f, -10.264f),
	};

	static readonly (string InputKey, string Digit)[] NumpadMap =
	{
		("kp_0", "0"), ("kp_1", "1"), ("kp_2", "2"), ("kp_3", "3"), ("kp_4", "4"),
		("kp_5", "5"), ("kp_6", "6"), ("kp_7", "7"), ("kp_8", "8"), ("kp_9", "9"),
	};

	const string LcdCss = """
		.lcd { width: 100%; height: 100%; background-color: #031a06; justify-content: flex-end; align-items: center;
			padding-right: 18px; font-family: Consolas; font-size: 72px; font-weight: 900; color: #b82014; letter-spacing: 10px;
			border: 4px solid #010e03; }
		.lcd.deny { color: #c8281a; background-color: #1c0503; }
		.lcd.ok { color: #3aa058; background-color: #042209; }
		.lcd.lock { color: #b87818; background-color: #190e03; }
		""";

	GameObject _lcdRoot;
	ModelRenderer _keypadMesh;
	Material _ledGreenMat, _ledRedMat;
	Sandbox.WorldPanel _lcdSurface;
	Label _lcdLabel;
	string _shownDisplay;
	bool? _shownUnlocked;
	string _hostEntry = "";
	RealTimeUntil _statusReset;
	bool _showingStatus;

	int MaxLength => Math.Max( 5, Password?.Length ?? 4 );
	bool HasLetters => !string.IsNullOrEmpty( Password ) && Password.Any( c => !char.IsDigit( c ) );

	protected override void OnStart()
	{
		BuildKeys();
		BuildLeds();
	}

	void BuildLeds()
	{
		// Use keypad2's own real LED bulb sections (slot 2 = top green LED, slot 3 = bottom red LED) — no fake spheres or bright lights.
		_keypadMesh = GetComponent<ModelRenderer>() ?? Scene.GetAllComponents<ModelRenderer>()
			.Where( r => r.IsValid() && r.Model?.ResourcePath?.EndsWith( "/passlock/keypad2.vmdl", StringComparison.OrdinalIgnoreCase ) == true
				&& r.WorldPosition.Distance( WorldPosition ) < 8f )
			.MinBy( r => r.WorldPosition.Distance( WorldPosition ) );
		static Material LedMat( Color color )
		{
			var mat = Material.Load( "materials/dev/primary_white_emissive.vmat" ).CreateCopy();
			mat.SetFeature( "F_SELF_ILLUM", 1 );
			mat.Set( "g_vColorTint", new Vector4( color.r, color.g, color.b, 1 ) );
			mat.Set( "g_vSelfIllumTint", new Vector4( color.r, color.g, color.b, 1 ) );
			mat.Set( "g_flSelfIllumScale", 0.65f );
			mat.Set( "g_flSelfIllumBrightness", 0.25f );
			return mat;
		}
		_ledGreenMat = LedMat( new Color( 0.08f, 0.72f, 0.18f ) );
		_ledRedMat = LedMat( new Color( 0.82f, 0.10f, 0.06f ) );
	}

	void UpdateLeds()
	{
		var unlocked = Door is { Unlocked: true };
		if ( _shownUnlocked == unlocked ) return;
		_shownUnlocked = unlocked;
		if ( !_keypadMesh.IsValid() ) return;
		_keypadMesh.Materials.SetOverride( 2, unlocked ? _ledGreenMat : null );
		_keypadMesh.Materials.SetOverride( 3, unlocked ? null : _ledRedMat );
	}

	void BuildKeys()
	{
		// Exact BoxExtent (2, 1, 2) cm -> full size (4, 2, 4) cm in Unreal -> inches
		var keySize = new Vector3( 3.8f, 2.6f, 3.8f ) * UnrealSpace.Scale;
		foreach ( var k in Keys )
		{
			var go = new GameObject( GameObject, true, $"Keypad {k.Code}" ) { NetworkMode = NetworkMode.Never };
			go.LocalPosition = new Vector3( k.X, -k.Y, k.Z ) * UnrealSpace.Scale;
			var box = go.AddComponent<BoxCollider>();
			box.Scale = keySize;
			box.Static = true;
			var btn = go.AddComponent<VotvKeypadKey>();
			btn.Keypad = this;
			btn.Code = k.Code;
			btn.Label = k.Label;
		}
		// Exact card_GEN_VARIABLE swipe slot on the right side of keypad2: (11.5, 4.5, 1.736), BoxExtent (2, 1, 10) cm
		var cardGo = new GameObject( GameObject, true, "Keypad Card Slot" ) { NetworkMode = NetworkMode.Never };
		cardGo.LocalPosition = new Vector3( 11.5f, -4.5f, 1.736f ) * UnrealSpace.Scale;
		var cardBox = cardGo.AddComponent<BoxCollider>();
		cardBox.Scale = new Vector3( 4.4f, 3.0f, 20.0f ) * UnrealSpace.Scale;
		cardBox.Static = true;
		cardGo.AddComponent<VotvKeypadCardSlot>().Keypad = this;
	}

	void EnsureLcd( float dist )
	{
		if ( dist < 500f && !_lcdRoot.IsValid() )
		{
			// Exact section mat 1 (mat_passwordNumbersMat) bounds on keypad2:
			// Unreal x: -6.2..6.1 (center -0.05, width 12.3), y: 2.0 (+Y -> -Y in s&box), z: 8.5..12.6 (center 10.55, height 4.1)
			const float W = 12.3f;
			_lcdRoot = new GameObject( GameObject, true, "Keypad LCD" ) { NetworkMode = NetworkMode.Never };
			_lcdRoot.LocalPosition = new Vector3( -0.05f, -2.35f, 10.55f ) * UnrealSpace.Scale;
			_lcdRoot.LocalRotation = Rotation.FromYaw( -90 );
			_lcdSurface = _lcdRoot.AddComponent<Sandbox.WorldPanel>();
			_lcdSurface.InteractionRange = 0;
			_lcdSurface.PanelSize = new Vector2( 360, 120 ) * 2f;
			_lcdRoot.LocalScale = Vector3.One * (W * UnrealSpace.Scale / (_lcdSurface.PanelSize.x * Sandbox.UI.WorldPanel.ScreenToWorldScale));
		}
		else if ( dist > 620f && _lcdRoot.IsValid() )
		{
			_lcdRoot.Destroy();
			_lcdRoot = null;
			_lcdSurface = null;
			_lcdLabel = null;
			_shownDisplay = null;
		}

		if ( _lcdSurface.IsValid() && _lcdLabel == null && _lcdSurface.GetPanel() is RootPanel root )
		{
			root.StyleSheet.AddInline( LcdCss, "votv-keypad-lcd" );
			_lcdLabel = root.Add.Label( "----", "lcd" );
			_shownDisplay = null;
		}
	}

	void RefreshLcd()
	{
		if ( _lcdLabel == null ) return;
		var d = Display ?? "";
		if ( d == _shownDisplay ) return;
		_shownDisplay = d;

		var state = "";
		var text = d;
		if ( d.StartsWith( "!" ) ) { state = "deny"; text = d[1..]; }
		else if ( d.StartsWith( "+" ) ) { state = "ok"; text = d[1..]; }
		else if ( d.StartsWith( "-" ) ) { state = "lock"; text = d[1..]; }

		_lcdLabel.SetClass( "deny", state == "deny" );
		_lcdLabel.SetClass( "ok", state == "ok" );
		_lcdLabel.SetClass( "lock", state == "lock" );
		if ( string.IsNullOrEmpty( text ) )
			_lcdLabel.Text = Door is { Unlocked: true } ? "OPEN" : new string( '-', Math.Clamp( Password?.Length ?? 4, 2, 6 ) );
		else
			_lcdLabel.Text = text;
	}

	protected override void OnUpdate()
	{
		var cam = Scene.Camera;
		if ( cam.IsValid() )
		{
			var dist = cam.WorldPosition.Distance( WorldPosition );
			EnsureLcd( dist );
			RefreshLcd();
			UpdateLeds();
			if ( dist < 105f ) CheckDirectKeyboard( cam );
		}

		if ( Networking.IsHost && _showingStatus && _statusReset )
		{
			_showingStatus = false;
			Display = _hostEntry;
		}
	}

	void CheckDirectKeyboard( CameraComponent cam )
	{
		// Only intercept numpad/digits while the player is actually aiming at this keypad
		if ( Mouse.Visibility == MouseVisibility.Visible ) return;
		var toPad = WorldPosition - cam.WorldPosition;
		if ( toPad.Length > 105f || Vector3.Dot( cam.WorldRotation.Forward, toPad.Normal ) < 0.90f ) return;

		// Verify line of sight / aim near the keypad so two adjacent keypads never clash
		var trace = Scene.Trace.Ray( cam.WorldPosition, cam.WorldPosition + cam.WorldRotation.Forward * 110f )
			.WithoutTags( "player", "trigger" ).Run();
		if ( trace.Hit && trace.HitPosition.Distance( WorldPosition ) > 18f ) return;

		foreach ( var (key, digit) in NumpadMap )
		{
			if ( Input.Keyboard.Pressed( key ) ) { PressKey( digit ); return; }
		}
		if ( Input.Keyboard.Pressed( "kp_enter" ) ) { PressKey( "OK" ); return; }
		if ( Input.Keyboard.Pressed( "kp_minus" ) || Input.Keyboard.Pressed( "kp_del" ) ) { PressKey( "CLR" ); return; }
	}

	internal void PressKey( string key )
	{
		if ( !string.IsNullOrEmpty( key ) ) SendKey( key );
	}

	[Rpc.Host]
	public void SendKey( string key )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvKeypad>()?.GetMethod( nameof( SendKey ) );
		if ( method == null ) { if ( Networking.IsHost ) ReceiveKey( key ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( SendKey ), TypeName = typeof( VotvKeypad ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => ReceiveKey( key )
		};
		__rpc_Wrapper( in wrapped, key );
#else
		ReceiveKey( key );
#endif
	}

	void ReceiveKey( string key )
	{
		if ( !Networking.IsHost ) return;
		var caller = VotvRpcGuard.Caller( Scene );
		if ( caller.IsValid() && caller.WorldPosition.Distance( WorldPosition ) > 240f ) return;
		ApplyKey( key );
	}

	void ApplyKey( string key )
	{
		if ( _showingStatus )
		{
			_showingStatus = false;
			_hostEntry = "";
		}

		if ( key == "CARD" )
		{
			Door?.HostSetUnlocked( true );
			_hostEntry = "";
			ShowHostStatus( "+CARD", 1.8f );
			VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_success", WorldPosition, 0.75f );
			return;
		}

		if ( key == "CLR" )
		{
			if ( _hostEntry.Length > 0 )
			{
				_hostEntry = "";
				Display = "";
				VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_key", WorldPosition, 0.55f, 0.85f );
			}
			else
			{
				// Empty + Red key locks the door (exact VotV behavior)
				Door?.HostSetUnlocked( false );
				ShowHostStatus( "-LOCK", 1.2f );
				VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_key", WorldPosition, 0.6f, 0.7f );
			}
			return;
		}

		if ( key == "OK" )
		{
			SubmitHost();
			return;
		}

		if ( _hostEntry.Length >= MaxLength ) return;
		_hostEntry += key;
		Display = _hostEntry.ToUpperInvariant();
		VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_key", WorldPosition, 0.55f );

		if ( _hostEntry.Length >= MaxLength ) SubmitHost();
	}

	void SubmitHost()
	{
		var expected = Password ?? "1111";
		var ok = string.Equals( _hostEntry, expected, StringComparison.OrdinalIgnoreCase );
		_hostEntry = "";
		if ( ok )
		{
			Door?.HostSetUnlocked( true );
			ShowHostStatus( "+OPEN", 1.6f );
			VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_success", WorldPosition, 0.7f );
		}
		else
		{
			ShowHostStatus( "!ERR", 1.3f );
			VotvAudio.PlayNetworked( "deny", WorldPosition, 0.7f );
		}
	}

	void ShowHostStatus( string status, float seconds )
	{
		Display = status;
		_showingStatus = true;
		_statusReset = seconds;
	}

	protected override void OnDestroy()
	{
		if ( _keypadMesh.IsValid() )
		{
			_keypadMesh.Materials.SetOverride( 2, null );
			_keypadMesh.Materials.SetOverride( 3, null );
		}
		if ( _lcdRoot.IsValid() ) _lcdRoot.Destroy();
	}
}

/// <summary>One physical 3D button on a <see cref="VotvKeypad"/>.</summary>
[Title( "VotV Keypad Key" ), Category( "Voices of the Void" ), Icon( "dialpad" )]
public sealed class VotvKeypadKey : Component, Component.IPressable
{
	public VotvKeypad Keypad { get; set; }
	public string Code { get; set; }
	public string Label { get; set; }

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e )
	{
		var cur = Keypad?.Display ?? "";
		var sub = Keypad?.Door is { Unlocked: true } ? "Unlocked · Numpad also works"
			: string.IsNullOrEmpty( cur ) ? $"Code ({Keypad?.Password?.Length ?? 4} chars) · Numpad works"
			: $"Entered: {cur.TrimStart( '!', '+', '-' )}";
		return new( Label ?? Code, "dialpad", sub );
	}

	public bool Press( Component.IPressable.Event e )
	{
		if ( !Keypad.IsValid() || e.Source is not PlayerController p || p.IsProxy ) return false;
		if ( VotvShared.HeldItemKind?.Invoke() == VotvItemKind.Keycard )
		{
			Keypad.PressKey( "CARD" );
			VotvShared.ShowToast( "Keycard accepted — door unlocked!" );
			return true;
		}
		Keypad.PressKey( Code );
		return true;
	}
}

/// <summary>The vertical keycard swipe slot on the right side of <see cref="VotvKeypad"/> (card_GEN_VARIABLE).</summary>
[Title( "VotV Keypad Card Slot" ), Category( "Voices of the Void" ), Icon( "credit_card" )]
public sealed class VotvKeypadCardSlot : Component, Component.IPressable
{
	public VotvKeypad Keypad { get; set; }

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		VotvShared.HeldItemKind?.Invoke() == VotvItemKind.Keycard
			? new( "Swipe Keycard", "credit_card", "Unlock door with keycard" )
			: new( "Keycard Reader", "credit_card", "Hold a keycard to swipe" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( !Keypad.IsValid() || e.Source is not PlayerController p || p.IsProxy ) return false;
		if ( VotvShared.HeldItemKind?.Invoke() == VotvItemKind.Keycard )
		{
			Keypad.PressKey( "CARD" );
			VotvShared.ShowToast( "Keycard accepted — door unlocked!" );
			return true;
		}
		VotvShared.Play( "deny", WorldPosition, 0.6f );
		VotvShared.ShowToast( "Hold a keycard to swipe here" );
		return true;
	}
}
