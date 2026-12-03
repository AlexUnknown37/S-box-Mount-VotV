using System;
using System.Collections.Generic;
using System.Linq;

namespace Votv.Unreal;

/// <summary>A UE FLinearColor (linear RGB, linear alpha).</summary>
public readonly record struct UmgColor( float R, float G, float B, float A )
{
	public static readonly UmgColor White = new( 1, 1, 1, 1 );
	public static readonly UmgColor Black = new( 0, 0, 0, 1 );

	public UmgColor Multiply( UmgColor o ) => new( R * o.R, G * o.G, B * o.B, A * o.A );
	public UmgColor WithAlpha( float a ) => new( R, G, B, a );

	/// <summary>Gamma-encoded components (alpha stays linear), as FLinearColor::ToFColor(true) does it.</summary>
	public (float R, float G, float B, float A) Srgb => (Encode( R ), Encode( G ), Encode( B ), Math.Clamp( A, 0, 1 ));

	/// <summary>"RRGGBB", or "AARRGGBB" when not opaque: the same string CUE4Parse dumps print, so tests can compare.</summary>
	public string Hex
	{
		get
		{
			static int B8( float v ) => (int)MathF.Floor( v * 255.999f );
			var (r, g, b, a) = Srgb;
			var rgb = $"{B8( r ):X2}{B8( g ):X2}{B8( b ):X2}";
			return B8( a ) == 255 ? rgb : $"{B8( a ):X2}{rgb}";
		}
	}

	static float Encode( float v )
	{
		v = Math.Clamp( v, 0, 1 );
		return v <= 0.0031308f ? v * 12.92f : MathF.Pow( v, 1f / 2.4f ) * 1.055f - 0.055f;
	}
}

public readonly record struct UmgMargin( float Left, float Top, float Right, float Bottom )
{
	public static UmgMargin All( float v ) => new( v, v, v, v );
}

/// <summary>An FSlateBrush. <see cref="TexturePath"/> is the texture to draw (the brush's own, or its material instance's).</summary>
public sealed class UmgBrush
{
	/// <summary>Object path of ResourceObject, e.g. "/Game/textures/ui/back", or null.</summary>
	public string ResourcePath { get; internal set; }
	/// <summary>Texture2D, MaterialInstanceConstant, Material, ...</summary>
	public string ResourceClass { get; internal set; }
	/// <summary>A drawable texture object path, or null (procedural material, engine slate image, or no image).</summary>
	public string TexturePath { get; internal set; }
	/// <summary>Loose engine Slate image (ResourceName), e.g. "../../../Engine/Content/Slate/Common/Button.png".</summary>
	public string ResourceName { get; internal set; }
	public UmgColor Tint { get; internal set; } = UmgColor.White;
	/// <summary>Image, Box, Border or NoDrawType.</summary>
	public string DrawAs { get; internal set; } = "Image";
	/// <summary>NoTile, Horizontal, Vertical, Both.</summary>
	public string Tiling { get; internal set; } = "NoTile";
	public float ImageSizeX { get; internal set; } = 32;
	public float ImageSizeY { get; internal set; } = 32;
	public UmgMargin Margin { get; internal set; }
	/// <summary>Scalar/vector parameters read from a MaterialInstanceConstant brush (e.g. count_y, res, amount_ang).</summary>
	public IReadOnlyDictionary<string, float> Scalars { get; internal set; }
	public IReadOnlyDictionary<string, UmgColor> Vectors { get; internal set; }

	public float Scalar( string name, float fallback ) => Scalars is not null && Scalars.TryGetValue( name, out var v ) ? v : fallback;

	public bool Draws => DrawAs != "NoDrawType";
	/// <summary>Material/texture name without its folder, e.g. "inst_squareBorder_4".</summary>
	public string ResourceShortName => ResourcePath?[(ResourcePath.LastIndexOf( '/' ) + 1)..];
}

/// <summary>FWidgetTransform plus RenderTransformPivot.</summary>
public sealed class UmgTransform
{
	public float TranslationX { get; internal set; }
	public float TranslationY { get; internal set; }
	public float ScaleX { get; internal set; } = 1;
	public float ScaleY { get; internal set; } = 1;
	public float ShearX { get; internal set; }
	public float ShearY { get; internal set; }
	public float Angle { get; internal set; }
	public float PivotX { get; internal set; } = 0.5f;
	public float PivotY { get; internal set; } = 0.5f;

	public bool IsIdentity => TranslationX == 0 && TranslationY == 0 && ScaleX == 1 && ScaleY == 1 && Angle == 0 && ShearX == 0 && ShearY == 0;
}

/// <summary>A panel slot: where a child sits in its parent. Fields not used by <see cref="Type"/> keep their defaults.</summary>
public sealed class UmgSlot
{
	/// <summary>CanvasPanelSlot, VerticalBoxSlot, HorizontalBoxSlot, ScrollBoxSlot, ButtonSlot, ... or "NamedSlot" (ExpandableArea header/body).</summary>
	public string Type { get; internal set; }

	// CanvasPanelSlot (UCanvasPanelSlot defaults: offsets 0,0,100,30)
	public float AnchorMinX { get; internal set; }
	public float AnchorMinY { get; internal set; }
	public float AnchorMaxX { get; internal set; }
	public float AnchorMaxY { get; internal set; }
	public UmgMargin Offsets { get; internal set; } = new( 0, 0, 100, 30 );
	public float AlignX { get; internal set; }
	public float AlignY { get; internal set; }
	public bool AutoSize { get; internal set; }
	public int ZOrder { get; internal set; }

