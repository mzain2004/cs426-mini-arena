#!/usr/bin/env bash
# Part 2 test run. Phase 1: node A with a long match runs the Part 1 regression suite plus T3, T4 and T5.
# Phase 2: node A restarted with a short match runs the match-timer test (draw, then a winner).
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${1:-$ROOT/evidence/part-2}"
PORT="${PORT:-5000}"
LOAD_SECONDS="${LOAD_SECONDS:-60}"
SHORT_MATCH_SECONDS="${SHORT_MATCH_SECONDS:-8}"
SERVER="$ROOT/src/MiniArena.Server/bin/Release/net8.0/MiniArena.Server.dll"
HARNESS="$ROOT/tests/MiniArena.TestHarness/bin/Release/net8.0/MiniArena.TestHarness.dll"
mkdir -p "$OUT"

dotnet build "$ROOT/MiniArena.sln" -c Release --nologo -v quiet

run_phase() {
    local match_seconds="$1" suites="$2" name="$3"
    dotnet "$SERVER" --config "$ROOT/config/node-a.json" --port "$PORT" --standalone true --match-seconds "$match_seconds" \
        > "$OUT/server-$name.log" 2>&1 &
    local server_pid=$!
    sleep 2
    set +e
    dotnet "$HARNESS" --port "$PORT" --suite "$suites" --load-seconds "$LOAD_SECONDS" \
        --report "$OUT/test-results-$name.md" | tee "$OUT/harness-output-$name.txt"
    local status=${PIPESTATUS[0]}
    set -e
    kill -TERM "$server_pid"
    wait "$server_pid" 2>/dev/null || true
    return "$status"
}

STATUS=0
run_phase 900 part1,part2 main || STATUS=1
run_phase "$SHORT_MATCH_SECONDS" match match || STATUS=1
echo "Logs written to $OUT (overall status $STATUS)."
exit $STATUS
