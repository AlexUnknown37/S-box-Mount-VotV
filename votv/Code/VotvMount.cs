using System;
using Votv.Unreal;

namespace Votv;

/// <summary>
/// Mounts Voices of the Void (UE4.27, itch.io) content: static meshes, textures and materials from its pak.
/// </summary>
public partial class VotvMount : BaseGameMount
{
	public override string Ident => "votv";
	public override string Title => "Voices of the Void";

	/// <summary>
	/// VotV isn't a Steam app, so the engine can't hand us its install. Instead tools/link-votv.ps1 junctions the
	/// game's Paks folder into this mount's Assets folder; mount assets are on the engine's search path, so
	/// sandboxed mount code can read the pak there.
	/// </summary>
	const string LinkedPak = "votv_gamedata/VotV-WindowsNoEditor.pak";

	internal UnrealPak Pak { get; private set; }

	/// <summary>Pak prefix for game content, mapped to the root of this mount.</summary>
	internal const string GameContent = "VotV/Content/";
	internal const string EngineContent = "Engine/Content/";

	protected override void Initialize( InitializeContext context )
	{
		if ( TryOpenPak() )
		{
			IsInstalled = true;
			ExtractFonts( Pak );
		}
		// Stateless, so props and the player layer get real VotV sounds on every map, with or without a base.
		VotvShared.PlaySound ??= ( sound, position, volume, pitch ) => VotvAudio.Play( sound, position, volume, pitch );
	}

	/// <summary>Opens the pak, replacing any previous one. Also used by Mount() after Shutdown() closed it.</summary>
	bool TryOpenPak()
	{
		Pak?.Dispose();
		Pak = null;
		try
		{
			var stream = OpenTrustedPak();
			if ( stream is null && FileSystem.Mounted.FileExists( LinkedPak ) ) stream = FileSystem.Mounted.OpenRead( LinkedPak );
			if ( stream is null )
			{
				Log.Warning( missingHelp );
				return false;
			}

			Pak = new UnrealPak( stream );
			return true;
		}
		catch ( Exception e )
		{
			Log.Warning( e, "Couldn't open the Voices of the Void pak" );
			return false;
		}
	}

	static bool installLogged;

	/// <summary>What to tell the user when no pak was found; set by OpenTrustedPak, logged once by TryOpenPak.</summary>
	static string missingHelp = "Run tools/link-votv.ps1 -Game <WindowsNoEditor folder> to link the pak.";

	/// <summary>
	/// The client DLL build (tools/build-mount) loads without the code whitelist, like Facepunch's own mounts, so it
	/// finds the install itself (VotvInstall.Find: env VOTV_PATH, mounts/votv/votv.path.txt, config/mounts.json,
	/// running game, Steam, itch, drive scan) and opens the pak directly. The editor's whitelisted build can't, and
	/// uses the linked pak instead.
	/// </summary>
	Stream OpenTrustedPak()
	{
#if VOTV_TRUSTED
		if ( VotvInstall.Find( out var tried ) is not var (root, source) )
		{
			missingHelp = $"Couldn't find the VotV install (sources tried: {tried}). Put the path of the folder that contains VotV\\Content\\Paks "
				+ $"(the WindowsNoEditor folder) in {VotvInstall.PathFile()}, or set the VOTV_PATH environment variable.";
			return null;
		}
		if ( !installLogged ) { installLogged = true; Log.Info( $"Voices of the Void install: {root} (from {source})" ); }
		// Only this exact file is ever opened: LogicMods/*.pak and other mod paks (Gale / UE4SS) are never enumerated.
		return new FileStream( System.IO.Path.Combine( root, "VotV", "Content", "Paks", "VotV-WindowsNoEditor.pak" ), FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess );
#else
		return null;
#endif
	}

