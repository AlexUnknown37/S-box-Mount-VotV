using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Vec = System.Numerics.Vector2;

namespace Votv.Signals;

/// <summary>A satellite dish as the terminals see it. Names come from the cooked dish_C.key ("dish_bravo").</summary>
public sealed class Dish( int index, string key, string actor )
{
	public int Index => index;
	public string Key => key;
	/// <summary>untitled_1 actor name, e.g. "dish6".</summary>
	public string Actor => actor;
	public string Name => key["dish_".Length..];
	public string Upper => Name.ToUpperInvariant();
	public float Calibration { get; set; } = 1;
	public float Level { get; set; } = 1;
	public bool LosePrec { get; set; } = true;
	public bool Moving { get; set; }
	public bool Broken { get; set; }
	/// <summary>dish.hashcode: 706 characters, regenerated at every day rollover; empty until the first one.</summary>
	public string Hashcode { get; set; } = "";
	/// <summary>The disc in this dish's server box (serverBox floppy slot), or null.</summary>
	public Floppy Floppy { get; set; }
	/// <summary>serverBox upgrades 0–3: sv.request packet success lerp(0.5, 1, upgrades/3).</summary>
	public int ServerUpgrades { get; set; }
	/// <summary>World position in Unreal metres (X north, Y east), for the radar and compass.</summary>
	public float X { get; set; }
	public float Y { get; set; }
	public bool Matches( string text ) => text.Equals( Name, StringComparison.OrdinalIgnoreCase )
		|| text.Equals( key, StringComparison.OrdinalIgnoreCase ) || text.Equals( actor, StringComparison.OrdinalIgnoreCase );
}

/// <summary>
/// One SAT console's session. VotV shares a single log between all 25 consoles; per-console logs stop two
/// operators from fighting over it. Lines use VotV's rich-text tags: &lt;g&gt;green&lt;/&gt;, r, c, y, gr, lgr.
/// </summary>
public sealed class Terminal( string name, Dish dish )
{
	public string Name => name;
	public Dish Dish => dish;
	public int Version { get; private set; }
	readonly List<string> lines = new();
	internal readonly List<(float At, Action Run)> Steps = new();
	internal float ScheduleAt;
	internal Dish Calibrating, LastServer;
	internal Queue<Dish> CalibrationQueue;
	internal float CalibrationTimer;
	public bool Busy => Steps.Count > 0 || Calibrating != null;
	public string Log => string.Join( "\n", lines );
	public IReadOnlyList<string> Lines => lines;

	internal void Write( string text )
	{
		foreach ( var line in text.Split( '\n' ) ) lines.Add( line );
		// VotV keeps the last 3000 characters; keep whole lines.
		while ( lines.Count > 1 && (lines.Count > 80 || lines.Sum( l => l.Length + 1 ) > 3000) ) lines.RemoveAt( 0 );
		Version++;
	}

	internal void Clear() { lines.Clear(); Version++; }
}

public sealed partial class SignalReceiver
{
	/// <summary>dish_C.key by dish_C.index, read from untitled_1. "Alpha" is the root base itself.</summary>
	public static readonly string[] DishKeys =
	{
		"dish_bravo", "dish_charlie", "dish_delta", "dish_echo", "dish_foxtrot", "dish_golf", "dish_hotel", "dish_india",
		"dish_juliett", "dish_kilo", "dish_lima", "dish_mike", "dish_november", "dish_oscar", "dish_papa", "dish_quebec",
		"dish_romeo", "dish_sierra", "dish_tango", "dish_uniform", "dish_victor", "dish_whiskey", "dish_xray", "dish_yankee",
	};

	/// <summary>untitled_1 actor name by dish_C.index (dish6 has no index property, so it is the default 0).</summary>
	public static readonly string[] DishActors =
	{
		"dish6", "dish5", "dish4", "dish2", "dish_2", "dish3", "dish7", "dish8", "dish9", "dish10", "dish11", "dish12",
		"dish13", "dish14", "dish15", "dish16", "dish17", "dish23", "dish18", "dish22", "dish19", "dish24_FIX_ME", "dish20", "dish21_FIX_ME",
	};

