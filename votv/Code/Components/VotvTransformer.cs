using System;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvTransformer : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// The generator reset button (generator_C.button_activate) at field transformer TR1–TR3 (generator1–3, whose
/// transformerMGPanel_C sits beside it). A status lamp shows the host's charge (green online, amber low, red tripped);
/// pressing a healthy one restarts it to 100%. A tripped or low one first needs the transformerMGPanel_C minigame: match a sine
/// wave, set 8 switches to a target byte and match a 3x3 colour-rotator grid, which unlocks Activate (parity audit W1).
/// Charge drains in <see cref="Signals.SignalReceiver"/>.
/// </summary>
[Title( "VotV Transformer" ), Category( "Voices of the Void" ), Icon( "electrical_services" )]
public sealed partial class VotvTransformer : Component, Component.IPressable
{
	/// <summary>0–2 for TR1–TR3.</summary>
	[Property] public int Index { get; set; }

	VotvReceiver receiver;
	VotvReceiver Receiver => receiver.IsValid() ? receiver : (receiver = VotvReceiver.Of( Scene ));
	float Charge => Receiver?.Controls.Transformers is { } t && Index < t.Length ? t[Index] : 100;
	static string Status( float c ) => c <= 0 ? "Tripped" : c < 25 ? "Low" : "Online";

	ModelRenderer lamp;
	PointLight light;
	float shown = -1;

	protected override void OnStart()
	{
		var box = AddComponent<BoxCollider>();
		// Generous, so it pokes out of the panel's doorMover cover around the button.
		(box.Scale, box.Static) = (new Vector3( 8, 8, 8 ), true);
		(lamp, light) = Lamp( GameObject, Vector3.Up * 4, 1.2f, radius: 18f );
	}

