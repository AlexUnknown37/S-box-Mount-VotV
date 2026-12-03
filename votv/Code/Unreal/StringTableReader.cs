using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Votv.Unreal;

/// <summary>
/// Reads UE 4.27 UStringTable assets (namespace + key/value FString map after UObject tagged properties).
/// Used by <see cref="VotvCatalog.ReadText"/> to resolve ETextHistoryType::StringTableEntry (11) keys.
/// </summary>
public sealed class StringTableData
{
	public string TableNamespace { get; init; } = "";
	public Dictionary<string, string> Entries { get; } = new( StringComparer.OrdinalIgnoreCase );
}

public static class StringTableReader
{
	static readonly ConditionalWeakTable<UnrealPak, Dictionary<string, StringTableData>> Cache = new();

	public static StringTableData Read( UnrealPackage pkg )
	{
		var export = pkg.FindExport( "StringTable" );
		if ( export is null ) return null;
		var r = pkg.ExportReader( export );
		PropertyReader.ReadTagged( pkg, r );
		PropertyReader.SkipObjectGuid( r );
		var ns = r.FString() ?? "";
		var count = r.I32();
		var data = new StringTableData { TableNamespace = ns };
		if ( count < 0 || count > 100_000 ) return data;
		for ( int i = 0; i < count; i++ )
		{
			var key = r.FString() ?? "";
			var val = r.FString() ?? "";
			data.Entries[key] = val;
		}
		return data;
	}

	/// <summary>Looks up a key in a /Game/... StringTable asset, caching loaded tables per pak.</summary>
	public static string Resolve( UnrealPak pak, string tableId, string key )
	{
		if ( pak is null || string.IsNullOrWhiteSpace( tableId ) || string.IsNullOrWhiteSpace( key ) ) return null;
		var map = Cache.GetOrCreateValue( pak );
		lock ( map )
		{
			if ( !map.TryGetValue( tableId, out var table ) )
			{
				table = null;
				try
				{
					var dot = tableId.IndexOf( '.' );
					var pkgPath = dot >= 0 ? tableId[..dot] : tableId;
					if ( pkgPath.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) )
						pkgPath = "VotV/Content/" + pkgPath[6..];
					table = Read( new UnrealPackage( pak, pkgPath ) );
				}
				catch { }
				map[tableId] = table;
			}
			return table != null && table.Entries.TryGetValue( key, out var value ) ? value : null;
		}
	}
}