	public static readonly string[] HelpLines =
	{
		"<c>clr</> - clear screen", "<c>sv.ping [name]</> - ping the server(s)",
		"<c>sv.check [name]</> - server status", "<c>sv.upgrades</> - server upgrades",
		"<c>sv.target name|reset</> - compass target", "<c>pos.target X:Y|reset</> - target coordinates",
		"<c>sv.hash</> - satellite hashcode (dish consoles)", "<c>sv.request</> - export hashcode to floppy",
		"<c>sv.eject</> - eject server floppy", "<c>sd.cal [name]</> - calibrate satellite",
		"<c>sd.calch</> - satellite calibration", "<c>sd.calall</> - calibrate all",
		"<c>tr.check</> - transformers status", "<c>tw.check</> - radio tower status",
		"<c>cr.check</> - coordinate radars", "<c>time</> - current time",
		"<c>rd.filter group</> - radar entities (cams orgs bcns macs)", "<c>rd.cleartrack</> - clear radar tracks",
		"<c>scr</> - display mode", "<c>snd.toggle</> - toggle terminal audio",
	};

	public bool TerminalMuted { get; private set; }
	public int RadarClearSerial { get; private set; }

	static readonly (string Key, string Name)[] FilterGroups = { ("cams", "Cameras"), ("orgs", "Organic"), ("bcns", "Beacons"), ("macs", "Machines") };
	readonly bool[] filters = { true, true, true, true };
	readonly List<Terminal> terminals = new();
	public string TargetName { get; private set; }
	public Vec? TargetPosition { get; private set; }

	public void MarkListsChanged() => ListsVersion++;

	public Dish FindDish( string name ) => Dishes.FirstOrDefault( d => d.Matches( name ) );

	public Terminal OpenTerminal( Dish dish )
	{
		var terminal = new Terminal( dish?.Name ?? "root", dish );
		terminal.Write( "<gr>console begin</>" );
		terminal.Write( "Type <c>help</> for a list of commands" );
		terminals.Add( terminal );
		return terminal;
	}

	readonly List<(Dish Dish, Floppy Floppy)> ejected = new();
	/// <summary>Floppies sv.eject took out of a server box since the last call (the host spawns them at the console).</summary>
	public List<(Dish Dish, Floppy Floppy)> TakeEjected()
	{
		var taken = ejected.ToList();
		ejected.Clear();
		return taken;
	}

	/// <summary>serverBox.pocessFloppy: puts a disc in a dish's server box; null when accepted, else the refusal hint.</summary>
	public string InsertFloppy( Dish dish, Floppy floppy )
	{
		if ( dish == null || floppy == null ) return "Server not found";
		if ( floppy.Zip ) return "This disc is not compatible with the server";
		if ( dish.Floppy != null ) return "Floppy disc slot is busy";
		dish.Floppy = floppy;
		return null;
	}

	bool ToggleFilter( string group )
	{
		var i = Array.FindIndex( FilterGroups, g => g.Key == group );
		if ( i < 0 ) return false;
		filters[i] = !filters[i];
		return true;
	}

	static void After( Terminal t, float clockNow, float delay, Action run )
	{
		t.ScheduleAt = Math.Max( t.ScheduleAt, clockNow ) + delay;
		t.Steps.Add( (t.ScheduleAt, run) );
	}

	void TickTerminals( float dt )
	{
		foreach ( var t in terminals )
		{
			// Steps can schedule more steps, so run them one at a time in order.
			while ( t.Steps.Count > 0 && t.Steps[0].At <= clock )
			{
				var step = t.Steps[0];
				t.Steps.RemoveAt( 0 );
				step.Run();
			}
			if ( t.Calibrating is not { } dish ) continue;
			dish.Calibration = Math.Min( 1, dish.Calibration + dt / 60 );
			if ( dish.Calibration >= 1 )
			{
				t.Write( $"<y>Satellite precision</> [<g>100%</>] <c>{dish.Upper}</>" );
				t.Write( "<g>Completed</>" );
				t.Calibrating = null;
				if ( t.CalibrationQueue is { Count: > 0 } queue ) Calibrate( t, queue.Dequeue() );
				else t.CalibrationQueue = null;
				continue;
			}
			if ( (t.CalibrationTimer += dt * Range( .9f, 1.1f )) > 1 )
			{
				t.CalibrationTimer = 0;
				t.Write( $"<y>Precision</> [<g>{dish.Calibration * 100:F1}%</>]" );
			}
		}
	}

