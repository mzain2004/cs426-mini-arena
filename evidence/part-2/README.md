# Part 2 evidence

Produced on 10 December 2026 in the Linux development container (Ubuntu 24.04, .NET SDK 8.0.134, 4 cores). Timestamps are container time (UTC). Every file is unedited program output.

| File | What it shows | Produced by |
|---|---|---|
| `test-results-main.md`, `harness-output-main.txt` | Part 1 regression tests plus T3, T4-unit, T4 and T5 (13 tests, all PASS) | `scripts/run-part2-tests.sh`, phase 1 (900 s match) |
| `server-main.log` | Server log for that run, including the "reached a power-up already taken" lines for race losers (119 in this run: the 100 T4 losers plus players in T5 who stepped onto a just-collected cell) | same |
| `test-results-match.md`, `harness-output-match.txt`, `server-match.log` | Match timer test: draw, then a winner, scores reset | `scripts/run-part2-tests.sh`, phase 2 (8 s match) |
| `terminal-captures/a-midgame-*.txt` | Three interactive clients mid-match: grid with power-ups (`*`), scores, countdown | `scripts/capture-part2-demo.sh` |
| `terminal-captures/b-invalid-move-Zain.txt` | Client walked into the top wall: "Move rejected" messages | same |
| `terminal-captures/c-gameover-*.txt` | End of the 25 s match: `GAME OVER: Zain wins!`, new match started | same |
| `terminal-captures/server-demo.log` | Server log for the demo, ending with `Match over: Zain (Zain 9, Ammar 5, Chen 3)` | same |

In the interactive demo, the three clients were steered by a small script that reads each client's own screen and presses the arrow key towards the nearest `*`, so the full keyboard → client → server path was used.

Still to do by the group: screenshots of the same scenarios on the lab PCs.
