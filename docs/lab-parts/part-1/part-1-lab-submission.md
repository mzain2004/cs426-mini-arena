---
title: "CS426 Project I – Mini Arena: Part 1 Lab Submission"
subtitle: "Sockets, Message Framing and Concurrent Clients (Milestones 1 and 2)"
---

| | |
|---|---|
| Course | CS426 Parallel and Distributed Computing, Fall 2026 |
| Instructor | Babar Ahmad |
| Group | Muhammad Zain (242863), Ammar Bhatti (243641) |
| Part 1 lab | Tuesday 08 December 2026 |
| Repository | https://github.com/mzain2004/cs426-mini-arena (tag `part-1`) |

# 1. What was built

Part 1 delivers a stable multi-client server and a non-freezing client that talk in both directions over TCP.

**Server (`MiniArena.Server`)**

- `TcpListener` on a port read from `config/node-a.json` (overridable with `--port`).
- Asynchronous accept loop (`AcceptTcpClientAsync`); every connection is handled in its own `Task.Run` handler, so one client can never block another or the accept loop.
- Per-client writer task fed by a bounded queue: broadcasts never wait on a slow socket and two messages can never interleave on one stream.
- 4-player cap enforced atomically at connect time; the fifth connection receives `ERROR:SERVER_FULL` and is closed.
- `JOIN`, `MOVE`, `CHAT` and `QUIT` handled; every accepted move is broadcast as `POS`, every chat as `CHAT|id|name|text`.
- Disconnects (clean `QUIT`, end of stream, TCP reset, write failure) are caught, the player is removed and `LEFT` is broadcast. Sockets, streams and cancellation sources are released through `using` and `finally` blocks.
- Moves outside the 20 × 20 grid are already rejected with `ERROR:INVALID_MOVE` and a resync `POS` (a Part 2 rule implemented early).

**Client (`MiniArena.Client`)**

- Asks for the player name (or takes `--name`), connects, sends `JOIN` and waits for `WELCOME` or an error.
- Receive task and keyboard task run independently, so the grid keeps updating while the player types.
- Arrow keys send `MOVE`; Enter opens a chat line; Esc sends `QUIT`.
- Live 20 × 20 grid, player list with positions, and a message log.

**Shared library (`MiniArena.Shared`)**: `LineFramer` (framing), `LineConnection` (socket I/O), message builders and parser, input cleaning.

**Test harness (`MiniArena.TestHarness`)**: raw socket clients that can write any byte pattern, used for T1, T2 and the other Part 1 checks.

# 2. Protocol summary

UTF-8, one message per line ending in `\n`, fields separated by `|`. The last field may contain `|`, so chat needs no escaping. The full 2-page specification is in `docs/protocol/protocol-specification.md` and is the first draft of report Chapter 2.

| Direction | Messages |
|---|---|
| Client to server | `JOIN|name`, `MOVE|UP/DOWN/LEFT/RIGHT`, `CHAT|text`, `QUIT` |
| Server to client | `WELCOME|id|x|y`, `POS|id|name|x|y`, `CHAT|id|name|text`\*, `LEFT|id|name`\* |
| Errors | `ERROR:SERVER_FULL`, `ERROR:INVALID_MOVE`, `ERROR:BAD_COMMAND`\*, `ERROR:NOT_JOINED`\*, `ERROR:ALREADY_JOINED`\*, `ERROR:INVALID_NAME`\* |

\* documented extensions to the brief's recommended protocol.

**Framing.** The server never assumes one `Read` returns one message. Each read is appended to a buffer and only complete lines (ending in `\n`) are processed; the rest waits for the next read. A UTF-8 `Decoder` keeps partial multi-byte characters between reads. Lines longer than 1,024 characters without a newline close the connection.

# 3. How to build and run

```
dotnet build MiniArena.sln -c Release
dotnet run --project src/MiniArena.Server -c Release -- --config config/node-a.json
dotnet run --project src/MiniArena.Client -c Release -- --config config/client.json --name Zain
bash scripts/run-part1-tests.sh        (Windows: powershell -File scripts\run-part1-tests.ps1)
```

# 4. Test results

Executed on 10 December 2026 with `scripts/run-part1-tests.sh` (Ubuntu 24.04, .NET SDK 8.0.134, loopback). Copied from `evidence/part-1/test-results.md`; only the timing column was dropped.

