<img src="assets/icon.svg" width="64" height="64" alt="">

# S&box Mount VotV

An s&box mount for **Voices of the Void** (UE 4.27, itch.io). It reads the game's own pak at runtime and
turns its static meshes, textures and materials into s&box resources (`mount://votv/...`). Nothing from the
game is copied or shipped.

## Install (players)

You need s&box (Steam) and your own copy of Voices of the Void 0.9.0n. Download `votv-mount.zip` and
`install.ps1` from the release, put them in one folder, and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\install.ps1   # finds s&box through Steam; add -SboxDir "<...>\sbox" if it can't
```

Or unzip `votv-mount.zip` into `<s&box>\mounts\` by hand (it contains a `votv` folder). Then launch s&box.
The mount looks for VotV by itself (`VOTV_PATH`, a running game, Steam, itch, a quick drive scan) and logs the
folder it picked. If it logs a warning instead, put the path of your `WindowsNoEditor` folder in
`<s&box>\mounts\votv\votv.path.txt` (or run `.\install.ps1 -VotvPath "D:\Games\WindowsNoEditor"`).
`config\mounts.json` isn't needed. See [docs/install.md](docs/install.md).

## Developer setup

Needs the .NET 10 SDK.

```powershell
.\tools\link-votv.ps1 -Game "D:\_Games\Voices_of_the_Void\WindowsNoEditor"   # editor: open votv/votv.sbproj
.\tools\link-votv.ps1 -Game "..." -Sbox "<s&box folder>"                        # client: junctions build\votv\Assets, mounts\votv
dotnet build -c Release tools/build-mount                                       # client DLL -> build/votv
```

For the s&box client:

1. `link-votv.ps1 -Sbox` junctions `build\votv\Assets` to `votv\Assets` (shaders, thumbnails, fonts extracted at runtime)
   and `<s&box>\mounts\votv` to `build\votv`, where the trusted DLL is built. Run it before the first build: the build
   otherwise creates a plain `build\votv\Assets` folder (delete it, then re-run). Re-run it if `mounts\votv` still points
   at `votv`. `install.ps1` refuses to write through the junction unless `-Force`.
2. The VotV install is found as above, from the main `VotV-WindowsNoEditor.pak` only (mod paks such as `LogicMods` are ignored);
   `config/mounts.json` `"votv": { "Path": "..." }` still works as an override.

`tools\package-release.ps1` builds and zips a release to `build/release/` without touching `build/votv`.
The editor build can't read the disk, so it finds the pak through the `votv/Assets/votv_gamedata` junction.

## Layout

- `votv/` - the mount project (`Type: mount`). `Code/Unreal/` reads pak, packages, tagged properties,
  static meshes and textures and has no s&box dependency; `Code/Resources/` converts them.
- `tools/probe/` - console self-check that runs the readers over every asset in the pak:
  `dotnet run -c Release --project tools/probe -- meshes` (also `textures`, `dump <path>`).
- `tools/build-mount/` - builds `build/votv/package.local.votv.dll` for the s&box client.
- `tools/link-votv.ps1` - links your VotV install in. `tools/package-release.ps1`, `tools/install.ps1` - release zip and installer.

Created in [T3 Code](https://t3.codes).
