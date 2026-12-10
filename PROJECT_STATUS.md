# Project Status

Last updated: 10 December 2026

| Item | Value |
|---|---|
| Current phase | All phases built; final deliverables written, open items in `SUBMISSION_CHECKLIST.md` |
| Current milestone | Part 3 – Replication, consensus and fault tolerance |
| Next lab | Part 3 – Tuesday 22 December 2026 |
| Final submission | Friday 25 December 2026 |
| Branch | `claude/project-thread-pcb2p6` (Part 3), based on `main` after Part 2 |
| Latest tag | `part-1`, `part-2` (created locally; must be created on GitHub by Zain, see blockers) |

## Part 1 requirements (brief section 8.2)

| Requirement | Status | Where |
|---|---|---|
| Protocol specification | Done | `docs/protocol/protocol-specification.md` |
| `TcpListener` on configurable port | Done | `ArenaServer.RunAsync`, `config/node-*.json` |
| Non-blocking accept loop, handler task per client | Done | `ArenaServer.RunAsync`, `HandleConnectionAsync` |
| 4-player cap, 5th gets `ERROR:SERVER_FULL` | Done, tested (T1) | `PlayerRegistry.TryAdmit` |
| Framing: several messages per read, one message across reads | Done, tested (T2) | `LineFramer` |
| Client: connect, `JOIN`, arrow keys to `MOVE`, background receive | Done | `GameClient` |
| Server relays `MOVE` (as `POS`) and `CHAT` to all clients | Done, tested | `ArenaServer.HandleMove/HandleChat` |
| Disconnect handling with try/catch and `using` | Done, tested | `ArenaServer.RunSessionAsync`, `ClientSession` |
| README with build/run steps | Done | `README.md` |
| Evidence: 4 clients chatting, 5th rejected, framing test | Done (container logs and terminal captures) | `evidence/part-1/` |
| Part 1 lab PDF | Draft done | `docs/lab-parts/part-1/` |
| Chapter 2 first draft | Done | `docs/report/chapter-2-design-draft.md` |

## Part 2 requirements (brief section 8.3)

| Requirement | Status | Where |
|---|---|---|
| Central `GameState` (players, power-ups, scores) behind a private lock, atomic `TryMove`/`TryClaimItem` | Done | `src/MiniArena.Server/Game/GameState.cs` |
| Server validates every move, `ERROR:INVALID_MOVE` and resync | Done, tested (T3) | `GameState.TryMove`, `EventDispatcher` |
| 5–6 power-ups on empty cells, never above 6, `ITEM`/`TAKEN` broadcast | Done, tested (T5) | `GameState.SpawnItem`, `Tick` |
| Race: exactly one point, loser gets `ERROR:ITEM_TAKEN`, item gone for everyone | Done, tested (T4, 100 rounds in-process and over TCP) | `GameState.TryClaimItem` |
| Scoring, 120 s match, `GAMEOVER` with winner or draw | Done, tested (P2-match) | `GameState.Tick`, `EndMatchLocked` |
| Client shows grid, players, power-ups, scores live | Done | `ConsoleRenderer` |
| Test harness firing simultaneous moves | Done | `tests/MiniArena.TestHarness/Part2Tests.cs` |
| No network I/O under the lock; short critical sections | Done | event channel + dispatcher + per-session writer |
| README with race-test instructions | Done | `README.md` |
| Test table for at least 3 tests with evidence | Done (T3, T4, T5, P2-match) | `docs/testing/test-plan.md`, `evidence/part-2/` |
| Chapter 3 draft and Chapter 4 synchronization (~500 words) | Done | `docs/report/chapter-3-implementation-draft.md`, `chapter-4-synchronization-draft.md` |
| Part 2 lab PDF | Done | `docs/lab-parts/part-2/` |

## Part 3 requirements (brief section 8.4)

