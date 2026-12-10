# Part 1 evidence

Produced on 10 December 2026 in the Linux development container (Ubuntu 24.04, .NET SDK 8.0.134). Timestamps in the logs are container time (UTC). Every file here is unedited program output.

| File | What it shows | How it was produced |
|---|---|---|
| `test-results.md` | Pass/fail table for T1, T2 and the supporting Part 1 tests | `scripts/run-part1-tests.sh` |
| `harness-output.txt` | Console output of the same harness run | same |
| `server-test-run.log` | Server log during the harness run (thread ids show handlers running on different pool threads) | same |
| `terminal-captures/a-four-clients-*.txt` | (a) Four interactive clients connected, moving and chatting, as each player saw it | `scripts/capture-part1-demo.sh` |
| `terminal-captures/b-fifth-client-rejected.txt` | (b) Fifth client rejected with the server-full message | same |
| `terminal-captures/c-dana-quit.txt`, `d-zain-after-dana-left.txt` | Clean quit with Esc and the other players being told | same |
| `terminal-captures/e-duplicate-name-rejected.txt` | A second "zain" refused while Zain is connected | same |
| `terminal-captures/f-zain-after-server-shutdown.txt` | Client reaction when the server is stopped with Ctrl+C | same |
| `terminal-captures/server-demo.log` | Server log for the interactive demo | same |

Evidence item (c) in section 8.2 of the brief, the coalesced/partial-message test, is test T2 in `test-results.md`.

Still to do by the group: screenshots of the same scenarios on the lab Windows PCs for the Part 1 PDF.