	void Calibrate( Terminal t, Dish dish, string asked = null )
	{
		var name = dish?.Name ?? asked;
		t.Write( $"Pinging server '{name}'" );
		After( t, clock, Range( .05f, .1f ), () =>
		{
			if ( dish == null ) { t.Write( "<r>Server not found</>" ); t.CalibrationQueue = null; return; }
			if ( dish.Broken ) { t.Write( "<y>Server not responding</>" ); return; }
			t.Write( "<c>Server found</>" );
			After( t, clock, Range( .05f, .1f ), () =>
			{
				t.Write( $"<y>Precision</> [<g>{dish.Calibration * 100:F1}%</>]" );
				t.CalibrationTimer = 0;
				t.Calibrating = dish;
			} );
		} );
	}

	/// <summary>
	/// sv.request (exportInfo): every 0.85–1.10 s a packet succeeds with chance lerp(0.5, 1, upgrades/3); at 10 the dish's
	/// floppy block is appended to the server floppy (one read-write).
	/// </summary>
	void Request( Terminal t, Dish dish )
	{
		t.Write( "Server information request sent..." );
		After( t, clock, .2f, () =>
		{
			if ( dish == null ) { t.Write( "<r>Server not found</>" ); return; }
			if ( dish.Broken ) { t.Write( "<y>Server not responding</>" ); return; }
			if ( dish.Floppy == null ) { t.Write( "<r>Floppy slot is empty. Terminating.</>" ); return; }
			if ( dish.Hashcode.Length > 0 && dish.Floppy.Blocks.Any( b => b.Contains( dish.Hashcode ) ) ) { t.Write( "<r>Floppy already contains server information. Terminating.</>" ); return; }
			t.Write( "<c>Floppy found</>" );
			After( t, clock, .5f, () => t.Write( "<c>Exporting...</>" ) );
			var packets = 0;
			void Packet()
			{
				After( t, clock, Range( .85f, 1.1f ), () =>
				{
					if ( dish.Floppy == null ) { t.Write( "<r>Floppy slot is empty. Terminating.</>" ); return; }
					if ( random.NextDouble() < Lerp( .5f, 1, dish.ServerUpgrades / 3f ) ) t.Write( $"<c>Packet {++packets} out of 10 in progress...</>" );
					else t.Write( "<r>Unexpected server error. Retrying...</>" );
					if ( packets < 10 ) { Packet(); return; }
					if ( dish.Floppy.ReadWrites <= 0 ) { t.Write( "<r>Floppy read-write error occured. Terminating.</>" ); return; }
					dish.Floppy.Blocks.Add( DailyTask.FloppyBlock( dish.Name, dish.Hashcode ) );
					dish.Floppy.ReadWrites--;
					t.Write( "<g>Export finished.</>" );
				} );
			}
			Packet();
		} );
	}

