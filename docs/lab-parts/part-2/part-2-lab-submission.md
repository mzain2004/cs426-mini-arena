---
title: "CS426 Project I – Mini Arena: Part 2 Lab Submission"
subtitle: "Authoritative Game State and Thread Synchronization (Milestone 3)"
---

| | |
|---|---|
| Course | CS426 Parallel and Distributed Computing, Fall 2026 |
| Instructor | Babar Ahmad |
| Group | Muhammad Zain (242863), Ammar Bhatti (243641) |
| Part 2 lab | Tuesday 15 December 2026 |
| Repository | https://github.com/mzain2004/cs426-mini-arena (tag `part-2`) |

# 1. What was built

Part 2 turns the Part 1 relay server into the referee of the game.

- **`GameState`\** (`src/MiniArena.Server/Game/GameState.cs`) holds the player dictionary (id, name, position, score), the power-ups, respawn deadlines and the match clock. Everything is guarded by one private lock object, and the public operations `AddPlayer`, `RemovePlayer`, `TryMove`, `TryClaimItem`, `SpawnItem`, `Tick` and `GetSnapshot` are each a single critical section.
- **Movement validation.** Every `MOVE` is checked against the 20 × 20 grid. An illegal move gets `ERROR:INVALID_MOVE` and a `POS` with the last legal cell.
- **Power-ups.** The grid is filled to 6. A collected item is replaced after 1 s (configurable, refused at 2 s or more), or immediately if fewer than 5 would remain. `SpawnItem` never goes above 6 and only uses cells with no player and no item. `ITEM` and `TAKEN` are broadcast.
- **Race resolution.** Moving onto a power-up and claiming it happen in one critical section. `TryClaimItem` removes the item and adds the point together, so of any number of simultaneous claimants exactly one succeeds. The other player gets `ERROR:ITEM_TAKEN`, and the item disappears for everyone.
- **Scoring and match.** Each item gives +1 (`SCORE`). Matches last 120 s by default (`MatchSeconds`), then `GAMEOVER|winner` or `GAMEOVER|DRAW`, scores reset to 0 and a new match starts (`MATCH|seconds`).
- **No I/O under the lock.** `GameState` writes numbered events to an unbounded channel while holding the lock, which never blocks. One dispatcher task turns them into messages and queues them per client, and each client's writer task does the socket write. Every client sees changes in the same order.
- **Client.** It shows the grid with players (`@` for you), power-ups (`*`), the player list with scores, a countdown and game-over messages.
- **Test harness.** It fires simultaneous moves (T4), runs four clients under load (T5) and checks the match timer.

# 2. How to run the race-condition test

```
dotnet build MiniArena.sln -c Release
bash scripts/run-part2-tests.sh                (Windows: powershell -File scripts\run-part2-tests.ps1)
```

Or, by hand:

```
dotnet run --project src/MiniArena.Server -c Release -- --config config/node-a.json --match-seconds 900
dotnet run --project tests/MiniArena.TestHarness -c Release -- --port 5000 --suite part2 --only T4-unit,T4
```

# 3. Test results

Executed on 10 December 2026 with `scripts/run-part2-tests.sh` (Ubuntu 24.04, .NET SDK 8.0.134, 4 cores, loopback). Tables are copied from `evidence/part-2/test-results-main.md` and `test-results-match.md`; only the timing column was dropped and `|` characters escaped so the tables render. The Part 1 tests were re-run to confirm nothing regressed.

| ID | Scenario | Result | Actual result |
|----|----------|--------|---------------|
| T2-unit | LineFramer handles coalesced, fragmented, split UTF-8 and CRLF input | PASS | 2-in-1 read, split read, byte-by-byte UTF-8, CRLF, empty lines and overlong line all handled. |
| P1-connect | Four clients connect, join and see each other | PASS | Players #1 alice@(2,7), #2 bilal@(2,0), #3 chen@(9,9), #4 dana@(10,5); each client received POS for all four. |
| P1-chat | Every chat message reaches all four clients exactly once | PASS | 16/16 deliveries (4 senders x 4 receivers), each exactly once, '\|' inside chat text preserved. |
| T1 | Fifth client gets ERROR:SERVER_FULL, socket closed, others unaffected | PASS | Fifth client received ERROR:SERVER_FULL and the server closed it; the four players kept chatting. |
| T2 | Coalesced and fragmented commands over TCP each processed exactly once | PASS | 6 chat messages from coalesced/fragmented/split-UTF-8 writes each delivered once and in order; 2 malformed commands answered with ERROR:BAD_COMMAND, connection kept. |
| P1-disconnect | Abrupt client reset does not affect the server or other players | PASS | Reset mid-message: other player got LEFT, the half message was discarded, a new client joined and chatted. |
| P1-quit | QUIT removes the player, broadcasts LEFT and frees the slot | PASS | Player #21 quit, LEFT broadcast, freed slot taken by #22. |
| P1-nonblocking | An idle connection does not block other clients from joining | PASS | With one connection idle (no JOIN sent), another client joined in 0 ms. |
| T3 | Moves off every edge of the grid are rejected and the client is resynchronised | PASS | At x=0, y=0, x=19 and y=19 the outward move got ERROR:INVALID_MOVE followed by POS with the unchanged cell. |
| T4-unit | GameState.TryClaimItem: 2 and 4 threads race for one item, 100 rounds each | PASS | 2 threads: 1 winner in all 100 rounds, wins per thread [51, 49], total score 100; 4 threads: 1 winner in all 100 rounds, wins per thread [36, 11, 17, 36], total score 100. |
| T4 | Two clients step onto the same power-up at the same moment, 100 rounds over TCP | PASS | 100/100 rounds: exactly one TAKEN and one point per round, loser always got ERROR:ITEM_TAKEN, item gone for both; wins racerL=51, racerR=49. |
| T5 | 4 clients move continuously for 60 s: items never above 6, no duplicate scoring, no deadlock | PASS | 4612 moves in 60 s (4 clients), 16 power-ups collected; item count stayed within 5-6; score total 16 = items taken; no item taken twice; move round-trip avg 0.45 ms, max 5.2 ms; chat round after load delivered. |

