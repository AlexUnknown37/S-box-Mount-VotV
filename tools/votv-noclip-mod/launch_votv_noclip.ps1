[CmdletBinding()]
param(
    [string]$GameExe = 'D:\_Games\Voices_of_the_Void\WindowsNoEditor\VotV\Binaries\Win64\VotV-Win64-Shipping.exe',
    [string]$UserDir = (Join-Path $env:LOCALAPPDATA 'VotvNoclipRefCam'),
    [switch]$Wait
)

$ErrorActionPreference = 'Stop'
$exe = (Get-Item -LiteralPath $GameExe).FullName
$bin = Split-Path -Parent $exe
foreach ($name in 'dwmapi.dll', 'ue4ss.dll') {
    if (-not (Test-Path -LiteralPath (Join-Path $bin $name) -PathType Leaf)) {
        throw "Missing $name next to $exe."
    }
}
if (Get-Process VotV-Win64-Shipping -ErrorAction SilentlyContinue) {
    throw 'Close the running VotV instance before launching the mod.'
}

$user = [IO.Path]::GetFullPath($UserDir).TrimEnd('\','/')
$defaultUser = Join-Path $env:LOCALAPPDATA 'VotV'
if ($user -ieq $defaultUser -or
    $user.StartsWith("$defaultUser\", [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Choose a separate Unreal user directory for this launcher.'
}

# Unique empty shim directories and a clean Unreal user directory for every tour.
$run = Join-Path ([IO.Path]::GetTempPath()) ('VotvRefCam-' + [guid]::NewGuid())
$empty = Join-Path $run 'empty'
$tour = ''
$tourUser = $null
$null = New-Item -ItemType Directory -Path $empty -Force
if (Test-Path -LiteralPath (Join-Path $PSScriptRoot 'VotvNoclipRefCam\autotour.txt') -PathType Leaf) {
    $user = Join-Path $run 'user'
    $tourUser = $user
    $tour = ' -windowed -ResX=1600 -ResY=900 -NoSplash -unattended'
}
$null = New-Item -ItemType Directory -Path $user -Force
Write-Host "Unreal user directory $user"
Write-Host "UE4SS log $(Join-Path $bin 'UE4SS.log')"

$previousModDir = $env:VOTV_REFCAM_MOD_DIR
$previousTourUser = $env:VOTV_REFCAM_TOUR_USER_DIR
try {
    $env:VOTV_REFCAM_MOD_DIR = Join-Path $PSScriptRoot 'VotvNoclipRefCam'
    $env:VOTV_REFCAM_TOUR_USER_DIR = $tourUser
    $arguments = '--mod-dir "{0}" --pak-dir "{1}" --cfg-dir "{1}" -UserDir="{2}"{3}' -f $PSScriptRoot, $empty, $user, $tour
    $game = Start-Process -FilePath $exe -WorkingDirectory $bin -ArgumentList $arguments -PassThru
    if ($Wait) {
        $game.WaitForExit()
        if ($game.ExitCode -ne 0) { throw "VotV exited with code $($game.ExitCode)." }
    } else {
        $game
    }
} finally {
    $env:VOTV_REFCAM_MOD_DIR = $previousModDir
    $env:VOTV_REFCAM_TOUR_USER_DIR = $previousTourUser
}