| ID | Scenario | Result | Actual result |
|----|----------|--------|---------------|
| T2-unit | LineFramer handles coalesced, fragmented, split UTF-8 and CRLF input | PASS | 2-in-1 read, split read, byte-by-byte UTF-8, CRLF, empty lines and overlong line all handled. |
| P1-connect | Four clients connect, join and see each other | PASS | Players #1 alice@(0,0), #2 bilal@(19,19), #3 chen@(19,0), #4 dana@(0,19); each client received POS for all four. |
| P1-chat | Every chat message reaches all four clients exactly once | PASS | 16/16 deliveries (4 senders x 4 receivers), each exactly once, '\|' inside chat text preserved. |
| T1 | Fifth client gets ERROR:SERVER_FULL, socket closed, others unaffected | PASS | Fifth client received ERROR:SERVER_FULL and the server closed it; the four players kept chatting. |
| T2 | Coalesced and fragmented commands over TCP each processed exactly once | PASS | 6 chat messages from coalesced/fragmented/split-UTF-8 writes each delivered once and in order; 2 malformed commands answered with ERROR:BAD_COMMAND, connection kept. |
| P1-disconnect | Abrupt client reset does not affect the server or other players | PASS | Reset mid-message: other player got LEFT, the half message was discarded, a new client joined and chatted. |
| P1-quit | QUIT removes the player, broadcasts LEFT and frees the slot | PASS | Player #21 quit, LEFT broadcast, freed slot taken by #22. |
| P1-nonblocking | An idle connection does not block other clients from joining | PASS | With one connection idle (no JOIN sent), another client joined in 0 ms. |
| T3-preview | Out-of-bounds move rejected and client resynchronised | PASS | MOVE\|LEFT from (0,0) answered with ERROR:INVALID_MOVE and POS at the same cell. |

**T1 – 5th client rejected.** Expected: `ERROR:SERVER_FULL`, socket closed, other players unaffected. Actual: as expected; the four players received a chat sent after the rejection. **PASS.**

**T2 – coalesced and fragmented messages.** The sender wrote four commands in one write, one chat split over three writes 250 ms apart, a chat split in the middle of the UTF-8 character `ï`, and two malformed commands mixed with a valid one. Expected: six chats delivered once each and in order, two `ERROR:BAD_COMMAND`, no crash. Actual: as expected. **PASS.**

# 5. Evidence

All captures below are unedited output from the real programs, captured by `scripts/capture-part1-demo.sh`, which drives the interactive clients in terminal sessions. Times are container time (UTC).

## (a) Four clients connected and chatting (Ammar's screen)

```
Mini Arena  |  server 127.0.0.1:5000  |  you: Ammar (#2) at (17,18)
+----------------------------------------+
|. . . . . . . . . . . . . . . . . . . . |  Players
|. . . . . . . . . . . . . . . . . . C . |  -------
|Z . . . . . . . . . . . . . . . . . . . |  Z #1 Zain             ( 0, 2)
|. . . . . . . . . . . . . . . . . . . . |  @ #2 Ammar            (17,18)
|. . . . . . . . . . . . . . . . . . . . |  C #3 Chen             (18, 1)
|. . . . . . . . . . . . . . . . . . . . |  D #4 Dana             ( 0,19)
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |  Arrows: move   Enter: chat
|. . . . . . . . . . . . . . . . . . . . |  Esc: quit
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . @ . . |
|D . . . . . . . . . . . . . . . . . . . |
+----------------------------------------+
05:47:36 Joined as #2 at (19,19).
05:47:40 Zain: salam everyone
05:47:41 Chen: hi from Chen | pipes ok
05:47:41 Dana: ready
05:47:41 Ammar: ok let's play
```

## (a) Same moment on Zain's screen (`@` is the local player)

```
|D . . . . . . . . . . . . . . . . . . . |
+----------------------------------------+
05:47:35 Joined as #1 at (0,0).
05:47:40 Zain: salam everyone
05:47:41 Chen: hi from Chen | pipes ok
05:47:41 Dana: ready
05:47:41 Ammar: ok let's play
05:47:42 [server] ERROR:INVALID_MOVE
```

## (b) Fifth client rejected

```
Server is full (4 players). Try again later.
```

## Clean quit, duplicate name, and server shutdown

```
Dana presses Esc:        You left the game.
Second 'zain' connects:  The name 'zain' is already in use. Choose another name.
Zain's log afterwards:   05:47:46 Dana left the game.
Server stopped (Ctrl+C): Server closed the connection.
```

