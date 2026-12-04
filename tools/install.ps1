# Installs the VotV mount into s&box: extracts votv-mount.zip to <sbox>\mounts\votv.
#   .\tools\install.ps1 [-Zip votv-mount.zip] [-SboxDir "D:\...\steamapps\common\sbox"] [-VotvPath "D:\...\WindowsNoEditor"] [-Force]
# Never touches config\mounts.json. The mount finds VotV by itself; -VotvPath only writes mounts\votv\votv.path.txt.
param(
	[string] $Zip,
	[string] $SboxDir,
	[string] $VotvPath,
	[switch] $Force
)
$ErrorActionPreference = 'Stop'

if (-not $Zip) {
	# Next to this script (unzipped release) or in the repo's build/release
	$Zip = @((Join-Path $PSScriptRoot 'votv-mount.zip'), (Join-Path $PSScriptRoot '..\build\release\votv-mount.zip')) | Where-Object { Test-Path $_ } | Select-Object -First 1
}
if (-not $Zip -or -not (Test-Path $Zip)) { throw 'votv-mount.zip not found. Pass -Zip <path>.' }

if (-not $SboxDir) {
	$steam = @('HKCU:\Software\Valve\Steam', 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam') | ForEach-Object {
		$k = Get-ItemProperty $_ -ErrorAction SilentlyContinue
		if ($k) { $k.SteamPath; $k.InstallPath }
	} | Where-Object { $_ } | Select-Object -Unique
	$libs = @($steam)
	foreach ($s in $steam) {
		$vdf = Join-Path $s 'steamapps\libraryfolders.vdf'
		if (Test-Path $vdf) { $libs += [regex]::Matches((Get-Content $vdf -Raw), '"path"\s+"((?:[^"\\]|\\.)*)"') | ForEach-Object { $_.Groups[1].Value.Replace('\\', '\') } }
	}
	$SboxDir = $libs | ForEach-Object { Join-Path $_ 'steamapps\common\sbox' } | Where-Object { Test-Path (Join-Path $_ 'bin\managed\Sandbox.Mounting.dll') } | Select-Object -First 1
}
if (-not $SboxDir -or -not (Test-Path (Join-Path $SboxDir 'mounts'))) { throw 'Could not find s&box. Pass -SboxDir <...\steamapps\common\sbox>.' }

$target = Join-Path $SboxDir 'mounts\votv'
if ((Test-Path $target) -and ((Get-Item $target -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) -and -not $Force) {
	throw "$target is a junction/symlink (dev setup). Installing would write through it into the repo. Use -Force to install anyway."
}

$tmp = Join-Path ([IO.Path]::GetTempPath()) ('votv-mount-' + [guid]::NewGuid().ToString('N'))
try {
	Expand-Archive $Zip $tmp
	New-Item -ItemType Directory -Force $target | Out-Null
	# Copied over, never wiped: keeps votv.path.txt and the fonts the mount extracted at runtime
	Copy-Item (Join-Path $tmp 'votv\*') $target -Recurse -Force
} finally { if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force } }

if ($VotvPath) { Set-Content (Join-Path $target 'votv.path.txt') $VotvPath -Encoding utf8 }
Write-Host "Installed $target. Launch s&box; the log names the VotV install it found."
