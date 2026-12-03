using System;
using Sandbox.UI;
using Votv.Unreal;

namespace Votv;

/// <summary>
/// Builds a live s&amp;box panel tree from a UE4.27 WidgetBlueprint (<see cref="UmgReader"/>): canvas anchors/offsets/
/// alignment, box slots, pak textures, linear→sRGB colours, nested user widgets, buttons, scroll boxes, switchers and
/// text inputs. Widgets are addressed by their UE name ("text_det") or a scoped path through nested user widgets
/// ("umg_console/RichTextBlock_0").
/// </summary>
public sealed class UmgPanel : Panel
{
	sealed class Node
	{
		public UmgWidget Widget;
		/// <summary>The widget's own panel; <see cref="Outer"/> is its slot wrapper (box slots) or the panel itself.</summary>
		public Panel Panel, Outer;
		/// <summary>Where children and <see cref="AddRow"/> rows go.</summary>
		public Panel Content;
		/// <summary>ProgressBar fill or Slider thumb.</summary>
		public Panel Fill;
		public string Path, Visibility;
		public UmgColor Tint;
		public int Depth, Level;
		public BrushKind Brush;
		public List<Panel> Pages;
		/// <summary>Procedural child lines (e.g. inst_multiborder_1xN row dividers) that recolor with the outline.</summary>
		public List<Panel> SubLines;
		public bool Checked, HitTestable, Interactive;
		// Canvas autosize alignment (fraction of own size) and the live render transform
		public float ShiftX, ShiftY, TranslateX, TranslateY, Angle, ScaleX = 1, ScaleY = 1;
		public IReadOnlyDictionary<string, UmgTextStyle> RichStyles;
		/// <summary>Markup the rich text rows were last built from; null once anything else touched them.</summary>
		public string RichMarkup;
		/// <summary>Untransformed layout rect on the design canvas (px), when known; null below box slots, autosize and render transforms.</summary>
		public (float X, float Y, float W, float H)? Rect;
	}

	/// <summary>Canvas pieces this deep in the tree (root 0) are culled by <c>cull</c>: an atlas's quadrants hold its screens at level 3.</summary>
	const int CullLevels = 3;

	enum BrushKind { None, Texture, Solid, Outline }

	public UmgDocument Document { get; }
	/// <summary>Every named widget's panel by UE name (outermost document wins on duplicates) and by scoped path.</summary>
	public IReadOnlyDictionary<string, Panel> ByName => _panels;

	readonly Func<string, Texture> _textures;
	readonly IReadOnlyDictionary<string, UmgColor> _palette;
	readonly Dictionary<string, Node> _byName = new(), _byPath = new();
	readonly Dictionary<string, Panel> _panels = new();
	readonly Panel _canvas;
	readonly (float X, float Y, float W, float H)? _cull;
	(float X, float Y, float W, float H)? _view;
	Vector2 _laidOut;

	/// <param name="width">Design width in px (0 = fill this panel without scaling). <see cref="SetViewport"/> overrides it.</param>
	/// <param name="textures">Texture by object path ("/Game/textures/ui/back"); defaults to the mounted pak.</param>
	/// <param name="palette">RichText tag colours replacing each RichTextBlock's own style table (e.g. list_consoleText).</param>
	/// <param name="cull">Skip canvas pieces (the top <see cref="CullLevels"/> tree levels) lying wholly outside this design-canvas
	/// rect, so one face of a 2000×2000 atlas builds only its own screen. Needs <paramref name="width"/>/<paramref name="height"/>.</param>
	public UmgPanel( UmgDocument document, float width = 0, float height = 0, Func<string, Texture> textures = null,
		IReadOnlyDictionary<string, UmgColor> palette = null, (float X, float Y, float W, float H)? cull = null )
	{
		Document = document;
		_textures = textures ?? VotvScreens.Tex;
		_palette = palette;
		_cull = width > 0 && height > 0 ? cull : null;
		Style.Position = PositionMode.Absolute;
		Style.Left = Px( 0 );
		Style.Top = Px( 0 );
		Style.Width = Length.Percent( 100 );
		Style.Height = Length.Percent( 100 );
		Style.Overflow = OverflowMode.Hidden;

		_canvas = AddChild( new Panel() );
		_canvas.Style.Position = PositionMode.Absolute;
		_canvas.Style.Left = Px( 0 );
		_canvas.Style.Top = Px( 0 );
		_canvas.Style.FlexDirection = FlexDirection.Column;
		if ( width > 0 && height > 0 ) SetViewport( 0, 0, width, height, width, height );
		else
		{
			_canvas.Style.Width = Length.Percent( 100 );
			_canvas.Style.Height = Length.Percent( 100 );
		}

		_rootRect = width > 0 && height > 0 ? (0, 0, width, height) : null;
		if ( document?.Root is { } root ) Build( root, null, "", 0, UmgColor.White, true, false );
		foreach ( var (name, node) in _byName ) _panels[name] = node.Panel;
		foreach ( var (path, node) in _byPath ) _panels.TryAdd( path, node.Panel );
	}

	readonly (float X, float Y, float W, float H)? _rootRect;
	static readonly HashSet<string> warned = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// A WidgetBlueprint from the mounted VotV pak by pak or object path ("/Game/umg/ui_console"), or null when the
	/// mount isn't available. Size 0 fills the parent unscaled. Reader warnings are logged once per asset.
	/// </summary>
	public static UmgPanel Load( string pakAssetPath, float width = 0, float height = 0, (float X, float Y, float W, float H)? cull = null )
	{
		if ( ReadDocument( pakAssetPath ) is not { } doc || Sandbox.Mounting.Directory.Get( "votv" ) is not VotvMount { Pak: { } pak } ) return null;
		return new UmgPanel( doc, width, height, palette: UmgReader.ReadRichTextColors( pak ), cull: cull );
	}

	/// <summary>The parsed (cached) WidgetBlueprint, e.g. a uicomp_* row to add with <see cref="AddDocument"/>; null without the mount.</summary>
	public static UmgDocument ReadDocument( string pakAssetPath )
	{
		if ( Sandbox.Mounting.Directory.Get( "votv" ) is not VotvMount { Pak: { } pak } ) return null;
		var doc = UmgReader.Read( pak, pakAssetPath );
		if ( doc is not null && warned.Add( pakAssetPath ) )
			foreach ( var warning in doc.Warnings ) Sandbox.Internal.GlobalGameNamespace.Log.Warning( $"UMG {pakAssetPath}: {warning}" );
		return doc;
	}

	/// <summary>
	/// Appends another document (a uicomp_* list slot) to a container as a <paramref name="height"/> px row, or places
	/// it at <paramref name="top"/> px when given (canvas lists positioned by index). Returns the row, or null.
	/// </summary>
	public UmgPanel AddDocument( string container, UmgDocument document, float height, float? top = null )
	{
		if ( Get( container ) is not { } n || document is null ) return null;
		n.RichMarkup = null;
		var row = n.Content.AddChild( new UmgPanel( document, textures: _textures, palette: _palette ) );
		row.Style.Height = Px( height );
		row.Style.FlexShrink = 0;
		if ( top is { } t ) row.Style.Top = Px( t );
		else row.Style.Position = PositionMode.Relative;
		return row;
	}

	/// <summary>
	/// Lays the widget out on a <paramref name="canvasW"/>×<paramref name="canvasH"/> design canvas and shows only the
	/// rectangle (x, y, w, h) of it, stretched to fill this panel (e.g. one screen of the 2000×2000 ui_consolesAtlas).
	/// </summary>
	public void SetViewport( float x, float y, float w, float h, float canvasW = 2000, float canvasH = 2000 )
	{
		_view = (x, y, w, h);
		_laidOut = default;
		_canvas.Style.Width = Px( canvasW );
		_canvas.Style.Height = Px( canvasH );
		_canvas.Style.TransformOriginX = Length.Percent( 0 );
		_canvas.Style.TransformOriginY = Length.Percent( 0 );
	}

