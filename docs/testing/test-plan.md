# Test Plan and Results

The plan covers the eight mandatory tests from section 9.1 of the brief (T1–T8) plus supporting Part 1 tests. Automated tests live in `tests/MiniArena.TestHarness` and run against a live server over real TCP sockets. Results are only recorded here after an actual run; anything not yet executed is marked NOT RUN.

Run the Part 1 suite with `scripts/run-part1-tests.sh` (Linux/macOS) or `scripts/run-part1-tests.ps1` (Windows). Each run rewrites `evidence/part-1/test-results.md`, `harness-output.txt` and `server-test-run.log`.

## Summary

| ID | Scenario | Part | Status | Evidence |
|---|---|---|---|---|
| T1 | 5th client tries to connect | 1 | PASS (10 Dec 2026) | `evidence/part-1/test-results.md`, `terminal-captures/b-fifth-client-rejected.txt` |
| T2 | Commands coalesced in one write, one command split in two | 1 | PASS (10 Dec 2026) | `evidence/part-1/test-results.md` (T2, T2-unit), `server-test-run.log` |
| T3 | Move outside the 20 × 20 grid | 2 | PASS as early check (`T3-preview`); formal run in Part 2 | `evidence/part-1/test-results.md` |
| T4 | Two players claim one power-up at the same tick, 100 times | 2 | NOT RUN (power-ups are Part 2) | – |
| T5 | 4 active clients for 60 s, power-ups never above 6 | 2 | NOT RUN (Part 2) | – |
| T6 | Backup state identical to primary | 3 | NOT RUN (Part 3) | – |
| T7 | Same item claimed at both nodes | 3 | NOT RUN (Part 3) | – |
| T8 | Kill primary, clients reconnect to backup within 5 s | 3 | NOT RUN (Part 3) | – |

All runs so far were on Linux (Ubuntu 24.04, .NET SDK 8.0.134) in the development container, server and clients on 127.0.0.1. They still need to be repeated on the lab machines for the demo.

## Detailed records

### T1 – Fifth client rejected

- **Objective:** enforce the 4-player cap without disturbing connected players.
- **Setup:** node A on port 5000; four harness clients joined (`alice`, `bilal`, `chen`, `dana`).
- **Procedure:** open a fifth TCP connection and send `JOIN|fifth`; read its first reply; wait for the server to close it; then `alice` sends a chat and all four must receive it.
- **Expected:** fifth client gets exactly `ERROR:SERVER_FULL`, its socket is closed by the server, the other four keep working.
- **Actual:** fifth client received `ERROR:SERVER_FULL` and the server closed it; all four players received the follow-up chat. Server log line: `WARN Rejected 127.0.0.1:…: server full.` The interactive client shows `Server is full (4 players). Try again later.`
- **Result:** PASS.
- **Notes:** the slot is reserved at TCP accept time, so the cap also holds when connections arrive before anyone has joined.

### T2 – Coalesced and fragmented messages

- **Objective:** prove the server never assumes one `Read` is one message.
- **Setup:** node A; one observer client joined; one sender connected.
- **Procedure:** the sender (with `NoDelay` set) writes:
  1. `JOIN|framing\nCHAT|one\nCHAT|two\nCHAT|three\n` in a single write;
  2. `CHAT|split|across reads\n` in three writes 250 ms apart (`CHA`, `T|split|acr`, `oss reads\n`);
  3. `CHAT|naïve\n` split between the two bytes of `ï`, 250 ms apart;
  4. `BOGUS|x\nMOVE|SIDEWAYS\nCHAT|after errors\n` in one write.
  The observer records every chat it receives for 1.5 s.
- **Expected:** observer receives exactly six chats, once each, in order: `one`, `two`, `three`, `split|across reads`, `naïve`, `after errors`. The sender receives two `ERROR:BAD_COMMAND` replies and stays connected. No crash.
- **Actual:** exactly those six chats, in order, once each; two `ERROR:BAD_COMMAND`; connection kept.
- **Result:** PASS. The offline `T2-unit` test also passed (two messages in one buffer, a message split over two buffers, a UTF-8 string fed one byte at a time, CRLF, empty lines, overlong line rejected).

### Supporting Part 1 tests (all PASS on 10 Dec 2026)

| ID | Objective | Expected | Actual |
|---|---|---|---|
| P1-connect | Four clients connect and join | Each client receives `POS` for all four players | As expected; spawn cells (0,0), (19,19), (19,0), (0,19) |
| P1-chat | Chat broadcast | 4 senders × 4 receivers = 16 deliveries, each exactly once | 16/16, `|` inside text preserved |
| P1-disconnect | Client crashes (TCP reset) mid-message | Others get `LEFT`, partial message discarded, server keeps accepting | As expected |
| P1-quit | Clean `QUIT` | Socket closed by server, `LEFT` broadcast, slot reusable | As expected |
| P1-nonblocking | Idle connection does not block others | Another client joins in under 1 s | Joined in 0–5 ms across runs |
| T3-preview | Out-of-bounds move | `ERROR:INVALID_MOVE`, then `POS` with unchanged cell | As expected |

## Known limitations of the current tests

- All Part 1 runs used loopback networking on one machine. Fragmentation was forced by separate writes with `NoDelay` and 250 ms gaps; the framer's handling of arbitrary split points is covered by the byte-by-byte unit test.
- Terminal captures in `evidence/part-1/terminal-captures` were produced by driving real clients in `tmux`. Screenshots on the lab PCs are still to be taken by the group.
