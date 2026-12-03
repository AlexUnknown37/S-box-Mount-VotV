using System;
using Sandbox.UI;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvClock : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's digital clocks (clocks_C: clocks2_5 on the signal desk, clocks_2 upstairs, clocks3_3).
/// Replaces the static red placeholder digit slots (1..3) with dark clock glass and draws the live
/// <see cref="VotvDayNight"/> HH:MM readout on the clock's exact screen face.
/// </summary>
[Title( "VotV Digital Clock" ), Category( "Voices of the Void" ), Icon( "schedule" )]
public sealed partial class VotvClock : Component
{
	/// <summary>True for /Game/meshes/clocks/clocks (10 deg tilted face), false for /Game/meshes/clock2/clock2 (flat face).</summary>
	[Property] public bool TiltedFace { get; set; }

	static Material _glassMat;
	GameObject _panelGo;
	Sandbox.WorldPanel _surface;
	Label _hours, _colon, _minutes;
	string _shown;
	bool _masked;

	protected override void OnStart() => MaskPlaceholderDigits();

	void MaskPlaceholderDigits()
	{
		if ( _masked ) return;
		var mr = GetComponent<ModelRenderer>();
		if ( !mr.IsValid() || mr.Materials.Count < 4 ) return;
		_masked = true;
		_glassMat ??= CreateGlassMaterial();
		for ( var i = 1; i <= 3 && i < mr.Materials.Count; i++ )
			mr.Materials.SetOverride( i, _glassMat );
	}

	static Material CreateGlassMaterial()
	{
		var mat = Material.Load( "materials/default.vmat" ).CreateCopy();
		mat.Set( "g_vColorTint", new Vector4( 0.025f, 0.008f, 0.008f, 1f ) );
		return mat;
	}

	protected override void OnUpdate()
	{
		if ( !_masked ) MaskPlaceholderDigits();
		var cam = Scene.Camera;
		if ( !cam.IsValid() ) return;
		var dist = cam.WorldPosition.Distance( WorldPosition );
		if ( dist > 950f ) { DestroyPanel(); return; }
		if ( !_panelGo.IsValid() && dist < 850f ) CreatePanel();
		if ( !_surface.IsValid() ) return;
		if ( _hours == null && _surface.GetPanel() is RootPanel root ) BuildFace( root );
		if ( _hours == null ) return;

		var dn = VotvDayNight.Find( Scene );
		var clock = dn.IsValid() ? dn.Clock : "08:00";
		var blink = ((int)(RealTime.Now * 2f) & 1) == 0;
		var key = clock + (blink ? ":" : " ");
		if ( key == _shown ) return;
		_shown = key;
		var sep = clock.IndexOf( ':' );
		if ( sep >= 0 )
		{
			_hours.Text = clock[..sep];
			_minutes.Text = clock[(sep + 1)..];
			_colon.Style.Opacity = blink ? 0.95f : 0.16f;
		}
	}

	void CreatePanel()
	{
		// clock2: mat 1..3 span X -17.2..17.2 (34.4 cm), Z 4.2..11.7 (7.5 cm), Y = +9.5 cm (normal +Y -> s&box -Y).
		// clocks: mat 1..3 span X -16.2..16.2 (32.4 cm), Z 3.0..11.1 (8.1 cm), Y = 8.1..9.5 cm (normal (0, 0.98, 0.17)).
		var (y, z, pitch) = TiltedFace ? (9.05f, 7.05f, -10f) : (9.75f, 7.95f, 0f);
		_panelGo = new GameObject( GameObject, true, "Clock face" ) { NetworkMode = NetworkMode.Never };
		_panelGo.LocalPosition = new Vector3( 0f, -y, z ) * UnrealSpace.Scale;
		// WorldPanel faces local +X; Yaw -90 aims it along local -Y (out the front of the clock).
		_panelGo.LocalRotation = Rotation.FromYaw( -90f ) * Rotation.FromPitch( pitch );
		_surface = _panelGo.AddComponent<Sandbox.WorldPanel>();
		_surface.InteractionRange = 0;
		_surface.Lighting = false;
	}

	void BuildFace( RootPanel root )
	{
		var across = TiltedFace ? 32.4f : 34.4f;
		var down = TiltedFace ? 8.1f : 7.5f;
		const float designW = 344f;
		var designH = designW * (down / across);
		_surface.PanelSize = new Vector2( designW, designH ) * root.Scale;
		_panelGo.LocalScale = Vector3.One * (across * UnrealSpace.Scale / (_surface.PanelSize.x * Sandbox.UI.WorldPanel.ScreenToWorldScale));

		root.Style.BackgroundColor = new Color( 0.02f, 0.004f, 0.004f, 0.96f );
		root.Style.FlexDirection = FlexDirection.Row;
		root.Style.JustifyContent = Justify.Center;
		root.Style.AlignItems = Align.Center;
		root.Style.Overflow = OverflowMode.Hidden;

		var font = UmgPanel.FontFamily( "/Game/main/fonts/font_analogue" );
		var red = new Color( 0.95f, 0.14f, 0.08f, 0.92f );

		Label Make( string initial, float widthPx )
		{
			var l = root.AddChild( new Label() );
			l.Text = initial;
			l.Style.FontFamily = font;
			l.Style.FontSize = Length.Pixels( 56 );
			l.Style.FontColor = red;
			l.Style.TextAlign = TextAlign.Center;
			l.Style.Width = Length.Pixels( widthPx );
			l.Style.JustifyContent = Justify.Center;
			l.Style.AlignItems = Align.Center;
			return l;
		}

		_hours = Make( "08", 120 );
		_colon = Make( ":", 36 );
		_minutes = Make( "00", 120 );
		_shown = null;
	}

	void DestroyPanel()
	{
		if ( _panelGo.IsValid() ) _panelGo.Destroy();
		_panelGo = null;
		_surface = null;
		_hours = _colon = _minutes = null;
		_shown = null;
	}

	protected override void OnDisabled() => DestroyPanel();
	protected override void OnDestroy() => DestroyPanel();
}