	// Box-like slots
	public UmgMargin Padding { get; internal set; }
	/// <summary>"Auto" or "Fill".</summary>
	public string SizeRule { get; internal set; } = "Auto";
	public float SizeValue { get; internal set; } = 1;
	/// <summary>Fill, Left, Center, Right.</summary>
	public string HAlign { get; internal set; } = "Fill";
	/// <summary>Fill, Top, Center, Bottom.</summary>
	public string VAlign { get; internal set; } = "Fill";

	// GridSlot
	public int Row { get; internal set; }
	public int Column { get; internal set; }
	public int RowSpan { get; internal set; } = 1;
	public int ColumnSpan { get; internal set; } = 1;

	/// <summary>"Header" or "Body" for ExpandableArea content.</summary>
	public string NamedSlot { get; internal set; }

	public bool StretchX => AnchorMinX < AnchorMaxX;
	public bool StretchY => AnchorMinY < AnchorMaxY;
}

/// <summary>One widget of a WidgetTree. Fields that don't apply to <see cref="ClassName"/> keep their UE defaults.</summary>
public sealed class UmgWidget
{
	/// <summary>The UE object name, e.g. "text_det", "umg_console", "Image_6".</summary>
	public string Name { get; internal set; }
	/// <summary>UMG class (CanvasPanel, TextBlock, ...) or the Blueprint class of a nested user widget ("ui_console_C").</summary>
	public string ClassName { get; internal set; }
	/// <summary>Pak path of the nested WidgetBlueprint for user widget instances, else null.</summary>
	public string UserWidgetPath { get; internal set; }
	/// <summary>Set for nested user widgets: the instance's own properties (designer-exposed variables like price, index).</summary>
	public bool IsUserWidget => UserWidgetPath is not null;
	public bool IsVariable { get; internal set; }

	public UmgSlot Slot { get; internal set; }
	public List<UmgWidget> Children { get; } = new();

	/// <summary>Visible, Collapsed, Hidden, HitTestInvisible, SelfHitTestInvisible.</summary>
	public string Visibility { get; internal set; } = "Visible";
	public float RenderOpacity { get; internal set; } = 1;
	public bool IsEnabled { get; internal set; } = true;
	public UmgTransform RenderTransform { get; internal set; } = new();
	/// <summary>Inherit, ClipToBounds, ...</summary>
	public string Clipping { get; internal set; } = "Inherit";

	// Visuals
	/// <summary>Image.Brush, Border.Background, ProgressBar background, ScrollBox/ExpandableArea border.</summary>
	public UmgBrush Brush { get; internal set; }
	/// <summary>Image/Button ColorAndOpacity, TextBlock text colour, Border ContentColorAndOpacity.</summary>
	public UmgColor ColorAndOpacity { get; internal set; } = UmgColor.White;
	/// <summary>Button BackgroundColor, Border BrushColor.</summary>
	public UmgColor BackgroundColor { get; internal set; } = UmgColor.White;
	/// <summary>Button (Normal/Hovered/Pressed) and CheckBox (Unchecked/Checked) styles.</summary>
	public UmgBrush Normal { get; internal set; }
	public UmgBrush Hovered { get; internal set; }
	public UmgBrush Pressed { get; internal set; }
	public UmgBrush Checked { get; internal set; }
	/// <summary>Border/ExpandableArea content padding.</summary>
	public UmgMargin Padding { get; internal set; }

	// Text
	public string Text { get; internal set; }
	public string HintText { get; internal set; }
	/// <summary>Slate font size in points (pixels = points * 4/3).</summary>
	public float FontSize { get; internal set; } = 24;
	/// <summary>Font object path, e.g. "/Game/main/fonts/font_terminal", or null for Roboto.</summary>
	public string FontPath { get; internal set; }
	/// <summary>Left, Center, Right.</summary>
	public string Justification { get; internal set; } = "Left";
	public bool AutoWrapText { get; internal set; }
	public UmgColor ShadowColor { get; internal set; } = new( 0, 0, 0, 0 );
	public float ShadowOffsetX { get; internal set; } = 1;
	public float ShadowOffsetY { get; internal set; } = 1;
	public UmgMargin TextMargin { get; internal set; }
	public float LineHeight { get; internal set; } = 1;
	public bool IsReadOnly { get; internal set; }
	/// <summary>RichTextBlock style table (pak path), and its rows by tag.</summary>
	public string TextStyleSet { get; internal set; }
	public IReadOnlyDictionary<string, UmgTextStyle> RichStyles { get; internal set; }

	// Specific widgets
	public int ActiveWidgetIndex { get; internal set; }
	public float Percent { get; internal set; }
	/// <summary>LeftToRight, RightToLeft, FillFromCenter, TopToBottom, BottomToTop.</summary>
	public string BarFillType { get; internal set; } = "LeftToRight";
	public UmgColor FillColor { get; internal set; } = UmgColor.White;
	public UmgBrush FillImage { get; internal set; }
	public float Value { get; internal set; }
	public float MinValue { get; internal set; }
	public float MaxValue { get; internal set; } = 1;
	/// <summary>Horizontal or Vertical (Slider, ScrollBox, StackBox).</summary>
	public string Orientation { get; internal set; }
	public float? WidthOverride { get; internal set; }
	public float? HeightOverride { get; internal set; }
	public float? MinDesiredWidth { get; internal set; }
	public float? MinDesiredHeight { get; internal set; }
	public float SpacerX { get; internal set; } = 1;
	public float SpacerY { get; internal set; } = 1;
	public bool IsChecked { get; internal set; }
	public bool IsExpanded { get; internal set; }
	public float BlurStrength { get; internal set; }
	/// <summary>RetainerBox.EffectMaterial object path (e.g. instt_distort_coordinates), or null.</summary>
	public string EffectMaterialPath { get; internal set; }

