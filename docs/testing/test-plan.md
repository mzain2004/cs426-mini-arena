# Test Plan and Results

The plan covers the eight mandatory tests from section 9.1 of the brief (T1–T8) plus supporting Part 1 tests. Automated tests live in `tests/MiniArena.TestHarness` and run against a live server over real TCP sockets. Results are only recorded here after an actual run; anything not yet executed is marked NOT RUN.

Run the Part 1 suite with `scripts/run-part1-tests.sh` and the Part 2 suites (which also re-run Part 1) with `scripts/run-part2-tests.sh` (`.ps1` versions for Windows). Each run rewrites the result tables and logs under `evidence/part-N/`.

## Summary

| ID | Scenario | Part | Status | Evidence |
|---|---|---|---|---|
| T1 | 5th client tries to connect | 1 | PASS (10 Dec 2026) | `evidence/part-1/test-results.md`, `terminal-captures/b-fifth-client-rejected.txt` |
| T2 | Commands coalesced in one write, one command split in two | 1 | PASS (10 Dec 2026) | `evidence/part-1/test-results.md` (T2, T2-unit), `server-test-run.log` |
| T3 | Move outside the 20 × 20 grid | 2 | PASS (10 Dec 2026) | `evidence/part-2/test-results-main.md`, `terminal-captures/b-invalid-move-Zain.txt` |
| T4 | Two players claim one power-up at the same tick, 100 times | 2 | PASS (10 Dec 2026), in-process and over TCP | `evidence/part-2/test-results-main.md`, `server-main.log` |
| T5 | 4 active clients for 60 s, power-ups never above 6 | 2 | PASS (10 Dec 2026) | `evidence/part-2/test-results-main.md` |
| T6 | Backup state identical to primary | 3 | NOT RUN (Part 3) | – |
| T7 | Same item claimed at both nodes | 3 | NOT RUN (Part 3) | – |
| T8 | Kill primary, clients reconnect to backup within 5 s | 3 | NOT RUN (Part 3) | – |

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

### Supporting Part 1 tests (PASS on 10 Dec 2026, re-run after Part 2 changes)

| ID | Objective | Expected | Actual |
|---|---|---|---|
| P1-connect | Four clients connect and join | Each client receives `POS` for all four players | As expected; spawn cells (0,0), (19,19), (19,0), (0,19) |
| P1-chat | Chat broadcast | 4 senders × 4 receivers = 16 deliveries, each exactly once | 16/16, `|` inside text preserved |
| P1-disconnect | Client crashes (TCP reset) mid-message | Others get `LEFT`, partial message discarded, server keeps accepting | As expected |
| P1-quit | Clean `QUIT` | Socket closed by server, `LEFT` broadcast, slot reusable | As expected |
| P1-nonblocking | Idle connection does not block others | Another client joins in under 1 s | Joined in 0–5 ms across runs |

## Known limitations of the current tests

- All Part 1 runs used loopback networking on one machine. Fragmentation was forced by separate writes with `NoDelay` and 250 ms gaps; the framer's handling of arbitrary split points is covered by the byte-by-byte unit test.
- Terminal captures under `evidence/part-*/terminal-captures` were produced by driving real clients in `tmux`. Screenshots on the lab PCs are still to be taken by the group.
- Everything ran on one 4-core machine over loopback, so the TCP race in T4 has microsecond-level timing differences. The in-process T4-unit test is the stronger proof of the lock; the TCP version shows that the full path behaves the same.
