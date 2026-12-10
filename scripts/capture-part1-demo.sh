#!/usr/bin/env bash
# Drives one server and five interactive clients inside tmux and saves the terminal contents as
# text evidence: four players moving and chatting, a fifth rejected, a clean quit, a duplicate name
# refused and the clients' reaction to a server shutdown. Requires tmux.
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
OUT="${1:-$ROOT/evidence/part-1/terminal-captures}"
CLIENT="$ROOT/src/MiniArena.Client/bin/Release/net8.0/MiniArena.Client.dll"
SERVER="$ROOT/src/MiniArena.Server/bin/Release/net8.0/MiniArena.Server.dll"
mkdir -p "$OUT"

dotnet build "$ROOT/MiniArena.sln" -c Release --nologo -v quiet

start_client() {
    tmux new-session -d -s "$1" -x 100 -y "$2" "dotnet '$CLIENT' --config '$ROOT/config/client.json' --name $3; sleep 120"
}
chat() {
    tmux send-keys -t "$1" Enter
    tmux send-keys -t "$1" -l "$2"
    tmux send-keys -t "$1" Enter
    sleep 0.4
}

tmux kill-session -t ma-srv 2>/dev/null || true
tmux new-session -d -s ma-srv -x 140 -y 50 "dotnet '$SERVER' --config '$ROOT/config/node-a.json' --standalone true > '$OUT/server-demo.log' 2>&1; sleep 120"
sleep 2

for name in Zain Ammar Chen Dana; do
    start_client "ma-$name" 34 "$name"
    sleep 0.7
done
sleep 1

tmux send-keys -t ma-Zain Right Right Right Down Down; sleep 0.4
tmux send-keys -t ma-Ammar Left Left Up; sleep 0.4
tmux send-keys -t ma-Chen Down Left; sleep 0.4
chat ma-Zain "salam everyone"
chat ma-Chen "hi from Chen | pipes ok"
chat ma-Dana "ready"
chat ma-Ammar "ok let's play"
tmux send-keys -t ma-Zain Left Left Left Left; sleep 1
for name in Zain Ammar Chen Dana; do
    tmux capture-pane -p -t "ma-$name" > "$OUT/a-four-clients-$name.txt"
done

start_client ma-Eve 12 Eve; sleep 3
tmux capture-pane -p -t ma-Eve > "$OUT/b-fifth-client-rejected.txt"

tmux send-keys -t ma-Dana Escape; sleep 1.5
tmux capture-pane -p -t ma-Dana > "$OUT/c-dana-quit.txt"
tmux capture-pane -p -t ma-Zain > "$OUT/d-zain-after-dana-left.txt"

start_client ma-Dup 12 zain; sleep 3
tmux capture-pane -p -t ma-Dup > "$OUT/e-duplicate-name-rejected.txt"

tmux send-keys -t ma-srv C-c; sleep 3
tmux capture-pane -p -t ma-Zain > "$OUT/f-zain-after-server-shutdown.txt"

for session in ma-srv ma-Zain ma-Ammar ma-Chen ma-Dana ma-Eve ma-Dup; do
    tmux kill-session -t "$session" 2>/dev/null || true
done
echo "Captures written to $OUT"
