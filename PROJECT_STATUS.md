# Project Status

Last updated: 10 December 2026

| Item | Value |
|---|---|
| Current phase | Phase 2 complete (Part 2 checkpoint pushed) |
| Current milestone | Part 2 – Authoritative game state and synchronization |
| Next lab | Part 2 – Tuesday 15 December 2026; Part 3 – Tuesday 22 December 2026 |
| Final submission | Friday 25 December 2026 |
| Branch | `feature/game-synchronization`, merged into `develop` and `main` |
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

## Build

`dotnet build MiniArena.sln -c Release`: succeeded, 0 warnings, 0 errors (warnings are treated as errors). .NET SDK 8.0.134 on Ubuntu 24.04.

## Tests actually executed

- 10 Dec 2026, `scripts/run-part1-tests.sh`: 9/9 PASS at the Part 1 checkpoint (`evidence/part-1`).
- 10 Dec 2026, `scripts/run-part2-tests.sh`: 12/12 PASS (T1, T2, T2-unit, P1-connect, P1-chat, P1-disconnect, P1-quit, P1-nonblocking, T3, T4-unit, T4, T5) and 1/1 PASS (P2-match) (`evidence/part-2`).
- Interactive demos captured with `scripts/capture-part1-demo.sh` and `scripts/capture-part2-demo.sh`.
- T6–T8: NOT RUN (Part 3).

## Known defects and limitations

- The client redraws the whole screen on every update. With 4 players this is fine; very small terminal windows (under about 70 × 34) will cut off the side panel.
- On Windows the client depends on the console supporting cursor positioning (Windows Terminal and the classic console both do). Not yet tried on the lab PCs.
- Player ids keep increasing for the lifetime of the server process; they are not reused after a player leaves.
- Players may share a cell; the brief does not ask for collisions between players.
- `ERROR:ITEM_TAKEN` for the losing side of a race depends on a time window (`ClaimRaceWindowMs`, 250 ms), because a `MOVE` does not name the item the player wanted. Who gets the point never depends on the window.

## Blockers

- **`part-1` and `part-2` tags not on GitHub.** Branches push normally, but this development workspace is not permitted to push tags or create releases (`git push` of the tag returned HTTP 403; the releases API returned "Creating, editing, or deleting releases is not permitted for this session type"). Create them on GitHub under Releases > Draft a new release: tag `part-1` on the commit "Part 1: sockets, framing and concurrent clients" and tag `part-2` on the commit "Part 2: authoritative game state and synchronization" (both on `main`).

## Still to do (group)

- Screenshots on the lab PCs for the Part 1 and Part 2 PDFs.
- Both members to read through the code before the viva (Ammar joins for the presentation and viva; see `CONTRIBUTIONS.md`).
- Open the two Microsoft Learn references (copied from the brief) and confirm the accessed date.

## Next actions (Part 3)

1. Peer link between node A and node B over TCP (configurable peer address), heartbeat every second, failure after 3 missed.
2. Replicate every state event with sequence numbers, node id and Lamport timestamps; duplicate detection.
3. CLAIM/ACK/NACK with 500 ms timeout, deterministic tie-break, rollback and `ERROR:ITEM_TAKEN`.
4. Client failover to the other node within 5 s, keeping name, position and score.
5. State summary/hash command on both nodes; T6, T7, T8; Part 3 PDF and Chapter 4.2.
