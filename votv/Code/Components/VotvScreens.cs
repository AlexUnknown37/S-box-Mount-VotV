using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.UI;
using Votv.Signals;
using Votv.Unreal;

namespace Votv;

/// <summary>
/// One monitor face's bindings, refreshed from the latest host snapshot. The panel tree is built once (rebuilding it on
/// every snapshot would drop clicks); lists rebuild only when their content changes.
/// </summary>
sealed class ScreenView( VotvComputer computer, bool interactive )
{
	readonly List<Action> updates = new(), frames = new(), smooths = new();
	RealTimeSince lastFrame;
	bool visible = true;
	public VotvComputer Computer => computer;
	public bool Interactive => interactive;
	public DeskState S => computer.Receiver?.Desk ?? VotvReceiver.EmptyDesk;
	public DeskLists L => computer.Receiver?.Lists ?? VotvReceiver.EmptyLists;
	object seenLists;
	int listsVersion;
	/// <summary>Bumps whenever the host's lists are re-parsed: a cheap rebuild key instead of the whole ListsText JSON.</summary>
	public int ListsVersion
	{
		get
		{
			var lists = L;
			if ( !ReferenceEquals( lists, seenLists ) ) (seenLists, listsVersion) = (lists, listsVersion + 1);
			return listsVersion;
		}
	}
	public void Send( string command ) => computer.SendCommand( command );
	public void SetVisible( bool show )
	{
		if ( visible == show ) return;
		visible = show;
		if ( show ) Refresh();
	}
	public void Refresh()
	{
		if ( !visible ) return;
		foreach ( var update in updates ) update();
	}
	public void Bind( Action update ) => updates.Add( update );
	/// <summary>Animation (radar sweep, visualiser, fades) at ~20 Hz, VotV's panelFps-style throttle, independent of snapshots.</summary>
	public void Animate( Action frame ) => frames.Add( frame );
	/// <summary>Per-render-frame smooth interpolation (e.g. Coordinates scanner pan & vertices at full display FPS).</summary>
	public void Smooth( Action frame ) => smooths.Add( frame );
	public void Frame()
	{
		if ( !visible || frames.Count == 0 || lastFrame < .05f ) return;
		lastFrame = 0;
		foreach ( var frame in frames ) frame();
	}
	public void RenderFrame()
	{
		if ( !visible ) return;
		for ( var i = 0; i < smooths.Count; i++ ) smooths[i]();
	}

	/// <summary>Binds a UMG text widget; skipped when the widget isn't on this face (culled atlas piece).</summary>
	public void Text( UmgPanel ui, string name, Func<string> text )
	{
		if ( ui.Find( name ) != null ) Bind( () => ui.SetText( name, text() ) );
	}

	/// <summary>Runs <paramref name="build"/> whenever <paramref name="key"/> changes (lists, logs).</summary>
	public void Dynamic( Func<string> key, Action build )
	{
		string built = null;
		Bind( () =>
		{
			var k = key();
			if ( k == built ) return;
			built = k;
			build();
		} );
	}
}

/// <summary>
/// Station monitors as VotV draws them: the real WidgetBlueprints (ui_consolesAtlas, ui_console, ui_radar, ui_laptop)
/// translated by <see cref="UmgPanel"/>, cropped to each physical CRT face exactly as the desk meshes' UI-slot UVs sample
/// the 2000×2000 atlas, and bound to the host's <see cref="DeskState"/>.
/// </summary>
static class VotvScreens
{
	/// <summary>
	/// One screen face: mesh-local UE cm (centre X, front Y, centre Z; W along X, H along Z), the document it shows, the
	/// crop (AX, AY, AW, AH) of that document's design canvas, and Rot: how the crop lies on the glass, clockwise degrees
	/// as seen (from the UV tangents: 90 = the crop's top edge points along mesh +X).
	/// </summary>
	public readonly record struct Face( string Page, string Doc, float X, float Y, float Z, float W, float H, int Rot, float AX, float AY, float AW, float AH )
	{
		/// <summary>World extent (cm) along the crop's own horizontal and vertical.</summary>
		public float Across => Rot == 0 ? W : H;
		public float Down => Rot == 0 ? H : W;
	}

	const string Atlas = "/Game/test/ui_consolesAtlas", ConsoleUi = "/Game/umg/ui_console", RadarUi = "/Game/umg/windows/ui_radar",
		LaptopUi = "/Game/umg/interfaces/ui_laptop", SignalSlot = "/Game/umg/components/uicomp_signalSlot", EmailSlot = "/Game/umg/components/uicomp_emailSlot",
		ShopSlot = "/Game/umg/components/uicomp_shopSlot", ShopCartSlot = "/Game/umg/components/uicomp_shopCartSlot",
		SignalMenuSlot = "/Game/umg/components/uicomp_signalMenuSlot", CamSlot = "/Game/umg/components/uicomp_camSlot",
		GreenFlare = "/Game/textures/unsorted/greenflare", RedFlare = "/Game/textures/unsorted/redflare", Blip = "/Game/textures/ui/circle_8";

	static (float W, float H) CanvasOf( string doc ) => doc switch { ConsoleUi => (1000, 612.5f), RadarUi => (500, 500), LaptopUi => (1920, 1080), _ => (2000, 2000) };

	// ADS_1_coords' 5×3 digit tubes (txt1_azim_x, txt1_alti_y, txt1_cooldown), one glyph each.
	static readonly float[] TubeX = { -52.34f, -45.21f, -38.08f, -30.95f, -22.11f }, TubeZ = { -30.94f, -39f, -47.06f },
		TubeU = { 6.2f, 46.8f, 87.4f, 128f, 168.8f }, TubeV = { 1518.6f, 1602.6f, 1687.6f };

	/// <summary>
	/// Every mat_tvScreen (material slot 1) island of the ADS_1_* desk meshes, measured from the pak (StaticMeshReader:
	/// per-island bounds, UV0 rect × 2000 and UV tangents), plus the SAT console, radar and laptop.
	/// </summary>
	static readonly Dictionary<string, Face[]> faces = new()
	{
		["Download"] = new Face[]
		{
			new( "object", Atlas, 50.89f, 8.57f, 25.88f, 56.63f, 38.48f, 0, 500.4f, 18.2f, 498.6f, 338.4f ),
			new( "stats", Atlas, 50.89f, 8.57f, -26.34f, 56.63f, 38.48f, 0, 0.8f, 18.2f, 498.2f, 338.4f ),
			new( "po-speed", Atlas, -18.34f, 6.30f, 11.80f, 28.43f, 11.08f, 0, 1500, 1000, 250, 61.6f ),
			new( "po-offset", Atlas, -18.34f, 6.30f, 38.58f, 28.43f, 11.08f, 0, 1500, 1061.6f, 250, 63.4f ),
			new( "fr-speed", Atlas, -18.34f, 5.24f, -39.63f, 28.43f, 11.08f, 0, 1500, 1125, 250, 61.6f ),
			new( "fr-offset", Atlas, -18.34f, 5.24f, -12.85f, 28.43f, 11.08f, 0, 1500, 1186.6f, 250, 63.4f ),
			new( "po-bar", Atlas, 8.05f, 6.54f, 24.98f, 9.66f, 41.94f, 90, 1750, 1049.8f, 248, 49.8f ),
			new( "fr-bar", Atlas, 8.05f, 5.48f, -26.44f, 9.66f, 41.94f, 90, 1750, 1000, 248, 49.8f ),
			// ADS_1_download mat_polarity (slot 3) & mat_frequency (slot 4) circular green phosphor oscilloscopes.
			new( "scope-pol", null, -63.45f, 13.3f, 24.95f, 33.3f, 33.3f, 0, 0, 0, 256, 256 ),
			new( "scope-freq", null, -63.45f, 13.3f, -24.35f, 33.3f, 33.3f, 0, 0, 0, 256, 256 ),
		},
		["Playback"] = new Face[]
		{
			new( "list0", Atlas, -45.5f, 8.5f, 41.5f, 89, 13, 0, 1000, 0, 875, 125 ),
			new( "list1", Atlas, -45.5f, 8.5f, 27, 89, 13, 0, 1000, 125, 875, 125 ),
			new( "list2", Atlas, -45.5f, 8.5f, 12.5f, 89, 13, 0, 1000, 250, 875, 125 ),
			new( "image", Atlas, 49.5f, 5.4f, 21.82f, 78, 51.36f, 0, 1500, 375, 499, 328.6f ),
			new( "text", Atlas, 49.5f, 5.4f, -27.68f, 78, 39.64f, 0, 1500, 745.6f, 499, 254 ),
			new( "visual", Atlas, -45.5f, 10.32f, -27, 89, 42, 0, 1000, 1756.8f, 499, 235.4f ),
		},
		["Coordinates"] = new Face[]
		{
			new( "main", Atlas, -34.58f, 4.89f, 17.27f, 108.24f, 61.11f, 0, 250, 1381.8f, 749.6f, 422.8f ),
			new( "log", Atlas, 67.48f, 5.35f, 23.75f, 41.41f, 51.39f, 90, 17.6f, 1000, 464.6f, 374 ),
			new( "dishes", Atlas, 39.42f, 5.46f, -39, 105.5f, 22, 0, 50.6f, 1812.4f, 898.6f, 186.6f ),
		}.Concat( Enumerable.Range( 0, 15 ).Select( i => new Face( $"tube{i / 5}{i % 5}", Atlas, TubeX[i % 5], 7.55f, TubeZ[i / 5], 5.27f, 6.2f, 0,
			TubeU[i % 5], TubeV[i / 5], 34.4f, 46.8f ) ) ).ToArray(),
		["Processing"] = new Face[]
		{
			new( "console", Atlas, 48.05f, 9.03f, 0, 83, 93, 0, 1500, 1407.2f, 499, 559.6f ),
			new( "stats", Atlas, -46.95f, 7.63f, 20, 83, 53, 90, 1009.8f, 1000, 479.4f, 749 ),
		},
		["Terminal"] = new Face[] { new( "main", ConsoleUi, 0, 8.54f, 0.04f, 158.28f, 94.7f, 0, 0.4f, 0.5f, 999.2f, 612 ) },
		["Radar"] = new Face[]
		{
			new( "main", RadarUi, -42, 12.28f, 0, 89.84f, 89.84f, 0, 0, 0, 500, 500 ),
			new( "log1", Atlas, 18.61f, 6.57f, 10.34f, 12.69f, 73, -90, 501, 1001, 500, 84 ),
			new( "log2", Atlas, 33.68f, 6.57f, 10.34f, 12.70f, 73, -90, 501, 1085, 500, 83 ),
			new( "log3", Atlas, 48.76f, 6.57f, 10.34f, 12.70f, 73, -90, 501, 1168, 500, 84 ),
			new( "log4", Atlas, 63.84f, 6.57f, 10.34f, 12.69f, 73, -90, 501, 1252, 500, 82 ),
		},
		// laptop_3's screen (laptop.screen 59.5 × 33.5 cm): ui_laptop at its true 1920×1080.
		["PC"] = new Face[] { new( "main", LaptopUi, 0, 25.0f, 34.35f, 59.4f, 33.3f, 0, 0, 0, 1920, 1080 ) },
	};

	public static Face[] Faces( string station ) => faces.GetValueOrDefault( station ?? "" ) ?? Array.Empty<Face>();

	public static bool Powered( string station, DeskState s ) => s.Power is not { Length: 5 } p || station switch
	{
		"Processing" or "Terminal" or "PC" => p[0], "Download" => p[1], "Coordinates" or "Radar" => p[2], "Playback" => p[3], _ => true
	};

