using System;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

/// <summary>Shared styles and widgets for the player panels (plain C# panels: this DLL runs no Razor codegen).</summary>
static class VotvUi
{
	const string Css = """
		.vp { font-family: Consolas; font-size: 15px; color: #e8e8e8; }
		.vp .hud { position: absolute; left: 0px; top: 0px; width: 100%; height: 100%; pointer-events: none; }
		.vp .corner { position: absolute; right: 20px; top: 16px; flex-direction: column; align-items: flex-end; gap: 4px; }
		.vp .corner.faint { opacity: 0.45; font-size: 12px; }
		.vp .help { background-color: #00000080; padding: 3px 8px; white-space: pre; }
		.vp .stamina { width: 220px; height: 8px; background-color: #00000099; border: 1px solid #ffffff55; }
		.vp .stamina .fill { height: 100%; background-color: #8dffae; }
		.vp .stamina.tired .fill { background-color: #ff6a4a; }
		.vp .dot { position: absolute; left: 50%; top: 50%; width: 4px; height: 4px; margin-left: -2px; margin-top: -2px; background-color: #ffffffcc; border-radius: 2px; }
		.vp .menu { position: absolute; left: 53%; top: 48%; flex-direction: column; align-items: flex-start; gap: 2px; }
		.vp .menu-title { background-color: #000000b0; padding: 2px 8px; color: #ffe14a; font-weight: bold; white-space: pre; }
		.vp .menu-row { background-color: #00000080; padding: 2px 8px; white-space: pre; }
		.vp .menu-row.sel { background-color: #e8e8e8e6; color: #101010; }
		.vp .toast { position: absolute; left: 30%; width: 40%; bottom: 18%; justify-content: center; text-align: center; text-shadow: 1px 1px 3px #000000; font-size: 18px; }

		.vp .win { position: absolute; left: 18%; top: 12%; width: 64%; height: 76%; flex-direction: column; gap: 10px; padding: 14px; background-color: #10130ff2; border: 2px solid #8a8f82; pointer-events: all; box-shadow: 0px 0px 40px #000000aa; }
		.vp .head { flex-direction: row; justify-content: space-between; align-items: center; flex-shrink: 0; font-size: 20px; border-bottom: 1px solid #8a8f82; padding-bottom: 6px; }
		.vp .cols { flex-direction: row; gap: 12px; flex-grow: 1; flex-shrink: 1; min-height: 0px; }
		.vp .col { flex-direction: column; gap: 6px; flex-grow: 1; flex-shrink: 1; flex-basis: 0px; }
		.vp .list { flex-direction: column; gap: 3px; overflow-y: scroll; flex-grow: 1; flex-shrink: 1; min-height: 0px; background-color: #00000066; padding: 6px; }
		.vp .row { flex-direction: row; align-items: center; gap: 8px; flex-shrink: 0; padding: 3px 4px; }
		.vp .row:hover { background-color: #ffffff14; }
		.vp .name { flex-grow: 1; flex-shrink: 1; }
		.vp .dim { color: #8a8f82; }
		.vp .btn { padding: 3px 10px; background-color: #262b22; border: 1px solid #8a8f82; cursor: pointer; flex-shrink: 0; }
		.vp .btn:hover { background-color: #e8e8e8; color: #101010; }
		.vp .btn.off { opacity: 0.35; }

		.vp .paper { position: absolute; left: 31%; top: 7%; width: 38%; height: 86%; flex-direction: column; padding: 28px 34px; gap: 14px; background-color: #e9dfc2; border: 1px solid #b8a97f; border-radius: 2px; color: #2a241a; font-family: Courier New; pointer-events: all; box-shadow: 6px 10px 40px #000000bb; }
		.vp .paper-title { font-size: 24px; font-weight: bold; flex-shrink: 0; border-bottom: 2px solid #2a241a66; padding-bottom: 8px; white-space: pre-wrap; }
		.vp .paper-body { flex-direction: column; overflow-y: scroll; flex-grow: 1; flex-shrink: 1; min-height: 0px; }
		.vp .paper-text { font-size: 17px; white-space: pre-wrap; flex-shrink: 0; width: 100%; }
		.vp .fold { position: absolute; left: 0px; top: 34%; width: 100%; height: 2px; background-color: #00000012; pointer-events: none; }
		.vp .fold.low { top: 67%; }
		.vp .paper .btn { align-self: flex-end; background-color: #d8cba6; border: 1px solid #2a241a; }
		.vp .paper .btn:hover { background-color: #2a241a; color: #e9dfc2; }

		.vp .pause-bg { position: absolute; left: 0px; top: 0px; width: 100%; height: 100%; background-color: #00000055; pointer-events: all; justify-content: center; align-items: center; }
		.vp .pause-win { width: 72%; max-width: 980px; height: 74%; flex-direction: column; gap: 10px; padding: 16px; background-color: #10130fe6; border: 2px solid #8a8f82; box-shadow: 0px 0px 44px #000000cc; }
		.vp .pause-title-box { flex-direction: row; align-items: center; gap: 14px; }
		.vp .pause-rail { width: 225px; flex-shrink: 0; flex-direction: column; gap: 5px; border-right: 1px solid #8a8f8255; padding-right: 12px; }
		.vp .pause-pane { flex-direction: column; gap: 8px; flex-grow: 1; flex-shrink: 1; min-height: 0px; }
		.vp .pause-sec { color: #ffe14a; font-size: 13px; font-weight: bold; margin-top: 8px; margin-bottom: 2px; letter-spacing: 1px; flex-shrink: 0; }
		.vp .pause-nav { padding: 7px 10px; background-color: #1c2119; border: 1px solid #596154; cursor: pointer; flex-shrink: 0; }
		.vp .pause-nav:hover { background-color: #e8e8e8; color: #101010; }
		.vp .pause-nav.active { background-color: #36422f; border-color: #b7c4a9; color: #ffffff; font-weight: bold; }
		.vp .pause-nav.primary { background-color: #2c3d24; border-color: #8dffae; color: #eaffef; font-weight: bold; }
		.vp .pause-nav.primary:hover { background-color: #8dffae; color: #0e140c; }
		.vp .pause-foot { flex-direction: row; justify-content: space-between; align-items: center; flex-shrink: 0; padding-top: 4px; border-top: 1px solid #8a8f8255; }
		.vp .pause-key { width: 145px; flex-shrink: 0; color: #ffe14a; font-weight: bold; }

		.vp .slider-wrap { flex-direction: row; align-items: center; gap: 6px; flex-shrink: 0; }
		.vp .slider-track { width: 200px; height: 18px; background-color: #0b0e0a; border: 1px solid #6e7567; cursor: pointer; position: relative; flex-shrink: 0; }
		.vp .slider-track:hover { border-color: #c8d1bf; }
		.vp .slider-fill { position: absolute; left: 0px; top: 0px; height: 100%; background-color: #6b8e55; pointer-events: none; }
		.vp .slider-thumb { position: absolute; top: -2px; width: 10px; height: 20px; margin-left: -5px; background-color: #e8e8e8; border: 1px solid #10130f; pointer-events: none; }
		.vp .slider-val { width: 58px; text-align: right; flex-shrink: 0; color: #ffe14a; }
		.vp .slider-nudge { padding: 1px 7px; background-color: #262b22; border: 1px solid #6e7567; cursor: pointer; flex-shrink: 0; }
		.vp .slider-nudge:hover { background-color: #e8e8e8; color: #101010; }
		""";

