# Mini Arena

A multi-client 2D grid game in C# for CS426 Parallel and Distributed Computing (Fall 2026, instructor Babar Ahmad).

| Member | Registration No. |
|---|---|
| Muhammad Zain | 242863 |
| Ammar Bhatti | 243641 |

Current milestone: **Part 1 – sockets, message framing and concurrent clients** (see `PROJECT_STATUS.md`).

## What works now

- Asynchronous TCP server: non-blocking accept loop, one handler task and one writer task per client.
- Maximum 4 players; a fifth connection receives `ERROR:SERVER_FULL` and is closed.
- Newline-framed UTF-8 protocol that handles coalesced, fragmented and malformed input.
- Console client with a live 20 × 20 grid, arrow-key movement, chat and clean quit (Esc).
- Server-side bounds check with `ERROR:INVALID_MOVE` and resynchronisation.
- Test harness covering T1, T2 and the other Part 1 checks.

Power-ups, scoring and the match timer arrive in Part 2; the second server node, replication and failover in Part 3.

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

Your player is `@`; other players are shown by the first letter of their name.

### Configuration

| File | Settings |
|---|---|
| `config/node-a.json` | `NodeId` A, port 5000 |
| `config/node-b.json` | `NodeId` B, port 5001 (second node, linked in Part 3) |
| `config/client.json` | Server host and port |

Command-line options override the file: server `--node`, `--port`, `--listen`; client `--host`, `--port`, `--name`. Server settings also include `JoinTimeoutSeconds` (idle connections that never send `JOIN` are closed) and `OutboundQueueCapacity` (per-client send queue size).

Stop the server with Ctrl+C; it closes all client connections before exiting.

## Tests

Automated, against a real server process:

```
bash scripts/run-part1-tests.sh          # Linux / macOS
powershell -File scripts\run-part1-tests.ps1   # Windows
```

Or by hand, with a server already running:

```
dotnet run --project tests/MiniArena.TestHarness -c Release -- --port 5000
dotnet run --project tests/MiniArena.TestHarness -c Release -- --port 5000 --only T1,T2
```

Results: `docs/testing/test-plan.md` and `evidence/part-1/`.

## Repository layout

```
src/MiniArena.Server         server node
src/MiniArena.Client         console client
src/MiniArena.Shared         protocol, framing and game constants shared by all projects
tests/MiniArena.TestHarness  scripted socket tests
config/                      node and client configuration
docs/protocol                protocol specification
docs/report                  technical report chapters
docs/testing                 test plan and results
docs/lab-parts               lab submission documents
evidence/                    logs and captures for each part
scripts/                     test and evidence scripts
```

## Academic integrity

AI assistance is declared in `AI_USAGE.md`. Contributions are recorded in `CONTRIBUTIONS.md`.
