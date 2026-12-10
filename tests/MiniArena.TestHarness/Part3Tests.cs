using System.Diagnostics;
using System.Threading.Channels;
using MiniArena.Server.Game;
using MiniArena.Shared.Game;
using MiniArena.Shared.Protocol;

namespace MiniArena.TestHarness;

public sealed record ClusterTarget(string Host, int PortA, int PortB, int ClusterA, int ClusterB, int? PidA);

/// <summary>T6, T7 and T8 of the brief's test plan, plus the in-process tie-break table behind T7.</summary>
public sealed class Part3Tests
{
    private const int RaceRounds = 40;
    private const int SettleMs = 2500;
    private const int QuietAfterWalkMs = 1000;
    private const int FailoverLimitMs = 5000;

    private readonly ClusterTarget _t;

    public Part3Tests(ClusterTarget target)
    {
        _t = target;
    }

    public IReadOnlyList<TestCase> ConsistencyTests() => new[]
    {
        new TestCase("T6", "Four players on two nodes play 8 s; primary and backup then hold identical players, positions, scores and items", () => Drained(StatesMatchAfterPlay)),
        new TestCase("T7-unit", "Claim conflict resolved by Lamport timestamp, then node ID, with rollback of the loser (two GameState replicas, no sockets)", TieBreakTable)
    };

    public IReadOnlyList<TestCase> ClaimRaceTests() => new[]
    {
        new TestCase("T7", $"One player on each node steps onto the same power-up at once, {RaceRounds} rounds, peer link delayed so both CLAIMs cross", () => Drained(SimultaneousClaimAtBothNodes))
    };

    public IReadOnlyList<TestCase> JoinRaceTests() => new[]
    {
        new TestCase("X1", "Extension: joins accepted at both nodes at once (fifth player, same name) are resolved identically on both nodes", () => Drained(JoinConflicts))
    };

    public IReadOnlyList<TestCase> FailoverTests() => new[]
    {
        new TestCase("T8", "Primary killed (SIGKILL) during play; its clients reconnect to the backup within 5 s with name, position and score", () => Drained(PrimaryKilledDuringPlay))
    };

    // ---- T6 ----------------------------------------------------------------------------------------------

    private async Task<string> StatesMatchAfterPlay()
    {
        var players = new List<TestClient>
        {
            await TestClient.JoinAsync("anna", _t.Host, _t.PortA),
            await TestClient.JoinAsync("bilal", _t.Host, _t.PortA),
            await TestClient.JoinAsync("chen", _t.Host, _t.PortB),
            await TestClient.JoinAsync("dana", _t.Host, _t.PortB)
        };
        try
        {
            await Task.WhenAll(players.Select(p => CollectForAsync(p, 8000)));
            await Task.Delay(SettleMs);

            (NodeState a, NodeState b, bool equal) = await ClusterProbe.WaitForEqualAsync(_t.Host, _t.ClusterA, _t.ClusterB, 2000);
            if (!equal)
                throw new TestFailure("Node states differ after play:\n" + ClusterProbe.Describe(a, b));
            if (a.PlayerCount != 4)
                throw new TestFailure($"Expected 4 players on both nodes, found {a.PlayerCount}.");
            Dictionary<int, (string Name, int X, int Y, int Score)> map = a.PlayerMap();
            int totalScore = map.Values.Sum(p => p.Score);
            if (totalScore == 0)
                throw new TestFailure("No point was scored during the play phase, so scores were not exercised.");

            foreach (TestClient client in players)
            {
                (string name, int x, int y, _) = map[client.PlayerId];
                if (client.X != x || client.Y != y)
                    throw new TestFailure($"{client.Label}: client saw ({client.X},{client.Y}) but both nodes hold ({x},{y}).");
                foreach ((int id, (_, _, _, int score)) in map)
                {
                    if (client.ScoreOf(id) != score)
                        throw new TestFailure($"{client.Label}: client saw score {client.ScoreOf(id)} for player {id}, nodes hold {score}.");
                }
                if (!client.Items().Keys.ToHashSet().SetEquals(a.ItemIds()))
                    throw new TestFailure($"{client.Label}: client's power-ups differ from the nodes' [{a.Items}].");
                if (client.ItemsTakenMoreThanOnce().Length > 0)
                    throw new TestFailure($"{client.Label}: a power-up was announced as TAKEN twice.");
            }
            return $"Hash {a.Hash} on both nodes; 4 players, {a.ItemCount} power-ups, scores [{string.Join(", ", map.Values.Select(p => $"{p.Name} {p.Score}"))}] " +
                   $"(total {totalScore}); every client's view equals both nodes; replication sequence A {a.ReplicationSequence}, B {b.ReplicationSequence}.";
        }
        finally
        {
            foreach (TestClient p in players)
                await p.DisposeAsync();
        }
    }

