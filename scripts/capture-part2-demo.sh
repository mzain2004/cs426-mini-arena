#!/usr/bin/env bash
# Plays a short Part 2 match with three interactive clients inside tmux and saves the screens and
# the server log. Each client is steered by reading its own screen (the '@' and the nearest '*')
# and pressing the arrow key towards that power-up, so the keyboard path is exercised end to end.
# Requires tmux and python3.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${1:-$ROOT/evidence/part-2/terminal-captures}"
MATCH_SECONDS="${MATCH_SECONDS:-25}"
CLIENT="$ROOT/src/MiniArena.Client/bin/Release/net8.0/MiniArena.Client.dll"
SERVER="$ROOT/src/MiniArena.Server/bin/Release/net8.0/MiniArena.Server.dll"
PLAYERS=(Zain Ammar Chen)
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

tmux kill-session -t mb-srv 2>/dev/null || true
tmux new-session -d -s mb-srv -x 140 -y 50 \
    "dotnet '$SERVER' --config '$ROOT/config/node-a.json' --standalone true --match-seconds $MATCH_SECONDS > '$OUT/server-demo.log' 2>&1; sleep 300"
sleep 2
for name in "${PLAYERS[@]}"; do
    tmux new-session -d -s "mb-$name" -x 110 -y 36 "dotnet '$CLIENT' --config '$ROOT/config/client.json' --name $name; sleep 300"
    sleep 0.5
done
START=$(date +%s)
sleep 1

# Play until shortly before the end of the first match, taking one capture midway.
HALF=$((MATCH_SECONDS / 2))
captured_mid=0
while [ $(( $(date +%s) - START )) -lt $((MATCH_SECONDS - 3)) ]; do
    for name in "${PLAYERS[@]}"; do
        tmux send-keys -t "mb-$name" "$(next_key "mb-$name")"
    done
    sleep 0.25
    if [ $captured_mid -eq 0 ] && [ $(( $(date +%s) - START )) -ge $HALF ]; then
        for name in "${PLAYERS[@]}"; do tmux capture-pane -p -t "mb-$name" > "$OUT/a-midgame-$name.txt"; done
        captured_mid=1
    fi
done

# Walk Zain into the top wall to show a rejected move.
for _ in $(seq 1 21); do tmux send-keys -t mb-Zain Up; sleep 0.05; done
sleep 0.5
tmux capture-pane -p -t mb-Zain > "$OUT/b-invalid-move-Zain.txt"

# Wait for the match to end and the next one to start.
while [ $(( $(date +%s) - START )) -lt $((MATCH_SECONDS + 3)) ]; do sleep 0.5; done
for name in "${PLAYERS[@]}"; do tmux capture-pane -p -t "mb-$name" > "$OUT/c-gameover-$name.txt"; done

tmux send-keys -t mb-srv C-c; sleep 3
for session in mb-srv "${PLAYERS[@]/#/mb-}"; do tmux kill-session -t "$session" 2>/dev/null || true; done
echo "Captures written to $OUT"
