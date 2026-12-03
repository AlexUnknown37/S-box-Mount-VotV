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
	$target = Join-Path $Sbox 'mounts\votv'
	if (Test-Path $target) { cmd /c rmdir "$target" | Out-Null }
	cmd /c mklink /J "$target" "$mount" | Out-Null
	Write-Host "Installed mount: $target -> $mount"
}