    // ---- T7 ----------------------------------------------------------------------------------------------

    private async Task<string> SimultaneousClaimAtBothNodes()
    {
        await using TestClient onA = await TestClient.JoinAsync("racerA", _t.Host, _t.PortA);
        await using TestClient onB = await TestClient.JoinAsync("racerB", _t.Host, _t.PortB);
        int winsA = 0, winsB = 0, attempts = 0;

        for (int round = 0; round < RaceRounds; round++)
        {
            (int itemId, Direction entry) = await PositionBothNextToOneItemAsync(onA, onB);
            attempts++;
            (NodeState before, _, _) = await ClusterProbe.WaitForEqualAsync(_t.Host, _t.ClusterA, _t.ClusterB, 3000);
            var scoresBefore = before.PlayerMap();

            // Every second round racerA first posts three chat lines. Each is a replicated event that advances node A's
            // Lamport clock while the peer link still holds them back, so node B then claims with the lower timestamp.
            // In the other rounds whichever node's clock happens to be lower wins.
            int markA = onA.Mark(), markB = onB.Mark();
            bool bClockBehind = round % 2 == 1;
            if (bClockBehind)
            {
                for (int line = 0; line < 3; line++)
                    await onA.SendLineAsync(ClientMessages.Chat($"tick {line}"));
                await Task.Delay(30);
            }
            string move = ClientMessages.Move(entry);
            await Task.WhenAll(onA.SendLineAsync(move), onB.SendLineAsync(move));

            string where = $"round {round}, item {itemId}, A at ({onA.X},{onA.Y}), B at ({onB.X},{onB.Y})";
            string taken = await WaitOrFailAsync(onA, markA, l => l.StartsWith($"{MessageTypes.Taken}|{itemId}|", StringComparison.Ordinal), $"TAKEN not seen by racerA, {where}");
            await WaitOrFailAsync(onB, markB, l => l.StartsWith($"{MessageTypes.Taken}|{itemId}|", StringComparison.Ordinal), $"TAKEN not seen by racerB, {where}");
            int winner = int.Parse(taken.Split('|')[2]);
            TestClient won = winner == onA.PlayerId ? onA : onB;
            TestClient lost = won == onA ? onB : onA;
            int lostMark = lost == onA ? markA : markB;
            int wonMark = won == onA ? markA : markB;

            await WaitOrFailAsync(lost, lostMark, l => l == ErrorCodes.ItemTaken, $"loser {lost.Label} got no ERROR:ITEM_TAKEN, {where}");
            if (won.LinesSince(wonMark).Contains(ErrorCodes.ItemTaken))
                throw new TestFailure($"Round {round}: the winning player also received ERROR:ITEM_TAKEN.");

            (NodeState a, NodeState b, bool equal) = await ClusterProbe.WaitForEqualAsync(_t.Host, _t.ClusterA, _t.ClusterB, 3000);
            if (!equal)
                throw new TestFailure($"Round {round}: nodes disagree after the race:\n" + ClusterProbe.Describe(a, b));
            var scoresAfter = a.PlayerMap();
            if (scoresAfter[won.PlayerId].Score != scoresBefore[won.PlayerId].Score + 1
                || scoresAfter[lost.PlayerId].Score != scoresBefore[lost.PlayerId].Score)
                throw new TestFailure($"Round {round}: winner {won.Label} must gain exactly 1 and loser 0; scores were {scoresBefore[won.PlayerId].Score}->{scoresAfter[won.PlayerId].Score} and {scoresBefore[lost.PlayerId].Score}->{scoresAfter[lost.PlayerId].Score}.");
            if (a.ItemIds().Contains(itemId))
                throw new TestFailure($"Round {round}: item {itemId} is still on the grid after being taken.");

            if (won == onA) winsA++; else winsB++;
        }
        if (onA.ItemsTakenMoreThanOnce().Length > 0 || onB.ItemsTakenMoreThanOnce().Length > 0)
            throw new TestFailure("A power-up was announced as TAKEN twice.");
        return $"{attempts} simultaneous claims: every round exactly one player scored (node A won {winsA}, node B won {winsB}), the other got ERROR:ITEM_TAKEN, " +
               "and both nodes ended with the same hash. The per-round Lamport comparison is in the server logs.";
    }

