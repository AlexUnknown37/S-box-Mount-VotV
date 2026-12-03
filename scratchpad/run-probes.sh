#!/bin/bash
cli="/d/_Games/Steam/steamapps/common/sbox/bin/managed/sbox-cli.exe"
S="/c/Users/alexi/.t3/projects/sbox-mounting/scratchpad"
SWIN="C:/Users/alexi/.t3/projects/sbox-mounting/scratchpad"
ROOT="C:/Users/alexi/.t3/projects/sbox-mounting"
VROOT="/c/Users/alexi/.t3/projects/sbox-mounting/build/verification"
pid=""

cleanup() {
  if [ -n "$pid" ]; then
    echo "=== CLOSING GAME $pid ==="
    "$cli" --connect "$pid" --request-timeout 30 --call run_csharp "{\"path\":\"$SWIN/closegame.cs\"}" || true
    "$cli" --connect "$pid" --request-timeout 15 --call run_csharp "{\"path\":\"$SWIN/lobbies.cs\"}" || true
    "$cli" --connect "$pid" --request-timeout 15 --call instance_console_command '{"command":"quit"}' || true
    for i in $(seq 1 30); do
      powershell -NoProfile -Command "if (Get-Process -Id $pid -ErrorAction SilentlyContinue) { exit 0 } else { exit 1 }" || break
      sleep 0.5
    done
    echo "=== GAME $pid CLOSED ==="
  fi
}
trap cleanup EXIT

bash /c/Users/alexi/.t3/projects/sbox-mounting/build/verification/cycle.sh > "$S/suite-cycle.log" 2>&1 < /dev/null
rc=$?
cat "$S/suite-cycle.log"
[ $rc -eq 0 ] || exit $rc

pid=$(tr -d '\r\n' < "$S/gamepid")
echo "=== RUNNING SUITE ON PID $pid ==="

echo "=== 1. AUDIO PROBE ==="
"$cli" --connect "$pid" --request-timeout 120 --call run_csharp "{\"path\":\"$ROOT/build/verification/audio/audio-probe.cs\"}" || echo "AUDIO FAILED: $?"

echo "=== 3. VENDING PROBE ==="
"$cli" --connect "$pid" --request-timeout 120 --call run_csharp "{\"path\":\"$ROOT/build/verification/vending/vending-probe.cs\"}" || echo "VENDING FAILED: $?"

echo "=== 5. MELEE PROBE ==="
"$cli" --connect "$pid" --request-timeout 180 --call run_csharp "{\"path\":\"$ROOT/build/verification/melee/melee-probe.cs\"}" || echo "MELEE FAILED: $?"

echo "=== 6. MANNEQUIN PROBE ==="
{
  echo "--- setup ---"
  printf "setup\n" > "$VROOT/mannequin/step.txt"
  "$cli" --connect "$pid" --request-timeout 120 --call run_csharp "{\"path\":\"$ROOT/scratchpad/mannequin-check.cs\"}"
  echo "--- walk ---"
  printf "walk\n" > "$VROOT/mannequin/step.txt"
  "$cli" --connect "$pid" --request-timeout 120 --call run_csharp "{\"path\":\"$ROOT/scratchpad/mannequin-check.cs\"}"
  echo "--- hold ---"
  printf "hold\n" > "$VROOT/mannequin/step.txt"
  "$cli" --connect "$pid" --request-timeout 120 --call run_csharp "{\"path\":\"$ROOT/scratchpad/mannequin-check.cs\"}"
} > "$VROOT/mannequin/probe.log" 2>&1 || echo "MANNEQUIN FAILED: $?"
cat "$VROOT/mannequin/probe.log"

echo "=== SUITE COMPLETE ==="
