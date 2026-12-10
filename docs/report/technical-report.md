---
title: "Mini Arena: A Multi-Client 2D Grid Game with Parallel and Distributed Concepts in C#"
subtitle: "CS426 Parallel and Distributed Computing, Fall 2026 – Project I – Technical Report"
author: "Muhammad Zain (242863) and Ammar Bhatti (243641)"
date: "December 2026"
---

# 1. Introduction and Requirements

Mini Arena is a console game in which up to four players move on a 20 × 20 grid, collect power-ups worth one point each, chat, and compete over a 120-second match. The coursework asks for more than the game. It asks for a server that stays responsive with several clients, shared state that cannot be corrupted by concurrent updates, and two server nodes that keep one consistent view of the game and survive the loss of one node. The controlling specification is the project brief (PDC Project I, revised). The system is written in C# on .NET 8 with only the standard library: TCP sockets, `System.Threading`, tasks and channels. No game engine, networking framework or database is used.

The requirements that shaped the design are:

- **Game rules.** 20 × 20 grid; at most four players across the whole system, with a fifth receiving `ERROR:SERVER_FULL`; five to six active power-ups, replaced within two seconds; each power-up scores once; highest score wins, equal scores draw.
- **Authority.** The server decides positions, scores and collection. Clients only send commands.
- **Protocol.** UTF-8, newline-terminated, `|`-separated lines over TCP, with the specified client, server and server-to-server messages. TCP is a byte stream, so framing must cope with coalesced, split and malformed input.
- **Concurrency.** Many clients served without blocking, a private lock around shared state, atomic operations such as `TryMove` and `TryClaimItem`, and no network I/O while the lock is held.
- **Distribution.** Two configurable nodes, replication of every accepted change with sequence numbers and Lamport timestamps, a CLAIM/ACK/NACK handshake with a 500 ms timeout, deterministic tie-breaking, heartbeats with failure detection after three misses, and client reconnection to the other node within five seconds with name, position and score preserved.
- **Evidence.** Eight mandatory tests (T1–T8), each with recorded results.

The work was done in three lab parts: networking (Part 1), game synchronisation (Part 2) and replication and failover (Part 3). Muhammad Zain did the development, with AI assistance that is declared in `AI_USAGE.md`. Ammar Bhatti co-presents the project and takes part in the viva. Section 7 and `CONTRIBUTIONS.md` state this division plainly.

# 2. Design

## 2.1 Architecture

The solution has four projects. `MiniArena.Server` is the authoritative node. `MiniArena.Client` is the interactive console client. `MiniArena.Shared` holds what both sides must agree on: framing, message types and builders, and the fixed game rules. `MiniArena.TestHarness` runs scripted raw-socket clients against live servers. Keeping the protocol in the shared library means client, server and tests exercise the same framing code.

Each of the two server nodes holds a full replica of the game and accepts clients. Nodes talk to each other on a separate cluster port, so the same node can serve game clients on 5000 or 5001 and its peer on 6000 or 6001.

```
 Client(s) --TCP 5000--> [ Node A ] <==cluster TCP 6000/6001==> [ Node B ] <--TCP 5001-- Client(s)
                         GameState                              GameState
                         (one lock)   REPL / CLAIM / ACK /      (one lock)
                         dispatcher   NACK / HB / SNAPSHOT      dispatcher
```

## 2.2 Server architecture comparison

Coulouris et al. (2012) describe the usual ways a server can handle many clients. An **iterative** server serves one client until it disconnects. It has no shared-state problems, but while one player is connected a second cannot join, which is exactly the failure in the brief's scenario. A **thread-per-client** server removes that problem, but holds one blocked OS thread per mostly idle client, shares state across threads, and makes clean cancellation harder because reads block. An **asynchronous** server awaits `AcceptTcpClientAsync` and `ReadAsync`, so an idle client holds no thread, continuations run on pool threads, and a `CancellationToken` stops every pending operation (Albahari, 2022; Skeet, 2019). Shared state still needs locking.

