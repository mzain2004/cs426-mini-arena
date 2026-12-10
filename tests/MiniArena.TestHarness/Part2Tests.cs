using System.Diagnostics;
using System.Threading.Channels;
using MiniArena.Server.Game;
using MiniArena.Shared.Game;
using MiniArena.Shared.Protocol;

namespace MiniArena.TestHarness;

public sealed class Part2Tests
{
    private const int RaceRounds = 100;
    private const int LoadClients = 4;
    private const int LoadMovePauseMs = 50;

    private readonly string _host;
    private readonly int _port;
    private readonly int _loadSeconds;

    public Part2Tests(string host, int port, int loadSeconds)
    {
        _host = host;
        _port = port;
        _loadSeconds = loadSeconds;
    }

    public IReadOnlyList<TestCase> All() => new[]
    {
        new TestCase("T3", "Moves off every edge of the grid are rejected and the client is resynchronised", OutOfBoundsOnAllEdges),
        new TestCase("T4-unit", $"GameState.TryClaimItem: 2 and 4 threads race for one item, {RaceRounds} rounds each", ClaimRaceInProcess),
        new TestCase("T4", $"Two clients step onto the same power-up at the same moment, {RaceRounds} rounds over TCP", ClaimRaceOverNetwork),
        new TestCase("T5", $"{LoadClients} clients move continuously for {_loadSeconds} s: items never above 6, no duplicate scoring, no deadlock", FourClientLoad)
    };

    public IReadOnlyList<TestCase> MatchTests() => new[]
    {
        new TestCase("P2-match", "Match timer ends with GAMEOVER|DRAW on a tie and GAMEOVER|name for a single leader, then scores reset", MatchEndsWithDrawThenWinner)
    };

    private async Task<string> OutOfBoundsOnAllEdges()
    {
        await using TestClient player = await TestClient.JoinAsync("edgewalker", _host, _port);
        var edges = new (Direction Dir, Func<TestClient, bool> AtEdge)[]
        {
            (Direction.Left, c => c.X == 0),
            (Direction.Up, c => c.Y == 0),
            (Direction.Right, c => c.X == GameRules.GridSize - 1),
            (Direction.Down, c => c.Y == GameRules.GridSize - 1)
        };

        foreach (var (direction, atEdge) in edges)
        {
            while (!atEdge(player))
            {
                if (!await player.StepAsync(direction))
                    throw new TestFailure($"Move {direction.ToWireName()} rejected before reaching the edge at ({player.X},{player.Y}).");
            }

            int x = player.X, y = player.Y;
            int mark = player.Mark();
            await player.SendLineAsync(ClientMessages.Move(direction));
            await player.WaitForAsync(mark, l => l == ErrorCodes.InvalidMove);
            await player.WaitForAsync(mark, l => l == $"{MessageTypes.Position}|{player.PlayerId}|edgewalker|{x}|{y}");
            if (player.X != x || player.Y != y)
                throw new TestFailure($"Position changed to ({player.X},{player.Y}) after a rejected move.");
        }
        return "At x=0, y=0, x=19 and y=19 the outward move got ERROR:INVALID_MOVE followed by POS with the unchanged cell.";
    }

