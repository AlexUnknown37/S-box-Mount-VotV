using System;
using System.Collections.Generic;
using System.Linq;
using Votv.Unreal;

namespace Votv.Signals;

public sealed record SignalDefinition(
	string Name,
	float Weight,
	float Size,
	int Price,
	int Quality,
	int Frequency,
	bool Unique,
	string[] Audio,
	int[][] DayIntervals = null,
	int[][] HourIntervals = null,
	bool IsFunny = false,
	int[] ResponseKinds = null,
	string SpecialResponse = null,
	string[] Texts = null )
{
	/// <summary>Matches VotV regenWeights: empty list = always allowed; each pair [a, b] allows x >= a and (b < 0 || x <= b).</summary>
	public static bool MatchesIntervals( int[][] intervals, int value )
	{
		if ( intervals is null || intervals.Length == 0 ) return true;
		for ( int i = 0; i < intervals.Length; i++ )
		{
			var pair = intervals[i];
			if ( pair is null || pair.Length < 2 ) continue;
			if ( value >= pair[0] && (pair[1] < 0 || value <= pair[1]) ) return true;
		}
		return false;
	}
}

public sealed record ResponsePool( string[] Topics, string[] Bodies, int Priority );

/// <summary>Scientist reply templates read from list_charactersSignalResponse and list_specialResponses.</summary>
public sealed class SignalResponseTable
{
	// Order matches enum_signalResponse (0..6) plus 7 = empty.
	public static readonly string[] ResponseSlots =
	{
		"normal_raw", "normal_low", "normal_noisy", "normal_clear",
		"interest_noisy", "interest_clear", "spooky_clear", "empty"
	};

	/// <summary>character row name ("Dr_Max", "Dr_Ken", "Dr_Ena") -> response slot index (0..7) -> pool.</summary>
	public Dictionary<string, Dictionary<int, ResponsePool>> ByCharacter { get; } = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>special row key ("wormhole", "earth", "arirTalk", "arirImage", "exp", "calm4", "the_evil") -> (sender, topics, bodies).</summary>
	public Dictionary<string, (string Sender, string[] Topics, string[] Bodies)> Special { get; } = new( StringComparer.OrdinalIgnoreCase );

	public (string Sender, string Subject, string Body)? Pick( int responseKind, string specialKey, Random rng )
	{
		if ( !string.IsNullOrWhiteSpace( specialKey ) )
		{
			// VotV encodes "sender:rowKey" (e.g. "dr_ena:wormhole") or bare rowKey.
			string overrideSender = null;
			var key = specialKey.Trim();
			var colon = key.IndexOf( ':' );
			if ( colon >= 0 )
			{
				overrideSender = FormatSender( key[..colon] );
				key = key[(colon + 1)..].Trim();
			}
			if ( Special.TryGetValue( key, out var sp ) && sp.Bodies.Length > 0 )
			{
				var topic = sp.Topics.Length > 0 ? sp.Topics[rng.Next( sp.Topics.Length )] : key;
				var body = sp.Bodies[rng.Next( sp.Bodies.Length )].Replace( "\\", "\n" );
				return (overrideSender ?? sp.Sender, topic, body);
			}
		}

		if ( responseKind < 0 || responseKind >= ResponseSlots.Length ) return null;
		var chars = ByCharacter.Keys.ToList();
		if ( chars.Count == 0 ) return null;
		var ch = chars[rng.Next( chars.Count )];
		if ( !ByCharacter[ch].TryGetValue( responseKind, out var pool ) || pool.Bodies.Length == 0 ) return null;
		var subj = pool.Topics.Length > 0 ? pool.Topics[rng.Next( pool.Topics.Length )] : "Signal data";
		var text = pool.Bodies[rng.Next( pool.Bodies.Length )].Replace( "\\", "\n" );
		return (FormatSender( ch ), subj, text);
	}

	static string FormatSender( string raw ) => raw.Trim().ToLowerInvariant() switch
	{
		"dr_bao" => "Dr. Bao",
		"dr_ena" => "Dr. Ena",
		"dr_max" => "Dr. Max",
		"dr_ken" => "Dr. Ken",
		"dr_ler" or "prof_lea" => "Prof. Lea",
		"user" => "???",
		_ => raw.Replace( '_', ' ' ),
	};
}

public static class SignalCatalog
{
	static Dictionary<string, PropertyBag> Rows( UnrealPak pak, string table, out UnrealPackage pkg )
	{
		pkg = new UnrealPackage( pak, "VotV/Content/main/datatables/" + table );
		var r = pkg.ExportReader( pkg.FindExport( "DataTable" ) );
		PropertyReader.ReadTagged( pkg, r );
		PropertyReader.SkipObjectGuid( r );
		int count = r.I32();
		var rows = new Dictionary<string, PropertyBag>( StringComparer.OrdinalIgnoreCase );
		for ( int i = 0; i < count; i++ )
			rows.Add( pkg.Name( r ), PropertyReader.ReadTagged( pkg, r ) );
		return rows;
	}

