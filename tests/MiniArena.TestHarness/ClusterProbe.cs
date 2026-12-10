using System.Net.Sockets;
using System.Text;
using MiniArena.Shared.Protocol;

namespace MiniArena.TestHarness;

/// <summary>One node's replicated state as reported on its cluster port.</summary>
public sealed record NodeState(string Node, string Hash, int PlayerCount, int ItemCount, string Players, string Items, string Phase, long ReplicationSequence)
{
    /// <summary>Parses "id:name@x,y=score;..." into a lookup by player id.</summary>
    public Dictionary<int, (string Name, int X, int Y, int Score)> PlayerMap() =>
        Players.Length == 0
            ? new()
            : Players.Split(';').ToDictionary(
                p => int.Parse(p[..p.IndexOf(':')]),
                p =>
                {
                    string rest = p[(p.IndexOf(':') + 1)..];
                    int at = rest.LastIndexOf('@');
                    string[] position = rest[(at + 1)..].Split('=');
                    string[] xy = position[0].Split(',');
                    return (rest[..at], int.Parse(xy[0]), int.Parse(xy[1]), int.Parse(position[1]));
                });

    public HashSet<int> ItemIds() =>
        Items.Length == 0 ? new() : Items.Split(';').Select(i => int.Parse(i[..i.IndexOf('@')])).ToHashSet();

    public override string ToString() => $"node {Node}: hash {Hash}, {PlayerCount} players [{Players}], {ItemCount} items [{Items}], peer {Phase}, replication seq {ReplicationSequence}";
}

public static class ClusterProbe
{
    public static async Task<NodeState> QueryAsync(string host, int clusterPort, int timeoutMs = 2000)
    {
        using var timeout = new CancellationTokenSource(timeoutMs);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(host, clusterPort, timeout.Token);
        using var connection = new LineConnection(tcp);
        await connection.WriteLineAsync(MessageTypes.State, timeout.Token);
        await foreach (string line in connection.ReadLinesAsync(timeout.Token))
        {
            string[] f = line.Split('|');
            if (f.Length == 10 && f[0] == MessageTypes.State)
                return new NodeState(f[1], f[2], int.Parse(f[3]), int.Parse(f[4]), f[5], f[6], f[7], long.Parse(f[8]));
            throw new TestFailure($"Unexpected STATE reply '{line}'.");
        }
        throw new TestFailure($"Cluster port {clusterPort} closed without a STATE reply.");
    }

    /// <summary>Polls both nodes until their hashes match, returning the matching pair or the last pair seen.</summary>
    public static async Task<(NodeState A, NodeState B, bool Equal)> WaitForEqualAsync(string host, int clusterA, int clusterB, int timeoutMs)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (true)
        {
            NodeState a = await QueryAsync(host, clusterA);
            NodeState b = await QueryAsync(host, clusterB);
            if (a.Hash == b.Hash)
                return (a, b, true);
            if (DateTime.UtcNow >= deadline)
                return (a, b, false);
            await Task.Delay(100);
        }
    }

    public static string Describe(NodeState a, NodeState b) =>
        new StringBuilder().AppendLine(a.ToString()).Append(b.ToString()).ToString();
}
