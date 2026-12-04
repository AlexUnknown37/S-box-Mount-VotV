using System;
using System.Collections.Generic;
using System.Linq;
using Vec = System.Numerics.Vector2;

namespace Votv.Signals;

// The host owns one receiver for the whole base. Each press and tick completes before the next
// command, so two operators cannot both export the same recording.
public sealed partial class SignalReceiver
{
	/// <param name="Winding">The triangle winding the ping must match (ui.direction), unless module 30 is installed.</param>
	record Source( SignalDefinition Data, Vec Position, float Radius, float Expires, float Frequency,
		float Polarity, float FreqSpread, float PolSpread, bool Winding )
	{
		public float Lifetime { get; init; } = 180;
	}

	/// <summary>A saved signal. <paramref name="Id"/> is VotV's random Base64Url id: a new one per processing level, sold once.</summary>
	public sealed record Recording( SignalDefinition Data, int Level, float Azimuth, float Elevation, string Id )
	{
		/// <summary>Sale price (droneSellLocation.sell): round(round(price·lerp(0.4, 1, level/3))·qualityMult); unknown quality shows 1x.</summary>
		public int Value( float quality = 0 ) => (int)MathF.Round( MathF.Round( Data.Price * Lerp( .4f, 1, Level / 3f ) )
			* (quality > 0 ? quality : Data.Quality == 0 ? 1 : SaleByQuality[Data.Quality]) );
	}

	public sealed class Drive { public Recording Content { get; internal set; } }

	/// <summary>uicomp_upgradeSlot on the laptop: price + 4·max(level − 1, 0), up to <paramref name="Max"/> (16 unless noted).</summary>
	public sealed record Upgrade( string Id, string Name, int Price, int Max, string Description )
	{
		public int Cost( int level ) => Price + 4 * Math.Max( level - 1, 0 );
	}

	/// <summary>The PC's upgrade slots (0.9.0n names); ids download/processing/levelcap/detector are kept for the desk UI.</summary>
	public static readonly Upgrade[] Upgrades =
	{
		new( "download", "download_speed", 20, 16, "Download rate lerp(1, 4, (lvl/16)²)." ),
		new( "processing", "processing_speed", 20, 16, "Processing rate lerp(1, 5, (lvl/16)²)." ),
		new( "levelcap", "processing_level", 30, 3, "Highest level the processor can reach (locked at 0)." ),
		new( "drift", "cursor_drift", 20, 16, "Coordinate cursor drift." ),
		new( "pingspeed", "ping_speed", 10, 16, "Ping rate lerp(1, 4, (lvl/16)²)." ),
		new( "cursorspeed", "cursor_speed", 5, 16, "Coordinate cursor speed." ),
		new( "coordspeed", "coordinate_speed", 20, 16, "Coordinate vertex speed." ),
		new( "cooldown", "ping_cooldown", 15, 16, "Quick scan / bring cooldown lerp(30, 5, (lvl/16)²) s." ),
		new( "detector", "detector_strength", 20, 16, "Detector step lerp(0.004, 0.02, (lvl/16)²)." ),
		new( "detectorfreq", "detector_update_frequency", 15, 16, "Detector interval lerp(1, 1/3, (lvl/16)³) s." ),
		new( "filter", "detector_quality", 5, 16, "Filter exponent lerp(20, 1, (lvl/16)²): a wider tuning window." ),
		new( "radarhist", "radar_history", 30, 4, "Radar sweep history columns." ),
		new( "radarspeed", "radar_speed", 15, 16, "Radar sweep lerp(5, 2, (lvl/16)²) s." ),
		new( "pingstrength", "ping_strength", 10, 16, "Catch probability overlap^lerp(2, 1/3, (lvl/16)²)." ),
		new( "breakertime", "remote_breaker_control_time", 10, 16, "Remote breaker control delay." ),
	};

	/// <summary>A laptop email (struct_email): sender, topic, body, timeZ stamp and the unread flag.</summary>
	public sealed class Email( MailSender who, string subject, string body, int day, int hour, int minute )
	{
		public MailSender Who => who;
		public string From => who.ToString();
		public string Subject => subject;
		public string Body => body;
		public int Day => day;
		public int Hour => hour;
		public int Minute => minute;
		public bool New { get; set; } = true;
		public string Time => $"{hour:00}:{minute:00}";
	}

	const string Welcome = "Congratulations on your recent appointment to the ASO Alpha site facility, Dr. Kel. My name is Prof. Lea, and I will be your supervisor and project coordinator. You've most likely already completed your initial induction and training course, but allow me to give you a brief refresher: Your primary duty is to search for evidence of advanced, extraterrestrial life via detection of potential communication signals from deep space, process said data and transport it back to the secondary analysis team for further research. Each drive we receive will award you with \"points\" based on meeting daily duty requirements and quality of data processed. In addition to this, server operational information and system diagnostics from the reel tape computer will also be required, to be sent back with any and all research materials relating to the primary task at hand.\n\n" +
		"Your secondary task is to maintain the equipment at Alpha site, including the satellite dish arrays and their servers, and power generation and distribution systems. This includes regular calibration of dish detection hardware and on site server repair when malfunctions occur, and general maintenance of the auxiliary site systems and janitorial duties.\n\n" +
		"That should be about everything, Dr. Kel. Scan for signals, send research materials back and keep the site running. On project completion, you will be recovered and financial reimbursement for your time and efforts will be processed and awarded. Good luck.      Prof. Lea";

	readonly List<SignalDefinition> catalog;
	readonly SignalResponseTable responses;
	readonly Random random;
	readonly List<Source> sky = new();
	readonly List<Recording> archive = new(), database = new();
	readonly List<Email> inbox = new();
	readonly List<(float At, int Kind, string Special)> pendingReplies = new();
	readonly float[] pendingBreakers = new float[5];
	readonly HashSet<string> caught = new(), soldSignals = new();
	readonly Dictionary<string, int> upgradeLevels = Upgrades.ToDictionary( u => u.Id, _ => 0 );
	readonly Vec[] vertices = { new( 6020, 2960 ), new( 5870, 3046.6f ), new( 5870, 2873.4f ) };
	readonly List<string> coordLog = new();
	Source active, pendingDownload;
	Source[] quickReturns = Array.Empty<Source>();
	readonly Vec[] settledVertices;
	Vec cursorInput, cursorVelocity;
	float inputUntil, pingUntil, calibrationTimer;
	int downloadDirection;
	float downloadCalibration = 1;
	internal Action<string, string> PlaySound { get; set; }
	void ScanSound( string sound ) => PlaySound?.Invoke( "Coordinates", sound );
	Recording processorSlot;
	Vec view = new( 5920, 2960 );
	float clock, nextSpawn, ping, pingTotal, decoded, detector, detectorTimer, procProgress, frequency, polarity;
	float lastDownloadRate, lastProcessRate;
	float fSpeed, pSpeed, coordCooldown, quickUntil, transformerTimer = 30;
	float dishUncalibTimer = 65, disherTimer = 2400;
	bool fSweep = true, pSweep = true;
	bool processing;
	bool calcPower = true, downPower = true, coordPower = true, playPower = true, lightPower = true;
	int direction, selected, targetLevel = 1, coordTarget = 3;
	public bool RadarAlarm { get; set; }
	/// <summary>lib.isFunny: gates funny signals (C6) and terminal easter eggs (T5). Off by default.</summary>
	public bool FunnyMode { get; set; }

	public const float SkyWidth = 11840, SkyHeight = 5920;
	/// <summary>enum_difficulty 0..4 (Easy++ .. Hard++); Normal.</summary>
	public int Difficulty { get; set; } = 2;
	/// <summary>Global pace multipliers on VotV's exact download/processing formulas (1 = 0.9.0n: ≈5.5 min per MB, ≈333 s × MB per level).</summary>
	public float DownloadPace { get; set; } = 1;
	public float ProcessPace { get; set; } = 1;
	/// <summary>Rain 0..1 from the weather (VotvShared.WeatherRain); drifts the filter offsets.</summary>
	public float Rain { get; set; }
	public Dish[] Dishes { get; }
	public string Playing { get; private set; }
	public string PlayingStation { get; private set; }
	string playingName;
	public int Points { get; private set; } = 10;
	public float Calibration => Dishes.Average( d => d.Calibration );
	public int Acquisition { get; private set; }
	public float Azimuth { get; private set; }
	public float Elevation { get; private set; }
	public bool Slewing { get; private set; }
	internal void SetDishesActive( bool moving )
	{
		Slewing = moving;
		if ( moving || pendingDownload == null ) return;
		active = pendingDownload;
		pendingDownload = null;
		downloadDirection = random.Next( 3 );
		Notify( "Download", "Signal ready. Tune the frequency and polarity filters." );
	}
	public string LastPing { get; private set; } = "Ready";
	/// <summary>Delivery drone status line (VotvDrone sets it).</summary>
	public string DroneMessage { get; set; } = "Drone docked";
	/// <summary>Bumped when anything in <see cref="Lists"/> changes, so the host only resends it then.</summary>
	public int ListsVersion { get; private set; }
	/// <summary>Bumped per delivered email (the host plays the email sound at the laptop).</summary>
	public int MailSerial { get; private set; }
	public bool LightsOn => lightPower;

