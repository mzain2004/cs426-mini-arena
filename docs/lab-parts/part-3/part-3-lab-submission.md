---
title: "CS426 Project I – Mini Arena: Part 3 Lab Submission"
subtitle: "Replication, Consensus and Fault Tolerance (Milestone 4)"
---

| | |
|---|---|
| Course | CS426 Parallel and Distributed Computing, Fall 2026 |
| Instructor | Babar Ahmad |
| Group | Muhammad Zain (242863), Ammar Bhatti (243641) |
| Part 3 lab | Tuesday 22 December 2026 |
| Repository | https://github.com/mzain2004/cs426-mini-arena (tag `part-3`) |

# 1. What was built

Two independent server processes (node A: clients 5000, cluster port 6000; node B: 5001, 6001) now run the same game. Everything is configurable in `config/node-a.json` and `config/node-b.json`.

- **Replica per node.** Both nodes accept players and hold the full state. A change made on one node is applied first, then sent as `REPL|seq|node|lamport|KIND|fields`: sequence numbers rise by one per event, the Lamport clock is stamped under the game lock, duplicates are ignored and a gap triggers a state transfer. Join, leave, move, spawn, collection, score, match start and end, and chat are replicated (`GameState.Replication.cs`, `Cluster/ReplicationCodec.cs`).
- **Claim handshake.** A player moving onto a power-up creates a pending claim stamped with the node's Lamport clock; `CLAIM|item|player|ts` goes to the peer from the dispatcher task, so other players are never blocked. The peer answers `ACK` or `NACK`; with two pending claims for one item the lower timestamp wins and on equal timestamps the lower node ID wins. The loser's claim is dropped (rolled back) and its player gets `ERROR:ITEM_TAKEN`. No answer within 500 ms is treated as `NACK` while the peer is believed alive.
- **Heartbeat and failure.** `HB` every second; three missed intervals or a closed socket mark the peer failed. The survivor continues alone, becomes the authority for spawning and the match clock, and keeps the dead node's players for 15 s.
- **Client failover.** The client config lists both nodes. On a lost connection the client tries the other node and sends the same `JOIN|name`; the survivor returns the same id, position and score (`FailoverConnector`, `GameClient.RunAsync`).
- **State transfer.** The node that starts later asks for the other's full state (`SNAPSHOT`), so a restarted node catches up.
- **Consistency proof.** `STATE` on the cluster port returns a hash of players, positions, scores and power-ups; `--compare-state 6000,6001` prints both nodes side by side.
- **Extension.** Simultaneous joins on both nodes (a fifth player, the same name) are resolved identically on both nodes (X1).

Design limits, including split brain, are in `docs/protocol/two-node-limitations.md`. This is the simplified two-node protocol of the coursework, not a general consensus algorithm.

# 2. How to run

```
dotnet build MiniArena.sln -c Release
dotnet run --project src/MiniArena.Server -c Release -- --config config/node-a.json
dotnet run --project src/MiniArena.Server -c Release -- --config config/node-b.json
dotnet run --project src/MiniArena.Client -c Release -- --config config/client.json --name Zain
dotnet run --project src/MiniArena.Client -c Release -- --name Ammar --servers 127.0.0.1:5001,127.0.0.1:5000
dotnet run --project tests/MiniArena.TestHarness -c Release -- --compare-state 6000,6001
```

Stop node A while playing to see the clients on A move to B. The full automated run is `bash scripts/run-part3-tests.sh`.

# 3. Test results

Executed on 10 December 2026 with `scripts/run-part3-tests.sh` (Ubuntu 24.04, .NET SDK 8.0.134, both nodes and all clients on one machine over loopback). Tables are copied from `evidence/part-3/test-results-*.md` without the timing column. T7 and X1 used `--peer-delay-ms 150`, an injected delay on the peer link so that both claims are in flight at once.

| ID | Scenario | Result | Actual result |
|----|----------|--------|---------------|
| T6 | Four players on two nodes play 8 s; primary and backup then hold identical players, positions, scores and items | PASS | Hash 681474D42A8382D0 on both nodes; 4 players, 6 power-ups, scores [anna 17, chen 19, bilal 27, dana 36] (total 99); every client's view equals both nodes; replication sequence A 692, B 608. |
| T7-unit | Claim conflict resolved by Lamport timestamp, then node ID, with rollback of the loser (two GameState replicas, no sockets) | PASS | A has the lower timestamp: ts A=13/B=201 -> A awarded, B rolled back, hash 54AEF8D33F281848 equal; B has the lower timestamp: ts A=201/B=12 -> B awarded, A rolled back, hash 4B3EFFA45F1525E8 equal; equal timestamps, lower node ID wins: ts A=501/B=501 -> A awarded, B rolled back, hash 54AEF8D33F281848 equal. |
| T7 | One player on each node steps onto the same power-up at once, 40 rounds, peer link delayed so both CLAIMs cross | PASS | 40 simultaneous claims: every round exactly one player scored (node A won 6, node B won 34), the other got ERROR:ITEM_TAKEN, and both nodes ended with the same hash. The per-round Lamport comparison is in the server logs. |
| X1 | Extension: joins accepted at both nodes at once (fifth player, same name) are resolved identically on both nodes | PASS | fifth-player race: lateB evicted with ERROR:SERVER_FULL, both nodes hold 4 players (hash 1F1B1060998CC4ED); same-name race: one 'twin' kept, the other got ERROR:INVALID_NAME, both nodes hold the same 4 players (hash DE9101212F2E49AA). |
| T8 | Primary killed (SIGKILL) during play; its clients reconnect to the backup within 5 s with name, position and score | PASS | Node A killed with SIGKILL after hash F389B3B242022BE1 on both nodes. kira rejoined node B in 580 ms as #1 at (15,14) with score 26 (unchanged) and could move. liam rejoined node B in 580 ms as #3 at (15,13) with score 24 (unchanged) and could move. Survivor B then holds 3 players and 6 power-ups and reports peer Down. |

