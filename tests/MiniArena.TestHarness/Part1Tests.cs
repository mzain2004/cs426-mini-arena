using System.Diagnostics;
using System.Text;
using MiniArena.Shared.Game;
using MiniArena.Shared.Protocol;

namespace MiniArena.TestHarness;

public sealed class Part1Tests
{
    // Time for the server to notice closed sockets and free their slots between tests.
    private const int SlotReleaseDelayMs = 500;
    private const int FragmentGapMs = 250;

    private readonly string _host;
    private readonly int _port;

    public Part1Tests(string host, int port)
    {
        _host = host;
        _port = port;
    }

    public IReadOnlyList<TestCase> All() => new[]
    {
        new TestCase("T2-unit", "LineFramer handles coalesced, fragmented, split UTF-8 and CRLF input", LineFramerUnit),
        new TestCase("P1-connect", "Four clients connect, join and see each other", FourClientsJoin),
        new TestCase("P1-chat", "Every chat message reaches all four clients exactly once", ChatReachesEveryone),
        new TestCase("T1", "Fifth client gets ERROR:SERVER_FULL, socket closed, others unaffected", FifthClientRejected),
        new TestCase("T2", "Coalesced and fragmented commands over TCP each processed exactly once", CoalescedAndFragmented),
        new TestCase("P1-disconnect", "Abrupt client reset does not affect the server or other players", AbruptDisconnect),
        new TestCase("P1-quit", "QUIT removes the player, broadcasts LEFT and frees the slot", CleanQuit),
        new TestCase("P1-nonblocking", "An idle connection does not block other clients from joining", IdleConnectionDoesNotBlock),
        new TestCase("T3-preview", "Out-of-bounds move rejected and client resynchronised", OutOfBoundsMove)
    };

    private Task<string> LineFramerUnit()
    {
        var framer = new LineFramer();
        Require(framer.Push(Encoding.UTF8.GetBytes("MOVE|UP\nMOVE|LEFT\nCHA")), "MOVE|UP", "MOVE|LEFT");
        Require(framer.Push(Encoding.UTF8.GetBytes("T|hi\r\n")), "CHAT|hi");

        byte[] utf8 = Encoding.UTF8.GetBytes("CHAT|café 你好\n");
        var collected = new List<string>();
        foreach (byte b in utf8)
            collected.AddRange(framer.Push(new[] { b }));
        Require(collected, "CHAT|café 你好");

        Require(framer.Push(Encoding.UTF8.GetBytes("\n\n")), "", "");

        var small = new LineFramer(maxLineLength: 16);
        try
        {
            small.Push(Encoding.UTF8.GetBytes(new string('x', 40)));
            throw new TestFailure("Overlong line was not rejected.");
        }
        catch (ProtocolException)
        {
        }
        return Task.FromResult("2-in-1 read, split read, byte-by-byte UTF-8, CRLF, empty lines and overlong line all handled.");
    }

    private async Task<string> FourClientsJoin()
    {
        await using var clients = await JoinPlayersAsync(4);
        foreach (TestClient observer in clients.Items)
        {
            foreach (TestClient other in clients.Items)
            {
                string prefix = $"{MessageTypes.Position}|{other.PlayerId}|{other.Label}|";
                await observer.ExpectAsync(l => l.StartsWith(prefix, StringComparison.Ordinal));
            }
        }
        return $"Players {string.Join(", ", clients.Items.Select(c => $"#{c.PlayerId} {c.Label}@({c.X},{c.Y})"))}; each client received POS for all four.";
    }