	public override void Tick()
	{
		base.Tick();
		if ( _view is not { } v ) return;
		var size = Box.Rect.Size * ScaleFromScreen; // layout px
		if ( size.x <= 0 || size.y <= 0 || size == _laidOut ) return;
		_laidOut = size;
		float sx = size.x / v.W, sy = size.y / v.H;
		_canvas.Style.Left = Px( -v.X * sx );
		_canvas.Style.Top = Px( -v.Y * sy );
		var t = new PanelTransform();
		t.AddScale( new Vector3( sx, sy, 1 ) );
		_canvas.Style.Transform = t;
	}

	// ---------------------------------------------------------------- runtime binding API

	/// <summary>A widget's panel by UE name or scoped path ("umg_console/RichTextBlock_0"), or null.</summary>
	public Panel Find( string name ) => Get( name )?.Panel;

	/// <summary>The parsed UMG data behind a named widget, or null.</summary>
	public UmgWidget FindWidget( string name ) => Get( name )?.Widget;

	Node Get( string name ) => name is null ? null : _byPath.GetValueOrDefault( name ) ?? _byName.GetValueOrDefault( name );

	public void SetText( string name, string text )
	{
		if ( Get( name ) is not { } n ) return;
		text ??= "";
		switch ( n.Panel )
		{
			case Label l: if ( l.Text != text ) l.Text = text; break;
			case TextEntry e: if ( e.Text != text ) e.Text = text; break;
			default: if ( n.Widget.ClassName == "RichTextBlock" ) Rich( n, text ); break;
		}
	}

	/// <summary>UE rich text ("&lt;g&gt;ok&lt;/&gt; done") as coloured spans, styled by the widget's table or the palette.</summary>
	public void SetRichText( string name, string ueMarkup )
	{
		if ( Get( name ) is { } n ) Rich( n, ueMarkup ?? "" );
	}

	/// <param name="collapse">Collapsed (takes no space) when true, else Hidden (keeps its space).</param>
	public void SetVisible( string name, bool visible, bool collapse = true )
	{
		if ( Get( name ) is not { } n ) return;
		var original = n.Widget.Visibility is "Collapsed" or "Hidden" ? "Visible" : n.Widget.Visibility;
		n.Visibility = visible ? original : collapse ? "Collapsed" : "Hidden";
		ApplyVisibility( n );
	}

	/// <summary>Text colour for text widgets, fill for progress bars, else the brush tint (texture, outline or solid).</summary>
	public void SetColor( string name, Color color )
	{
		if ( Get( name ) is not { } n ) return;
		switch ( n.Panel )
		{
			case Label or TextEntry: n.Panel.Style.FontColor = color; return;
		}
		if ( n.Fill is not null && n.Widget.ClassName == "ProgressBar" ) { n.Fill.Style.BackgroundColor = color; n.Fill.Style.BackgroundTint = color; return; }
		if ( n.Widget.ClassName == "RichTextBlock" )
		{
			n.RichMarkup = null; // the next SetText restores the markup's own colours
			foreach ( var l in n.Content.Children.SelectMany( row => row.Children ).OfType<Label>() ) l.Style.FontColor = color;
			return;
		}
		var s = n.Panel.Style;
		switch ( n.Brush )
		{
			case BrushKind.Texture: s.BackgroundTint = color; break;
			case BrushKind.Outline:
				s.BorderLeftColor = s.BorderTopColor = s.BorderRightColor = s.BorderBottomColor = color;
				if ( n.SubLines is not null )
					foreach ( var line in n.SubLines ) line.Style.BackgroundColor = color;
				break;
			default: s.BackgroundColor = color; n.Brush = BrushKind.Solid; break;
		}
	}

	public void SetTexture( string name, Texture texture )
	{
		if ( Get( name ) is not { } n ) return;
		var target = n.Fill is not null && n.Widget.ClassName == "ProgressBar" ? n.Fill : n.Panel;
		ClearBrush( target );
		if ( texture is null ) { n.Brush = BrushKind.None; return; }
		target.Style.BackgroundImage = texture;
		target.Style.BackgroundSizeX = Length.Percent( 100 );
		target.Style.BackgroundSizeY = Length.Percent( 100 );
		target.Style.BackgroundTint ??= Color.White;
		if ( target == n.Panel ) n.Brush = BrushKind.Texture;
	}

	/// <summary>A pak texture by object path ("/Game/textures/ui/back").</summary>
	public void SetTexturePath( string name, string pakObjectPath ) => SetTexture( name, pakObjectPath is null ? null : _textures( pakObjectPath ) );

	/// <summary>Moves a CanvasPanelSlot widget in local design pixels (MarginLeft/MarginTop), avoiding parent-scale drift in PanelTransform.</summary>
	public void SetCanvasOffset( string name, float left, float top )
	{
		if ( Get( name ) is not { } n ) return;
		var s = n.Panel.Style;
		s.MarginLeft = Px( left );
		s.MarginTop = Px( top );
	}

	/// <summary>Replaces parts of the widget's render transform (translation px, angle degrees, scale); null keeps a part.</summary>
	public void SetTransform( string name, Vector2? offset = null, float? angleDeg = null, Vector2? scale = null )
	{
		if ( Get( name ) is not { } n ) return;
		if ( offset is { } o ) { n.TranslateX = o.x; n.TranslateY = o.y; }
		if ( angleDeg is { } a ) n.Angle = a;
		if ( scale is { } sc ) { n.ScaleX = sc.x; n.ScaleY = sc.y; }
		ApplyTransform( n );
	}

	/// <summary>ProgressBar percent, or a Slider's position between its min and max (0..1).</summary>
	public void SetProgress( string name, float fraction )
	{
		if ( Get( name ) is { Fill: not null } n ) Progress( n, Math.Clamp( fraction, 0, 1 ) );
	}

	public void SetSwitcherIndex( string name, int index )
	{
		if ( Get( name ) is not { Pages: { } pages } ) return;
		for ( var i = 0; i < pages.Count; i++ ) pages[i].Style.Display = i == index ? DisplayMode.Flex : DisplayMode.None;
	}

	public void OnClick( string name, Action handler )
	{
		if ( Get( name ) is not { } n || handler is null ) return;
		n.Interactive = true;
		ApplyVisibility( n );
		n.Panel.AddEventListener( "onclick", handler );
	}

	public void OnTextSubmit( string name, Action<string> handler )
	{
		if ( Get( name )?.Panel is TextEntry e && handler is not null ) e.AddEventListener( "onsubmit", () => handler( e.Text ) );
	}

	/// <summary>Removes a container's children (scroll lists, logs) and forgets the named widgets inside it.</summary>
	public void ClearChildren( string name )
	{
		if ( Get( name ) is not { } n ) return;
		Forget( n.Content );
		n.Content.DeleteChildren( true );
		n.RichMarkup = null;
	}

	/// <summary>Appends a text line to a container (scroll box, vertical box, rich text) in the widget's font.</summary>
	public Panel AddRow( string name, string text, Color? color = null, float fontSize = 18 )
	{
		if ( Get( name ) is not { } n ) return null;
		n.RichMarkup = null;
		var label = n.Content.AddChild( new Label() );
		label.Text = text ?? "";
		label.Style.FontSize = Px( fontSize );
		label.Style.FontColor = color ?? ToColor( (n.Widget.ClassName is "RichTextBlock" or "TextBlock" ? n.Widget.ColorAndOpacity : UmgColor.White).Multiply( n.Tint ) );
		label.Style.FontFamily = FontFamily( n.Widget.FontPath ?? Document?.All.FirstOrDefault( w => w.FontPath is not null )?.FontPath );
		label.Style.WhiteSpace = WhiteSpace.PreWrap;
		label.Style.FlexShrink = 0;
		return label;
	}

	// ---------------------------------------------------------------- tree building

