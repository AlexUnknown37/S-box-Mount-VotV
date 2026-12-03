using System;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvTowerPanel : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// The control panel at the top of a coordinate radar tower (<c>cr1</c>..<c>cr3</c>: 8 fuse slots, 4 live at the start, a lights-out
/// ring of 6 switches and a reset lever) or of the radio tower (<c>radio</c>: 6 fuse slots, 3 live, a 5x5 wrap-around lights-out
/// grid). Use with a fuse in hand fits it; use on a broken tower opens the puzzle, and solving it unlocks the repair lever
/// (docs/spec-cctv-towers-weather.md §2.4-2.7). The host's receiver owns the tower state; this sends <c>tower.fuse</c> / <c>tower.repair</c>.
/// </summary>
/// <remarks>
/// shortcut: the puzzle is a window, not the panel's physical switches and lamps; the panel lid montage is skipped, and the fuse
/// a blown slot hands back (fuse_0) is the host's job.
/// </remarks>
[Title( "VotV Tower Panel" ), Category( "Voices of the Void" ), Icon( "cell_tower" )]
public sealed partial class VotvTowerPanel : Component, Component.IPressable
{
	/// <summary>cr1, cr2, cr3 or radio.</summary>
	[Property] public string TowerId { get; set; } = "cr1";

	bool Radio => string.Equals( TowerId, "radio", StringComparison.OrdinalIgnoreCase );
	/// <summary>coordRadarDish.fuses has 8 slots, radiotower.fuses 6.</summary>
	public int Slots => Radio ? 6 : 8;
	const int RingSize = 6, GridSize = 5;

	/// <summary>Live fuses (0..Slots), -1 while the tower is down, or null before the receiver reports.</summary>
	int? Health()
	{
		if ( VotvShared.TowerHealth?.Invoke() is not { } h ) return null;
		return TowerId.ToLowerInvariant() switch { "cr1" => h.Cr1, "cr2" => h.Cr2, "cr3" => h.Cr3, _ => h.Radio };
	}