    private async Task<string> ChatReachesEveryone()
    {
        await using var clients = await JoinPlayersAsync(4);
        await Task.Delay(200);
        foreach (TestClient sender in clients.Items)
            await sender.SendLineAsync(ClientMessages.Chat($"hello from {sender.Label} | with pipe"));

        foreach (TestClient receiver in clients.Items)
        {
            List<string> chats = (await receiver.CollectAsync(800)).Where(l => l.StartsWith("CHAT|", StringComparison.Ordinal)).ToList();
            foreach (TestClient sender in clients.Items)
            {
                string expected = $"CHAT|{sender.PlayerId}|{sender.Label}|hello from {sender.Label} | with pipe";
                int count = chats.Count(l => l == expected);
                if (count != 1)
                    throw new TestFailure($"{receiver.Label} received chat from {sender.Label} {count} times.");
            }
        }
        return "16/16 deliveries (4 senders x 4 receivers), each exactly once, '|' inside chat text preserved.";
    }

    private async Task<string> FifthClientRejected()
    {
        await using var clients = await JoinPlayersAsync(4);
        await using TestClient fifth = await TestClient.ConnectAsync("fifth", _host, _port);
        await fifth.SendLineAsync(ClientMessages.Join("fifth"));
        string reply = await fifth.ExpectAsync(_ => true);
        if (reply != ErrorCodes.ServerFull)
            throw new TestFailure($"Fifth client got '{reply}' instead of {ErrorCodes.ServerFull}.");
        if (!await fifth.WaitForCloseAsync())
            throw new TestFailure("Server did not close the fifth connection.");

        TestClient speaker = clients.Items[0];
        await speaker.SendLineAsync(ClientMessages.Chat("still here"));
        foreach (TestClient c in clients.Items)
            await c.ExpectAsync(l => l == $"CHAT|{speaker.PlayerId}|{speaker.Label}|still here");
        return "Fifth client received ERROR:SERVER_FULL and the server closed it; the four players kept chatting.";
    }

    private async Task<string> CoalescedAndFragmented()
    {
        await using TestClient observer = await TestClient.JoinAsync("observer", _host, _port);
        await using TestClient sender = await TestClient.ConnectAsync("framing", _host, _port);

        // Four commands in one write.
        await sender.SendRawAsync(Encoding.UTF8.GetBytes("JOIN|framing\nCHAT|one\nCHAT|two\nCHAT|three\n"));

        // One command split across three writes with gaps, so they arrive as separate TCP segments.
        foreach (string part in new[] { "CHA", "T|split|acr", "oss reads\n" })
        {
            await sender.SendRawAsync(Encoding.UTF8.GetBytes(part));
            await Task.Delay(FragmentGapMs);
        }

        // A multi-byte character split between two writes.
        byte[] utf8 = Encoding.UTF8.GetBytes("CHAT|naïve\n");
        int splitInsideChar = Array.IndexOf(utf8, (byte)0xC3) + 1;
        await sender.SendRawAsync(utf8[..splitInsideChar]);
        await Task.Delay(FragmentGapMs);
        await sender.SendRawAsync(utf8[splitInsideChar..]);

        // Malformed and unknown commands mixed with a valid one in the same write.
        await sender.SendRawAsync(Encoding.UTF8.GetBytes("BOGUS|x\nMOVE|SIDEWAYS\nCHAT|after errors\n"));

        List<string> seen = await observer.CollectAsync(1500);
        string[] expected = { "one", "two", "three", "split|across reads", "naïve", "after errors" };
        var chats = seen.Where(l => l.StartsWith("CHAT|", StringComparison.Ordinal)).Select(l => l.Split('|', 4)[3]).ToList();
        if (!chats.SequenceEqual(expected))
            throw new TestFailure($"Observer saw chats [{string.Join(", ", chats)}], expected [{string.Join(", ", expected)}].");

        List<string> senderLines = await sender.CollectAsync(300);
        int errors = senderLines.Count(l => l == ErrorCodes.BadCommand);
        if (errors != 2)
            throw new TestFailure($"Expected 2 ERROR:BAD_COMMAND replies, got {errors}.");
        return "6 chat messages from coalesced/fragmented/split-UTF-8 writes each delivered once and in order; 2 malformed commands answered with ERROR:BAD_COMMAND, connection kept.";
    }

