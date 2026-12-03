#!/bin/bash
# sdrive.sh <pid> <command>...   Real mouse/keyboard input to ONE s&box window, chosen by process id (um's WinDrive picks by name only).
cd "$(dirname "$0")"
pid=$1; shift
printf '%s\n' "$@" | WINDRIVE_PID=$pid powershell.exe -NoProfile -ExecutionPolicy Bypass -File WinDrivePid.ps1 -Proc sbox 2>&1 | tr -d '\r'
