# AI Usage Declaration

The project brief (section 7.3) allows AI tools if their use is declared. This file records where and how AI was used.

| Item | Detail |
|---|---|
| Tool | Claude (Anthropic), models Claude Opus 5.5 (Parts 1 and 2) and Claude Sonnet 5.5 (Part 3 and the final report, slides and package), used through Claude Code in a project workspace |
| Requested by | Muhammad Zain |

## Part 1 (10 December 2026)

| Task | Type of assistance |
|---|---|
| Reading the brief and planning the architecture | Planning |
| Solution structure, `MiniArena.Server`, `MiniArena.Client`, `MiniArena.Shared`, `MiniArena.TestHarness` | Code generation |
| Finding and fixing defects found by the test harness (harness close detection, server not stopping on SIGTERM in scripts, client drawing before join was confirmed) | Debugging |
| Test and evidence scripts, running the tests and capturing logs | Code generation, test execution |
| README, protocol specification, test plan, Chapter 2 draft, Part 1 lab document | Drafting |

## Part 2 (10 December 2026)

| Task | Type of assistance |
|---|---|
| `GameState` design (single lock, event channel, dispatcher ordering) | Planning, code generation |
| Power-up spawning, claim race handling, match timer, client display of items/scores/countdown | Code generation |
| T3, T4 (in-process and TCP), T5 and match tests; test and capture scripts | Code generation, test execution |
| Fixing problems found while testing (race-test target selection near edges, uneven thread start in T4-unit, spurious `ERROR:ITEM_TAKEN` when walking over old cells) | Debugging |
| Protocol update, test plan, Chapter 3 and Chapter 4.1 drafts, Part 2 lab document | Drafting |

## Part 3 (10 December 2026)

| Task | Type of assistance |
|---|---|
| Two-node design: replica per node, authority for spawns, Lamport-based claim tie-break, orphan players for failover, snapshot transfer | Planning |
| `GameState.Replication.cs`, `Cluster/` (peer link, replication codec), `FailoverConnector`, client reconnect loop | Code generation |
| T6, T7 (in-process table and 40 rounds over two nodes), T8, X1, scripts for the runs and captures | Code generation, test execution |
| Test defects found and fixed while running (snapshot parser field count, harness disposing a client twice and closing reconnected sessions too early, race-test timing before scores were read) | Debugging |
| Protocol section 6, test plan, two-node limitations, Chapter 4 consensus draft, Part 3 lab document | Drafting |
| Checking the Lamport (1978) reference exists; the van Steen and Tanenbaum reference is not yet verified | Research |

All test results and logs in `evidence/` come from real runs of the code; none were written by hand.

## Human review and verification

To be completed by the group for each part: what each member reviewed, changed, re-tested on the lab machines, and can explain in the viva.

| Date | Member | Reviewed / changed / tested |
|---|---|---|
| 10 Dec 2026 | Muhammad Zain | States that he has reviewed the code and checked the report references (recorded on his word, no detail given). |
| | Ammar Bhatti | Not yet recorded. |
