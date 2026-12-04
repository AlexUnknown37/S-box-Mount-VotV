#if VOTV_TRUSTED
using System;
using System.Text.RegularExpressions;

namespace Votv;

/// <summary>
/// Finds the user's VotV install (VotV isn't on Steam, so there's no app id to ask). First hit wins; a candidate is
/// accepted when it holds VotV/Content/Paks/VotV-WindowsNoEditor.pak. No s&amp;box dependency, so SelfCheck() can run
/// in any console project. Read-only except the votv.path.txt cache; config/mounts.json is never written.
/// </summary>
static class VotvInstall
{
	const string PakRel = "VotV/Content/Paks/VotV-WindowsNoEditor.pak";
	static readonly string[] SkipDirs = { "Windows", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin", "System Volume Information" };

	/// <summary>The mount's own folder: next to the DLL, else mounts/votv (a DLL loaded from bytes has no Location).</summary>
	static string MountDir()
	{
		var dir = System.IO.Path.GetDirectoryName( typeof( VotvInstall ).Assembly.Location );
		return !string.IsNullOrEmpty( dir ) ? dir : "mounts/votv";
	}

	internal static string PathFile() => System.IO.Path.Combine( MountDir(), "votv.path.txt" );

	/// <summary>
	/// Turns a user-supplied path into the WindowsNoEditor folder, or null. Accepts that folder, its parent, the Paks
	/// folder, the pak itself, VotV-Win64-Shipping.exe (VotV/Binaries/Win64), with stray quotes or spaces.
	/// </summary>
	internal static string Normalize( string path )
	{
		if ( string.IsNullOrWhiteSpace( path ) ) return null;
		try
		{
			var dir = System.IO.Path.GetFullPath( path.Trim().Trim( '"' ).Trim() );
			if ( System.IO.File.Exists( dir ) ) dir = System.IO.Path.GetDirectoryName( dir );
			// The Paks folder and Binaries/Win64 are both three levels under the root.
			foreach ( var root in new[] { dir, System.IO.Path.Combine( dir, "WindowsNoEditor" ), System.IO.Path.GetFullPath( System.IO.Path.Combine( dir, "..", "..", ".." ) ) } )
				if ( System.IO.File.Exists( System.IO.Path.Combine( root, PakRel ) ) ) return System.IO.Path.TrimEndingDirectorySeparator( root );
		}
		catch ( Exception ) { }
		return null;
	}

	/// <summary>Library folders from a Steam libraryfolders.vdf: every "path" value, unescaped.</summary>
	internal static List<string> ParseLibraryFolders( string vdf ) =>
		Regex.Matches( vdf ?? "", "\"path\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"" ).Select( m => m.Groups[1].Value.Replace( "\\\\", "\\" ) ).ToList();

	/// <summary>
	/// Breadth-first folder walk (shallow folders of every root first), checking each folder with Normalize.
	/// shortcut: skips hidden/system folders and junctions, so a game behind a junction is missed; set votv.path.txt.
	/// </summary>
	static string Scan( IEnumerable<string> roots, int depth, TimeSpan cap )
	{
		var clock = System.Diagnostics.Stopwatch.StartNew();
		var options = new System.IO.EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = System.IO.FileAttributes.Hidden | System.IO.FileAttributes.System | System.IO.FileAttributes.ReparsePoint };
		var level = roots.Where( System.IO.Directory.Exists ).ToList();
		for ( var d = 0; d <= depth && level.Count > 0; d++ )
		{
			var next = new List<string>();
			foreach ( var dir in level )
			{
				if ( clock.Elapsed > cap ) return null;
				if ( Normalize( dir ) is { } hit ) return hit;
				if ( d == depth ) continue;
				try
				{
					next.AddRange( System.IO.Directory.EnumerateDirectories( dir, "*", options )
						.Where( x => !SkipDirs.Contains( System.IO.Path.GetFileName( x ), StringComparer.OrdinalIgnoreCase ) ) );
				}
				catch ( Exception ) { }
			}
			level = next;
		}
		return null;
	}

	static IEnumerable<string> SteamLibraries()
	{
		var steam = new List<string>();
		if ( OperatingSystem.IsWindows() )
		{
			foreach ( var (hive, sub, name) in new[]
			{
				(Microsoft.Win32.Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
				(Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
			} )
			{
				try
				{
					using var key = hive.OpenSubKey( sub );
					if ( key?.GetValue( name ) is string s && s.Length > 0 ) steam.Add( s );
				}
				catch ( Exception ) { }
			}
		}
		var all = new List<string>( steam );
		foreach ( var s in steam )
		{
			try { all.AddRange( ParseLibraryFolders( System.IO.File.ReadAllText( System.IO.Path.Combine( s, "steamapps", "libraryfolders.vdf" ) ) ) ); }
			catch ( Exception ) { }
		}
		return all.Distinct( StringComparer.OrdinalIgnoreCase );
	}

	static string FromMountsJson()
	{
		try
		{
			using var json = System.Text.Json.JsonDocument.Parse( System.IO.File.ReadAllText( "config/mounts.json" ) );
			return json.RootElement.TryGetProperty( "votv", out var entry ) && entry.TryGetProperty( "Path", out var p ) ? Normalize( p.GetString() ) : null;
		}
		catch ( Exception ) { return null; }
	}

	static string FromProcess()
	{
		foreach ( var p in System.Diagnostics.Process.GetProcessesByName( "VotV-Win64-Shipping" ) )
		{
			try { if ( Normalize( p.MainModule?.FileName ) is { } hit ) return hit; }
			catch ( Exception ) { }
			finally { p.Dispose(); }
		}
		return null;
	}

	static readonly object findLock = new();
	static bool searched;
	static (string Root, string Source)? found;
	static string foundTried;

	/// <summary>
	/// The detection chain's result, found or not, cached for the process lifetime (TryOpenPak runs on every remount and
	/// a miss blocks up to ~4 s). Returns the WindowsNoEditor folder and the source that found it, or null.
	/// shortcut: a miss is cached too, so a new votv.path.txt needs an s&amp;box restart; upgrade by re-searching on a user-triggered remount.
	/// </summary>
	internal static (string Root, string Source)? Find( out string tried )
	{
		lock ( findLock )
		{
			if ( !searched ) { found = Search( out foundTried ); searched = true; }
			tried = foundTried;
			return found;
		}
	}

	static (string Root, string Source)? Search( out string tried )
	{
		var steps = new List<(string Name, Func<string> Run, bool Cache)>
		{
			("env VOTV_PATH", () => Normalize( Environment.GetEnvironmentVariable( "VOTV_PATH" ) ), false),
			("votv.path.txt", () => System.IO.File.Exists( PathFile() ) ? Normalize( System.IO.File.ReadLines( PathFile() ).FirstOrDefault() ) : null, false),
			("config/mounts.json", FromMountsJson, false),
			("running VotV process", FromProcess, true),
			("Steam libraries", () => Scan( SteamLibraries().Select( l => System.IO.Path.Combine( l, "steamapps", "common" ) )
				.Where( System.IO.Directory.Exists ).SelectMany( c => System.IO.Directory.EnumerateDirectories( c, "*Void*" ) ), 3, TimeSpan.FromSeconds( 1 ) ), false),
			("itch apps", () => Scan( new[] { System.IO.Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.ApplicationData ), "itch", "apps" ) }, 3, TimeSpan.FromSeconds( 1 ) ), false),
			("drive scan", () => Scan( System.IO.DriveInfo.GetDrives().Where( d => d.DriveType == System.IO.DriveType.Fixed && d.IsReady ).Select( d => d.RootDirectory.FullName ), 3, TimeSpan.FromSeconds( 2 ) ), true),
		};

		foreach ( var (name, run, cache) in steps )
		{
			string root = null;
			try { root = run(); } catch ( Exception ) { }
			if ( root is null ) continue;
			if ( cache ) try { System.IO.File.WriteAllText( PathFile(), root ); } catch ( Exception ) { }
			tried = null;
			return (root, name);
		}
		tried = string.Join( ", ", steps.Select( s => s.Name ) );
		return null;
	}

	/// <summary>Assert-based check of Normalize and the vdf parser; throws on failure. Call from a scratch console project.</summary>
	internal static void SelfCheck()
	{
		var tmp = System.IO.Path.Combine( System.IO.Path.GetTempPath(), "votv-selfcheck-" + Guid.NewGuid().ToString( "N" ) );
		try
		{
			var root = System.IO.Path.Combine( tmp, "Games", "WindowsNoEditor" );
			var paks = System.IO.Path.Combine( root, "VotV", "Content", "Paks" );
			var bin = System.IO.Path.Combine( root, "VotV", "Binaries", "Win64" );
			System.IO.Directory.CreateDirectory( paks );
			System.IO.Directory.CreateDirectory( bin );
			System.IO.File.WriteAllBytes( System.IO.Path.Combine( paks, "VotV-WindowsNoEditor.pak" ), new byte[1] );
			System.IO.File.WriteAllBytes( System.IO.Path.Combine( bin, "VotV-Win64-Shipping.exe" ), new byte[1] );

			void Eq( string expected, string actual ) { if ( expected != actual ) throw new Exception( $"VotvInstall self-check: expected '{expected}', got '{actual}'" ); }
			Eq( root, Normalize( root ) );
			Eq( root, Normalize( root + System.IO.Path.DirectorySeparatorChar ) );
			Eq( root, Normalize( "  \"" + root + "\"  " ) );
			Eq( root, Normalize( System.IO.Path.GetDirectoryName( root ) ) );
			Eq( root, Normalize( paks ) );
			Eq( root, Normalize( System.IO.Path.Combine( paks, "VotV-WindowsNoEditor.pak" ) ) );
			Eq( root, Normalize( System.IO.Path.Combine( bin, "VotV-Win64-Shipping.exe" ) ) );
			Eq( null, Normalize( tmp ) );
			Eq( null, Normalize( "" ) );
			Eq( null, Normalize( null ) );
			Eq( null, Normalize( "no:\\such|path" ) );

			var libs = ParseLibraryFolders( "\"libraryfolders\"\n{\n\t\"0\"\n\t{\n\t\t\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n\t}\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"D:\\\\_Games\\\\Steam\"\n\t}\n}" );
			Eq( "C:\\Program Files (x86)\\Steam|D:\\_Games\\Steam", string.Join( "|", libs ) );
			Eq( "0", ParseLibraryFolders( null ).Count.ToString() );
		}
		finally { try { System.IO.Directory.Delete( tmp, true ); } catch ( Exception ) { } }
	}
}
#endif
