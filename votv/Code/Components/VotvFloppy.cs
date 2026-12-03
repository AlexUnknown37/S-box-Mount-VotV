using System;
using System.Collections.Generic;
using System.Text;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvFloppy : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// A VotV prop_floppyDisc_*: its tier (the colour sets the read-write budget) and the satellite hashcode blocks written onto it
/// (docs/spec-daily-hash-tape-email.md §2.3-2.5). Server discs (red/green/yellow/orange, blue) take blocks from <c>sv.request</c>;
/// the white ZIP disc is what the delivery drone buys. Blocks live in one synced string, so every machine sees the same disc.
/// </summary>
[Title( "VotV Floppy" ), Category( "Voices of the Void" ), Icon( "save" )]
public sealed partial class VotvFloppy : Component
{
	/// <summary>lib.floppyFromType: zip (type 4), data (3), blue (5), and the 32-use red / green / yellow / orange server discs.</summary>
	[Property] public string Tier { get; set; } = "red";

	/// <summary>readWrites per tier: ZIP 1024, data 512, blue 16, standard 32.</summary>
	public static int Capacity( string tier ) => (tier ?? "").ToLowerInvariant() switch { "zip" => 1024, "data" => 512, "blue" => 16, _ => 32 };

	public bool IsZip => string.Equals( Tier, "zip", StringComparison.OrdinalIgnoreCase );

	// The block text always starts "NN\r\n" and holds eight 86-char Base64Url lines: 4 + 8 * 86 + 7 * 2.
	public const int HashcodeLength = 706;
	const char EntrySeparator = '\u001e', FieldSeparator = '\u001f';

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	/// <summary>readWrites left (-1 until the first read: starts at the tier's capacity).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int UsesLeft { get; set; } = -1;
	/// <summary>"name US hashcode" entries joined by RS (satellite names and Base64Url never hold those characters).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string Blob { get; set; } = "";
#pragma warning restore CS0618

	/// <summary>One stored block: <c>/n {SatelliteName}</c> and <c>/d {Hashcode}</c> of dish.getFloppyData().</summary>
	public readonly record struct Entry( string SatelliteName, string Hashcode );

	protected override void OnStart()
	{
		if ( Networking.IsHost && UsesLeft < 0 ) UsesLeft = Capacity( Tier );
	}

	/// <summary>readWrites left, or the full budget for a disc nobody has touched yet.</summary>
	public int Remaining => UsesLeft < 0 ? Capacity( Tier ) : UsesLeft;

	/// <summary>Whether <paramref name="hashcode"/> has the shape dish.generteHashcode() makes.</summary>
	public static bool IsHashcode( string hashcode ) => hashcode is { Length: HashcodeLength };

	public IReadOnlyList<Entry> Entries
	{
		get
		{
			var list = new List<Entry>();
			foreach ( var raw in (Blob ?? "").Split( EntrySeparator, StringSplitOptions.RemoveEmptyEntries ) )
			{
				var at = raw.IndexOf( FieldSeparator );
				if ( at > 0 ) list.Add( new( raw[..at], raw[(at + 1)..] ) );
			}
			return list;
		}
	}

	public bool Contains( string hashcode ) => Entries.Any( e => e.Hashcode == hashcode );

	void Store( IEnumerable<Entry> entries )
	{
		var text = new StringBuilder();
		foreach ( var e in entries ) text.Append( e.SatelliteName ).Append( FieldSeparator ).Append( e.Hashcode ).Append( EntrySeparator );
		Blob = text.ToString();
	}

	/// <summary>
	/// Host: writes a block (costs one read-write). False when the disc is out of read-writes, already holds the hashcode
	/// (<c>Floppy already contains server information</c>) or the arguments are malformed.
	/// </summary>
	public bool Write( string satelliteName, string hashcode )
	{
		if ( !Networking.IsHost || string.IsNullOrWhiteSpace( satelliteName ) || !IsHashcode( hashcode ) ) return false;
		if ( Tier.Equals( "data", StringComparison.OrdinalIgnoreCase ) ) return false; // the data disc can't hold server data
		if ( UsesLeft < 0 ) UsesLeft = Capacity( Tier );
		if ( UsesLeft <= 0 || Contains( hashcode ) ) return false;
		Store( Entries.Append( new( satelliteName.ToLowerInvariant(), hashcode ) ) );
		UsesLeft--;
		return true;
	}

	/// <summary>Host: removes a block (the laptop's erase / move-to-buffer; it costs a read-write too).</summary>
	public bool Remove( int index )
	{
		if ( !Networking.IsHost || UsesLeft == 0 ) return false;
		var list = Entries.ToList();
		if ( index < 0 || index >= list.Count ) return false;
		list.RemoveAt( index );
		Store( list );
		if ( UsesLeft < 0 ) UsesLeft = Capacity( Tier );
		UsesLeft--;
		return true;
	}

	/// <summary>Host: copies block <paramref name="index"/> onto a ZIP disc (laptop buffer -> disc transfer, one read-write each side).</summary>
	public bool CopyTo( VotvFloppy zip, int index )
	{
		if ( !Networking.IsHost || !zip.IsValid() || !zip.IsZip ) return false;
		var list = Entries;
		if ( index < 0 || index >= list.Count || zip.Contains( list[index].Hashcode ) ) return false;
		if ( !zip.Write( list[index].SatelliteName, list[index].Hashcode ) ) return false;
		if ( UsesLeft < 0 ) UsesLeft = Capacity( Tier );
		UsesLeft = Math.Max( 0, UsesLeft - 1 );
		return true;
	}

	/// <summary>dish.getFloppyData(): the text block a drone sale or the laptop reads for one entry.</summary>
	public static string Block( Entry e ) => $"$t\r\nServer data: /n name ; /d data\r\n/n {e.SatelliteName}\r\n/d {e.Hashcode}";
}