| Requirement | Status | Where |
|---|---|---|
| Two server processes with node IDs and a TCP peer link, all configurable | Done | `config/node-a.json`, `node-b.json`, `Cluster/PeerNode.cs` |
| Replicate join, leave, move, spawn, collection, score (and chat) with sequence numbers and Lamport timestamps; duplicate detection | Done, tested (T6) | `GameState.Replication.cs`, `Cluster/ReplicationCodec.cs`, `PeerNode.HandleReplication` |
| Non-blocking CLAIM/ACK/NACK, 500 ms timeout, tie-break, rollback, `ERROR:ITEM_TAKEN` | Done, tested (T7-unit, T7 x40) | `GameState.ReceiveClaim/CompleteClaim`, `PeerNode.StartClaim` |
| Heartbeat, failure after 3 misses, survivor continues alone | Done, tested (T8, SIGSTOP demo) | `PeerNode.RunHeartbeatsAsync`, `GameState.HandlePeerFailure` |
| Client reconnect to the other node within 5 s with name, position, score | Done, tested (T8, real client capture) | `FailoverConnector`, `GameClient.RunAsync`, orphan resume in `GameState.AddPlayer` |
| State summary/hash on both nodes | Done | `STATE` on the cluster port, `--compare-state` in the harness |
| Bonus: state transfer on restart | Done, run once | `SNAPSHOT` messages, `evidence/part-3/state-compare-after-restart.txt` |
| Extension: simultaneous-join conflicts | Done, tested (X1) | `GameState.EvictJoinLosersLocked` |
| Chapter 4 consensus draft | Done (about 650 words) | `docs/report/chapter-4-consensus-draft.md` |
| Two-node limitations (partition, split brain) | Done | `docs/protocol/two-node-limitations.md` |
| Part 3 lab PDF | Done | `docs/lab-parts/part-3/` |

## Build

`dotnet build MiniArena.sln -c Release`: succeeded, 0 warnings, 0 errors (warnings are treated as errors). .NET SDK 8.0.134 on Ubuntu 24.04.

## Tests actually executed

- 10 Dec 2026, `scripts/run-part1-tests.sh`: 9/9 PASS at the Part 1 checkpoint (`evidence/part-1`).
- 10 Dec 2026, `scripts/run-part2-tests.sh`: 12/12 PASS (T1, T2, T2-unit, P1-connect, P1-chat, P1-disconnect, P1-quit, P1-nonblocking, T3, T4-unit, T4, T5) and 1/1 PASS (P2-match) (`evidence/part-2`).
- Interactive demos captured with `scripts/capture-part1-demo.sh` and `scripts/capture-part2-demo.sh`.
- 10 Dec 2026, `scripts/run-part3-tests.sh`: T6, T7-unit, T7 (40 rounds), X1, T8 all PASS, plus restart state transfer IDENTICAL (`evidence/part-3`). T8 reconnect took 580 ms.
- 10 Dec 2026, `scripts/demo-heartbeat-failure.sh` and `scripts/capture-part3-demo.sh` run once each (`evidence/part-3/heartbeat-hang`, `terminal-captures`).
- 10 Dec 2026 regression of Parts 1 and 2 with the Part 3 code (standalone mode): Part 1 8/8, Part 2 12/12, P2-match 1/1 PASS. (The Part 1 line above says 9/9; the suite has 8 tests, the earlier count was wrong.)

## Known defects and limitations

- The client redraws the whole screen on every update. With 4 players this is fine; very small terminal windows (under about 70 × 34) will cut off the side panel.
- On Windows the client depends on the console supporting cursor positioning (Windows Terminal and the classic console both do). Not yet tried on the lab PCs.
- Player ids keep increasing for the lifetime of the server process; they are not reused after a player leaves.
- Players may share a cell; the brief does not ask for collisions between players.
- `ERROR:ITEM_TAKEN` for the losing side of a race depends on a time window (`ClaimRaceWindowMs`, 250 ms), because a `MOVE` does not name the item the player wanted. Who gets the point never depends on the window.

- Part 3 tests ran on one machine over loopback; the two-node limits (split brain, crude healing, name-only reconnect) are documented, not solved.
- A single `Missed heartbeat 1/3` warning can appear in normal operation because the two nodes' timers are not aligned; three in a row are needed to declare failure.
- `ERROR:ITEM_TAKEN` is also sent to a local player who steps onto a power-up while another local claim for it is pending.

## Blockers

- **`part-1`, `part-2` and `part-3` tags not on GitHub.** Branches push normally, but this development workspace is not permitted to push tags or create releases (`git push` of the tag returned HTTP 403; the releases API returned "Creating, editing, or deleting releases is not permitted for this session type"). Create them on GitHub under Releases > Draft a new release: tag `part-3` on the Part 3 commit once merged to `main`; tag `part-1` on the commit "Part 1: sockets, framing and concurrent clients" and tag `part-2` on the commit "Part 2: authoritative game state and synchronization" (both on `main`).

## Still to do (group)

- Screenshots on the lab PCs for the Part 1 and Part 2 PDFs.
- Both members to read through the code before the viva (Ammar joins for the presentation and viva; see `CONTRIBUTIONS.md`).
- Open the two Microsoft Learn references (copied from the brief) and confirm the accessed date.

## Next actions

1. Merge the Part 3 pull request, tag `part-3`.
2. Final deliverables: technical report (7 chapters, 2,500–3,500 words), 10–15 slides with speaker notes, final package, AI declaration, user-feedback evidence (to be collected from real people; none exists yet).
3. Lab PC run-through of the two-node demo with screenshots.