	/// <summary>Every tagged property of the export (ObjectRefs unresolved) and its FText values, for anything not mapped above.</summary>
	public PropertyBag Raw { get; internal set; }
	public IReadOnlyDictionary<string, string> Texts { get; internal set; }

	public IEnumerable<UmgWidget> DescendantsAndSelf()
	{
		yield return this;
		foreach ( var c in Children )
			foreach ( var d in c.DescendantsAndSelf() ) yield return d;
	}

	public override string ToString() => $"{ClassName} {Name}";
}

/// <summary>One RichTextStyleRow: text colour, size (points) and font.</summary>
public sealed record UmgTextStyle( UmgColor Color, float Size, string FontPath );

/// <summary>A parsed WidgetBlueprint: its WidgetTree with nested user widgets expanded in place.</summary>
public sealed class UmgDocument
{
	public string PakPath { get; internal set; }
	/// <summary>The generated class, e.g. "ui_console_C".</summary>
	public string ClassName { get; internal set; }
	public UmgWidget Root { get; internal set; }
	public List<string> Warnings { get; } = new();

	public IEnumerable<UmgWidget> All => Root?.DescendantsAndSelf() ?? Enumerable.Empty<UmgWidget>();
	/// <summary>The first widget with this UE name (outer document first, then nested user widgets), or null.</summary>
	public UmgWidget Find( string name ) => All.FirstOrDefault( w => w.Name == name );
}

/// <summary>
/// Reads UE 4.27 WidgetBlueprints (UMG WidgetTrees) from the pak. Engine-free so tools/probe can check it. Cooked
/// properties are deltas against each class's defaults, so every field starts at the UMG constructor default.
/// </summary>
public static class UmgReader
{
	public const int MaxDepth = 6;
	public const string ConsoleTextTable = "VotV/Content/main/datatables/list_consoleText";

	sealed record MatInfo( string TexturePath, Dictionary<string, float> Scalars, Dictionary<string, UmgColor> Vectors );

	sealed class PakCache
	{
		public readonly Dictionary<string, UmgDocument> Documents = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, MatInfo> Materials = new( StringComparer.OrdinalIgnoreCase );
		public readonly Dictionary<string, Dictionary<string, UmgTextStyle>> Styles = new( StringComparer.OrdinalIgnoreCase );
		public readonly HashSet<string> Reading = new( StringComparer.OrdinalIgnoreCase );
	}

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UnrealPak, PakCache> Caches = new();

	/// <summary>
	/// A WidgetBlueprint by pak path ("VotV/Content/umg/ui_console") or object path ("/Game/umg/ui_console"), cached per
	/// pak. Nested user widgets are expanded up to <see cref="MaxDepth"/>; problems land in <see cref="UmgDocument.Warnings"/>.
	/// </summary>
	public static UmgDocument Read( UnrealPak pak, string path ) => Read( pak, path, 0 );

	static UmgDocument Read( UnrealPak pak, string path, int depth )
	{
		var cache = Caches.GetValue( pak, _ => new PakCache() );
		path = ToPakPath( path );
		lock ( cache ) // Monitor is reentrant, so nested reads on this thread share the lock
		{
			if ( cache.Documents.TryGetValue( path, out var doc ) ) return doc;
			if ( depth > MaxDepth || !cache.Reading.Add( path ) ) return null;
			try
			{
				doc = new UmgDocument { PakPath = path };
				try { new Builder( pak, cache, doc, depth ).Build(); }
				catch ( Exception e ) { doc.Warnings.Add( $"{path}: {e.Message}" ); }
				cache.Documents[path] = doc;
				return doc;
			}
			finally { cache.Reading.Remove( path ); }
		}
	}

	/// <summary>RichText colours of a style table by tag (list_consoleText: "g", "r", "y", ...), "default" included.</summary>
	public static Dictionary<string, UmgColor> ReadRichTextColors( UnrealPak pak, string table = ConsoleTextTable ) =>
		ReadTextStyles( pak, table ).ToDictionary( kv => kv.Key, kv => kv.Value.Color, StringComparer.OrdinalIgnoreCase );