| Criterion | Iterative | Thread-per-client | Asynchronous |
|---|---|---|---|
| Several players at once | No | Yes | Yes |
| Threads held by idle clients | n/a | 1 per client | None |
| Shared-state locking needed | No | Yes | Yes |
| Cancellation and shutdown | Simple | Awkward | Built in |

The asynchronous design was selected. `ArenaServer.RunAsync` awaits the accept and starts each connection as its own task, so a slow client cannot delay the accept loop. Test `P1-nonblocking` showed a second client completing its join in under 5 ms while another connection sat idle.

## 2.3 Concurrency design

Each client has a reader task, which parses lines in order, and a writer task, which drains a bounded `Channel<string>` outbox. Only one task ever writes to a given stream, a broadcast only queues a string and never waits on another client's I/O, and a client that stops reading fills its queue and is disconnected. `GameState` publishes numbered events to a channel; one dispatcher task turns them into protocol lines for clients and into replication messages for the peer. A 100 ms timer task drives respawns and match end. Shared data is guarded by one private lock, described in Chapter 4.

## 2.4 Protocol

The protocol follows the brief's recommended format, with the full specification in `docs/protocol/protocol-specification.md`. Documented extensions are `CHAT|id|name|text`, `LEFT|id|name` and extra error codes (`BAD_COMMAND`, `INVALID_NAME` and similar) for malformed input. Between nodes, `REPL|seq|node|lamport|KIND|fields` carries each change (kinds for join, leave, move, spawn, take, score, match start and end, chat). `CLAIM|item|player|ts`, `ACK|item`, `NACK|item` and `HB|node` are as specified. Four additions support recovery: `HELLO|node|startedAt`, `SYNCREQ`, `SNAPSHOT|…` for state transfer, and `STATE|…` on the cluster port, which returns a state hash for consistency checks.

## 2.5 Configuration

Node ID, ports, peer address, cluster ports, primary node, heartbeat interval, miss limit, claim timeout, orphan grace, match length and queue sizes come from `config/node-a.json` and `config/node-b.json`, with command-line overrides. The client reads `config/client.json`, including an ordered list of servers and `ReconnectSeconds` (5). Nothing essential is hard-coded.

# 3. Implementation

## 3.1 Solution and coding standards

The solution targets .NET 8, enables nullable reference types and treats every compiler warning as an error, so the build stays at zero warnings. Classes are `sealed` unless meant for extension, fields are private, and comments are reserved for lock invariants, event ordering and race windows. Consistent standards ease review and reduce defects in a team (Popic, 2018).

## 3.2 Sockets and framing

`ArenaServer` opens a `TcpListener` and loops on `AcceptTcpClientAsync(token)`. `LineConnection` sets `NoDelay`, reads into a 4 KB buffer and passes each chunk to `LineFramer`. The framer decodes with a stateful UTF-8 `Decoder`, so a character split between two reads is joined correctly, and yields a message only on `\n`. A line over 1,024 characters raises `ProtocolException` and the session is closed so a bad client cannot make the server buffer without limit. Chat text is sanitised so delimiters and newlines cannot break the framing of other messages (Kurose and Ross, 2021). `IOException` and cancellation end a session quietly, and a `finally` block always removes the player and disposes the connection.

## 3.3 Game state

`GameState` holds players, power-ups, respawn deadlines, pending claims and the match end time. Public operations `AddPlayer`, `RemovePlayer`, `TryMove`, `TryClaimItem`, `SpawnItem`, `Tick` and `GetSnapshot` are each one critical section. `TryMove` rejects cells outside 0–19 and checks for a power-up in the same step. The first `Tick` fills the grid to six power-ups; a collection schedules a respawn after 1,000 ms (configuration refuses 2,000 ms or more), and the count is never allowed above six. A match starts when the first player joins, lasts 120 seconds, publishes `GAMEOVER` with the single leader or `DRAW`, then resets scores.