	static T Field<T>( PropertyBag row, string field, T fallback )
	{
		foreach ( var (key, value) in row )
			if ( key.StartsWith( field + "_", StringComparison.OrdinalIgnoreCase ) && value is T t ) return t;
		return fallback;
	}

	static int EnumIndex( PropertyBag row, string field, int fallback )
	{
		var value = Field( row, field, "" ).Split( "NewEnumerator" ).Last();
		return int.TryParse( value, out int index ) ? index : Field<byte>( row, field, (byte)fallback );
	}

	static int[][] ReadIntervals( PropertyBag row, string field )
	{
		var list = Field<List<object>>( row, field, null );
		if ( list is null || list.Count == 0 ) return Array.Empty<int[]>();
		return list.OfType<int[]>().Where( p => p.Length >= 2 ).ToArray();
	}

	static string[] ReadStrings( PropertyBag row, string field )
	{
		var list = Field<List<object>>( row, field, null );
		if ( list is null || list.Count == 0 ) return Array.Empty<string>();
		return list.OfType<string>().Where( s => !string.IsNullOrWhiteSpace( s ) ).ToArray();
	}

	public static List<SignalDefinition> Read( UnrealPak pak )
	{
		var objects = Rows( pak, "list_objects", out _ );
		var signals = Rows( pak, "list_signals", out var signalPackage );
		var catalog = new List<SignalDefinition>();
		foreach ( var (name, weight) in Rows( pak, "list_weightedObject", out _ ) )
		{
			if ( !objects.TryGetValue( name, out var obj ) ) continue;
			var key = Field( obj, "signalName", name );
			if ( !signals.TryGetValue( key, out var signal ) ) continue;
			var price = EnumIndex( signal, "price", 1 );
			var audio = new[] { "raw", "low", "noisy", "high" }.Select( level =>
				signalPackage.ImportPackagePath( Field( signal, "sound_" + level, default(ObjectRef) ).Index ) ).ToArray();
			var texts = new[] { "raw", "low", "noisy", "high" }.Select( level =>
				Field( signal, "text_" + level, "" ) ).ToArray();
			var respKinds = new[]
			{
				EnumIndex( signal, "response_raw", 0 ),
				EnumIndex( signal, "response_low", 1 ),
				EnumIndex( signal, "response_noisy", 2 ),
				EnumIndex( signal, "response_clear", 3 ),
			};
			catalog.Add( new(
				key,
				Field( weight, "chance", 0f ),
				Field( signal, "size", 1f ),
				(price + 1) * 15,
				EnumIndex( obj, "signal_qualiy", 0 ),
				EnumIndex( obj, "signal_frequency", 0 ),
				Field( signal, "unique", false ),
				audio,
				ReadIntervals( signal, "dayIntervals" ),
				ReadIntervals( signal, "hourIntervals" ),
				Field( signal, "isFunny", false ),
				respKinds,
				Field( signal, "specialResponse", "" ),
				texts ) );
		}
		return catalog.Where( d => d.Weight > 0 && d.Size > 0 ).ToList();
	}

	public static SignalResponseTable ReadResponses( UnrealPak pak )
	{
		var table = new SignalResponseTable();
		try
		{
			foreach ( var (charName, row) in Rows( pak, "list_charactersSignalResponse", out _ ) )
			{
				var map = new Dictionary<int, ResponsePool>();
				for ( int i = 0; i < SignalResponseTable.ResponseSlots.Length; i++ )
				{
					var bag = Field<PropertyBag>( row, SignalResponseTable.ResponseSlots[i], null );
					if ( bag is null ) continue;
					map[i] = new ResponsePool(
						ReadStrings( bag, "topics" ),
						ReadStrings( bag, "responses" ),
						Field( bag, "priority", 0 ) );
				}
				if ( map.Count > 0 ) table.ByCharacter[charName] = map;
			}
		}
		catch { }

		try
		{
			string[] charByIndex = { "Dr. Bao", "Prof. Lea", "Auto", "Dr. Max", "Dr. Ken", "Dr. Ena" };
			foreach ( var (key, row) in Rows( pak, "list_specialResponses", out _ ) )
			{
				var idx = EnumIndex( row, "character", 0 );
				var sender = idx >= 0 && idx < charByIndex.Length ? charByIndex[idx] : "Dr. Bao";
				table.Special[key] = (sender, ReadStrings( row, "topics" ), ReadStrings( row, "messages" ));
			}
		}
		catch { }
		return table;
	}
}
