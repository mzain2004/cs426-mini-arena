# Mini Arena Protocol Specification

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
| `JOIN|name` | Enter the game. Name is cleaned (control characters and `|` removed, max 16 characters). | `WELCOME`, `MATCH`, then `POS` and `SCORE` for every player and `ITEM` for every power-up; `POS` and `SCORE` of the new player to everyone. |
| `MOVE|UP` `MOVE|DOWN` `MOVE|LEFT` `MOVE|RIGHT` | Move one cell. Row 0 is the top, so UP decreases y. | Valid: `POS` broadcast. Onto a power-up: also `TAKEN` and `SCORE` broadcast. Onto a cell whose power-up another player took within the claim race window: `ERROR:ITEM_TAKEN` to the mover. Outside 0–19: `ERROR:INVALID_MOVE` plus `POS` with the unchanged position to the sender only. |
| `CHAT|text` | Chat to all players. Text is cleaned (control characters removed, max 200 characters). | `CHAT|id|name|text` broadcast to all joined players, sender included. |
| `QUIT` | Leave cleanly. | Queued messages are flushed, the socket is closed, `LEFT` is broadcast. |

## 3. Server to client

| Message | Meaning |
|---|---|
| `WELCOME|id|x|y` | Join accepted; the player's id and starting cell. |
| `POS|id|name|x|y` | Absolute position of a player. Sent on join, on every accepted move and to resynchronise after a rejected move. |
| `CHAT|id|name|text` | Chat line from player `id` (extension, see section 5). |
| `LEFT|id|name` | Player left or disconnected (extension). |
| `ITEM|itemId|x|y` | A power-up is on the grid (sent on spawn and in the join snapshot). |
| `TAKEN|itemId|playerId` | The power-up was collected by that player and is gone for everyone. |
| `SCORE|id|score` | Absolute score of a player. |
| `MATCH|secondsRemaining` | A match is running and ends in this many seconds (extension). |
| `GAMEOVER|winnerName` | Match over. `GAMEOVER|DRAW` when the top score is shared. A new match starts immediately and every score is reset with `SCORE|id|0`. |
| `ERROR:SERVER_FULL` | Sent to a fifth connection, which is then closed. |
| `ERROR:INVALID_MOVE` | Move would leave the 20 × 20 grid. |
| `ERROR:ITEM_TAKEN` | The power-up the player was moving onto had just been collected by someone else. |

Error messages use the `ERROR:CODE` form given in the brief and carry no fields.

## 4. Connection rules

- **Player cap.** The server reserves a slot when the TCP connection is accepted, not when `JOIN` arrives. With four connections open, a fifth receives `ERROR:SERVER_FULL` and is closed immediately, even if the four have not joined yet. This avoids a race where five sockets all pass a "fewer than four players" check before any of them joins.
- **Join timeout.** A connection that has not sent a valid `JOIN` within `JoinTimeoutSeconds` (default 15, set in the node config) is closed so idle sockets cannot hold slots forever.
- **Event order.** Every state change is applied inside the game-state lock and numbered there. A single dispatcher task sends the resulting messages in that order, so all clients see the same sequence (for example `ITEM` always before its `TAKEN`).
- **Claim race window.** A `MOVE` cannot say which item the player wanted. A player who steps onto a cell whose power-up another player collected within `ClaimRaceWindowMs` (default 250 ms) is treated as the loser of that race and gets `ERROR:ITEM_TAKEN` once. The point always goes only to the player whose move was applied first under the lock.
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
| `ERROR:INVALID_NAME` | Empty name after cleaning, the reserved name `DRAW`, or a name already used by a connected player (case-insensitive). Unique names are needed in Part 3, where a reconnecting player is identified by name. |
| `MATCH|secondsRemaining` | Lets the client show a countdown. Sent on join and whenever a new match starts. |
| `GAMEOVER|DRAW` | The brief requires a tie to be announced as a draw; `DRAW` cannot be used as a player name, so it is unambiguous. |
| `HELLO`, `SYNCREQ`, `SNAPSHOT|...`, `STATE` (node to node) | Peer introduction, state transfer and the consistency query, see section 6. |
| Lamport timestamp inside `REPL` | The brief's `REPL|seq|node|event` has no timestamp field; the event field starts with it, see section 6.2. |
| `JOIN|name` of a player whose node died | Same message, new meaning: the surviving node hands back the player with its position and score (section 6.6). |