	internal bool[] ExportBreakerStates() => new[] { calcPower, downPower, coordPower, playPower, lightPower };

	internal void ImportBreakerStates( bool[] states )
	{
		(calcPower, downPower, coordPower, playPower, lightPower) = (states[0], states[1], states[2], states[3], states[4]);
		Array.Clear( pendingBreakers );
	}

	readonly List<(string Station, string Text)> notices = new();
	/// <summary>A status line for a station (VotvReceiver shows it as a screen flash and a toast).</summary>
	void Notify( string station, string text ) { if ( notices.Count < 16 ) notices.Add( (station, text) ); }
	public List<(string Station, string Text)> TakeNotices()
	{
		var taken = notices.ToList();
		notices.Clear();
		return taken;
	}

	Drive processingDrive;
	/// <summary>The drive currently seated in the processing slot (used by Import\Export to move recordings into/out of console memory).</summary>
	public Drive ProcessingDrive
	{
		get => processingDrive;
		set => processingDrive = value;
	}
	/// <summary>upgrades.upg_processLvl: 0 at the start, so processing is locked until processing_level is bought.</summary>
	public int LevelCap => upgradeLevels["levelcap"];
	public int UpgradeLevel( string id ) => upgradeLevels[id];
	/// <summary>lerp(a, b, (level/16)^k), the shape of every 0.9.0n upgrade effect.</summary>
	float Upg( string id, float a, float b, float k = 2 ) => Lerp( a, b, MathF.Pow( upgradeLevels[id] / 16f, k ) );
	static float Lerp( float a, float b, float t ) => a + (b - a) * t;

	static readonly float[] SpeedByIndex = { 1f, .5f, .75f, .9f, 1f, 1.1f, 1.25f, 1.5f, 1f };
	static readonly float[] SaleByQuality = { 1f, .6f, .8f, 1f, 1f, 1.2f, 1.6f, 1.8f, 1f };

	public SignalReceiver( List<SignalDefinition> catalog, Random random, SignalResponseTable responses = null )
	{
		this.catalog = catalog;
		this.responses = responses;
		this.random = random;
		Dishes = DishKeys.Select( ( key, i ) => new Dish( i, key, DishActors[i] ) ).ToArray();
		inbox.Add( new( MailSender.Prof_Lea, "Welcome", Welcome, 0, 8, 11 ) );
		// C6: sky starts empty at load, then spawnSignal fires every 20–60 s.
		settledVertices = vertices.ToArray();
		nextSpawn = Range( 20, 60 );
	}

	float Range( float low, float high ) => low + (high - low) * (float)random.NextDouble();
	string NewId() { var b = new byte[12]; random.NextBytes( b ); return DailyTask.Base64Url( b ); }

	public bool Powered( string station ) => station switch
	{
		"Processing" or "Terminal" or "PC" => calcPower, "Download" => downPower,
		"Coordinates" or "Radar" => coordPower, "Playback" => playPower, _ => true
	};

	/// <summary>powerUsage = lerp(1, 1/3, usedPower/1500): fewer breakers on run the desk faster.</summary>
	float PowerRate => 1 - (2f / 3) * UsedPower / 1500;
	float UsedPower => (calcPower ? 500 : 0) + (downPower ? 400 : 0) + (coordPower ? 300 : 0) + (playPower ? 200 : 0) + (lightPower ? 100 : 0);

	// ---------------------------------------------------------------- clock (VotvDayNight via VotvShared.DayClock: one clock)

	/// <summary>timeZ.Z: 0 in a new game.</summary>
	public int Day { get; private set; }
	public float Hour { get; private set; }
	public int Minute => (int)(Hour % 1 * 60);
	public string ClockText => $"{(int)Hour % 24:00}:{Minute:00}";
	/// <summary>saveSlot.dailyDelivery: the 06:00 supply drone left today.</summary>
	public bool DailyDelivered { get; set; }

	/// <summary>Host: the current game time from VotvDayNight (does not fire the day rollover; see <see cref="NewDay"/>).</summary>
	public void SetClock( int day, float hour ) => (Day, Hour) = (Math.Max( 0, day ), Math.Clamp( hour, 0, 23.999f ));

	public void Mail( MailSender who, string subject, string body )
	{
		inbox.Insert( 0, new( who, subject, body, Day, (int)Hour % 24, Minute ) );
		// shortcut: VotV keeps every email; 100 bounds the synced list, raise it if saves need full history.
		if ( inbox.Count > 100 ) inbox.RemoveAt( 100 );
		MailSerial++;
		ListsVersion++;
	}

	/// <summary>Older string-sender form: a known enum_emailChars name, else Auto.</summary>
	public void Mail( string from, string subject, string body ) =>
		Mail( Enum.TryParse<MailSender>( from?.Replace( ". ", "_" ), true, out var who ) ? who : MailSender.Auto, subject, body );

	// ---------------------------------------------------------------- daily task (docs/spec-daily-hash-tape-email.md §1.3, §3)

	public DailyTask Task { get; private set; } = new();
	/// <summary>saveSlot.totalCompletedTaskParts (class default 3).</summary>
	public int TaskParts { get; private set; } = 3;

	/// <summary>Host, at the 00:00 rollover (day ≥ 1): new hashcodes, yesterday graded, today's task, weekly results.</summary>
	public void NewDay( int day )
	{
		Day = Math.Max( 0, day );
		foreach ( var dish in Dishes ) dish.Hashcode = DailyTask.NewHashcode( dish.Index, random );
		GradeTask();
		Task = DailyTask.Create( Difficulty, LevelCap, Dishes.Select( d => d.Index ), random );
		Mail( MailSender.Dr_Bao, "Daily task", Task.TaskEmail() );
		DailyDelivered = false;
		if ( Day % 7 != 0 ) return;
		var (bonus, body) = DailyTask.Weekly( TaskParts );
		Mail( MailSender.Dr_Bao, "Weekly results", body );
		AddPoints( bonus );
		TaskParts = 0;
	}

	void GradeTask()
	{
		if ( !Task.Active ) return;
		var (reward, parts, body) = Task.Grade();
		Task.Active = false;
		Mail( MailSender.Dr_Bao, "Daily task results", body );
		AddPoints( reward );
		TaskParts += parts;
	}

	/// <summary>What the drone carried off the pad (droneSellLocation.sell's cargo walk).</summary>
	public sealed class SaleCargo
	{
		public List<Recording> Drives { get; } = new();
		/// <summary>Data blocks of each ZIP disc (prop_floppyDisc_Wh).</summary>
		public List<IList<string>> Zips { get; } = new();
		/// <summary>Other floppies: consumed, no points.</summary>
		public int OtherFloppies { get; set; }
		/// <summary>Best reel percentages (tape A big, B small), -1 when none came.</summary>
		public float ReelBig { get; set; } = -1;
		public float ReelSmall { get; set; } = -1;
		/// <summary>Props sold with lib.sellObject: label and points.</summary>
		public List<(string Label, int Value)> Props { get; } = new();
		public bool Empty => Drives.Count + Zips.Count + OtherFloppies + Props.Count == 0 && ReelBig < 0 && ReelSmall < 0;
	}