    private Task<string> ClaimRaceInProcess()
    {
        var results = new List<string>();
        foreach (int threads in new[] { 2, 4 })
        {
            var events = Channel.CreateUnbounded<GameEvent>();
            var settings = new GameSettings(TimeSpan.FromHours(1), TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(500));
            var game = new GameState(settings, events.Writer, TimeProvider.System, new Random(42));
            var playerIds = new int[threads];
            for (int t = 0; t < threads; t++)
            {
                game.AddPlayer(sessionId: t + 1, $"racer{t}", out PlayerState? player);
                playerIds[t] = player!.Id;
            }

            var wins = new int[threads];
            var itemIds = new int[RaceRounds];
            var outcomes = new bool[RaceRounds, threads];
            var finished = new int[RaceRounds];
            int released = -1;

            // Workers spin on a shared round counter instead of blocking, so all of them call
            // TryClaimItem within the same few microseconds once a round is released.
            Thread[] workers = Enumerable.Range(0, threads).Select(t => new Thread(() =>
            {
                for (int round = 0; round < RaceRounds; round++)
                {
                    var spin = new SpinWait();
                    while (Volatile.Read(ref released) < round)
                        spin.SpinOnce(sleep1Threshold: -1);
                    outcomes[round, t] = game.TryClaimItem(playerIds[t], itemIds[round]);
                    Interlocked.Increment(ref finished[round]);
                }
            }) { IsBackground = true }).ToArray();
            foreach (Thread worker in workers)
                worker.Start();

            for (int round = 0; round < RaceRounds; round++)
            {
                ItemState item = game.SpawnItem() ?? throw new TestFailure("SpawnItem returned null with free cells.");
                itemIds[round] = item.Id;
                Volatile.Write(ref released, round);
                var spin = new SpinWait();
                while (Volatile.Read(ref finished[round]) < threads)
                    spin.SpinOnce(sleep1Threshold: -1);

                int winners = Enumerable.Range(0, threads).Count(t => outcomes[round, t]);
                if (winners != 1)
                    throw new TestFailure($"{threads} threads, round {round}: {winners} claims succeeded for item {item.Id}.");
                wins[Enumerable.Range(0, threads).First(t => outcomes[round, t])]++;
            }
            foreach (Thread worker in workers)
                worker.Join();

            GameSnapshot snapshot = game.GetSnapshot();
            int totalScore = snapshot.Players.Sum(p => p.Score);
            if (totalScore != RaceRounds)
                throw new TestFailure($"{threads} threads: total score {totalScore}, expected {RaceRounds}.");
            results.Add($"{threads} threads: 1 winner in all {RaceRounds} rounds, wins per thread [{string.Join(", ", wins)}], total score {totalScore}");
        }
        return Task.FromResult(string.Join("; ", results) + ".");
    }

    private async Task<string> ClaimRaceOverNetwork()
    {
        await using TestClient left = await TestClient.JoinAsync("racerL", _host, _port);
        await using TestClient right = await TestClient.JoinAsync("racerR", _host, _port);
        await Task.Delay(300);

        int leftWins = 0, rightWins = 0;
        for (int round = 0; round < RaceRounds; round++)
        {
            (int itemId, int ix, int iy, bool horizontal) = PickRaceTarget(left);
            // "left" approaches from the left (or from above), "right" from the right (or from below).
            (int lx, int ly, int rx, int ry) = horizontal ? (ix - 1, iy, ix + 1, iy) : (ix, iy - 1, ix, iy + 1);
            await WalkAroundAsync(left, lx, ly, (ix, iy));
            await WalkAroundAsync(right, rx, ry, (ix, iy));
            await SyncAsync(left, right, $"ready {round}");
            if (!left.Items().ContainsKey(itemId))
                throw new TestFailure($"Round {round}: item {itemId} vanished before the race.");

            int leftBefore = left.ScoreOf(left.PlayerId), rightBefore = left.ScoreOf(right.PlayerId);
            int leftMark = left.Mark(), rightMark = right.Mark();

            // Both writes are started back to back; alternating which goes first keeps either side from
            // being favoured by start order.
            Func<Task> leftMove = () => left.SendLineAsync(ClientMessages.Move(horizontal ? Direction.Right : Direction.Down));
            Func<Task> rightMove = () => right.SendLineAsync(ClientMessages.Move(horizontal ? Direction.Left : Direction.Up));
            await (round % 2 == 0 ? Task.WhenAll(leftMove(), rightMove()) : Task.WhenAll(rightMove(), leftMove()));

            string taken = await left.WaitForAsync(leftMark, l => l.StartsWith($"{MessageTypes.Taken}|{itemId}|", StringComparison.Ordinal));
            await right.WaitForAsync(rightMark, l => l == taken);
            int winnerId = int.Parse(taken.Split('|')[2]);
            TestClient winner = winnerId == left.PlayerId ? left : right;
            TestClient loser = winner == left ? right : left;
            int loserMark = loser == left ? leftMark : rightMark;
            await loser.WaitForAsync(loserMark, l => l == ErrorCodes.ItemTaken);
            await SyncAsync(left, right, $"done {round}");

            int takenCount = left.LinesSince(leftMark).Count(l => l.StartsWith($"{MessageTypes.Taken}|{itemId}|", StringComparison.Ordinal));
            int leftGain = left.ScoreOf(left.PlayerId) - leftBefore;
            int rightGain = left.ScoreOf(right.PlayerId) - rightBefore;
            if (takenCount != 1 || leftGain + rightGain != 1 || (winner == left ? leftGain : rightGain) != 1)
                throw new TestFailure($"Round {round}: TAKEN x{takenCount}, score gains L={leftGain} R={rightGain}.");
            if (left.Items().ContainsKey(itemId) || right.Items().ContainsKey(itemId))
                throw new TestFailure($"Round {round}: item {itemId} still visible after TAKEN.");

            if (winner == left) leftWins++; else rightWins++;
        }

        int[] duplicates = left.ItemsTakenMoreThanOnce();
        if (duplicates.Length > 0)
            throw new TestFailure($"Items announced as taken twice: {string.Join(", ", duplicates)}.");
        return $"{RaceRounds}/{RaceRounds} rounds: exactly one TAKEN and one point per round, loser always got ERROR:ITEM_TAKEN, item gone for both; wins racerL={leftWins}, racerR={rightWins}.";
    }