	// ui_saveSlots and ui_menu enumerate the player-facing destinations. Streamed levels
	// are still resolved directly from the pak by BuildAreas.
	static readonly Dictionary<string,string> PlayableMaps = new( StringComparer.OrdinalIgnoreCase )
	{
		["maps/untitled_1"] = "Voices of the Void - Main",
		["maps/tutorial3"] = "Tutorial", ["maps/untitled_0"] = "Blank",
		["maps/untitled_135"] = "Teaser", ["maps/untitled_164"] = "Teaser 2",
		["maps/untitled_205"] = "Color rooms",
		["maps/sandbox/playground"] = "Playground", ["maps/sandbox/flatgrass"] = "Flatgrass",
		["maps/sandbox/flatwater"] = "Flatwater", ["maps/sandbox/flatsky"] = "Flatsky",
		["maps/sandbox/flatshit"] = "Flatshit", ["maps/sandbox/pit"] = "Pit",
		["maps/sandbox/flatvoid"] = "Flatvoid", ["maps/sandbox/nevada"] = "Nevada",
		["maps/sandbox/towers"] = "Towers"
	};

	/// <summary>
	/// A map's thumbnail JPEG from Assets/votv/thumbs, or null. The engine adds a DLL mount's Assets folder to the
	/// menu's FileSystem.Mounted only, so the client build also looks on disk for callers in the game context.
	/// </summary>
	internal static byte[] ReadThumbnail( string name )
	{
		var file = $"votv/thumbs/{name}.jpg";
		if ( FileSystem.Mounted.FileExists( file ) ) return FileSystem.Mounted.ReadAllBytes( file ).ToArray();
#if VOTV_TRUSTED
		var onDisk = System.IO.Path.Combine( AssetsDir() ?? "mounts/votv/Assets", file );
		if ( System.IO.File.Exists( onDisk ) ) return System.IO.File.ReadAllBytes( onDisk );
#endif
		return null;
	}

	static readonly (string PakPath, string FileName)[] FontFiles =
	{
		(GameContent + "main/FSEX300.ufont", "FSEX300.ttf"),
		(GameContent + "main/taximeter.ufont", "taximeter.ttf"),
		(GameContent + "main/ShareTechMono-Regular.ufont", "ShareTechMono-Regular.ttf"),
		(GameContent + "main/Note_this.ufont", "Note_this.ttf"),
		(GameContent + "main/gmt.ufont", "gmt.ttf"),
		(GameContent + "main/Scanline.ufont", "Scanline.ttf"),
	};

	static readonly Dictionary<string, bool> fontPresent = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>True when a VotV .ufont has been extracted into Assets/fonts/ for s&amp;box's FontManager.</summary>
	internal static bool HasFont( string fileName )
	{
		lock ( fontPresent )
		{
			if ( fontPresent.TryGetValue( fileName, out var cached ) ) return cached;
			var found = FileSystem.Mounted.FileExists( "fonts/" + fileName );
#if VOTV_TRUSTED
			if ( !found && AssetsDir() is { } assets )
				found = System.IO.File.Exists( System.IO.Path.Combine( assets, "fonts", fileName ) );
#endif
			return fontPresent[fileName] = found;
		}
	}

#if VOTV_TRUSTED
	static string AssetsDir()
	{
		var asmDir = System.IO.Path.GetDirectoryName( typeof( VotvMount ).Assembly.Location );
		if ( !string.IsNullOrEmpty( asmDir ) )
		{
			var next = System.IO.Path.Combine( asmDir, "Assets" );
			if ( System.IO.Directory.Exists( next ) ) return next;
		}
		return System.IO.Directory.Exists( "mounts/votv/Assets" ) ? "mounts/votv/Assets" : null;
	}
#endif

	/// <summary>
	/// Copies VotV's raw-TTF .ufont files from the local pak into the mount's gitignored Assets/fonts/ folder so
	/// s&amp;box's FontManager loads them natively. Skips files already present with matching size.
	/// </summary>
	void ExtractFonts( UnrealPak pak )
	{
#if VOTV_TRUSTED
		if ( pak is null || AssetsDir() is not { } assets ) return;
		try
		{
			var dir = System.IO.Path.Combine( assets, "fonts" );
			System.IO.Directory.CreateDirectory( dir );
			var written = 0;
			foreach ( var (pakPath, fileName) in FontFiles )
			{
				if ( !pak.Files.TryGetValue( pakPath, out var entry ) ) continue;
				var dst = System.IO.Path.Combine( dir, fileName );
				if ( System.IO.File.Exists( dst ) && new System.IO.FileInfo( dst ).Length == entry.Size ) continue;
				var bytes = pak.Read( pakPath );
				if ( bytes is null || bytes.Length < 4 ) continue;
				System.IO.File.WriteAllBytes( dst, bytes );
				written++;
			}
			if ( written > 0 )
			{
				lock ( fontPresent ) fontPresent.Clear();
				Log.Info( $"Extracted {written} VotV font(s) to Assets/fonts/" );
			}
		}
		catch ( Exception e )
		{
			Log.Warning( e, "Couldn't extract VotV fonts to Assets/fonts/" );
		}
#endif
	}

