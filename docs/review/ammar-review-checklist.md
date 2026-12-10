# Code review checklist for Ammar Bhatti (243641)

About 20 minutes. Scope: the client, reconnect logic and test harness. Read the code, tick what you checked, and write one line of what you found. Be honest: a tick means you read it and can explain it. Anything you cannot explain, ask Zain before the viva. When finished, tell Zain what to enter in `AI_USAGE.md`; that row stays blank until you do.

Run first (2 min): `dotnet build MiniArena.sln -c Release`, then start both nodes and two clients as in the README "Two-node demo".

## Client (`src/MiniArena.Client`, 8 min)

- [ ] `GameClient.cs`: find where `JOIN` is sent and where the client waits for `WELCOME` or an error. What does the player see when the server is full?
- [ ] `GameClient.cs`: which two tasks run after joining and why does neither block the other?
- [ ] `GameClient.cs`: follow the reconnect loop. When does it start, how often does it retry, and when does it give up (5 s)?
- [ ] `GameView.cs`: what is locked and why (receive task and input task both touch it)?
- [ ] `ConsoleRenderer.cs`: how are yourself (`@`), other players and power-ups drawn? What happens with two names starting with the same letter?
- [ ] `ClientConfig.cs`, `config/client.json`: where do the server list and `ReconnectSeconds` come from?

## Reconnect (`src/MiniArena.Shared/Protocol/FailoverConnector.cs`, 5 min)

- [ ] How does it rotate through the endpoints and re-send `JOIN|name`?
- [ ] What are the three failure outcomes (`ServerFull`, `NameInUse`, `Unreachable`) and what does the client do for each?
- [ ] On the server side (`GameState.AddPlayer`), how does the same name resume the old ID, position and score? What is the weakness (name only, no authentication)?

## Test harness (`tests/MiniArena.TestHarness`, 5 min)

- [ ] `TestClient.cs`: how does it send raw bytes for the framing test (T2)?
- [ ] `Part1Tests.cs` T1: what exactly is asserted about the fifth client?
- [ ] `Part3Tests.cs` T8: how is node A killed, how is the 5 s limit measured, and what is compared afterwards?
- [ ] `Part3Tests.cs` T7: why is `--peer-delay-ms` used?

## Be ready to answer (viva)

1. Why does the client wait for `WELCOME` before drawing anything?
2. What happens on the client when node A is killed during a match?
3. Why can a test pass on loopback and still not prove behaviour on a real network?

Notes (anything unclear, anything you would change):