	/// <summary>
	/// Host: pays a drone sale and tracks the daily task: already-sold signal ids are skipped, signals and ZIP satellite
	/// blocks and reels count toward the task (graded at once when all three parts are done), then the "Daily task progress"
	/// and Auto's "Package recieved" emails. Returns the points paid.
	/// </summary>
	public int Sell( SaleCargo cargo )
	{
		var lines = new List<(string Label, int Value)>( cargo.Props );
		var report = cargo.Zips.Count > 0 || cargo.OtherFloppies > 0 || cargo.ReelBig >= 0 || cargo.ReelSmall >= 0;
		int bestResp = -1;
		string specialResp = null;
		foreach ( var rec in cargo.Drives )
		{
			if ( rec?.Id is null || !soldSignals.Add( rec.Id ) ) continue;
			lines.Add( ($"{rec.Data.Name} LV{rec.Level}", rec.Value( rec.Data.Quality == 0 ? Range( .5f, 2 ) : SaleByQuality[rec.Data.Quality] )) );
			report |= Task.CountSignal( rec.Level );
			if ( rec.Data.ResponseKinds is { Length: >= 4 } kinds )
				bestResp = Math.Max( bestResp, kinds[Math.Clamp( rec.Level, 0, 3 )] );
			if ( !string.IsNullOrWhiteSpace( rec.Data.SpecialResponse ) ) specialResp = rec.Data.SpecialResponse;
		}
		foreach ( var block in cargo.Zips.SelectMany( z => z ) ) Task.CountZipBlock( block );
		if ( Task.Active )
		{
			Task.ReelBig = Math.Max( Task.ReelBig, cargo.ReelBig );
			Task.ReelSmall = Math.Max( Task.ReelSmall, cargo.ReelSmall );
		}
		if ( report && Task.Active ) Mail( MailSender.Dr_Bao, "Daily task progress", Task.ProgressEmail( cargo.ReelBig >= 0 || cargo.ReelSmall >= 0 ) );
		if ( Task.Active && Task.Complete ) GradeTask();
		var total = lines.Sum( l => l.Value );
		AddPoints( total );
		if ( lines.Count > 0 )
			Mail( MailSender.Auto, "Package recieved", "The package has been successfully delivered.\n\nSelling list:\n"
				+ string.Join( "\n", lines.GroupBy( l => l.Label ).Select( g => $" - X{g.Count()} |{g.Key}|: for {g.Sum( l => l.Value )} points" ) )
				+ $"\n{total} points in total has been sent to your account balance." );
		// U3: Schedule scientist reply email from list_charactersSignalResponse / list_specialResponses (4–10 s delay, blocked while radio tower is down).
		if ( responses != null && (bestResp >= 0 || !string.IsNullOrWhiteSpace( specialResp )) && bestResp != 9 )
			pendingReplies.Add( (clock + Range( 4, 10 ), bestResp, specialResp) );
		return total;
	}

	// ---------------------------------------------------------------- sky and coordinates (ui_coordinates, analogDScreenTest)

	void Spawn()
	{
		// C6: regenWeights filters caught uniques, dayIntervals, hourIntervals and isFunny.
		var hourNow = (int)Hour % 24;
		var available = catalog.Where( d =>
			(!d.Unique || !caught.Contains( d.Name ))
			&& (!d.IsFunny || FunnyMode)
			&& SignalDefinition.MatchesIntervals( d.DayIntervals, Day )
			&& SignalDefinition.MatchesIntervals( d.HourIntervals, hourNow ) ).ToArray();
		if ( available.Length == 0 ) return;
		var roll = Range( 0, available.Sum( d => d.Weight ) );
		foreach ( var d in available )
		{
			if ( (roll -= d.Weight) > 0 ) continue;
			var lifetime = Range( 120, 240 );
			sky.Add( new( d, new( Range( 0, SkyWidth ), Range( 0, SkyHeight ) ), 50 * Range( .5f, 2 ),
				clock + lifetime, Range( 0, 1000 ), Range( 0, 360 ),
				Range( .01f, .99f ), Range( .01f, .99f ), random.Next( 2 ) == 0 ) { Lifetime = lifetime } );
			return;
		}
	}

	/// <summary>Incircle radius and centre of the triangle, either winding; radius 0 when degenerate or a side is over 740.</summary>
	(float Radius, Vec Center, bool Winding) Triangle()
	{
		var a = Vec.Distance( vertices[1], vertices[2] );
		var b = Vec.Distance( vertices[2], vertices[0] );
		var c = Vec.Distance( vertices[0], vertices[1] );
		var s = (a + b + c) / 2;
		var edge1 = vertices[0] - vertices[1];
		var edge2 = vertices[0] - vertices[2];
		var cross = edge1.X * edge2.Y - edge1.Y * edge2.X;
		if ( s == 0 || cross == 0 ) return default;
		float r = MathF.Sqrt( Math.Max( 0, s * (s - a) * (s - b) * (s - c) ) ) / s;
		return (r, (a * vertices[0] + b * vertices[1] + c * vertices[2]) / (2 * s), cross > 0);
	}

	static float Overlap( float a, float b, float d )
	{
		if ( d >= a + b ) return 0;
		if ( d <= Math.Abs( a - b ) ) return Math.Min( 1, b * b / (a * a) );
		float Segment( float r, float other )
		{
			float angle = MathF.Acos( Math.Clamp( (d * d + r * r - other * other) / (2 * d * r), -1, 1 ) );
			return r * r * (angle - .5f * MathF.Sin( 2 * angle ));
		}
		return (Segment( a, b ) + Segment( b, a )) / (MathF.PI * a * a);
	}

	void CoordLog( string line )
	{
		coordLog.Add( line );
		if ( coordLog.Count > 24 ) coordLog.RemoveAt( 0 );
	}

	float MaxCooldown => Upg( "cooldown", 30, 5 );

	void Gather()
	{
		var (r, center, winding) = Triangle();
		bool overlapped = false;
		foreach ( var s in sky )
		{
			var probability = Math.Clamp( MathF.Pow( Overlap( s.Radius, r, Vec.Distance( s.Position, center ) ),
				Upg( "pingstrength", 2, 1 / 3f ) ), 0, 1 );
			if ( probability <= 0 ) continue;
			overlapped = true;
			var hit = random.NextDouble() < probability;
			CoordLog( $"Signal {(hit ? "success" : "failure")}||Probability: <y>{probability * 100:F2}%</>" );
			if ( !hit ) continue;
			if ( string.IsNullOrEmpty( s.Data?.Name ) ) { PingFailed( 3, "Invalid object" ); return; }
			if ( s.Winding != winding && !HasModule( 30 ) ) { PingFailed( 4, "Triangulation rotation error" ); return; }
			// Native gatherSignal always returns radiusCheck=true on a hit, leaving error [5] unreachable.

			pendingDownload = s;
			active = null;
			sky.Remove( s );
			decoded = detector = detectorTimer = 0;
			Acquisition++;
			Azimuth = view.X / SkyWidth * 360;
			Elevation = view.Y / SkyHeight * 90;
			LastPing = "Signal acquired";
			CoordLog( "Successful ping. Initializing satellite rotation..." );
			ScanSound( "coord_success" );
			return;
		}
		if ( overlapped ) PingFailed( 6, "Ping failed, inner circle too small" );
		else PingFailed( 2, "Ping failed, no signal in the local area" );
	}

	void PingFailed( int code, string detail )
	{
		LastPing = $"Error [{code}]";
		CoordLog( $"<r>{LastPing} {detail}</>" );
		ScanSound( "coord_fail" );
	}

	void TickCoordinates( float dt )
	{
		coordCooldown = Math.Max( 0, coordCooldown - dt );
		var step = Upg( "coordspeed", 600, 1200 ) * dt;
		for ( var i = 0; i < 3; i++ )
		{
			var delta = vertices[i] - settledVertices[i];
			var length = delta.Length();
			settledVertices[i] = length <= step ? vertices[i] : settledVertices[i] + delta * (step / length);
		}

		if ( !coordPower ) { cursorInput = cursorVelocity = default; return; }
		if ( ping > 0 )
		{
			var oldStage = PingStage;
			ping = Math.Max( 0, ping - dt );
			if ( ping == 0 )
			{
				ScanSound( "coord_stage" );
				pingUntil = clock + 1;
				Gather();
			}
			else if ( PingStage != oldStage ) ScanSound( "coord_stage" );
			return;
		}
		if ( clock < pingUntil || (coordTarget < 3 && Towers[coordTarget].Broken) ) return;
		if ( clock >= inputUntil ) cursorInput = default;
		var speed = 150 * Upg( "cursorspeed", 2, 4 ) * (coordTarget == 3 ? 2 : 1);
		cursorVelocity += (cursorInput * speed - cursorVelocity) * Math.Clamp( dt * Upg( "drift", .4f, 4 ), 0, 1 );
		if ( cursorVelocity.LengthSquared() < .01f ) return;
		// VotV's setCoordinateLocation/normCoords have no clamp (ui_coordinates dump), so the cursor may leave 0..Sky size.
		view = (coordTarget == 3 ? view : vertices[coordTarget]) + cursorVelocity * dt;
		if ( coordTarget < 3 ) vertices[coordTarget] = view;
	}