	/// <param name="contentSized">The widget's size comes from its content (box slot, autosize canvas slot), as in Slate's desired size.</param>
	void Build( UmgWidget w, Node parent, string scope, int depth, UmgColor tint, bool hitTestable, bool contentSized )
	{
		var level = parent is null ? 0 : parent.Level + 1;
		var rect = parent is null ? _rootRect : SlotRect( w.Slot, parent.Rect );
		if ( _cull is { } cull && level <= CullLevels && Bounds( w.RenderTransform, rect ) is { } box
			&& (box.X >= cull.X + cull.W || box.X + box.W <= cull.X || box.Y >= cull.Y + cull.H || box.Y + box.H <= cull.Y) ) return;
		var panel = w.ClassName switch
		{
			"TextBlock" => new Label(),
			"EditableTextBox" or "MultiLineEditableTextBox" or "EditableText" or "MultiLineEditableText" => new TextEntry(),
			_ => new Panel(),
		};
		var n = new Node
		{
			Widget = w, Panel = panel, Content = panel, Path = scope.Length == 0 ? w.Name : $"{scope}/{w.Name}", Depth = depth, Tint = tint,
			Visibility = w.Visibility, TranslateX = w.RenderTransform.TranslationX, TranslateY = w.RenderTransform.TranslationY,
			Angle = w.RenderTransform.Angle, ScaleX = w.RenderTransform.ScaleX, ScaleY = w.RenderTransform.ScaleY,
			HitTestable = hitTestable && w.Visibility != "HitTestInvisible" && w.IsEnabled,
			Level = level, Rect = w.RenderTransform.IsIdentity ? rect : null,
		};
		n.Outer = Place( n, parent );
		Register( n );

		var s = panel.Style;
		s.Position ??= PositionMode.Relative;
		s.FlexDirection = FlexDirection.Column;
		if ( w.Clipping is "ClipToBounds" or "OnDemand" ) s.Overflow = OverflowMode.Hidden;
		if ( w.Slot is null ) s.FlexGrow = 1; // tree roots fill the user widget (or canvas) that hosts them
		var childTint = tint;
		var interactive = false;

		switch ( w.ClassName )
		{
			case "Image":
				// An Image without a cooked Brush still has UMG's default brush: no resource, drawn white × tint (dividers, fills)
				n.Brush = ApplyBrush( panel, w.Brush ?? WhiteBrush, w.ColorAndOpacity.Multiply( tint ), false, n );
				if ( w.Brush is { } b && contentSized )
				{
					s.MinWidth = Px( b.ImageSizeX );
					s.MinHeight = Px( b.ImageSizeY );
				}
				break;
			case "Border":
				n.Brush = ApplyBrush( panel, w.Brush, w.BackgroundColor.Multiply( tint ), false );
				Pad( s, w.Padding );
				childTint = w.ColorAndOpacity.Multiply( tint );
				break;
			case "Button":
				interactive = true;
				childTint = w.ColorAndOpacity.Multiply( tint );
				var buttonTint = w.BackgroundColor.Multiply( tint );
				n.Brush = ApplyBrush( panel, w.Normal, buttonTint, false );
				panel.AddEventListener( "onmouseover", () => ApplyBrush( panel, w.Hovered, buttonTint, false ) );
				panel.AddEventListener( "onmouseout", () => ApplyBrush( panel, w.Normal, buttonTint, false ) );
				panel.AddEventListener( "onmousedown", () => ApplyBrush( panel, w.Pressed, buttonTint, false ) );
				panel.AddEventListener( "onmouseup", () => ApplyBrush( panel, panel.HasHovered ? w.Hovered : w.Normal, buttonTint, false ) );
				break;
			case "CheckBox":
				interactive = true;
				n.Checked = w.IsChecked;
				n.Brush = ApplyBrush( panel, n.Checked ? w.Checked : w.Normal, tint, false );
				panel.AddEventListener( "onclick", () => { n.Checked = !n.Checked; ApplyBrush( panel, n.Checked ? w.Checked : w.Normal, tint, false ); } );
				if ( w.Normal is { } cb && contentSized ) { s.MinWidth = Px( cb.ImageSizeX ); s.MinHeight = Px( cb.ImageSizeY ); }
				break;
			case "TextBlock":
				((Label)panel).Text = w.Text ?? "";
				TextStyle( s, w, tint );
				break;
			case "RichTextBlock":
				n.RichStyles = w.RichStyles;
				Pad( s, w.TextMargin );
				Rich( n, w.Text ?? "" );
				break;
			case "EditableTextBox":
			case "MultiLineEditableTextBox":
			case "EditableText":
			case "MultiLineEditableText":
				interactive = !w.IsReadOnly;
				var entry = (TextEntry)panel;
				entry.Text = w.Text ?? "";
				entry.Placeholder = w.HintText ?? "";
				entry.Multiline = w.ClassName.StartsWith( "MultiLine" );
				if ( w.IsReadOnly ) entry.ReadOnly = true;
				TextStyle( s, w, tint );
				Pad( s, w.Padding );
				var entryBg = w.BackgroundColor.Multiply( tint );
				var entryFg = w.ColorAndOpacity.Multiply( tint );
				// Avoid invisible text when a UMG TextBox uses matching tint for border/box and foreground (e.g. ui_laptop search).
				if ( w.Brush is { Draws: true, ResourcePath: null } && MathF.Abs( entryBg.R - entryFg.R ) + MathF.Abs( entryBg.G - entryFg.G ) + MathF.Abs( entryBg.B - entryFg.B ) < .25f )
				{
					s.BackgroundColor = new Color( .04f, .04f, .04f, .92f );
					s.BorderLeftWidth = s.BorderTopWidth = s.BorderRightWidth = s.BorderBottomWidth = Px( 2 );
					s.BorderLeftColor = s.BorderTopColor = s.BorderRightColor = s.BorderBottomColor = ToColor( entryBg );
					n.Brush = BrushKind.Outline;
				}
				else n.Brush = ApplyBrush( panel, w.Brush, entryBg, false );
				break;
			case "ProgressBar":
				n.Brush = ApplyBrush( panel, w.Brush, tint, true );
				n.Fill = panel.AddChild( new Panel() );
				n.Fill.Style.Position = PositionMode.Absolute;
				ApplyBrush( n.Fill, w.FillImage, w.FillColor.Multiply( tint ), true );
				Progress( n, w.Percent );
				break;
			case "Slider":
				interactive = true;
				var vertical = w.Orientation == "Vertical";
				var bar = panel.AddChild( new Panel() );
				bar.Style.Position = PositionMode.Absolute;
				bar.Style.BackgroundColor = ToColor( w.BackgroundColor.Multiply( tint ) );
				if ( vertical ) { bar.Style.Left = Length.Percent( 50 ); bar.Style.MarginLeft = Px( -2 ); bar.Style.Width = Px( 4 ); bar.Style.Top = Px( 0 ); bar.Style.Bottom = Px( 0 ); }
				else { bar.Style.Top = Length.Percent( 50 ); bar.Style.MarginTop = Px( -2 ); bar.Style.Height = Px( 4 ); bar.Style.Left = Px( 0 ); bar.Style.Right = Px( 0 ); }
				n.Fill = panel.AddChild( new Panel() );
				n.Fill.Style.Position = PositionMode.Absolute;
				n.Fill.Style.Width = Px( vertical ? 16 : 8 );
				n.Fill.Style.Height = Px( vertical ? 8 : 16 );
				n.Fill.Style.BackgroundColor = ToColor( w.FillColor.Multiply( tint ) );
				Progress( n, w.MaxValue > w.MinValue ? (w.Value - w.MinValue) / (w.MaxValue - w.MinValue) : 0 );
				break;
			case "HorizontalBox":
				s.FlexDirection = FlexDirection.Row;
				break;
			case "CanvasPanel" when contentSized:
				ApplyDesiredCanvasSize( w, s, parent?.Widget?.ClassName, w.Slot );
				break;
			case "GridPanel":
			case "UniformGridPanel":
			case "WrapBox":
				// shortcut: grid rows/columns flow as a wrapping row; upgrade to CSS grid if a screen relies on spans
				s.FlexDirection = FlexDirection.Row;
				s.Set( "flex-wrap", "wrap" );
				break;
			case "ScrollBox":
				interactive = true;
				if ( w.Orientation == "Horizontal" ) { s.FlexDirection = FlexDirection.Row; s.OverflowX = OverflowMode.Scroll; }
				else s.OverflowY = OverflowMode.Scroll;
				break;
			case "WidgetSwitcher":
				n.Pages = new List<Panel>();
				break;
			case "SizeBox":
				if ( w.WidthOverride is { } wo ) s.Width = Px( wo );
				if ( w.HeightOverride is { } ho ) s.Height = Px( ho );
				if ( w.MinDesiredWidth is { } mw ) s.MinWidth = Px( mw );
				if ( w.MinDesiredHeight is { } mh ) s.MinHeight = Px( mh );
				break;
			case "Spacer":
				s.MinWidth = Px( w.SpacerX );
				s.MinHeight = Px( w.SpacerY );
				break;
			case "BackgroundBlur":
				if ( w.BlurStrength > 0 ) s.BackdropFilterBlur = Px( w.BlurStrength );
				break;
			case "ExpandableArea":
				n.Brush = ApplyBrush( panel, w.Brush, w.BackgroundColor.Multiply( tint ), false );
				break;
			case "RetainerBox":
				// e.g. ui_coordinates rettbox_space (instt_distort_coordinates): curved CRT glass edge darkening.
				if ( w.EffectMaterialPath?.Contains( "distort", StringComparison.OrdinalIgnoreCase ) == true )
					s.Set( "box-shadow", "inset 0px 0px 70px 14px rgba(0, 0, 0, 0.72)" );
				break;
			default:
				if ( w.IsUserWidget )
				{
					childTint = w.ColorAndOpacity.Multiply( tint );
					if ( contentSized ) ApplyDesiredCanvasSize( w, s, parent?.Widget?.ClassName, w.Slot );
				}
				break;
		}
		n.Interactive = interactive;

		var childScope = w.IsUserWidget ? n.Path : scope;
		foreach ( var c in w.Children )
		{
			var sized = c.Slot switch { null => contentSized, { Type: "CanvasPanelSlot" } cs => cs.AutoSize, _ => true };
			Build( c, n, childScope, depth + (w.IsUserWidget ? 1 : 0), childTint, n.HitTestable, sized );
		}

		if ( w.ClassName == "ExpandableArea" && n.Content.ChildrenCount > 1 )
		{
			var body = n.Content.Children.Last();
			Pad( body.Style, w.Padding );
			body.Style.Display = w.IsExpanded ? DisplayMode.Flex : DisplayMode.None;
			var header = n.Content.Children.First();
			header.Style.PointerEvents = PointerEvents.All;
			header.AddEventListener( "onclick", () => body.Style.Display = body.Style.Display == DisplayMode.None ? DisplayMode.Flex : DisplayMode.None );
		}
		if ( n.Pages is not null ) SetSwitcherIndex( n.Path, w.ActiveWidgetIndex );

		ApplyVisibility( n );
		ApplyTransform( n );
	}