    private async Task<string> FourClientLoad()
    {
        var names = new[] { "load1", "load2", "load3", "load4" };
        var clients = new List<TestClient>();
        try
        {
            foreach (string name in names)
                clients.Add(await TestClient.JoinAsync(name, _host, _port));

            TestClient observer = clients[0];
            int startMark = observer.Mark();
            int takenBefore = observer.TotalTaken();
            var stop = Stopwatch.StartNew();
            var latencies = new List<double>();
            var latencyGate = new object();
            int moves = 0;

            await Task.WhenAll(clients.Select((client, index) => Task.Run(async () =>
            {
                var random = new Random(index + 1);
                while (stop.Elapsed.TotalSeconds < _loadSeconds)
                {
                    Direction direction = PickInsideDirection(client, random);
                    var timer = Stopwatch.StartNew();
                    await client.StepAsync(direction, timeoutMs: 5000);
                    timer.Stop();
                    lock (latencyGate)
                        latencies.Add(timer.Elapsed.TotalMilliseconds);
                    Interlocked.Increment(ref moves);
                    await Task.Delay(LoadMovePauseMs);
                }
            })));

            // A full chat round after the load proves every handler and the dispatcher are still running.
            int chatMark = observer.Mark();
            foreach (TestClient client in clients)
                await client.SendLineAsync(ClientMessages.Chat($"alive {client.Label}"));
            foreach (TestClient client in clients)
                await observer.WaitForAsync(chatMark, l => l.EndsWith($"|alive {client.Label}", StringComparison.Ordinal));

            int maxItems = observer.MaxItemsSeen;
            int minItemsAfterStart = MinItemCountSince(observer, startMark);
            int[] duplicates = observer.ItemsTakenMoreThanOnce();
            int collected = observer.TotalTaken() - takenBefore;
            int scoreSum = clients.Sum(c => observer.ScoreOf(c.PlayerId));
            double maxLatency = latencies.Max();
            double avgLatency = latencies.Average();

            if (maxItems > GameRules.MaxActiveItems)
                throw new TestFailure($"Observed {maxItems} items on the grid.");
            if (duplicates.Length > 0)
                throw new TestFailure($"Items taken more than once: {string.Join(", ", duplicates)}.");
            if (scoreSum != observer.TotalTaken())
                throw new TestFailure($"Sum of scores {scoreSum} differs from items taken {observer.TotalTaken()} (duplicate or lost scoring).");

            return $"{moves} moves in {_loadSeconds} s ({clients.Count} clients), {collected} power-ups collected; item count stayed within {minItemsAfterStart}-{maxItems}; " +
                   $"score total {scoreSum} = items taken; no item taken twice; move round-trip avg {avgLatency:F2} ms, max {maxLatency:F1} ms; chat round after load delivered.";
        }
        finally
        {
            foreach (TestClient client in clients)
                await client.DisposeAsync();
        }
    }

