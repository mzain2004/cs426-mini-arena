# Test Plan and Results

The plan covers the eight mandatory tests from section 9.1 of the brief (T1–T8) plus supporting Part 1 tests. Automated tests live in `tests/MiniArena.TestHarness` and run against a live server over real TCP sockets. Results are only recorded here after an actual run; anything not yet executed is marked NOT RUN.

Run the Part 1 suite with `scripts/run-part1-tests.sh`, the Part 2 suites (which also re-run Part 1) with `scripts/run-part2-tests.sh` (`.ps1` versions for Windows), and the Part 3 two-node tests with `scripts/run-part3-tests.sh` (bash only; it starts both nodes itself). Each run rewrites the result tables and logs under `evidence/part-N/`. Parts 1 and 2 run the server with `--standalone true`, so they also prove the single-node behaviour still works after the Part 3 changes.

## Summary

| ID | Scenario | Part | Status | Evidence |
|---|---|---|---|---|
| T1 | 5th client tries to connect | 1 | PASS (10 Dec 2026) | `evidence/part-1/test-results.md`, `terminal-captures/b-fifth-client-rejected.txt` |
| T2 | Commands coalesced in one write, one command split in two | 1 | PASS (10 Dec 2026) | `evidence/part-1/test-results.md` (T2, T2-unit), `server-test-run.log` |
| T3 | Move outside the 20 × 20 grid | 2 | PASS (10 Dec 2026) | `evidence/part-2/test-results-main.md`, `terminal-captures/b-invalid-move-Zain.txt` |
| T4 | Two players claim one power-up at the same tick, 100 times | 2 | PASS (10 Dec 2026), in-process and over TCP | `evidence/part-2/test-results-main.md`, `server-main.log` |
| T5 | 4 active clients for 60 s, power-ups never above 6 | 2 | PASS (10 Dec 2026) | `evidence/part-2/test-results-main.md` |
| T6 | Backup state identical to primary | 3 | PASS (10 Dec 2026) | `evidence/part-3/test-results-consistency.md`, `state-compare-after-t6.txt` |
| T7 | Same item claimed at both nodes | 3 | PASS (10 Dec 2026), 40 rounds over TCP plus the in-process tie-break table | `evidence/part-3/test-results-claimrace.md`, `test-results-consistency.md` (T7-unit), `server-a-claimrace.log`, `server-b-claimrace.log` |
| T8 | Kill primary, clients reconnect to backup within 5 s | 3 | PASS (10 Dec 2026): 580 ms | `evidence/part-3/test-results-failover.md`, `server-b-failover.log`, `terminal-captures/` |
| X1 | Extension: simultaneous joins at both nodes (fifth player, same name) | 3 | PASS (10 Dec 2026) | `evidence/part-3/test-results-claimrace.md` |

Regression after the Part 3 changes (10 Dec 2026, standalone mode): Part 1 8/8 PASS, Part 2 12/12 PASS plus P2-match PASS (re-run output in `/tmp` only; `evidence/part-1` and `evidence/part-2` are the original runs).

All runs so far were on Linux (Ubuntu 24.04, .NET SDK 8.0.134) in the development container, server and clients on 127.0.0.1. They still need to be repeated on the lab machines for the demo.

## Detailed records

### T1 – Fifth client rejected

- **Objective:** enforce the 4-player cap without disturbing connected players.
- **Setup:** node A on port 5000; four harness clients joined (`alice`, `bilal`, `chen`, `dana`).
- **Procedure:** open a fifth TCP connection and send `JOIN|fifth`; read its first reply; wait for the server to close it; then `alice` sends a chat and all four must receive it.
- **Expected:** fifth client gets exactly `ERROR:SERVER_FULL`, its socket is closed by the server, the other four keep working.
- **Actual:** fifth client received `ERROR:SERVER_FULL` and the server closed it; all four players received the follow-up chat. Server log line: `WARN Rejected 127.0.0.1:…: server full.` The interactive client shows `Server is full (4 players). Try again later.`
- **Result:** PASS.
- **Notes:** the slot is reserved at TCP accept time, so the cap also holds when connections arrive before anyone has joined.

### T2 – Coalesced and fragmented messages

