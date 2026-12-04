using System;
using System.Collections.Generic;
using System.Linq;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvServerRack : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// A server rack (serverBox_C: 30 base calc racks a0-0..a6-5 + 24 dish hut servers).
/// When down, blinks red and opens one of VotV 0.9.0n's 8 ui_serverMinigame diagnostics:
/// 0 Math, 1 Wires, 2 Hack, 3 Slider, 4 Maze, 5 Pipe, 6 Simon, 7 Bit-Fit.
/// Solving calls server.fix on the host for everyone.
/// </summary>
[Title( "VotV Server Rack" ), Category( "Voices of the Void" ), Icon( "dns" )]
public sealed partial class VotvServerRack : Component, Component.IPressable
{
	public enum MinigameKind { Math = 0, Wires = 1, Hack = 2, Slider = 3, Maze = 4, Pipe = 5, Simon = 6, BitFit = 7 }

	/// <summary>VotV serverBox.name, e.g. "a4-2".</summary>
	[Property] public string Name { get; set; }
	/// <summary>"server name" commands the host needs: one, sent when the minigame is solved.</summary>
	public const int RepairSteps = 1;
	const float TerminalRange = 190;

	/// <summary>Optional override (-1 = random from all 8 per breakdown) for testing via votv_server_mg.</summary>
	public static int ForcedMinigame = -1;

	[ConCmd( "votv_server_mg" )]
	public static void SetMinigameCommand( int kind = -1 )
	{
		ForcedMinigame = kind is >= 0 and <= 7 ? kind : -1;
		VotvShared.ShowToast( ForcedMinigame < 0 ? "Server minigame: random (all 8)" : $"Server minigame forced: {(MinigameKind)ForcedMinigame}" );
	}

	VotvReceiver receiver;
	VotvReceiver Receiver => receiver.IsValid() ? receiver : (receiver = VotvReceiver.Of( Scene ));
	bool Down => Receiver?.Controls.DownServers?.Contains( Name ) == true;
	public bool IsDown => Down;

	public static VotvServerRack FindNearestBroken( Scene scene, Vector3 from, Func<VotvServerRack, bool> skip = null ) =>
		scene?.GetAllComponents<VotvServerRack>().Where( r => r.Down && (skip == null || !skip( r )) ).MinBy( r => r.WorldPosition.DistanceSquared( from ) );

	public bool RepairByRobot()
	{
		if ( !Networking.IsHost || Receiver is not { } rec || !rec.RobotRepair( Name ) ) return false;
		VotvAudio.PlayNetworked( "/Game/audio/newsounds/effects/newdesk_panelCoord_pingSuccess", WorldPosition, 1, 1, 600 );
		return true;
	}

	bool? shown;
	PointLight alarm;