	/// <summary>Adds the widget to its parent according to its slot; returns the panel that carries the slot.</summary>
	Panel Place( Node n, Node parentNode )
	{
		var w = n.Widget;
		var parent = parentNode?.Content ?? _canvas;
		var parentWidget = parentNode?.Widget;
		var slot = w.Slot;
		if ( slot is null || slot.Type == "NamedSlot" )
		{
			parent.AddChild( n.Panel );
			return n.Panel;
		}

		if ( slot.Type == "CanvasPanelSlot" )
		{
			parent.AddChild( n.Panel );
			var s = n.Panel.Style;
			s.Position = PositionMode.Absolute;
			// UE SConstraintCanvas: stretched axes inset by offsets; fixed axes at anchor + offset - alignment * size
			n.ShiftX = Axis( slot.AnchorMinX, slot.AnchorMaxX, slot.Offsets.Left, slot.Offsets.Right, slot.AlignX, slot.AutoSize,
				v => s.Left = v, v => s.Right = v, v => s.Width = v, v => s.MarginLeft = v, v => s.MarginRight = v );
			n.ShiftY = Axis( slot.AnchorMinY, slot.AnchorMaxY, slot.Offsets.Top, slot.Offsets.Bottom, slot.AlignY, slot.AutoSize,
				v => s.Top = v, v => s.Bottom = v, v => s.Height = v, v => s.MarginTop = v, v => s.MarginBottom = v );
			if ( slot.ZOrder != 0 ) s.ZIndex = slot.ZOrder;
			return n.Panel;
		}

		// Box-like slot: a wrapper carries padding, size rule and alignment (like Slate's slot boxes)
		var wrap = parent.AddChild( new Panel() );
		var ws = wrap.Style;
		ws.Position = PositionMode.Relative;
		ws.FlexDirection = FlexDirection.Column;
		Pad( ws, slot.Padding );
		switch ( parentWidget?.ClassName )
		{
			case "VerticalBox" or "HorizontalBox" or "StackBox":
				if ( slot.SizeRule == "Fill" ) { ws.FlexGrow = slot.SizeValue; ws.FlexShrink = 1; ws.FlexBasis = Px( 0 ); }
				else { ws.FlexGrow = 0; ws.FlexShrink = 0; }
				break;
			case "ScrollBox" or "GridPanel" or "UniformGridPanel" or "WrapBox":
				ws.FlexShrink = 0;
				break;
			case "Overlay":
				Fill( ws );
				break;
			default: // single-child containers fill their parent
				ws.FlexGrow = 1;
				break;
		}
		parentNode?.Pages?.Add( wrap );
		// A ScaleBox's default ScaleBoxSlot centers its child; layout containers (e.g. ui_laptop's canvas_supercanvas)
		// have 0x0 intrinsic size in Yoga unless stretched to fill the ScaleBox, collapsing the whole UI to a point.
		var fillScaleBox = parentWidget?.ClassName == "ScaleBox"
			&& (w.IsUserWidget || w.ClassName is "CanvasPanel" or "Overlay" or "WidgetSwitcher" or "Border" or "ScrollBox" or "HorizontalBox" or "VerticalBox");
		ws.JustifyContent = fillScaleBox ? Justify.FlexStart : slot.VAlign switch { "Center" => Justify.Center, "Bottom" => Justify.FlexEnd, _ => Justify.FlexStart };
		ws.AlignItems = fillScaleBox ? Align.Stretch : slot.HAlign switch { "Center" => Align.Center, "Right" => Align.FlexEnd, "Left" => Align.FlexStart, _ => Align.Stretch };
		// Only flex-grow the child inside wrap when wrap itself has a definite height (Fill slot or single-child host);
		// otherwise Yoga treats FlexGrow=1 inside an Auto-height VerticalBox row as flex-basis:0 and collapses the row.
		var autoVertical = parentWidget?.ClassName is "VerticalBox" or "StackBox" or "ScrollBox" && slot.SizeRule != "Fill";
		if ( (slot.VAlign == "Fill" || fillScaleBox) && !autoVertical ) n.Panel.Style.FlexGrow = 1;
		wrap.AddChild( n.Panel );
		return wrap;
	}