	protected override Task Mount( MountContext context )
	{
		if ( Pak is null && !TryOpenPak() ) return Task.CompletedTask;
		ExtractFonts( Pak );

		var counts = new Dictionary<string, int>();
		var nonSurface = new Dictionary<string, bool>( StringComparer.OrdinalIgnoreCase );
		foreach ( var file in Pak.Files.Keys )
		{
			if ( file.EndsWith( ".umap", StringComparison.OrdinalIgnoreCase ) )
			{
				var mapPath = file[..^".umap".Length];
				if ( ToMountPath( mapPath ) is { } mapRelative && PlayableMaps.TryGetValue( mapRelative, out var title ) )
				{
					context.Add( ResourceType.Scene, mapRelative, new VotvMap( mapPath, title ) );
					counts["Map"] = counts.GetValueOrDefault( "Map" ) + 1;
				}
				continue;
			}

			if ( !file.EndsWith( ".uasset", StringComparison.OrdinalIgnoreCase ) ) continue;

			var pakPath = file[..^".uasset".Length];
			var relative = ToMountPath( pakPath );
			if ( relative is null ) continue;

			UnrealPackage header;
			string exportClass;
			try
			{
				header = new UnrealPackage( Pak, pakPath, headerOnly: true );
				exportClass = MainExportClass( header );
				// The 17 MSPresets virtual textures have no regular mips to load and only show as broken entries
				if ( exportClass == "Texture2D" && header.Names.Contains( "VirtualTextureStreaming" ) ) continue;
				if ( exportClass is "Material" or "MaterialInstanceConstant" && !MaterialInfo.IsPlaceholderName( pakPath ) && IsNonSurface( header, nonSurface ) ) continue;
			}
			catch ( Exception )
			{
				continue;
			}

			switch ( exportClass )
			{
				case "StaticMesh": context.Add( ResourceType.Model, relative, new VotvModel( pakPath ) ); break;
				case "Texture2D": context.Add( ResourceType.Texture, relative, new VotvTexture( pakPath ) ); break;
				case "Material":
				case "MaterialInstanceConstant": context.Add( ResourceType.Material, relative, new VotvMaterial( pakPath ) ); break;
				case "SoundWave" when pakPath.StartsWith( GameContent, StringComparison.OrdinalIgnoreCase ):
					context.Add( ResourceType.Sound, relative, new VotvSoundWave( "/Game/" + relative ) ); break;
				default: continue;
			}
			counts[exportClass] = counts.GetValueOrDefault( exportClass ) + 1;
		}

		Log.Info( $"Mounted {string.Join( ", ", counts.Select( x => $"{x.Value} {x.Key}" ) )}" );
		IsMounted = true;
		return Task.CompletedTask;
	}

	protected override void Shutdown()
	{
		lock ( _maps ) _maps.Clear();
		lock ( _sounds ) _sounds.Clear();
		lock ( VotvMaterial.NormalCache ) VotvMaterial.NormalCache.Clear();
		Pak?.Dispose();
		Pak = null;
	}

	/// <summary>The class of the package's asset: the export named like the package, else the first export.</summary>
	static string MainExportClass( UnrealPackage pkg )
	{
		var name = pkg.Path[(pkg.Path.LastIndexOf( '/' ) + 1)..];
		foreach ( var e in pkg.Exports )
			if ( e.OuterIndex == 0 && string.Equals( e.ObjectName, name, StringComparison.OrdinalIgnoreCase ) ) return e.ClassName;
		return pkg.Exports.Count > 0 ? pkg.Exports[0].ClassName : null;
	}