## 6. Node-to-node protocol (Part 3)

Two server nodes run side by side. Each holds a full replica of the game and accepts clients, so the four-player cap and every game rule apply to the system as a whole. A node's client port (default 5000 or 5001) is for players only; the peer link uses a separate **cluster port** (default 6000 or 6001), which also answers `STATE` queries. The node whose ID sorts lower dials the other; the other waits. The framing is the same as for clients (UTF-8, one message per line, `|` between fields).

### 6.1 Messages

| Message | Direction | Meaning |
|---|---|---|
| `HELLO|node|startedAtMs` | both | Sent first on a new link. The node that started later asks the other for its state. |
| `SYNCREQ` | either | "Send me your full state." Sent by the later-started node after `HELLO`, and by any node that detects a gap in the sequence numbers. |
| `SNAPSHOT|BEGIN|seq|seenFromYou|lamport|nextItemId|running|endsAtMs`, then `SNAPSHOT|PLAYER|id|name|x|y|score|owner|joinStamp` and `SNAPSHOT|ITEM|id|x|y` lines, then `SNAPSHOT|END` | reply to `SYNCREQ` | Full state transfer. `seq` is the sender's replication sequence number, `seenFromYou` the highest sequence number of the receiver's it has applied. |
| `REPL|seq|node|lamport|KIND|fields` | both | One replicated change (6.2). |
| `CLAIM|itemId|playerId|ts` | both | "My player wants to collect this power-up; `ts` is my Lamport time." |
| `ACK|itemId` / `NACK|itemId` | both | Answer to `CLAIM`. |
| `HB|node` | both | Heartbeat, once per `HeartbeatIntervalMs` (default 1000 ms). |
| `STATE` (client of the cluster port) | to a node | Reply: `STATE|node|hash|players|items|playerList|itemList|peerPhase|replSeq|lamport`. `hash` is the first 16 hex digits of SHA-256 over the players (id, name, position, score) and the power-ups (id, position), so two nodes show the same hash exactly when their game state is identical. |

### 6.2 Replicated events

`REPL|seq|node|lamport|KIND|fields`. `seq` increases by one for every event the sending node originates; `lamport` is the node's Lamport clock when it applied the change.

| KIND | Fields | Change |
|---|---|---|
| `PJOIN` | `id|name|x|y|score|owner|joinStamp` | player joined |
| `PLEAVE` | `id|name` | player left |
| `PMOVE` | `id|x|y` | accepted move |
| `ISPAWN` | `id|x|y` | power-up spawned |
| `ITAKE` | `itemId|playerId` | power-up collected (after the claim handshake) |
| `SCORE` | `id|score` | absolute score |
| `MSTART` | `endsAtUnixMs` | match started |
| `MEND` | `result` | match ended (winner name or `DRAW`) |
| `CHAT` | `id|name|text` | chat line (text is the last field) |

The receiver ignores an event whose `seq` is not above the last one applied from that node (duplicate detection), applies the next one, and on a gap asks for a snapshot. Applying an event publishes it to the node's own clients but never forwards it again.

### 6.3 Claim handshake

1. A player moves onto a power-up. Under the game lock the node records a pending claim with timestamp `ts = ++lamport`; nothing is sent to clients and the power-up stays on the grid. Other local players reaching it meanwhile get `ERROR:ITEM_TAKEN`. The lock is then released and `CLAIM|item|player|ts` is queued to the peer; the move handler is not blocked, other players keep playing.
2. The peer decides under its own lock:
   - item no longer on its grid: `NACK`;
   - its own claim for the same item is pending: the claim with the **lower Lamport timestamp wins; equal timestamps: the lower node ID wins**. If the peer's own claim wins it sends `NACK` and keeps its claim; otherwise it cancels its claim (its player gets `ERROR:ITEM_TAKEN`) and sends `ACK`;
   - otherwise it reserves the item for the claimant (for twice the claim timeout) and sends `ACK`.