## 3.4 Client

`GameClient` sends `JOIN`, waits for `WELCOME` or an error, then runs a receive task and an input task polling `Console.KeyAvailable` every 15 ms. `GameView` is guarded by its own lock; `ConsoleRenderer` draws the grid, player list with scores and countdown. If the connection drops, a reconnect loop built on `FailoverConnector` rotates through the configured servers every 250 ms for up to five seconds and re-sends `JOIN|name`.

## 3.5 Replication and failover

`PeerNode` owns the link to the other node. The node with the lower ID dials; the other accepts. Each node numbers its own events with a replication sequence and stamps a Lamport timestamp; `ReplicationCodec` encodes and decodes `REPL` lines. Player IDs are interleaved (node A uses 1, 3, 5…, node B 2, 4, 6…) so the nodes never allocate the same ID. The heartbeat task sends `HB` each second and counts consecutive silent intervals; three, or a closed socket, mark the peer failed. The survivor becomes authority for spawning and match end and keeps the dead node's players as orphans for 15 seconds, so a reconnecting client with the same name resumes the same ID, position and score. A restarted node receives a `SNAPSHOT` of the survivor's state.

## 3.6 Test harness

The harness drives real sockets and records what clients observed. `scripts/run-part1-tests.sh`, `run-part2-tests.sh` and `run-part3-tests.sh` start the servers, run the suites and write logs and result tables to `evidence/part-N/`. For T7 a `--peer-delay-ms` option holds back peer lines so that both claims are certain to overlap; it is a test aid and is off by default.

# 4. Synchronization and Distributed Consensus

## 4.1 Shared-memory synchronization

Each client's reader task runs on a pool thread in parallel with the others and with the timer. Without coordination, two threads could both find a power-up on a cell, both remove it and both add a point.

**One lock, one owner.** All game data is guarded by one private object, `_gate`. Every public method takes it once and completes its check-and-update inside. Locking on a private object rather than `this` or a type keeps outside code from taking the same lock (Microsoft Learn, 2024). One lock for the game is simpler than many fine-grained ones, and the sections are short. In T5 the average move round trip with four clients was well under a millisecond.

**Atomic check-then-act.** "Is the item still there?" and "remove it and score" must be one step. `_items.Remove(itemId, out item)` checks and removes together and the score is raised before the lock is released. `TryMove` calls it while holding the lock, so moving and collecting is atomic and of any number of simultaneous claims exactly one succeeds. A player who loses by a hair receives `ERROR:ITEM_TAKEN`, using a 250 ms record of recently collected cells.

**No network I/O under the lock.** `GameState` knows nothing about sockets. It writes numbered events to an unbounded channel while holding the lock, and one dispatcher task reads them. Clients therefore see changes in the order they happened, never a `TAKEN` before its `ITEM`, and a slow client cannot delay the lock. A deadlock needs two locks taken in opposite orders; the only other synchronisation touched under `_gate` is the channel's internal lock, which never calls back out.

## 4.2 Replication and Lamport clocks

A change made on one node is applied locally and sent to the other as `REPL`. The receiver ignores any sequence number it has already applied, applies the next in order, and sends `SYNCREQ` for a full snapshot if it detects a gap. Ordering between nodes uses logical clocks. Lamport (1978) showed that events can be ordered without synchronised physical clocks if each node increments a counter per local event and, on receipt, sets it to the larger of its own value and the message's value, plus one. Concurrent events may get any relative order, so a tie rule is needed.

## 4.3 Claim handshake and tie-breaking