	public static void Style( Panel root )
	{
		root.StyleSheet.AddInline( Css, "votv-player" );
		root.AddClass( "vp" );
	}

	public static void Set( Label label, string text )
	{
		if ( label.Text != text ) label.Text = text;
	}

	public static void Show( Panel panel, bool show ) => panel.Style.Display = show ? DisplayMode.Flex : DisplayMode.None;

	public static Label Button( Panel parent, string text, Action click, bool enabled = true )
	{
		var button = parent.Add.Label( text, enabled ? "btn" : "btn off" );
		if ( enabled ) button.AddEventListener( "onclick", click );
		return button;
	}

	/// <summary>A titled window with a close button; returns it so the caller can fill the body.</summary>
	public static Panel Window( Panel root, string title, Action close )
	{
		var window = root.Add.Panel( "win" );
		var head = window.Add.Panel( "head" );
		head.Add.Label( title );
		Button( head, "CLOSE [ESC]", close );
		return window;
	}

	public static Panel ItemRow( Panel list, VotvItem item )
	{
		var row = list.Add.Panel( "row" );
		row.Add.Label( item.DisplayName, "name" );
		row.Add.Label( $"{item.Kind}  {item.Volume:0.#}L  {item.Weight:0.#}kg", "dim" );
		return row;
	}