| ID | Scenario | Result | Actual result |
|----|----------|--------|---------------|
| P2-match | Match timer ends with GAMEOVER\|DRAW on a tie and GAMEOVER\|name for a single leader, then scores reset | PASS | 8 s matches: 0-0 ended with GAMEOVER\|DRAW; in the next match alpha collected item 4 (1-0) and both clients got GAMEOVER\|alpha; scores were reset to 0 and a new match started. |

## Expected and actual results for the required tests

| Test | Expected result | Actual result | Result |
|---|---|---|---|
| T3 Out-of-bounds move | `ERROR:INVALID_MOVE`; client returned to last valid cell | At all four edges: `ERROR:INVALID_MOVE` then `POS` with the unchanged cell | PASS |
| T4 Simultaneous claim of one item, 100 times | Exactly one point each time; the other player gets a failure message | In-process: 1 winner in all 100 rounds for 2 and 4 threads, total score 100. Over TCP: 100/100 rounds with one `TAKEN`, +1 for the winner only, `ERROR:ITEM_TAKEN` for the loser, wins 51/49 | PASS |
| T5 4 clients for 60 s | Power-ups never exceed 6; no crash or deadlock | 4,612 moves, 16 collections, item count 5–6 throughout, score total = items taken, max move round trip 5.2 ms, all clients still answering afterwards | PASS |
| Match timer | Highest score wins, tie is a draw | `GAMEOVER|DRAW` at 0–0, `GAMEOVER|alpha` at 1–0, scores reset | PASS |

# 4. Evidence

All captures are unedited output from the real programs (`scripts/capture-part2-demo.sh`). The three clients were steered by a script that reads each client's own screen and presses the arrow key towards the nearest `*`. Times are container time (UTC).

## Mid-match, Ammar's screen

```
Mini Arena  |  server 127.0.0.1:5000  |  time left: 0:13  |  you: Ammar (#2) at (10,0), score 4
+----------------------------------------+
|. . . . . . . . . . @ . . . . . . . . . |  Players
|. . . . . . . . . . . . C . . . . . . . |  -------
|. . . . . . . . . . . . . . . . . . . . |  Z #1 Zain             (12, 7)  score 2
|. . . . . . . . . . . . . . . . . . . . |  @ #2 Ammar            (10, 0)  score 4
|. . . . . . . . . . . . . . . . . . . . |  C #3 Chen             (12, 1)  score 3
|. . . . . . . . . . . . . . . * . . . . |
|. . . . . . . . . . . . . . . . . . . . |  * power-up (6 on the grid)
|. . . . . . . . . . . . Z . . . . . . . |
|. . . . . . . . . . . . * . . . . . * . |  Arrows: move   Enter: chat
|. . . . . . . . . . . . . . . . . . . . |  Esc: quit
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . * |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . * . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
|. . . . . . . . . * . . . . . . . . . . |
|. . . . . . . . . . . . . . . . . . . . |
+----------------------------------------+
06:15:45 Ammar collected power-up 5.
06:15:45 Chen collected power-up 2.
06:15:45 Ammar collected power-up 8.
06:15:47 Ammar collected power-up 7.
06:15:48 Chen collected power-up 3.
06:15:49 Ammar collected power-up 1.
06:15:50 Chen collected power-up 12.
06:15:51 Zain collected power-up 9.
```

## Rejected move at the edge, then end of the match (Zain's screen, last lines)

```
06:15:57 Zain collected power-up 10.
06:16:00 Zain collected power-up 14.
06:16:00 Ammar collected power-up 20.
06:16:01 Zain collected power-up 18.
06:16:03 Move rejected: edge of the arena.
06:16:03 Move rejected: edge of the arena.
06:16:03 GAME OVER: Zain wins! A new match starts now.
06:16:03 Match running: 25s.
```