	/// <summary>
	/// Computes SConstraintCanvas desired size for a CanvasPanel (or a UserWidget wrapping a root CanvasPanel) so Auto
	/// slots in VerticalBox / HorizontalBox (e.g. stat rows, 24 dish slots, radar readouts) keep their true size in Yoga.
	/// </summary>
	static void ApplyDesiredCanvasSize( UmgWidget w, Styles s, string parentClass, UmgSlot slot )
	{
		// Single-child containers (RetainerBox, Border, Overlay) fill their host; never inflate them to overflowing child extents
		// (e.g. ui_coordinates rettbox_space -> canvas_space -> 11840x5920 canvas_spaceSigns).
		if ( parentClass is not ("VerticalBox" or "HorizontalBox" or "StackBox" or "ScrollBox") ) return;
		var canvas = w.ClassName == "CanvasPanel" ? w
			: w.IsUserWidget && w.Children.Count == 1 && w.Children[0].ClassName == "CanvasPanel" ? w.Children[0] : null;
		if ( canvas is null ) return;
		float dw = 0, dh = 0;
		foreach ( var c in canvas.Children )
		{
			if ( c.Slot is not { Type: "CanvasPanelSlot" } sl ) continue;
			if ( !sl.AutoSize )
			{
				if ( sl.AnchorMinX == sl.AnchorMaxX ) dw = Math.Max( dw, sl.Offsets.Right + (sl.AnchorMinX is 0 or 1 ? Math.Abs( sl.Offsets.Left ) : 0) );
				if ( sl.AnchorMinY == sl.AnchorMaxY ) dh = Math.Max( dh, sl.Offsets.Bottom + (sl.AnchorMinY is 0 or 1 ? Math.Abs( sl.Offsets.Top ) : 0) );
			}
			else if ( c.ClassName is "TextBlock" or "RichTextBlock" )
			{
				var text = c.Text ?? "";
				var lines = 1 + text.Count( ch => ch == '\n' );
				if ( c.AutoWrapText && text.Length > 34 ) lines = Math.Max( lines, (text.Length + 33) / 34 );
				var lineH = MathF.Ceiling( c.FontSize * 4f / 3f * 1.35f );
				dh = Math.Max( dh, lines * lineH + Math.Abs( sl.Offsets.Top ) + Math.Abs( sl.Offsets.Bottom ) + 4f );
			}
		}
		if ( dw > 0 )
		{
			s.MinWidth = Px( dw );
			if ( parentClass == "HorizontalBox" && slot?.SizeRule != "Fill" ) s.Width = Px( dw );
		}
		if ( dh > 0 )
		{
			s.MinHeight = Px( dh );
			if ( parentClass is "VerticalBox" or "StackBox" or "ScrollBox" && slot?.SizeRule != "Fill" ) s.Height = Px( dh );
		}
	}

	/// <summary>A canvas slot's rect inside its parent's rect (SConstraintCanvas arrange), or null when it depends on content.</summary>
	internal static (float X, float Y, float W, float H)? SlotRect( UmgSlot slot, (float X, float Y, float W, float H)? parent )
	{
		if ( parent is not { } p ) return null;
		if ( slot is null || slot.Type == "NamedSlot" ) return p;
		if ( slot.Type != "CanvasPanelSlot" || slot.AutoSize ) return null;
		static (float, float) Span( float origin, float size, float min, float max, float off0, float off1, float align ) => min < max
			? (origin + min * size + off0, origin + max * size - off1)
			: (origin + min * size + off0 - align * off1, origin + min * size + off0 - align * off1 + off1);
		var (x0, x1) = Span( p.X, p.W, slot.AnchorMinX, slot.AnchorMaxX, slot.Offsets.Left, slot.Offsets.Right, slot.AlignX );
		var (y0, y1) = Span( p.Y, p.H, slot.AnchorMinY, slot.AnchorMaxY, slot.Offsets.Top, slot.Offsets.Bottom, slot.AlignY );
		return (x0, y0, x1 - x0, y1 - y0);
	}

	/// <summary>Where a rect can draw after its render transform: the square around the pivot that holds it at any angle.</summary>
	internal static (float X, float Y, float W, float H)? Bounds( UmgTransform t, (float X, float Y, float W, float H)? rect )
	{
		if ( rect is not { } r || t.IsIdentity ) return rect;
		float px = r.X + t.PivotX * r.W + t.TranslationX, py = r.Y + t.PivotY * r.H + t.TranslationY;
		var radius = MathF.Sqrt( MathF.Pow( MathF.Max( t.PivotX, 1 - t.PivotX ) * r.W, 2 ) + MathF.Pow( MathF.Max( t.PivotY, 1 - t.PivotY ) * r.H, 2 ) )
			* MathF.Max( MathF.Abs( t.ScaleX ), MathF.Abs( t.ScaleY ) );
		return (px - radius, py - radius, radius * 2, radius * 2);
	}

	static float Axis( float min, float max, float off0, float off1, float align, bool auto,
		Action<Length?> start, Action<Length?> end, Action<Length?> size, Action<Length?> margin0, Action<Length?> margin1 )
	{
		start( Length.Percent( min * 100 ) );
		margin0( Px( off0 ) );
		if ( min < max )
		{
			end( Length.Percent( (1 - max) * 100 ) );
			margin1( Px( off1 ) );
			return 0;
		}
		if ( auto ) return -align; // size unknown until layout: shift by a fraction of the own size
		size( Px( Math.Max( 0, off1 ) ) );
		margin0( Px( off0 - align * off1 ) );
		return 0;
	}

	void Register( Node n )
	{
		_byPath.TryAdd( n.Path, n );
		if ( !_byName.TryGetValue( n.Widget.Name, out var old ) || old.Depth > n.Depth ) _byName[n.Widget.Name] = n;
	}

	void Forget( Panel container )
	{
		bool Inside( Panel p ) { for ( p = p?.Parent; p is not null; p = p.Parent ) if ( p == container ) return true; return false; }
		foreach ( var key in _byPath.Where( kv => Inside( kv.Value.Panel ) ).Select( kv => kv.Key ).ToList() )
		{
			_byPath.Remove( key );
			_panels.Remove( key );
		}
		foreach ( var key in _byName.Where( kv => Inside( kv.Value.Panel ) ).Select( kv => kv.Key ).ToList() )
		{
			_byName.Remove( key );
			_panels.Remove( key );
		}
	}

	void ApplyVisibility( Node n )
	{
		n.Outer.Style.Display = n.Visibility == "Collapsed" ? DisplayMode.None : DisplayMode.Flex;
		// mat_coordSpaceGrid is an emissive UI material shown at RenderOpacity .01; its CSS lines carry their own alpha.
		var opacity = n.Widget.Brush?.ResourceShortName == "mat_coordSpaceGrid" ? 1 : n.Widget.RenderOpacity;
		n.Panel.Style.Opacity = n.Visibility == "Hidden" ? 0 : opacity;
		var blocked = n.Visibility is "Hidden" or "HitTestInvisible" or "SelfHitTestInvisible" || !n.HitTestable;
		n.Panel.Style.PointerEvents = blocked ? PointerEvents.None : n.Interactive ? PointerEvents.All : null;
	}

	void ApplyTransform( Node n )
	{
		var rt = n.Widget.RenderTransform;
		var t = new PanelTransform();
		if ( n.ShiftX != 0 || n.ShiftY != 0 ) t.AddTranslate( Length.Percent( n.ShiftX * 100 ), Length.Percent( n.ShiftY * 100 ) );
		if ( n.TranslateX != 0 || n.TranslateY != 0 ) t.AddTranslate( Px( n.TranslateX ), Px( n.TranslateY ) );
		if ( n.Angle != 0 ) t.AddRotation( 0, 0, n.Angle );
		if ( n.ScaleX != 1 || n.ScaleY != 1 ) t.AddScale( new Vector3( n.ScaleX, n.ScaleY, 1 ) );
		// shortcut: RenderTransform shear is ignored (unused by VotV's computer screens)
		n.Panel.Style.Transform = t;
		n.Panel.Style.TransformOriginX = Length.Percent( rt.PivotX * 100 );
		n.Panel.Style.TransformOriginY = Length.Percent( rt.PivotY * 100 );
	}