## Server log for the demo

The `[Tnn]` column is the managed thread id. Different clients are served on different thread-pool threads, which shows the handlers running concurrently.

```
05:47:33.656 [A] [T01] INFO  Node A listening on 0.0.0.0:5000 (max 4 players).
05:47:35.686 [A] [T08] INFO  Session 1 connected from 127.0.0.1:48818.
05:47:35.697 [A] [T08] INFO  Session 1 joined as 'Zain' at (0,0).
05:47:36.364 [A] [T10] INFO  Session 2 connected from 127.0.0.1:48832.
05:47:36.374 [A] [T10] INFO  Session 2 joined as 'Ammar' at (19,19).
05:47:37.080 [A] [T08] INFO  Session 3 connected from 127.0.0.1:48842.
05:47:37.095 [A] [T05] INFO  Session 3 joined as 'Chen' at (19,0).
05:47:37.787 [A] [T07] INFO  Session 4 connected from 127.0.0.1:48858.
05:47:37.794 [A] [T08] INFO  Session 4 joined as 'Dana' at (0,19).
05:47:39.410 [A] [T08] INFO  Player 1 'Zain': MOVE|RIGHT -> (1,0).
05:47:39.410 [A] [T08] INFO  Player 1 'Zain': MOVE|RIGHT -> (2,0).
05:47:39.410 [A] [T08] INFO  Player 1 'Zain': MOVE|RIGHT -> (3,0).
05:47:39.410 [A] [T08] INFO  Player 1 'Zain': MOVE|DOWN -> (3,1).
05:47:39.410 [A] [T08] INFO  Player 1 'Zain': MOVE|DOWN -> (3,2).
05:47:39.820 [A] [T08] INFO  Player 2 'Ammar': MOVE|LEFT -> (18,19).
05:47:39.820 [A] [T08] INFO  Player 2 'Ammar': MOVE|LEFT -> (17,19).
05:47:39.820 [A] [T08] INFO  Player 2 'Ammar': MOVE|UP -> (17,18).
05:47:40.222 [A] [T08] INFO  Player 3 'Chen': MOVE|DOWN -> (19,1).
05:47:40.222 [A] [T08] INFO  Player 3 'Chen': MOVE|LEFT -> (18,1).
05:47:40.639 [A] [T07] INFO  Chat from 1 'Zain': salam everyone
05:47:41.045 [A] [T08] INFO  Chat from 3 'Chen': hi from Chen | pipes ok
05:47:41.468 [A] [T08] INFO  Chat from 4 'Dana': ready
05:47:41.881 [A] [T11] INFO  Chat from 2 'Ammar': ok let's play
05:47:42.289 [A] [T08] INFO  Player 1 'Zain': MOVE|LEFT -> (2,2).
05:47:42.289 [A] [T08] INFO  Player 1 'Zain': MOVE|LEFT -> (1,2).
05:47:42.289 [A] [T08] INFO  Player 1 'Zain': MOVE|LEFT -> (0,2).
05:47:42.289 [A] [T08] INFO  Player 1 'Zain': MOVE|LEFT rejected at (0,2).
05:47:43.379 [A] [T10] WARN  Rejected 127.0.0.1:48872: server full.
05:47:46.322 [A] [T07] INFO  Session 4: QUIT received.
05:47:46.330 [A] [T10] INFO  Player 4 'Dana' left.
05:47:46.330 [A] [T10] INFO  Session 4 closed.
05:47:47.924 [A] [T07] INFO  Session 5 connected from 127.0.0.1:42104.
05:47:47.931 [A] [T07] WARN  Session 5: name 'zain' already in use.
05:47:47.933 [A] [T10] INFO  Session 5 closed.
05:47:50.839 [A] [T13] INFO  Shutdown requested (SIGINT).
05:47:50.840 [A] [T07] INFO  Player 3 'Chen' left.
05:47:50.840 [A] [T07] INFO  Session 3 closed.
05:47:50.840 [A] [T11] INFO  Player 2 'Ammar' left.
05:47:50.840 [A] [T11] INFO  Session 2 closed.
05:47:50.840 [A] [T08] INFO  Player 1 'Zain' left.
05:47:50.840 [A] [T10] INFO  Listener stopped; closing client sessions.
05:47:50.840 [A] [T08] INFO  Session 1 closed.
05:47:50.842 [A] [T10] INFO  Server stopped.
```