	int PingStage => ping <= 0 ? (clock < pingUntil ? 4 : 0) : ping > pingTotal * 5 / 11 ? 1 : ping > pingTotal * 2 / 11 ? 2 : 3;

	/// <summary>
	/// Lock (0–1) of each filter (calculate_download): frData = clamp(((1000 − |f − offset|)/1000 − spread)/(1 − spread))^e,
	/// poData likewise on (cos(Δpol) + 1)/2, e = lerp(20, 1, (filter/16)²). A wrong polarity direction passes nothing unless module 4.
	/// </summary>
	(float F, float P) Filters()
	{
		if ( active is null ) return default;
		var e = Upg( "filter", 20, 1 );
		var f = MathF.Pow( Math.Clamp( ((1000 - Math.Abs( frequency - active.Frequency )) / 1000 - active.FreqSpread) / (1 - active.FreqSpread), 0, 1 ), e );
		var p = MathF.Pow( Math.Clamp( ((MathF.Cos( (polarity - active.Polarity) * MathF.PI / 180 ) + 1) / 2 - active.PolSpread) / (1 - active.PolSpread), 0, 1 ), e );
		return (f, downloadDirection == direction || HasModule( 4 ) ? p : 0);
	}

	/// <summary>Save needs the detector at 100% and the whole size downloaded (no partial saves).</summary>
	bool CanSave => active != null && detector >= 1 && decoded >= active.Data.Size;

	public void Tick( float dt )
	{
		clock += dt;
		sky.RemoveAll( s => clock >= s.Expires );
		if ( clock >= nextSpawn ) { Spawn(); nextSpawn = clock + Range( 20, 60 ); }
		TickCoordinates( dt );
		if ( (calibrationTimer -= dt) <= 0 )
		{
			calibrationTimer = 10;
			downloadCalibration = Calibration;
		}
		if ( downPower )
		{
			// Sweeps move the offsets at the knob speed; rain drifts them (no rain term with module 6).
			float Drift() => dt * Range( -1, 1 ) * MathF.Pow( (float)random.NextDouble(), 3 ) * Lerp( .01f, 10, HasModule( 6 ) ? 0 : Math.Clamp( Rain, 0, 1 ) );
			frequency = Math.Clamp( frequency + (fSweep ? fSpeed * dt : 0) + Drift(), 0, 1000 );
			polarity = ((polarity + (pSweep ? pSpeed * dt : 0) + Drift()) % 360 + 360) % 360;
		}
		lastDownloadRate = 0;
		if ( downPower && active != null )
		{
			// Detector pass: every lerp(1, 1/3, (scannerFr/16)³) s add Random(0.001, lerp(0.004, 0.02, (scanner/16)²))·0.9 (≈7.4 min stock).
			if ( (detectorTimer += dt) >= Upg( "detectorfreq", 1, 1 / 3f, 3 ) )
			{
				detectorTimer = 0;
				var previous = detector;
				detector = Math.Min( 1, detector + Range( .001f, Upg( "detector", .004f, .02f ) ) * .9f );
				if ( previous < 1 && detector >= 1 ) PlaySound?.Invoke( "Download", "detector_done" );
			}
			var (f, p) = Filters();
			var servers = Dishes.Count( d => !d.Broken ) / (float)Dishes.Length;
			var was = decoded;
			// DL rate: fr⁸·po⁸·0.01·dt·cal⁴·0.9·quality·detector·powerUsage·serverEff⁶·lerp(1,4,(upg/16)²) MB, with per-tick noise.
			var rate = MathF.Pow( f * p, 8 ) * .01f * MathF.Pow( downloadCalibration, 4 ) * .9f
				* (1 - Math.Clamp( (Range( 0, 1 ) - .5f) * .5f, 0, 1 )) * SpeedByIndex[active.Data.Quality]
				* detector * PowerRate * MathF.Pow( servers, 6 ) * Upg( "download", 1, 4 ) * DownloadPace;
			lastDownloadRate = decoded < active.Data.Size ? rate * dt : 0;
			decoded = Math.Min( active.Data.Size, decoded + rate * dt );
			if ( was < active.Data.Size && decoded >= active.Data.Size ) Notify( "Download", $"{active.Data.Name} downloaded 100%" + (detector >= 1 ? ": press Save signal" : ": wait for the detector") );
		}
		lastProcessRate = 0;
		if ( calcPower && processing && processorSlot is { } rec )
		{
			// progress% += dt/size·powerUsage·lerp(1,5,(upg/16)²)·0.9·diffMult·freqMult (≈333 s per MB per level with every breaker on).
			var size = Math.Max( .01f, rec.Data.Size );
			var pctPerSec = PowerRate * Upg( "processing", 1, 5 ) * .9f * SpeedByIndex[rec.Data.Frequency] * ProcessPace / size;
			lastProcessRate = pctPerSec / 100f * size;
			procProgress += pctPerSec * dt;
			if ( procProgress >= 100 )
			{
				processorSlot = rec with { Level = rec.Level + 1, Id = NewId() };
				procProgress = 0;
				Notify( "Processing", $"Signal processed to Lv{processorSlot.Level}!" );
				// Module 3 keeps going up to the selected max level.
				processing = HasModule( 3 ) && processorSlot.Level < Math.Min( targetLevel, LevelCap );
				if ( !processing ) procProgress = 100;
			}
		}
		else if ( processorSlot == null ) processing = false;
		TickTransformers( dt );
		TickTowers( dt );
		TickTerminals( dt );
		TickDishes( dt );
		TickRemoteBreakers( dt );
		TickReplies();
	}

	void TickDishes( float dt )
	{
		// S1: ticker_dishUncalib periodically re-arms losePrec; ticker_disher (5% every 30-60 min) re-aims all dishes.
		if ( (dishUncalibTimer -= dt) <= 0 )
		{
			dishUncalibTimer = Range( 5, 10 ) * (Difficulty switch { 0 => 2f, 1 => 1.2f, 3 => .8f, 4 => .5f, _ => 1f });
			Dishes[random.Next( Dishes.Length )].LosePrec = true;
		}
		if ( (disherTimer -= dt) <= 0 )
		{
			disherTimer = Range( 1800, 3600 );
			if ( !Slewing && pendingDownload == null && random.NextDouble() < .05 )
			{
				Acquisition++;
				Azimuth = 0;
				Elevation = 45;
			}
		}
	}

	void TickRemoteBreakers( float dt )
	{
		for ( int i = 0; i < pendingBreakers.Length; i++ )
		{
			if ( pendingBreakers[i] <= 0 ) continue;
			if ( BreakersLocked ) { pendingBreakers[i] = 0; continue; }
			if ( (pendingBreakers[i] -= dt) > 0 ) continue;
			pendingBreakers[i] = 0;
			switch ( i )
			{
				case 0: calcPower = !calcPower; break;
				case 1: downPower = !downPower; break;
				case 2: coordPower = !coordPower; break;
				case 3: playPower = !playPower; if ( !playPower && PlayingStation == "Playback" ) FinishPlayback(); break;
				case 4: lightPower = !lightPower; break;
			}
		}
	}

	void TickReplies()
	{
		if ( pendingReplies.Count == 0 || !RadioOnline || responses == null ) return;
		for ( int i = pendingReplies.Count - 1; i >= 0; i-- )
		{
			var (at, kind, special) = pendingReplies[i];
			if ( clock < at ) continue;
			pendingReplies.RemoveAt( i );
			if ( responses.Pick( kind, special, random ) is { } reply )
				Mail( reply.Sender, reply.Subject, reply.Body );
		}
	}

	public void FinishPlayback() { Playing = PlayingStation = playingName = null; }

