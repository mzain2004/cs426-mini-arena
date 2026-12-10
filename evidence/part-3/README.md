# Part 3 evidence

All files come from `scripts/run-part3-tests.sh`, `scripts/demo-heartbeat-failure.sh` and `scripts/capture-part3-demo.sh`, run on 10 December 2026 (Linux, .NET 8.0.134, both nodes and all clients on one machine).

| File | Content |
|---|---|
| `test-results-consistency.md`, `harness-output-consistency.txt` | T6 and the T7 tie-break table |
| `test-results-claimrace.md`, `harness-output-claimrace.txt` | T7 (40 rounds, 150 ms peer delay) and X1 |
| `test-results-failover.md`, `harness-output-failover.txt` | T8 |
| `server-a-*.log`, `server-b-*.log` | Node logs per phase: `claimrace` has the per-claim `CLAIM ... ACK/NACK` decisions, `failover` the loss of node A and the resumed players, `server-a-restarted.log` the state transfer |
| `state-compare-after-t6.txt`, `state-compare-after-restart.txt` | Side-by-side `STATE` of both nodes (identical hashes) |
| `heartbeat-hang/` | Node A frozen with SIGSTOP; node B declares it failed after 3 missed heartbeats |
| `terminal-captures/` | Real console clients: before the kill, just after, after failover and playing on node B, plus both node logs |