## (c) Coalesced/partial-message test

See test T2 in section 4. The server log of that run (`evidence/part-1/server-test-run.log`) contains:

```
05:47:26.211 [A] [T08] INFO  Session 14 joined as 'framing' at (19,19).
05:47:26.211 [A] [T08] INFO  Chat from 14 'framing': one
05:47:26.211 [A] [T08] INFO  Chat from 14 'framing': two
05:47:26.211 [A] [T08] INFO  Chat from 14 'framing': three
05:47:26.712 [A] [T10] INFO  Chat from 14 'framing': split|across reads
05:47:27.222 [A] [T08] INFO  Chat from 14 'framing': naïve
05:47:27.222 [A] [T08] WARN  Session 14: unknown command 'BOGUS|x'.
05:47:27.223 [A] [T08] WARN  Session 14: invalid direction 'SIDEWAYS'.
05:47:27.223 [A] [T08] INFO  Chat from 14 'framing': after errors
05:47:29.029 [A] [T10] INFO  Player 14 'framing' left.
05:47:29.539 [A] [T05] INFO  Session 16 joined as 'crasher' at (19,19).
05:47:29.541 [A] [T06] WARN  Session 16: connection lost (Connection reset by peer).
05:47:29.541 [A] [T06] INFO  Player 16 'crasher' left.
```

# 6. Known limitations

- The tests and captures were run on Linux in the development environment. The same scenarios still have to be shown on the lab PCs.
- The client redraws the full screen on each update; very small terminal windows cut off the side panel.
- Power-ups, scores, the match timer (Part 2) and the second node (Part 3) are not part of this submission.

# 7. AI usage

Claude (Anthropic) was used for planning, code generation, debugging, running the tests and drafting this document, as allowed by section 7.3 of the brief. Details are in `AI_USAGE.md`. Both group members are responsible for reviewing and explaining all of the code.


# Appendix A: Protocol specification


## A.1. Transport and framing

- Transport: one TCP connection per client (`TcpListener` on the server, `TcpClient` on the client). The connection is full duplex: the client sends commands while the server pushes updates at any time.
- Encoding: UTF-8 without a byte-order mark.
- Framing: one message per line, terminated by `\n` (LF). A trailing `\r` is removed, so CRLF senders also work.
- Fields: separated by `|`. The **last field of a message may contain `|`**, so chat text needs no escaping. Names may not contain `|`.
- Maximum line length: 1,024 characters. A longer line without a terminator is treated as a protocol violation and the connection is closed. This bounds the memory one client can make the server buffer.
- Empty lines are ignored.

TCP is a byte stream and does not preserve message boundaries (Kurose and Ross, 2021). The receiver therefore never treats one `Read` as one message. `LineFramer` (`src/MiniArena.Shared/Protocol/LineFramer.cs`) appends every read to a pending buffer and emits a message only when it sees `\n`. It handles:

| Case | Example bytes in one read | Result |
|---|---|---|
| Coalesced | `MOVE|UP\nMOVE|LEFT\n` | two messages |
| Fragmented | `CHA` then `T|hi\n` | one message after the second read |
| Split UTF-8 character | `CHAT|na\xC3` then `\xAFve\n` | `CHAT|naïve` (the `Decoder` keeps the partial byte sequence) |
| Mixed | `T|hi\nMOVE|DO` | one message now, the rest buffered |

## A.2. Client to server

| Message | Meaning | Server reaction |
|---|---|---|
| `JOIN|name` | Enter the game. Name is cleaned (control characters and `|` removed, max 16 characters). | `WELCOME`, then `POS` for every player already in the game; `POS` of the new player to everyone. |
| `MOVE|UP` `MOVE|DOWN` `MOVE|LEFT` `MOVE|RIGHT` | Move one cell. Row 0 is the top, so UP decreases y. | Valid: `POS` broadcast. Outside 0–19: `ERROR:INVALID_MOVE` plus `POS` with the unchanged position to the sender only. |
| `CHAT|text` | Chat to all players. Text is cleaned (control characters removed, max 200 characters). | `CHAT|id|name|text` broadcast to all joined players, sender included. |
| `QUIT` | Leave cleanly. | Queued messages are flushed, the socket is closed, `LEFT` is broadcast. |

## A.3. Server to client