	void Progress( Node n, float f )
	{
		var s = n.Fill.Style;
		var w = n.Widget;
		if ( w.ClassName == "Slider" )
		{
			if ( w.Orientation == "Vertical" ) { s.Left = Length.Percent( 50 ); s.MarginLeft = Px( -8 ); s.Top = Length.Percent( (1 - f) * 100 ); s.MarginTop = Px( -4 ); }
			else { s.Top = Length.Percent( 50 ); s.MarginTop = Px( -8 ); s.Left = Length.Percent( f * 100 ); s.MarginLeft = Px( -4 ); }
			return;
		}
		var pct = Length.Percent( f * 100 );
		var full = Length.Percent( 100 );
		switch ( w.BarFillType )
		{
			case "RightToLeft": s.Right = Px( 0 ); s.Top = Px( 0 ); s.Height = full; s.Width = pct; break;
			case "TopToBottom": s.Left = Px( 0 ); s.Top = Px( 0 ); s.Width = full; s.Height = pct; break;
			case "BottomToTop": s.Left = Px( 0 ); s.Bottom = Px( 0 ); s.Width = full; s.Height = pct; break;
			case "FillFromCenter": s.Left = Length.Percent( 50 - f * 50 ); s.Top = Px( 0 ); s.Height = full; s.Width = pct; break;
			default: s.Left = Px( 0 ); s.Top = Px( 0 ); s.Height = full; s.Width = pct; break;
		}
	}

	// ---------------------------------------------------------------- brushes and text

	/// <summary>
	/// Draws a Slate brush: pak texture (stretched or tiled) tinted by brush × widget colour; VotV's procedural square
	/// border materials as a CSS outline; no resource as a solid colour; other materials not at all (or solid when
	/// <paramref name="solidFallback"/>), leaving dynamic effects to <see cref="SetTexture"/>/<see cref="SetColor"/>.
	/// </summary>
	static Texture _greySky;

	/// <summary>
	/// mattT_space shows one channel of space2 as a flat grey. The curve is fitted to the real screen, whose sky sits
	/// between about 10 and 90 of 255 (5th to 95th percentile) with a median of 50.
	/// </summary>
	static Texture GreySky( Texture source )
	{
		if ( _greySky is { IsValid: true } ) return _greySky;
		try
		{
			var curve = new byte[256];
			for ( var i = 0; i < 256; i++ ) curve[i] = (byte)Math.Clamp( 10 + 80 * MathF.Pow( i / 134f, .35f ), 0, 255 );
			var pixels = source.GetPixels();
			for ( var i = 0; i < pixels.Length; i++ )
			{
				var v = curve[pixels[i].r];
				pixels[i] = new Color32( v, v, v, 255 );
			}
			return _greySky = Texture.Create( source.Width, source.Height ).WithData<Color32>( pixels ).WithMips().Finish();
		}
		catch ( Exception ) { return source; }
	}

