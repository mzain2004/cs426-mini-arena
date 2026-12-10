# Chapter 3: Implementation (draft from Part 2)

*Status: draft written after Part 2. Section 3.5 (replication) will be added in Part 3.*

## 3.1 Solution layout and coding standards

The solution targets .NET 8 and uses only the standard library: `System.Net.Sockets` for TCP, `System.Threading` and `System.Threading.Tasks` for concurrency, `System.Threading.Channels` for in-process queues and `System.Text.Json` for configuration. A shared `Directory.Build.props` turns on nullable reference types and treats every compiler warning as an error, so the build stays at zero warnings. Each class has one job (framing, a session, the game state, event dispatch, configuration), classes are `sealed` unless they are meant to be extended, and fields are private. Consistent rules like these make code easier to review in a team and reduce defects (Popic, 2018). Comments are kept for the places where the reason is not obvious from the code: lock invariants, event ordering and the claim race window.

| Project | Main types |
|---|---|
| `MiniArena.Shared` | `LineFramer`, `LineConnection`, `WireMessage`, `ClientMessages`/`ServerMessages`, `TextSanitizer`, `GameRules`, `Direction` |
| `MiniArena.Server` | `ArenaServer`, `ClientSession`, `SessionRegistry`, `EventDispatcher`, `ServerConfig`, `Game/GameState`, `Game/GameEvents` |
| `MiniArena.Client` | `GameClient`, `GameView`, `ConsoleRenderer`, `ClientConfig` |
| `MiniArena.TestHarness` | `TestClient`, `Part1Tests`, `Part2Tests` |

## 3.2 Sockets and framing

`ArenaServer.RunAsync` opens a `TcpListener` on the configured address and port and loops on `AcceptTcpClientAsync(token)`. Each accepted `TcpClient` is handed to `Task.Run(() => HandleConnectionAsync(...))`, and the task is tracked so shutdown can wait for it. The connection is wrapped in `LineConnection`, which sets `NoDelay`, reads into a 4 KB buffer and passes every chunk to `LineFramer`. The framer decodes with a stateful UTF-8 `Decoder` (so a character split between two reads is joined correctly), appends to a pending buffer and yields a message only when it finds `\n`. A line over 1,024 characters raises `ProtocolException` and the session is closed, which stops a misbehaving client from making the server buffer without limit.

Error handling follows the brief's guidance: `IOException` (wrapping `SocketException`) and cancellation end the session quietly with a log line, `ProtocolException` ends it with a warning, and the `finally` block in `HandleConnectionAsync` always removes the player and releases the session. `LineConnection` and the per-session `CancellationTokenSource` are disposed with `using`, so a disconnect never leaks a socket or a task.

## 3.3 Threads and tasks in the server

| Task | Count | Work |
|---|---|---|
| Accept loop | 1 | Accepts sockets and starts handlers |
| Session reader | 1 per client | Parses lines and calls `GameState` |
| Session writer | 1 per client | Writes that client's queued lines to its socket |
| Event dispatcher | 1 | Turns game events into protocol lines and queues them on sessions |
| Game clock | 1 | `PeriodicTimer` every 100 ms calling `GameState.Tick()` (respawns, match end) |

None of these blocks a thread while waiting: reads, writes, the accept and the timer are all awaited. The server log prints the managed thread id, and the evidence logs show the same client being served on different pool threads over time, which is expected for `async` code.

Each `ClientSession` owns a bounded `Channel<string>` (capacity from `OutboundQueueCapacity`). `Send` uses `TryWrite`, which never blocks; if the queue is full the client is not reading, and it is disconnected instead of slowing down the rest of the game.

## 3.4 Game state and rules

`GameState` holds a dictionary of players (`PlayerState`: id, name, x, y, score, owning session), a dictionary of power-ups (`ItemState`: id, x, y), a queue of respawn deadlines, recent claims for the race window, and the match end time. Its public operations are `AddPlayer`, `RemovePlayer`, `TryMove`, `TryClaimItem`, `SpawnItem`, `Tick` and `GetSnapshot`, each of which is one critical section (Chapter 4).

- **Movement.** `TryMove` computes the new cell, rejects it if it is outside 0–19, and otherwise updates the player and checks for a power-up on that cell, all under one lock. A rejected move publishes `MoveRejected`, which sends `ERROR:INVALID_MOVE` and a `POS` with the last legal cell to that player only.
- **Power-ups.** The first `Tick` fills the grid to 6. A collection enqueues a respawn deadline `ItemRespawnDelayMs` later (default 1,000 ms; configuration refuses 2,000 ms or more, matching the brief's "within 2 seconds"). If a collection would leave fewer than 5 items, a replacement is spawned immediately inside the same critical section. `SpawnItem` refuses to go above 6 and chooses a random cell with no player and no item.
- **Scoring and claims.** `TryClaimItem` removes the item and adds one point in the same step. The item id cannot be removed twice, so it cannot be scored twice.
- **Match.** The first player to join starts a match of `MatchSeconds` (default 120). When `Tick` sees the end time has passed it publishes `MatchEnded` with the single leader's name or `DRAW`, resets every score to 0 and starts the next match.

## 3.5 Client

`GameClient` connects, sends `JOIN`, and waits for `WELCOME` or an error before drawing anything, so a rejected player sees a clear message instead of an empty grid. It then runs a receive task and an input task. `GameView` stores players, scores, power-ups, the match end time and the last eight log lines behind a lock; `ConsoleRenderer` redraws the 20 × 20 grid (`@` for yourself, initials for others, `*` for power-ups), the player list with scores and the countdown. The input task redraws once a second so the countdown moves even when nothing else happens.

## 3.6 Test harness

`MiniArena.TestHarness` drives real TCP connections against a running server. `TestClient` can write arbitrary byte sequences (for framing tests) and keeps its own copy of positions, items and scores from the messages it receives, so tests can check what clients actually observed. It also calls `GameState` directly for the in-process race test. `scripts/run-part2-tests.sh` starts the server, runs the suites and stores the logs under `evidence/part-2`.

## References

Popic, S. (2018) 'The Benefits of the Coding Standards Enforcement and its Influence on the Developers', *26th Telecommunications Forum (TELFOR)*. Belgrade, Serbia, 20–21 November. IEEE, pp. 1–4. doi:10.1109/TELFOR.2018.8612149.
