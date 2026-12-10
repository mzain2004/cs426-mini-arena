# Mini Arena Protocol Specification (Part 1)

CS426 Parallel and Distributed Computing, Fall 2026
Muhammad Zain (242863) and Ammar Bhatti (243641)

## 1. Transport and framing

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

## 2. Client to server

| Message | Meaning | Server reaction |
|---|---|---|
| `JOIN|name` | Enter the game. Name is cleaned (control characters and `|` removed, max 16 characters). | `WELCOME`, then `POS` for every player already in the game; `POS` of the new player to everyone. |
| `MOVE|UP` `MOVE|DOWN` `MOVE|LEFT` `MOVE|RIGHT` | Move one cell. Row 0 is the top, so UP decreases y. | Valid: `POS` broadcast. Outside 0–19: `ERROR:INVALID_MOVE` plus `POS` with the unchanged position to the sender only. |
| `CHAT|text` | Chat to all players. Text is cleaned (control characters removed, max 200 characters). | `CHAT|id|name|text` broadcast to all joined players, sender included. |
| `QUIT` | Leave cleanly. | Queued messages are flushed, the socket is closed, `LEFT` is broadcast. |

## 3. Server to client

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

## 4. Connection rules

- **Player cap.** The server reserves a slot when the TCP connection is accepted, not when `JOIN` arrives. With four connections open, a fifth receives `ERROR:SERVER_FULL` and is closed immediately, even if the four have not joined yet. This avoids a race where five sockets all pass a "fewer than four players" check before any of them joins.
- **Join timeout.** A connection that has not sent a valid `JOIN` within `JoinTimeoutSeconds` (default 15, set in the node config) is closed so idle sockets cannot hold slots forever.
- **Commands before JOIN.** `MOVE` and `CHAT` before a successful join get `ERROR:NOT_JOINED`.
- **Disconnects.** A reset, an end-of-stream or a write failure removes the player and broadcasts `LEFT`. Nothing a client does can stop the server's accept loop.
- **Slow clients.** Each client has a bounded outbound queue (`OutboundQueueCapacity`, default 256). A client that stops reading until its queue is full is disconnected instead of slowing down everyone else.

## 5. Extensions to the brief's recommended protocol

Section 6.1 of the brief allows extensions if they are documented. These were added:

| Message | Reason |
|---|---|
| `CHAT|id|name|text` (server to client) | The brief defines `CHAT|text` only in the client-to-server direction. Clients need to know who sent each line. |
| `LEFT|id|name` | Without it, other clients would keep drawing a player who has gone. |
| `ERROR:BAD_COMMAND` | Unknown command, unknown direction or empty chat. The connection stays open. |
| `ERROR:NOT_JOINED` | `MOVE` or `CHAT` sent before `JOIN`. |
| `ERROR:ALREADY_JOINED` | Second `JOIN` on the same connection. |
| `ERROR:INVALID_NAME` | Empty name after cleaning, or a name already used by a connected player (case-insensitive). Unique names are needed in Part 3, where a reconnecting player is identified by name. |

## 6. Example session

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

## References

Kurose, J.F. and Ross, K.W. (2021) *Computer Networking: A Top-Down Approach*. 8th edn. Hoboken, NJ: Pearson.

Microsoft Learn (2025) *System.Net.Sockets Namespace*. Available at: https://learn.microsoft.com/en-us/dotnet/api/system.net.sockets (Accessed: 25 August 2026).