	/// <summary>Runs one typed line on a SAT console, like ui_console.enterCommand.</summary>
	public void Enter( Terminal t, string input )
	{
		input = (input ?? "").Replace( "<", "" ).Replace( ">", "" ).Trim();
		if ( input.Length == 0 ) return;
		t.Write( $"<lgr>>></> {input}" );
		if ( !Powered( "Terminal" ) ) { t.Write( "<r>No power</>" ); return; }
		if ( t.Busy ) { t.Write( "<r>The terminal is busy</>" ); return; }
		var space = input.IndexOf( ' ' );
		var cmd = (space < 0 ? input : input[..space]).ToLowerInvariant();
		var arg = space < 0 ? "" : input[(space + 1)..].Trim();
		var argLower = arg.ToLowerInvariant();
		switch ( cmd )
		{
			case "help":
				t.Write( "<y>Available commands:</>" );
				foreach ( var line in HelpLines ) t.Write( line );
				break;
			case "clr":
				t.Clear();
				break;
			case "sv.ping" when arg.Length == 0:
				t.Write( "Ping 'ALL_SERVERS'" );
				foreach ( var dish in Dishes )
				{
					After( t, clock, Range( .05f, .1f ), () => t.Write( $"Sending packages '{dish.Upper}'..." ) );
					After( t, clock, .1f, () =>
					{
						t.Write( $"Server '{dish.Upper}' recieved {(dish.Broken ? "<r>0\\4</>" : "<g>4\\4</>")} packages" );
						t.LastServer = dish;
					} );
					After( t, clock, .35f, () => { } );
				}
				After( t, clock, 0, () => t.Write( "Ping 'ALL_SERVERS' finished" ) );
				break;
			case "sv.ping":
			{
				var dish = FindDish( arg );
				t.Write( $"Pinging server '{arg}'" );
				if ( dish == null ) { t.Write( "<r>Server not found</>" ); break; }
				t.Write( "<c>Server found</>" );
				t.LastServer = dish;
				for ( int i = 1; i <= 4; i++ )
				{
					var n = i;
					After( t, clock, .1f, () => t.Write( $"Sending package {n}\\4" ) );
				}
				After( t, clock, .25f, () => t.Write( $"Ping finished, recieved {(dish.Broken ? "<r>0\\4</>" : "<g>4\\4</>")} packages" ) );
				break;
			}
			case "sv.check":
			{
				var dish = arg.Length > 0 ? FindDish( arg ) : t.LastServer ?? t.Dish;
				if ( dish == null ) t.Write( $"<r>Server \"{(arg.Length > 0 ? arg : "none")}\" not found</>" );
				else t.Write( $"Server <c>\"{dish.Upper}\"</> health: <g>[{(dish.Broken ? 0 : 100)}]</>" );
				break;
			}
			case "sv.upgrades":
			{
				if ( t.Dish is { } local ) t.Write( $"Server <c>\"{local.Upper}\"</> upgrades: <y>{local.ServerUpgrades}/3</>" );
				else foreach ( var dish in Dishes ) t.Write( $"Server <c>\"{dish.Upper}\"</> upgrades: <y>{dish.ServerUpgrades}/3</>" );
				break;
			}
			case "sv.target":
				TargetPosition = null;
				if ( arg.Length == 0 ) { t.Write( "<r>Server not found</>" ); TargetName = null; break; }
				if ( argLower == "reset" ) { TargetName = null; t.Write( "<c>Server reset</>" ); break; }
				t.Write( $"Pinging server '{arg}'" );
				if ( FindDish( arg ) is { } target )
				{
					TargetName = target.Upper;
					TargetPosition = new( target.X, target.Y );
					t.Write( $"<c>Server found</> - compass target set to <c>{target.Upper}</>" );
				}
				else { TargetName = null; t.Write( "<r>Server not found</>" ); }
				break;
			case "pos.target":
			{
				TargetName = null;
				TargetPosition = null;
				if ( arg.Length == 0 ) { t.Write( "<r>Position invalid</>" ); break; }
				if ( argLower == "reset" ) { t.Write( "<c>Position reset</>" ); break; }
				var parts = arg.Split( ':' );
				if ( parts.Length < 2 || !float.TryParse( parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x )
					|| !float.TryParse( parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y )
					|| !float.IsFinite( x ) || !float.IsFinite( y ) )
				{ t.Write( "<r>Position invalid</>" ); break; }
				TargetName = $"X={x:F0}:Y={y:F0}";
				TargetPosition = new( x, y );
				t.Write( $"Position set <c>[X={x:F2}:Y={y:F2}]</>" );
				break;
			}
			case "sv.hash":
				if ( arg.Length > 0 || t.Dish == null ) t.Write( "<r>Cannot access to the satellite</>" );
				else if ( t.Dish.Hashcode.Length == 0 ) t.Write( "<r>No hashcodes found: try again next day</>" );
				else t.Write( $">Hashcode {t.Dish.Hashcode.Replace( "\r", "" )}" );
				break;
			case "sv.request":
				Request( t, t.Dish );
				break;
			case "sv.eject":
				if ( t.Dish == null ) t.Write( "<r>Server not found</>" );
				else if ( t.Dish.Floppy == null ) t.Write( "<r>Floppy slot is empty</>" );
				else
				{
					t.Write( "<g>Eject successful</>" );
					ejected.Add( (t.Dish, t.Dish.Floppy) );
					t.Dish.Floppy = null;
				}
				break;
			case "sd.cal":
				Calibrate( t, FindDish( arg.Length > 0 ? arg : t.Name ), arg.Length > 0 ? arg : t.Name );
				break;
			case "sd.calch" when arg.Length > 0:
				t.Write( "<r>err</>" );
				break;
			case "sd.calch":
				foreach ( var dish in Dishes )
					After( t, clock, .1f, () => t.Write( $"<y>Satellite precision</> [<g>{dish.Calibration * 100:F1}%</>] <c>{dish.Upper}</>{(dish.Moving ? " <y>(moving)</>" : "")}" ) );
				break;
			case "sd.calall":
				t.Write( "Calibrate 'ALL_SERVERS'" );
				t.CalibrationQueue = new Queue<Dish>( Dishes.Skip( 1 ) );
				Calibrate( t, Dishes[0] );
				break;
			case "tr.check":
				WriteTransformers( t );
				break;
			case "tw.check":
				t.Write( $"Radio tower status: {(Radio.Broken ? "<r>Disconnected</>" : "<g>Online</>")}\nRadio tower health: {Radio.Live}" );
				break;
			case "cr.check":
				foreach ( var tower in Towers.Where( x => x.Coordinate ) )
					t.Write( $"Coordinate radar <c>\"{tower.Name}\"</> health: <y>{(tower.Broken ? "OFFLINE" : tower.Live.ToString())}</>" );
				break;
			case "time":
				t.Write( $"<c>{ClockText}</>" );
				break;
			case "rd.filter":
			{
				var i = Array.FindIndex( FilterGroups, g => g.Key == argLower );
				if ( i < 0 ) { t.Write( "<r>Invalid entity group</>" ); break; }
				ToggleFilter( argLower );
				t.Write( $"Entity group <c>\"{FilterGroups[i].Name}\"</> {(filters[i] ? "<g>visible</>" : "<r>hidden</>")}" );
				break;
			}
			case "rd.cleartrack":
				RadarClearSerial++;
				t.Write( "Radar path tracks cleared" );
				break;
			case "scr":
				t.Write( "Screen mode: <c>1024x768 CRT</>" );
				break;
			case "snd.toggle":
				TerminalMuted = !TerminalMuted;
				t.Write( $"Terminal audio: {(TerminalMuted ? "<r>OFF</>" : "<g>ON</>")}" );
				break;
			case "sauce.get":
				t.Write( "<y>No sauce found.</>" );
				break;
			// T5: Easter eggs gated behind lib.isFunny (FunnyMode; toggle with votv_funny).
			case "cake" when FunnyMode: t.Write( "<r>Is a lie</>" ); break;
			case "sv.cheats" when FunnyMode: t.Write( "no" ); break;
			case "impulse" when FunnyMode: t.Write( "objective: shoot them" ); break;
			case "noclip" when FunnyMode: t.Write( "<r>nobitches</>" ); break;
			case "argemia" when FunnyMode:
				t.Write( "<c>  /\\_/\\</>\n<c> ( o.o )  argemia</>\n<c>  > ^ <</>" );
				break;
			case "floppa" when FunnyMode:
				t.Write( "<y>  /\\___/\\</>\n<y> (  =^=  )  floppa</>\n<y>  \\__v__/</>" );
				break;
			case "maxwell" when FunnyMode:
				t.Write( "<c>Maxwell has been activated.</>" );
				break;
			default:
				t.Write( "<r>err</>" );
				break;
		}
	}
}
