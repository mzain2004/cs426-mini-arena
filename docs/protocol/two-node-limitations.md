# Two-node replication: what it guarantees and what it does not

CS426 Parallel and Distributed Computing, Fall 2026
Muhammad Zain (242863) and Ammar Bhatti (243641)

Part 3 of the brief asks for two server nodes that agree on the game and survive the loss of one. The scheme in this project is the **simplified two-node protocol required by the coursework**. It is not Paxos, Raft or any other general consensus algorithm, and it does not claim their guarantees.

## What is implemented

- Each node keeps a full replica. A change made on one node is applied there first, then sent to the other as `REPL` with a per-node sequence number and a Lamport timestamp. The receiver drops duplicates, applies events in order and asks for a state transfer if it sees a gap.
- A power-up collection needs the peer's `ACK` first (`CLAIM`/`ACK`/`NACK`, 500 ms timeout). Conflicting claims are resolved by the lower Lamport timestamp, then the lower node ID, so both nodes reach the same verdict without a coordinator.
- Heartbeats once a second; three missed heartbeats, or a closed connection, mark the peer failed. The survivor continues alone, keeps the dead node's players for 15 s and hands them back to clients that reconnect with the same name.
- A node that starts, or reconnects after a break, receives the other node's full state.

Tests T6, T7, T8, X1 and the supporting runs in `docs/testing/test-plan.md` exercise these paths. They show the behaviour on one machine over loopback, which is a weaker setting than a real network.

## Limits that follow from having two nodes

**A silent peer cannot be told from a partition.** With three nodes a majority can decide who is cut off. With two, node B only knows that it has not heard from node A. If A is dead, continuing alone is right. If A is alive and only the link is broken, continuing alone is a mistake, because A continues alone as well.

**Split brain is possible.** In that partition case both nodes consider themselves the survivor, both become the authority (spawn power-ups, end matches), both adopt the other's players as orphans and award claims without a handshake. The two games drift apart: the same power-up id can be collected on both sides, and scores differ. Nothing in the protocol prevents this; a third node, a shared witness or a human decision would be needed to avoid it.

**Healing is crude and loses data.** When the link returns, the node that **started earlier** keeps its state and the other node's state is replaced by a snapshot, whatever happened in between. Players of the overwritten node are disconnected and must rejoin (they get their old player back only if the winning state still holds that name as an orphan). This rule is deterministic, so the nodes converge, but it can discard points that were legitimately scored. It also relies on both machines having reasonably close clocks, because the start times decide the winner (ties fall back to the node ID).

**Failover is not instant.** A killed process is noticed at once because the operating system closes its sockets. A frozen process or a dead network path is noticed only after three missed heartbeats, about three seconds. Until then claims that depend on the silent node time out after 500 ms and are refused, so players see `ERROR:ITEM_TAKEN` for power-ups they should have received.

**Safety is chosen over availability for claims.** If the peer is believed alive but does not answer a `CLAIM` within 500 ms, the claim is refused. This keeps both replicas identical but means a slow peer costs points.

**Other simplifications.**

- A reconnecting client is recognised by its name only. Anyone who knows a dead node's player name can take over that player within the 15 s grace period; there is no authentication.
- Late `ACK`/`NACK` answers are matched to a claim by item id only. A reply that arrives after its claim timed out could in theory be applied to a newer claim for the same item; the 500 ms timeout makes this very unlikely, and it was not observed.
- Spawn positions are chosen by the authority. A player who moved onto that cell on the other node in the last few milliseconds will stand on a power-up that is not collected until they step off and on again.
- Only one peer link exists; there is no multi-node membership, leader election or log compaction.
- The system is for two nodes only. Adding a third would need a different design (quorum reads and writes), not just more configuration.

## References

Lamport, L. (1978) 'Time, clocks, and the ordering of events in a distributed system', *Communications of the ACM*, 21(7), pp. 558–565.

van Steen, M. and Tanenbaum, A.S. (2017) *Distributed Systems*. 3rd edn, version 3.01. Maarten van Steen. Available at: https://www.distributed-systems.net/index.php/books/ds3/ (Accessed: 10 December 2026; students to confirm the page).