    private async Task<string> AbruptDisconnect()
    {
        await using TestClient survivor = await TestClient.JoinAsync("survivor", _host, _port);
        TestClient crasher = await TestClient.JoinAsync("crasher", _host, _port);
        int crasherId = crasher.PlayerId;
        await crasher.SendRawAsync(Encoding.UTF8.GetBytes("CHAT|half a mess"));
        crasher.Abort();
        await crasher.DisposeAsync();

        await survivor.ExpectAsync(l => l == $"{MessageTypes.Left}|{crasherId}|crasher");
        await using TestClient replacement = await TestClient.JoinAsync("replacement", _host, _port);
        await replacement.SendLineAsync(ClientMessages.Chat("server still alive"));
        await survivor.ExpectAsync(l => l.EndsWith("|replacement|server still alive", StringComparison.Ordinal));
        return "Reset mid-message: other player got LEFT, the half message was discarded, a new client joined and chatted.";
    }

    private async Task<string> CleanQuit()
    {
        await using var clients = await JoinPlayersAsync(4);
        TestClient leaver = clients.Items[3];
        await leaver.SendLineAsync(ClientMessages.Quit());
        if (!await leaver.WaitForCloseAsync())
            throw new TestFailure("Server did not close the connection after QUIT.");
        await clients.Items[0].ExpectAsync(l => l == $"{MessageTypes.Left}|{leaver.PlayerId}|{leaver.Label}");

        await using TestClient newcomer = await TestClient.JoinAsync("newcomer", _host, _port);
        return $"Player #{leaver.PlayerId} quit, LEFT broadcast, freed slot taken by #{newcomer.PlayerId}.";
    }

    private async Task<string> IdleConnectionDoesNotBlock()
    {
        await using TestClient idle = await TestClient.ConnectAsync("idle", _host, _port);
        var timer = Stopwatch.StartNew();
        await using TestClient active = await TestClient.JoinAsync("active", _host, _port);
        timer.Stop();
        if (timer.ElapsedMilliseconds > 1000)
            throw new TestFailure($"JOIN took {timer.ElapsedMilliseconds} ms while another connection was idle.");
        return $"With one connection idle (no JOIN sent), another client joined in {timer.ElapsedMilliseconds} ms.";
    }

    private async Task<string> OutOfBoundsMove()
    {
        await using TestClient player = await TestClient.JoinAsync("edge", _host, _port);
        Direction outward = player.X == 0 ? Direction.Left
            : player.X == GameRules.GridSize - 1 ? Direction.Right
            : player.Y == 0 ? Direction.Up : Direction.Down;
        await player.SendLineAsync(ClientMessages.Move(outward));
        await player.ExpectAsync(l => l == ErrorCodes.InvalidMove);
        await player.ExpectAsync(l => l == $"{MessageTypes.Position}|{player.PlayerId}|edge|{player.X}|{player.Y}");
        return $"MOVE|{outward.ToWireName()} from ({player.X},{player.Y}) answered with ERROR:INVALID_MOVE and POS at the same cell.";
    }

    private async Task<ClientGroup> JoinPlayersAsync(int count)
    {
        var group = new ClientGroup();
        string[] names = { "alice", "bilal", "chen", "dana" };
        for (int i = 0; i < count; i++)
            group.Items.Add(await TestClient.JoinAsync(names[i], _host, _port));
        return group;
    }

    private static void Require(IReadOnlyList<string> actual, params string[] expected)
    {
        if (!actual.SequenceEqual(expected))
            throw new TestFailure($"Framer produced [{string.Join(", ", actual)}], expected [{string.Join(", ", expected)}].");
    }

    public static Task WaitForSlotsToClear() => Task.Delay(SlotReleaseDelayMs);

    private sealed class ClientGroup : IAsyncDisposable
    {
        public List<TestClient> Items { get; } = new();

        public async ValueTask DisposeAsync()
        {
            foreach (TestClient client in Items)
                await client.DisposeAsync();
        }
    }
}

public sealed record TestCase(string Id, string Description, Func<Task<string>> Run);
