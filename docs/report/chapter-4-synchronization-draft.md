# Chapter 4: Synchronization and Distributed Consensus

## 4.1 Shared-memory synchronization (draft from Part 2)

Every client has its own reader task, and those tasks run on thread-pool threads in parallel. Each one may move its player, collect a power-up or change a score. The timer task spawns power-ups and ends matches at the same time. Without coordination, two threads could both find a power-up on a cell, both remove it and both add a point. That is the duplication bug described in the brief.

**One lock, one owner.** All game data lives in `GameState` and is guarded by a single private object, `_gate`. Every public method takes the lock once and does its whole check-and-update inside it. Microsoft Learn (2024) recommends locking on a private object rather than `this` or a type, so that no outside code can take the same lock and cause a deadlock. `lock` is C#'s shorthand for `Monitor.Enter`/`Exit` in a `try/finally`, so the lock is released even if an exception is thrown (Albahari, 2022). One lock for the whole game is simpler than one lock per player or per item, and the critical sections are short (a dictionary lookup, a few field updates, at most a scan of 400 cells to place an item). The T5 load test measured an average move round trip of 0.45 ms and a maximum of 5.2 ms with four clients moving continuously. Lock contention did not cause any visible delay.

**Atomic check-then-act.** The race in the brief is a classic check-then-act problem: "is the item still there?" and "remove it and score" must happen as one step. In `TryClaimItem` they do. `_items.Remove(itemId, out item)` both checks and removes, and the score is incremented before the lock is released. `TryMove` calls it while still holding the lock (C# locks are re-entrant), so moving onto a cell and collecting its item is also one step. Of any number of simultaneous claims, exactly one finds the item.

**No network I/O under the lock.** The brief requires that the lock is never held during network I/O. `GameState` does not know about sockets. It writes events (`PlayerMoved`, `ItemTaken`, `ScoreChanged` and so on) to an unbounded `Channel<GameEvent>`, which never blocks. A separate dispatcher task reads the channel and queues lines on each client's session. Each session has its own writer task that does the socket write. A slow or dead client can therefore never hold up the lock.

**Ordering.** Events are numbered and written to the channel while the lock is still held, and only one dispatcher reads them. As a result, every client receives changes in exactly the order they happened in memory. Without this, a client could see `TAKEN` for an item before the `ITEM` that created it. The same sequence numbers will be used for replication in Part 3.

**Deadlock avoidance.** A deadlock needs two locks taken in opposite orders. While `_gate` is held, the only other synchronization touched is the channel's internal lock, which never calls back out. The session registry and the client view have their own locks, but those are never held while taking `_gate`. Close requests caused by a full send queue are handed to the thread pool rather than run inline, so cancellation callbacks never run inside another component's lock.

**Losing a race.** A `MOVE` cannot say "I am claiming item 7", so the server keeps a short record of recently collected cells. A different player who reaches that cell within `ClaimRaceWindowMs` (250 ms) receives `ERROR:ITEM_TAKEN` once, as the brief requires. The point is still decided only by who got the lock first.

**Evidence.** In T4 (in-process), 2 and then 4 dedicated threads released together by a spin barrier called `TryClaimItem` on the same item for 100 rounds each. Every round had exactly one winner, wins were spread across threads (for example 51/49), and the total score equalled the number of items. In T4 over TCP, two clients stepped onto the same power-up from opposite sides for 100 rounds. Each round produced exactly one `TAKEN` and one point, the loser always got `ERROR:ITEM_TAKEN`, and the winners split 51/49. In T5, four clients made 4,612 moves in 60 seconds. The item count stayed between 5 and 6, no item was taken twice, the score total matched the items taken, and a chat round afterwards confirmed that no task had deadlocked.

## 4.2 Distributed consensus

*To be written in Part 3.*

## References

Albahari, J. (2022) *C# 10 in a Nutshell: The Definitive Reference*. Sebastopol, CA: O'Reilly Media.

Microsoft Learn (2024) *Managed threading best practices*. Available at: https://learn.microsoft.com/en-us/dotnet/standard/threading/managed-threading-best-practices (Accessed: 25 August 2026).