    private async Task<string> MatchEndsWithDrawThenWinner()
    {
        await using TestClient alpha = await TestClient.JoinAsync("alpha", _host, _port);
        await using TestClient beta = await TestClient.JoinAsync("beta", _host, _port);
        int matchLine = await alpha.WaitForIndexAsync(0, l => l.StartsWith(MessageTypes.Match + "|", StringComparison.Ordinal));
        int matchSeconds = int.Parse(alpha.LineAt(matchLine).Split('|')[1]);
        int timeout = (matchSeconds + 5) * 1000;

        int firstOver = await alpha.WaitForIndexAsync(0, l => l.StartsWith(MessageTypes.GameOver + "|", StringComparison.Ordinal), timeout);
        if (alpha.LineAt(firstOver) != $"{MessageTypes.GameOver}|{GameRules.DrawResult}")
            throw new TestFailure($"Expected a draw with 0-0, got '{alpha.LineAt(firstOver)}'.");
        await alpha.WaitForIndexAsync(firstOver, l => l.StartsWith(MessageTypes.Match + "|", StringComparison.Ordinal));

        (int itemId, int ix, int iy) = PickNearestItem(alpha);
        await WalkAroundAsync(alpha, ix, iy, avoid: null);
        await alpha.WaitForIndexAsync(firstOver, l => l.StartsWith($"{MessageTypes.Taken}|{itemId}|{alpha.PlayerId}", StringComparison.Ordinal));
        int alphaScore = alpha.ScoreOf(alpha.PlayerId);

        int secondOver = await alpha.WaitForIndexAsync(firstOver + 1, l => l.StartsWith(MessageTypes.GameOver + "|", StringComparison.Ordinal), timeout);
        if (alpha.LineAt(secondOver) != $"{MessageTypes.GameOver}|alpha")
            throw new TestFailure($"Expected GAMEOVER|alpha (alpha {alphaScore}, beta 0), got '{alpha.LineAt(secondOver)}'.");
        await beta.WaitForAsync(0, l => l == $"{MessageTypes.GameOver}|alpha");
        await alpha.WaitForIndexAsync(secondOver, l => l == $"{MessageTypes.Score}|{alpha.PlayerId}|0");
        await alpha.WaitForIndexAsync(secondOver, l => l.StartsWith(MessageTypes.Match + "|", StringComparison.Ordinal));
        return $"{matchSeconds} s matches: 0-0 ended with GAMEOVER|DRAW; in the next match alpha collected item {itemId} ({alphaScore}-0) and both clients got GAMEOVER|alpha; scores were reset to 0 and a new match started.";
    }

    /// <summary>
    /// Both clients chat and wait for both lines. The dispatcher delivers events in order, so once a client
    /// sees the other's chat it has also received every earlier update caused by that client.
    /// </summary>
    private static async Task SyncAsync(TestClient a, TestClient b, string tag)
    {
        int markA = a.Mark(), markB = b.Mark();
        await a.SendLineAsync(ClientMessages.Chat($"sync {tag} a"));
        await b.SendLineAsync(ClientMessages.Chat($"sync {tag} b"));
        foreach (string suffix in new[] { $"|sync {tag} a", $"|sync {tag} b" })
        {
            await a.WaitForAsync(markA, l => l.EndsWith(suffix, StringComparison.Ordinal));
            await b.WaitForAsync(markB, l => l.EndsWith(suffix, StringComparison.Ordinal));
        }
    }

    /// <summary>Picks an item with free grid cells on two opposite sides; horizontal if possible.</summary>
    private static (int Id, int X, int Y, bool Horizontal) PickRaceTarget(TestClient client)
    {
        foreach (var (id, (x, y)) in client.Items().OrderBy(e => e.Key))
        {
            if (x > 0 && x < GameRules.GridSize - 1)
                return (id, x, y, true);
            if (y > 0 && y < GameRules.GridSize - 1)
                return (id, x, y, false);
        }
        throw new TestFailure($"Only corner power-ups available: {string.Join(" ", client.Items().Select(e => $"{e.Key}@{e.Value}"))}.");
    }