	protected override void OnStart()
	{
		var box = AddComponent<BoxCollider>();
		(box.Center, box.Scale, box.Static) = (Vector3.Up * 95 * UnrealSpace.Scale, new Vector3( 72, 96, 190 ) * UnrealSpace.Scale, true);
	}

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		VotvShared.HeldItemKind?.Invoke() == VotvItemKind.Floppy ? new( $"Server {Name}", "save", "Insert floppy" )
		: Down ? new( $"Server {Name}", "dns", "DOWN  ·  Run diagnostics" )
		: new( $"Server {Name}", "dns", "ONLINE" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } player || Receiver is null ) return false;
		if ( VotvShared.HeldItemKind?.Invoke() == VotvItemKind.Floppy ) return VotvWorldSync.InsertHeldFloppy( GameObject );
		if ( !Down )
		{
			VotvAudio.Play( "server_beep", WorldPosition, .6f, 1, 500 );
			VotvShared.ShowToast( $"Server {Name}: ONLINE  ·  health 4\\4" );
			return true;
		}
		return OpenTerminal( player );
	}

	protected override void OnUpdate()
	{
		UpdateTerminal();
		var down = Down;
		if ( shown != down )
		{
			if ( shown != null ) VotvAudio.Play( down ? "server_down" : "server_beep", WorldPosition, .8f, 1, 900 );
			shown = down;
			if ( down && !alarm.IsValid() )
			{
				var (lamp, light) = VotvTransformer.Lamp( GameObject, Vector3.Up * 195 * UnrealSpace.Scale, 1.5f, radius: 22f );
				alarm = light;
				alarm.LightColor = new Color( 1f, .08f, .05f ) * 1.8f;
				if ( lamp.IsValid() ) lamp.Tint = new Color( 1f, .08f, .05f );
			}
			if ( !down && alarm.IsValid() ) { alarm.GameObject.Destroy(); alarm = null; }
		}
		if ( alarm.IsValid() ) alarm.Enabled = Time.Now % 1 < .5f;
	}

	// ---------------------------------------------------------------- shared minigame state

	MinigameKind kind;
	bool? solved;
	RealTimeSince sinceOpened, sinceResult;
	VotvPlayerSystem terminal;

	// 0 Math
	readonly record struct Problem( int A, bool Plus, int B )
	{
		public int Answer => Math.Abs( Plus ? A + B : A - B ) % 10;
		public override string ToString() => $"{A} {(Plus ? '+' : '-')} {B}";
	}
	const int MathRows = 8;
	readonly Problem[] problems = new Problem[MathRows];
	readonly int[] typed = new int[MathRows];
	int mathRow;

	// 1 Wires
	static readonly (string Name, Color Color)[] WirePalette =
	{
		("RED", new( .95f, .25f, .25f )), ("YEL", new( .95f, .85f, .2f )),
		("GRN", new( .25f, .9f, .35f )), ("CYN", new( .2f, .85f, .95f )),
	};
	readonly int[] wireLeft = new int[4], wireRight = new int[4], wireLink = new int[4];
	int wirePick = -1;

	// 2 Hack (4x4 hex matrix, click 3 target codes in order)
	readonly string[] hackCells = new string[16];
	readonly int[] hackTargets = new int[3];
	int hackStep;

	// 3 Slider (4 bars 0..10 matching targets)
	readonly int[] sliderVal = new int[4], sliderTarget = new int[4];

	// 4 Maze (5x5 packet router from (0,0) to (4,4))
	readonly bool[] mazeWall = new bool[25];
	int mazeX, mazeY;

	// 5 Pipe (3x3 rotating conduit from left of (0,1) to right of (2,1))
	// Each tile has shape (0 = straight, 1 = elbow) and rotation 0..3 (90 deg CW).
	readonly int[] pipeShape = new int[9], pipeRot = new int[9];

	// 6 Simon (4 pads, 4-step sequence)
	static readonly (string Name, Color Color)[] SimonPads =
	{
		("RED", new( .9f, .22f, .22f )), ("GRN", new( .22f, .85f, .32f )),
		("BLU", new( .25f, .5f, .95f )), ("YEL", new( .95f, .82f, .2f )),
	};
	readonly int[] simonSeq = new int[4];
	int simonLen, simonInput, simonFlash = -1;
	float simonTimer;
	bool simonShowing;

	// 7 BitFit (8-bit XOR register: mask XOR switches == target)
	int bitMask, bitTarget, bitSwitches;

	string TerminalKind => $"server {Name}";
	bool TerminalOpen => terminal.IsValid() && terminal.ModalKind == TerminalKind;

	/// <param name="minigame">VotV's serverBox @minigame (0-7, the same order as <see cref="MinigameKind"/>), or -1 for a random one.</param>
	internal bool OpenTerminal( PlayerController player, int minigame = -1 )
	{
		var system = Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( !system.IsValid() ) return false;
		kind = ForcedMinigame is >= 0 and <= 7 ? (MinigameKind)ForcedMinigame : minigame is >= 0 and <= 7 ? (MinigameKind)minigame : (MinigameKind)Random.Shared.Next( 8 );
		Prepare( kind );
		(solved, sinceOpened, terminal) = (null, 0, system);
		system.OpenModal( TerminalKind, Build,
			() => this.IsValid() && player.IsValid() && player.WorldPosition.Distance( WorldPosition ) < TerminalRange && (Down || solved != null) );
		if ( !TerminalOpen ) return false;
		VotvAudio.Play( "server_beep", WorldPosition, .6f, 1, 500 );
		return true;
	}

	void Prepare( MinigameKind g )
	{
		var rng = Random.Shared;
		switch ( g )
		{
			case MinigameKind.Math:
				for ( var i = 0; i < MathRows; i++ )
					problems[i] = new( rng.Next( 10 ), rng.Next( 2 ) == 1, rng.Next( 10 ) );
				mathRow = 0;
				break;

			case MinigameKind.Wires:
				for ( var i = 0; i < 4; i++ ) { wireLeft[i] = i; wireRight[i] = i; wireLink[i] = -1; }
				for ( var i = 3; i > 0; i-- ) { var j = rng.Next( i + 1 ); (wireLeft[i], wireLeft[j]) = (wireLeft[j], wireLeft[i]); }
				for ( var i = 3; i > 0; i-- ) { var j = rng.Next( i + 1 ); (wireRight[i], wireRight[j]) = (wireRight[j], wireRight[i]); }
				wirePick = -1;
				break;

			case MinigameKind.Hack:
			{
				var used = new HashSet<string>();
				for ( var i = 0; i < 16; i++ )
				{
					string code;
					do { code = $"{rng.Next( 256 ):X2}"; } while ( !used.Add( code ) );
					hackCells[i] = code;
				}
				var picks = Enumerable.Range( 0, 16 ).OrderBy( _ => rng.Next() ).Take( 3 ).ToArray();
				Array.Copy( picks, hackTargets, 3 );
				hackStep = 0;
				break;
			}

			case MinigameKind.Slider:
				for ( var i = 0; i < 4; i++ )
				{
					sliderTarget[i] = rng.Next( 1, 10 );
					do { sliderVal[i] = rng.Next( 0, 11 ); } while ( sliderVal[i] == sliderTarget[i] );
				}
				break;

			case MinigameKind.Maze:
			{
				Array.Fill( mazeWall, true );
				// Carve a guaranteed winding path from (0,0) to (4,4), then open a few side cells.
				int x = 0, y = 0;
				mazeWall[0] = false;
				while ( x < 4 || y < 4 )
				{
					if ( x < 4 && (y == 4 || rng.Next( 2 ) == 0) ) x++; else y++;
					mazeWall[y * 5 + x] = false;
				}
				for ( var i = 0; i < 25; i++ ) if ( mazeWall[i] && rng.NextDouble() < .3 ) mazeWall[i] = false;
				mazeX = mazeY = 0;
				break;
			}

			case MinigameKind.Pipe:
			{
				// Guaranteed path: (0,1) -> (1,1) -> (1,0) -> (2,0) -> (2,1) (or bottom detour), then scramble rotations.
				bool top = rng.Next( 2 ) == 0;
				int[] shapes = top
					? new[] { 1, 1, 1, 0, 1, 1, 0, 0, 1 }
					: new[] { 0, 0, 1, 0, 1, 1, 1, 1, 1 };
				// Exact elbow/straight path:
				// Straight row (0,1)->(1,1)->(2,1) or detour via top/bottom:
				Array.Fill( pipeShape, 0 );
				if ( top )
				{
					// (0,1) L->U elbow, (0,0) D->R elbow, (1,0) L->R straight, (2,0) L->D elbow, (2,1) U->R elbow
					pipeShape[3] = 1; pipeShape[0] = 1; pipeShape[1] = 0; pipeShape[2] = 1; pipeShape[5] = 1;
					pipeShape[4] = 1; pipeShape[6] = 0; pipeShape[7] = 1; pipeShape[8] = 0;
				}
				else
				{
					// (0,1) L->D elbow, (0,2) U->R elbow, (1,2) L->R straight, (2,2) L->U elbow, (2,1) D->R elbow
					pipeShape[3] = 1; pipeShape[6] = 1; pipeShape[7] = 0; pipeShape[8] = 1; pipeShape[5] = 1;
					pipeShape[4] = 1; pipeShape[0] = 0; pipeShape[1] = 1; pipeShape[2] = 0;
				}
				for ( var i = 0; i < 9; i++ ) pipeRot[i] = rng.Next( 4 );
				if ( PipeSolved() ) pipeRot[3] = (pipeRot[3] + 1) % 4;
				break;
			}

			case MinigameKind.Simon:
				for ( var i = 0; i < 4; i++ ) simonSeq[i] = rng.Next( 4 );
				simonLen = 2;
				StartSimonPlayback();
				break;

			case MinigameKind.BitFit:
				bitMask = rng.Next( 1, 255 );
				bitTarget = rng.Next( 1, 255 );
				if ( bitTarget == bitMask ) bitTarget ^= 0x5A;
				bitSwitches = 0;
				break;
		}
	}

	void StartSimonPlayback()
	{
		simonInput = 0;
		simonShowing = true;
		simonFlash = -1;
		simonTimer = .35f;
	}

	void UpdateTerminal()
	{
		if ( !TerminalOpen ) return;
		if ( solved != null )
		{
			if ( sinceResult > 1 ) terminal.CloseModal();
			return;
		}
		if ( kind == MinigameKind.Math )
		{
			for ( var digit = 0; digit <= 9; digit++ )
				if ( Input.Keyboard.Pressed( $"{digit}" ) || Input.Keyboard.Pressed( $"KP_{digit}" ) )
					TypeMath( digit );
			if ( Input.Keyboard.Pressed( "enter" ) || Input.Keyboard.Pressed( "KP_ENTER" ) ) SubmitMath();
			else if ( Input.Keyboard.Pressed( "backspace" ) ) EraseMath( 1 );
		}
		else if ( kind == MinigameKind.Maze )
		{
			if ( Input.Keyboard.Pressed( "W" ) || Input.Keyboard.Pressed( "UP" ) ) MoveMaze( 0, -1 );
			else if ( Input.Keyboard.Pressed( "S" ) || Input.Keyboard.Pressed( "DOWN" ) ) MoveMaze( 0, 1 );
			else if ( Input.Keyboard.Pressed( "A" ) || Input.Keyboard.Pressed( "LEFT" ) ) MoveMaze( -1, 0 );
			else if ( Input.Keyboard.Pressed( "D" ) || Input.Keyboard.Pressed( "RIGHT" ) ) MoveMaze( 1, 0 );
		}
		else if ( kind == MinigameKind.Simon && simonShowing )
		{
			simonTimer -= Time.Delta;
			if ( simonTimer <= 0 )
			{
				if ( simonFlash >= 0 )
				{
					simonFlash = -1;
					simonInput++;
					if ( simonInput >= simonLen ) { simonShowing = false; simonInput = 0; }
					else simonTimer = .18f;
				}
				else
				{
					simonFlash = simonSeq[simonInput];
					simonTimer = .42f;
					VotvAudio.Play( "server_beep", WorldPosition, .55f, .85f + simonFlash * .18f, 500 );
				}
				terminal.RebuildModal();
			}
		}
	}

	void Click( float pitch = 1f )
	{
		VotvAudio.Play( "server_beep", WorldPosition, .5f, pitch, 500 );
		terminal.RebuildModal();
	}

	void Finish( bool correct )
	{
		solved = correct;
		sinceResult = 0;
		VotvAudio.Play( $"/Game/audio/newsounds/effects/newdesk_panelCoord_ping{(correct ? "Success" : "Failed")}", WorldPosition, 1, 1, 600 );
		if ( correct )
		{
			Receiver?.WorldCommand( $"server {Name}" );
			VotvAudio.PlayNetworked( "server_fix", WorldPosition, .7f, 1, 600 );
		}
		terminal.RebuildModal();
	}

	// ---- minigame actions

	void TypeMath( int digit ) { if ( solved == null && mathRow < MathRows ) { typed[mathRow++] = digit; Click(); } }
	void EraseMath( int count ) { if ( solved == null && mathRow > 0 ) { mathRow = Math.Max( 0, mathRow - count ); Click(); } }
	void SubmitMath()
	{
		if ( solved != null || mathRow < MathRows || !TerminalOpen ) return;
		var ok = true;
		for ( var i = 0; i < MathRows; i++ ) ok &= typed[i] == problems[i].Answer;
		Finish( ok );
	}

	void MoveMaze( int dx, int dy )
	{
		int nx = mazeX + dx, ny = mazeY + dy;
		if ( nx is < 0 or >= 5 || ny is < 0 or >= 5 || mazeWall[ny * 5 + nx] ) return;
		(mazeX, mazeY) = (nx, ny);
		if ( mazeX == 4 && mazeY == 4 ) Finish( true );
		else Click();
	}

	// Pipe port bitmask: 1=Up, 2=Right, 4=Down, 8=Left
	static int PipeMask( int shape, int rot )
	{
		int baseMask = shape == 0 ? (8 | 2) : (1 | 2); // straight L-R, elbow U-R
		int m = baseMask;
		for ( var r = 0; r < (rot & 3); r++ )
			m = ((m & 1) << 1) | ((m & 2) << 1) | ((m & 4) << 1) | ((m & 8) >> 3);
		return m;
	}

	bool PipeSolved()
	{
		// Must enter (0,1) from Left (bit 8) and exit (2,1) to Right (bit 2).
		if ( (PipeMask( pipeShape[3], pipeRot[3] ) & 8) == 0 ) return false;
		var visited = new bool[9];
		var q = new Queue<int>();
		q.Enqueue( 3 );
		visited[3] = true;
		int[] dxs = { 0, 1, 0, -1 }, dys = { -1, 0, 1, 0 }, bits = { 1, 2, 4, 8 }, opp = { 4, 8, 1, 2 };
		while ( q.Count > 0 )
		{
			var cur = q.Dequeue();
			int cx = cur % 3, cy = cur / 3;
			int mask = PipeMask( pipeShape[cur], pipeRot[cur] );
			if ( cur == 5 && (mask & 2) != 0 ) return true;
			for ( var d = 0; d < 4; d++ )
			{
				if ( (mask & bits[d]) == 0 ) continue;
				int nx = cx + dxs[d], ny = cy + dys[d];
				if ( nx is < 0 or >= 3 || ny is < 0 or >= 3 ) continue;
				int next = ny * 3 + nx;
				if ( visited[next] || (PipeMask( pipeShape[next], pipeRot[next] ) & opp[d]) == 0 ) continue;
				visited[next] = true;
				q.Enqueue( next );
			}
		}
		return false;
	}

	static string PipeGlyph( int shape, int rot ) => PipeMask( shape, rot ) switch
	{
		1 | 4 => "│", 2 | 8 => "─",
		1 | 2 => "└", 2 | 4 => "┌", 4 | 8 => "┐", 8 | 1 => "┘",
		_ => "+",
	};

	// ---------------------------------------------------------------- UI builder

	void Build( Panel root )
	{
		var window = VotvUi.Window( root, $"SERVER {Name}  ·  {kind.ToString().ToUpperInvariant()} DIAGNOSTICS", terminal.CloseModal );
		if ( solved is { } result )
		{
			var text = window.Add.Label( result ? $"SERVER RESTORED  ({sinceOpened.Relative:0.0} s)" : "VERIFICATION FAILED", "name" );
			text.Style.FontColor = result ? new Color( .4f, 1f, .5f ) : new Color( 1f, .3f, .25f );
			text.Style.Set( "font-size", "24px" );
			return;
		}

		switch ( kind )
		{
			case MinigameKind.Math: BuildMath( window ); break;
			case MinigameKind.Wires: BuildWires( window ); break;
			case MinigameKind.Hack: BuildHack( window ); break;
			case MinigameKind.Slider: BuildSlider( window ); break;
			case MinigameKind.Maze: BuildMaze( window ); break;
			case MinigameKind.Pipe: BuildPipe( window ); break;
			case MinigameKind.Simon: BuildSimon( window ); break;
			case MinigameKind.BitFit: BuildBitFit( window ); break;
		}
	}

	void BuildMath( Panel window )
	{
		window.Add.Label( "Answer each row with ONE digit: the last digit of the result, ignoring any minus sign.", "dim" );
		var columns = window.Add.Panel( "cols" );
		var list = columns.Add.Panel( "col" );
		for ( var i = 0; i < MathRows; i++ )
		{
			var line = list.Add.Label( $"{(i == mathRow ? ">" : " ")}  {problems[i]}  =  {(i < mathRow ? $"{typed[i]}" : "_")}", "name" );
			line.Style.FontColor = i == mathRow ? new Color( 1f, .25f, 1f ) : new Color( 1f, .9f, .25f );
			line.Style.Set( "font-size", "22px" );
			line.Style.Set( "white-space", "pre" );
		}
		var pad = columns.Add.Panel( "col" );
		Panel keys = null;
		var cell = 0;
		void Key( string text, Action press, bool enabled = true )
		{
			if ( cell++ % 3 == 0 ) keys = pad.Add.Panel( "row" );
			var button = VotvUi.Button( keys, text, press, enabled );
			button.Style.Set( "width", "80px" );
			button.Style.Set( "justify-content", "center" );
			button.Style.Set( "font-size", "22px" );
		}
		foreach ( var digit in new[] { 7, 8, 9, 4, 5, 6, 1, 2, 3 } ) Key( $"{digit}", () => TypeMath( digit ), mathRow < MathRows );
		Key( "CLEAR", () => EraseMath( MathRows ) );
		Key( "0", () => TypeMath( 0 ), mathRow < MathRows );
		Key( "ENTER", SubmitMath, mathRow >= MathRows );
		pad.Add.Label( "Number keys / numpad  ·  Backspace  ·  Enter  ·  Esc cancels", "dim" );
	}

	void BuildWires( Panel window )
	{
		window.Add.Label( "Select a colored terminal on the left, then click its matching socket on the right.", "dim" );
		var cols = window.Add.Panel( "cols" );
		var leftCol = cols.Add.Panel( "col" );
		var rightCol = cols.Add.Panel( "col" );
		for ( var i = 0; i < 4; i++ )
		{
			var li = i;
			var lc = WirePalette[wireLeft[li]];
			var linked = wireLink[li] >= 0;
			var lb = VotvUi.Button( leftCol, $"{(wirePick == li ? "> " : "")}{lc.Name}{(linked ? "  [OK]" : "")}", () => { wirePick = li; Click(); }, !linked );
			lb.Style.FontColor = lc.Color;
			lb.Style.Set( "width", "160px" );
			lb.Style.Set( "font-size", "20px" );

			var ri = i;
			var rc = WirePalette[wireRight[ri]];
			var rLinked = Array.IndexOf( wireLink, ri ) >= 0;
			var rb = VotvUi.Button( rightCol, $"{rc.Name}{(rLinked ? "  [OK]" : "")}", () =>
			{
				if ( wirePick < 0 ) return;
				if ( wireLeft[wirePick] == wireRight[ri] )
				{
					wireLink[wirePick] = ri;
					wirePick = -1;
					if ( wireLink.All( x => x >= 0 ) ) Finish( true );
					else Click( 1.2f );
				}
				else Finish( false );
			}, !rLinked && wirePick >= 0 );
			rb.Style.FontColor = rc.Color;
			rb.Style.Set( "width", "160px" );
			rb.Style.Set( "font-size", "20px" );
		}
	}

	void BuildHack( Panel window )
	{
		var seq = string.Join( "  →  ", hackTargets.Select( ( idx, n ) => n < hackStep ? $"[{hackCells[idx]}]" : hackCells[idx] ) );
		window.Add.Label( $"Select target hex codes in order:  {seq}", "name" );
		for ( var r = 0; r < 4; r++ )
		{
			var rowPanel = window.Add.Panel( "row" );
			for ( var c = 0; c < 4; c++ )
			{
				var idx = r * 4 + c;
				var done = Array.IndexOf( hackTargets, idx ) is var pos && pos >= 0 && pos < hackStep;
				var btn = VotvUi.Button( rowPanel, hackCells[idx], () =>
				{
					if ( idx == hackTargets[hackStep] )
					{
						hackStep++;
						if ( hackStep >= 3 ) Finish( true );
						else Click( 1.15f );
					}
					else Finish( false );
				}, !done );
				btn.Style.Set( "width", "76px" );
				btn.Style.Set( "justify-content", "center" );
				btn.Style.Set( "font-size", "20px" );
				if ( done ) btn.Style.FontColor = new Color( .4f, 1f, .5f );
			}
		}
	}

	void BuildSlider( Panel window )
	{
		window.Add.Label( "Align all four frequency sliders to their target values.", "dim" );
		for ( var i = 0; i < 4; i++ )
		{
			var idx = i;
			var rowPanel = window.Add.Panel( "row" );
			var match = sliderVal[idx] == sliderTarget[idx];
			var lbl = rowPanel.Add.Label( $"CH{idx + 1}  [{sliderVal[idx],2} / {sliderTarget[idx],2}]", "name" );
			lbl.Style.Set( "width", "150px" );
			lbl.Style.FontColor = match ? new Color( .4f, 1f, .5f ) : new Color( 1f, .9f, .3f );
			VotvUi.Button( rowPanel, " - ", () => { sliderVal[idx] = Math.Max( 0, sliderVal[idx] - 1 ); CheckSliders(); } );
			VotvUi.Button( rowPanel, " + ", () => { sliderVal[idx] = Math.Min( 10, sliderVal[idx] + 1 ); CheckSliders(); } );
		}
	}

	void CheckSliders()
	{
		var ok = true;
		for ( var i = 0; i < 4; i++ ) ok &= sliderVal[i] == sliderTarget[i];
		if ( ok ) Finish( true );
		else Click();
	}

	void BuildMaze( Panel window )
	{
		window.Add.Label( "Route packet [P] to exit [E] using WASD / arrows or clicking adjacent open cells.", "dim" );
		for ( var y = 0; y < 5; y++ )
		{
			var rowPanel = window.Add.Panel( "row" );
			for ( var x = 0; x < 5; x++ )
			{
				int cx = x, cy = y;
				bool wall = mazeWall[cy * 5 + cx];
				bool playerHere = cx == mazeX && cy == mazeY;
				bool exit = cx == 4 && cy == 4;
				bool adj = !wall && Math.Abs( cx - mazeX ) + Math.Abs( cy - mazeY ) == 1;
				var glyph = playerHere ? "P" : exit ? "E" : wall ? "■" : "·";
				var btn = VotvUi.Button( rowPanel, glyph, () => MoveMaze( cx - mazeX, cy - mazeY ), adj );
				btn.Style.Set( "width", "54px" );
				btn.Style.Set( "justify-content", "center" );
				btn.Style.Set( "font-size", "22px" );
				btn.Style.FontColor = playerHere ? new Color( .3f, 1f, .4f ) : exit ? new Color( .2f, .9f, 1f ) : wall ? new Color( .35f, .35f, .38f ) : Color.White;
			}
		}
	}

	void BuildPipe( Panel window )
	{
		window.Add.Label( "Click conduits to rotate 90° and connect IN (left of row 2) to OUT (right of row 2).", "dim" );
		for ( var y = 0; y < 3; y++ )
		{
			var rowPanel = window.Add.Panel( "row" );
			var lead = rowPanel.Add.Label( y == 1 ? "IN →" : "    ", "name" );
			lead.Style.Set( "width", "56px" );
			lead.Style.FontColor = new Color( .3f, 1f, .4f );
			for ( var x = 0; x < 3; x++ )
			{
				int idx = y * 3 + x;
				var btn = VotvUi.Button( rowPanel, PipeGlyph( pipeShape[idx], pipeRot[idx] ), () =>
				{
					pipeRot[idx] = (pipeRot[idx] + 1) % 4;
					if ( PipeSolved() ) Finish( true );
					else Click();
				} );
				btn.Style.Set( "width", "66px" );
				btn.Style.Set( "justify-content", "center" );
				btn.Style.Set( "font-size", "28px" );
			}
			var trail = rowPanel.Add.Label( y == 1 ? "→ OUT" : "     ", "name" );
			trail.Style.Set( "width", "64px" );
			trail.Style.FontColor = new Color( .2f, .9f, 1f );
		}
	}

	void BuildSimon( Panel window )
	{
		window.Add.Label( simonShowing ? $"WATCH SEQUENCE ({simonLen}/4)..." : $"REPEAT SEQUENCE ({simonInput}/{simonLen})", "name" );
		var rowPanel = window.Add.Panel( "row" );
		for ( var i = 0; i < 4; i++ )
		{
			var idx = i;
			var pad = SimonPads[idx];
			var lit = simonFlash == idx;
			var btn = VotvUi.Button( rowPanel, lit ? $"[{pad.Name}]" : pad.Name, () =>
			{
				if ( simonShowing ) return;
				if ( idx == simonSeq[simonInput] )
				{
					simonInput++;
					if ( simonInput >= simonLen )
					{
						if ( simonLen >= 4 ) Finish( true );
						else { simonLen++; StartSimonPlayback(); Click( 1.25f ); }
					}
					else Click( .85f + idx * .18f );
				}
				else Finish( false );
			}, !simonShowing );
			btn.Style.Set( "width", "100px" );
			btn.Style.Set( "justify-content", "center" );
			btn.Style.Set( "font-size", "20px" );
			btn.Style.FontColor = lit ? Color.White : pad.Color;
			if ( lit ) btn.Style.BackgroundColor = pad.Color;
		}
	}

	void BuildBitFit( Panel window )
	{
		int current = bitMask ^ bitSwitches;
		window.Add.Label( $"Toggle bits so (MASK XOR SWITCHES) equals TARGET.", "dim" );
		window.Add.Label( $"MASK:    {Convert.ToString( bitMask, 2 ).PadLeft( 8, '0' )}   (0x{bitMask:X2})", "name" );
		window.Add.Label( $"TARGET:  {Convert.ToString( bitTarget, 2 ).PadLeft( 8, '0' )}   (0x{bitTarget:X2})", "name" );
		var curLbl = window.Add.Label( $"RESULT:  {Convert.ToString( current, 2 ).PadLeft( 8, '0' )}   (0x{current:X2})", "name" );
		curLbl.Style.FontColor = current == bitTarget ? new Color( .4f, 1f, .5f ) : new Color( 1f, .9f, .3f );
		var rowPanel = window.Add.Panel( "row" );
		for ( var b = 7; b >= 0; b-- )
		{
			int bit = 1 << b;
			bool on = (bitSwitches & bit) != 0;
			var btn = VotvUi.Button( rowPanel, on ? "1" : "0", () =>
			{
				bitSwitches ^= bit;
				if ( (bitMask ^ bitSwitches) == bitTarget ) Finish( true );
				else Click();
			} );
			btn.Style.Set( "width", "44px" );
			btn.Style.Set( "justify-content", "center" );
			btn.Style.Set( "font-size", "22px" );
			btn.Style.FontColor = on ? new Color( .4f, 1f, .5f ) : new Color( .7f, .7f, .7f );
		}
	}
}