	void Play( string station, Recording rec )
	{
		var path = rec?.Data.Audio[Math.Clamp( rec.Level, 0, rec.Data.Audio.Length - 1 )];
		(Playing, PlayingStation, playingName) = path == null ? (null, null, null) : (path, station, $"{rec.Data.Name} LV{rec.Level}");
	}

	public void Command( string station, string command, Drive slot = null )
	{
		var args = command.ToLowerInvariant().Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		if ( args.Length == 0 || !Powered( station ) ) return;
		bool Number( int index, out int n ) { n = 0; return index < args.Length && int.TryParse( args[index], out n ); }
		switch (station, args[0])
		{
			// A down transformer locks the breaker panel (lib.isGeneratorsFine).
			case ("Power", _) when BreakersLocked: Notify( "Power", "The breakers don't respond: a transformer is down" ); break;
			case ("Power", "processing"): calcPower = !calcPower; break;
			case ("Power", "download"): downPower = !downPower; break;
			case ("Power", "coordinates"): coordPower = !coordPower; break;
			case ("Power", "playback"): playPower = !playPower; if ( !playPower && PlayingStation == "Playback" ) FinishPlayback(); break;
			case ("Power", "lights"): lightPower = !lightPower; break;

			case ("Coordinates", _) when ping > 0 || clock < pingUntil: break;
			case ("Coordinates", _) when coordTarget < 3 && Towers[coordTarget].Broken && args[0] != "bring" && !(args[0] == "target" && args.Length == 2):
				if ( args[0] != "steer" ) { CoordLog( "<r>Coordinate radar communication error.</>" ); ScanSound( "coord_fail" ); }
				break;
			case ("Coordinates", "steer") when Number( 1, out var dx ) && Number( 2, out var dy ) && dx is >= -1 and <= 1 && dy is >= -1 and <= 1:
				cursorInput = new( dx, dy );
				if ( dx != 0 && dy != 0 ) cursorInput *= MathF.Sqrt( .5f );
				inputUntil = clock + .3f;
				break;
			case ("Coordinates", "target"):
				coordTarget = Number( 1, out var pickTarget ) && pickTarget is >= 0 and <= 3 ? pickTarget : (coordTarget + 1) % 4;
				if ( coordTarget == 3 ) view = Triangle().Center;
				CoordLog( $"CURSOR MODE: [{(coordTarget == 3 ? "view" : coordTarget.ToString())}]" );
				ScanSound( "cursor" );
				break;
			case ("Coordinates", "bring" or "bringkey") when Number( 1, out var b ) && b is >= 0 and <= 2:
				if ( Towers[b].Broken ) { CoordLog( "<r>Coordinate radar communication error.</>" ); ScanSound( "coord_fail" ); break; }
				if ( coordCooldown > 0 ) { CoordLog( "Cooldown error" ); ScanSound( "coord_cooldown" ); break; }
				vertices[b] = view;
				coordCooldown = MaxCooldown / 2;
				CoordLog( "Initiating automatic radar positioning..." );
				ScanSound( "coord_quick" );
				break;
			case ("Coordinates", "quick"):
				if ( coordCooldown > 0 ) { CoordLog( "<r>Cooldown error</>" ); ScanSound( "coord_cooldown" ); break; }
				coordCooldown = MaxCooldown;
				quickUntil = clock + 3;
				quickReturns = sky.ToArray();
				CoordLog( "<c>Initializing quick scan...</>" );
				ScanSound( "coord_quick" );
				Gather();
				break;
			case ("Coordinates", "ping"):
			{
				if ( Towers.Take( 3 ).Any( t => t.Broken ) ) { CoordLog( "<r>Coordinate radar error.</>" ); ScanSound( "coord_fail" ); break; }
				if ( Slewing || pendingDownload != null ) { CoordLog( "<r>Error code [1] Satellites are active</>" ); ScanSound( "coord_active" ); break; }
				var radius = Triangle().Radius;
				if ( radius <= 1 || Enumerable.Range( 0, 3 ).Any( i => Vec.Distance( vertices[i], vertices[(i + 1) % 3] ) > 740
					|| Vec.Distance( vertices[i], settledVertices[i] ) > .1f ) )
				{
					CoordLog( "<r>Sensor error: invalid area or offset radar</>" );
					ScanSound( "coord_fail" );
					LastPing = "Invalid triangle";
					break;
				}
				var rate = Upg( "pingspeed", 1, 4 ) / (radius / 100 + 1) / 5;
				ping = pingTotal = (1 + 1 / 2f + 1 / 3f) / rate;
				cursorInput = cursorVelocity = default;
				LastPing = "Pinging";
				CoordLog( "Pinging..." );
				ScanSound( "coord_start" );
				break;
			}

			// Knobs set the sweep speed; the toggles run the sweep (offset += speed·dt).
			case ("Download", "frequency") when Number( 1, out var freq ): frequency = Math.Clamp( freq, 0, 1000 ); break;
			case ("Download", "polarity") when Number( 1, out var pol ): polarity = ((pol % 360) + 360) % 360; break;
			case ("Download", "ftune") when Number( 1, out var df ) && Math.Abs( (long)df ) is 1 or 10 or 100: fSpeed = Math.Clamp( fSpeed + df, -1000, 1000 ); break;
			case ("Download", "ptune") when Number( 1, out var dp ) && Math.Abs( (long)dp ) is 1 or 5 or 15: pSpeed = Math.Clamp( pSpeed + dp, -360, 360 ); break;
			case ("Download", "fsweep"): fSweep = !fSweep; break;
			case ("Download", "psweep"): pSweep = !pSweep; break;
			case ("Download", "fstop"): fSpeed = 0; break;
			case ("Download", "pstop"): pSpeed = 0; break;
			case ("Download", "direction"): direction = (direction + 1) % 3; break;
			case ("Download", "discard"): Notify( "Download", active == null ? "No signal to delete" : "Signal deleted" ); active = pendingDownload = null; decoded = detector = detectorTimer = 0; CoordLog( "Signal data deleted" ); break;
			case ("Download", "save"):
				if ( !CanSave ) { Notify( "Download", active == null ? "No signal: ping one on the coordinates screen" : detector < 1 ? "The detector isn't at 100% yet" : "Download the whole signal before saving" ); break; }
				var saved = new Recording( active.Data, 0, active.Position.X / SkyWidth * 360, active.Position.Y / SkyHeight * 90, NewId() );
				archive.Add( saved );
				selected = archive.Count - 1;
				caught.Add( active.Data.Name );
				// Module 5 copies a saved download to the PC database too.
				if ( HasModule( 5 ) ) database.Add( saved );
				Notify( "Download", $"Signal saved to Playback! ({active.Data.Name})" );
				active = null;
				decoded = detector = detectorTimer = 0;
				CoordLog( "Signal data deleted" );
				ListsVersion++;
				break;

			case ("Playback", "select") when Number( 1, out var pick ) && pick >= 0 && pick < archive.Count: selected = pick; break;
			case ("Playback", "next") when archive.Count > 0: selected = (selected + 1) % archive.Count; break;
			case ("Playback", "play") when archive.Count == 0: Notify( "Playback", "Playback is empty: save a signal on the download desk first" ); break;
			case ("Playback", "play"):
				if ( PlayingStation == "Playback" ) FinishPlayback(); else Play( "Playback", archive[selected] ); break;
			case ("Playback", "stop") when PlayingStation == "Playback": FinishPlayback(); break;
			case ("Playback", "transfer") when slot == null: Notify( "Playback", "Insert a drive into the playback slot first" ); break;
			case ("Playback", "transfer"):
				// Moves both ways: export writes the drive and deletes the signal; import saves it and clears the drive even if refused.
				if ( slot.Content is { } incoming )
				{
					slot.Content = null;
					if ( archive.Any( r => r.Id == incoming.Id ) ) Notify( "Playback", $"'{incoming.Data.Name}' is already in the list" );
					else
					{
						archive.Add( incoming );
						selected = archive.Count - 1;
						Notify( "Playback", $"Imported '{incoming.Data.Name}' (Lv{incoming.Level}) from the drive" );
					}
				}
				else if ( archive.Count > 0 )
				{
					if ( PlayingStation == "Playback" ) FinishPlayback();
					slot.Content = archive[selected];
					archive.RemoveAt( selected );
					selected = Math.Max( 0, Math.Min( selected, archive.Count - 1 ) );
					Notify( "Playback", $"Moved signal '{slot.Content.Data.Name}' to the drive (Lv{slot.Content.Level})" );
				}
				else Notify( "Playback", "Nothing to export: the drive and the playback list are empty" );
				ListsVersion++;
				break;
			case ("Playback", "savepc") when archive.Count == 0: Notify( "Playback", "Nothing to save" ); break;
			case ("Playback", "savepc") when database.Contains( archive[selected] ): Notify( "Playback", "Already in the PC database" ); break;
			case ("Playback", "savepc"):
				database.Add( archive[selected] );
				ListsVersion++;
				Notify( "Playback", $"Saved '{archive[selected].Data.Name}' to the PC database" );
				break;
			case ("Playback", "delete") when archive.Count > 0:
				if ( PlayingStation == "Playback" ) FinishPlayback();
				archive.RemoveAt( selected ); selected = Math.Max( 0, Math.Min( selected, archive.Count - 1 ) ); ListsVersion++; break;

			// R1 comp_uploadData: a recorded drive uploads into console memory (emptying the drive); a blank drive exports it back.
			case ("Processing", "transfer"):
				if ( processing ) { Notify( "Processing", "Stop processing before transferring data" ); break; }
				var pDrive = slot ?? ProcessingDrive;
				if ( pDrive == null ) { Notify( "Processing", "Insert a drive into the processing slot first" ); break; }
				if ( processorSlot == null )
				{
					if ( pDrive.Content is not { } procIncoming ) { Notify( "Processing", "This drive is blank: export a signal onto it at playback" ); break; }
					processorSlot = procIncoming;
					pDrive.Content = null;
					procProgress = 0;
					Notify( "Processing", $"Loaded {procIncoming.Data.Name} Lv{procIncoming.Level} into processor" );
					if ( HasModule( 3 ) && procIncoming.Level < Math.Min( targetLevel, LevelCap ) ) processing = true;
				}
				else if ( pDrive.Content == null )
				{
					pDrive.Content = processorSlot;
					Notify( "Processing", $"Exported {processorSlot.Data.Name} Lv{processorSlot.Level} onto drive" );
					processorSlot = null;
					procProgress = 0;
				}
				else Notify( "Processing", "Processor memory is occupied: insert a blank drive to export first" );
				break;
			case ("Processing", "level"):
				targetLevel = targetLevel % 3 + 1;
				Notify( "Processing", $"Max level Lv{targetLevel} (cap Lv{LevelCap})" );
				break;
			case ("Processing", "start") when !processing:
				// comp_start: level < 3 and level < upg_processLvl (0 until processing_level is bought).
				if ( processorSlot is not { } toProcess ) { Notify( "Processing", ProcessingDrive?.Content != null ? "Press Import\\Export to upload the drive first" : "Processor empty: insert a drive and press Import\\Export" ); break; }
				if ( LevelCap == 0 ) { Notify( "Processing", "Processing is locked: buy processing_level on the PC" ); break; }
				if ( toProcess.Level >= Math.Min( 3, LevelCap ) ) { Notify( "Processing", $"Already Lv{toProcess.Level}: the processing level is Lv{LevelCap}" ); break; }
				processing = true;
				procProgress = 0;
				Notify( "Processing", $"Processing {toProcess.Data.Name} to Lv{toProcess.Level + 1}..." );
				break;
			case ("Processing", "stop"): processing = false; break;

			case ("PC", "play") when Number( 1, out var row ) && row >= 0 && row < database.Count: Play( "PC", database[row] ); break;
			case ("PC", "stop") when PlayingStation == "PC": FinishPlayback(); break;
			case ("PC", "delete") when Number( 1, out var gone ) && gone >= 0 && gone < database.Count:
				if ( PlayingStation == "PC" ) FinishPlayback();
				database.RemoveAt( gone ); ListsVersion++; break;
			case ("PC", "buy") when args.Length > 1: Buy( args[1] ); break;
			// W5: ui_breakerComp remote toggle eased from remote_breaker_control_time (10 s down to 0.5 s at lv16).
			case ("PC", "breaker") when Number( 1, out var bi ) && bi is >= 0 and <= 4:
				if ( BreakersLocked ) { Notify( "PC", "The breakers don't respond: a transformer is down" ); break; }
				if ( pendingBreakers[bi] > 0 ) break;
				pendingBreakers[bi] = Upg( "breakertime", 10f, .5f );
				Notify( "PC", $"Toggling breaker in {pendingBreakers[bi]:0.0}s..." );
				break;
			// Emails by Lists().Emails index (newest first): selectEmail marks read, delEmail, clear all.
			case ("PC", "read") when Number( 1, out var mail ) && mail >= 0 && mail < inbox.Count && inbox[mail].New: inbox[mail].New = false; ListsVersion++; break;
			case ("PC", "delmail") when Number( 1, out var del ) && del >= 0 && del < inbox.Count: inbox.RemoveAt( del ); ListsVersion++; break;
			case ("PC", "clearmail"): inbox.Clear(); ListsVersion++; break;

			case ("Radar", "filter") when args.Length > 1: ToggleFilter( args[1] ); break;
			// ui_radar: pan ±250 px, zoom alpha 0..1, reset view, Enter sets the compass target to the view centre.
			case ("Radar", "pan") when Number( 1, out var px ) && Number( 2, out var py ):
				radarPan = new( Math.Clamp( radarPan.X + px, -250, 250 ), Math.Clamp( radarPan.Y + py, -250, 250 ) ); break;
			case ("Radar", "zoom") when Number( 1, out var dz ): radarZoom = Math.Clamp( radarZoom + dz / 100f, 0, 1 ); break;
			case ("Radar", "reset"): (radarPan, radarZoom) = (default, 0); break;
			case ("Radar", "alarm"): RadarAlarm = false; Notify( "Radar", "Alarm silenced" ); break;
			case ("Radar", "target"):
			{
				var (tx, ty) = (-radarPan.X / 250 * 700, -radarPan.Y / 250 * 700);
				TargetName = $"X={tx:F0}:Y={ty:F0}";
				TargetPosition = new( tx, ty );
				Notify( "Radar", $"Position set [X={tx:F2}:Y={ty:F2}]" );
				break;
			}
		}
	}