The one decision that cannot be made locally is who gets a power-up when both nodes' players reach it together. A node that sees a player step on an item does not award the point at once. It records a pending claim stamped with its clock and sends `CLAIM`. The peer answers `ACK` if the item is free and `NACK` if it is already taken. If it has its own pending claim for the same item it compares the pairs (timestamp, node ID): the **lower timestamp wins**, and on equal timestamps the **lower node ID wins**. Both nodes evaluate the same pairs, so exactly one claim stands. No client was told about the abandoned claim, so rollback means discarding the pending record, and the loser's player receives `ERROR:ITEM_TAKEN`. After 500 ms without an answer the claim is treated as refused while the peer is alive, and awarded locally if the peer is down. This favours identical replicas over availability.

## 4.4 Failure detection and recovery

Heartbeats run once per second. Three consecutive silent intervals, or a closed connection, mark the peer failed (van Steen and Tanenbaum, 2017, discuss timeout-based failure detection; the exact chapter must be checked before page citation). The survivor continues alone. Clients reconnect to it and resume. When the failed node restarts it asks for a snapshot, so both replicas converge again.

## 4.5 Limits

This is a simplified two-node protocol for the coursework, not a general consensus algorithm such as Paxos or Raft (Ongaro and Ousterhout, 2014). With two nodes a crashed peer and a broken link look identical, so a partition leaves two nodes that each believe they are the only survivor (split brain). When the link returns, the implementation keeps the state of the node that started earlier, which can discard legitimate points. Deciding properly needs a majority, so a third node or external witness. Reconnection matches players by name only and has no authentication. These limits are in `docs/protocol/two-node-limitations.md`.

# 5. Test Plan and Results

All runs described here were executed on 10 December 2026 on Linux (Ubuntu 24.04, .NET SDK 8.0.134) with servers and clients on one machine over 127.0.0.1. They have not yet been repeated on the lab computers. Raw logs, result tables and terminal captures are under `evidence/`.

| ID | Scenario | Result | Key measurement |
|---|---|---|---|
| T1 | Fifth client rejected | PASS | `ERROR:SERVER_FULL`, socket closed, four players unaffected |
| T2 | Coalesced and fragmented messages | PASS | six chats exactly once in order; two `BAD_COMMAND`; connection kept |
| T3 | Out-of-bounds move | PASS | `ERROR:INVALID_MOVE` at all four edges, position unchanged |
| T4 | Simultaneous claim ×100 | PASS | exactly one winner every round, in-process and over TCP |
| T5 | Four clients for 60 s | PASS | 4,568 moves in the regression run; items stayed 5–6; no deadlock |
| T6 | Primary and backup match | PASS | state hash 681474D42A8382D0 on both nodes; scores total 99 |
| T7 | Simultaneous claim at both nodes | PASS | 40 rounds, one point and one `ITEM_TAKEN` each; A won 6, B won 34 |
| T8 | Kill primary, reconnect | PASS | both clients on backup in 580 ms, name, position and score unchanged |
| X1 | Extension: simultaneous joins | PASS | fifth player evicted with `SERVER_FULL`; duplicate name refused |

**T4.** Two, then four threads released together by a spin barrier called `TryClaimItem` on one item for 100 rounds; each round had one winner and wins were spread (for example 51/49). Over TCP, two clients stepped onto one power-up from opposite sides for 100 rounds with one `TAKEN`, one point and one `ITEM_TAKEN` per round.

**T7.** An in-process table first checked the rule: timestamps A=13, B=201 give A; A=201, B=12 give B; 501 and 501 give A (lower node ID). Then 40 rounds over TCP, with a 150 ms delay on the peer link so claims always crossed. Both outcomes occurred because odd rounds raised A's clock first. Both nodes logged 43 identical conflict decisions and had equal state hashes.

**T8.** Node A was killed with SIGKILL while two clients played. Both reconnected to B in 580 ms (limit 5,000 ms) with unchanged IDs, positions and scores (26 and 24), and could move. B then showed three players, six items and the peer as down. A was restarted, received a state transfer, and the hash comparison reported identical state. A separate run froze node A with SIGSTOP; node B logged missed heartbeats 1/3, 2/3 and 3/3 and declared the peer failed about 2.7 s later.