	protected override void OnStart()
	{
		if ( Components.Get<Collider>( FindMode.EverythingInSelfAndDescendants ).IsValid() ) return;
		var box = AddComponent<BoxCollider>();
		(box.Scale, box.Static) = (new Vector3( 20, 20, 12 ), true);
	}

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e )
	{
		var hp = Health();
		var text = hp is null ? "Control panel" : hp < 0 ? "OFFLINE  ·  fit a fuse or solve the puzzle" : $"Fuses {hp}/{Slots}";
		return new( Radio ? "Radio tower panel" : $"Coordinate radar \"{TowerId}\" panel", "cell_tower", text );
	}

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		var hp = Health();
		if ( VotvShared.HeldItemKind?.Invoke() == VotvItemKind.Fuse )
		{
			if ( hp is { } live && live >= Slots ) { VotvShared.ShowToast( "Fuse slot is occupied" ); return true; }
			VotvShared.ConsumeHeldItem?.Invoke();
			VotvAudio.Play( "drive_in", WorldPosition, .8f, 1, 500 );
			VotvShared.ReceiverCommand?.Invoke( $"tower.fuse {TowerId}" );
			VotvShared.ShowToast( "Fuse fitted" );
			return true;
		}
		if ( hp is >= 0 )
		{
			VotvShared.ShowToast( Radio ? "The tower is fine" : "Coordinate radar is working fine" );
			return true;
		}
		return OpenPuzzle();
	}

	// ---------------------------------------------------------------- the lights-out puzzle

	bool[] lights = Array.Empty<bool>();
	VotvPlayerSystem system;
	string Kind => $"tower {TowerId}";
	bool Open => system.IsValid() && system.ModalKind == Kind;
	int Count => Radio ? GridSize * GridSize : RingSize;

	bool OpenPuzzle()
	{
		system = Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( !system.IsValid() ) return false;
		Scramble( false );
		system.OpenModal( Kind, Build, () => this.IsValid() && Scene.GetAllComponents<PlayerController>().Any( p => !p.IsProxy && p.WorldPosition.Distance( WorldPosition ) < 200 ) );
		return Open;
	}

	/// <summary>Flips switch <paramref name="index"/>: the ring toggles itself and both neighbours, the grid the plus shape, both with wrap-around.</summary>
	void Switch( int index )
	{
		if ( Radio )
		{
			int x = index / GridSize, y = index % GridSize;
			foreach ( var (dx, dy) in new[] { (0, 0), (1, 0), (-1, 0), (0, 1), (0, -1) } )
			{
				var at = (x + dx + GridSize) % GridSize * GridSize + (y + dy + GridSize) % GridSize;
				lights[at] = !lights[at];
			}
		}
		else
		{
			foreach ( var d in new[] { 0, 1, -1 } ) lights[(index + d + RingSize) % RingSize] ^= true;
		}
	}

	/// <summary>Scramble(): start solved, press a random half of the switches (so it is always solvable).</summary>
	void Scramble( bool sound )
	{
		lights = Enumerable.Repeat( true, Count ).ToArray();
		foreach ( var i in Enumerable.Range( 0, Count ).OrderBy( _ => Game.Random.Int( 0, 1_000_000 ) ).Take( Count / 2 ) ) Switch( i );
		if ( lights.All( l => l ) ) Switch( 0 );
		if ( sound ) VotvAudio.Play( "/Game/audio/newsounds/effects/newdesk_panelCoord_stageChange", WorldPosition, .8f, 1, 500 );
	}

	void Flip( int index )
	{
		Switch( index );
		VotvAudio.Play( "click", WorldPosition, .7f, 1, 400 );
		system.RebuildModal();
	}

	void PullLever()
	{
		if ( !lights.All( l => l ) )
		{
			VotvAudio.Play( "/Game/audio/newsounds/effects/newdesk_panelCoord_pingFailed", WorldPosition, .9f, 1, 600 );
			return;
		}
		VotvAudio.Play( "lever", WorldPosition, .8f, 1, 500 );
		VotvAudio.Play( "/Game/audio/newsounds/effects/newdesk_panelCoord_pingSuccess", WorldPosition, 1, 1, 700 );
		VotvShared.ReceiverCommand?.Invoke( $"tower.repair {TowerId}" );
		VotvShared.ShowToast( Radio ? "Radio tower repaired" : $"Coordinate radar {TowerId} repaired" );
		system.CloseModal();
	}

	void Build( Panel root )
	{
		var solved = lights.All( l => l );
		var title = Radio ? "RADIO TOWER  ·  CONTROL PANEL" : $"COORDINATE RADAR {TowerId.ToUpperInvariant()}  ·  CONTROL PANEL";
		var window = VotvUi.Window( root, title, system.CloseModal );
		window.Add.Label( Radio
			? "Each switch flips itself and the four cells around it (the edges wrap). Light every cell, then pull the lever."
			: "Each switch flips itself and the two beside it (the ring wraps). Light every lamp, then pull the lever.", "dim" );
		var board = window.Add.Panel( "col" );
		board.Style.AlignItems = Align.Center;
		var good = Radio ? new Color( .25f, .55f, 1f ) : new Color( .2f, .9f, .25f );
		var bad = new Color( .9f, .15f, .1f );

		Label Cell( Panel row, int i )
		{
			var cell = VotvUi.Button( row, lights[i] ? "●" : "○", () => Flip( i ) );
			cell.Style.FontColor = lights[i] ? good : bad;
			cell.Style.Set( "width", "64px" );
			cell.Style.Set( "height", "48px" );
			cell.Style.Set( "font-size", "28px" );
			cell.Style.Set( "justify-content", "center" );
			cell.Style.Set( "align-items", "center" );
			return cell;
		}

		if ( Radio )
		{
			for ( var y = 0; y < GridSize; y++ )
			{
				var row = board.Add.Panel( "row" );
				for ( var x = 0; x < GridSize; x++ ) Cell( row, x * GridSize + y );
			}
		}
		else
		{
			var row = board.Add.Panel( "row" );
			for ( var i = 0; i < RingSize; i++ )
			{
				var column = row.Add.Panel( "col" );
				column.Style.AlignItems = Align.Center;
				Cell( column, i );
				column.Add.Label( $"Switch [{i}]", "dim" );
			}
		}

		var levers = window.Add.Panel( "row" );
		VotvUi.Button( levers, Radio ? "RESET LEVER (re-scramble)" : "RESET LEVER", () => { Scramble( true ); system.RebuildModal(); } );
		VotvUi.Button( levers, solved ? "PULL LEVER  ·  REPAIR" : "PULL LEVER  (lights are off)", PullLever, solved );
		levers.Add.Label( solved ? "Solved" : $"{lights.Count( l => l )}/{Count} lit", "dim" );
	}
}