3. `ACK`: the claimant removes the item, adds one point, and replicates `ITAKE` and `SCORE`; clients then see `TAKEN` and `SCORE`. `NACK`: the pending claim is dropped, the player gets `ERROR:ITEM_TAKEN`, and no client was ever told about the claim, so nothing has to be undone for them.
4. No answer within `ClaimTimeoutMs` (default 500 ms) while the link is still up: treated as `NACK` (consistency before availability). If the peer is declared failed, the claim is awarded because this node now continues alone.

Both nodes compare the same two (timestamp, node) pairs, so they always reach the same verdict; one claim is accepted and the other rolled back.

### 6.4 Failure detection

Every `HeartbeatIntervalMs` each node sends `HB` and checks whether any `HB` arrived since the previous check. After `HeartbeatMissLimit` (default 3) consecutive empty intervals the link is closed and the peer counts as failed. A closed or reset connection is treated as failure immediately. When the peer is failed the node:

- continues alone and logs it; claims are awarded without a handshake;
- adopts the peer's players as **orphans**, kept for `OrphanGraceSeconds` (default 15) so their clients can come back;
- becomes the authority (spawns power-ups, ends matches) if it was not already.

If no peer ever connects within `HeartbeatMissLimit` intervals after start-up, the peer is also treated as down.

### 6.5 Roles, restart and resynchronisation

`PrimaryNodeId` names the configured primary. Only the **authority** node spawns power-ups and ends matches (so two nodes never spawn different items); the authority is the configured primary, or the survivor while its peer is down. Item IDs and player IDs cannot clash: items come from the authority's counter, players from interleaved sequences (1, 3, 5, ... and 2, 4, 6, ...).

When a link is established the node that started later requests a snapshot and replaces its state with the other's. This is the state transfer for a restarted node. It also resolves a healed partition, in a crude way: the older node's state wins (see `two-node-limitations.md`). Local clients of a node that loads a snapshot are disconnected and reconnect (6.6).

Two nodes can accept a join at the same moment and together exceed four players or use one name. After replication both nodes see the same set and remove the same player: the one with the later (join Lamport time, owner node ID, player ID). The owner sends that client `ERROR:SERVER_FULL` or `ERROR:INVALID_NAME` and closes the connection.

### 6.6 Client reconnection

The client config lists both nodes. When its connection is lost the client tries the other node first, then alternates every 250 ms for `ReconnectSeconds` (default 5), sending `JOIN|name` each time. A node that holds an orphan with that name returns `WELCOME|id|x|y` with the old id and position, followed by the usual snapshot including the old `SCORE`. A name still held by a node believed alive gets `ERROR:INVALID_NAME`, so the client simply retries.

## 7. Example session

```
C1 -> JOIN|Zain
S  -> WELCOME|1|0|0                       (to C1)
S  -> MATCH|120                           (to C1)
S  -> POS|1|Zain|0|0, SCORE|1|0           (to C1: snapshot)
S  -> ITEM|1|5|7 ... ITEM|6|12|3          (to C1: snapshot)
S  -> POS|1|Zain|0|0, SCORE|1|0           (to all)
C2 -> JOIN|Ammar
S  -> WELCOME|2|19|19 ... snapshot        (to C2)
S  -> POS|2|Ammar|19|19, SCORE|2|0        (to all)
C1 -> MOVE|RIGHT
S  -> POS|1|Zain|1|0                      (to all)
C1 -> MOVE|UP
S  -> ERROR:INVALID_MOVE                  (to C1)
S  -> POS|1|Zain|1|0                      (to C1: resync)
(Zain and Ammar step onto item 3 at the same moment; Zain's move is applied first)
S  -> POS|1|Zain|6|4                      (to all)
S  -> TAKEN|3|1, SCORE|1|1                (to all)
S  -> POS|2|Ammar|6|4                     (to all)
S  -> ERROR:ITEM_TAKEN                    (to C2)
S  -> ITEM|7|14|9                         (to all, within 2 s)
(match timer expires)
S  -> GAMEOVER|Zain                       (to all)
S  -> SCORE|1|0, SCORE|2|0, MATCH|120     (to all)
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