- **Objective:** prove the server never assumes one `Read` is one message.
- **Setup:** node A; one observer client joined; one sender connected.
- **Procedure:** the sender (with `NoDelay` set) writes:
  1. `JOIN|framing\nCHAT|one\nCHAT|two\nCHAT|three\n` in a single write;
  2. `CHAT|split|across reads\n` in three writes 250 ms apart (`CHA`, `T|split|acr`, `oss reads\n`);
  3. `CHAT|naïve\n` split between the two bytes of `ï`, 250 ms apart;
  4. `BOGUS|x\nMOVE|SIDEWAYS\nCHAT|after errors\n` in one write.
  The observer records every chat it receives for 1.5 s.
- **Expected:** observer receives exactly six chats, once each, in order: `one`, `two`, `three`, `split|across reads`, `naïve`, `after errors`. The sender receives two `ERROR:BAD_COMMAND` replies and stays connected. No crash.
- **Actual:** exactly those six chats, in order, once each; two `ERROR:BAD_COMMAND`; connection kept.
- **Result:** PASS. The offline `T2-unit` test also passed (two messages in one buffer, a message split over two buffers, a UTF-8 string fed one byte at a time, CRLF, empty lines, overlong line rejected).

### T3 – Out-of-bounds movement

- **Objective:** the server rejects moves that leave the 20 × 20 grid and puts the client back on its last legal cell.
- **Setup:** node A; one client `edgewalker` at a random spawn cell.
- **Procedure:** walk left until x = 0, then send one more `MOVE|LEFT`; repeat for the top (y = 0), right (x = 19) and bottom (y = 19) edges.
- **Expected:** at each edge `ERROR:INVALID_MOVE`, then `POS` with the unchanged cell; the server-side position does not change.
- **Actual:** as expected on all four edges.
- **Result:** PASS. The interactive client shows "Move rejected: edge of the arena." (`evidence/part-2/terminal-captures/b-invalid-move-Zain.txt`).

### T4 – Simultaneous claim of one power-up, 100 times

- **Objective:** exactly one player scores when several reach the same item at once.
- **T4-unit (in process):** a `GameState` with 2 players, then 4, and 100 rounds each. In every round a new item is spawned and dedicated threads, released together by a spinning start signal, call `TryClaimItem` on it. Expected: exactly one `true` per round and a final total score of 100. Actual: one winner in every round; wins per thread were 51/49 (2 threads) and 36/11/17/36 (4 threads), so the race was real; total score 100 both times. **PASS.**
- **T4 (over TCP):** two clients join. For each of 100 rounds the harness picks a power-up, walks one client next to it on the left (or above) and the other on the right (or below), synchronises both, then sends both `MOVE`s back to back, alternating which goes first. Expected each round: exactly one `TAKEN` for that item, seen by both clients, a +1 score for the winner only, `ERROR:ITEM_TAKEN` for the loser, and the item gone for both. Actual: all 100 rounds as expected; wins 51 to 49; no item id announced twice. **PASS.**

### T5 – Four clients for 60 seconds

- **Objective:** no item-cap violation, duplicate scoring or deadlock under continuous load.
- **Setup:** node A with a 900 s match (so the match does not end during the run); four clients.
- **Procedure:** each client moves in a random valid direction, waits for its `POS`, pauses 50 ms and repeats for 60 s. One client tracks every `ITEM` and `TAKEN`. Afterwards every client sends a chat and all four chats must arrive.
- **Expected:** never more than 6 items; no item taken twice; total score equals items taken; all chats delivered.
- **Actual:** 4,612 moves and 16 collections; item count stayed between 5 and 6; score total 16 equalled items taken; no duplicate `TAKEN`; move round trip average 0.45 ms, maximum 5.2 ms; chat round delivered.
- **Result:** PASS.

### P2-match – Match timer, draw and winner

- **Setup:** node A started with `--match-seconds 8`; clients `alpha` and `beta`.
- **Procedure:** wait for the first match to end with no points; in the second match `alpha` walks to the nearest power-up; wait for the end.
- **Expected:** `GAMEOVER|DRAW` for 0–0, then `GAMEOVER|alpha` for 1–0, scores reset to 0 and a new `MATCH`.
- **Actual:** as expected. Server log: `Match over: DRAW (alpha 0, beta 0)`, then `Match over: alpha (alpha 1, beta 0)`. **PASS.**

