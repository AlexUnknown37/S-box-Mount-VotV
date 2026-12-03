using System;
using System.Collections.Generic;
using System.Linq;

namespace Votv.Signals;

/// <summary>enum_emailChars: the friendly name (underscore included) is what the laptop shows.</summary>
public enum MailSender { Dr_Bao, Prof_Lea, Auto, Dr_Max, Dr_Ken, Dr_Ena, Dr_Ula, Dr_Ler, user, Dr_Noa }

/// <summary>A floppy disc's data (prop_floppyDisc: type, data blocks, readWrites). Type 4 is the ZIP disc.</summary>
public sealed class Floppy
{
	public int Type { get; set; }
	public List<string> Blocks { get; set; } = new();
	public int ReadWrites { get; set; }
	public bool Zip => Type == 4;
	/// <summary>lib.floppyFromType readWrites: data 512, ZIP 1024, blue 16, the rest 32.</summary>
	public static int DefaultReadWrites( int type ) => type switch { 3 => 512, 4 => 1024, 5 => 16, _ => 32 };
}

/// <summary>
/// VotV 0.9.0n daily task (struct_taskNew) with its creation, grading and emails, from daynightCycle.createNewTask,
/// lib.setTaskNew / lib.processTask and droneSellLocation.sell (docs/spec-daily-hash-tape-email.md §3). No s&box types.
/// </summary>
public sealed class DailyTask
{
	public static readonly int[] LevelPrice = { 10, 20, 30, 40 };
	public const int SatellitePrice = 30, TapePrice = 25;
	/// <summary>lib.getSatelliteName display list; tech name = lower case.</summary>
	public static readonly string[] SatelliteNames =
	{
		"Bravo", "Charlie", "Delta", "Echo", "Foxtrot", "Golf", "Hotel", "India", "Juliett", "Kilo", "Lima", "Mike", "November",
		"Oscar", "Papa", "Quebec", "Romeo", "Sierra", "Tango", "Uniform", "Victor", "Whiskey", "Xray", "Yankee", "Zulu",
	};
	public static string TechName( int index ) => index >= 0 && index < SatelliteNames.Length ? SatelliteNames[index].ToLowerInvariant() : "";

	public bool Active { get; set; }
	public int[] SigRequired { get; set; } = new int[4];
	public int[] SigCompleted { get; set; } = new int[4];
	/// <summary>Dish indices; delivered ones are overwritten with -1.</summary>
	public List<int> RequiredDishes { get; set; } = new();
	public int RewardSig { get; set; }
	public int RewardSat { get; set; }
	public float ReelBig { get; set; }
	public float ReelSmall { get; set; }

	/// <summary>All three parts done: the sale grades it at once.</summary>
	public bool Complete => RequiredDishes.All( d => d < 0 ) && SigRequired.Sum() <= 0 && ReelSmall > 0 && ReelBig > 0;

	/// <summary>createNewTask + setTaskNew's rewards: difficulty 0..4 → n = 1..5 dishes and n signals at the processing level.</summary>
	public static DailyTask Create( int difficulty, int processLevel, IEnumerable<int> dishIndices, Random random )
	{
		var n = Math.Clamp( difficulty, 0, 4 ) + 1;
		var task = new DailyTask { Active = true };
		task.RequiredDishes = dishIndices.OrderBy( _ => random.Next() ).Take( n ).ToList();
		task.SigRequired[Math.Clamp( processLevel, 0, 3 )] = n;
		task.RewardSig = task.SigRequired.Select( ( c, i ) => c * LevelPrice[i] ).Sum();
		task.RewardSat = SatellitePrice * task.RequiredDishes.Count;
		return task;
	}

	/// <summary>The "Daily task" email body (setTaskNew).</summary>
	public string TaskEmail()
	{
		var sigs = string.Concat( SigRequired.Select( ( c, l ) => c > 0 ? $"- {c} signals of level {l}\n{LevelPrice[l]} points reward per signal\n" : "" ) );
		var sats = string.Join( "\n", RequiredDishes.Select( d => $"- {TechName( d )}" ) );
		return $"New daily task\n\n1) Gather this amount of signals:\n{sigs}\n2) Collect information about these satellites:\n{sats}\n" +
			$"{SatellitePrice} reward points per dish\n\n3) Send us the log tapes, {TapePrice} points reward each\n\n\n" +
			$"Total reward for signals: {RewardSig} points\nTotal reward for satellites: {RewardSat} points";
	}