	/// <summary>A mouse-draggable slider row with -/+ nudge buttons and live formatted readout.</summary>
	public static Panel Slider( Panel parent, string label, float min, float max, float step, Func<float> get, Action<float> set, Func<float, string> format )
	{
		var row = parent.Add.Panel( "row" );
		row.Add.Label( label, "name" );
		var wrap = row.Add.Panel( "slider-wrap" );

		var minus = wrap.Add.Label( "-", "slider-nudge" );
		var track = new DragSlider( min, max, step, get, set );
		wrap.AddChild( track );
		var plus = wrap.Add.Label( "+", "slider-nudge" );
		var val = wrap.Add.Label( "", "slider-val" );

		void Sync()
		{
			var v = Math.Clamp( get(), min, max );
			track.Refresh( v );
			val.Text = format( v );
		}

		track.OnChanged = Sync;
		minus.AddEventListener( "onclick", () => { set( Snap( get() - step, min, max, step ) ); Sync(); } );
		plus.AddEventListener( "onclick", () => { set( Snap( get() + step, min, max, step ) ); Sync(); } );
		Sync();
		return row;
	}

	static float Snap( float v, float min, float max, float step )
	{
		v = Math.Clamp( v, min, max );
		if ( step > 0 ) v = min + MathF.Round( (v - min) / step ) * step;
		return Math.Clamp( v, min, max );
	}

	sealed class DragSlider : Panel
	{
		readonly float _min, _max, _step;
		readonly Func<float> _get;
		readonly Action<float> _set;
		readonly Panel _fill, _thumb;
		bool _dragging;
		public Action OnChanged;

		public DragSlider( float min, float max, float step, Func<float> get, Action<float> set )
		{
			(_min, _max, _step, _get, _set) = (min, max, step, get, set);
			AddClass( "slider-track" );
			_fill = Add.Panel( "slider-fill" );
			_thumb = Add.Panel( "slider-thumb" );
		}

		public void Refresh( float value )
		{
			var pct = _max > _min ? Math.Clamp( (value - _min) / (_max - _min), 0f, 1f ) * 100f : 0f;
			_fill.Style.Width = Length.Percent( pct );
			_thumb.Style.Left = Length.Percent( pct );
		}

		void ApplyPointer()
		{
			var rect = Box.Rect;
			if ( rect.Width <= 1f ) return;
			var t = Math.Clamp( (Mouse.Position.x - rect.Left) / rect.Width, 0f, 1f );
			var next = Snap( _min + (_max - _min) * t, _min, _max, _step );
			if ( MathF.Abs( next - _get() ) < 1e-4f ) return;
			_set( next );
			OnChanged?.Invoke();
		}

		protected override void OnMouseDown( MousePanelEvent e )
		{
			base.OnMouseDown( e );
			_dragging = true;
			ApplyPointer();
		}

		protected override void OnMouseUp( MousePanelEvent e )
		{
			base.OnMouseUp( e );
			_dragging = false;
		}

		public override void Tick()
		{
			base.Tick();
			if ( !_dragging ) return;
			if ( !Input.Down( "attack1" ) ) { _dragging = false; return; }
			ApplyPointer();
		}
	}
}