## Server log during the demo (end of the match)

```
06:15:49.208 [A] [T07] INFO  Player 2: MOVE|LEFT collected a power-up.
06:15:50.769 [A] [T06] INFO  Player 3: MOVE|UP collected a power-up.
06:15:51.037 [A] [T09] INFO  Player 1: MOVE|DOWN collected a power-up.
06:15:52.285 [A] [T07] INFO  Player 1: MOVE|DOWN collected a power-up.
06:15:54.129 [A] [T06] INFO  Player 1: MOVE|UP collected a power-up.
06:15:55.969 [A] [T07] INFO  Player 1: MOVE|DOWN collected a power-up.
06:15:56.291 [A] [T10] INFO  Player 1: MOVE|DOWN collected a power-up.
06:15:57.236 [A] [T10] INFO  Player 1: MOVE|DOWN collected a power-up.
06:16:00.375 [A] [T10] INFO  Player 1: MOVE|DOWN collected a power-up.
06:16:00.395 [A] [T09] INFO  Player 2: MOVE|UP collected a power-up.
06:16:01.916 [A] [T10] INFO  Player 1: MOVE|DOWN collected a power-up.
06:16:03.987 [A] [T06] INFO  Match over: Zain (Zain 9, Ammar 5, Chen 3).
```

## Server log from T4: race winners and losers (first rounds)

Chat lines used to synchronise the two clients are left out. In each round both `MOVE`s arrive within about a millisecond: one is logged as "collected" and the other as "already taken". A few "collected" lines come from power-ups picked up while walking into position.

```
06:14:14.858 [A] [T11] INFO  Session 26 joined as player 25 'racerL' at (14,3).
06:14:14.859 [A] [T11] INFO  Session 27 joined as player 26 'racerR' at (8,2).
06:14:15.179 [A] [T09] INFO  Player 25: MOVE|RIGHT collected a power-up.
06:14:15.179 [A] [T09] INFO  Player 26: MOVE|LEFT reached a power-up already taken.
06:14:15.183 [A] [T11] INFO  Player 25: MOVE|RIGHT collected a power-up.
06:14:15.183 [A] [T10] INFO  Player 26: MOVE|LEFT reached a power-up already taken.
06:14:15.184 [A] [T11] INFO  Player 25: MOVE|LEFT collected a power-up.
06:14:15.184 [A] [T06] INFO  Player 26: MOVE|LEFT reached a power-up already taken.
06:14:15.185 [A] [T10] INFO  Player 25: MOVE|RIGHT collected a power-up.
06:14:15.185 [A] [T06] INFO  Player 26: MOVE|LEFT reached a power-up already taken.
06:14:15.188 [A] [T06] INFO  Player 26: MOVE|LEFT collected a power-up.
06:14:15.188 [A] [T09] INFO  Player 25: MOVE|RIGHT reached a power-up already taken.
06:14:15.192 [A] [T10] INFO  Player 25: MOVE|RIGHT collected a power-up.
06:14:15.192 [A] [T09] INFO  Player 26: MOVE|LEFT reached a power-up already taken.
```

# 5. Synchronization design (summary of report Chapter 4.1)

One private lock (`_gate`) protects all game data. Every public `GameState` method takes it once and does the whole check-and-update inside it. The power-up race is a check-then-act problem ("is it there?", then "remove it and score"), and `TryClaimItem` makes it atomic with `_items.Remove(itemId, out item)` followed by the score update before the lock is released. `TryMove` calls it while still holding the lock, so moving onto an item and collecting it cannot be split by another thread. Network I/O never happens under the lock. Events go to a non-blocking channel, are dispatched by one task in order, and are written by each client's own writer task. Because only one lock is ever held while game data changes, no lock-ordering cycle, and so no deadlock, is possible. The full draft (about 700 words, with references) is in `docs/report/chapter-4-synchronization-draft.md`, and the Chapter 3 draft is in `docs/report/chapter-3-implementation-draft.md`.

# 6. Known limitations

- A `MOVE` does not say which item the player wanted, so the losing side of a race is identified as "a different player who reached the cell within 250 ms of the collection" (`ClaimRaceWindowMs`). Who gets the point never depends on this window.
- Players may share a cell. The brief does not require collisions between players.
- Tests ran on one machine over loopback. The lab PCs still need to be used for the demo and screenshots.

# 7. AI usage

Claude (Anthropic) was used for planning, code generation, debugging, running the tests and drafting this document, as allowed by section 7.3 of the brief. Details are in `AI_USAGE.md`.


## Screenshots (cloud container run, not a lab PC)

Rendered from captured terminal text of the real run; source files are named in each image footer.

![Mid-game](../../../evidence/screenshots/p2-midgame.png)

![T3: invalid move](../../../evidence/screenshots/p2-t3-invalid-move.png)

![Match end](../../../evidence/screenshots/p2-gameover.png)

![Part 2 test results](../../../evidence/screenshots/p2-test-results.png)