**Regression.** After the Part 3 changes, the Part 1 suite passed 8 of 8 and the Part 2 suite 12 of 12 plus the full-match test, run in standalone mode.


**Screenshots.** Figures are rendered from text captured in the cloud development container (not a lab PC); sources are named in each image.

![Figure 1: T1, fifth client rejected.](../../evidence/screenshots/p1-t1-fifth-rejected.png){width=85%}

![Figure 2: T3, move rejected at the grid edge.](../../evidence/screenshots/p2-t3-invalid-move.png){width=85%}

![Figure 3: T8, client before node A is killed.](../../evidence/screenshots/p3-before-kill.png){width=85%}

![Figure 4: T8, same client on node B after failover.](../../evidence/screenshots/p3-after-failover.png){width=85%}

![Figure 5: T6, state comparison of both nodes.](../../evidence/screenshots/p3-state-compare.png){width=85%}

**Defects found during testing** and fixed: a test harness double-dispose in T8, early scoring checks in T7 that ran before delayed handshakes finished, and a leaked process in a script. No failing test is hidden.

# 6. User Feedback and Evaluation

**Disclosure.** No external users could be recruited, so this chapter contains no user responses, no respondent names and no ratings from users. It is a self-evaluation by the developer and a heuristic usability review, both based on the executed tests and on the behaviour of the console client in the captured runs. The questionnaire prepared for real users is kept in Appendix A and was not administered. If real sessions are held later, their results belong in `docs/feedback/feedback-results.md` and in this chapter, labelled as user data.

## 6.1 Self-evaluation against the requirements

| Requirement | Evidence | Assessment |
|---|---|---|
| Four-player cap across the system | T1; X1 for simultaneous joins on both nodes | Met; the fifth-player case across two nodes needs an eviction rule that is an extension |
| Framing of coalesced and fragmented input | T2 | Met |
| Server-authoritative moves and bounds | T3 | Met |
| One winner per power-up, no double scoring | T4 (100 rounds, in-process and TCP) | Met |
| Stable under load, item limit | T5: 4,568 moves in 60 s, items 5–6 | Met on loopback only |
| Replica consistency | T6: equal state hash on both nodes | Met |
| Deterministic conflict resolution | T7: 40 rounds, both outcomes seen, equal hashes | Met |
| Failover within 5 s with state kept | T8: 580 ms, scores unchanged | Met for kill of one node |
| Failure detection by three missed heartbeats | SIGSTOP run: declared after 3/3 misses | Met |
| Measured on realistic networks or machines | not done | **Not met**: single machine, no added latency or packet loss |
| Evaluation by users | not done | **Not met** |

## 6.2 Heuristic usability review

The console client was reviewed against Nielsen's usability heuristics by the developer, using the captured screens in `evidence/`. This is an expert review by the person who built the system, so it is likely to miss problems a new user would find.

- **Visibility of system status.** The header shows the server being used, the time left, the player's own position and score, and a log of recent events. After failover it prints "Server closed the connection. Trying the other node…" and "Reconnected … as the same player". This is a strength.
- **Match to the real world and clarity.** Players are shown by initial, power-ups by `*`, and the player list gives IDs, positions and scores. Two players whose names start with the same letter look identical on the grid, which is a weakness.
- **Error prevention and recovery.** Illegal moves are refused by the server and explained ("Move rejected: edge of the arena"). A full server and a duplicate name give clear messages. There is no confirmation before quitting, which is acceptable for a game.
- **Consistency.** Controls are the arrow keys, Enter for chat and Esc to quit, shown on screen.
- **Efficiency and responsiveness.** Key presses are sent immediately and the server round trip was under a millisecond on loopback. Over a real network the console redraws only when the server's `POS` returns, so latency would be visible. This was not measured.
- **Accessibility and presentation.** Console text only, no colour-independent cues beyond letters, no sound, no resizing of the grid. The brief gives no marks for a graphical interface.