	/// <summary>Rows of a RichTextStyleRow DataTable, cached per pak; empty if the table is missing.</summary>
	public static IReadOnlyDictionary<string, UmgTextStyle> ReadTextStyles( UnrealPak pak, string table = ConsoleTextTable )
	{
		var cache = Caches.GetValue( pak, _ => new PakCache() );
		table = ToPakPath( table );
		lock ( cache )
		{
			if ( cache.Styles.TryGetValue( table, out var styles ) ) return styles;
			styles = new Dictionary<string, UmgTextStyle>( StringComparer.OrdinalIgnoreCase );
			try
			{
				var pkg = new UnrealPackage( pak, table );
				var r = pkg.ExportReader( pkg.FindExport( "DataTable" ) ?? throw new InvalidOperationException( "no DataTable" ) );
				PropertyReader.ReadTagged( pkg, r );
				PropertyReader.SkipObjectGuid( r );
				for ( var count = r.I32(); count > 0; count-- )
				{
					var id = pkg.Name( r );
					var style = PropertyReader.ReadTagged( pkg, r ).Struct( "TextStyle" );
					var font = style?.Struct( "Font" );
					styles[id] = new UmgTextStyle( SlateColor( style?.GetValueOrDefault( "ColorAndOpacity" ) ) ?? UmgColor.White,
						Num( font?.GetValueOrDefault( "Size" ), 12 ), ObjectPath( pkg, font?.GetValueOrDefault( "FontObject" ) ) );
				}
			}
			catch ( Exception ) { } // missing or unreadable table: plain default colours
			cache.Styles[table] = styles;
			return styles;
		}
	}