	BrushKind ApplyBrush( Panel p, UmgBrush b, UmgColor tint, bool solidFallback, Node owner = null )
	{
		ClearBrush( p );
		if ( b is null || !b.Draws ) return BrushKind.None;
		var color = b.Tint.Multiply( tint );
		var s = p.Style;
		var name = b.ResourceShortName ?? "";
		// Base-material textures that need explicit tiling/alpha (space2 starfield on 11840×5920 sky, CRT grain).
		if ( name.Equals( "mattT_space", StringComparison.OrdinalIgnoreCase ) )
		{
			s.BackgroundColor = new Color( .006f, .01f, .018f, 1 );
			if ( b.TexturePath is not null && _textures( b.TexturePath ) is { } spaceTex )
			{
				// One sky image across the whole 11840×5920 canvas (the brush is 8192×4096, drawn stretched).
				s.BackgroundImage = GreySky( spaceTex );
				s.BackgroundTint = Color.White;
				s.BackgroundSizeX = Length.Percent( 100 );
				s.BackgroundSizeY = Length.Percent( 100 );
				return BrushKind.Texture;
			}
			return BrushKind.Solid;
		}
		if ( name.Equals( "mat_uiScreenNoise", StringComparison.OrdinalIgnoreCase ) )
		{
			if ( b.TexturePath is not null && _textures( b.TexturePath ) is { } noiseTex )
			{
				s.BackgroundImage = noiseTex;
				s.BackgroundTint = new Color( 1f, .54f, 0f, .018f );
				s.BackgroundSizeX = Px( 256 );
				s.BackgroundSizeY = Px( 256 );
				s.Set( "background-repeat", "repeat" );
				return BrushKind.Texture;
			}
			return BrushKind.None;
		}
		if ( name.Equals( "mat_radarPath", StringComparison.OrdinalIgnoreCase ) ) return BrushKind.None;
		if ( b.TexturePath is not null && _textures( b.TexturePath ) is { } texture )
		{
			s.BackgroundImage = texture;
			s.BackgroundTint = ToColor( color );
			if ( b.Tiling == "NoTile" ) { s.BackgroundSizeX = Length.Percent( 100 ); s.BackgroundSizeY = Length.Percent( 100 ); }
			else { s.BackgroundSizeX = Px( b.ImageSizeX ); s.BackgroundSizeY = Px( b.ImageSizeY ); s.Set( "background-repeat", "repeat" ); }
			return BrushKind.Texture;
		}
		if ( name.Contains( "squareBorder", StringComparison.OrdinalIgnoreCase ) || name.Contains( "squareCheckbox", StringComparison.OrdinalIgnoreCase )
			|| name.Contains( "multiborder", StringComparison.OrdinalIgnoreCase ) )
		{
			var width = Px( b.DrawAs == "Box" ? Math.Clamp( MathF.Round( b.ImageSizeX * b.Margin.Left / 4 ), 1, 3 ) : 2 );
			var borderColor = ToColor( color );
			s.BorderLeftWidth = s.BorderTopWidth = s.BorderRightWidth = s.BorderBottomWidth = width;
			s.BorderLeftColor = s.BorderTopColor = s.BorderRightColor = s.BorderBottomColor = borderColor;
			if ( name.EndsWith( "_check", StringComparison.OrdinalIgnoreCase ) || name.EndsWith( "_opaq", StringComparison.OrdinalIgnoreCase ) )
				s.BackgroundColor = ToColor( color.WithAlpha( color.A * (name.EndsWith( "_opaq", StringComparison.OrdinalIgnoreCase ) ? 1 : 0.6f) ) );
			// Read real count_x / count_y scalar parameters from inst_multiborder_* (falling back to "1xN" name).
			var cols = (int)MathF.Round( b.Scalar( "count_x", 1 ) );
			var rows = (int)MathF.Round( b.Scalar( "count_y", 1 ) );
			if ( rows <= 1 && name.IndexOf( "1x", StringComparison.OrdinalIgnoreCase ) is var xAt && xAt >= 0 && int.TryParse( name[(xAt + 2)..], out var parsed ) )
				rows = parsed;
			var lines = (rows > 1 || cols > 1) && owner is not null ? (owner.SubLines ??= new List<Panel>()) : null;
			for ( var r = 1; r < Math.Min( rows, 16 ); r++ )
			{
				var divider = p.AddChild( new Panel() );
				var ds = divider.Style;
				ds.Position = PositionMode.Absolute; ds.Left = Px( 0 ); ds.Right = Px( 0 );
				ds.Top = Length.Percent( r * 100f / rows ); ds.Height = Px( 2 );
				ds.BackgroundColor = borderColor; ds.PointerEvents = PointerEvents.None;
				lines?.Add( divider );
			}
			for ( var c = 1; c < Math.Min( cols, 16 ); c++ )
			{
				var divider = p.AddChild( new Panel() );
				var ds = divider.Style;
				ds.Position = PositionMode.Absolute; ds.Top = Px( 0 ); ds.Bottom = Px( 0 );
				ds.Left = Length.Percent( c * 100f / cols ); ds.Width = Px( 2 );
				ds.BackgroundColor = borderColor; ds.PointerEvents = PointerEvents.None;
				lines?.Add( divider );
			}
			return BrushKind.Outline;
		}
		// Coordinates triangle gradient edges: inst_triangleCoordEdge_RG/GB/BR/RW/GW/BW (mat_triangleCoord).
		if ( name.StartsWith( "inst_triangleCoordEdge_", StringComparison.OrdinalIgnoreCase ) )
		{
			var code = name["inst_triangleCoordEdge_".Length..].ToUpperInvariant();
			static float Hue( char ch ) => ch switch { 'R' => 0, 'G' => 1 / 3f, _ => 2 / 3f };
			if ( code.Length >= 2 )
			{
				// The whole ramp; the coordinates screen redraws it as the ping reveals the line (VotvScreens.Edge).
				var white = code[1] == 'W';
				var hueA = Hue( code[0] );
				s.Set( "background", VotvScreens.EdgeGradient( white ? hueA : hueA + .07f, white ? hueA : hueA + 1 / 6f, white ? 0 : 1, 1 ) );
				return BrushKind.Solid;
			}
		}
		if ( name.Equals( "inst_triangle", StringComparison.OrdinalIgnoreCase ) )
		{
			s.BackgroundColor = new Color( 1f, .54f, 0f, .08f );
			return BrushKind.Solid;
		}
		if ( name.StartsWith( "mat_pingWave", StringComparison.OrdinalIgnoreCase ) )
		{
			s.BorderTopLeftRadius = s.BorderTopRightRadius = s.BorderBottomLeftRadius = s.BorderBottomRightRadius = Length.Percent( 50 );
			s.BorderLeftWidth = s.BorderTopWidth = s.BorderRightWidth = s.BorderBottomWidth = Px( 2 );
			s.BorderLeftColor = s.BorderTopColor = s.BorderRightColor = s.BorderBottomColor = new Color( 1f, .62f, .1f, .85f );
			s.BackgroundColor = new Color( 1f, .54f, 0f, .12f );
			return BrushKind.Outline;
		}
		if ( name.Equals( "mat_coordSpaceGrid", StringComparison.OrdinalIgnoreCase ) )
		{
			// Measured on the real screen (the material's own numbers are compiled away): white square cells of about
			// 560 px, each split in ten, with a major line 82 px right of and 38 px below the sky's centre.
			static void Line( Panel parent, bool vertical, float at, Color color )
			{
				var line = parent.AddChild( new Panel() ).Style;
				line.Position = PositionMode.Absolute;
				line.BackgroundColor = color;
				line.PointerEvents = PointerEvents.None;
				if ( vertical ) { line.Left = Px( at ); line.Top = Px( 0 ); line.Bottom = Px( 0 ); line.Width = Px( 3 ); }
				else { line.Top = Px( at ); line.Left = Px( 0 ); line.Right = Px( 0 ); line.Height = Px( 3 ); }
			}
			Color major = new( 1, 1, 1, .13f ), minor = new( 1, 1, 1, .02f );
			for ( var n = -107; n <= 104; n++ ) Line( p, true, 6002 + n * 56, n % 10 == 0 ? major : minor );
			for ( var n = -53; n <= 52; n++ ) Line( p, false, 2998 + n * 56, n % 10 == 0 ? major : minor );
			return BrushKind.Outline;
		}
		if ( name.Contains( "coordLine", StringComparison.OrdinalIgnoreCase ) )
		{
			// inst_coordLine_X (mat_coordLineGrid, height=370): transparent ruler with crisp graduation ticks along the axis.
			var tickColor = new Color( 1f, .54f, 0f, .55f );
			for ( var i = 1; i < 24; i++ )
			{
				var major = i % 4 == 0;
				var tick = p.AddChild( new Panel() ).Style;
				tick.Position = PositionMode.Absolute;
				tick.Top = Length.Percent( i * 100f / 24f );
				tick.Left = Length.Percent( major ? 22f : 36f );
				tick.Right = Length.Percent( major ? 22f : 36f );
				tick.Height = Px( major ? 3 : 2 );
				tick.BackgroundColor = tickColor;
				tick.PointerEvents = PointerEvents.None;
			}
			return BrushKind.Outline;
		}
		if ( name.Equals( "inst_radar", StringComparison.OrdinalIgnoreCase ) )
		{
			// Real mat_radar parameters: amount_ang=12 radial spokes, amount_dist=32 distance rings.
			var spokes = Math.Clamp( (int)MathF.Round( b.Scalar( "amount_ang", 12 ) ), 4, 24 );
			var distRings = Math.Clamp( (int)MathF.Round( b.Scalar( "amount_dist", 32 ) ) / 4, 4, 12 );
			var ringColor = new Color( 1f, .54f, 0f, .34f );
			var majorRing = new Color( 1f, .54f, 0f, .52f );
			for ( var i = 1; i <= distRings; i++ )
			{
				var frac = i * 98f / distRings;
				var ring = p.AddChild( new Panel() ).Style;
				ring.Position = PositionMode.Absolute;
				var inset = (100f - frac) * 0.5f;
				ring.Left = ring.Top = Length.Percent( inset );
				ring.Width = ring.Height = Length.Percent( frac );
				ring.BorderTopLeftRadius = ring.BorderTopRightRadius = ring.BorderBottomLeftRadius = ring.BorderBottomRightRadius = Length.Percent( 50 );
				ring.BorderLeftWidth = ring.BorderTopWidth = ring.BorderRightWidth = ring.BorderBottomWidth = Px( i % 2 == 0 ? 2 : 1 );
				ring.BorderLeftColor = ring.BorderTopColor = ring.BorderRightColor = ring.BorderBottomColor = i % 2 == 0 ? majorRing : ringColor;
				ring.PointerEvents = PointerEvents.None;
			}
			for ( var a = 0; a < spokes / 2; a++ )
			{
				var line = p.AddChild( new Panel() ).Style;
				line.Position = PositionMode.Absolute;
				line.Left = Px( 0 ); line.Right = Px( 0 );
				line.Top = Length.Percent( 50 ); line.Height = Px( a % 3 == 0 ? 2 : 1 );
				line.BackgroundColor = a % 3 == 0 ? majorRing : ringColor;
				line.PointerEvents = PointerEvents.None;
				var rot = new PanelTransform();
				rot.AddRotation( 0, 0, a * 180f / (spokes / 2f) );
				line.Transform = rot;
			}
			return BrushKind.Outline;
		}
		if ( name.Equals( "mat_radarCut", StringComparison.OrdinalIgnoreCase ) )
		{
			s.BorderTopLeftRadius = s.BorderTopRightRadius = s.BorderBottomLeftRadius = s.BorderBottomRightRadius = Length.Percent( 50 );
			s.BorderLeftWidth = s.BorderTopWidth = s.BorderRightWidth = s.BorderBottomWidth = Px( 4 );
			s.BorderLeftColor = s.BorderTopColor = s.BorderRightColor = s.BorderBottomColor = new Color( 1f, .54f, 0f, .65f );
			s.Set( "box-shadow", "0px 0px 0px 90px #000000, inset 0px 0px 28px 8px rgba(0, 0, 0, 0.78)" );
			return BrushKind.Outline;
		}
		if ( name.Contains( "analogDS_bar", StringComparison.OrdinalIgnoreCase ) || name.Contains( "levelBar", StringComparison.OrdinalIgnoreCase )
			|| name.Contains( "droneBar", StringComparison.OrdinalIgnoreCase ) || name.Equals( "mat_progressBar", StringComparison.OrdinalIgnoreCase ) )
		{
			s.BackgroundColor = new Color( .08f, .04f, 0f, .85f );
			s.BorderLeftWidth = s.BorderTopWidth = s.BorderRightWidth = s.BorderBottomWidth = Px( 1 );
			s.BorderLeftColor = s.BorderTopColor = s.BorderRightColor = s.BorderBottomColor = new Color( 1f, .54f, 0f, .35f );
			return BrushKind.Outline;
		}
		if ( b.ResourcePath is null || solidFallback )
		{
			// Unset resource draws white × tint; engine Slate images (Button.png, TextBox.png) approximated by their mean grey
			var engine = b.ResourcePath is null && b.ResourceName is { } rn && rn.Contains( "/Slate/" ) && !rn.Contains( "TextBox" );
			s.BackgroundColor = ToColor( engine ? color.Multiply( new UmgColor( 0.45f, 0.45f, 0.45f, 1 ) ) : color );
			return BrushKind.Solid;
		}
		return BrushKind.None;
	}

	static readonly UmgBrush WhiteBrush = new();

