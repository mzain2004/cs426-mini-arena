#!/usr/bin/env bash
# Builds the solution, starts node A, runs the Part 1 harness against it and stores the logs.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${1:-$ROOT/evidence/part-1}"
PORT="${PORT:-5000}"
mkdir -p "$OUT"

dotnet build "$ROOT/MiniArena.sln" -c Release --nologo -v quiet

dotnet "$ROOT/src/MiniArena.Server/bin/Release/net8.0/MiniArena.Server.dll" \
    --config "$ROOT/config/node-a.json" --port "$PORT" --standalone true > "$OUT/server-test-run.log" 2>&1 &
SERVER_PID=$!
trap 'kill -TERM $SERVER_PID 2>/dev/null || true' EXIT
sleep 2

set +e
dotnet "$ROOT/tests/MiniArena.TestHarness/bin/Release/net8.0/MiniArena.TestHarness.dll" \
    --port "$PORT" --suite part1 --report "$OUT/test-results.md" | tee "$OUT/harness-output.txt"
STATUS=${PIPESTATUS[0]}
set -e

kill -TERM $SERVER_PID
wait $SERVER_PID 2>/dev/null || true
trap - EXIT
echo "Logs written to $OUT (harness exit code $STATUS)."
exit $STATUS
