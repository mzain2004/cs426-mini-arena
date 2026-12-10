# Project Status

Last updated: 10 December 2026

| Item | Value |
|---|---|
| Current phase | Phase 1 complete (Part 1 checkpoint pushed) |
| Current milestone | Part 1 – Sockets, framing and concurrent clients (lab date 8 Dec 2026 has passed) |
| Next lab | Part 2 – Tuesday 15 December 2026 |
| Final submission | Friday 25 December 2026 |
| Branch | `feature/server-networking`, merged into `develop` and `main` |
| Latest tag | `part-1` (created locally; not yet on GitHub, see blockers) |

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

Done earlier than required: server-side 20 × 20 bounds check with `ERROR:INVALID_MOVE` and resync (Part 2 item).

## Build

`dotnet build MiniArena.sln -c Release`: succeeded, 0 warnings, 0 errors (warnings are treated as errors). .NET SDK 8.0.134 on Ubuntu 24.04.

## Tests actually executed

10 Dec 2026, `scripts/run-part1-tests.sh`: 9/9 PASS (T1, T2, T2-unit, P1-connect, P1-chat, P1-disconnect, P1-quit, P1-nonblocking, T3-preview). Interactive demo captured with `scripts/capture-part1-demo.sh`. T4–T8: NOT RUN (later parts).

## Known defects and limitations

- The client redraws the whole screen on every update. With 4 players this is fine; very small terminal windows (under about 70 × 34) will cut off the side panel.
- On Windows the client depends on the console supporting cursor positioning (Windows Terminal and the classic console both do). Not yet tried on the lab PCs.
- Player ids keep increasing for the lifetime of the server process; they are not reused after a player leaves.

## Blockers

- **`part-1` tag not on GitHub.** Branches push normally, but this development workspace is not permitted to push tags or create releases (`git push` of the tag returned HTTP 403; the releases API returned "Creating, editing, or deleting releases is not permitted for this session type"). Create it from a local clone with `git fetch && git tag -a part-1 origin/main -m "Part 1 verified" && git push origin part-1`, or on GitHub under Releases > Draft a new release > tag `part-1` on `main`.

## Still to do for Part 1

- Screenshots on the lab PCs for the PDF.
- Both members to read through the code before the viva (Ammar joins for the presentation and viva; see `CONTRIBUTIONS.md`).
- Open the two Microsoft Learn references (taken from the brief) and confirm the accessed date.

## Next actions (Part 2)

1. Replace `PlayerRegistry` with a central `GameState` (players, power-ups, scores, match state) behind one private lock.
2. Power-up spawning (5–6 active, max 6, respawn within 2 s), `TryClaimItem`, `ITEM`/`TAKEN`/`SCORE`.
3. 120-second match timer, `GAMEOVER` with winner or draw.
4. Client: draw power-ups and scores.
5. Harness: T3 formal, T4 (100 simultaneous claims), T5 (4 clients, 60 s).
6. Part 2 PDF, Chapter 3 draft and the synchronization half of Chapter 4.
