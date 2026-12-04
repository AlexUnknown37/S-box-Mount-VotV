# Links a Voices of the Void install into the votv mount, and optionally installs the mount into s&box.
#   .\tools\link-votv.ps1 -Game "D:\_Games\Voices_of_the_Void\WindowsNoEditor"          # editor use
#   .\tools\link-votv.ps1 -Game "..." -Sbox "D:\...\steamapps\common\sbox"                # also load it in the s&box client
param(
	[Parameter(Mandatory)] [string] $Game,
	[string] $Sbox
)
$ErrorActionPreference = 'Stop'

$paks = Join-Path $Game 'VotV\Content\Paks'
if (-not (Test-Path (Join-Path $paks 'VotV-WindowsNoEditor.pak'))) { throw "No VotV-WindowsNoEditor.pak under $paks" }

$mount = Resolve-Path (Join-Path $PSScriptRoot '..\votv')
$assets = Join-Path $mount 'Assets'
New-Item -ItemType Directory -Force $assets | Out-Null

# A junction, not a copy: the pak is 8 GB and must stay the user's own install
$link = Join-Path $assets 'votv_gamedata'
if (Test-Path $link) { cmd /c rmdir "$link" | Out-Null }
cmd /c mklink /J "$link" "$paks" | Out-Null
Write-Host "Linked $link -> $paks"

if ($Sbox) {
	# The client loads the trusted DLL built into build\votv (tools\build-mount), so mounts\votv points there, not at the
	# votv project folder. build\votv\Assets is a junction to votv\Assets, made before the first build.
	$build = Join-Path $mount '..\build\votv'
	New-Item -ItemType Directory -Force $build | Out-Null
	$build = Resolve-Path $build
	$buildAssets = Join-Path $build 'Assets'
	if (-not (Test-Path $buildAssets)) { cmd /c mklink /J "$buildAssets" "$assets" | Out-Null }
	elseif (-not ((Get-Item $buildAssets).Attributes -band [IO.FileAttributes]::ReparsePoint)) { Write-Warning "$buildAssets is a plain folder; delete it and re-run to link it to $assets" }
	if (-not (Test-Path (Join-Path $build 'package.local.votv.dll'))) { Write-Warning "No DLL in $build yet: run dotnet build -c Release tools/build-mount" }

	$target = Join-Path $Sbox 'mounts\votv'
	if (Test-Path $target) { cmd /c rmdir "$target" | Out-Null }
	cmd /c mklink /J "$target" "$build" | Out-Null
	Write-Host "Installed mount: $target -> $build"
}