	/// <summary>A small glowing status lamp (dev box + soft local point light) parented to <paramref name="parent"/>.</summary>
	internal static (ModelRenderer Lamp, PointLight Light) Lamp( GameObject parent, Vector3 at, float size, float radius = 14f )
	{
		var go = new GameObject( parent, true, "Status lamp" ) { NetworkMode = NetworkMode.Never };
		go.LocalPosition = at;
		var model = Model.Load( "models/dev/box.vmdl" );
		ModelRenderer renderer = null;
		if ( model is { IsError: false } )
		{
			// The bulb is scaled on its own child so the light's radius isn't.
			var bulb = new GameObject( go, true, "Bulb" ) { NetworkMode = NetworkMode.Never };
			var s = model.Bounds.Size;
			bulb.LocalScale = new Vector3( size / s.x, size / s.y, size / s.z );
			renderer = bulb.AddComponent<ModelRenderer>();
			renderer.Model = model;
		}
		var light = go.AddComponent<PointLight>();
		// s&box lights shine colour * min(1, 10000 / (Attenuation * d²)); matching Attenuation to ~22% of radius gives a
		// smooth fade to ~5% at the boundary instead of a hard circular cutout on nearby walls.
		var knee = MathF.Max( 1.2f, radius * .22f );
		(light.Radius, light.Attenuation, light.Shadows) = (radius, 10000f / (knee * knee), false);
		return (renderer, light);
	}

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e )
	{
		var c = Charge;
		return new( $"Transformer TR{Index + 1}", "electrical_services", $"{Status( c )}  ·  Power {c:F0}%  ·  {(c < 25 ? "Press to open the transformer panel" : "Press to restart the generator")}" );
	}

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } || Receiver is not { } r ) return false;
		// Only a tripped or low generator needs its panel solved; a healthy one restarts straight away.
		if ( Charge < 25 ) return OpenPanel();
		VotvAudio.Play( "click", WorldPosition, .6f, 1, 400 );
		VotvShared.ShowToast( $"TR{Index + 1} generator restarted: power 100%" );
		r.WorldCommand( $"transformer {Index}" );
		return true;
	}

	// ---------------------------------------------------------------- transformerMGPanel minigame

	static readonly Color[] Palette = { new( .9f, .15f, .1f ), new( .2f, .85f, .25f ), new( .25f, .45f, 1f ), new( .95f, .8f, .15f ) };
	const int Bars = 36;

	VotvPlayerSystem system;
	// stage 1: the sine knobs (amplitude 1-10, frequency 1-10, offset 0-9) against a target
	readonly int[] sine = new int[3], sineTarget = new int[3];
	// stage 2: eight switches against a target byte
	readonly bool[] switches = new bool[8], switchTarget = new bool[8];
	// stage 3: a 3x3 grid of four-colour rotators against a target pattern
	readonly int[] rotators = new int[9], rotatorTarget = new int[9];

	string PanelKind => $"transformer {Index}";
	bool PanelOpen => system.IsValid() && system.ModalKind == PanelKind;
	bool SineDone => sine.SequenceEqual( sineTarget );
	bool SwitchesDone => switches.SequenceEqual( switchTarget );
	bool RotatorsDone => rotators.SequenceEqual( rotatorTarget );

	bool OpenPanel()
	{
		system = Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( !system.IsValid() ) return false;
		Randomize();
		system.OpenModal( PanelKind, BuildPanel, () => this.IsValid() && Scene.GetAllComponents<PlayerController>().Any( p => !p.IsProxy && p.WorldPosition.Distance( WorldPosition ) < 200 ) );
		if ( !PanelOpen ) return false;
		VotvAudio.Play( "click", WorldPosition, .6f, 1, 400 );
		return true;
	}

	/// <summary>randomizeSines and the starting positions: every stage opens unsolved.</summary>
	void Randomize()
	{
		do
		{
			sineTarget[0] = Game.Random.Int( 2, 9 ); sineTarget[1] = Game.Random.Int( 2, 9 ); sineTarget[2] = Game.Random.Int( 0, 9 );
			sine[0] = Game.Random.Int( 1, 10 ); sine[1] = Game.Random.Int( 1, 10 ); sine[2] = Game.Random.Int( 0, 9 );
		}
		while ( SineDone );
		do
		{
			for ( var i = 0; i < 8; i++ ) { switchTarget[i] = Game.Random.Int( 0, 1 ) == 1; switches[i] = Game.Random.Int( 0, 1 ) == 1; }
		}
		while ( SwitchesDone );
		do
		{
			for ( var i = 0; i < 9; i++ ) { rotatorTarget[i] = Game.Random.Int( 0, 3 ); rotators[i] = Game.Random.Int( 0, 3 ); }
		}
		while ( RotatorsDone );
	}

	void Changed( string sound )
	{
		VotvAudio.Play( sound, WorldPosition, .6f, 1, 400 );
		system.RebuildModal();
	}

	/// <summary>generator.button_activate: works only once all three stages are solved; otherwise it is denied.</summary>
	void Activate()
	{
		if ( !(SineDone && SwitchesDone && RotatorsDone) || Receiver is not { } r )
		{
			VotvAudio.Play( "deny", WorldPosition, .8f, 1, 500 );
			return;
		}
		VotvAudio.Play( "transformer_on", WorldPosition, .9f, 1, 1500 );
		VotvShared.ShowToast( $"TR{Index + 1} generator restarted: power 100%" );
		r.WorldCommand( $"transformer {Index}" );
		system.CloseModal();
	}

	void BuildPanel( Panel root )
	{
		var window = VotvUi.Window( root, $"TRANSFORMER TR{Index + 1}  ·  CONTROL PANEL", system.CloseModal );
		window.Add.Label( "Solve all three stages to unlock Activate.", "dim" );
		var cols = window.Add.Panel( "cols" );

		var one = cols.Add.Panel( "col" );
		Stage( one, "1  ·  SINE WAVE", SineDone );
		one.Add.Label( "TARGET", "dim" );
		Wave( one, sineTarget, new Color( .6f, .65f, .6f ) );
		one.Add.Label( "YOURS", "dim" );
		Wave( one, sine, SineDone ? new Color( .3f, 1f, .4f ) : new Color( 1f, .8f, .25f ) );
		string[] names = { "Amplitude", "Frequency", "Offset" };
		for ( var k = 0; k < 3; k++ )
		{
			var i = k;
			var row = one.Add.Panel( "row" );
			row.Add.Label( $"{names[i]}  {sine[i]}", "name" );
			var (lo, hi) = i == 2 ? (0, 9) : (1, 10);
			VotvUi.Button( row, "-", () => { sine[i] = Math.Max( lo, sine[i] - 1 ); Changed( "tick" ); } );
			VotvUi.Button( row, "+", () => { sine[i] = Math.Min( hi, sine[i] + 1 ); Changed( "tick" ); } );
		}

		var two = cols.Add.Panel( "col" );
		Stage( two, "2  ·  SWITCHES", SwitchesDone );
		two.Add.Label( "TARGET  " + string.Concat( switchTarget.Select( b => b ? "1" : "0" ) ), "dim" );
		var strip = two.Add.Panel( "row" );
		for ( var k = 0; k < 8; k++ )
		{
			var i = k;
			var toggle = VotvUi.Button( strip, switches[i] ? "1" : "0", () => { switches[i] = !switches[i]; Changed( "switch" ); } );
			toggle.Style.Set( "width", "34px" );
			toggle.Style.Set( "justify-content", "center" );
			toggle.Style.FontColor = switches[i] == switchTarget[i] ? new Color( .3f, 1f, .4f ) : new Color( 1f, .45f, .35f );
		}

		var three = cols.Add.Panel( "col" );
		Stage( three, "3  ·  COLOUR ROTATORS", RotatorsDone );
		var pair = three.Add.Panel( "row" );
		Grid( pair, rotatorTarget, null );
		pair.Add.Label( "→", "dim" );
		Grid( pair, rotators, i => { rotators[i] = (rotators[i] + 1) % 4; Changed( "tick" ); } );
		three.Add.Label( "Click a cell to rotate its colour; match the left grid.", "dim" );

		var ready = SineDone && SwitchesDone && RotatorsDone;
		var bottom = window.Add.Panel( "row" );
		VotvUi.Button( bottom, ready ? "ACTIVATE" : "ACTIVATE  (locked)", Activate, ready );
	}

	static void Stage( Panel column, string title, bool done )
	{
		var row = column.Add.Panel( "row" );
		row.Add.Label( title, "name" );
		var mark = row.Add.Label( done ? "✔ SOLVED" : "…", "dim" );
		if ( done ) mark.Style.FontColor = new Color( .3f, 1f, .4f );
	}

	/// <summary>The sine drawn as bars, so no chart widget is needed.</summary>
	static void Wave( Panel parent, int[] knobs, Color color )
	{
		var strip = parent.Add.Panel();
		(strip.Style.FlexDirection, strip.Style.AlignItems, strip.Style.Height) = (FlexDirection.Row, Align.Center, 72);
		for ( var i = 0; i < Bars; i++ )
		{
			var theta = MathF.Tau * (knobs[1] / 2f) * i / Bars + knobs[2] * MathF.PI / 5;
			var bar = strip.Add.Panel();
			(bar.Style.Width, bar.Style.Height, bar.Style.BackgroundColor) = (5, 4 + 32 * (knobs[0] / 10f) * (1 + MathF.Sin( theta )), color);
			bar.Style.MarginRight = 1;
		}
	}

	static void Grid( Panel parent, int[] cells, Action<int> click )
	{
		var grid = parent.Add.Panel( "col" );
		for ( var y = 0; y < 3; y++ )
		{
			var row = grid.Add.Panel( "row" );
			for ( var x = 0; x < 3; x++ )
			{
				var i = y * 3 + x;
				var cell = click is null ? row.Add.Label( " ", "btn" ) : VotvUi.Button( row, " ", () => click( i ) );
				cell.Style.BackgroundColor = Palette[cells[i]];
				cell.Style.Set( "width", "40px" );
				cell.Style.Set( "height", "34px" );
			}
		}
	}

	protected override void OnUpdate()
	{
		var c = Charge;
		// Everyone nearby hears the generator spin up when the host resets it.
		if ( shown >= 0 && c > shown + 5 ) VotvAudio.Play( "transformer_on", WorldPosition, .9f, 1, 1500 );
		var band = Status( c );
		if ( shown < 0 || band != Status( shown ) )
		{
			var color = c <= 0 ? new Color( 1f, .08f, .05f ) : c < 25 ? new Color( 1f, .6f, .05f ) : new Color( .1f, 1f, .2f );
			if ( lamp.IsValid() ) lamp.Tint = color;
			if ( light.IsValid() ) light.LightColor = color * 1.6f;
		}
		shown = c;
		// A tripped transformer blinks.
		if ( light.IsValid() ) light.Enabled = c > 0 || Time.Now % 1 < .5f;
	}
}
