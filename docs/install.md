# Install and VotV detection

VotV isn't a Steam app, so the engine can't hand the mount its install. The client DLL (trusted build, no code
whitelist; s&box loads any `mounts/<dir>/*.dll` with an `Ident` attribute) finds it itself.

## Detection chain (`votv/Code/VotvInstall.cs`, used by `VotvMount.OpenTrustedPak`)
First hit wins. A candidate counts when `<dir>/VotV/Content/Paks/VotV-WindowsNoEditor.pak` exists; the parent of
`WindowsNoEditor`, the `Paks` folder, the pak and `VotV-Win64-Shipping.exe` are normalised to the root.
1. env `VOTV_PATH`
2. `votv.path.txt` next to the DLL (`mounts/votv/`), first line
3. `config/mounts.json` `votv.Path` (read only; never written)
4. a running `VotV-Win64-Shipping` process (result cached to `votv.path.txt`)
5. Steam: registry path + `libraryfolders.vdf`, `steamapps/common/*Void*`
6. itch: `%APPDATA%/itch/apps/*`
7. bounded scan of fixed-drive roots (depth 3, 2 s cap, skips Windows/Program Files/ProgramData; result cached)

Success logs one `Log.Info` naming source and path. Failure logs one `Log.Warning` listing the sources tried and the fix
(put the `WindowsNoEditor` path in `mounts/votv/votv.path.txt`). The editor build keeps the linked-pak fallback and
now also warns when no pak is found. `VotvInstall.SelfCheck()` is an assert-based check of the path normaliser and the
vdf parser; compile `VotvInstall.cs` (it has no s&box dependency) with `VOTV_TRUSTED` in a scratch console and call it.

## Packaging
- `tools/package-release.ps1`: trusted build, then `build/release/votv/` (DLL, `Assets/shaders/**` incl. `.shader_c`,
  `Assets/votv/thumbs/*.jpg`) zipped to `build/release/votv-mount.zip`, plus `install.ps1` beside it. Fonts are
  extracted from the player's pak at runtime, so they are not shipped. `build/votv` is not modified.
- `tools/install.ps1`: finds s&box (Steam registry + `libraryfolders.vdf`, or `-SboxDir`), copies over
  `<sbox>/mounts/votv` (keeps `votv.path.txt` and extracted fonts), refuses a junction unless `-Force`, never touches
  `config/mounts.json`, `-VotvPath` writes `votv.path.txt`. Tested only against a fake sbox folder.

## Remaining
- Detection sources 4 to 7 are inferred, not verified on other machines (only the drive scan was run, here).
- shortcut: the scan skips junctions and hidden folders, upgrade by adding paths to `votv.path.txt`.
- shortcut: the DLL is rebuilt per s&box engine version; the release zip has no version check, upgrade by stamping the build.
- No Steam app id route (VotV is not on Steam). The Sandbox.Generator analyzer change (to drop the hand-written
  trusted-build tick/RPC wrappers) is not done.