	/// <summary>A sold signal of <paramref name="level"/> counts toward the task. True if it did.</summary>
	public bool CountSignal( int level )
	{
		if ( !Active || level < 0 || level > 3 || SigRequired[level] <= 0 ) return false;
		SigCompleted[level]++;
		SigRequired[level]--;
		return true;
	}

	/// <summary>A ZIP disc block ("$t\r\nServer data: ...\r\n/n {name}\r\n/d ..."): marks that satellite delivered. True if it was required.</summary>
	public bool CountZipBlock( string block )
	{
		var lines = (block ?? "").Split( "\r\n", StringSplitOptions.RemoveEmptyEntries );
		if ( !Active || lines.Length < 3 || lines[2].Length < 3 ) return false;
		var index = Array.FindIndex( SatelliteNames, s => s.Equals( lines[2][3..].Trim(), StringComparison.OrdinalIgnoreCase ) );
		var at = index < 0 ? -1 : RequiredDishes.IndexOf( index );
		if ( at < 0 ) return false;
		RequiredDishes[at] = -1;
		return true;
	}

	/// <summary>lib.processTask: (points, task parts passed, "Daily task results" body).</summary>
	public (int Reward, int Parts, string Body) Grade()
	{
		bool sigs = SigRequired.All( c => c == 0 ), sats = RequiredDishes.All( d => d < 0 ), tapes = ReelSmall > 0 && ReelBig > 0;
		int failSig = SigRequired.Sum(), compSig = SigCompleted.Sum(), compSat = RequiredDishes.Count( d => d < 0 );
		var sentTapes = (ReelSmall > 0 ? 1 : 0) + (ReelBig > 0 ? 1 : 0);
		var max = failSig + compSig + RequiredDishes.Count + 2;
		var score = compSig + compSat + sentTapes;
		var grade = score == max ? 4 : (int)MathF.Floor( score / (float)max * 4 );
		var reward = (sigs ? RewardSig : 0) + (sats ? RewardSat : 0)
			+ (tapes ? (int)MathF.Round( ReelBig / 100 * TapePrice ) + (int)MathF.Round( ReelSmall / 100 * TapePrice ) : 0);
		string[] quality = { "You did bad", "You did mediocre", "You did alright", "You did good", "You did excellent" };
		string[] last = { "You must fix yourself", "Not good", "Keep going", "Okay job, but you can do better", "Very good job Dr. Kel, keep the pace" };
		var text = (sigs, sats, tapes) switch
		{
			(true, true, true) => $"You have completed all three parts of the daily task, good job, your reward: {reward} points",
			(true, false, true) => $"You couldnt send satellite information in time, you only get a reward for signals and log tapes: {reward} points",
			(false, true, true) => $"You couldnt send signals in time, you only get a reward for satellites and log tapes: {reward} points",
			(true, true, false) => $"You did 2 parts out of 3 of the daily task correctly, your reward: {reward} points\nSend us log tapes next time.",
			(false, false, true) => "You failed two parts of the daily task, you only gave us log tapes, you get the reward only for tapes.",
			(true, false, false) => $"You couldnt send satellite information and log tapes in time, you only get a reward for signals: {reward} points",
			(false, true, false) => $"You couldnt send signals and log tapes in time, you only get a reward for satellites: {reward} points",
			_ => "You failed all 3 parts of the daily task, no reward for you this time.",
		};
		var body = $"Hello Dr. Kel, the daily task results are in.\n{quality[grade]}\n\n{compSig}/{compSig + failSig} completed signals\n" +
			$"{compSat}/{RequiredDishes.Count} completed satellites\n{sentTapes}/2 log tapes\n\nTape A: {ReelBig:0.#}%\nTape B: {ReelSmall:0.#}%\n\n" +
			$"Total score: {score}/{max}\n\n{text}\n{last[grade]}";
		return (reward, (sigs ? 1 : 0) + (sats ? 1 : 0) + (tapes ? 1 : 0), body);
	}