	static readonly string[] NonSurfaceDomains = { "MD_UI", "MD_PostProcess", "MD_DeferredDecal", "MD_LightFunction", "MD_Volume" };

	/// <summary>
	/// UI, post-process, decal, light-function and volume materials can't shade a mesh. A base material's domain enum
	/// is in its name map; instances inherit it from their parent import. Cheap: headers only, memoized per path.
	/// </summary>
	bool IsNonSurface( UnrealPackage pkg, Dictionary<string, bool> memo, int depth = 0 )
	{
		if ( memo.TryGetValue( pkg.Path, out var known ) ) return known;
		memo[pkg.Path] = false; // cycle guard
		bool result;
		if ( MainExportClass( pkg ) == "Material" )
			result = pkg.Names.Any( n => NonSurfaceDomains.Any( d => n.EndsWith( d, StringComparison.Ordinal ) ) );
		else
		{
			var parentIndex = pkg.Imports.FindIndex( i => i.ClassName is "Material" or "MaterialInstanceConstant" );
			var parent = parentIndex < 0 ? null : ToPakPath( pkg.ImportPackagePath( -parentIndex - 1 ) );
			result = depth < 8 && parent is not null && Pak.Exists( parent + ".uasset" )
				&& IsNonSurface( new UnrealPackage( Pak, parent, headerOnly: true ), memo, depth + 1 );
		}
		return memo[pkg.Path] = result;
	}

	/// <summary>"VotV/Content/meshes/crate" → "meshes/crate"; "Engine/Content/x" → "engine/x".</summary>
	internal static string ToMountPath( string pakPath )
	{
		if ( pakPath.StartsWith( GameContent, StringComparison.OrdinalIgnoreCase ) ) return pakPath[GameContent.Length..];
		if ( pakPath.StartsWith( EngineContent, StringComparison.OrdinalIgnoreCase ) ) return "engine/" + pakPath[EngineContent.Length..];
		return null;
	}

	/// <summary>"/Game/meshes/crate" → "VotV/Content/meshes/crate"; "/Engine/x" → "Engine/Content/x".</summary>
	internal static string ToPakPath( string objectPath )
	{
		if ( objectPath is null ) return null;
		if ( objectPath.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) ) return GameContent + objectPath[6..];
		if ( objectPath.StartsWith( "/Engine/", StringComparison.OrdinalIgnoreCase ) ) return EngineContent + objectPath[8..];
		return null;
	}

	/// <summary>Mount URL of an Unreal object path, e.g. "/Game/meshes/inst_crate" → "mount://votv/meshes/inst_crate.vmat".</summary>
	internal string MountUrl( string objectPath, string extension )
	{
		var relative = ToMountPath( ToPakPath( objectPath ) ?? "" );
		return relative is null ? null : $"mount://{Ident}/{relative}{extension}";
	}

	internal UnrealPackage Open( string pakPath ) => new( Pak, pakPath );

	// Parsed maps (the overworld is ~250 MB) stay cached until their scene unloads (Evict) or the mount shuts down.
	readonly Dictionary<string, LoadedMap> _maps = new( StringComparer.OrdinalIgnoreCase );

	internal LoadedMap LoadWorld( string pakPath )
	{
		lock ( _maps )
		{
			if ( _maps.TryGetValue( pakPath, out var map ) ) return map;
			var pkg = Open( pakPath );
			var reader = new WorldReader( Pak, pkg );
			map = new LoadedMap { Package = pkg, World = reader.Read(), Warnings = reader.Warnings };
			_maps[pakPath] = map;
			return map;
		}
	}

	internal void Evict( string pakPath )
	{
		lock ( _maps ) _maps.Remove( pakPath );
	}
}

/// <summary>A cooked SoundWave in the asset browser, decoded through the mount's shared sound cache.</summary>
class VotvSoundWave( string objectPath ) : ResourceLoader<VotvMount>
{
	protected override object Load() => Host.GameSound( objectPath );
}
