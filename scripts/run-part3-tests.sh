#!/usr/bin/env bash
# Part 3 test run on one machine: two real server processes (node A on 5000/6000, node B on 5001/6001).
#   phase consistency: T6 and the T7 tie-break table
#   phase claimrace:   T7 with a 150 ms delay on the peer link so that both CLAIMs are in flight at the same time
#   phase failover:    T8 (harness kills node A with SIGKILL), then node A is restarted and compared with node B
set -uo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${1:-$ROOT/evidence/part-3}"
SERVER="$ROOT/src/MiniArena.Server/bin/Release/net8.0/MiniArena.Server.dll"
HARNESS="$ROOT/tests/MiniArena.TestHarness/bin/Release/net8.0/MiniArena.TestHarness.dll"
RACE_DELAY_MS="${RACE_DELAY_MS:-150}"
mkdir -p "$OUT"

dotnet build "$ROOT/MiniArena.sln" -c Release --nologo -v quiet || exit 1

PID_A=""
PID_B=""

# Starts a node in the background and leaves its process id in LAST_PID (not in a subshell, so `wait` works on it).
start_node() {
    local node="$1" delay="$2" log="$3"
    dotnet "$SERVER" --config "$ROOT/config/node-${node,,}.json" --peer-delay-ms "$delay" > "$log" 2>&1 &
    LAST_PID=$!
}

start_pair() {
    local delay="$1" name="$2"
    start_node A "$delay" "$OUT/server-a-$name.log"; PID_A=$LAST_PID
    start_node B "$delay" "$OUT/server-b-$name.log"; PID_B=$LAST_PID
    sleep 4
}

stop_pair() {
    for pid in "$PID_A" "$PID_B"; do
        if [ -n "$pid" ] && kill -0 "$pid" 2>/dev/null; then
            kill -TERM "$pid"
            wait "$pid" 2>/dev/null || true
        fi
    done
}
trap stop_pair EXIT

STATUS=0
run_harness() {
    local suite="$1" name="$2"
    shift 2
    dotnet "$HARNESS" --suite "$suite" --report "$OUT/test-results-$name.md" "$@" | tee "$OUT/harness-output-$name.txt"
    [ "${PIPESTATUS[0]}" -eq 0 ] || STATUS=1
}

echo "== phase consistency (T6, T7-unit) =="
start_pair 0 consistency
run_harness consistency consistency
dotnet "$HARNESS" --compare-state 6000,6001 | tee "$OUT/state-compare-after-t6.txt"
stop_pair

echo "== phase claimrace (T7, peer link delayed ${RACE_DELAY_MS} ms) =="
start_pair "$RACE_DELAY_MS" claimrace
run_harness claimrace claimrace
stop_pair

echo "== phase failover (T8) =="
start_pair 0 failover
run_harness failover failover --pid-a "$PID_A"
sleep 1
echo "== node A restarted; it must receive node B's state =="
start_node A 0 "$OUT/server-a-restarted.log"; PID_A=$LAST_PID
sleep 5
dotnet "$HARNESS" --compare-state 6000,6001 | tee "$OUT/state-compare-after-restart.txt"
[ "${PIPESTATUS[0]}" -eq 0 ] || STATUS=1
stop_pair

echo "Logs written to $OUT (overall status $STATUS)."
exit $STATUS
