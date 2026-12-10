#!/usr/bin/env bash
# Real console clients across two nodes inside tmux: two players on node A, one on node B. After a few seconds
# of play node A is killed with SIGKILL and the screens are captured again, showing the clients that were on A
# reconnecting to B with the same name, position and score. Steering as in capture-part2-demo.sh. Needs tmux and python3.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${1:-$ROOT/evidence/part-3/terminal-captures}"
CLIENT="$ROOT/src/MiniArena.Client/bin/Release/net8.0/MiniArena.Client.dll"
SERVER="$ROOT/src/MiniArena.Server/bin/Release/net8.0/MiniArena.Server.dll"
HARNESS="$ROOT/tests/MiniArena.TestHarness/bin/Release/net8.0/MiniArena.TestHarness.dll"
mkdir -p "$OUT"

dotnet build "$ROOT/MiniArena.sln" -c Release --nologo -v quiet

next_key() {
    tmux capture-pane -p -t "$1" | python3 -c '
import sys
rows = [l for l in sys.stdin.read().splitlines() if l.startswith("|")][:20]
me, items = None, []
for y, row in enumerate(rows):
    cells = row[1:41:2]
    for x, c in enumerate(cells):
        if c == "@": me = (x, y)
        elif c == "*": items.append((x, y))
if me is None or not items:
    print("Right"); sys.exit()
tx, ty = min(items, key=lambda p: abs(p[0]-me[0]) + abs(p[1]-me[1]))
if tx != me[0]: print("Right" if tx > me[0] else "Left")
else: print("Down" if ty > me[1] else "Up")
'
}

play_for() {
    local seconds="$1" end=$(( $(date +%s) + $1 ))
    while [ "$(date +%s)" -lt "$end" ]; do
        for name in "$@"; do :; done
        for s in mb-Zain mb-Ammar mb-Chen; do tmux send-keys -t "$s" "$(next_key "$s")"; done
        sleep 0.25
    done
}

for s in mb-nodeA mb-nodeB mb-Zain mb-Ammar mb-Chen; do tmux kill-session -t "$s" 2>/dev/null || true; done
tmux new-session -d -s mb-nodeA -x 140 -y 50 "dotnet '$SERVER' --config '$ROOT/config/node-a.json' > '$OUT/server-a.log' 2>&1; sleep 300"
tmux new-session -d -s mb-nodeB -x 140 -y 50 "dotnet '$SERVER' --config '$ROOT/config/node-b.json' > '$OUT/server-b.log' 2>&1; sleep 300"
sleep 4
PID_A=$(pgrep -f "MiniArena.Server.dll --config $ROOT/config/node-a.json" | head -1)

start_client() {
    # --servers lists the node the player should use first
    tmux new-session -d -s "mb-$1" -x 110 -y 36 "dotnet '$CLIENT' --servers '$2' --name $1; sleep 300"
    sleep 0.5
}
start_client Zain 127.0.0.1:5000,127.0.0.1:5001
start_client Ammar 127.0.0.1:5000,127.0.0.1:5001
start_client Chen 127.0.0.1:5001,127.0.0.1:5000
sleep 1

play_for 12
sleep 1.5
for s in Zain Ammar Chen; do tmux capture-pane -p -t "mb-$s" > "$OUT/a-before-kill-$s.txt"; done
dotnet "$HARNESS" --compare-state 6000,6001 > "$OUT/b-state-before-kill.txt" || true

echo "Killing node A (pid $PID_A)"
kill -9 "$PID_A"
sleep 0.4
tmux capture-pane -p -t mb-Zain > "$OUT/c-just-after-kill-Zain.txt"
sleep 3
for s in Zain Ammar Chen; do tmux capture-pane -p -t "mb-$s" > "$OUT/d-after-failover-$s.txt"; done

play_for 6
for s in Zain Ammar Chen; do tmux capture-pane -p -t "mb-$s" > "$OUT/e-playing-on-B-$s.txt"; done

for s in Zain Ammar Chen; do tmux send-keys -t "mb-$s" Escape; done
sleep 1
tmux send-keys -t mb-nodeB C-c
sleep 3
for s in mb-nodeA mb-nodeB mb-Zain mb-Ammar mb-Chen; do tmux kill-session -t "$s" 2>/dev/null || true; done
echo "Captures written to $OUT"
