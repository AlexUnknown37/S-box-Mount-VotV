# Builds the trusted client DLL and zips the mount for players: build/release/votv-mount.zip
#   .\tools\package-release.ps1 [-SboxDir "D:\...\steamapps\common\sbox"]
# Contains only our code, shaders and map thumbnails. No VotV content: the DLL reads the player's own pak, and
# fonts are extracted from it at runtime. Never writes into build/votv/Assets (a dev link to votv/Assets).
param([string] $SboxDir)
$ErrorActionPreference = 'Stop'

$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$buildArgs = @('build', '-c', 'Release', '-nodeReuse:false', '-p:UseSharedCompilation=false')
if ($SboxDir) { $buildArgs += "-p:SboxDir=$SboxDir" }
Push-Location (Join-Path $root 'tools\build-mount')
try { & dotnet @buildArgs; if ($LASTEXITCODE) { throw 'dotnet build failed' } } finally { Pop-Location }

$release = Join-Path $root 'build\release'
$stage = Join-Path $release 'votv'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
$assets = Join-Path $stage 'Assets'
New-Item -ItemType Directory -Force (Join-Path $assets 'votv\thumbs') | Out-Null

Copy-Item (Join-Path $root 'build\votv\package.local.votv.dll') $stage
Copy-Item (Join-Path $root 'votv\Assets\shaders') $assets -Recurse   # includes the compiled .shader_c
Copy-Item (Join-Path $root 'votv\Assets\votv\thumbs\*.jpg') (Join-Path $assets 'votv\thumbs')

$zip = Join-Path $release 'votv-mount.zip'
if (Test-Path $zip) { Remove-Item $zip }
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
# Entries under votv/ so it can also be unzipped straight into <sbox>/mounts/. Written one by one because
# CreateFromDirectory under Windows PowerShell 5.1 stores backslash separators, which the zip spec doesn't allow.
$archive = [IO.Compression.ZipFile]::Open($zip, 'Create')
try {
	Get-ChildItem $stage -Recurse -File | ForEach-Object {
		$name = 'votv/' + $_.FullName.Substring($stage.Length + 1).Replace('\', '/')
		[void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $_.FullName, $name, 'Optimal')
	}
} finally { $archive.Dispose() }
Copy-Item (Join-Path $PSScriptRoot 'install.ps1') $release -Force   # ship the installer next to the zip
Write-Host "Packaged $zip (+ install.ps1)"