Further runs (not in the brief's table):

- **Restart and state transfer.** After T8, node A was started again. Log: `Requesting a state transfer from node B (this node started later).` and `Loaded state snapshot: 0 players, 6 items, peer sequence 310.` `--compare-state` then printed IDENTICAL (`evidence/part-3/state-compare-after-restart.txt`).
- **Silent failure.** Node A was frozen with SIGSTOP at 07:08:20.973. Node B logged `Missed heartbeat 1/3`, `2/3`, `3/3` and `Node A declared failed: 3 heartbeats missed` at 07:08:23.668 (`evidence/part-3/heartbeat-hang/`).
- **Real clients.** Three console clients were driven in tmux and node A was killed: the captures show `Server closed the connection. Trying the other node...`, then `Joined as #1 at (12,9)` and `Reconnected to 127.0.0.1:5001 as the same player`, score unchanged (`evidence/part-3/terminal-captures/`).
- **Regression.** Parts 1 and 2 were re-run in standalone mode with the Part 3 code: Part 1 8/8, Part 2 12/12, match test 1/1 PASS.

# 4. Evidence

## 4.1 Identical state on both nodes (after T6)

```
node A: hash 918B371343305EC4, 0 players [], 6 items [100@14,19;101@17,19;102@1,18;103@13,16;104@1,19;105@19,14], peer Up, replication seq 694
node B: hash 918B371343305EC4, 0 players [], 6 items [100@14,19;101@17,19;102@1,18;103@13,16;104@1,19;105@19,14], peer Up, replication seq 610
IDENTICAL: both nodes report the same state hash.
```

## 4.2 Rollback case (T7, round with item 9)

Node A:

```
07:06:39.775 [A] [T08] INFO  CLAIM item 9 from B (player 2, ts 369): ACK - conflict on item 9: local (ts 370, node A) vs remote (ts 369, node B), remote claim wins, local claim rolled back.
07:06:39.926 [A] [T08] INFO  Claim item 9 by player 1 (ts 370): Rejected -> already decided, late reply ignored.
```

Node B:

```
07:06:39.773 [B] [T11] INFO  CLAIM item 9 from A (player 1, ts 370): NACK - conflict on item 9: local (ts 369, node B) vs remote (ts 370, node A), local claim wins.
07:06:39.930 [B] [T08] INFO  Claim item 9 by player 2 (ts 369): Acknowledged -> point awarded.
```

## 4.3 Failover case (T8), node B log

```
07:07:55.452 [B] [T12] WARN  Peer link to node A lost; continuing alone. 2 players of the peer wait for their clients to reconnect here.
07:07:55.954 [B] [T12] INFO  Session 4 resumed player 1 with score 26 'kira' at (15,14).
07:07:55.954 [B] [T09] INFO  Session 5 resumed player 3 with score 24 'liam' at (15,13).
07:08:05.104 [B] [T06] WARN  Peer link to node A lost; continuing alone. 0 players of the peer wait for their clients to reconnect here.
```

# 5. Consensus design (summary of Chapter 4)

Ordering between the nodes uses Lamport (1978) logical clocks: every replicated event and every claim carries the sender's counter, and a receiver sets its own to the larger value plus one. Two claims for one item are compared as (timestamp, node ID); both nodes compare the same pair, so they reach the same verdict without a coordinator. The draft of the chapter is `docs/report/chapter-4-consensus-draft.md`.

# 6. Known limitations

- With two nodes a dead peer and a broken link look the same. A partition leads to split brain; when the link returns, the state of the node that started earlier replaces the other's and points can be lost.
- Failure of a frozen node is noticed after about three seconds; a killed process is noticed at once.
- Reconnecting players are identified by name only.
- All tests ran on one machine over loopback; the demo on the lab PCs and screenshots are still to be done.

# 7. AI usage

Claude (Anthropic, Sonnet 5.5 for this part) was used for planning, code generation, debugging, running the tests and drafting this document, as allowed by section 7.3 of the brief. Details are in `AI_USAGE.md`.

# References

Lamport, L. (1978) 'Time, clocks, and the ordering of events in a distributed system', *Communications of the ACM*, 21(7), pp. 558–565.

van Steen, M. and Tanenbaum, A.S. (2017) *Distributed Systems*. 3rd edn, version 3.01. Available at: https://www.distributed-systems.net/index.php/books/ds3/ (Accessed: 10 December 2026).


## Screenshots (cloud container run, not a lab PC)

Rendered from captured terminal text of the real run; source files are named in each image footer.

![Before node A is killed](../../../evidence/screenshots/p3-before-kill.png)

![After failover to node B](../../../evidence/screenshots/p3-after-failover.png)

![T6 and T7 results](../../../evidence/screenshots/p3-t6-t7-results.png)

![T8 result](../../../evidence/screenshots/p3-t8-results.png)

![State comparison](../../../evidence/screenshots/p3-state-compare.png)