	Vec radarPan;
	float radarZoom;

	// ---------------------------------------------------------------- credits (lib.addPoints: store orders spend, drone sales pay)

	public void AddPoints( int delta ) => Points = Math.Max( 0, Points + delta );

	public void SetPoints( int points ) => Points = Math.Max( 0, points );

	public Dictionary<string, int> ExportUpgrades() => new( upgradeLevels, StringComparer.OrdinalIgnoreCase );

	public void ImportUpgrades( Dictionary<string, int> saved )
	{
		foreach ( var upgrade in Upgrades )
			upgradeLevels[upgrade.Id] = Math.Clamp( saved?.GetValueOrDefault( upgrade.Id ) ?? 0, 0, upgrade.Max );
		ListsVersion++;
	}

	public void SendStoryMail( string subject, string body ) => Mail( MailSender.Dr_Bao, subject, body );

	public void InjectStorySignal( string keyword )
	{
		var def = catalog.FirstOrDefault( d => !string.IsNullOrWhiteSpace( keyword ) && d.Name.Contains( keyword, StringComparison.OrdinalIgnoreCase ) )
			?? catalog.FirstOrDefault( d => d.Unique && !caught.Contains( d.Name ) )
			?? catalog.FirstOrDefault();
		if ( def == null ) return;
		sky.Add( new( def, new( Range( 2000, SkyWidth - 2000 ), Range( 1200, SkyHeight - 1200 ) ), 85f,
			clock + 600f, Range( 100, 900 ), Range( 0, 360 ), 0.15f, 0.15f, random.Next( 2 ) == 0 ) { Lifetime = 600 } );
		coordLog.Add( "<c>PRIORITY ANOMALY SIGNAL DETECTED IN SKY SECTOR</>" );
	}

	/// <summary>Spends <paramref name="cost"/> credits if the balance covers it (ui_laptop: points >= storePrice).</summary>
	public bool TrySpendPoints( int cost )
	{
		if ( cost < 0 || Points < cost ) return false;
		Points -= cost;
		return true;
	}

