#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/.."
probe() { bash scratchpad/duo.sh probe "$@"; }
if [[ -z "${SCAN_PREPARED:-}" ]]; then
  probe host scan-prepare
  probe host scan-quick
fi
probe client scan-position
probe client scan-ping 115
probe client scan-tune 100
compare() {
  local phase=$1
  probe host scan-readback > "build/verification/scan-$phase-host.json"
  probe client scan-readback > "build/verification/scan-$phase-client.json"
  diff -u "build/verification/scan-$phase-host.json" "build/verification/scan-$phase-client.json"
}
compare tuned
probe client scan-save
compare saved
probe client scan-bring
compare bring
probe host lobbies
echo 'SCAN LOOPBACK PASS'
