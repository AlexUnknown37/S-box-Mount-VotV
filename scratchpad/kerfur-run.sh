#!/bin/bash
# kerfur-run.sh   The whole Kerfur cable check on a kept duo session (KEEP=1 duo.sh scan-ready), host window focused.
# Real input: P (VotV mode), right-click (take the plug), E (plug in, only if carrying it up to the outlet didn't already).
cd "$(dirname "$0")/.."
H=$(cut -d' ' -f1 scratchpad/duo.pids)
step() { # <peer> <step> [timeout]: prints a one-line summary, keeps the raw JSON in $last
  last=$(scratchpad/kerfur.sh "$1" "$2" "${3:-90}" 2>&1)
  printf '%s' "$last" | python -c "
import sys,json
t=sys.stdin.read()
try:
    d=json.loads(t); s=d.pop('State',d)
    print('[$1] $2:', {k:v for k,v in d.items() if k not in ('Shots','Kerfur','Cord','Omega','Peer','OmegaHasCord')}, '| kerfur', s.get('Kerfur'), '| cord', s.get('Cord'), '| omega has cord', s.get('OmegaHasCord'))
except Exception:
    print('[$1] $2 FAILED', t[-600:]); sys.exit(1)"
}
set -e
step host setup 120
step host rest
step host aim
grep -q '"VotvMode": true' <<<"$last" || { scratchpad/sdrive.sh $H focus "key 0x50" | tail -1; sleep 1; step host aim; }
echo "real input: right-click at the centre of the host window"
scratchpad/sdrive.sh $H focus "click 800 450 right" | tail -1; sleep 0.5
step host held
# The player walks up to the outlet and keeps the crosshair on it; E is pressed meanwhile unless the plug has already
# snapped in on the way (E on a seated plug would pull it out again).
printf tosocket > scratchpad/kerfur.step
bash scratchpad/duo.sh probe host kerfur-stage 60 > scratchpad/kerfur.tosocket.json 2>&1 &
sleep 1.8
if bash scratchpad/duo.sh probe host coord-state 20 >/dev/null 2>&1 && ! grep -q . scratchpad/kerfur.tosocket.json; then
  echo "real input: E while looking at the outlet"
  scratchpad/sdrive.sh $H focus "key 0x45" | tail -1
fi
wait
python -c "
import json; d=json.load(open('scratchpad/kerfur.tosocket.json')); print('[host] tosocket:', {k:v for k,v in d.items() if k!='State'}, '| cord', d['State']['Cord'])"
step host plug
step host read; step client read
step host tether 60
step host read; step client read
step host soft 60
step host pullout 60
step host read; step client read
# The client takes the plug, the host plugs it in; then the client unplugs it.
step client clientcarry 60
step host read
step client clientshot 60
step client clientunplug 60
step host read
step host face 60
step host omega 60
step client read
echo "KERFUR RUN PASS"