    private static (int Id, int X, int Y) PickNearestItem(TestClient client)
    {
        var (id, (x, y)) = client.Items()
            .OrderBy(e => Math.Abs(e.Value.X - client.X) + Math.Abs(e.Value.Y - client.Y))
            .First();
        return (id, x, y);
    }

    /// <summary>
    /// Walks to (tx, ty) without stepping on <paramref name="avoid"/>. When the target shares a row with the
    /// avoided cell, the walk travels along a neighbouring row and steps into the target row last; when it
    /// shares a column, the same is done with a neighbouring column.
    /// </summary>
    private static async Task WalkAroundAsync(TestClient client, int tx, int ty, (int X, int Y)? avoid)
    {
        if (avoid is null)
        {
            await WalkAxisAsync(client, () => client.Y, ty, Direction.Up, Direction.Down);
            await WalkAxisAsync(client, () => client.X, tx, Direction.Left, Direction.Right);
            return;
        }

        var (ax, ay) = avoid.Value;
        if (ty == ay)
        {
            int detourRow = ay > 0 ? ay - 1 : ay + 1;
            if (client.X == ax && client.Y != detourRow)
                await client.StepAsync(client.X > 0 ? Direction.Left : Direction.Right);
            await WalkAxisAsync(client, () => client.Y, detourRow, Direction.Up, Direction.Down);
            await WalkAxisAsync(client, () => client.X, tx, Direction.Left, Direction.Right);
            await WalkAxisAsync(client, () => client.Y, ty, Direction.Up, Direction.Down);
        }
        else
        {
            int detourColumn = ax > 0 ? ax - 1 : ax + 1;
            if (client.Y == ay && client.X != detourColumn)
                await client.StepAsync(client.Y > 0 ? Direction.Up : Direction.Down);
            await WalkAxisAsync(client, () => client.X, detourColumn, Direction.Left, Direction.Right);
            await WalkAxisAsync(client, () => client.Y, ty, Direction.Up, Direction.Down);
            await WalkAxisAsync(client, () => client.X, tx, Direction.Left, Direction.Right);
        }
    }

    private static async Task WalkAxisAsync(TestClient client, Func<int> current, int target, Direction decrease, Direction increase)
    {
        while (current() != target)
        {
            if (!await client.StepAsync(current() > target ? decrease : increase))
                throw new TestFailure($"{client.Label}: unexpected INVALID_MOVE while walking.");
        }
    }

    private static Direction PickInsideDirection(TestClient client, Random random)
    {
        while (true)
        {
            var direction = (Direction)random.Next(4);
            (int dx, int dy) = direction.ToDelta();
            if (GameRules.IsInsideGrid(client.X + dx, client.Y + dy))
                return direction;
        }
    }

    private static int MinItemCountSince(TestClient observer, int mark)
    {
        var items = new HashSet<int>(observer.LinesSince(0).Take(mark)
            .Aggregate(new Dictionary<int, bool>(), (state, line) => Apply(state, line)).Keys);
        int min = items.Count;
        foreach (string line in observer.LinesSince(mark))
        {
            WireMessage message = WireMessage.Parse(line);
            if (message.Type == MessageTypes.Item)
                items.Add(int.Parse(message.Body.Split('|')[0]));
            else if (message.Type == MessageTypes.Taken)
            {
                items.Remove(int.Parse(message.Body.Split('|')[0]));
                min = Math.Min(min, items.Count);
            }
        }
        return min;

        static Dictionary<int, bool> Apply(Dictionary<int, bool> state, string line)
        {
            WireMessage message = WireMessage.Parse(line);
            if (message.Type == MessageTypes.Item)
                state[int.Parse(message.Body.Split('|')[0])] = true;
            else if (message.Type == MessageTypes.Taken)
                state.Remove(int.Parse(message.Body.Split('|')[0]));
            return state;
        }
    }
}
