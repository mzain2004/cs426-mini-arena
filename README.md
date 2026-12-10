# Mini Arena

A multi-client 2D grid game in C# for CS426 Parallel and Distributed Computing (Fall 2026, instructor Babar Ahmad).

| Member | Registration No. |
|---|---|
| Muhammad Zain | 242863 |
| Ammar Bhatti | 243641 |

Current milestone: **Part 2 – authoritative game state and synchronization** (see `PROJECT_STATUS.md`).

## What works now

- Asynchronous TCP server: non-blocking accept loop, one reader task and one writer task per client.
- Maximum 4 players; a fifth connection receives `ERROR:SERVER_FULL` and is closed.
- Newline-framed UTF-8 protocol that handles coalesced, fragmented and malformed input.
- Authoritative `GameState` behind one private lock: moves validated on the 20 × 20 grid, 5–6 power-ups (never more than 6, replaced within 2 s), one point per power-up, exactly one winner when players reach an item together.
- 120-second matches (configurable) ending in `GAMEOVER|winner` or `GAMEOVER|DRAW`, then a new match.
- Console client with a live grid, power-ups, scores, countdown, chat and clean quit (Esc).
- Test harness covering T1–T5 and the match timer.

The second server node, replication and failover arrive in Part 3.

## Requirements

.NET 8 SDK (`dotnet --list-sdks` should show 8.0.x). No NuGet packages beyond the SDK are used.

## Build

```
dotnet build MiniArena.sln -c Release
```

## Run

Start the server (node A, port 5000):

```
dotnet run --project src/MiniArena.Server -c Release -- --config config/node-a.json
```

Start up to four clients, each in its own terminal window:

```
dotnet run --project src/MiniArena.Client -c Release -- --config config/client.json --name Zain
```

Leave out `--name` to be asked for it. To play across machines, run the server on one PC and start clients with `--host <server-ip>`; allow the port through the firewall.

### Controls

| Key | Action |
|---|---|
| Arrow keys | Move one cell |
| Enter | Start typing a chat message; Enter again sends, Esc cancels |
| Esc | Quit the game |

Your player is `@`, other players are shown by the first letter of their name, and power-ups are `*`. Walk onto a `*` to score.

### Configuration

| File | Settings |
|---|---|
| `config/node-a.json` | `NodeId` A, port 5000 |
| `config/node-b.json` | `NodeId` B, port 5001 (second node, linked in Part 3) |
| `config/client.json` | Server host and port |

Command-line options override the file: server `--node`, `--port`, `--listen`, `--match-seconds`; client `--host`, `--port`, `--name`.

| Server setting | Default | Meaning |
|---|---|---|
| `MatchSeconds` | 120 | Match length |
| `ItemRespawnDelayMs` | 1000 | Delay before a collected power-up is replaced (must be under 2000) |
| `ClaimRaceWindowMs` | 250 | A player reaching a just-collected power-up within this time gets `ERROR:ITEM_TAKEN` |
| `JoinTimeoutSeconds` | 15 | Connections that never send `JOIN` are closed |
| `OutboundQueueCapacity` | 256 | Per-client send queue; a client that stops reading is dropped |

Stop the server with Ctrl+C; it closes all client connections before exiting.

## Tests

Automated, against a real server process:

```
bash scripts/run-part2-tests.sh                 # Linux / macOS: Part 1 + Part 2 suites
powershell -File scripts\run-part2-tests.ps1    # Windows
```

Or by hand, with a server already running (use a long match so it does not end mid-test):

```
dotnet run --project src/MiniArena.Server -c Release -- --config config/node-a.json --match-seconds 900
dotnet run --project tests/MiniArena.TestHarness -c Release -- --port 5000 --suite part1,part2
dotnet run --project tests/MiniArena.TestHarness -c Release -- --port 5000 --suite part2 --only T4
```

**Race-condition test (T4):** `--suite part2 --only T4-unit,T4`. `T4-unit` makes 2 and then 4 threads call `GameState.TryClaimItem` on the same item for 100 rounds. `T4` makes two TCP clients step onto the same power-up from opposite sides for 100 rounds. Both check that there is exactly one winner each round.

Suites: `part1`, `part2` (T3, T4-unit, T4, T5; `--load-seconds` sets the T5 length) and `match` (needs a server started with `--match-seconds 8`).

Results: `docs/testing/test-plan.md` and `evidence/part-1/`.

## Repository layout

```
src/MiniArena.Server         server node
src/MiniArena.Client         console client
src/MiniArena.Shared         protocol, framing and game constants shared by all projects
tests/MiniArena.TestHarness  scripted socket tests
config/                      node and client configuration
docs/protocol                protocol specification
docs/report                  technical report chapters (2, 3 and 4 drafted)
docs/testing                 test plan and results
docs/lab-parts               lab submission documents
evidence/                    logs and captures for each part
scripts/                     test and evidence scripts
```

## Academic integrity

AI assistance is declared in `AI_USAGE.md`. Contributions are recorded in `CONTRIBUTIONS.md`.