	bool Buy( string id )
	{
		var upgrade = Upgrades.FirstOrDefault( u => u.Id == id );
		if ( upgrade == null || upgradeLevels[id] >= upgrade.Max ) return false;
		var cost = upgrade.Cost( upgradeLevels[id] );
		if ( !TrySpendPoints( cost ) ) { Notify( "PC", $"Not enough points: {upgrade.Name} costs {cost}" ); return false; }
		upgradeLevels[id]++;
		Notify( "PC", $"{upgrade.Name} level {upgradeLevels[id]}/{upgrade.Max}" );
		ListsVersion++;
		return true;
	}

	// ---------------------------------------------------------------- physical modules and transformers (docs/computers.md §7.2, §8.4)

	public const int DeskSlots = 12, RadarSlots = 4;
	/// <summary>enum_physicalModules id per slot (0 = empty): the desk's physModSlots 0–11, then the radar's meshslot1–4.</summary>
	readonly int[] modules = new int[DeskSlots + RadarSlots];
	public IReadOnlyList<int> Modules => modules;
	public bool HasModule( int id ) => Array.IndexOf( modules, id ) >= 0;

	/// <summary>Any desk screen on its breaker and no Hot swap (32): touching a module shocks (analogDScreenTest.explotano).</summary>
	public bool ColdSwapLocked => (calcPower || downPower || coordPower || playPower) && !HasModule( 32 );

	/// <summary>D6 isModuleAllowed: radar slots take 22–26; desk slots take {1..7, 20, 21, 30, 31, 32}.</summary>
	public static bool Fits( int slot, int id ) => slot >= DeskSlots
		? id is >= 22 and <= 26
		: id is (>= 1 and <= 7) or 20 or 21 or 30 or 31 or 32;

	public bool Plug( int slot, int id )
	{
		if ( slot < 0 || slot >= modules.Length || modules[slot] != 0 || !Fits( slot, id ) ) return false;
		modules[slot] = id;
		return true;
	}

	/// <summary>Removes and returns the module in a slot (0 if empty).</summary>
	public int Unplug( int slot )
	{
		if ( slot < 0 || slot >= modules.Length ) return 0;
		var id = modules[slot];
		modules[slot] = 0;
		return id;
	}

	/// <summary>The cold-swap short circuit trips every desk breaker.</summary>
	public void Short()
	{
		calcPower = downPower = coordPower = playPower = false;
		FinishPlayback();
	}

	/// <summary>Automatic signal processing (module 3): a recording on a freshly inserted drive auto-uploads and starts processing.</summary>
	public void AutoProcess( Drive slot )
	{
		ProcessingDrive = slot;
		if ( HasModule( 3 ) && !processing && processorSlot == null && slot?.Content != null ) Command( "Processing", "transfer", slot );
	}

	/// <summary>generator.cycle of TR_1–TR_3 (whole numbers 0–100; 0 = broken).</summary>
	readonly float[] transformers = { 100, 100, 100 };
	public IReadOnlyList<float> Transformers => transformers;
	/// <summary>Transformer upgrades 0–6 (generator); none are simulated yet.</summary>
	public int TransformerUpgrades { get; set; }
	public bool BreakersLocked => transformers.Any( t => t <= 0 );

	/// <summary>Restarts a transformer: cycle back to 100 (the breakers stay off until flipped).</summary>
	public void ResetTransformer( int i ) { if ( i >= 0 && i < transformers.Length ) transformers[i] = 100; }

	/// <summary>Breaks transformer <paramref name="i"/> (0–2): every breaker shuts off and locks until restarted.</summary>
	public void BreakTransformer( int i )
	{
		if ( i < 0 || i >= transformers.Length || transformers[i] <= 0 ) return;
		transformers[i] = 0;
		calcPower = downPower = coordPower = playPower = lightPower = false;
		FinishPlayback();
		if ( !HasModule( 1 ) ) return;
		var text = $"Transformer \"TR_{i + 1}\" is down!";
		Mail( MailSender.Auto, "!!!Automatic Alert System!!!", text );
		foreach ( var terminal in terminals ) terminal.Write( $"<r>{text}</>" );
		Notify( "Alert", text );
	}

	/// <summary>
	/// generatorFuckuper: every 30 s one random transformer loses 1 cycle if three rolls pass (power ratio,
	/// lerp(0.35, 0.05, upgrades/6), clamp(day/7)); at 0 it breaks: every breaker off and locked until restarted.
	/// </summary>
	void TickTransformers( float dt )
	{
		if ( (transformerTimer -= dt) > 0 ) return;
		transformerTimer = 30;
		var i = random.Next( transformers.Length );
		if ( transformers[i] <= 0 || random.NextDouble() >= UsedPower / 1500 || random.NextDouble() >= Lerp( .35f, .05f, TransformerUpgrades / 6f )
			|| random.NextDouble() >= Math.Clamp( Day / 7f, 0, 1 ) ) return;
		if ( --transformers[i] > 0 ) return;
		BreakTransformer( i );
	}

	void WriteTransformers( Terminal t )
	{
		for ( int i = 0; i < transformers.Length; i++ )
			t.Write( $"Transformer <c>\"TR_{i + 1}\"</> is <g>\"Active\"</> | Power: <y>{transformers[i]:0}</>" );
	}

	// ---------------------------------------------------------------- coordinate towers cr1–cr3 and the radio tower (spec-cctv-towers-weather §2)

	/// <summary>A tower's fuse slots (0 empty, 1 live, 2 broken), state and first-hit grace (coordinate towers only).</summary>
	public sealed class Tower( string name, byte[] fuses, bool coordinate )
	{
		public string Name => name;
		public byte[] Fuses => fuses;
		public bool Coordinate => coordinate;
		public bool Broken { get; set; }
		public int Grace { get; set; }
		public int Live => fuses.Count( f => f == 1 );
		/// <summary>-1 offline, else live fuses.</summary>
		public int Health => Broken ? -1 : Live;
	}

	/// <summary>cr1, cr2, cr3 (8 slots, 4 live) and the radio tower (6 slots, 3 live).</summary>
	public Tower[] Towers { get; } =
	{
		new( "cr1", new byte[] { 1, 1, 1, 1, 0, 0, 0, 0 }, true ), new( "cr2", new byte[] { 1, 1, 1, 1, 0, 0, 0, 0 }, true ),
		new( "cr3", new byte[] { 1, 1, 1, 1, 0, 0, 0, 0 }, true ), new( "radio", new byte[] { 1, 1, 1, 0, 0, 0 }, false ),
	};
	public Tower Radio => Towers[3];
	public bool RadioOnline => !Radio.Broken;
	public Tower FindTower( string name ) => Towers.FirstOrDefault( t => t.Name.Equals( name, StringComparison.OrdinalIgnoreCase ) );
	float coordTimer = 3000 + 600 * Random.Shared.NextSingle(), radioTimer = 2400 + 1200 * Random.Shared.NextSingle();
	bool coordFirst;
	int coordTowerId = Random.Shared.Next( 3 );

	/// <summary>Scramble Radar Dish() / radiotower.scramble(): grace absorbs the hit, else a live fuse burns, else the tower goes down.</summary>
	public void Scramble( Tower t )
	{
		if ( t.Coordinate && t.Grace > 0 ) { t.Grace--; return; }
		var live = Array.IndexOf( t.Fuses, (byte)1 );
		if ( live >= 0 ) t.Fuses[live] = 2;
		else if ( t.Broken ) return;
		else t.Broken = true;
		// Global alert module (1): hint, Auto email and console line.
		if ( !HasModule( 1 ) ) return;
		var text = (t.Coordinate ? $"Coordinate radar \"{t.Name}\" " : "Radio tower ") + (live >= 0 ? "has been damaged!" : "is down!");
		Mail( MailSender.Auto, "!!!Automatic Alert System!!!", text );
		foreach ( var terminal in terminals ) terminal.Write( $"<r>{text}</>" );
		Notify( "Alert", text );
	}

