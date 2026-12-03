<img src="assets/icon.svg" width="64" height="64" alt="">

# SBox Mounting

An s&box mount for **Voices of the Void** (UE 4.27, itch.io). It reads the game's own pak at runtime and
turns its static meshes, textures and materials into s&box resources (`mount://votv/...`). Nothing from the
game is copied or shipped.

## Layout

- `votv/` - the mount project (`Type: mount`). `Code/Unreal/` reads pak, packages, tagged properties,
  static meshes and textures and has no s&box dependency; `Code/Resources/` converts them.
- `tools/probe/` - console self-check that runs the readers over every asset in the pak:
  `dotnet run -c Release --project tools/probe -- meshes` (also `textures`, `dump <path>`).
- `tools/build-mount/` - builds `build/votv/package.local.votv.dll` for the s&box client.
- `tools/link-votv.ps1` - links your VotV install in.

## Setup

```powershell
.\tools\link-votv.ps1 -Game "D:\_Games\Voices_of_the_Void\WindowsNoEditor"   # editor: open votv/votv.sbproj
dotnet build -c Release tools/build-mount                                       # client DLL
```

For the s&box client, `mounts/votv` in the s&box install must point at `build/votv` (a junction), and
`config/mounts.json` needs `"votv": { "Enabled": true, "Path": "<...>\\WindowsNoEditor" }`.
VotV isn't on Steam, so the client build reads that path itself; the editor build finds the pak through
the `votv/Assets/votv_gamedata` junction.

Created in [T3 Code](https://t3.codes).
