#!/bin/bash
# kerfur.sh <host|client> <step> [timeout]   One step of scratchpad/kerfur-stage.cs on a peer kept by "KEEP=1 duo.sh scan-ready".
cd "$(dirname "$0")/.."
printf '%s' "$2" > scratchpad/kerfur.step
bash scratchpad/duo.sh probe "$1" kerfur-stage "${3:-90}"