    private static async Task<string> WaitOrFailAsync(TestClient client, int mark, Func<string, bool> match, string failure)
    {
        try
        {
            return await client.WaitForAsync(mark, match, 3000);
        }
        catch (TestFailure)
        {
            throw new TestFailure(failure);
        }
    }

    /// <summary>Walks both players to the same cell next to one power-up and returns that item with the move that enters it.</summary>
    private async Task<(int ItemId, Direction Entry)> PositionBothNextToOneItemAsync(TestClient onA, TestClient onB)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            var items = onA.Items();
            if (items.Count == 0 || !items.Keys.ToHashSet().SetEquals(onB.Items().Keys))
            {
                await Task.Delay(500);
                continue;
            }

            (int itemId, (int ix, int iy)) = items.OrderBy(i => i.Key).First();
            (int nx, int ny, Direction entry) = ix > 0 ? (ix - 1, iy, Direction.Right) : (ix + 1, iy, Direction.Left);
            await Task.WhenAll(WalkToAsync(onA, nx, ny), WalkToAsync(onB, nx, ny));

            // Power-ups collected on the way finish their handshake up to two link delays later; let them settle.
            await Task.Delay(QuietAfterWalkMs);
            if (onA.Items().ContainsKey(itemId) && onB.Items().ContainsKey(itemId))
                return (itemId, entry);
        }
        throw new TestFailure("Could not bring both players next to the same power-up.");
    }

    // ---- X1 (join conflicts, an extension of the brief) ----------------------------------------------------

    private async Task<string> JoinConflicts()
    {
        var steady = new List<TestClient>
        {
            await TestClient.JoinAsync("steady1", _t.Host, _t.PortA),
            await TestClient.JoinAsync("steady2", _t.Host, _t.PortA),
            await TestClient.JoinAsync("steady3", _t.Host, _t.PortB)
        };
        var late = new List<TestClient>();
        try
        {
            await Task.Delay(SettleMs);

            // Both nodes see only three players, so each accepts its own newcomer; together that is five.
            Task<TestClient> joinA = TestClient.JoinAsync("lateA", _t.Host, _t.PortA);
            Task<TestClient> joinB = TestClient.JoinAsync("lateB", _t.Host, _t.PortB);
            late.AddRange(await Task.WhenAll(joinA, joinB));
            await Task.Delay(SettleMs);

            (NodeState a, NodeState b, bool equal) = await ClusterProbe.WaitForEqualAsync(_t.Host, _t.ClusterA, _t.ClusterB, 3000);
            if (!equal || a.PlayerCount != GameRules.MaxPlayers)
                throw new TestFailure($"After the fifth-player race both nodes must hold {GameRules.MaxPlayers} players with equal state:\n" + ClusterProbe.Describe(a, b));
            int evicted = late.Count(c => c.LinesSince(0).Contains(ErrorCodes.ServerFull));
            if (evicted != 1)
                throw new TestFailure($"Exactly one of the two newcomers must receive ERROR:SERVER_FULL, {evicted} did.");
            TestClient loser = late.Single(c => c.LinesSince(0).Contains(ErrorCodes.ServerFull));
            if (!await loser.WaitForCloseAsync())
                throw new TestFailure($"{loser.Label} was told SERVER_FULL but its connection stayed open.");
            string fullResult = $"fifth-player race: {loser.Label} evicted with ERROR:SERVER_FULL, both nodes hold 4 players (hash {a.Hash})";

            foreach (TestClient c in late)
                await c.DisposeAsync();
            late.Clear();
            await Task.Delay(SettleMs);

            // Same name on both nodes at once (three players are present, so capacity is not the issue).
            Task<TestClient> twinA = TestClient.JoinAsync("twin", _t.Host, _t.PortA);
            Task<TestClient> twinB = TestClient.JoinAsync("twin", _t.Host, _t.PortB);
            late.AddRange(await Task.WhenAll(twinA, twinB));
            await Task.Delay(SettleMs);

            (a, b, equal) = await ClusterProbe.WaitForEqualAsync(_t.Host, _t.ClusterA, _t.ClusterB, 3000);
            if (!equal || a.PlayerMap().Values.Count(p => p.Name == "twin") != 1)
                throw new TestFailure("After the same-name race both nodes must hold exactly one 'twin' and equal state:\n" + ClusterProbe.Describe(a, b));
            int renamed = late.Count(c => c.LinesSince(0).Contains(ErrorCodes.InvalidName));
            if (renamed != 1)
                throw new TestFailure($"Exactly one of the two 'twin' clients must receive ERROR:INVALID_NAME, {renamed} did.");
            return $"{fullResult}; same-name race: one 'twin' kept, the other got ERROR:INVALID_NAME, both nodes hold the same {a.PlayerCount} players (hash {a.Hash}).";
        }
        finally
        {
            foreach (TestClient c in steady.Concat(late))
                await c.DisposeAsync();
        }
    }

    // ---- T8 ----------------------------------------------------------------------------------------------

    private async Task<string> PrimaryKilledDuringPlay()
    {
        if (_t.PidA is null)
            throw new TestFailure("NOT RUN: pass --pid-a with the process id of node A so the harness can kill it.");

        var victims = new List<TestClient>
        {
            await TestClient.JoinAsync("kira", _t.Host, _t.PortA),
            await TestClient.JoinAsync("liam", _t.Host, _t.PortA)
        };
        TestClient bystander = await TestClient.JoinAsync("maya", _t.Host, _t.PortB);
        var everyone = victims.Append(bystander).ToList();
        var rejoined = new List<JoinedConnection>();
        try
        {
            await Task.WhenAll(everyone.Select(p => CollectForAsync(p, 8000)));
            await Task.Delay(SettleMs);
            (NodeState a, NodeState b, bool equal) = await ClusterProbe.WaitForEqualAsync(_t.Host, _t.ClusterA, _t.ClusterB, 2000);
            if (!equal)
                throw new TestFailure("Nodes differed before the kill, so recovery cannot be judged:\n" + ClusterProbe.Describe(a, b));

            var expected = victims.ToDictionary(v => v.Label, v => (v.PlayerId, v.X, v.Y, Score: v.ScoreOf(v.PlayerId)));
            if (expected.Values.Sum(e => e.Score) == 0)
                throw new TestFailure("The players owned by node A had no points to preserve; the check would be empty.");

            var servers = new[] { new ServerEndpoint(_t.Host, _t.PortA), new ServerEndpoint(_t.Host, _t.PortB) };
            var killTimer = Stopwatch.StartNew();
            using (Process nodeA = Process.GetProcessById(_t.PidA.Value))
            {
                nodeA.Kill(entireProcessTree: true);
            }

            // Each victim tries the nodes in turn exactly like the game client does (FailoverConnector), beginning with the other node.
            var restored = await Task.WhenAll(victims.Select(v => ReconnectAsync(v, servers, expected[v.Label], killTimer)));
            rejoined.AddRange(restored.Select(r => r.Connection));

            var details = new List<string>();
            foreach ((string name, long elapsedMs, string detail, _) in restored)
            {
                if (elapsedMs > FailoverLimitMs)
                    throw new TestFailure($"{name} needed {elapsedMs} ms to reconnect (limit {FailoverLimitMs} ms).");
                details.Add(detail);
            }

            await Task.Delay(SettleMs);
            NodeState survivor = await ClusterProbe.QueryAsync(_t.Host, _t.ClusterB);
            if (survivor.PlayerCount != 3)
                throw new TestFailure($"Survivor holds {survivor.PlayerCount} players, expected 3: {survivor}");
            if (survivor.ItemCount is < GameRules.MinActiveItems or > GameRules.MaxActiveItems)
                throw new TestFailure($"Survivor has {survivor.ItemCount} power-ups, expected {GameRules.MinActiveItems}-{GameRules.MaxActiveItems}: {survivor}");
            return $"Node A killed with SIGKILL after hash {a.Hash} on both nodes. " + string.Join(" ", details) +
                   $" Survivor B then holds 3 players and {survivor.ItemCount} power-ups and reports peer {survivor.Phase}.";
        }
        finally
        {
            foreach (JoinedConnection connection in rejoined)
                await connection.DisposeAsync();
            foreach (TestClient p in everyone)
                await p.DisposeAsync();
        }
    }

    private async Task<(string Name, long ElapsedMs, string Detail, JoinedConnection Connection)> ReconnectAsync(
        TestClient victim, ServerEndpoint[] servers, (int PlayerId, int X, int Y, int Score) expected, Stopwatch sinceKill)
    {
        JoinOutcome outcome = await FailoverConnector.JoinAsync(servers, first: 1, victim.Label, TimeSpan.FromSeconds(10), CancellationToken.None);
        long elapsed = sinceKill.ElapsedMilliseconds;
        if (outcome.Joined is null)
            throw new TestFailure($"{victim.Label} could not reconnect: {outcome.Detail}");

        JoinedConnection joined = outcome.Joined;
        string[] welcome = joined.WelcomeLine.Split('|');
        int id = int.Parse(welcome[1]), x = int.Parse(welcome[2]), y = int.Parse(welcome[3]);
        if (joined.Endpoint != servers[1])
            throw new TestFailure($"{victim.Label} ended up on {joined.Endpoint}, expected node B.");
        if (id != expected.PlayerId || x != expected.X || y != expected.Y)
            throw new TestFailure($"{victim.Label}: before the kill #{expected.PlayerId} at ({expected.X},{expected.Y}); after reconnecting #{id} at ({x},{y}).");

        int score = -1;
        using var timeout = new CancellationTokenSource(2000);
        while (score < 0 && await joined.Incoming.MoveNextAsync().AsTask().WaitAsync(timeout.Token))
        {
            string[] f = joined.Incoming.Current.Split('|');
            if (f[0] == MessageTypes.Score && int.Parse(f[1]) == id)
                score = int.Parse(f[2]);
        }
        if (score != expected.Score)
            throw new TestFailure($"{victim.Label}: score was {expected.Score} before the kill and {score} after reconnecting.");

        await joined.Connection.WriteLineAsync(ClientMessages.Move(x > 0 ? Direction.Left : Direction.Right), CancellationToken.None);
        using var moveTimeout = new CancellationTokenSource(2000);
        while (await joined.Incoming.MoveNextAsync().AsTask().WaitAsync(moveTimeout.Token))
        {
            if (joined.Incoming.Current.StartsWith($"{MessageTypes.Position}|{id}|", StringComparison.Ordinal))
                return (victim.Label, elapsed, $"{victim.Label} rejoined node B in {elapsed} ms as #{id} at ({x},{y}) with score {score} (unchanged) and could move.", joined);
        }
        throw new TestFailure($"{victim.Label}: no POS after the first move on the surviving node.");
    }

    // ---- tie-break table ---------------------------------------------------------------------------------

    private Task<string> TieBreakTable()
    {
        var rows = new List<string>();
        foreach ((string label, long clockA, long clockB, char expectedWinner) in new[]
                 {
                     ("A has the lower timestamp", 10L, 200L, 'A'),
                     ("B has the lower timestamp", 200L, 10L, 'B'),
                     ("equal timestamps, lower node ID wins", 500L, 500L, 'A')
                 })
        {
            using var pair = new ReplicaPair();
            pair.SetClocks(clockA, clockB);
            ClaimTicket ticketA = pair.ClaimOnA();
            ClaimTicket ticketB = pair.ClaimOnB();

            ClaimDecision atB = pair.B.ReceiveClaim(ticketA);
            ClaimDecision atA = pair.A.ReceiveClaim(ticketB);
            ClaimCompletion onA = pair.A.CompleteClaim(pair.ItemId, atB.Reply == ClaimReply.Ack ? ClaimOutcome.Acknowledged : ClaimOutcome.Rejected);
            ClaimCompletion onB = pair.B.CompleteClaim(pair.ItemId, atA.Reply == ClaimReply.Ack ? ClaimOutcome.Acknowledged : ClaimOutcome.Rejected);

            char winner = onA == ClaimCompletion.Awarded ? 'A' : onB == ClaimCompletion.Awarded ? 'B' : '?';
            if (winner != expectedWinner || (onA == ClaimCompletion.Awarded) == (onB == ClaimCompletion.Awarded))
                throw new TestFailure($"{label}: timestamps A={ticketA.Lamport} B={ticketB.Lamport}, expected {expectedWinner} to win exclusively but A={onA}, B={onB}.");
            if (pair.LostClaimNoticesOn(winner == 'A' ? 'B' : 'A') != 1 || pair.LostClaimNoticesOn(winner) != 0)
                throw new TestFailure($"{label}: the loser must get exactly one ERROR:ITEM_TAKEN notice and the winner none.");

            pair.Pump();
            StateReport stateA = pair.A.DescribeState(), stateB = pair.B.DescribeState();
            if (stateA.Hash != stateB.Hash)
                throw new TestFailure($"{label}: replicas differ after the claim: A {stateA.Hash} [{stateA.Players}] [{stateA.Items}] vs B {stateB.Hash} [{stateB.Players}] [{stateB.Items}].");
            int scoreSum = pair.A.GetSnapshot().Players.Sum(p => p.Score);
            if (scoreSum != 1)
                throw new TestFailure($"{label}: total score {scoreSum}, expected exactly 1.");
            rows.Add($"{label}: ts A={ticketA.Lamport}/B={ticketB.Lamport} -> {winner} awarded, {(winner == 'A' ? 'B' : 'A')} rolled back, hash {stateA.Hash} equal");
        }
        return Task.FromResult(string.Join("; ", rows) + ".");
    }

    /// <summary>Two replicas wired by hand: events one produces are applied to the other, as the peer link would.</summary>
    private sealed class ReplicaPair : IDisposable
    {
        private readonly Channel<GameEvent> _eventsA = Channel.CreateUnbounded<GameEvent>();
        private readonly Channel<GameEvent> _eventsB = Channel.CreateUnbounded<GameEvent>();
        private readonly List<GameEvent> _seenByA = new();
        private readonly List<GameEvent> _seenByB = new();
        private readonly List<GameEvent> _unsentA = new();
        private readonly List<GameEvent> _unsentB = new();
        private readonly int _playerA, _playerB;

        public ReplicaPair()
        {
            var settingsA = new GameSettings(TimeSpan.FromHours(1), TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(250), "A", 1, 2);
            var settingsB = settingsA with { NodeId = "B", FirstPlayerId = 2 };
            A = new GameState(settingsA, _eventsA.Writer, TimeProvider.System, new Random(1));
            B = new GameState(settingsB, _eventsB.Writer, TimeProvider.System, new Random(2));
            B.SetAuthority(false);

            A.AddPlayer(sessionId: 1, "alpha", out PlayerState? playerA);
            _playerA = playerA!.Id;
            A.Tick();
            Pump();
            B.AddPlayer(sessionId: 1, "beta", out PlayerState? playerB);
            _playerB = playerB!.Id;
            Pump();
            A.SetPeerAlive(true);
            B.SetPeerAlive(true);
            ItemId = A.GetSnapshot().Items.OrderBy(i => i.Id).First().Id;
        }

        public GameState A { get; }
        public GameState B { get; }
        public int ItemId { get; }

        /// <summary>Raises each replica's Lamport clock by receiving a message stamped with the given time, as any peer message would.</summary>
        public void SetClocks(long clockA, long clockB)
        {
            A.ApplyRemote(new ChatPosted(_playerB, "beta", "clock"), clockA - 1);
            B.ApplyRemote(new ChatPosted(_playerA, "alpha", "clock"), clockB - 1);
            Drain();
        }

        public ClaimTicket ClaimOnA() => Claim(A, _playerA, _eventsA);
        public ClaimTicket ClaimOnB() => Claim(B, _playerB, _eventsB);

        private ClaimTicket Claim(GameState game, int playerId, Channel<GameEvent> events)
        {
            game.TryClaimItem(playerId, ItemId);
            Drain();
            return (game == A ? _seenByA : _seenByB).OfType<ClaimRequested>().Last().Ticket;
        }

        public int LostClaimNoticesOn(char node)
        {
            Drain();
            return (node == 'A' ? _seenByA : _seenByB).OfType<ClaimLost>().Count();
        }

        /// <summary>Delivers every replicated event each node has produced to the other, until neither has more.</summary>
        public void Pump()
        {
            do
            {
                Drain();
                List<GameEvent> fromA = _unsentA.ToList(), fromB = _unsentB.ToList();
                _unsentA.Clear();
                _unsentB.Clear();
                foreach (GameEvent e in fromA.Where(e => e.ReplicationSequence != 0))
                    B.ApplyRemote(e, e.Lamport);
                foreach (GameEvent e in fromB.Where(e => e.ReplicationSequence != 0))
                    A.ApplyRemote(e, e.Lamport);
            }
            while (_eventsA.Reader.Count > 0 || _eventsB.Reader.Count > 0);
        }

        private void Drain()
        {
            while (_eventsA.Reader.TryRead(out GameEvent? a))
            {
                _seenByA.Add(a);
                _unsentA.Add(a);
            }
            while (_eventsB.Reader.TryRead(out GameEvent? b))
            {
                _seenByB.Add(b);
                _unsentB.Add(b);
            }
        }

        public void Dispose()
        {
            _eventsA.Writer.TryComplete();
            _eventsB.Writer.TryComplete();
        }
    }

    // ---- helpers -----------------------------------------------------------------------------------------

    /// <summary>Runs a test, then waits until both nodes have dropped its players so the next test starts with free slots.</summary>
    private async Task<string> Drained(Func<Task<string>> test)
    {
        string result = await test();
        var deadline = DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow < deadline)
        {
            int total = 0;
            foreach (int port in new[] { _t.ClusterA, _t.ClusterB })
            {
                try
                {
                    total += (await ClusterProbe.QueryAsync(_t.Host, port)).PlayerCount;
                }
                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or OperationCanceledException)
                {
                    // A node that is down (T8) holds no players.
                }
            }
            if (total == 0)
                break;
            await Task.Delay(200);
        }
        return result;
    }

    private static async Task WalkToAsync(TestClient client, int targetX, int targetY)
    {
        for (int steps = 0; client.X != targetX || client.Y != targetY; steps++)
        {
            if (steps > 3 * GameRules.GridSize)
                throw new TestFailure($"{client.Label} could not reach ({targetX},{targetY}) from ({client.X},{client.Y}).");
            Direction direction = client.X < targetX ? Direction.Right : client.X > targetX ? Direction.Left : client.Y < targetY ? Direction.Down : Direction.Up;
            await client.StepAsync(direction);
        }
    }

    /// <summary>Steps toward the nearest known power-up for the given time, so players score by moving like a real client would.</summary>
    private static async Task CollectForAsync(TestClient client, int milliseconds)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);
        while (DateTime.UtcNow < deadline)
        {
            var items = client.Items();
            if (items.Count == 0)
            {
                await Task.Delay(100);
                continue;
            }
            (int ix, int iy) = items.Values.OrderBy(i => Math.Abs(i.X - client.X) + Math.Abs(i.Y - client.Y)).First();
            Direction direction = client.X < ix ? Direction.Right : client.X > ix ? Direction.Left : client.Y < iy ? Direction.Down : Direction.Up;
            await client.StepAsync(direction);
            await Task.Delay(30);
        }
    }
}
