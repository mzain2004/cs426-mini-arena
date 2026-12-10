#!/usr/bin/env bash
# Silent failure: node A is frozen with SIGSTOP (the process lives, the socket stays open, no heartbeats are sent).
# Node B must declare it failed after 3 missed heartbeats. After SIGCONT the nodes find each other again and the
# state is transferred, which shows the partition-heal behaviour described in docs/protocol/two-node-limitations.md.
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${1:-$ROOT/evidence/part-3/heartbeat-hang}"
SERVER="$ROOT/src/MiniArena.Server/bin/Release/net8.0/MiniArena.Server.dll"
HARNESS="$ROOT/tests/MiniArena.TestHarness/bin/Release/net8.0/MiniArena.TestHarness.dll"
mkdir -p "$OUT"
dotnet build "$ROOT/MiniArena.sln" -c Release --nologo -v quiet || exit 1

dotnet "$SERVER" --config "$ROOT/config/node-a.json" > "$OUT/server-a.log" 2>&1 &
PID_A=$!
dotnet "$SERVER" --config "$ROOT/config/node-b.json" > "$OUT/server-b.log" 2>&1 &
PID_B=$!
trap 'kill -CONT $PID_A 2>/dev/null; kill -TERM $PID_A $PID_B 2>/dev/null; wait 2>/dev/null' EXIT
sleep 4

echo "$(date +%T.%N | cut -c1-12) freezing node A (SIGSTOP)" | tee "$OUT/timeline.txt"
kill -STOP "$PID_A"
sleep 7
echo "$(date +%T.%N | cut -c1-12) resuming node A (SIGCONT)" | tee -a "$OUT/timeline.txt"
kill -CONT "$PID_A"
sleep 6
dotnet "$HARNESS" --compare-state 6000,6001 | tee "$OUT/state-compare-after-resume.txt"