## 6.3 Limits of this evaluation

The review cannot show how fast or confusing the game feels to someone new, whether chat is used, or how players perceive a failover. The measured numbers come from one machine over loopback. The three main gaps are real-network testing, real users and testing on the lab computers.

# 7. Conclusion and References

## 7.1 Conclusion

Mini Arena meets the brief's functional requirements in a working two-node system. An asynchronous server with a single game lock and an ordered event channel avoids duplicate scoring and never performs I/O under the lock. Sequence numbers, Lamport timestamps and a claim handshake with a deterministic tie-break keep the two replicas equal, and heartbeat-based failure detection let clients move to the survivor in 580 ms in the test. The main weakness is inherent in two nodes: a partition cannot be told apart from a crash, so split brain is possible and is resolved crudely. Remaining work is to repeat the tests on the lab machines, collect real user feedback and keep the contribution record honest. About AI use: the development was done with an AI coding assistant (Claude); the students are responsible for reviewing, understanding and being able to explain every component, as set out in `AI_USAGE.md`.

## 7.2 References

Albahari, J. (2022) *C# 10 in a Nutshell: The Definitive Reference*. Sebastopol, CA: O'Reilly Media.

Coulouris, G., Dollimore, J., Kindberg, T. and Blair, G. (2012) *Distributed Systems: Concepts and Design*. 5th edn. Boston: Addison-Wesley.

Kurose, J.F. and Ross, K.W. (2021) *Computer Networking: A Top-Down Approach*. 8th edn. Hoboken, NJ: Pearson.

Lamport, L. (1978) 'Time, clocks, and the ordering of events in a distributed system', *Communications of the ACM*, 21(7), pp. 558–565.

Microsoft Learn (2024) *Managed threading best practices*. Available at: https://learn.microsoft.com/en-us/dotnet/standard/threading/managed-threading-best-practices (Accessed: 25 August 2026).

Ongaro, D. and Ousterhout, J. (2014) 'In search of an understandable consensus algorithm', in *Proceedings of the 2014 USENIX Annual Technical Conference*. Philadelphia, PA, 19–20 June. Berkeley, CA: USENIX Association, pp. 305–319.

Popic, S. (2018) 'The benefits of the coding standards enforcement and its influence on the developers', *26th Telecommunications Forum (TELFOR)*. Belgrade, 20–21 November. IEEE.

Skeet, J. (2019) *C# in Depth*. 4th edn. Shelter Island, NY: Manning Publications.

van Steen, M. and Tanenbaum, A.S. (2017) *Distributed Systems*. 3rd edn, version 3.01. Available at: https://www.distributed-systems.net/index.php/books/ds3/ (Accessed: 10 December 2026).

# Appendix A: User questionnaire (prepared, not administered)

Group: Muhammad Zain (242863), Ammar Bhatti (243641). CS426, Fall 2026.

Instructions for the person running the session: let the tester play one full match (about 2 minutes) with at least one other player, using two server nodes. Do not coach them. Record answers as given. In one session, kill the primary node during play and ask question 9.

Tester code (no real names needed): ______   Date: ______   Role (student / other): ______

Rate 1 (very poor) to 5 (excellent).

1. How easy was it to start the client and join? ___
2. How responsive was movement with the arrow keys? ___
3. How clear was the display (grid, player list, scores, countdown)? ___
4. How easy was it to see what other players were doing? ___
5. How useful was chat? ___
6. How fair did power-up collection feel? ___
7. How consistent did the game look compared with the other player's screen? ___
8. How clear were the error messages (server full, invalid move, item taken)? ___
9. (Failover session only) Was the interruption when the primary was killed noticeable? Yes / No. How long did it feel? ___ seconds. Did your score and position stay the same? Yes / No
10. Overall satisfaction? ___

Free comments: what was confusing, what broke, what would you change?

______________________________________________