	/// <summary>
	/// Host tower commands (VotvShared.ReceiverCommand): "tower.fuse cr1" inserts a fuse (first empty slot, else swaps a burnt one),
	/// "tower.pull cr1 slot" empties a burnt slot, "tower.repair cr1" (solved puzzle + lever: grace 1 on coordinate towers),
	/// "tower.break cr1" scrambles it. True when it did something.
	/// </summary>
	public bool TowerCommand( string command )
	{
		var args = (command ?? "").ToLowerInvariant().Split( ' ', StringSplitOptions.RemoveEmptyEntries );
		if ( args.Length < 2 || FindTower( args[1] ) is not { } t ) return false;
		switch ( args[0] )
		{
			case "tower.fuse":
			{
				var slot = args.Length > 2 && int.TryParse( args[2], out var s ) ? s : Array.IndexOf( t.Fuses, (byte)0 );
				if ( slot < 0 ) slot = Array.IndexOf( t.Fuses, (byte)2 );
				if ( slot < 0 || slot >= t.Fuses.Length || t.Fuses[slot] == 1 ) return false;
				t.Fuses[slot] = 1;
				// Easy++ / Easy: a fuse insert also solves the puzzle (no grace).
				if ( Difficulty <= 1 ) t.Broken = false;
				return true;
			}
			case "tower.pull" when args.Length > 2 && int.TryParse( args[2], out var slot ) && slot >= 0 && slot < t.Fuses.Length && t.Fuses[slot] == 2:
				t.Fuses[slot] = 0;
				return true;
			case "tower.repair" when t.Broken:
				t.Broken = false;
				if ( t.Coordinate ) t.Grace = 1;
				return true;
			case "tower.break":
				Scramble( t );
				return true;
		}
		return false;
	}

	/// <summary>generatorFuckuper.timer_coordTowers (3000–3600 s, p = lerp(0, 0.75, day/14), first success free) and radiotower.breakdown (2400–3600 s, lerp(0, 0.7)).</summary>
	void TickTowers( float dt )
	{
		var ramp = Math.Clamp( Day / 14f, 0, 1 );
		if ( (coordTimer -= dt) <= 0 )
		{
			coordTimer = Range( 3000, 3600 );
			if ( random.NextDouble() < .75f * ramp )
			{
				if ( !coordFirst ) coordFirst = true;
				else if ( !Towers[coordTowerId].Broken ) Scramble( Towers[coordTowerId] );
			}
			if ( random.NextDouble() < .1 ) coordTowerId = random.Next( 3 );
		}
		if ( (radioTimer -= dt) <= 0 )
		{
			radioTimer = Range( 2400, 3600 );
			if ( random.NextDouble() < .7f * ramp ) Scramble( Radio );
		}
	}

	static string Describe( Recording rec ) => rec == null ? "Empty" : $"{rec.Data.Name}  LV{rec.Level}";
	public static string DescribeDrive( Drive slot ) => slot == null ? "" : Describe( slot.Content );

	public DeskState Snapshot()
	{
		var (f, p) = Filters();
		var (radius, center, _) = Triangle();
		return new DeskState
		{
			Power = new[] { calcPower, downPower, coordPower, playPower, lightPower },
			PowerRate = PowerRate,
			Time = ClockText,
			Day = Day,
			Credits = Points,
			Vertices = settledVertices.SelectMany( v => new[] { v.X, v.Y } ).ToArray(),
			Center = new[] { center.X, center.Y, radius },
			Returns = sky.SelectMany( s => new[] { s.Position.X, s.Position.Y, s.Radius } ).ToArray(),
			Ping = Math.Max( 0, ping ),
			PingTotal = pingTotal,
			PingStage = PingStage,
			PingStatus = ping > 0 ? "Pinging" : active != null ? "Locked: download in progress" : LastPing,
			Locked = active != null,
			DirectionOk = active != null && (downloadDirection == direction || HasModule( 4 )),
			Signal = active?.Data.Name,
			SignalQuality = active?.Data.Quality ?? 0,
			SignalFreq = active?.Data.Frequency ?? 0,
			DownloadRate = lastDownloadRate,
			DownloadSize = active?.Data.Size ?? 0,
			Downloaded = active == null ? 0 : decoded / active.Data.Size,
			Detector = detector,
			Frequency = frequency,
			Polarity = polarity,
			Direction = direction,
			FMatch = f,
			PMatch = p,
			FHint = active == null ? 0 : MathF.Pow( 1 - Math.Abs( frequency - active.Frequency ) / 1000, 6 ),
			PHint = active == null ? 0 : (1 + MathF.Cos( (polarity - active.Polarity) * MathF.PI / 180 )) / 2,
			FSpeed = fSpeed, PSpeed = pSpeed, FSweep = fSweep, PSweep = pSweep,
			Slewing = Slewing,
			CanSave = CanSave,
			Azimuth = Azimuth,
			Elevation = Elevation,
			Processor = processorSlot?.Data.Name,
			ProcLevel = processorSlot?.Level ?? 0,
			ProcSize = processorSlot?.Data.Size ?? 0,
			ProcessRate = lastProcessRate,
			Processing = processing,
			ProcProgress = procProgress,
			TargetLevel = targetLevel,
			LevelCap = LevelCap,
			Selected = selected,
			Playing = playingName,
			PlayingStation = PlayingStation,
			DroneMessage = DroneMessage,
			DishCalibration = Dishes.Select( d => d.Calibration ).ToArray(),
			DishMoving = Dishes.Select( d => d.Moving ).ToArray(),
			DishLevels = Dishes.Select( d => d.Level ).ToArray(),
			Target = TargetName,
			TargetPosition = TargetPosition is { } t ? new[] { t.X, t.Y } : null,
			Filters = filters.ToArray(),
			RadarPanX = radarPan.X, RadarPanY = radarPan.Y, RadarZoom = Lerp( HasModule( 24 ) ? .7071f : 1, 3, radarZoom ),
			RadarAlarm = RadarAlarm,
			RadarSweepSeconds = Upg( "radarspeed", 5, 2 ),
			RadarHistLevel = upgradeLevels["radarhist"],
			RadarClearSerial = RadarClearSerial,
			PendingBreakers = pendingBreakers.Select( t => t > 0 ).ToArray(),
			CoordTarget = coordTarget,
			View = new[] { view.X, view.Y },
			CoordCooldown = coordCooldown,
			CoordMaxCooldown = MaxCooldown,
			QuickArrows = clock < quickUntil ? quickReturns.SelectMany( s => new[] { s.Position.X, s.Position.Y, Math.Clamp( (s.Expires - (quickUntil - 3)) / s.Lifetime, 0, 1 ) } ).ToArray() : Array.Empty<float>(),
			QuickSeconds = Math.Max( 0, quickUntil - clock ),
			ReturnWinding = sky.Select( s => s.Winding ).ToArray(),
			ReturnLife = sky.Select( s => Math.Clamp( (s.Expires - clock) / s.Lifetime, 0, 1 ) ).ToArray(),
			CoordLog = coordLog.ToArray(),
			TowerHealth = Towers.Select( t => t.Health ).ToArray(),
			TowerFuses = Towers.SelectMany( t => t.Fuses.Select( b => (int)b ) ).ToArray(),
			BreakersLocked = BreakersLocked,
			UnreadMail = inbox.Count( m => m.New ),
			TaskActive = Task.Active,
			TaskSigRequired = Task.SigRequired.ToArray(),
			TaskSigCompleted = Task.SigCompleted.ToArray(),
			TaskDishes = Task.RequiredDishes.Where( d => d >= 0 ).Select( DailyTask.TechName ).ToArray(),
		};
	}

	static RecordRow Row( Recording r ) => new()
	{
		Name = r.Data.Name, Level = r.Level, Value = r.Value(), Quality = r.Data.Quality, Frequency = r.Data.Frequency,
		Size = r.Data.Size, Azimuth = r.Azimuth, Elevation = r.Elevation
	};

	public DeskLists Lists() => new()
	{
		DishNames = Dishes.Select( d => d.Name.ToUpperInvariant() ).ToArray(),
		DishPositions = Dishes.SelectMany( d => new[] { d.X, d.Y } ).ToArray(),
		Archive = archive.Select( Row ).ToList(),
		Database = database.Select( Row ).ToList(),
		Upgrades = Upgrades.Select( u => new UpgradeRow
		{
			Id = u.Id, Name = u.Name, Description = u.Description, Level = upgradeLevels[u.Id], Max = u.Max,
			Cost = upgradeLevels[u.Id] >= u.Max ? -1 : u.Cost( upgradeLevels[u.Id] )
		} ).ToList(),
		Emails = inbox.Select( e => new EmailRow
		{
			From = e.From, Sender = e.From, Subject = e.Subject, Body = e.Body, Time = e.Time, Day = e.Day, Hour = e.Hour, Minute = e.Minute,
			New = e.New, Stamp = $"{e.Time} D:{e.Day}"
		} ).ToList(),
	};
}
