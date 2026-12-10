# Mini Arena

A multi-client 2D grid game in C# for CS426 Parallel and Distributed Computing (Fall 2026, instructor Babar Ahmad).

| Member | Registration No. |
|---|---|
| Muhammad Zain | 242863 |
| Ammar Bhatti | 243641 |

Current milestone: **Part 3 – two-node replication, consensus and failover** (see `PROJECT_STATUS.md`).

## What works now

- Asynchronous TCP server: non-blocking accept loop, one reader task and one writer task per client.
- Maximum 4 players; a fifth connection receives `ERROR:SERVER_FULL` and is closed.
- Newline-framed UTF-8 protocol that handles coalesced, fragmented and malformed input.
- Authoritative `GameState` behind one private lock: moves validated on the 20 × 20 grid, 5–6 power-ups (never more than 6, replaced within 2 s), one point per power-up, exactly one winner when players reach an item together.
- 120-second matches (configurable) ending in `GAMEOVER|winner` or `GAMEOVER|DRAW`, then a new match.
- Console client with a live grid, power-ups, scores, countdown, chat and clean quit (Esc).
- Two server nodes (default client ports 5000 and 5001) that replicate every join, leave, move, spawn, collection, score and chat line with sequence numbers and Lamport timestamps, resolve simultaneous power-up claims with `CLAIM`/`ACK`/`NACK` and a deterministic tie-break, detect a failed peer by heartbeat and let clients reconnect to the survivor with the same name, position and score.
- State transfer when a node restarts, and a `STATE` query for comparing the two nodes.
- Test harness covering T1–T8, the match timer and a join-race extension.

Two-node limits (partitions, split brain) are in `docs/protocol/two-node-limitations.md`.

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
| `config/node-a.json` | `NodeId` A, client port 5000, cluster port 6000, peer B at 127.0.0.1:6001, primary A |
| `config/node-b.json` | `NodeId` B, client port 5001, cluster port 6001, peer A at 127.0.0.1:6000 |
| `config/client.json` | List of server endpoints and `ReconnectSeconds` (5) |

Command-line options override the file: server `--node`, `--port`, `--listen`, `--match-seconds`, `--standalone true` (ignore the peer settings, as in Parts 1 and 2), `--peer-delay-ms` (test aid, see the test plan); client `--servers host:port,host:port`, `--host`, `--port`, `--name`, `--reconnect-seconds`.

| Server setting | Default | Meaning |
|---|---|---|
| `MatchSeconds` | 120 | Match length |
| `ItemRespawnDelayMs` | 1000 | Delay before a collected power-up is replaced (must be under 2000) |
| `ClaimRaceWindowMs` | 250 | A player reaching a just-collected power-up within this time gets `ERROR:ITEM_TAKEN` |
| `JoinTimeoutSeconds` | 15 | Connections that never send `JOIN` are closed |
| `OutboundQueueCapacity` | 256 | Per-client send queue; a client that stops reading is dropped |
| `PeerHost`, `PeerNodeId`, `PrimaryNodeId` | empty | Peer address and IDs; empty `PeerHost` means a single node |
| `ClusterPort`, `PeerClusterPort` | 0 | Own and peer's internal port (peer link and `STATE`) |
| `HeartbeatIntervalMs`, `HeartbeatMissLimit` | 1000, 3 | Failure detection |
| `ClaimTimeoutMs` | 500 | Wait for `ACK`/`NACK` |
| `OrphanGraceSeconds` | 15 | How long a dead node's players are kept for reconnection |

### Two-node demo

Open four terminals (add `--match-seconds 300` to the servers for a longer match):

```
dotnet run --project src/MiniArena.Server -c Release -- --config config/node-a.json
dotnet run --project src/MiniArena.Server -c Release -- --config config/node-b.json
dotnet run --project src/MiniArena.Client -c Release -- --config config/client.json --name Zain
dotnet run --project src/MiniArena.Client -c Release -- --config config/client.json --name Ammar --servers 127.0.0.1:5001,127.0.0.1:5000
```

`config/client.json` lists both nodes; the second client lists node B first, so the two players are on different nodes and see each other. Compare the nodes at any time (cluster ports 6000 and 6001):

```
dotnet run --project tests/MiniArena.TestHarness -c Release -- --compare-state 6000,6001
```

To show failover, stop node A with Ctrl+C or `kill -9` while playing: Zain's client prints "Trying the other node..." and continues on node B with the same position and score. Start node A again and it receives node B's state. On two PCs, change `PeerHost` in both node files to the other PC's address, use `--servers` with both addresses on the clients, and open ports 5000, 5001, 6000 and 6001.

Stop the server with Ctrl+C; it closes all client connections before exiting.

## Tests

Part 3 (starts both nodes itself, kills node A, restarts it; bash and tmux/python3 for the captures):

```
bash scripts/run-part3-tests.sh                 # T6, T7, X1, T8 and the restart check -> evidence/part-3
bash scripts/demo-heartbeat-failure.sh          # SIGSTOP a node, watch the 3-missed-heartbeat detection
bash scripts/capture-part3-demo.sh              # real console clients, kill node A, capture the screens
```

Parts 1 and 2, against a real server process:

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

Results: `docs/testing/test-plan.md` and `evidence/part-1/` to `evidence/part-3/`.

## Repository layout

```
src/MiniArena.Server         server node
src/MiniArena.Client         console client
src/MiniArena.Shared         protocol, framing and game constants shared by all projects
tests/MiniArena.TestHarness  scripted socket tests
config/                      node and client configuration
docs/protocol                protocol specification
docs/report                  technical report chapters (2, 3 and 4 drafted, consensus part of 4 in `chapter-4-consensus-draft.md`)
docs/testing                 test plan and results
docs/lab-parts               lab submission documents
evidence/                    logs and captures for each part
scripts/                     test and evidence scripts
```

## Academic integrity

AI assistance is declared in `AI_USAGE.md`. Contributions are recorded in `CONTRIBUTIONS.md`.

## Final deliverables

| Deliverable | Location |
|---|---|
| Technical report (7 chapters) | `docs/report/technical-report.md`, `.docx`, `.pdf` |
| Presentation with speaker notes | `docs/presentation/MiniArena_Presentation.pptx` (notes are in each slide's notes pane) |
| User feedback form and (empty) results table | `docs/feedback/` |
| Protocol, limitations, test plan | `docs/protocol/`, `docs/testing/test-plan.md` |
| Lab submissions | `docs/lab-parts/` |
| Evidence | `evidence/part-1`, `part-2`, `part-3` |
| AI declaration, contributions | `AI_USAGE.md`, `CONTRIBUTIONS.md` |
| Submission checklist and open items | `SUBMISSION_CHECKLIST.md` |