### T6 – Primary and backup hold identical state

- **Objective:** after play on both nodes the replicas are identical (positions, power-ups, scores).
- **Setup:** `run-part3-tests.sh`, phase *consistency*: node A (clients 5000, cluster 6000) and node B (5001, 6001), no artificial delay. Players `anna` and `bilal` on A, `chen` and `dana` on B.
- **Procedure:** each client steps toward its nearest power-up for 8 s; 2.5 s of quiet; then the harness asks both cluster ports for `STATE` and compares.
- **Expected:** equal hash, 4 players, same scores, same power-up ids; every client's own view (positions, scores, power-ups) equals both nodes; no power-up announced as taken twice.
- **Actual:** hash `681474D42A8382D0` on both nodes; 4 players, 6 power-ups, scores anna 17, chen 19, bilal 27, dana 36 (total 99); all four clients' views matched; replication sequence A 692, B 608. After the clients left, `--compare-state` printed IDENTICAL for the empty game (`state-compare-after-t6.txt`).
- **Result:** PASS.

### T7 – Same power-up claimed at both nodes at once

- **Objective:** one claim wins by the tie-break, the other rolls back, both nodes agree.
- **T7-unit (no sockets):** two `GameState` replicas wired by hand. Lamport clocks are raised by receiving a message with a chosen timestamp, as any peer message would. Three cases: A lower timestamp (13 vs 201), B lower timestamp (201 vs 12), equal timestamps (501 vs 501). Expected: the lower timestamp, or on a tie node A, is awarded; the other claim is rolled back and its player gets exactly one `ERROR:ITEM_TAKEN`; after replication both replicas have the same hash and the total score is 1. Actual: as expected in all three cases (A, B, A awarded). **PASS.**
- **T7 (two real nodes):** both nodes started with `--peer-delay-ms 150`, which holds every line sent to the peer back for 150 ms, so a claim made on one node is still pending when the other node's `CLAIM` arrives. One player per node walks to the same cell beside one power-up; both send `MOVE` within a millisecond; 40 rounds. In every second round the player on A first posts three chat lines so A's Lamport clock runs ahead and B's claim is the older one. Expected each round: exactly one `TAKEN`, a +1 score for one player only, `ERROR:ITEM_TAKEN` for the other (and not for the winner), identical hashes on both nodes, the item gone.
- **Actual:** all 40 rounds as expected (A won 6, B won 34). Both server logs show the same decisions, for example `CLAIM item 9 from B (ts 247): NACK - conflict on item 9: local (ts 246, node A) vs remote (ts 247, node B), local claim wins` on A and `CLAIM item 9 from A (ts 246): ACK - ... remote claim wins, local claim rolled back` on B, followed by `Claim item 9 by player 2 (ts 247): Rejected -> already decided, late reply ignored`. 43 conflict decisions were logged on each node during the phase (A: 36 rollbacks and 7 wins; B: the mirror image). **PASS.**
- **Notes:** the 150 ms delay is a test aid, not part of normal operation (default 0). Without it, claims on a loopback link rarely overlap, so the conflict path would hardly ever run.

### X1 – Simultaneous joins at both nodes (extension)

- **Objective:** two nodes that each accept a join cannot end with five players or two players with one name.
- **Setup:** delayed peer link as in T7; three players present (two on A, one on B).
- **Procedure:** `lateA` joins A and `lateB` joins B at the same moment; later `twin` joins both nodes at the same moment.
- **Expected:** both nodes end with the same four players; the player with the later join Lamport time is evicted (`ERROR:SERVER_FULL`, or `ERROR:INVALID_NAME` for the duplicate name) and disconnected.
- **Actual:** `lateB` was evicted with `ERROR:SERVER_FULL` and its socket closed; for `twin` exactly one client got `ERROR:INVALID_NAME`; after each race both nodes reported equal hashes and 4 players. **PASS.**

### T8 – Primary killed during play

