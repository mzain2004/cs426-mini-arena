# Chapter 2: Design (draft from Part 1)

*Status: first draft written at the end of Part 1. Sections on game state (Part 2) and the second server node (Part 3) will be added as those parts are built.*

## 2.1 System overview

Mini Arena is built as one .NET 8 solution with four projects:

| Project | Role |
|---|---|
| `MiniArena.Server` | Authoritative game server node. Accepts TCP clients, validates commands and broadcasts updates. |
| `MiniArena.Client` | Interactive console client. Draws the 20 × 20 grid, reads arrow keys and chat, shows other players live. |
| `MiniArena.Shared` | Code both sides must agree on: message framing (`LineFramer`, `LineConnection`), message types and builders, text cleaning and the fixed game rules. |
| `MiniArena.TestHarness` | Scripted raw-socket clients that run the test plan against a live server. |

Keeping the protocol in a shared library means the client and server cannot drift apart on message formats, and the test harness exercises exactly the framing code that runs in production.

```
 +-----------------+        TCP, UTF-8 lines        +-------------------------------+
 | MiniArena.Client|  JOIN / MOVE / CHAT / QUIT ->  | MiniArena.Server (node A)     |
 |  input task     |                                |  accept loop (async)          |
 |  receive task   |  <- WELCOME / POS / CHAT / ... |  one handler task per client  |
 |  renderer       |                                |  one writer task per client   |
 +-----------------+                                |  PlayerRegistry (lock)        |
        x4                                          +-------------------------------+
```

The server is the only authority on positions. A client never moves its own marker; it sends `MOVE` and redraws when the server's `POS` arrives. This is what allows the server to reject illegal moves and keep every client consistent.

## 2.2 Comparison of server architectures

Coulouris et al. (2012) describe the main ways a server can handle many clients. Three were considered for Mini Arena.

**Iterative server.** One thread accepts a connection, serves it until it closes, then accepts the next. It is the simplest design and has no shared-state problems, because only one client is ever active. It is also exactly the failure described in the brief's scenario: while one player is connected, a second player cannot join. For a real-time game with up to four simultaneous players it is not acceptable.

**Thread-per-client server.** The accept loop starts a dedicated thread for each connection, and that thread blocks on `Read` until data arrives. Clients no longer block each other, and the code in each thread is straightforward sequential code. The costs are one OS thread (with its own stack) per client, which is mostly idle waiting for input, and shared state that is now touched by several threads at once and must be locked. For four players the thread cost is small, but the model scales poorly and blocking reads make clean cancellation and shutdown harder.

**Asynchronous (task-based) server.** The accept loop and each client's reads use `async`/`await` (`AcceptTcpClientAsync`, `NetworkStream.ReadAsync`). While a client is idle, no thread is held; when data arrives, the continuation runs on a thread-pool thread (Albahari, 2022; Skeet, 2019). Clients are still handled independently, and a `CancellationToken` can stop every pending operation for shutdown. Shared state still needs locking, because continuations for different clients run in parallel on different pool threads.

| Criterion | Iterative | Thread-per-client | Asynchronous |
|---|---|---|---|
| Several players at once | No | Yes | Yes |
| Threads held by idle clients | n/a | 1 per client | None |
| Shared-state locking needed | No | Yes | Yes |
| Cancellation and shutdown | Simple | Awkward (blocking reads) | Built in (`CancellationToken`) |
| Code complexity | Lowest | Low | Moderate |

**Selected design: asynchronous server.** It removes the freezing problem, holds no threads for idle players and gives a clean shutdown path. The brief's Part 1 task list asks for "each client handled in its own Task.Run/async handler", which this design satisfies: `ArenaServer.RunAsync` awaits `AcceptTcpClientAsync` and starts each connection with `Task.Run(() => HandleConnectionAsync(...))`, so a slow or idle client cannot delay the accept loop. The test `P1-nonblocking` demonstrates this: with one connection idle, another client completed its join in under 5 ms.

## 2.3 Concurrency design inside the server

Each connected client has two tasks:

1. **Handler (reader) task.** Reads lines with `LineConnection.ReadLinesAsync`, parses each with `WireMessage.Parse` and handles it. Lines from one client are therefore processed strictly in order.
2. **Writer task.** Drains a bounded `Channel<string>` outbox and writes each line to the socket.

Every message to a client, including broadcasts produced by other clients' handlers, goes through that client's outbox. This gives three properties:

- Only one task ever writes to a given `NetworkStream`, so two broadcasts cannot interleave their bytes on the wire.
- A broadcast only queues a string; it never waits on another client's network I/O. One slow client cannot stall the others.
- A client that stops reading fills its bounded queue and is disconnected, so memory use stays bounded.

Shared data (connected sessions, joined players and their positions) lives in `PlayerRegistry` and is only touched inside `lock (_gate)` on a private object, as recommended by Microsoft Learn (2024). The registry exposes atomic operations (`TryAdmit`, `TryJoin`, `TryMove`, `Remove`) and returns copies. Callers send network messages only after the lock is released, so no thread ever holds the lock while waiting on a socket. This is the base that Part 2 extends into the full `GameState` with power-ups and scores.

The player cap is enforced in `TryAdmit` at connection time. Checking and adding a session happen in the same critical section, so five connections arriving together cannot all see "three players" and all be admitted.

## 2.4 Client design

The client runs two independent tasks after joining:

- **Receive task**: awaits lines from the server, updates the `GameView` model and redraws.
- **Input task**: polls `Console.KeyAvailable` every 15 ms, sends `MOVE` for arrow keys, and runs a small line editor for chat.

Because neither task waits on the other, the screen keeps updating while the player is typing a chat message, and key presses are sent immediately even while updates are arriving. `GameView` is shared between the two tasks and guarded by its own lock; the renderer serialises console writes with a separate lock. Only the input task writes to the socket after `JOIN`, so client writes never interleave.

## 2.5 Protocol

The full protocol is in `docs/protocol/protocol-specification.md`. In summary, it follows the brief's recommended UTF-8, newline-terminated, `|`-separated format. Framing is handled by `LineFramer`, which never assumes one read equals one message (Kurose and Ross, 2021) and correctly handles coalesced commands, commands split across reads and multi-byte UTF-8 characters split across reads. The documented extensions are a server-to-client `CHAT|id|name|text`, `LEFT|id|name`, and four extra error codes for malformed input.

## 2.6 Configuration

Ports, node ID and listen address come from a JSON file (`config/node-a.json`, `config/node-b.json`) and can be overridden on the command line (`--node`, `--port`, `--listen`). The client reads `config/client.json` and accepts `--host`, `--port` and `--name`. Nothing network-related is hard-coded, as required by section 6.1 of the brief. Two server processes can already run side by side on ports 5000 and 5001; linking them is the work of Part 3.

## References

Albahari, J. (2022) *C# 10 in a Nutshell: The Definitive Reference*. Sebastopol, CA: O'Reilly Media.

Coulouris, G., Dollimore, J., Kindberg, T. and Blair, G. (2012) *Distributed Systems: Concepts and Design*. 5th edn. Boston: Addison-Wesley.

Kurose, J.F. and Ross, K.W. (2021) *Computer Networking: A Top-Down Approach*. 8th edn. Hoboken, NJ: Pearson.

Microsoft Learn (2024) *Managed threading best practices*. Available at: https://learn.microsoft.com/en-us/dotnet/standard/threading/managed-threading-best-practices (Accessed: 25 August 2026).

Skeet, J. (2019) *C# in Depth*. 4th edn. Shelter Island, NY: Manning Publications.