	/// <summary>The "Daily task progress" body after a sale; <paramref name="tapesSent"/> is false when no reel was in the package.</summary>
	public string ProgressEmail( bool tapesSent )
	{
		var avg = (ReelBig + ReelSmall) / 2;
		var tapeRes = !tapesSent ? "There are no tapes in the package, please provide us with tape information."
			: avg <= 25 ? "The tapes are empty, please provide us with tape information next time."
			: avg <= 50 ? "The tapes don't have enough information, please fill these tapes with information next time."
			: avg <= 90 ? "The tapes are not full, but we can work with that. Please fill these tapes with 'full' information next time."
			: "The tapes are completely filled.";
		var tapes = tapesSent ? $"\nTapes: \n- Tape A is filled by {ReelBig:0.#} percent\n- Tape B is filled by {ReelSmall:0.#} percent\n{tapeRes}\n" : $"\n{tapeRes}\n";
		var left = RequiredDishes.Where( d => d >= 0 ).ToList();
		var sats = left.Count == 0 ? "" : "Required satellites:\n" + string.Join( "\n", left.Select( d => $"- {TechName( d )}" ) );
		return $"Daily task progress\n\nSignals: {SigCompleted.Sum()} out of {SigCompleted.Sum() + SigRequired.Sum()}\n\n" +
			$"Satellites: {RequiredDishes.Count - left.Count} out of {RequiredDishes.Count}\n{tapes}\n{sats}\n";
	}

	/// <summary>daynightCycle weekly results (Z % 7 == 0): (bonus points, "Weekly results" body).</summary>
	public static (int Points, string Body) Weekly( int parts ) => parts >= 21
		? (800, "Dr Kel, your performance was quite pleasant this week, 800 bonus points has been sent to your account balance as a reward.")
		: parts <= 0 ? (0, "Dr Kel, unfortunately your performance wasnt good enough, i cannot send you a reward this week. Try better next time.")
		: (parts * 20, $"Dr Kel, your performance wasnt the best, so we cannot give you the complete reward. There are your {parts * 20} points as a bonus, and be more efficient next time.");

	/// <summary>dish.generteHashcode: "NN\r\n" + 8 lines of Base64Url(64 random bytes), 706 characters.</summary>
	public static string NewHashcode( int index, Random random )
	{
		var lines = new string[9];
		lines[0] = index.ToString( "00" );
		var bytes = new byte[64];
		for ( var i = 1; i < 9; i++ )
		{
			random.NextBytes( bytes );
			lines[i] = Base64Url( bytes );
		}
		return string.Join( "\r\n", lines );
	}

	public static string Base64Url( byte[] bytes ) => Convert.ToBase64String( bytes ).TrimEnd( '=' ).Replace( '+', '-' ).Replace( '/', '_' );

	/// <summary>dish.getFloppyData: the block sv.request and Kerfur-Omega write to a floppy.</summary>
	public static string FloppyBlock( string techName, string hashcode ) => $"$t\r\nServer data: /n name ; /d data\r\n/n {techName}\r\n/d {hashcode}";

	/// <summary>Offline check of the numbers in the spec; throws on a mismatch.</summary>
	public static void SelfCheck()
	{
		static void Assert( bool ok, string what ) { if ( !ok ) throw new InvalidOperationException( "DailyTask.SelfCheck: " + what ); }
		var random = new Random( 1 );
		Assert( NewHashcode( 3, random ).Length == 706 && NewHashcode( 3, random ).StartsWith( "03\r\n" ), "hashcode is 706 chars" );
		var task = Create( 2, 0, Enumerable.Range( 0, 24 ), random );
		Assert( task.RequiredDishes.Count == 3 && task.SigRequired[0] == 3 && task.RewardSig + task.RewardSat + 2 * TapePrice == 170, "normal level 0 max reward 170" );
		Assert( task.Grade().Reward == 0 && task.Grade().Parts == 0, "nothing done pays nothing" );
		for ( var i = 0; i < 3; i++ ) task.CountSignal( 0 );
		foreach ( var d in task.RequiredDishes.ToList() ) Assert( task.CountZipBlock( FloppyBlock( TechName( d ), "x" ) ), "zip block marks its dish" );
		(task.ReelBig, task.ReelSmall) = (100, 100);
		Assert( task.Complete, "all parts complete" );
		var (reward, parts, body) = task.Grade();
		Assert( reward == 170 && parts == 3 && body.Contains( "You did excellent" ) && body.Contains( "Total score: 8/8" ), "grade 4 at full score" );
		Assert( Weekly( 21 ).Points == 800 && Weekly( 5 ).Points == 100 && Weekly( 0 ).Points == 0, "weekly bonus" );
	}
}