- **Objective:** clients of the killed node reconnect to the other node within 5 s with name, position and score; the survivor keeps running the game.
- **Setup:** fresh nodes A and B; `kira` and `liam` on A, `maya` on B; 8 s of play so the scores are not zero; equal hashes confirmed before the kill.
- **Procedure:** the harness kills node A's process with SIGKILL (no shutdown code runs) and immediately reconnects `kira` and `liam` with the same `FailoverConnector` the game client uses (node B first, then alternating, 250 ms apart; the harness allows 10 s but fails the test if the reconnect takes more than 5000 ms). It then checks the welcome data, the replayed `SCORE`, one move, and node B's `STATE`.
- **Expected:** reconnect within 5000 ms; same player id, position and score; B holds 3 players and 5–6 power-ups and reports its peer as down.
- **Actual:** `kira` rejoined in 580 ms as #1 at (15,14) with score 26, `liam` in 580 ms as #3 at (15,13) with score 24, both unchanged from before the kill, and both could move. B held 3 players and 6 power-ups. B's log: `Peer link to node A lost; continuing alone. 2 players of the peer wait for their clients to reconnect here.`, then `Session 4 resumed player 1 with score 26 'kira'`. **PASS.**
- **Real client:** `scripts/capture-part3-demo.sh` runs three actual console clients and kills node A; the captures in `evidence/part-3/terminal-captures` show `Server closed the connection. Trying the other node...` followed by `Joined as #1 at (12,9)` and `Reconnected to 127.0.0.1:5001 as the same player`, with the score unchanged.

### Supporting Part 3 runs (not in the brief's table)

| Run | What it shows | Result |
|---|---|---|
| Restart and state transfer (end of `run-part3-tests.sh`) | After T8, node A is started again. It asks node B for its state (`Requesting a state transfer from node B (this node started later)`, `Loaded state snapshot ... peer sequence 310`). | `--compare-state` printed IDENTICAL (`state-compare-after-restart.txt`). |
| Silent failure (`scripts/demo-heartbeat-failure.sh`) | Node A frozen with SIGSTOP at 07:08:20.973. Node B logged `Missed heartbeat 1/3`, `2/3`, `3/3` and `Node A declared failed` at 07:08:23.668, about 2.7 s later. After SIGCONT the link was re-established and the nodes compared IDENTICAL. | PASS (`evidence/part-3/heartbeat-hang/`). |

### Supporting Part 1 tests (PASS on 10 Dec 2026, re-run after Part 2 changes)

| ID | Objective | Expected | Actual |
|---|---|---|---|
| P1-connect | Four clients connect and join | Each client receives `POS` for all four players | As expected; spawn cells (0,0), (19,19), (19,0), (0,19) |
| P1-chat | Chat broadcast | 4 senders × 4 receivers = 16 deliveries, each exactly once | 16/16, `|` inside text preserved |
| P1-disconnect | Client crashes (TCP reset) mid-message | Others get `LEFT`, partial message discarded, server keeps accepting | As expected |
| P1-quit | Clean `QUIT` | Socket closed by server, `LEFT` broadcast, slot reusable | As expected |
| P1-nonblocking | Idle connection does not block others | Another client joins in under 1 s | Joined in 0–5 ms across runs |

## Known limitations of the current tests

- All Part 3 tests ran with both nodes and all clients on one machine over loopback. The only network delay is the injected one in T7 and X1. Real latency, packet loss and clock differences between machines were not tested.
- T6 compares state after a quiet period. During play the replicas legitimately differ for the few milliseconds a replicated event is in flight.
- Network partitions (both nodes alive but unable to talk) were not tested beyond the SIGSTOP freeze; the behaviour is described in `docs/protocol/two-node-limitations.md`.

- All Part 1 runs used loopback networking on one machine. Fragmentation was forced by separate writes with `NoDelay` and 250 ms gaps; the framer's handling of arbitrary split points is covered by the byte-by-byte unit test.
- Terminal captures under `evidence/part-*/terminal-captures` were produced by driving real clients in `tmux`. Screenshots on the lab PCs are still to be taken by the group.
- Everything ran on one 4-core machine over loopback, so the TCP race in T4 has microsecond-level timing differences. The in-process T4-unit test is the stronger proof of the lock; the TCP version shows that the full path behaves the same.