	static void ClearBrush( Panel p )
	{
		var s = p.Style;
		s.BackgroundImage = null;
		s.BackgroundTint = null;
		s.BackgroundColor = null;
		s.BorderLeftWidth = s.BorderTopWidth = s.BorderRightWidth = s.BorderBottomWidth = null;
	}

	static void TextStyle( Styles s, UmgWidget w, UmgColor tint )
	{
		s.FontSize = Px( w.FontSize * 4 / 3 ); // Slate font sizes are points at 96 DPI
		s.FontColor = ToColor( w.ColorAndOpacity.Multiply( tint ) );
		s.FontFamily = FontFamily( w.FontPath );
		s.TextAlign = w.Justification switch { "Center" => TextAlign.Center, "Right" => TextAlign.Right, _ => TextAlign.Left };
		s.WhiteSpace = w.AutoWrapText ? WhiteSpace.PreWrap : WhiteSpace.Pre;
		Pad( s, w.TextMargin );
		if ( w.ShadowColor.A > 0 )
			s.Set( "text-shadow", $"{w.ShadowOffsetX}px {w.ShadowOffsetY}px 0px {Css( w.ShadowColor.Multiply( tint ) )}" );
	}

	/// <summary>VotV's .ufont files are extracted locally into Assets/fonts/*.ttf on mount; falls back to system fonts when absent.</summary>
	internal static string TerminalFont => VotvMount.HasFont( "FSEX300.ttf" ) ? "Fixedsys Excelsior 3.01" : "Consolas";

	internal static string FontFamily( string fontPath )
	{
		if ( fontPath is null ) return TerminalFont;
		if ( fontPath.Contains( "analogue", StringComparison.OrdinalIgnoreCase ) || fontPath.Contains( "taximeter", StringComparison.OrdinalIgnoreCase ) )
			return VotvMount.HasFont( "taximeter.ttf" ) ? "taxi meter" : "Consolas";
		if ( fontPath.Contains( "font_ui", StringComparison.OrdinalIgnoreCase ) || fontPath.Contains( "ShareTechMono", StringComparison.OrdinalIgnoreCase ) )
			return VotvMount.HasFont( "ShareTechMono-Regular.ttf" ) ? "Share Tech Mono" : "Consolas";
		if ( fontPath.Contains( "note", StringComparison.OrdinalIgnoreCase ) )
			return VotvMount.HasFont( "Note_this.ttf" ) ? "Note this" : "Roboto";
		if ( fontPath.Contains( "gmt", StringComparison.OrdinalIgnoreCase ) )
			return VotvMount.HasFont( "gmt.ttf" ) ? "Greenwich Mean" : "Consolas";
		if ( fontPath.Contains( "scanline", StringComparison.OrdinalIgnoreCase ) )
			return VotvMount.HasFont( "Scanline.ttf" ) ? "Scanline" : "Consolas";
		if ( fontPath.Contains( "terminal", StringComparison.OrdinalIgnoreCase ) || fontPath.Contains( "FSEX300", StringComparison.OrdinalIgnoreCase ) )
			return TerminalFont;
		return "Roboto";
	}

	/// <summary>Adds VotV's mat_tvScreen CRT edge vignette while keeping dark CRT glass pure black (no additive color wash).</summary>
	public static void AddCrtOverlay( Panel root )
	{
		// Note: CSS BackgroundImage uses alpha blend (not multiply), so layering bright tex_rgbPixel / tex_hugeNoise
		// over black glass turns pure black into muddy brown/green. Keep the center black and frame with a crisp CRT bezel vignette.
		var overlay = root.AddChild( new Panel() );
		var s = overlay.Style;
		Fill( s );
		s.PointerEvents = PointerEvents.None;
		s.ZIndex = 900;
		// No coloured rim: the real desk screens show none (build/verification/coord-real/real-idle.png).
		s.Set( "box-shadow", "inset 0px 0px 42px 8px rgba(0, 0, 0, 0.86)" );
	}

	void Rich( Node n, string markup )
	{
		// Screens refresh every row each time; identical markup keeps its labels instead of rebuilding them.
		if ( n.RichMarkup == markup ) return;
		n.RichMarkup = markup;
		var w = n.Widget;
		// Rich rows are plain labels, never registered widgets, so there is nothing to Forget.
		n.Content.DeleteChildren( true );
		var baseColor = w.ColorAndOpacity;
		foreach ( var line in markup.Replace( "\r", "" ).Split( '\n' ) )
		{
			var row = n.Content.AddChild( new Panel() );
			row.Style.FlexDirection = FlexDirection.Row;
			row.Style.FlexShrink = 0;
			if ( w.AutoWrapText ) row.Style.Set( "flex-wrap", "wrap" );
			row.Style.JustifyContent = w.Justification switch { "Center" => Justify.Center, "Right" => Justify.FlexEnd, _ => Justify.FlexStart };
			if ( line.Length == 0 ) Span( n, row, " ", null );
			foreach ( var (tag, text) in ParseRich( line ) ) Span( n, row, text, tag );
		}

		void Span( Node node, Panel row, string text, string tag )
		{
			var style = tag is null ? null : node.RichStyles?.GetValueOrDefault( tag );
			var color = tag is not null && _palette is not null && _palette.TryGetValue( tag, out var pc ) ? pc : style?.Color ?? baseColor;
			var label = row.AddChild( new Label() );
			label.Text = text;
			label.Style.FontSize = Px( (style?.Size ?? w.FontSize) * 4 / 3 );
			label.Style.FontColor = ToColor( color.Multiply( node.Tint ) );
			label.Style.FontFamily = FontFamily( style?.FontPath ?? w.FontPath );
			label.Style.WhiteSpace = w.AutoWrapText ? WhiteSpace.PreWrap : WhiteSpace.Pre;
		}
	}

	/// <summary>Splits one line of UE rich text into (tag or null, text) runs; "&lt;img .../&gt;" decorators are dropped.</summary>
	internal static List<(string Tag, string Text)> ParseRich( string line )
	{
		var runs = new List<(string, string)>();
		var at = 0;
		while ( at < line.Length )
		{
			var open = line.IndexOf( '<', at );
			var close = open < 0 ? -1 : line.IndexOf( '>', open );
			if ( close < 0 ) { runs.Add( (null, line[at..]) ); break; }
			if ( open > at ) runs.Add( (null, line[at..open]) );
			var tag = line[(open + 1)..close];
			if ( tag.EndsWith( '/' ) || tag == "/" ) { at = close + 1; continue; } // self-closing decorator or stray "</>"
			var end = line.IndexOf( "</>", close, StringComparison.Ordinal );
			var text = end < 0 ? line[(close + 1)..] : line[(close + 1)..end];
			runs.Add( (tag.Split( ' ' )[0], text) );
			at = end < 0 ? line.Length : end + 3;
		}
		return runs;
	}

	// ---------------------------------------------------------------- helpers

	static Length? Px( float v ) => Length.Pixels( v );

	static void Fill( Styles s )
	{
		s.Position = PositionMode.Absolute;
		s.Left = Px( 0 );
		s.Top = Px( 0 );
		s.Right = Px( 0 );
		s.Bottom = Px( 0 );
	}

	static void Pad( Styles s, UmgMargin m )
	{
		if ( m == default ) return;
		s.PaddingLeft = Px( m.Left );
		s.PaddingTop = Px( m.Top );
		s.PaddingRight = Px( m.Right );
		s.PaddingBottom = Px( m.Bottom );
	}

	/// <summary>UE linear colour → s&amp;box UI colour (gamma-encoded like Slate's output, so CRT ambers stay saturated).</summary>
	public static Color ToColor( UmgColor c )
	{
		var (r, g, b, a) = c.Srgb;
		return new Color( r, g, b, a );
	}

	static string Css( UmgColor c )
	{
		var (r, g, b, a) = c.Srgb;
		return $"rgba({(int)(r * 255)},{(int)(g * 255)},{(int)(b * 255)},{a:0.###})";
	}
}