| Message | Meaning |
|---|---|
| `WELCOME|id|x|y` | Join accepted; the player's id and starting cell. |
| `POS|id|name|x|y` | Absolute position of a player. Sent on join, on every accepted move and to resynchronise after a rejected move. |
| `CHAT|id|name|text` | Chat line from player `id` (extension, see section 5). |
| `LEFT|id|name` | Player left or disconnected (extension). |
| `ITEM|itemId|x|y`, `TAKEN|itemId|playerId`, `SCORE|id|score`, `GAMEOVER|winnerName` | Reserved for Part 2 (power-ups, scoring, match timer). |
| `ERROR:SERVER_FULL` | Sent to a fifth connection, which is then closed. |
| `ERROR:INVALID_MOVE` | Move would leave the 20 × 20 grid. |
| `ERROR:ITEM_TAKEN` | Reserved for Part 2. |

Error messages use the `ERROR:CODE` form given in the brief and carry no fields.

## A.4. Connection rules

- **Player cap.** The server reserves a slot when the TCP connection is accepted, not when `JOIN` arrives. With four connections open, a fifth receives `ERROR:SERVER_FULL` and is closed immediately, even if the four have not joined yet. This avoids a race where five sockets all pass a "fewer than four players" check before any of them joins.
- **Join timeout.** A connection that has not sent a valid `JOIN` within `JoinTimeoutSeconds` (default 15, set in the node config) is closed so idle sockets cannot hold slots forever.
- **Commands before JOIN.** `MOVE` and `CHAT` before a successful join get `ERROR:NOT_JOINED`.
- **Disconnects.** A reset, an end-of-stream or a write failure removes the player and broadcasts `LEFT`. Nothing a client does can stop the server's accept loop.
- **Slow clients.** Each client has a bounded outbound queue (`OutboundQueueCapacity`, default 256). A client that stops reading until its queue is full is disconnected instead of slowing down everyone else.

## A.5. Extensions to the brief's recommended protocol

Section 6.1 of the brief allows extensions if they are documented. These were added:

| Message | Reason |
|---|---|
| `CHAT|id|name|text` (server to client) | The brief defines `CHAT|text` only in the client-to-server direction. Clients need to know who sent each line. |
| `LEFT|id|name` | Without it, other clients would keep drawing a player who has gone. |
| `ERROR:BAD_COMMAND` | Unknown command, unknown direction or empty chat. The connection stays open. |
| `ERROR:NOT_JOINED` | `MOVE` or `CHAT` sent before `JOIN`. |
| `ERROR:ALREADY_JOINED` | Second `JOIN` on the same connection. |
| `ERROR:INVALID_NAME` | Empty name after cleaning, or a name already used by a connected player (case-insensitive). Unique names are needed in Part 3, where a reconnecting player is identified by name. |

## A.6. Example session

```
C1 -> JOIN|Zain
S  -> WELCOME|1|0|0                       (to C1)
S  -> POS|1|Zain|0|0                      (to all)
C2 -> JOIN|Ammar
S  -> WELCOME|2|19|19                     (to C2)
S  -> POS|1|Zain|0|0                      (to C2: existing player)
S  -> POS|2|Ammar|19|19                   (to all)
C1 -> MOVE|RIGHT
S  -> POS|1|Zain|1|0                      (to all)
C1 -> MOVE|UP
S  -> ERROR:INVALID_MOVE                  (to C1)
S  -> POS|1|Zain|1|0                      (to C1: resync)
C2 -> CHAT|hi | still one field
S  -> CHAT|2|Ammar|hi | still one field   (to all)
C5 -> (fifth TCP connection)
S  -> ERROR:SERVER_FULL                   (to C5, then closed)
C2 -> QUIT
S  -> LEFT|2|Ammar                        (to remaining players)
```

## References (Appendix A)

Kurose, J.F. and Ross, K.W. (2021) *Computer Networking: A Top-Down Approach*. 8th edn. Hoboken, NJ: Pearson.

Microsoft Learn (2025) *System.Net.Sockets Namespace*. Available at: https://learn.microsoft.com/en-us/dotnet/api/system.net.sockets (Accessed: 25 August 2026).


## Screenshots (cloud container run, not a lab PC)

Rendered from captured terminal text of the real run; source files are named in each image footer.

![Four clients chatting (client Zain)](../../../evidence/screenshots/p1-four-clients.png)

![T1: fifth client rejected](../../../evidence/screenshots/p1-t1-fifth-rejected.png)

![Part 1 test results](../../../evidence/screenshots/p1-test-results.png)