	static readonly Dictionary<string, Texture> textures = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>A cooked VotV texture by object path, loaded through the mount (mount://votv/....vtex); null if unavailable.</summary>
	public static Texture Tex( string path )
	{
		if ( textures.TryGetValue( path, out var cached ) ) return cached;
		if ( Sandbox.Mounting.Directory.Get( "votv" ) is not VotvMount mount || mount.MountUrl( path, ".vtex" ) is not { } url ) return null;
		var texture = Texture.Load( url );
		if ( texture is not { IsValid: true, IsError: false } ) return null;
		return textures[path] = texture;
	}

	/// <summary>The triangle's incircle centre, else the vertex centroid (sky map units).</summary>
	public static Vector2 Centre( DeskState s )
	{
		var c = s.Center is { Length: 3 } cc && cc[2] > 0 ? cc : Centroid( s.Vertices );
		return new Vector2( c[0], c[1] );
	}

	static float[] Centroid( float[] p ) => p is { Length: 6 } ? new[] { (p[0] + p[2] + p[4]) / 3, (p[1] + p[3] + p[5]) / 3 } : new[] { 5920f, 2960f };

	/// <summary>The sky return nearest the current centre (VotV's quick scan target), or null.</summary>
	public static Vector2? Nearest( DeskState s )
	{
		var r = s.Returns;
		if ( r is not { Length: >= 3 } ) return null;
		var c = Centre( s );
		var best = Enumerable.Range( 0, r.Length / 3 ).MinBy( i => new Vector2( r[i * 3], r[i * 3 + 1] ).Distance( c ) );
		return new Vector2( r[best * 3], r[best * 3 + 1] );
	}

	public static char Letter( int dish ) => char.ToUpperInvariant( SignalReceiver.DishKeys[dish]["dish_".Length] );

	// ---------------------------------------------------------------- role colours (analogDScreenTest setColors, cooked defaults, linear)

	static readonly UmgColor Base = new( 1, .25f, 0, 1 ), Mid = new( 1, 1, 0, 1 ), High = new( 1, 0, 0, 1 ), Low = new( 1, .498f, 0, 1 ), Green = new( 0, 1, 0, 1 );

	static UmgColor? Role( string name ) => name switch
	{
		"text_SDownloaded" or "text_comp_data" or "text_comp_progress" or "txt_signalpage" => High,
		"text_playSignalText" or "text_polarityData" or "text_FrequencyData" => Low,
		"text_object" or "text_sQuality" or "text_SFrequency" or "text_DEffic" or "text_consum" or "text_SDir" or "text_comp_size"
			or "text_comp_process" or "text_comp_eff" or "text_comp_cons" or "text_comp_maxlvl" or "tex_consoleName" => Mid,
		"text_compConsole" or "img_border_cons_1" or "img_border_cons_2" => Green,
		_ when name.StartsWith( "text_base_" ) || name.StartsWith( "txt_filter" ) || name.StartsWith( "txt1_" ) || name.StartsWith( "txt_sigsBorder_" )
			|| name.StartsWith( "img_border" ) || name.StartsWith( "img_sigsBorder_" ) || name.StartsWith( "img_radarBase_" )
			|| name is "txt_title" or "im_coordBorder" or "Image_1" or "Image_2" or "Image_3" or "Image_4" or "Image_5" or "Image_6" => Base,
		_ => null
	};

	static void Recolor( UmgPanel ui )
	{
		foreach ( var name in ui.ByName.Keys.Where( k => !k.Contains( '/' ) ).ToList() )
		{
			if ( Role( name ) is not { } role || ui.FindWidget( name ) is not { } w ) continue;
			// Text, drawn borders and plain fills; other material brushes have no CSS fill to tint.
			var resource = w.Brush?.ResourceShortName;
			if ( w.ClassName is "TextBlock" or "RichTextBlock" || resource is null || resource.Contains( "border", StringComparison.OrdinalIgnoreCase ) )
				ui.SetColor( name, UmgPanel.ToColor( role.WithAlpha( (w.Brush?.Tint.A ?? 1) * w.ColorAndOpacity.A ) ) );
		}
	}

	static string Signed( float v, string format ) => (v < 0 ? "-" : "+") + MathF.Abs( v ).ToString( format );

	static string Tail( string text, int max )
	{
		text ??= "";
		if ( text.Length <= max ) return text;
		var cut = text.IndexOf( '\n', text.Length - max );
		return cut < 0 ? text[^max..] : text[(cut + 1)..];
	}

	// ---------------------------------------------------------------- faces

	/// <summary>
	/// Builds one monitor face on pure black glass: the face's crop of its WidgetBlueprint, hidden while the station's
	/// breaker is off. Returns the console's command line on an operated terminal (for focusing), else null.
	/// </summary>
	public static TextEntry Glass( ScreenView v, Panel root, Face f )
	{
		root.Style.BackgroundColor = Color.Black;
		var station = v.Computer.Station;
		Panel screen;
		TextEntry entry = null;
		if ( f.Page.StartsWith( "tube" ) ) screen = Tube( v, root, f );
		else if ( f.Page.StartsWith( "scope-" ) )
		{
			root.Style.BackgroundColor = Color.Transparent;
			screen = DownloadScope( v, root, f.Page == "scope-pol" );
			v.Bind( () => screen.Style.Display = Powered( station, v.S ) ? DisplayMode.Flex : DisplayMode.None );
			return null;
		}
		else
		{
			var (cw, ch) = CanvasOf( f.Doc );
			// Missing mount or unreadable pak widget: the face stays plain black glass.
			if ( UmgPanel.Load( f.Doc, cw, ch, f.Doc == Atlas ? (f.AX, f.AY, f.AW, f.AH) : null ) is not { } ui ) return null;
			ui.SetViewport( f.AX, f.AY, f.AW, f.AH, cw, ch );
			root.AddChild( ui );
			// analogDScreenTest.setColors belongs to the CRT desk stations, not the PC's own OS palette.
			if ( station != "PC" ) Recolor( ui );
			screen = ui;
			switch ( station )
			{
				case "Terminal": entry = Terminal( v, ui ); break;
				case "Download": Download( v, ui ); break;
				case "Playback": Playback( v, ui ); break;
				case "Coordinates": Coordinates( v, ui ); break;
				case "Processing": Processing( v, ui ); break;
				case "Radar" when f.Doc == RadarUi: Radar( v, ui ); break;
				case "Radar": RadarLogs( v, ui ); break;
				case "PC": Laptop( v, ui ); break;
			}
		}
		if ( station != "PC" )
			UmgPanel.AddCrtOverlay( root );
		v.Bind( () => screen.Style.Display = Powered( station, v.S ) ? DisplayMode.Flex : DisplayMode.None );
		return entry;
	}

	/// <summary>
	/// The material bars (mat_analogDS_bar, inst_levelBar_*) as segmented VotV LED cells using each brush's real pak
	/// `res` scalar parameter (default 16). VotV turns some of these widgets 180°, so those fill from the far edge.
	/// </summary>
	static void Bar( ScreenView v, UmgPanel ui, string name, Func<float> value, bool vertical = false )
	{
		if ( ui.Find( name ) is not { } host ) return;
		var widget = ui.FindWidget( name );
		var far = MathF.Abs( widget.RenderTransform.Angle ) == 180;
		var segments = Math.Clamp( (int)MathF.Round( widget.Brush?.Scalar( "res", 16 ) ?? 16 ), 4, 24 );
		var container = host.AddChild( new Panel() );
		var cs = container.Style;
		cs.Position = PositionMode.Absolute;
		cs.Left = cs.Top = cs.Right = cs.Bottom = Length.Pixels( 2 );
		cs.FlexDirection = vertical ? (far ? FlexDirection.Column : FlexDirection.ColumnReverse) : (far ? FlexDirection.RowReverse : FlexDirection.Row);
		cs.Set( "gap", "2px" );
		var lit = UmgPanel.ToColor( Base );
		var dim = new Color( .16f, .07f, 0f, .55f );
		var cells = new Panel[segments];
		for ( var i = 0; i < segments; i++ )
		{
			var cell = container.AddChild( new Panel() );
			cell.Style.FlexGrow = 1;
			cell.Style.BackgroundColor = dim;
			cells[i] = cell;
		}
		int shown = -1;
		v.Bind( () =>
		{
			var count = (int)MathF.Round( Math.Clamp( value(), 0, 1 ) * segments );
			if ( count == shown ) return;
			shown = count;
			for ( var i = 0; i < segments; i++ ) cells[i].Style.BackgroundColor = i < count ? lit : dim;
		} );
	}

	// ---- Terminal (panel_SATconsole → ui_console)

	static TextEntry Terminal( ScreenView v, UmgPanel ui )
	{
		var c = v.Computer;
		v.Text( ui, "tex_consoleName", () => (c.Title ?? "").Replace( "CONSOLE:", "" ).Trim().ToLowerInvariant() );
		// list_consoleText tags (<g>, <r>, <gr>, <lgr>…) come from the palette; ui_console keeps the last 3000 chars.
		v.Dynamic( () => c.Readout, () => ui.SetRichText( "richtxt_consoleLog", Tail( c.Readout, 3000 ) ) );
		if ( ui.Find( "EditableTextBox" ) is not TextEntry entry ) return null;
		entry.Style.FontColor = UmgPanel.ToColor( Base );
		entry.Style.FontSize = Length.Pixels( 18 );
		entry.Style.BackgroundColor = new Color( .04f, .02f, 0f, .85f );
		entry.Placeholder = "> type command...";
		// Up/Down on an empty line recalls earlier commands (TextEntry's history popup).
		entry.HistoryMaxItems = 30;
		ui.OnTextSubmit( "EditableTextBox", text =>
		{
			text = (text ?? "").Trim();
			entry.Text = "";
			if ( text.Length > 0 ) { entry.AddToHistory( text ); v.Send( text ); }
			entry.Focus();
		} );
		return v.Interactive ? entry : null;
	}

	static bool HasMod( ScreenView v, int id ) => v.Computer.Receiver?.Controls.Modules?.Contains( id ) == true;

	static string RateText( float mbPerSec ) => mbPerSec >= .01f ? $"{mbPerSec * 1000:0.0} kB\\s" : $"{mbPerSec * 1000000:0} B\\s";

	/// <summary>
	/// <summary>
	/// ADS_1_download's circular amber-gold oscilloscopes (matched to VotV 0.9.0n ref 02-download-console.png):
	/// top (mat_polarity) = polar radial grid + rotating golden beam; bottom (mat_frequency) = CRT grid + amber-gold sine wave.
	/// </summary>
	static Panel DownloadScope( ScreenView v, Panel root, bool polarity )
	{
		var scope = root.AddChild( new Panel() );
		var s = scope.Style;
		s.Position = PositionMode.Absolute;
		s.Left = s.Top = Length.Pixels( 0 );
		s.Width = s.Height = Length.Percent( 100 );
		s.BackgroundColor = new Color( .04f, .018f, .005f, .97f );
		s.BorderTopLeftRadius = s.BorderTopRightRadius = s.BorderBottomLeftRadius = s.BorderBottomRightRadius = Length.Percent( 50 );
		s.BorderLeftWidth = s.BorderTopWidth = s.BorderRightWidth = s.BorderBottomWidth = Length.Pixels( 8 );
		s.BorderLeftColor = s.BorderTopColor = s.BorderRightColor = s.BorderBottomColor = new Color( 1f, .82f, .08f, .95f );
		s.Overflow = OverflowMode.Hidden;

		var gridColor = new Color( 1f, .46f, .05f, .38f );
		if ( polarity )
		{
			// Concentric polar rings + radial spokes
			foreach ( var pct in new[] { 18f, 36f, 54f, 72f } )
			{
				var ring = scope.AddChild( new Panel() ).Style;
				ring.Position = PositionMode.Absolute;
				ring.Left = ring.Top = Length.Percent( (100f - pct) * .5f );
				ring.Width = ring.Height = Length.Percent( pct );
				ring.BorderTopLeftRadius = ring.BorderTopRightRadius = ring.BorderBottomLeftRadius = ring.BorderBottomRightRadius = Length.Percent( 50 );
				ring.BorderLeftWidth = ring.BorderTopWidth = ring.BorderRightWidth = ring.BorderBottomWidth = Length.Pixels( 1.5f );
				ring.BorderLeftColor = ring.BorderTopColor = ring.BorderRightColor = ring.BorderBottomColor = gridColor;
			}
			for ( var deg = 0; deg < 180; deg += 30 )
			{
				var spoke = scope.AddChild( new Panel() ).Style;
				spoke.Position = PositionMode.Absolute;
				spoke.Left = Length.Percent( 0 ); spoke.Top = Length.Percent( 49.6f );
				spoke.Width = Length.Percent( 100 ); spoke.Height = Length.Percent( .8f );
				spoke.BackgroundColor = gridColor;
				var rt = new PanelTransform();
				rt.AddRotation( 0, 0, deg );
				spoke.Transform = rt;
			}
		}
		else
		{
			// CRT graticule lines for frequency scope
			for ( var p = 15f; p <= 85f; p += 14f )
			{
				var h = scope.AddChild( new Panel() ).Style;
				h.Position = PositionMode.Absolute; h.Left = Length.Percent( 0 ); h.Top = Length.Percent( p );
				h.Width = Length.Percent( 100 ); h.Height = Length.Percent( .7f ); h.BackgroundColor = gridColor;
				var vl = scope.AddChild( new Panel() ).Style;
				vl.Position = PositionMode.Absolute; vl.Left = Length.Percent( p ); vl.Top = Length.Percent( 0 );
				vl.Width = Length.Percent( .7f ); vl.Height = Length.Percent( 100 ); vl.BackgroundColor = gridColor;
			}
		}

		const int N = 36;
		var dots = Enumerable.Range( 0, N ).Select( _ =>
		{
			var d = scope.AddChild( new Panel() ).Style;
			d.Position = PositionMode.Absolute;
			d.Width = d.Height = Length.Pixels( 7 );
			d.MarginLeft = d.MarginTop = Length.Pixels( -3.5f );
			d.BorderTopLeftRadius = d.BorderTopRightRadius = d.BorderBottomLeftRadius = d.BorderBottomRightRadius = Length.Percent( 50 );
			d.BackgroundColor = new Color( 1f, .86f, .12f, .96f );
			return d;
		} ).ToArray();

		v.Animate( () =>
		{
			var st = v.S;
			var t = RealTime.Now;
			var hasSig = st.Locked && !st.Slewing;
			var match = polarity ? (st.DirectionOk ? st.PMatch : st.PHint * .2f) : st.FMatch;
			var hint = polarity ? st.PHint : st.FHint;
			var lockAmt = hasSig ? MathF.Max( match, hint * .65f ) : 0f;
			var jitter = hasSig ? (1f - match) * .35f : .04f;
			var bright = hasSig ? new Color( 1f, .78f + .2f * match, .08f + .35f * match, .98f ) : new Color( 1f, .68f, .06f, .85f );

			for ( var i = 0; i < N; i++ )
			{
				var f = i / (float)N;
				float px, py;
				if ( polarity )
				{
					// Polarity scope: amber-gold rotating polar radial ray + harmonic ring when locked.
					if ( !hasSig || i < N / 2 )
					{
						var r = (i / (float)(hasSig ? N / 2 : N)) * .46f;
						var ang = (st.Polarity * MathF.PI / 180f) + (st.Direction == 2 ? -t * 1.4f : st.Direction == 0 ? t * 1.4f : 0f);
						px = 50 + MathF.Cos( ang ) * r * 100;
						py = 50 + MathF.Sin( ang ) * r * 100;
					}
					else
					{
						var f2 = (i - N / 2) / (float)(N / 2);
						var theta = f2 * MathF.Tau + t * (st.Direction == 2 ? -3.2f : 3.2f);
						var wobble = MathF.Sin( theta * (2 + (int)((1 - lockAmt) * 5)) - t * 6.5f ) * jitter;
						var rad = .14f + .28f * (.35f + .65f * lockAmt) + wobble * .35f;
						px = 50 + MathF.Cos( theta ) * rad * 100;
						py = 50 + MathF.Sin( theta ) * rad * (st.Direction == 1 ? .22f : 1f) * 100;
					}
				}
				else
				{
					// Frequency scope: amber-gold baseline/carrier sine wave.
					var x = .04f + f * .92f;
					var cycles = 2f + (st.Frequency / 1000f) * 4f;
					var noise = MathF.Sin( i * 19.7f + t * 18f ) * MathF.Cos( i * 7.3f - t * 11f ) * jitter * 42f;
					var amp = hasSig ? (14f + 22f * lockAmt) : 2.2f;
					px = x * 100;
					py = 50 + MathF.Sin( f * MathF.Tau * cycles - t * 7.5f ) * amp + noise;
				}
				var ds = dots[i];
				ds.Left = Length.Percent( Math.Clamp( px, 4, 96 ) );
				ds.Top = Length.Percent( Math.Clamp( py, 4, 96 ) );
				ds.BackgroundColor = bright;
			}
		} );
		return scope;
	}

	// ---- Download (ADS_1_download: stats, object view, 4 filter readouts, 2 filter bars)

	static void Download( ScreenView v, UmgPanel ui )
	{
		var c = v.Computer;
		// img_object uses UE's 00000000texture checkerboard placeholder until a signal picture is bound; hide while idle.
		ui.SetVisible( "img_object", false, false );
		v.Text( ui, "text_det", () => $"{v.S.Detector * 100:000.00}%" );
		v.Text( ui, "text_object", () => v.S.Signal != null && v.S.Detector >= 1 ? v.S.Signal : "-" );
		v.Text( ui, "text_sQuality", () => v.S.Signal != null && v.S.Detector >= 1 ? $"Q{v.S.SignalQuality}" : "-" );
		v.Text( ui, "text_SFrequency", () => v.S.Signal != null && v.S.Detector >= 1 ? $"F{v.S.SignalFreq}" : "-" );
		v.Text( ui, "text_SDownloaded", () => $"{Math.Clamp( v.S.Downloaded * 100, 0, 100 ):0.0} %" );
		v.Text( ui, "text_DEffic", () => $"{v.S.DownloadRate * 100000 * v.S.DownloadSize:0.000} B\\s" );
		v.Text( ui, "text_consum", () => $"{v.S.PowerRate * 100:000.00}%" );
		v.Text( ui, "text_SDir", () => v.S.Direction switch { 0 => "RIGHT", 1 => "LINEAR", _ => "LEFT" } );
		v.Text( ui, "text_polarityData", () => $"{v.S.PMatch * 100:0.00} %" );
		v.Text( ui, "text_FrequencyData", () => $"{v.S.FMatch * 100:0.00} %" );
		v.Text( ui, "txt_filterPO_offset", () => Signed( v.S.Polarity - 180, "000.00" ) );
		v.Text( ui, "txt_filterFR_offset", () => Signed( Math.Clamp( v.S.Frequency - 500, -999.99f, 999.99f ), "000.00" ) );
		v.Text( ui, "txt_filterPO_speed", () => Signed( MathF.Round( v.S.PSpeed ), "000" ) );
		v.Text( ui, "txt_filterFR_speed", () => Signed( MathF.Round( v.S.FSpeed ), "000" ) );
		Bar( v, ui, "img_bar_pol", () => v.S.PMatch + .0001f );
		Bar( v, ui, "img_bar_freq", () => v.S.FMatch + .001f );
		if ( ui.Find( "canv_nosign" ) is not { } nosign ) return;
		// NO SIGNAL is a fading flash (opacity DL_nosiga^5, falling 2/s): on losing the carrier or a refused action without one.
		float alpha = 0;
		var had = false;
		string flash = null;
		v.Bind( () =>
		{
			var lost = v.S.Signal == null;
			if ( lost && (had || (c.FlashText != null && c.FlashText != flash)) ) alpha = 1;
			had = !lost;
			flash = c.FlashText;
		} );
		v.Animate( () =>
		{
			alpha = MathF.Max( 0, alpha - .1f );
			nosign.Style.Opacity = MathF.Pow( alpha, 5 );
		} );
	}

	// ---- Playback (ADS_1_playback: 3 list rows, image, play text, visualiser)

	static void Playback( ScreenView v, UmgPanel ui )
	{
		var c = v.Computer;
		if ( ui.Find( "canvas_signalList" ) != null )
		{
			var slot = UmgPanel.ReadDocument( SignalSlot );
			// uicomp_signalSlot rows sit at y = (index - play_selectIndex) * 125 around the middle row.
			v.Dynamic( () => $"{v.ListsVersion}|{v.S.Selected}", () =>
			{
				ui.ClearChildren( "canvas_signalList" );
				var rows = v.L.Archive;
				var sel = v.S.Selected;
				for ( var i = Math.Max( 0, sel - 1 ); i <= Math.Min( rows.Count - 1, sel + 1 ); i++ )
				{
					if ( ui.AddDocument( "canvas_signalList", slot, 125, (i - sel) * 125 ) is not { } row ) break;
					row.SetText( "text_signalDate_1", $"{i}" );
					row.SetText( "text_signalDate", $"LV{rows[i].Level}  {rows[i].Value}cr" );
					row.SetText( "EditableTextBox_135", rows[i].Name );
					row.SetVisible( "image_sel", i == sel );
				}
			} );
		}
		v.Text( ui, "txt_signalpage", () => $"{v.S.Selected}" );
		v.Bind( () =>
		{
			ui.SetVisible( "vbox_top", v.S.Selected >= 3, false );
			ui.SetVisible( "vbox_bot", v.S.Selected - v.L.Archive.Count + 4 <= 0, false );
		} );
		v.Text( ui, "text_playSignalText", () => v.S.PlayingStation == "Playback" ? (v.S.Playing ?? "").Replace( '/', '\n' ) : "" );
		// shortcut: img_signal's dynmat_signalImage needs the signal's picture, which the snapshot doesn't name; dark when idle as in VotV.
		ui.SetVisible( "img_signal", false, false );
		Overlay( v, ui, "txt_vol", () => c.Volume, () => $"VOL: {c.Volume * 100:0}%" );
		Overlay( v, ui, "txt_sarv", () => c.SarvMin * 1000 + c.SarvMax,
			() => $"SARV: [{Signed( Math.Clamp( c.SarvMin, -10, 10 ), "0.00" )}]:[{Signed( Math.Clamp( c.SarvMax, -10, 10 ), "0.00" )}]" );
		foreach ( var (name, spectrogram) in new[] { ("img_visualizer_fr", false), ("img_visualizer_spec", true) } )
		{
			if ( ui.Find( name ) is not { } host ) continue;
			// Clear UE's mat_soundGraph/mat_spectr placeholder texture so pure black CRT glass sits behind the live bars.
			ui.SetTexture( name, null );
			host.Style.BackgroundColor = Color.Black;
			// Module 2 (Spectrogram visualisation) unlocks the spectrogram display; without it Playback stays on waveform.
			v.Bind( () => ui.SetVisible( name, (c.Spectrogram && HasMod( v, 2 )) == spectrogram ) );
			Visualiser( v, host, () => v.S.PlayingStation == "Playback" && c.AudioPlaying, spectrogram );
		}
	}

	/// <summary>A collapsed readout shown only while its value is being scrolled (txt_vol, txt_sarv).</summary>
	static void Overlay( ScreenView v, UmgPanel ui, string name, Func<float> watch, Func<string> text )
	{
		if ( ui.Find( name ) == null ) return;
		var last = watch();
		RealTimeSince changed = 99;
		v.Animate( () =>
		{
			if ( watch() != last ) { last = watch(); changed = 0; }
			ui.SetVisible( name, changed < 1.5f );
			ui.SetText( name, text() );
		} );
	}

	/// <summary>mat_soundGraph / mat_spectr stand-in: base-colour bars, waveform or falling spectrum; flat when idle.</summary>
	static void Visualiser( ScreenView v, Panel host, Func<bool> live, bool spectrogram )
	{
		var bars = host.AddChild( new Panel() );
		bars.Style.Position = PositionMode.Absolute;
		bars.Style.Left = bars.Style.Top = Length.Pixels( 0 );
		bars.Style.Width = bars.Style.Height = Length.Percent( 100 );
		bars.Style.FlexDirection = FlexDirection.Row;
		bars.Style.AlignItems = Align.FlexEnd;
		var cells = Enumerable.Range( 0, 40 ).Select( _ =>
		{
			var b = bars.AddChild( new Panel() ).Style;
			b.FlexGrow = 1;
			b.MarginRight = Length.Pixels( 2 );
			b.BackgroundColor = UmgPanel.ToColor( Base );
			return b;
		} ).ToArray();
		v.Animate( () =>
		{
			var on = live();
			var t = RealTime.Now;
			for ( var i = 0; i < cells.Length; i++ )
			{
				var x = i / (float)cells.Length;
				var noise = .5f + .5f * MathF.Sin( i * 12.9898f + t * 9.1f ) * MathF.Sin( i * 4.1414f - t * 5.3f );
				var h = !on ? .02f : spectrogram ? MathF.Max( .04f, (1 - x) * (.35f + .65f * noise) ) : .1f + .8f * noise * MathF.Abs( MathF.Sin( x * 9 + t * 4 ) );
				cells[i].Height = Length.Percent( h * 100 );
			}
		} );
	}

	// ---- Coordinates (ADS_1_coords: ui_coordinates sky, coordinate log, 15 digit tubes, 2×12 dish status)

	static void Coordinates( ScreenView v, UmgPanel ui )
	{
		if ( ui.Find( "RichTextBlock_coordLog" ) != null )
		{
			static string Progress( string name, float value )
			{
				value = Math.Clamp( value, 0, 1 );
				var count = (int)MathF.Round( value * 10 );
				return $"{name}: [<c>{new string( '|', count )}{new string( '_', 10 - count )}</>] {value * 100:F2}%";
			}
			string displayedLog = "";
			v.Dynamic( () =>
			{
				var state = v.S;
				var log = string.Join( "\n", state.CoordLog ?? Array.Empty<string>() );
				var t = state.PingTotal > 0 ? 11 * (1 - state.Ping / state.PingTotal) : 0;
				log += state.PingStage switch
				{
					1 => "\n" + Progress( "AREA SCAN", t / 6 ),
					2 => "\n" + Progress( "APPROXIMATION", (t - 6) / 3 ),
					3 => "\n" + Progress( "ANALYSIS", (t - 9) / 2 ),
					_ => ""
				};
				if ( state.CoordCooldown > 0 ) log += "\n" + Progress( "CDOWN", state.CoordCooldown / state.CoordMaxCooldown );
				return displayedLog = Tail( log, 1000 );
			}, () =>
			{
				ui.SetRichText( "RichTextBlock_coordLog", displayedLog );
				ui.Find( "scbox_coordLog2" )?.TryScrollToBottom();
			} );
		}
		if ( ui.Find( "canvas_spaceSigns" ) is { } signs ) Sky( v, ui, signs );
		for ( var i = 0; i < 24; i++ ) Dish( v, ui, i );
	}

	/// <summary>
	/// ui_coordinates: the 11840×5920 sky canvas slides under the 1480×740 window so the view cursor sits on the
	/// reticle; vertices, edges (render scale × angle), vertex pointers and the ping wave interpolate smoothly every
	/// frame toward the host's triangle (mirroring ui_coordinates.updMainCursor).
	/// </summary>
	static void Sky( ScreenView v, UmgPanel ui, Panel signs )
	{
		// The screen-centre axes keep their own tints: red across, green down. Their RenderOpacity .05 is an unlit UI
		// brush's, far more visible on the real screen than 5% alpha is here.
		ui.SetColor( "img_coordLineX1", new Color( 1, 0, 0, .12f ) );
		ui.SetColor( "img_coordLineX1_1", new Color( 0, 1, 0, .2f ) );
		foreach ( var axis in new[] { "img_coordLineX1", "img_coordLineX1_1" } )
			if ( ui.Find( axis ) is { } line ) line.Style.Opacity = 1;
		// The window's square border does not show on the real screen.
		ui.SetVisible( "im_coordBorder", false );
		// image_ping (mat_pingWave, RenderOpacity .5): one thin white circle growing from the incircle centre to its radius.
		var pingRing = ScanRing( signs, new UmgColor( 1, 1, 1, .5f ), 3 );
		pingRing.Display = DisplayMode.None;
		var origin = new Vector2( 5920, 2960 );
		float shownOuter = -1, shownInner = -1, shownWave = -1;

		Vector2 targetFocus = origin, dispFocus = origin;
		var targetVerts = new[] { origin, origin, origin };
		var dispVerts = new[] { origin, origin, origin };
		bool hasPose = false, poseDirty = true;
		int shownTarget = -1;

		// Module 31 (Coordinate triangle visualiser): shows the triangle's active incircle catch zone on the sky canvas.
		var triRing = signs.AddChild( new Panel() );
		var trs = triRing.Style;
		trs.Position = PositionMode.Absolute;
		trs.BorderTopLeftRadius = trs.BorderTopRightRadius = trs.BorderBottomLeftRadius = trs.BorderBottomRightRadius = Length.Percent( 50 );
		trs.BorderLeftWidth = trs.BorderTopWidth = trs.BorderRightWidth = trs.BorderBottomWidth = Length.Pixels( 3 );
		trs.BorderLeftColor = trs.BorderTopColor = trs.BorderRightColor = trs.BorderBottomColor = new Color( 1, 1, 1, .5f );

		static (Vector2 Center, float Radius) Incircle( Vector2 a, Vector2 b, Vector2 c )
		{
			float la = b.Distance( c ), lb = c.Distance( a ), lc = a.Distance( b );
			var perim = la + lb + lc;
			if ( perim < 1e-3f ) return ((a + b + c) / 3f, 0f);
			var s = perim * .5f;
			var areaSq = s * (s - la) * (s - lb) * (s - lc);
			var r = areaSq > 0f ? MathF.Sqrt( areaSq ) / s : 0f;
			return ((a * la + b * lb + c * lc) / perim, r);
		}

		v.Bind( () =>
		{
			var s = v.S;
			var centre = Centre( s );
			targetFocus = s.View is { Length: 2 } view ? new Vector2( view[0], view[1] ) : centre;
			var verts = s.Vertices is { Length: 6 } vv ? vv : new[] { centre.x, centre.y, centre.x, centre.y, centre.x, centre.y };
			for ( var i = 0; i < 3; i++ ) targetVerts[i] = new Vector2( verts[i * 2], verts[i * 2 + 1] );
			if ( !hasPose )
			{
				dispFocus = targetFocus;
				for ( var i = 0; i < 3; i++ ) dispVerts[i] = targetVerts[i];
				hasPose = true;
			}
			if ( shownTarget != s.CoordTarget )
			{
				shownTarget = s.CoordTarget;
				// setCursorOpacity: every crosshair's colour alpha drops to .25 and the selected one returns to 1, on top
				// of the widgets' RenderOpacity .2. Nothing is scaled.
				for ( var i = 0; i < 4; i++ )
					if ( ui.Find( $"img_crosshair_{i}" ) is { } ch ) ch.Style.Opacity = shownTarget == i ? .2f : .05f;
			}
			ui.SetVisible( "canvas_pingCenter", false );
			ui.SetVisible( "img_triangle", false );
			poseDirty = true;
		} );

		Vector2 dispCam = origin;
		bool hasCam = false;

		v.Smooth( () =>
		{
			if ( !hasPose ) return;
			var s = v.S;
			var goalFocus = targetFocus;
			var dt = MathF.Min( Time.Delta, .05f );
			var alpha = 1f - MathF.Exp( -24f * dt );

			// coord_ping_outer / _inner / _ping (0..1): the 'alpha' of the edge, spoke and wave materials. All three stay
			// full through the one-second result hold and drop to nothing afterwards.
			var t = s.PingStage > 0 && s.PingTotal > 0 ? 11 * (1 - s.Ping / s.PingTotal) : 0;
			float outer = Math.Clamp( t / 6, 0, 1 ), inner = Math.Clamp( (t - 6) / 3, 0, 1 ), wave = Math.Clamp( (t - 9) / 2, 0, 1 );
			var moved = poseDirty || outer != shownOuter || inner != shownInner || wave != shownWave;
			(shownOuter, shownInner, shownWave) = (outer, inner, wave);
			if ( dispFocus.Distance( goalFocus ) > .15f )
			{
				dispFocus = Vector2.Lerp( dispFocus, goalFocus, alpha );
				moved = true;
			}
			else if ( dispFocus != goalFocus )
			{
				dispFocus = goalFocus;
				moved = true;
			}

			for ( var i = 0; i < 3; i++ )
			{
				var goal = targetVerts[i];
				if ( dispVerts[i].Distance( goal ) > .15f )
				{
					dispVerts[i] = Vector2.Lerp( dispVerts[i], goal, alpha );
					moved = true;
				}
				else if ( dispVerts[i] != goal )
				{
					dispVerts[i] = goal;
					moved = true;
				}
			}

			// VotV ui_coordinates.updMainCursor: camera centers on getCursorLocation() (selected vertex 0..2, or viewCoordinate in explore mode 3).
			var goalCam = s.CoordTarget is >= 0 and < 3 ? dispVerts[s.CoordTarget] : dispFocus;
			if ( !hasCam ) { dispCam = goalCam; hasCam = true; moved = true; }
			else if ( dispCam.Distance( goalCam ) > .15f )
			{
				dispCam = Vector2.Lerp( dispCam, goalCam, 1f - MathF.Exp( -16f * dt ) );
				moved = true;
			}
			else if ( dispCam != goalCam )
			{
				dispCam = goalCam;
				moved = true;
			}

			if ( !moved ) return;
			poseDirty = false;

			var (centre, r) = Incircle( dispVerts[0], dispVerts[1], dispVerts[2] );

			// Move sky & vertices in local canvas pixels (SetCanvasOffset) so ancestor ui_coordinates scale (0.58)
			// applies identically to vertices, edge widths, and signal return positions.
			ui.SetCanvasOffset( "canvas_spaceSigns", -dispCam.x, -dispCam.y );

			for ( var i = 0; i < 3; i++ )
			{
				var p = dispVerts[i];
				var q = dispVerts[(i + 1) % 3];
				ui.SetCanvasOffset( $"canvas_vert_{i}", p.x, p.y );
				// On the real screen a side runs from just past its vertex colour to the next secondary: orange→yellow,
				// spring green→cyan, violet→magenta (the middle of hue_A→hue_B). Spoke i fades its vertex colour to white.
				Edge( ui, $"canvas_edge_{i}", $"img_edge_{i}", q - p, outer, i / 3f + .07f, i / 3f + 1 / 6f, 1 );
				Edge( ui, $"canvas_edgeC_{i}", $"img_edgeC_{i}", centre - p, inner, i / 3f, i / 3f, 0 );
				var d = p - dispFocus;
				var ang = MathF.Atan2( d.y, d.x ) * 180 / MathF.PI;
				ui.SetTransform( $"canvas_vertPointer_{i}", angleDeg: ang );
				ui.SetTransform( $"text_coordDist_{i}", angleDeg: -ang );
				ui.SetText( $"text_coordDist_{i}", Grouped( d.Length ) );
			}

			pingRing.Display = wave > 0 ? DisplayMode.Flex : DisplayMode.None;
			if ( wave > 0 ) PlaceRing( pingRing, centre, r * wave );

			var showRing = HasMod( v, 31 ) && r > 1f;
			trs.Display = showRing ? DisplayMode.Flex : DisplayMode.None;
			if ( showRing )
			{
				trs.Left = Length.Pixels( centre.x - r );
				trs.Top = Length.Pixels( centre.y - r );
				trs.Width = trs.Height = Length.Pixels( r * 2 );
			}
		} );

		var returns = signs.AddChild( new Panel() );
		returns.Style.Position = PositionMode.Absolute;
		returns.Style.Left = returns.Style.Top = Length.Pixels( 0 );
		var marks = new List<Styles>();
		string returnKey = null;
		v.Bind( () =>
		{
			var s = v.S;
			var r = s.Returns ?? Array.Empty<float>();
			var key = string.Join( ",", r ) + "|" + string.Join( ",", s.ReturnWinding ?? Array.Empty<bool>() );
			if ( returnKey != key )
			{
				returnKey = key;
				returns.DeleteChildren( true );
				marks.Clear();
				for ( var i = 0; i + 2 < r.Length; i += 3 )
				{
					var clockwise = s.ReturnWinding is { } winding && i / 3 < winding.Length && winding[i / 3];
					var ring = ScanRing( returns, clockwise ? Mid : Low, 4 );
					PlaceRing( ring, new Vector2( r[i], r[i + 1] ), r[i + 2] );
					marks.Add( ring );
				}
			}
			for ( var i = 0; i < marks.Count; i++ )
				marks[i].Opacity = s.ReturnLife is { } life && i < life.Length ? .25f + .75f * life[i] : 1;
		} );

		// ui_coordArrow, one per live signal for three seconds: a tex_triangle wedge 46..146 px from the view cursor that
		// points at the signal, and the distance at 180 px. The wedge (not the text) scales by clamp(distance / 1000, .5, 2).
		var arrows = signs.AddChild( new Panel() );
		arrows.Style.Position = PositionMode.Absolute;
		var wedgeTexture = Tex( "/Game/textures/ui/tex_triangle" );
		var pointers = new List<(Label Label, Styles Wedge)>();
		v.Dynamic( () => string.Join( ",", v.S.QuickArrows ?? Array.Empty<float>() ), () =>
		{
			arrows.DeleteChildren( true );
			pointers.Clear();
			var targets = v.S.QuickArrows ?? Array.Empty<float>();
			for ( var i = 0; i + 2 < targets.Length; i += 3 )
			{
				// LinearColorLerpUsingHSV(red, green, life)
				Color color = new ColorHsv( 120 * Math.Clamp( targets[i + 2], 0, 1 ), 1, 1 );
				var wedge = arrows.AddChild( new Panel() ).Style;
				wedge.Position = PositionMode.Absolute;
				wedge.TransformOriginX = wedge.TransformOriginY = Length.Percent( 50 );
				if ( wedgeTexture is null ) wedge.BackgroundColor = color;
				else
				{
					wedge.BackgroundImage = wedgeTexture;
					wedge.BackgroundSizeX = wedge.BackgroundSizeY = Length.Percent( 100 );
					wedge.BackgroundTint = color;
				}
				// A sizeless box centres the text on its point whatever its width.
				var spot = arrows.AddChild( new Panel() );
				spot.Style.Position = PositionMode.Absolute;
				spot.Style.Width = spot.Style.Height = Length.Pixels( 0 );
				spot.Style.JustifyContent = Justify.Center;
				spot.Style.AlignItems = Align.Center;
				var label = spot.AddChild( new Label() );
				label.Style.FlexShrink = 0;
				label.Style.WhiteSpace = WhiteSpace.NoWrap;
				label.Style.FontSize = Length.Pixels( 40 );
				label.Style.FontFamily = UmgPanel.FontFamily( "/Game/main/fonts/font_terminal" );
				label.Style.FontColor = color;
				label.Style.Opacity = .75f;
				pointers.Add( (label, wedge) );
			}
		} );
		v.Animate( () =>
		{
			var targets = v.S.QuickArrows;
			if ( targets == null || pointers.Count != targets.Length / 3 ) return;
			arrows.Style.Left = Length.Pixels( dispFocus.x );
			arrows.Style.Top = Length.Pixels( dispFocus.y );
			var fade = Math.Clamp( v.S.QuickSeconds, 0, 1 );
			for ( var i = 0; i < pointers.Count; i++ )
			{
				var (label, wedge) = pointers[i];
				var vector = new Vector2( targets[i * 3], targets[i * 3 + 1] ) - dispFocus;
				var size = Math.Clamp( vector.Length / 1000, .5f, 2 );
				var dir = vector.Normal;
				// The texture's point is up; turned a quarter past the heading it points away from the cursor.
				wedge.Width = Length.Pixels( 8 * size );
				wedge.Height = Length.Pixels( 100 * size );
				wedge.Left = Length.Pixels( dir.x * 96 * size - 4 * size );
				wedge.Top = Length.Pixels( dir.y * 96 * size - 50 * size );
				var turn = new PanelTransform();
				turn.AddRotation( 0, 0, MathF.Atan2( dir.y, dir.x ) * 180 / MathF.PI + 90 );
				wedge.Transform = turn;
				wedge.Opacity = fade;
				label.Text = Grouped( vector.Length );
				var at = dir * (180 * size + 20);
				label.Parent.Style.Left = Length.Pixels( at.x );
				label.Parent.Style.Top = Length.Pixels( at.y );
			}
		} );
	}

	/// <summary>Conv_FloatToText with grouping and no decimals: "5,848".</summary>
	static string Grouped( float value )
	{
		var text = ((int)MathF.Round( value )).ToString();
		for ( var i = text.Length - 3; i > 0; i -= 3 ) text = text.Insert( i, "," );
		return text;
	}

	static Styles ScanRing( Panel parent, UmgColor color, float width )
	{
		var ring = parent.AddChild( new Panel() ).Style;
		ring.Position = PositionMode.Absolute;
		ring.BorderTopLeftRadius = ring.BorderTopRightRadius = ring.BorderBottomLeftRadius = ring.BorderBottomRightRadius = Length.Percent( 50 );
		ring.BorderLeftWidth = ring.BorderTopWidth = ring.BorderRightWidth = ring.BorderBottomWidth = Length.Pixels( width );
		ring.BorderLeftColor = ring.BorderTopColor = ring.BorderRightColor = ring.BorderBottomColor = UmgPanel.ToColor( color );
		return ring;
	}

	static void PlaceRing( Styles ring, Vector2 centre, float radius )
	{
		ring.Left = Length.Pixels( centre.x - radius );
		ring.Top = Length.Pixels( centre.y - radius );
		ring.Width = ring.Height = Length.Pixels( radius * 2 );
	}

	/// <summary>
	/// One line of the ping triangle (mat_triangleCoord): colour HSV(lerp(hue_A, hue_B, u), lerp(1, saturation_B, u), 1)
	/// along the line, masked to u &lt; alpha, so it grows out of its own vertex and is absent outside a ping. The image is
	/// stretched by CSS width (no 1 px scale rounding) and its canvas rotated.
	/// </summary>
	static void Edge( UmgPanel ui, string canvasName, string imgName, Vector2 d, float alpha, float hueA, float hueB, float saturationB )
	{
		if ( ui.Find( imgName ) is { } img )
		{
			img.Style.Display = alpha > 0 ? DisplayMode.Flex : DisplayMode.None;
			img.Style.Width = Length.Pixels( MathF.Max( d.Length * alpha, 1f ) );
			if ( alpha > 0 ) img.Style.Set( "background", EdgeGradient( hueA, hueB, saturationB, alpha ) );
		}
		ui.SetTransform( canvasName, angleDeg: MathF.Atan2( d.y, d.x ) * 180 / MathF.PI, scale: Vector2.One );
	}

	/// <summary>The visible part (0..<paramref name="alpha"/>) of an edge's ramp; img_edge_* is turned 180°, hence 270deg.</summary>
	internal static string EdgeGradient( float hueA, float hueB, float saturationB, float alpha )
	{
		string At( float u )
		{
			Color c = new ColorHsv( (hueA + (hueB - hueA) * u) * 360 % 360, 1 + (saturationB - 1) * u, 1 );
			return $"rgb({c.r * 255:0},{c.g * 255:0},{c.b * 255:0})";
		}
		// A hue ramp between two primaries is two straight RGB runs meeting at the secondary colour (u = .5).
		return hueA != hueB && alpha > .5f
			? $"linear-gradient(270deg, {At( 0 )} 0%, {At( .5f )} {50 / alpha:0.#}%, {At( alpha )} 100%)"
			: $"linear-gradient(270deg, {At( 0 )}, {At( alpha )})";
	}

	static void Dish( ScreenView v, UmgPanel ui, int i )
	{
		var p = $"ui_atlasDishesStatus/dishslot_{i}/";
		if ( ui.Find( p + "text_symbol" ) == null ) return;
		ui.SetText( p + "text_symbol", Letter( i ).ToString() );
		Bar( v, ui, p + "img_bar", () => v.S.DishLevels is { Length: 24 } levels ? levels[i] : 0, true );
		bool? moving = null;
		v.Bind( () =>
		{
			var now = v.S.DishMoving is { Length: 24 } m && m[i];
			if ( now == moving ) return;
			moving = now;
			ui.SetTexturePath( p + "img_satStatus", now ? RedFlare : GreenFlare );
		} );
		// One slot refreshes every 0.05 s; its img_updImage marks it.
		v.Animate( () => ui.SetVisible( p + "img_updImage", (int)(RealTime.Now / .05f) % 24 == i, false ) );
	}

	/// <summary>
	/// One digit tube of CanvasPanel_20 (txt1_azim_x / txt1_alti_y / txt1_cooldown, "+0000"): its own glyph, since the
	/// CSS stand-in for font_analogue can't reproduce Slate's 40.6 px advance and 84.5 px rows that line up with the tubes.
	/// </summary>
	static Panel Tube( ScreenView v, Panel root, Face f )
	{
		int col = (int)MathF.Round( (f.AX - TubeU[0]) / (TubeU[1] - TubeU[0]) ), row = (int)MathF.Round( (f.AY - TubeV[0]) / (TubeV[1] - TubeV[0]) );
		var glyph = root.AddChild( new Label() );
		var s = glyph.Style;
		s.Position = PositionMode.Absolute;
		s.Left = s.Top = Length.Pixels( 0 );
		s.Width = s.Height = Length.Percent( 100 );
		s.FontSize = Length.Pixels( 34 );
		s.FontFamily = UmgPanel.FontFamily( "/Game/main/fonts/font_analogue" );
		s.FontColor = UmgPanel.ToColor( Base );
		s.TextAlign = TextAlign.Center;
		s.JustifyContent = Justify.Center;
		s.AlignItems = Align.Center;
		v.Bind( () =>
		{
			var view = v.S.View is { Length: 2 } xy ? new Vector2( xy[0], xy[1] ) : Centre( v.S );
			var value = row switch
			{
				0 => view.x / SignalReceiver.SkyWidth * 360, 1 => view.y / SignalReceiver.SkyHeight * 90, _ => v.S.CoordCooldown
			};
			var text = Signed( MathF.Round( value * 10 ), "0000" );
			var ch = col < text.Length ? text[col].ToString() : " ";
			if ( glyph.Text != ch ) glyph.Text = ch;
		} );
		return glyph;
	}

	// ---- Processing (ADS_1_comp: stats on the side face, green PC console on the main face)

	static void Processing( ScreenView v, UmgPanel ui )
	{
		var c = v.Computer;
		v.Text( ui, "text_comp_data", () => v.S.Processor is { } n ? $"{n}[L\\{v.S.ProcLevel}]" : "[UPLOAD DATA]" );
		v.Text( ui, "text_comp_size", () => $"{v.S.ProcSize:0.0000} MB" );
		v.Text( ui, "text_comp_progress", () => $"{v.S.ProcProgress:000.000}%" );
		v.Text( ui, "text_comp_process", () => v.S.Processing ? v.S.ProcLevel switch { 0 => "conversion", 1 => "filtering", _ => "denoising" }
			: v.S.Processor != null && v.S.ProcProgress >= 100 ? "finished" : "idle" );
		v.Text( ui, "text_comp_eff", () => RateText( v.S.ProcessRate ) );
		v.Text( ui, "text_comp_cons", () => $"{(v.S.Processing ? v.S.PowerRate * 100 : 0):0.00}%" );
		v.Text( ui, "text_comp_maxlvl", () => $"[{v.S.TargetLevel}]" );
		// ">pc console log": newest line first, 1000 chars kept.
		if ( ui.Find( "text_compConsole" ) != null )
			v.Dynamic( () => c.ScreenLog, () => ui.SetText( "text_compConsole", Tail( ">pc console log\n" + string.Join( "\n", c.ScreenLog.Split( '\n' ).Reverse() ), 1000 ) ) );
	}

	// ---- Radar (panel_radar: ui_radar on the round CRT, rtxt_log_1..4 on the four side tubes)

	static readonly string[] FilterKeys = { "cams", "orgs", "bcns", "macs" };
	static readonly Color[] FilterColors = { new( 0, 1, 1 ), new( 1, 1, 0 ), new( .5f, 0, 1 ), new( 0, 1, 0 ) };

	static bool Visible( DeskState s, string kind )
	{
		var i = Array.IndexOf( FilterKeys, kind );
		return i < 0 || s.Filters is not { Length: 4 } f || f[i];
	}

	/// <summary>Contact offset in metres from the radar (X north, Y east), with distance and compass bearing.</summary>
	static (float North, float East, float Distance, float Bearing) Relative( DeskState s, float x, float y )
	{
		var o = s.RadarOrigin ?? new float[2];
		float dx = x - o[0], dy = y - o[1];
		return (dx, dy, MathF.Sqrt( dx * dx + dy * dy ), (MathF.Atan2( dy, dx ) * 180 / MathF.PI + 360) % 360);
	}

	/// <summary>ui_radar's view centre in world metres: (X, Y) = -offset / 250 * 700.</summary>
	static Vector2 RadarView( DeskState s ) => new( -s.RadarPanX / 250 * 700, -s.RadarPanY / 250 * 700 );

	/// <summary>
	/// analogDScreenTest's radar: world (0, 0) in the middle, +-700 m to the edge (p / 140000 * 500 cm), world +X right and +Y down,
	/// shifted by the view offset and scaled by the zoom. Returns the point relative to the radar centre in ui_radar px.
	/// </summary>
	static Vector2 RadarPoint( DeskState s, float x, float y ) => new Vector2( x * 500 / 1400 + s.RadarPanX, y * 500 / 1400 + s.RadarPanY ) * s.RadarZoom;

	static void Radar( ScreenView v, UmgPanel ui )
	{
		var c = v.Computer;
		// The readouts describe the view centre: X, Y, H (ground height there), D, A = atan2(Y, X) + 180 and Z the render scale.
		v.Text( ui, "text_offsetx", () => $"{RadarView( v.S ).x:0.00}" );
		v.Text( ui, "text_offsety", () => $"{RadarView( v.S ).y:0.00}" );
		v.Text( ui, "text_offsetD", () => $"{RadarView( v.S ).Length:0.00}" );
		v.Text( ui, "text_offsetA", () => $"{MathF.Atan2( RadarView( v.S ).y, RadarView( v.S ).x ) * 180 / MathF.PI + 180:0.00}" );
		v.Text( ui, "text_zoom_1", () => $"{v.S.RadarZoom:0.00}" );
		Vector2? traced = null;
		var height = "";
		v.Text( ui, "text_height", () =>
		{
			// A line trace from z = 50000 cm down at the view centre, only when the view moves.
			var at = RadarView( v.S );
			if ( traced == at ) return height;
			traced = at;
			var top = new Vector3( at.x * 100, -at.y * 100, 50000 ) * UnrealSpace.Scale;
			var hit = c.Scene.Trace.Ray( top, top.WithZ( -50000 * UnrealSpace.Scale ) ).WithoutTags( "player", "votv-control" ).Run();
			return height = hit.Hit ? $"{hit.EndPosition.z / UnrealSpace.Scale / 100:0.00}" : "";
		} );
		if ( ui.Find( "canvas_points" ) is not { } points ) return;
		// Module 26 (Radar radial ping): expanding circular ring; otherwise rotating angular sweep at RadarSweepSeconds (5..2 s).
		var sweepPivot = points.AddChild( new Panel() );
		var sweep = sweepPivot.Style;
		sweep.Position = PositionMode.Absolute;
		sweep.Left = sweep.Top = Length.Pixels( 0 );
		sweep.Width = sweep.Height = Length.Pixels( 0 );
		sweep.TransformOriginX = sweep.TransformOriginY = Length.Percent( 0 );
		for ( var i = 0; i < 10; i++ )
		{
			var trail = sweepPivot.AddChild( new Panel() ).Style;
			trail.Position = PositionMode.Absolute;
			trail.Left = Length.Pixels( 0 );
			trail.Top = Length.Pixels( i == 0 ? -1.5f : -4 );
			trail.Width = Length.Pixels( 248 );
			trail.Height = Length.Pixels( i == 0 ? 3 : 8 );
			trail.TransformOriginX = Length.Percent( 0 );
			trail.TransformOriginY = Length.Percent( 50 );
			var alpha = i == 0 ? .85f : .26f * MathF.Pow( 1f - i / 10f, 1.5f );
			trail.BackgroundColor = UmgPanel.ToColor( Base.WithAlpha( alpha ) );
			if ( i > 0 )
			{
				var rt = new PanelTransform();
				rt.AddRotation( 0, 0, -i * 4.5f );
				trail.Transform = rt;
			}
		}
		var radialRing = points.AddChild( new Panel() ).Style;
		radialRing.Position = PositionMode.Absolute;
		radialRing.BorderTopLeftRadius = radialRing.BorderTopRightRadius = radialRing.BorderBottomLeftRadius = radialRing.BorderBottomRightRadius = Length.Percent( 50 );
		radialRing.BorderLeftWidth = radialRing.BorderTopWidth = radialRing.BorderRightWidth = radialRing.BorderBottomWidth = Length.Pixels( 3 );
		radialRing.BorderLeftColor = radialRing.BorderTopColor = radialRing.BorderRightColor = radialRing.BorderBottomColor = UmgPanel.ToColor( Base );
		radialRing.Display = DisplayMode.None;
		var alarmFlash = points.AddChild( new Panel() ).Style;
		alarmFlash.Position = PositionMode.Absolute;
		alarmFlash.Left = alarmFlash.Top = Length.Pixels( -248 );
		alarmFlash.Width = alarmFlash.Height = Length.Pixels( 496 );
		alarmFlash.BorderTopLeftRadius = alarmFlash.BorderTopRightRadius = alarmFlash.BorderBottomLeftRadius = alarmFlash.BorderBottomRightRadius = Length.Percent( 50 );
		alarmFlash.BorderLeftWidth = alarmFlash.BorderTopWidth = alarmFlash.BorderRightWidth = alarmFlash.BorderBottomWidth = Length.Pixels( 8 );
		alarmFlash.BorderLeftColor = alarmFlash.BorderTopColor = alarmFlash.BorderRightColor = alarmFlash.BorderBottomColor = new Color( 1f, .1f, .05f, .9f );
		alarmFlash.Display = DisplayMode.None;

		var layer = points.AddChild( new Panel() );
		layer.Style.Position = PositionMode.Absolute;
		var blips = new List<(Panel Dot, float Angle, float Radius)>();
		// Module 25 (Radar path drawing): recent positions per contact name, drawn as fading trail dots.
		var paths = new Dictionary<string, Queue<Vector2>>();
		var clearSerial = v.S.RadarClearSerial;
		var history = RadarHistories.GetOrCreateValue( c );
		var redBlip = new Color( 1, .23f, .19f );
		// ui_radarPoint blips (circle_8) for players, vehicles, cameras and votv-npc creatures within range.
		v.Dynamic( () => VotvReceiver.StateKey( v.S ), () =>
		{
			if ( v.S.RadarClearSerial != clearSerial ) { clearSerial = v.S.RadarClearSerial; paths.Clear(); }
			layer.DeleteChildren( true );
			blips.Clear();
			var hasColors = HasMod( v, 22 );
			var hasRadius = HasMod( v, 24 );
			var hasPaths = HasMod( v, 25 );
			var seen = new HashSet<string>();
			foreach ( var contact in v.S.Contacts ?? new() )
			{
				// A point counts inside +-700 m of world (0, 0); module 24 drops the circular 700 m clip for the full square.
				if ( !Visible( v.S, contact.Kind ) || MathF.Max( MathF.Abs( contact.X ), MathF.Abs( contact.Y ) ) >= 700 ) continue;
				if ( !hasRadius && MathF.Sqrt( contact.X * contact.X + contact.Y * contact.Y ) >= 700 ) continue;
				var at = RadarPoint( v.S, contact.X, contact.Y );
				if ( hasRadius ? MathF.Max( MathF.Abs( at.x ), MathF.Abs( at.y ) ) > 246 : at.Length > 246 ) continue;
				var npc = contact.Kind == "npcs";
				var size = npc ? 12 : 10;
				var color = !hasColors || npc ? redBlip : FilterColors[Math.Max( 0, Array.IndexOf( FilterKeys, contact.Kind ) )];
				var key = $"{contact.Kind}:{contact.Name}";
				seen.Add( key );
				if ( hasPaths )
				{
					if ( !paths.TryGetValue( key, out var q ) ) paths[key] = q = new Queue<Vector2>();
					var pos = new Vector2( contact.X, contact.Y );
					if ( q.Count == 0 || q.Last().Distance( pos ) > 2f )
					{
						q.Enqueue( pos );
						while ( q.Count > 6 ) q.Dequeue();
					}
					var idx = 0;
					foreach ( var prev in q )
					{
						idx++;
						if ( idx == q.Count ) continue;
						var pt = RadarPoint( v.S, prev.x, prev.y );
						if ( MathF.Max( MathF.Abs( pt.x ), MathF.Abs( pt.y ) ) > 246 ) continue;
						var td = layer.AddChild( new Panel() ).Style;
						td.Position = PositionMode.Absolute;
						td.Left = Length.Pixels( pt.x - 2.5f ); td.Top = Length.Pixels( pt.y - 2.5f );
						td.Width = td.Height = Length.Pixels( 5 );
						td.BorderTopLeftRadius = td.BorderTopRightRadius = td.BorderBottomLeftRadius = td.BorderBottomRightRadius = Length.Percent( 50 );
						td.BackgroundColor = color.WithAlpha( .15f + .55f * (idx / (float)q.Count) );
					}
				}
				var dot = layer.AddChild( new Panel() );
				var s = dot.Style;
				s.Position = PositionMode.Absolute;
				s.Left = Length.Pixels( at.x - size / 2f );
				s.Top = Length.Pixels( at.y - size / 2f );
				s.Width = s.Height = Length.Pixels( size );
				if ( Tex( Blip ) is { } circle ) { s.BackgroundImage = circle; s.BackgroundSizeX = s.BackgroundSizeY = Length.Percent( 100 ); s.BackgroundTint = color; }
				else s.BackgroundColor = color;
				blips.Add( (dot, (MathF.Atan2( at.y, at.x ) * 180 / MathF.PI + 360) % 360, at.Length / 246f) );
			}
			foreach ( var stale in paths.Keys.Where( k => !seen.Contains( k ) ).ToList() ) paths.Remove( stale );
		} );
		RealTimeSince alarmBeep = 0;
		float lastPhase = -1;
		v.Animate( () =>
		{
			var period = MathF.Max( 1f, v.S.RadarSweepSeconds );
			var phase = RealTime.Now / period % 1f;
			// A4/A5: on sweep wrap, append "[count]hh:mm" matching VotV ref 06-radar-console.png (count colored, time cyan).
			if ( lastPhase >= 0 && phase < lastPhase && Powered( "Radar", v.S ) )
			{
				var tag = blips.Count > 2 ? "r" : blips.Count > 0 ? "g" : "y";
				history.Insert( 0, $"[<{tag}>{blips.Count}</>]<c>{v.S.Time}</>" );
				if ( history.Count > 108 ) history.RemoveAt( history.Count - 1 );
				if ( blips.Count > 0 ) VotvAudio.Play( "radar_beep", c.WorldPosition, .25f, 1f, 500 );
			}
			lastPhase = phase;
			var radial = HasMod( v, 26 );
			sweep.Display = radial ? DisplayMode.None : DisplayMode.Flex;
			radialRing.Display = radial ? DisplayMode.Flex : DisplayMode.None;
			if ( radial )
			{
				var r = phase * 246f;
				radialRing.Left = radialRing.Top = Length.Pixels( -r );
				radialRing.Width = radialRing.Height = Length.Pixels( r * 2 );
				radialRing.Opacity = 1f - phase * .75f;
				foreach ( var (dot, _, dist) in blips ) dot.Style.Opacity = 1 - ((phase - dist + 1f) % 1f) * .8f;
			}
			else
			{
				var angle = phase * 360f;
				var t = new PanelTransform();
				t.AddRotation( 0, 0, angle );
				sweep.Transform = t;
				// A blip is brightest as the sweep passes it and fades over the turn.
				foreach ( var (dot, at, _) in blips ) dot.Style.Opacity = 1 - (angle - at + 360) % 360 / 360 * .8f;
			}
			// Module 23 (Radar alarm): flashing red ring + alarm chirp until the physical lever silences it.
			var alarming = v.S.RadarAlarm && Powered( "Radar", v.S );
			alarmFlash.Display = alarming && ((int)(RealTime.Now * 4) % 2 == 0) ? DisplayMode.Flex : DisplayMode.None;
			if ( alarming && alarmBeep >= 1.2f ) { alarmBeep = 0; VotvAudio.Play( "radar_beep", c.WorldPosition, .65f, 1.45f, 700 ); }
		} );
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<VotvComputer, List<string>> RadarHistories = new();

	/// <summary>A5: rtxt_log_1..4 hold sweep history ([count] hh:mm, 27 lines per column), column i visible when i &lt; RadarHistLevel.</summary>
	static void RadarLogs( ScreenView v, UmgPanel ui )
	{
		var history = RadarHistories.GetOrCreateValue( v.Computer );
		for ( var i = 0; i < 4; i++ )
		{
			var col = i;
			var name = $"rtxt_log_{i + 1}";
			if ( ui.Find( name ) is not { } logPanel ) continue;
			logPanel.Style.PaddingLeft = Length.Pixels( 16 );
			logPanel.Style.PaddingTop = Length.Pixels( 12 );
			v.Dynamic( () => $"{v.S.RadarHistLevel}|{history.Count}|{(history.Count > 0 ? history[0] : "")}", () =>
			{
				var visible = col <= v.S.RadarHistLevel;
				ui.SetVisible( name, visible );
				if ( !visible ) return;
				var start = col * 27;
				ui.SetRichText( name, start < history.Count ? string.Join( "\n", history.Skip( start ).Take( 27 ) ) : "" );
			} );
		}
	}

	// ---- Laptop (laptop_3 → ui_laptop: boot cover, then the OS tabs)

	/// <summary>switcher page per tab button (ui_laptop bytecode order); 6 and 9 have no button.</summary>
	static readonly string[] Tabs = { "button_tab_upgrades", "button_tab_signals", "button_tab_email", "button_tab_store", "button_tab_adv",
		"button_tab_cams", null, "button_tab_pics", "button_tab_comps", null, "button_tab_floppy" };

	/// <summary>VotV 0.9.0n's 15 PC upgrades (SignalReceiver.Upgrades) on ui_laptop's uicomp_upgradeSlot instances.</summary>
	static readonly (string Id, string Widget)[] UpgradeSlots =
	{
		("download", "upgrade_downloadSPeed"), ("processing", "upgrade_computerSPeed"), ("levelcap", "upgrade_computerLvl"),
		("drift", "upgrade_sensorDrift"), ("pingspeed", "upgrade_pingSpeed"), ("cursorspeed", "upgrade_sensorSpeed"),
		("coordspeed", "upgrade_coordinateSpeed"), ("cooldown", "upgrade_cooldown"), ("detector", "upgrade_sensor"),
		("detectorfreq", "upgrade_sensor_fr"), ("filter", "upgrade_deteQ"), ("radarhist", "upgrade_radarHist"),
		("radarspeed", "upgrade_radarSpd"), ("pingstrength", "upgrade_pingStrength"), ("breakertime", "upgrade_breakerSpeed"),
	};

	/// <summary>
	/// ui_laptop's category buttons by their labels to enum_shopCats (as list_store rows name them); -1 is "All".
	/// shortcut: Favourites (no saved favourites) and the subcategory tabs (hbox_subcat) are left out.
	/// </summary>
	static readonly (string Button, int Category)[] ShopCategories =
	{
		("button_shopCat_food", 0), ("button_shopCat_tools", 1), ("button_shopCat_misc", 2), ("button_shopCat_deco", 3), ("button_shopCat_storage", 4),
		("button_shopCat_machines", 5), ("button_shopCat_esse", 6), ("button_shopCat_upgrades", 10), ("button_shopCat_seasonal", 11), ("button_shopCat_ess", -1),
	};

	/// <summary>
	/// The Store tab (canvas_store): category buttons and search filter scrollbox_store; a row opens canv_storeItemDesc
	/// (tex_descName, tex_descPrice, text_itemDesc) whose Add to cart fills vb_cart (click a cart row to take one out),
	/// txt_cartSize "N/50" and txt_price; Button_order spends the credits on the host and sends the drone.
	/// </summary>
	static void Store( ScreenView v, UmgPanel ui )
	{
		var c = v.Computer;
		if ( VotvPropCatalog.Store is not { Items.Count: > 0 } store ) return;
		var catalog = VotvPropCatalog.Catalog;
		string Name( VotvStore.Item i ) => catalog?.Props.GetValueOrDefault( i.PropId )?.DisplayName is { Length: > 0 } n ? n : i.Id;
		// Per-viewer browsing state; only the order itself goes to the host.
		int category = 6, cartVersion = 0;
		string search = "", selected = null;
		var cart = new List<string>();
		int Size() => cart.Sum( id => store.Items[id].Size );
		int Total() => cart.Sum( id => store.Items[id].Price );
		void Changed() { cartVersion++; c.Dirty = true; }

		foreach ( var (button, cat) in ShopCategories )
			ui.OnClick( button, () => { (category, selected) = (cat, null); c.Dirty = true; } );
		ui.SetVisible( "button_shopCat_favs", false, false );
		ui.OnTextSubmit( "EditableTextBox_search", text => { search = (text ?? "").Trim(); selected = null; c.Dirty = true; } );
		ui.OnClick( "button_shopClearSearch", () => { search = ""; ui.SetText( "EditableTextBox_search", "" ); c.Dirty = true; } );
		ui.OnClick( "button_storeDesc_back", () => { selected = null; c.Dirty = true; } );
		ui.OnClick( "button_storeDesc_addToCart", () =>
		{
			if ( selected is null || !store.Items.TryGetValue( selected, out var item ) ) return;
			if ( Size() + item.Size > VotvStore.MaxCart ) { c.Flash( $"The cart is full ({VotvStore.MaxCart} max)" ); return; }
			cart.Add( selected );
			VotvAudio.Play( "/Game/audio/effects/button_computer_click", c.WorldPosition, .5f );
			Changed();
		} );
		ui.OnClick( "Button_order", () =>
		{
			if ( cart.Count == 0 ) { c.Flash( "The cart is empty" ); return; }
			if ( v.S.Credits < Total() ) { c.Flash( $"Not enough credits: {Total()} needed, {v.S.Credits} available" ); return; }
			c.Receiver?.OrderStoreItems( string.Join( ",", cart ), Total() );
			cart.Clear();
			Changed();
		} );

		v.Bind( () =>
		{
			foreach ( var (button, cat) in ShopCategories )
				if ( ui.Find( button ) is { } btn ) btn.Style.BackgroundColor = category == cat ? new Color( .35f, .35f, 0f, .75f ) : Color.Transparent;
			ui.SetVisible( "canv_storeItemList", selected is null );
			ui.SetVisible( "canv_storeItemDesc", selected is not null );
			var item = selected is null ? null : store.Items.GetValueOrDefault( selected );
			ui.SetText( "tex_descName", item is null ? "" : Name( item ) );
			ui.SetText( "tex_descPrice", item is null ? "" : $"{item.Price}" );
			ui.SetText( "text_itemDesc", item is null ? "" : $"{item.Subcategory}\nCategory: {VotvStore.Categories.GetValueOrDefault( item.Category, "-" )}\nCart size: {item.Size}" );
		} );
		var shopSlotDoc = UmgPanel.ReadDocument( ShopSlot );
		var cartSlotDoc = UmgPanel.ReadDocument( ShopCartSlot );
		v.Dynamic( () => $"{category}|{search}", () =>
		{
			ui.ClearChildren( "scrollbox_store" );
			foreach ( var item in store.Items.Values.Where( i => (category < 0 || i.Category == category)
				&& (search.Length == 0 || Name( i ).Contains( search, StringComparison.OrdinalIgnoreCase )) ).OrderBy( i => i.Price ).ThenBy( Name ) )
			{
				var id = item.Id;
				if ( shopSlotDoc is not null && ui.AddDocument( "scrollbox_store", shopSlotDoc, 78 ) is { } slot )
				{
					slot.SetText( "Text_item", Name( item ) );
					slot.SetText( "Text_price", $"{item.Price}" );
					slot.SetText( "Text_size", $"{item.Size}" );
					slot.SetVisible( "img_new", false );
					slot.SetVisible( "img_new_1", false );
					slot.SetVisible( "text_new", false );
					slot.SetVisible( "button_fav", false );
					slot.OnClick( "Button_hover", () => { selected = id; c.Dirty = true; } );
				}
				else if ( ui.AddRow( "scrollbox_store", $"{Name( item )}   {item.Price}cr", fontSize: 28 ) is { } row )
				{
					row.Style.PointerEvents = PointerEvents.All;
					row.AddEventListener( "onclick", () => { selected = id; c.Dirty = true; } );
				}
				else break;
			}
		} );
		v.Dynamic( () => $"{cartVersion}|{v.S.Credits}|{VotvDrone.Of( c.Scene )?.Status}", () =>
		{
			ui.ClearChildren( "vb_cart" );
			ui.AddRow( "vb_cart", $"Balance: {v.S.Credits}cr  ·  {VotvDrone.Of( c.Scene )?.Status ?? "No drone"}", Color.Yellow, 22 );
			foreach ( var group in cart.GroupBy( id => id ) )
			{
				var id = group.Key;
				var label = $"{group.Count()}x {Name( store.Items[id] )}";
				var cost = $"{group.Count() * store.Items[id].Price}cr";
				if ( cartSlotDoc is not null && ui.AddDocument( "vb_cart", cartSlotDoc, 44 ) is { } slot )
				{
					slot.SetText( "txt_item", label );
					slot.SetText( "txt_price", cost );
					slot.OnClick( "Button_del", () => { cart.Remove( id ); Changed(); } );
				}
				else if ( ui.AddRow( "vb_cart", $"{label}   {cost}", fontSize: 24 ) is { } row )
				{
					row.Style.PointerEvents = PointerEvents.All;
					row.AddEventListener( "onclick", () => { cart.Remove( id ); Changed(); } );
				}
				else break;
			}
			ui.SetText( "txt_cartSize", $"{Size()}/{VotvStore.MaxCart}" );
			ui.SetText( "txt_price", $"{Total()}" );
		} );
	}

	static void Laptop( ScreenView v, UmgPanel ui )
	{
		var c = v.Computer;
		// Hide ui_laptop's red designer backing and unused window-bar button so the pure black/yellow OS shows cleanly.
		ui.SetVisible( "Image_177", false );
		ui.SetVisible( "Button_29", false );
		// rootswitch 0 (tex_fakeos + progress bar) once per power-up, then the OS.
		RealTimeSince boot = 0;
		v.Animate( () =>
		{
			if ( !Powered( "PC", v.S ) ) { (c.Booted, boot) = (false, 0); return; }
			if ( c.Booted ) return;
			ui.SetProgress( "bar", boot / 2f );
			if ( boot >= 2 ) (c.Booted, c.Dirty) = (true, true);
		} );
		v.Bind( () => ui.SetSwitcherIndex( "rootswitch", c.Booted ? 1 : 0 ) );

		for ( var i = 0; i < Tabs.Length; i++ )
		{
			var tab = i;
			if ( Tabs[i] != null ) ui.OnClick( Tabs[i], () => { c.Tab = tab; c.Dirty = true; } );
		}
		v.Bind( () =>
		{
			ui.SetSwitcherIndex( "switcher", c.Tab );
			for ( var i = 0; i < Tabs.Length; i++ )
				if ( Tabs[i] != null && ui.Find( Tabs[i] ) is { } btn )
					btn.Style.BackgroundColor = c.Tab == i ? new Color( .35f, .35f, 0f, .75f ) : Color.Transparent;
		} );

		// VotV flips vb_emails / vb_signals (and each slot) to stack from the bottom; rows here go in newest first instead.
		ui.SetTransform( "vb_emails", scale: Vector2.One );
		ui.SetTransform( "vb_signals", scale: Vector2.One );
		Emails( v, ui );

		// Database: saved signals on VotV's uicomp_signalMenuSlot rows, with selected details and play / stop / delete.
		var sigMenuSlot = UmgPanel.ReadDocument( SignalMenuSlot );
		v.Dynamic( () => $"{v.ListsVersion}|{c.OpenSignal}|{v.S.PlayingStation}", () =>
		{
			ui.ClearChildren( "vb_signals" );
			var rows = v.L.Database;
			for ( var i = 0; i < rows.Count; i++ )
			{
				var index = i;
				if ( sigMenuSlot is not null && ui.AddDocument( "vb_signals", sigMenuSlot, 58 ) is { } slot )
				{
					slot.SetText( "TextBlock_name", rows[i].Name );
					slot.SetText( "TextBlock_ind", $"{i + 1}" );
					slot.SetText( "TextBlock_prob", $"{rows[i].Value}cr" );
					slot.SetVisible( "Image_168", i == c.OpenSignal, false );
					for ( var lvl = 0; lvl <= 3; lvl++ ) slot.SetVisible( $"Button_lvl{lvl}", lvl <= rows[i].Level, false );
					slot.Style.PointerEvents = PointerEvents.All;
					slot.AddEventListener( "onclick", () => { c.OpenSignal = index; c.Dirty = true; } );
				}
				else if ( ui.AddRow( "vb_signals", $"{(i == c.OpenSignal ? ">" : " ")} {rows[i].Name}  LV{rows[i].Level}  {rows[i].Value}cr", fontSize: 32 ) is { } row )
				{
					row.Style.PointerEvents = PointerEvents.All;
					row.AddEventListener( "onclick", () => { c.OpenSignal = index; c.Dirty = true; } );
				}
				else break;
			}
			var r = c.OpenSignal >= 0 && c.OpenSignal < rows.Count ? rows[c.OpenSignal] : null;
			ui.SetText( "text_object", r?.Name ?? "-" );
			ui.SetText( "text_sQuality", r == null ? "-" : $"Q{r.Quality}" );
			ui.SetText( "text_SFrequency", r == null ? "-" : $"F{r.Frequency}" );
			ui.SetText( "text_SSize", r == null ? "-" : $"{r.Size:0.00} MB" );
			ui.SetText( "text_azim", r == null ? "-" : $"{r.Azimuth:0.0}" );
			ui.SetText( "text_alti", r == null ? "-" : $"{r.Elevation:0.0}" );
		} );
		ui.OnClick( "button_play", () => { if ( c.OpenSignal >= 0 ) v.Send( $"play {c.OpenSignal}" ); } );
		ui.OnClick( "button_stop", () => v.Send( "stop" ) );
		ui.OnClick( "button_delete", () => { if ( c.OpenSignal >= 0 ) v.Send( $"delete {c.OpenSignal}" ); c.OpenSignal = -1; } );

		Upgrades( v, ui );
		Advancements( v, ui );
		Cams( v, ui );
		Floppies( v, ui );
		Store( v, ui );

		// W5 Components (BREAKER.EXE): interactive remote breaker toggles eased by remote_breaker_control_time.
		string[] breakers = { "calc", "down", "coord", "play", "util" }, labels = { "Computers", "Download", "Coordinates", "Playback", "Lights" };
		for ( var i = 0; i < breakers.Length; i++ )
		{
			var (p, index) = ($"breakerComp_{breakers[i]}/", i);
			ui.SetText( p + "text_txt", labels[i] );
			ui.OnClick( p + "button_toggle", () =>
			{
				v.Send( $"breaker {index}" );
				VotvAudio.Play( "/Game/audio/effects/button_computer_click", c.WorldPosition, .5f );
			} );
			v.Bind( () =>
			{
				var on = v.S.Power?[index] != false;
				var pending = v.S.PendingBreakers is { Length: > 0 } pb && index < pb.Length && pb[index];
				ui.SetVisible( p + "img_light_on", on && !pending, false );
				ui.SetVisible( p + "img_light_off", !on && !pending, false );
				if ( ui.Find( p + "button_toggle" ) is { } btn )
					btn.Style.BackgroundColor = pending ? new Color( .6f, .45f, 0f, .85f ) : Color.Transparent;
			} );
		}
	}

	/// <summary>
	/// Email (page 2): uicomp_emailSlot rows newest first (sender, topic, "D:z hh:mm", unread topics in cyan); opening one marks it read
	/// on the host ("read i"), Button_del deletes it ("delmail i") and button_clearEmails empties the inbox ("clearmail").
	/// </summary>
	static void Emails( ScreenView v, UmgPanel ui )
	{
		var c = v.Computer;
		var emailSlot = UmgPanel.ReadDocument( EmailSlot );
		var cyan = new Color( 0f, 1f, 1f );
		ui.OnClick( "button_clearEmails", () => { v.Send( "clearmail" ); c.OpenEmail = -1; c.Dirty = true; } );
		v.Dynamic( () => $"{v.ListsVersion}|{c.OpenEmail}", () =>
		{
			ui.ClearChildren( "vb_emails" );
			var mails = v.L.Emails ?? new();
			for ( var i = 0; i < mails.Count; i++ )
			{
				var (index, mail) = (i, mails[i]);
				void Open()
				{
					c.OpenEmail = index;
					c.Dirty = true;
					if ( mail.New ) v.Send( $"read {index}" );
				}
				void Delete()
				{
					v.Send( $"delmail {index}" );
					c.OpenEmail = c.OpenEmail == index ? -1 : c.OpenEmail > index ? c.OpenEmail - 1 : c.OpenEmail;
					c.Dirty = true;
				}
				var stamp = $"D:{mail.Day} {mail.Hour:00}:{mail.Minute:00}";
				if ( emailSlot is not null && ui.AddDocument( "vb_emails", emailSlot, 32 ) is { } row )
				{
					row.SetText( "txt_user", mail.Sender ?? mail.From );
					row.SetText( "txt_summ", mail.Subject );
					row.SetText( "txt_time", stamp );
					if ( mail.New ) row.SetColor( "txt_summ", cyan );
					row.OnClick( "Button_a", Open );
					row.OnClick( "Button_del", Delete );
				}
				else if ( ui.AddRow( "vb_emails", $"{(mail.New ? "*" : " ")} {mail.Sender ?? mail.From}: {mail.Subject}   {stamp}", mail.New ? cyan : null, 24 ) is { } line )
				{
					line.Style.PointerEvents = PointerEvents.All;
					line.AddEventListener( "onclick", Open );
				}
				else break;
			}
			var open = c.OpenEmail >= 0 && c.OpenEmail < mails.Count ? mails[c.OpenEmail] : null;
			ui.SetText( "txt_pfp", open?.Sender ?? open?.From ?? "" );
			ui.SetText( "txt_emailtime", open is null ? "" : $"{open.Hour:00}:{open.Minute:00} D:{open.Day}" );
			ui.SetText( "txt_emailtopic", open?.Subject ?? "" );
			ui.SetRichText( "rtb_emailText", open?.Body ?? "" );
		} );
	}

	/// <summary>Upgrades (page 0): all 15 slots, buy with button_upgUp; a slot's name opens canvas_upgradeDescription.</summary>
	static void Upgrades( ScreenView v, UmgPanel ui )
	{
		var c = v.Computer;
		foreach ( var w in ui.Document?.All.Where( w => w.UserWidgetPath?.EndsWith( "uicomp_upgradeSlot" ) == true ) ?? Enumerable.Empty<UmgWidget>() )
			ui.SetVisible( w.Name, UpgradeSlots.Any( u => u.Widget == w.Name ) );
		string described = null;
		UpgradeRow Row( string id ) => v.L.Upgrades?.FirstOrDefault( u => u.Id == id );
		foreach ( var (id, widget) in UpgradeSlots )
		{
			ui.OnClick( $"{widget}/button_upgUp", () => v.Send( $"buy {id}" ) );
			ui.OnClick( $"{widget}/Button_58", () => { described = id; c.Dirty = true; } );
			ui.SetVisible( $"{widget}/button_upgDown", false, false );
			v.Text( ui, $"{widget}/text_name", () => Row( id )?.Name ?? id );
			v.Text( ui, $"{widget}/text_lvl", () => Row( id ) is { } u ? $"{u.Level}/{u.Max}" : "-" );
			v.Text( ui, $"{widget}/text_price", () => Row( id ) is { } u ? u.Cost < 0 ? "MAX" : $"{u.Cost}" : "-" );
			// uicomp_upgradeSlot levelAccumulation: the price grows 4 per level.
			v.Text( ui, $"{widget}/text_priceAcc", () => "+4/lvl" );
			Bar( v, ui, $"{widget}/img_bar", () => Row( id ) is { Max: > 0 } u ? u.Level / (float)u.Max : 0 );
		}
		ui.OnClick( "button_closeUpgradeDesc", () => { described = null; c.Dirty = true; } );
		v.Bind( () =>
		{
			ui.SetVisible( "canvas_upgradeDescription", described != null );
			var row = described is null ? null : Row( described );
			ui.SetText( "text_upgradeName", row?.Name ?? "" );
			ui.SetText( "text_upgradeDesc", row is null ? "" : $"{row.Description}\nLevel {row.Level}/{row.Max}  ·  {(row.Cost < 0 ? "maxed" : $"next {row.Cost} credits")}  ·  balance {v.S.Credits}" );
		} );
	}

	/// <summary>Advancements (page 4): all 14 rows from <c>list_advancements</c> + progress &amp; rewards.</summary>
	static void Advancements( ScreenView v, UmgPanel ui )
	{
		var c = v.Computer;
		var switcher = ui.Find( "switcher" );
		if ( switcher == null || switcher.ChildrenCount <= 4 ) return;
		var page = switcher.GetChild( 4 );
		if ( page == null ) return;
		foreach ( var placeholder in page.Children )
			placeholder.Style.Display = DisplayMode.None;
		var list = page.Add.Panel();
		list.Style.Position = PositionMode.Absolute;
		(list.Style.Left, list.Style.Top, list.Style.Width, list.Style.Height) = (Length.Percent( 4 ), Length.Percent( 6 ), Length.Percent( 92 ), Length.Percent( 88 ));
		list.Style.FlexDirection = FlexDirection.Column;
		list.Style.OverflowY = OverflowMode.Scroll;
		list.Style.PointerEvents = v.Interactive ? PointerEvents.All : PointerEvents.None;
		list.Style.RowGap = Length.Pixels( 8 );
		list.Style.Padding = Length.Pixels( 14 );
		list.Style.BackgroundColor = new Color( 0f, 0f, 0f, .82f );
		list.Style.BorderWidth = Length.Pixels( 2 );
		list.Style.BorderColor = new Color( .75f, .75f, .15f, .65f );

		v.Dynamic( () => VotvAdvancements.Find( c.Scene )?.ProgressJson ?? "", () =>
		{
			list.DeleteChildren( true );
			var advs = VotvPropCatalog.Catalog?.Advancements;
			var prog = VotvAdvancements.Find( c.Scene )?.ReadProgress();
			var title = new Label { Text = $"ADVANCEMENTS ({advs?.Count ?? 0})" };
			title.Style.FontSize = Length.Pixels( 34 );
			title.Style.Height = Length.Pixels( 48 );
			title.Style.FlexShrink = 0;
			title.Style.FontColor = Color.Yellow;
			title.Style.FontFamily = "Consolas";
			list.AddChild( title );
			if ( advs == null || advs.Count == 0 ) return;
			foreach ( var a in advs )
			{
				var cur = prog != null && prog.TryGetValue( a.Id, out var val ) ? val : 0;
				var done = cur >= a.Target;
				var row = list.Add.Panel();
				row.Style.FlexDirection = FlexDirection.Column;
				row.Style.RowGap = Length.Pixels( 4 );
				row.Style.FlexShrink = 0;
				row.Style.Padding = Length.Pixels( 8 );
				row.Style.BackgroundColor = done ? new Color( .08f, .24f, .10f, .85f ) : new Color( .08f, .08f, .06f, .85f );
				row.Style.BorderWidth = Length.Pixels( 1 );
				row.Style.BorderColor = done ? new Color( .3f, .95f, .4f ) : new Color( .45f, .45f, .2f );
				var head = new Label { Text = $"{(done ? "[DONE] " : "")}{a.DisplayName}   ({Math.Min( cur, a.Target )}/{a.Target}){(a.Award > 0 ? $"  ·  +{a.Award} pts" : "")}" };
				head.Style.FontSize = Length.Pixels( 26 );
				head.Style.FontFamily = "Consolas";
				head.Style.FontColor = done ? new Color( .55f, 1f, .65f ) : Color.Yellow;
				row.AddChild( head );
				if ( !string.IsNullOrWhiteSpace( a.Description ) )
				{
					var d = new Label { Text = a.Description };
					d.Style.FontSize = Length.Pixels( 21 );
					d.Style.FontFamily = "Consolas";
					d.Style.FontColor = new Color( .82f, .82f, .76f );
					row.AddChild( d );
				}
			}
		} );
	}

	/// <summary>
	/// Cams (page 5, canvas_cams): Button_camUpd lists every active <see cref="VotvSecurityCamera"/> (genCams; the tab doesn't refresh
	/// it), a row selects it, and while this page shows and the camera is within 200 cm of the laptop its live feed fills img_image
	/// (tinted for IR); otherwise "CAMERA DISABLED" and the capture is released. Sliders, flashlight and IR go to the host.
	/// </summary>
	static void Cams( ScreenView v, UmgPanel ui )
	{
		var c = v.Computer;
		if ( ui.Find( "canvas_cams" ) is null ) return;
		var slotDoc = UmgPanel.ReadDocument( CamSlot );
		var listed = 0;
		void Select( VotvSecurityCamera cam ) { c.Cam = cam; listed++; c.Dirty = true; VotvAudio.Play( "/Game/audio/sort/buttonshort16", c.WorldPosition, .4f ); }
		ui.SetVisible( "canvas_drone", false );
		ui.OnClick( "Button_camUpd", () =>
		{
			c.CamList = VotvSecurityCamera.All( c.Scene ).Where( x => x.Active ).OrderBy( x => x.CamName ).ToList();
			listed++;
			c.Dirty = true;
			VotvAudio.Play( "/Game/audio/effects/button_computer_click", c.WorldPosition, .5f );
		} );
		v.Dynamic( () => $"{listed}|{string.Join( ",", c.CamList.Where( x => x.IsValid() ).Select( x => x.CamName ) )}", () =>
		{
			ui.ClearChildren( "scrollbox_cams" );
			foreach ( var cam in c.CamList.Where( x => x.IsValid() ) )
			{
				var it = cam;
				if ( slotDoc is not null && ui.AddDocument( "scrollbox_cams", slotDoc, 56 ) is { } row )
				{
					row.SetText( "EditableTextBox_342", it.CamName );
					row.SetColor( "Image_81", it == c.Cam ? new Color( 0, 1, 0 ) : new Color( 1, 1, 0 ) );
					row.OnClick( "Button_33", () => Select( it ) );
					row.OnTextSubmit( "EditableTextBox_342", text => it.RequestRename( text ) );
				}
				else if ( ui.AddRow( "scrollbox_cams", $"{(it == c.Cam ? ">" : " ")} {it.CamName}", it == c.Cam ? Color.Green : Color.Yellow, 28 ) is { } line )
				{
					line.Style.PointerEvents = PointerEvents.All;
					line.AddEventListener( "onclick", () => Select( it ) );
				}
				else break;
			}
		} );

		ui.OnClick( "Button_camFl", () =>
		{
			if ( !c.Cam.IsValid() ) return;
			c.Cam.RequestToggle( c.Cam.Active, !c.Cam.FlashlightOn, c.Cam.IrOn );
			VotvAudio.Play( "/Game/audio/sort/buttonlong7", c.WorldPosition, .5f );
		} );
		ui.OnClick( "Button_camIR", () => { if ( c.Cam.IsValid() ) c.Cam.RequestToggle( c.Cam.Active, c.Cam.FlashlightOn, !c.Cam.IrOn ); } );
		// Button_camC: toggles remote control on a Kerfur or Kerfur-Omega camera (WASD + Space + Shift).
		ui.OnClick( "Button_camC", () =>
		{
			if ( !c.Cam.IsValid() || !c.Cam.IsRobotCamera ) { c.Flash( "Remote control needs a Kerfur camera" ); return; }
			var next = !c.Cam.RemoteControlActive;
			if ( c.Cam.Kerfur is { } k && k.IsValid() ) k.RequestRemoteControl( next );
			else if ( c.Cam.KerfurOmega is { } o && o.IsValid() ) o.RequestRemoteControl( next );
			VotvAudio.Play( "/Game/audio/sort/buttonlong7", c.WorldPosition, .5f );
			c.Flash( next ? "Kerfur remote control ON (WASD / Space)" : "Kerfur remote control OFF" );
		} );

		var sliders = new (string Name, float Min, float Max, Func<VotvSecurityCamera, float> Get, int Axis)[]
		{
			("Slider_camX", -90, 90, x => x.Pan, 0), ("Slider_camY", -89, 45, x => x.Tilt, 1), ("Slider_camZ", 30, 135, x => x.ZoomFov, 2),
		};
		foreach ( var (name, min, max, get, axis) in sliders )
		{
			if ( ui.Find( name ) is not { } panel ) continue;
			var vertical = ui.FindWidget( name )?.Orientation == "Vertical";
			// A click sets the slider there: the host gets the change from the current target.
			ui.OnClick( name, () =>
			{
				var size = panel.Box.Rect.Size;
				if ( !c.Cam.IsValid() || size.x <= 0 || size.y <= 0 ) return;
				var m = panel.MousePosition;
				var f = Math.Clamp( vertical ? 1 - m.y / size.y : m.x / size.x, 0, 1 );
				var delta = min + (max - min) * f - get( c.Cam );
				c.Cam.RequestControl( axis == 0 ? delta : 0, axis == 1 ? delta : 0, axis == 2 ? delta : 0 );
				// Spec §1.4: Slider_camY also adjusts Kerfur-Omega's remoteControlSpeed (200..800 cm/s).
				if ( axis == 1 && c.Cam.KerfurOmega is { } omega && omega.IsValid() ) omega.RequestRemoteSpeed( 200 + 600 * f );
			} );
		}

		Texture shown = null;
		void Opacity( string name, bool on ) { if ( ui.Find( name ) is { } b ) b.Style.Opacity = on ? 1 : .25f; }
		Bar( v, ui, "img_droneBar", () => c.Cam.IsValid() && c.Cam.RobotBattery is { } bat ? bat / 100f : 1f );
		v.Animate( () =>
		{
			var cam = c.Cam;
			var eye = c.Scene.Camera;
			var near = eye.IsValid() && eye.WorldPosition.Distance( c.WorldPosition ) < 200 * UnrealSpace.Scale;
			var live = c.Tab == 5 && c.Booted && Powered( "PC", v.S ) && near && cam.IsValid() && cam.Active;
			if ( !live && cam.IsValid() && VotvSecurityCamera.Watched == cam ) VotvSecurityCamera.ReleaseFeed();
			var feed = live ? VotvSecurityCamera.AcquireFeed( cam ) : null;
			if ( feed != shown ) { shown = feed; ui.SetTexture( "img_image", feed ); }
			if ( feed != null ) ui.SetColor( "img_image", cam.FeedTint );
			ui.SetVisible( "VerticalBox_cam", feed == null, false );
			ui.SetVisible( "canvas_drone", feed != null && cam.IsRobotCamera );
			// updCam: the IR, flashlight and remote-control buttons are bright while on, else 0.25.
			Opacity( "Button_camIR", cam.IsValid() && cam.IrOn );
			Opacity( "Button_camFl", cam.IsValid() && cam.FlashlightOn );
			Opacity( "Button_camC", cam.IsValid() && cam.RemoteControlActive );
			foreach ( var (name, min, max, get, _) in sliders ) ui.SetProgress( name, cam.IsValid() ? (get( cam ) - min) / (max - min) : .5f );
		} );
	}

	/// <summary>
	/// Floppy (page 10, canvas_floppyBrowser): the laptop's floppy slot (data blocks; click one to copy it onto the ZIP disc) and its
	/// ZIP slot in the buffer column, from <see cref="VotvComputer.FloppyView"/>. Hold a disc and use the laptop to insert it.
	/// </summary>
	static void Floppies( ScreenView v, UmgPanel ui )
	{
		var c = v.Computer;
		if ( ui.Find( "canvas_floppyBrowser" ) is null ) return;
		static string TierName( string tier ) => tier switch { "zip" => "Zip drive", "data" => "Floppy disc (data)", _ => $"Floppy disc ({tier})" };
		(string Tier, string Uses, string[] Names)? Slot( int i )
		{
			var lines = (c.FloppyView ?? "").Split( '\n' );
			if ( i >= lines.Length || lines[i].Split( '|' ) is not { Length: 3 } f ) return null;
			return (f[0], f[1], f[2].Split( '\u001f', StringSplitOptions.RemoveEmptyEntries ));
		}
		Panel Clickable( Panel row, Action click )
		{
			if ( row is null ) return null;
			row.Style.PointerEvents = PointerEvents.All;
			row.AddEventListener( "onclick", click );
			return row;
		}
		ui.SetText( "TextBlock_37", "ZIP disc:" );
		ui.OnClick( "button_floppyEject", () => v.Send( Slot( 0 ) is not null ? "floppy eject" : "floppy ejectzip" ) );
		v.Dynamic( () => c.FloppyView ?? "", () =>
		{
			var (disc, zip) = (Slot( 0 ), Slot( 1 ));
			ui.SetText( "text_floppyName", disc is { } d ? TierName( d.Tier ) : "no floppy in the slot" );
			ui.SetText( "text_floppyReadwrites", disc?.Uses ?? "-1" );
			ui.ClearChildren( "vbox_datablocks" );
			if ( disc is { } floppy )
				for ( var i = 0; i < floppy.Names.Length; i++ )
				{
					var index = i;
					Clickable( ui.AddRow( "vbox_datablocks", $"data_block_{i}  /n {floppy.Names[i]}   [copy to ZIP]", fontSize: 22 ), () => v.Send( $"floppy copy {index}" ) );
				}
			ui.ClearChildren( "vbox_floppyBuffer" );
			if ( zip is not { } z ) { ui.AddRow( "vbox_floppyBuffer", "No ZIP disc: hold one and use the laptop", fontSize: 22 ); return; }
			ui.AddRow( "vbox_floppyBuffer", $"{TierName( z.Tier )}  ·  read-writes {z.Uses}", fontSize: 22 );
			foreach ( var name in z.Names ) ui.AddRow( "vbox_floppyBuffer", $"  /n {name}", fontSize: 22 );
			Clickable( ui.AddRow( "vbox_floppyBuffer", "[eject ZIP]", Color.Yellow, 22 ), () => v.Send( "floppy ejectzip" ) );
		} );
	}
}
