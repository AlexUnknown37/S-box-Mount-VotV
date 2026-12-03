#!/usr/bin/env bash
# Two-peer test on one machine (Windows, Git Bash): a Sandbox host plus a -joinlocal client, both owned by this script.
#   duo.sh           full run, then lobby-safe teardown of both peers (also on failure or Ctrl+C)
#   KEEP=1 duo.sh    leave the peers up afterwards for more probes; finish with "duo.sh down"
#   duo.sh down      lobby-safe teardown of the peers a KEEP run left (closegame.cs + quit, never a kill)
#   duo.sh probe <host|client> <script>   run scratchpad/<script>.cs on a kept peer
set -euo pipefail
export MSYS2_ARG_CONV_EXCL='*'
cd "$(dirname "$0")/.."
root=$(pwd -W)
engine=$(powershell.exe -NoProfile -Command '$p=$env:FACEPUNCH_ENGINE; if (!$p) { $p=[Environment]::GetEnvironmentVariable("FACEPUNCH_ENGINE","User") }; if (!$p) { $p="D:/_Games/Steam/steamapps/common/sbox" }; [Console]::Write($p.Replace("\","/"))')
cli="$engine/bin/managed/sbox-cli.exe"
pids=scratchpad/duo.pids
host=
client=
rpc() {
  "$cli" --connect "$1" --request-timeout "${3:-60}" --call run_csharp "{\"path\":\"$root/scratchpad/$2.cs\"}"
}
is_running() {
  powershell.exe -NoProfile -Command "if (Get-Process -Id $1 -ErrorAction SilentlyContinue) {exit 0}; exit 1"
}
stop_peer() {
  local pid=$1
  [[ -z "$pid" ]] && return 0
  for attempt in {1..12}; do
    is_running "$pid" || return 0
    if rpc "$pid" closegame 15; then
      if "$cli" --connect "$pid" --request-timeout 15 --call instance_console_command '{"command":"quit"}'; then
        for wait in {1..20}; do
          is_running "$pid" || return 0
          sleep 1
        done
      fi
    fi
    sleep 2
  done
  echo "PID $pid still running. The lobby-safe shutdown did not finish." >&2
  return 1
}
save_pids() { printf '%s %s\n' "$host" "$client" > "$pids"; }
cleanup() {
  local status=$?
  trap - EXIT INT TERM
  if [[ -n "${KEEP:-}" ]]; then
    save_pids
    echo "KEEP: host $host and client $client left running (exit $status). Run 'duo.sh down' when done." >&2
    exit "$status"
  fi
  stop_peer "$client" || status=1
  stop_peer "$host" || status=1
  rm -f "$pids"
  exit "$status"
}
if [[ "${1:-}" == down || "${1:-}" == probe ]]; then
  read -r host client < "$pids"
  if [[ "$1" == probe ]]; then
    [[ "$2" == host ]] && pid=$host || pid=$client
    rpc "$pid" "$3" "${4:-120}"
    exit
  fi
  stop_peer "$client"
  stop_peer "$host"
  rm -f "$pids"
  exit
fi
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM
if powershell.exe -NoProfile -Command 'if (Get-Process sbox -ErrorAction SilentlyContinue) { exit 0 }; exit 1'; then
  echo "An sbox game is already running. Leaving it alone." >&2
  trap - EXIT
  exit 1
fi
dotnet build -c Release tools/build-mount -nodeReuse:false -p:UseSharedCompilation=false
launch() {
  local args=$1
  powershell.exe -NoProfile -Command "\$p=Start-Process -FilePath '$engine/sbox.exe' -WorkingDirectory '$engine' -ArgumentList '$args' -WindowStyle Hidden -PassThru; [Console]::Write(\$p.Id)"
}
wait_pipe() {
  for attempt in {1..120}; do
    if "$cli" --list | grep -Eq '"pid": '"$1"'([,[:space:]]|$)'; then return 0; fi
    is_running "$1" || return 1
    sleep 2
  done
  return 1
}
join_client() {
  client=$(launch '-mcp -windowed -w 1600 -h 900 -joinlocal +instanceid 2')
  echo "Client PID $client"
  save_pids
  wait_pipe "$client"
  local state=
  for attempt in {1..130}; do
    state=$(rpc "$client" duo-state 15) || { sleep 2; continue; }
    if grep -q '"Ready": true' <<<"$state"; then
      printf '%s\n' "$state"
      return 0
    fi
    sleep 2
  done
  printf '%s\n' "$state" >&2
  return 1
}
# On a failed probe, dump both peers' inventory state before the teardown.
step() {
  local who=$1 pid
  [[ "$who" == host ]] && pid=$host || pid=$client
  echo "--- $who: $2"
  if ! rpc "$pid" "$2" "${3:-60}"; then
    echo "--- FAILED $who: $2; inventory state of host, then client:" >&2
    rpc "$host" duo-debug || true
    [[ -n "$client" ]] && rpc "$client" duo-debug || true
    return 1
  fi
}
capture() {
  step "$1" "$2"
  sleep 2
  powershell.exe -NoProfile -Command "\$shot=Get-ChildItem '$engine/screenshots' -Filter '*.png' | Sort-Object LastWriteTime -Descending | Select-Object -First 1; Copy-Item -LiteralPath \$shot.FullName -Destination '$root/build/verification/$3'"
}
host=$(launch '-mcp -windowed -w 1600 -h 900 +game facepunch.sandbox')
echo "Host PID $host"
save_pids
wait_pipe "$host"
step host loadmap 320
# The session must never sit in the public server browser while the test runs.
step host lobbies
step host listen
step host duo-prepare
join_client
if [[ "${1:-}" == scan-ready ]]; then exit; fi
# World, clock and day as each peer sees them; then client actions the host must run.
step client duo-actions
step client duo-atv
step client duo-prop
step host duo-results
step client duo-results
capture client duo-world-shot duo-client-world.png
capture host duo-laptop laptop-all-tabs.png
# Inventory: both peers grab the same prop at once, then the client's pickup / stash / drop round trip.
step host duo-inventory-prepare
rpc "$host" duo-race &
race_host=$!
rpc "$client" duo-race
wait "$race_host"
sleep 2
step host duo-race-result
step client duo-transaction
# Persistence: save v3, wreck the world, load; then v1 and v2 slots; then the client rejoins and gets its pockets back.
echo "--- host: duo-save, while the client carries its soda off between the save and the load (duo-wreck)"
rpc "$host" duo-save 150 &
save_host=$!
step client duo-wreck 120
wait "$save_host"
# Both peers must agree on the loaded world: ATV pose, fuel and battery, the switch, the restored and removed props.
rpc "$host" duo-saved-world > build/verification/duo-saved-host.json
rpc "$client" duo-saved-world > build/verification/duo-saved-client.json
cat build/verification/duo-saved-host.json
diff build/verification/duo-saved-host.json build/verification/duo-saved-client.json || { echo "The client's loaded world differs from the host's" >&2; exit 1; }
grep -q '"Fuel": 46' build/verification/duo-saved-host.json
grep -q '"PostSaveProps": 0' build/verification/duo-saved-host.json
step host duo-collect-map
# The leaving client network-owns a prop: it must fall to the host, not be destroyed with the connection.
step client duo-own
stop_peer "$client"
client=
step host duo-own-check
join_client
step client duo-reconnected
step host lobbies
echo "DUO PASS"