	/// <summary>"/Game/x" → "VotV/Content/x", "/Engine/x" → "Engine/Content/x"; drops ".uasset" and ".Object" suffixes.</summary>
	public static string ToPakPath( string path )
	{
		if ( path.EndsWith( ".uasset", StringComparison.OrdinalIgnoreCase ) ) path = path[..^7];
		var dot = path.LastIndexOf( '.' );
		if ( dot > path.LastIndexOf( '/' ) ) path = path[..dot];
		if ( path.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) ) return "VotV/Content/" + path[6..];
		if ( path.StartsWith( "/Engine/", StringComparison.OrdinalIgnoreCase ) ) return "Engine/Content/" + path[8..];
		return path.TrimStart( '/' );
	}

	/// <summary>"VotV/Content/x" → "/Game/x" (the object path form the mount resolves).</summary>
	public static string ToObjectPath( string pakPath )
	{
		if ( pakPath.StartsWith( "VotV/Content/", StringComparison.OrdinalIgnoreCase ) ) return "/Game/" + pakPath[13..];
		if ( pakPath.StartsWith( "Engine/Content/", StringComparison.OrdinalIgnoreCase ) ) return "/Engine/" + pakPath[15..];
		return pakPath;
	}

	sealed class Builder( UnrealPak pak, PakCache cache, UmgDocument doc, int depth )
	{
		UnrealPackage pkg;
		readonly HashSet<int> visiting = new();

		public void Build()
		{
			pkg = new UnrealPackage( pak, doc.PakPath );
			var cls = pkg.Exports.FirstOrDefault( e => e.ClassName == "WidgetBlueprintGeneratedClass" )
				?? throw new InvalidOperationException( "not a WidgetBlueprint" );
			doc.ClassName = cls.ObjectName;
			var clsIndex = pkg.Exports.IndexOf( cls ) + 1;
			var tree = pkg.Exports.FirstOrDefault( e => e.ClassName == "WidgetTree" && e.OuterIndex == clsIndex )
				?? throw new InvalidOperationException( "no WidgetTree" );
			var root = Props( tree ).Get<ObjectRef>( "RootWidget" );
			doc.Root = root.Index > 0 ? Widget( root.Index ) : null;
		}

		PropertyBag Props( UnrealPackage.Export e ) => PropertyReader.ReadTagged( pkg, pkg.ExportReader( e ) );

		UmgWidget Widget( int index )
		{
			var e = pkg.Exports[index - 1];
			if ( !visiting.Add( index ) ) { doc.Warnings.Add( $"{e.ObjectName}: widget cycle" ); return null; }
			try
			{
				var p = Props( e );
				var w = new UmgWidget { Name = e.ObjectName, ClassName = e.ClassName, Raw = p };
				try { w.Texts = VotvCatalog.TextFields( pkg, pkg.ExportReader( e ) ); }
				catch ( Exception ex ) { w.Texts = new Dictionary<string, string>(); doc.Warnings.Add( $"{e.ObjectName} text: {ex.Message}" ); }
				Fill( w, p );

				foreach ( var slotRef in p.Array( "Slots" ).OfType<ObjectRef>() )
					if ( Slot( slotRef.Index ) is { } child ) w.Children.Add( child );
				foreach ( var (key, role) in new[] { ("HeaderContent", "Header"), ("BodyContent", "Body") } )
					if ( p.Get<ObjectRef>( key ) is { Index: > 0 } named && Widget( named.Index ) is { } child )
					{
						child.Slot = new UmgSlot { Type = "NamedSlot", NamedSlot = role };
						w.Children.Add( child );
					}

				if ( e.ClassIndex < 0 && pkg.Imports[-e.ClassIndex - 1].ClassName == "WidgetBlueprintGeneratedClass" )
					Nest( w, e.ClassIndex );
				return w;
			}
			catch ( Exception ex )
			{
				doc.Warnings.Add( $"{e.ObjectName}: {ex.Message}" );
				return null;
			}
			finally { visiting.Remove( index ); }
		}

		void Nest( UmgWidget w, int classIndex )
		{
			var path = pkg.ImportPackagePath( classIndex );
			if ( path is null ) { doc.Warnings.Add( $"{w.Name}: no package for {w.ClassName}" ); return; }
			w.UserWidgetPath = ToPakPath( path );
			var nested = Read( pak, w.UserWidgetPath, depth + 1 );
			if ( nested?.Root is null )
			{
				doc.Warnings.Add( $"{w.Name}: nested {w.ClassName} not expanded{(nested is null ? " (depth/cycle)" : "")}" );
				return;
			}
			w.Children.Add( nested.Root ); // shared, read-only: every instance of ui_deathscreen points at one tree
		}

		UmgWidget Slot( int index )
		{
			if ( index <= 0 ) return null;
			var e = pkg.Exports[index - 1];
			var p = Props( e );
			if ( p.Get<ObjectRef>( "Content" ) is not { Index: > 0 } content ) return null;
			var child = Widget( content.Index );
			if ( child is null ) return null;
			child.Slot = ReadSlot( e.ClassName, p );
			return child;
		}

		static UmgSlot ReadSlot( string type, PropertyBag p )
		{
			var s = new UmgSlot { Type = type };
			switch ( type )
			{
				case "CanvasPanelSlot":
					var layout = p.Struct( "LayoutData" );
					var anchors = layout?.Struct( "Anchors" );
					var min = anchors?.Get<float[]>( "Minimum" ) ?? new float[2];
					var max = anchors?.Get<float[]>( "Maximum" ) ?? new float[2];
					var align = layout?.Get<float[]>( "Alignment" ) ?? new float[2];
					s.AnchorMinX = min[0]; s.AnchorMinY = min[1]; s.AnchorMaxX = max[0]; s.AnchorMaxY = max[1];
					s.Offsets = Margin( layout?.GetValueOrDefault( "Offsets" ), new UmgMargin( 0, 0, 100, 30 ) );
					s.AlignX = align[0]; s.AlignY = align[1];
					s.AutoSize = p.Get( "bAutoSize", false );
					s.ZOrder = (int)Num( p.GetValueOrDefault( "ZOrder" ), 0 );
					return s;
				case "ButtonSlot":
				case "BorderSlot":
					s.Padding = Margin( p.GetValueOrDefault( "Padding" ), new UmgMargin( 4, 2, 4, 2 ) );
					s.HAlign = type == "ButtonSlot" ? "Center" : "Fill";
					s.VAlign = type == "ButtonSlot" ? "Center" : "Fill";
					break;
				case "ScaleBoxSlot":
					s.HAlign = s.VAlign = "Center";
					break;
				case "GridSlot":
					s.Row = (int)Num( p.GetValueOrDefault( "Row" ), 0 );
					s.Column = (int)Num( p.GetValueOrDefault( "Column" ), 0 );
					s.RowSpan = (int)Num( p.GetValueOrDefault( "RowSpan" ), 1 );
					s.ColumnSpan = (int)Num( p.GetValueOrDefault( "ColumnSpan" ), 1 );
					break;
			}
			if ( type != "ButtonSlot" && type != "BorderSlot" ) s.Padding = Margin( p.GetValueOrDefault( "Padding" ), default );
			s.HAlign = Enum( p.GetValueOrDefault( "HorizontalAlignment" ), null )?.Replace( "HAlign_", "" ) ?? s.HAlign;
			s.VAlign = Enum( p.GetValueOrDefault( "VerticalAlignment" ), null )?.Replace( "VAlign_", "" ) ?? s.VAlign;
			if ( p.Struct( "Size" ) is { } size )
			{
				s.SizeRule = Enum( size.GetValueOrDefault( "SizeRule" ), "Automatic" ) == "Fill" ? "Fill" : "Auto";
				s.SizeValue = Num( size.GetValueOrDefault( "Value" ), 1 );
			}
			return s;
		}

		void Fill( UmgWidget w, PropertyBag p )
		{
			w.IsVariable = p.Get( "bIsVariable", false );
			w.Visibility = Enum( p.GetValueOrDefault( "Visibility" ), "Visible" );
			w.RenderOpacity = Num( p.GetValueOrDefault( "RenderOpacity" ), 1 );
			w.IsEnabled = p.Get( "bIsEnabled", true );
			w.Clipping = Enum( p.GetValueOrDefault( "Clipping" ), "Inherit" );
			var t = p.Struct( "RenderTransform" );
			var pivot = p.Get<float[]>( "RenderTransformPivot" ) ?? new[] { 0.5f, 0.5f };
			var tr = t?.Get<float[]>( "Translation" ) ?? new float[2];
			var sc = t?.Get<float[]>( "Scale" ) ?? new[] { 1f, 1f };
			var sh = t?.Get<float[]>( "Shear" ) ?? new float[2];
			w.RenderTransform = new UmgTransform
			{
				TranslationX = tr[0], TranslationY = tr[1], ScaleX = sc[0], ScaleY = sc[1], ShearX = sh[0], ShearY = sh[1],
				Angle = Num( t?.GetValueOrDefault( "Angle" ), 0 ), PivotX = pivot[0], PivotY = pivot[1],
			};
			w.Text = w.Texts.GetValueOrDefault( "Text" );
			w.HintText = w.Texts.GetValueOrDefault( "HintText" );
			var style = p.Struct( "WidgetStyle" );

			switch ( w.ClassName )
			{
				case "Image":
					w.Brush = Brush( p.GetValueOrDefault( "Brush" ) );
					w.ColorAndOpacity = Color( p.GetValueOrDefault( "ColorAndOpacity" ) ) ?? UmgColor.White;
					break;
				case "Border":
					w.Brush = Brush( p.GetValueOrDefault( "Background" ) );
					w.BackgroundColor = Color( p.GetValueOrDefault( "BrushColor" ) ) ?? UmgColor.White;
					w.ColorAndOpacity = Color( p.GetValueOrDefault( "ContentColorAndOpacity" ) ) ?? UmgColor.White;
					w.Padding = Margin( p.GetValueOrDefault( "Padding" ), new UmgMargin( 4, 2, 4, 2 ) );
					break;
				case "Button":
					w.Normal = Brush( style?.GetValueOrDefault( "Normal" ), SlateButton );
					w.Hovered = Brush( style?.GetValueOrDefault( "Hovered" ), SlateButton );
					w.Pressed = Brush( style?.GetValueOrDefault( "Pressed" ), SlateButton );
					w.ColorAndOpacity = Color( p.GetValueOrDefault( "ColorAndOpacity" ) ) ?? UmgColor.White;
					w.BackgroundColor = Color( p.GetValueOrDefault( "BackgroundColor" ) ) ?? UmgColor.White;
					break;
				case "CheckBox":
					w.Normal = Brush( style?.GetValueOrDefault( "UncheckedImage" ) );
					w.Hovered = Brush( style?.GetValueOrDefault( "UncheckedHoveredImage" ) );
					w.Checked = Brush( style?.GetValueOrDefault( "CheckedImage" ) );
					w.IsChecked = Enum( p.GetValueOrDefault( "CheckedState" ), "Unchecked" ) == "Checked";
					break;
				case "TextBlock":
					ReadFont( w, p.Struct( "Font" ) );
					w.ColorAndOpacity = SlateColor( p.GetValueOrDefault( "ColorAndOpacity" ) ) ?? UmgColor.White;
					w.ShadowColor = Color( p.GetValueOrDefault( "ShadowColorAndOpacity" ) ) ?? new UmgColor( 0, 0, 0, 0 );
					ReadShadowOffset( w, p );
					ReadTextLayout( w, p );
					break;
				case "RichTextBlock":
					ReadTextLayout( w, p );
					if ( ObjectPath( pkg, p.GetValueOrDefault( "TextStyleSet" ) ) is { } table )
					{
						w.TextStyleSet = ToPakPath( table );
						w.RichStyles = ReadTextStyles( pak, w.TextStyleSet );
					}
					var def = w.RichStyles?.GetValueOrDefault( "default" );
					w.FontSize = def?.Size ?? 12;
					w.FontPath = def?.FontPath;
					w.ColorAndOpacity = def?.Color ?? UmgColor.White;
					if ( p.Get( "bOverrideDefaultStyle", false ) && p.Struct( "DefaultTextStyleOverride" ) is { } over )
					{
						ReadFont( w, over.Struct( "Font" ) );
						w.ColorAndOpacity = SlateColor( over.GetValueOrDefault( "ColorAndOpacity" ) ) ?? w.ColorAndOpacity;
						w.ShadowColor = Color( over.GetValueOrDefault( "ShadowColorAndOpacity" ) ) ?? w.ShadowColor;
					}
					break;
				case "EditableTextBox":
				case "MultiLineEditableTextBox":
				case "EditableText":
					w.FontSize = 9; // FCoreStyle "NormalFont"
					ReadFont( w, style?.Struct( "Font" ) ?? p.Struct( "Font" ) );
					w.ColorAndOpacity = SlateColor( style?.GetValueOrDefault( "ForegroundColor" ) ) ?? SlateColor( p.GetValueOrDefault( "ColorAndOpacity" ) ) ?? new UmgColor( 0.02f, 0.02f, 0.02f, 1 );
					w.Brush = Brush( style?.GetValueOrDefault( "BackgroundImageNormal" ), SlateTextBox );
					w.Hovered = Brush( style?.GetValueOrDefault( "BackgroundImageHovered" ), SlateTextBox );
					w.BackgroundColor = SlateColor( style?.GetValueOrDefault( "BackgroundColor" ) ) ?? UmgColor.White;
					w.Padding = Margin( style?.GetValueOrDefault( "Padding" ), new UmgMargin( 4, 2, 4, 2 ) );
					w.IsReadOnly = p.Get( "IsReadOnly", false ) || p.Get( "bIsReadOnly", false );
					ReadTextLayout( w, p );
					break;
				case "ProgressBar":
					w.Brush = Brush( style?.GetValueOrDefault( "BackgroundImage" ) );
					w.FillImage = Brush( style?.GetValueOrDefault( "FillImage" ) );
					w.FillColor = Color( p.GetValueOrDefault( "FillColorAndOpacity" ) ) ?? UmgColor.White;
					w.Percent = Num( p.GetValueOrDefault( "Percent" ), 0 );
					w.BarFillType = Enum( p.GetValueOrDefault( "BarFillType" ), "LeftToRight" );
					break;
				case "Slider":
					w.Value = Num( p.GetValueOrDefault( "Value" ), 0 );
					w.MinValue = Num( p.GetValueOrDefault( "MinValue" ), 0 );
					w.MaxValue = Num( p.GetValueOrDefault( "MaxValue" ), 1 );
					w.Orientation = Enum( p.GetValueOrDefault( "Orientation" ), "Horizontal" ).Replace( "Orient_", "" );
					w.BackgroundColor = Color( p.GetValueOrDefault( "SliderBarColor" ) ) ?? UmgColor.White;
					w.FillColor = Color( p.GetValueOrDefault( "SliderHandleColor" ) ) ?? UmgColor.White;
					break;
				case "ScrollBox":
					w.Orientation = Enum( p.GetValueOrDefault( "Orientation" ), "Vertical" ).Replace( "Orient_", "" );
					break;
				case "WidgetSwitcher":
					w.ActiveWidgetIndex = (int)Num( p.GetValueOrDefault( "ActiveWidgetIndex" ), 0 );
					break;
				case "SizeBox":
					w.WidthOverride = Override( p, "WidthOverride" );
					w.HeightOverride = Override( p, "HeightOverride" );
					w.MinDesiredWidth = Override( p, "MinDesiredWidth" );
					w.MinDesiredHeight = Override( p, "MinDesiredHeight" );
					break;
				case "Spacer":
					var size = p.Get<float[]>( "Size" ) ?? new[] { 1f, 1f };
					w.SpacerX = size[0]; w.SpacerY = size[1];
					break;
				case "ExpandableArea":
					w.Brush = Brush( p.GetValueOrDefault( "BorderBrush" ) );
					w.BackgroundColor = SlateColor( p.GetValueOrDefault( "BorderColor" ) ) ?? UmgColor.White;
					w.Padding = Margin( p.GetValueOrDefault( "AreaPadding" ), UmgMargin.All( 1 ) );
					w.IsExpanded = p.Get( "bIsExpanded", false );
					break;
				case "BackgroundBlur":
					w.BlurStrength = Num( p.GetValueOrDefault( "BlurStrength" ), 0 );
					break;
				case "RetainerBox":
					w.EffectMaterialPath = ObjectPath( pkg, p.GetValueOrDefault( "EffectMaterial" ) );
					break;
				default:
					if ( p.GetValueOrDefault( "ColorAndOpacity" ) is { } tint ) w.ColorAndOpacity = Color( tint ) ?? UmgColor.White;
					break;
			}
		}

		static float? Override( PropertyBag p, string name ) =>
			p.Get( "bOverride_" + name, false ) ? Num( p.GetValueOrDefault( name ), 0 ) : null;

		void ReadFont( UmgWidget w, PropertyBag font )
		{
			if ( font is null ) return;
			w.FontSize = Num( font.GetValueOrDefault( "Size" ), w.FontSize );
			w.FontPath = ObjectPath( pkg, font.GetValueOrDefault( "FontObject" ) ) ?? w.FontPath;
		}

		static void ReadShadowOffset( UmgWidget w, PropertyBag p )
		{
			if ( p.Get<float[]>( "ShadowOffset" ) is { Length: 2 } o ) { w.ShadowOffsetX = o[0]; w.ShadowOffsetY = o[1]; }
		}

		static void ReadTextLayout( UmgWidget w, PropertyBag p )
		{
			w.Justification = Enum( p.GetValueOrDefault( "Justification" ), "Left" );
			w.AutoWrapText = p.Get( "AutoWrapText", false );
			w.TextMargin = Margin( p.GetValueOrDefault( "Margin" ), default );
			w.LineHeight = Num( p.GetValueOrDefault( "LineHeightPercentage" ), 1 );
		}

		// Engine-default brushes for unset button/text box styles (loose Slate PNGs, not in the pak).
		static readonly UmgBrush SlateButton = new() { ResourceName = "../../../Engine/Content/Slate/Common/Button.png", DrawAs = "Box" };
		static readonly UmgBrush SlateTextBox = new() { ResourceName = "../../../Engine/Content/Slate/Common/TextBox.png", DrawAs = "Box" };

		UmgBrush Brush( object value, UmgBrush fallback = null )
		{
			if ( value is not PropertyBag b ) return fallback;
			var size = b.Get<float[]>( "ImageSize" ) ?? new[] { 32f, 32f };
			var brush = new UmgBrush
			{
				ResourceName = b.Get<string>( "ResourceName" ) is { } rn && rn != "None" ? rn : fallback?.ResourceName,
				Tint = SlateColor( b.GetValueOrDefault( "TintColor" ) ) ?? UmgColor.White,
				DrawAs = Enum( b.GetValueOrDefault( "DrawAs" ), fallback?.DrawAs ?? "Image" ),
				Tiling = Enum( b.GetValueOrDefault( "Tiling" ), "NoTile" ),
				ImageSizeX = size[0],
				ImageSizeY = size[1],
				Margin = Margin( b.GetValueOrDefault( "Margin" ), default ),
			};
			if ( b.Get<ObjectRef>( "ResourceObject" ) is { Index: < 0 } res )
			{
				brush.ResourcePath = pkg.ImportPackagePath( res.Index );
				brush.ResourceClass = pkg.ClassName( res.Index );
				if ( brush.ResourcePath is not null ) brush.ResourceName = null;
				if ( brush.ResourceClass is "Texture2D" or "TextureRenderTarget2D" )
					brush.TexturePath = brush.ResourcePath;
				else if ( brush.ResourceClass is "MaterialInstanceConstant" or "Material" && ReadMaterial( brush.ResourcePath ) is { } info )
				{
					brush.TexturePath = info.TexturePath;
					if ( info.Scalars.Count > 0 ) brush.Scalars = info.Scalars;
					if ( info.Vectors.Count > 0 ) brush.Vectors = info.Vectors;
				}
			}
			return brush;
		}

		/// <summary>
		/// Reads a MaterialInstanceConstant's texture/scalar/vector parameters (walking parents up to 4 hops),
		/// or a base Material's primary Texture2D import (e.g. space2 on mattT_space, TilingNoise_contrast on mat_uiScreenNoise).
		/// </summary>
		MatInfo ReadMaterial( string objectPath, int hop = 0 )
		{
			if ( objectPath is null || hop > 4 ) return null;
			if ( cache.Materials.TryGetValue( objectPath, out var known ) ) return known;
			string tex = null;
			var scalars = new Dictionary<string, float>( StringComparer.OrdinalIgnoreCase );
			var vectors = new Dictionary<string, UmgColor>( StringComparer.OrdinalIgnoreCase );
			try
			{
				var pakPath = ToPakPath( objectPath );
				if ( !pak.Exists( pakPath + ".uasset" ) ) return cache.Materials[objectPath] = new( null, scalars, vectors );
				var matPkg = new UnrealPackage( pak, pakPath );
				if ( matPkg.FindExport( "MaterialInstanceConstant" ) is { } micExp )
				{
					var bag = PropertyReader.ReadTagged( matPkg, matPkg.ExportReader( micExp ) );
					// Inherit parent first, then override with this instance's parameters.
					if ( bag.Get<ObjectRef>( "Parent" ) is { Index: < 0 } parentRef && matPkg.ImportPackagePath( parentRef.Index ) is { } parentPath
						&& ReadMaterial( parentPath, hop + 1 ) is { } parent )
					{
						tex = parent.TexturePath;
						foreach ( var kv in parent.Scalars ) scalars[kv.Key] = kv.Value;
						foreach ( var kv in parent.Vectors ) vectors[kv.Key] = kv.Value;
					}
					var param = bag.Array( "TextureParameterValues" ).OfType<PropertyBag>()
						.OrderBy( v => v.Struct( "ParameterInfo" )?.Get<string>( "Name" ) is "tex" or "Texture" ? 0 : 1 )
						.FirstOrDefault( v => v.Get<ObjectRef>( "ParameterValue" ).Index < 0 );
					if ( param is not null ) tex = matPkg.ImportPackagePath( param.Get<ObjectRef>( "ParameterValue" ).Index );
					foreach ( var sp in bag.Array( "ScalarParameterValues" ).OfType<PropertyBag>() )
						if ( sp.Struct( "ParameterInfo" )?.Get<string>( "Name" ) is { Length: > 0 } sn )
							scalars[sn] = Num( sp.GetValueOrDefault( "ParameterValue" ), 0 );
					foreach ( var vp in bag.Array( "VectorParameterValues" ).OfType<PropertyBag>() )
						if ( vp.Struct( "ParameterInfo" )?.Get<string>( "Name" ) is { Length: > 0 } vn && Color( vp.GetValueOrDefault( "ParameterValue" ) ) is { } vc )
							vectors[vn] = vc;
				}
				else if ( matPkg.FindExport( "Material" ) is not null )
				{
					// Base Material: grab its first non-engine Texture2D import (e.g. /Game/textures/ui/space2).
					for ( var i = 0; i < matPkg.Imports.Count; i++ )
					{
						if ( matPkg.Imports[i].ClassName != "Texture2D" ) continue;
						var tp = matPkg.ImportPackagePath( -i - 1 );
						if ( tp is null || tp.StartsWith( "/Engine/", StringComparison.OrdinalIgnoreCase ) ) continue;
						// Prefer real image textures over blank 00000000texture placeholders.
						if ( tex is null || tex.Contains( "00000000", StringComparison.OrdinalIgnoreCase ) ) tex = tp;
					}
				}
			}
			catch ( Exception ex ) { doc.Warnings.Add( $"material {objectPath}: {ex.Message}" ); }
			return cache.Materials[objectPath] = new( tex, scalars, vectors );
		}
	}

	// ---------------------------------------------------------------- property helpers

	static float Num( object v, float fallback ) => v switch { float f => f, int i => i, double d => (float)d, long l => l, byte b => b, _ => fallback };

	/// <summary>"ESlateVisibility::Collapsed" → "Collapsed"; "None"/missing → fallback.</summary>
	static string Enum( object v, string fallback )
	{
		if ( v is not string s || s == "None" ) return fallback;
		var at = s.LastIndexOf( "::", StringComparison.Ordinal );
		return at >= 0 ? s[(at + 2)..] : s;
	}

	static UmgMargin Margin( object v, UmgMargin fallback ) => v is PropertyBag m
		? new UmgMargin( Num( m.GetValueOrDefault( "Left" ), fallback.Left ), Num( m.GetValueOrDefault( "Top" ), fallback.Top ),
			Num( m.GetValueOrDefault( "Right" ), fallback.Right ), Num( m.GetValueOrDefault( "Bottom" ), fallback.Bottom ) )
		: fallback;

	/// <summary>An FLinearColor, or an FSlateColor's specified colour (null when it uses the inherited foreground).</summary>
	static UmgColor? Color( object v ) => SlateColor( v );

	static UmgColor? SlateColor( object v )
	{
		if ( v is float[] { Length: 4 } linear ) return new UmgColor( linear[0], linear[1], linear[2], linear[3] );
		if ( v is not PropertyBag bag ) return null;
		if ( Enum( bag.GetValueOrDefault( "ColorUseRule" ), "UseColor_Specified" ) != "UseColor_Specified" ) return null;
		return bag.Get<float[]>( "SpecifiedColor" ) is { Length: 4 } c ? new UmgColor( c[0], c[1], c[2], c[3] ) : UmgColor.White;
	}

	static string ObjectPath( UnrealPackage pkg, object v ) => v is ObjectRef { Index: < 0 } r ? pkg.ImportPackagePath( r.Index ) : null;
}
