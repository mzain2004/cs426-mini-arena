using System.Globalization;
using MiniArena.Server.Game;
using MiniArena.Shared.Protocol;

namespace MiniArena.Server.Cluster;

/// <summary>
/// Text form of replicated events and snapshots. An event travels as
/// <c>REPL|seq|node|lamport|KIND|fields</c>; player names never contain '|' (TextSanitizer), and chat text,
/// the only free text, is always the last field.
/// </summary>
public static class ReplicationCodec
{
    private const char Sep = MessageTypes.FieldSeparator;

    public static string EncodeReplication(string node, GameEvent change)
    {
        string body = change switch
        {
            PlayerJoined e => $"PJOIN{Sep}{PlayerFields(e.Player)}",
            PlayerLeft e => $"PLEAVE{Sep}{e.PlayerId}{Sep}{e.Name}",
            PlayerMoved e => $"PMOVE{Sep}{e.Player.Id}{Sep}{e.Player.X}{Sep}{e.Player.Y}",
            ItemSpawned e => $"ISPAWN{Sep}{e.Item.Id}{Sep}{e.Item.X}{Sep}{e.Item.Y}",
            ItemTaken e => $"ITAKE{Sep}{e.ItemId}{Sep}{e.PlayerId}",
            ScoreChanged e => $"SCORE{Sep}{e.PlayerId}{Sep}{e.Score}",
            MatchStarted e => $"MSTART{Sep}{e.EndsAt.ToUnixTimeMilliseconds()}",
            MatchEnded e => $"MEND{Sep}{e.Result}",
            ChatPosted e => $"CHAT{Sep}{e.PlayerId}{Sep}{e.Name}{Sep}{e.Text}",
            _ => throw new ArgumentException($"{change.GetType().Name} is not replicated.", nameof(change))
        };
        return $"{MessageTypes.Replicate}{Sep}{change.ReplicationSequence}{Sep}{node}{Sep}{change.Lamport}{Sep}{body}";
    }

    /// <summary>Parses the fields after "REPL|". Returns false for anything malformed.</summary>
    public static bool TryDecodeReplication(string body, out long sequence, out string node, out long lamport, out GameEvent? change)
    {
        sequence = 0;
        lamport = 0;
        change = null;
        string[] f = body.Split(Sep, 4);
        node = f.Length > 1 ? f[1] : string.Empty;
        if (f.Length != 4 || !long.TryParse(f[0], out sequence) || !long.TryParse(f[2], out lamport))
            return false;

        string[] e = f[3].Split(Sep, f[3].StartsWith("CHAT", StringComparison.Ordinal) ? 4 : int.MaxValue);
        change = e[0] switch
        {
            "PJOIN" => TryPlayer(e, 1, out PlayerState? p) ? new PlayerJoined(p!, null) : null,
            "PLEAVE" when e.Length == 3 && TryInt(e[1], out int id) => new PlayerLeft(id, e[2]),
            "PMOVE" when e.Length == 4 && TryInt(e[1], out int id) && TryInt(e[2], out int x) && TryInt(e[3], out int y)
                => new PlayerMoved(new PlayerState(id, string.Empty, x, y, 0, 0, node, 0)),
            "ISPAWN" when e.Length == 4 && TryInt(e[1], out int id) && TryInt(e[2], out int x) && TryInt(e[3], out int y)
                => new ItemSpawned(new ItemState(id, x, y)),
            "ITAKE" when e.Length == 3 && TryInt(e[1], out int item) && TryInt(e[2], out int player) => new ItemTaken(item, player),
            "SCORE" when e.Length == 3 && TryInt(e[1], out int player) && TryInt(e[2], out int score) => new ScoreChanged(player, score),
            "MSTART" when e.Length == 2 && long.TryParse(e[1], out long ms) => new MatchStarted(DateTimeOffset.FromUnixTimeMilliseconds(ms)),
            "MEND" when e.Length == 2 => new MatchEnded(e[1], Array.Empty<PlayerState>()),
            "CHAT" when e.Length == 4 && TryInt(e[1], out int player) => new ChatPosted(player, e[2], e[3]),
            _ => null
        };
        return change is not null;
    }

    public static IEnumerable<string> EncodeSnapshot(ReplicaSnapshot snapshot, long peerSeenFromUs)
    {
        yield return $"{MessageTypes.Snapshot}{Sep}BEGIN{Sep}{snapshot.ReplicationSequence}{Sep}{peerSeenFromUs}{Sep}{snapshot.Lamport}"
                     + $"{Sep}{snapshot.NextItemId}{Sep}{(snapshot.MatchRunning ? 1 : 0)}{Sep}{snapshot.MatchEndsAt.ToUnixTimeMilliseconds()}";
        foreach (PlayerState player in snapshot.Players)
            yield return $"{MessageTypes.Snapshot}{Sep}PLAYER{Sep}{PlayerFields(player)}";
        foreach (ItemState item in snapshot.Items)
            yield return $"{MessageTypes.Snapshot}{Sep}ITEM{Sep}{item.Id}{Sep}{item.X}{Sep}{item.Y}";
        yield return $"{MessageTypes.Snapshot}{Sep}END";
    }

    /// <summary>Collects SNAPSHOT lines until END. Throws <see cref="ProtocolException"/> on a malformed line.</summary>
    public sealed class SnapshotReader
    {
        private readonly List<PlayerState> _players = new();
        private readonly List<ItemState> _items = new();
        private long _sequence, _peerSeen, _lamport;
        private int _nextItemId;
        private bool _running;
        private DateTimeOffset _endsAt;
        private bool _begun;

        /// <summary>Feeds the text after "SNAPSHOT|". Returns the finished snapshot once END arrives.</summary>
        public (ReplicaSnapshot Snapshot, long PeerSeenFromUs)? Add(string body)
        {
            string[] f = body.Split(Sep);
            switch (f[0])
            {
                case "BEGIN" when f.Length == 7 && long.TryParse(f[1], out _sequence) && long.TryParse(f[2], out _peerSeen)
                                  && long.TryParse(f[3], out _lamport) && int.TryParse(f[4], out _nextItemId)
                                  && long.TryParse(f[6], out long endsAtMs):
                    _running = f[5] == "1";
                    _endsAt = DateTimeOffset.FromUnixTimeMilliseconds(endsAtMs);
                    _begun = true;
                    return null;
                case "PLAYER" when _begun && TryPlayer(f, 1, out PlayerState? player):
                    _players.Add(player!);
                    return null;
                case "ITEM" when _begun && f.Length == 4 && TryInt(f[1], out int id) && TryInt(f[2], out int x) && TryInt(f[3], out int y):
                    _items.Add(new ItemState(id, x, y));
                    return null;
                case "END" when _begun:
                    return (new ReplicaSnapshot(_sequence, _lamport, _nextItemId, _running, _endsAt, _players, _items), _peerSeen);
                default:
                    throw new ProtocolException($"Malformed snapshot line '{body}'.");
            }
        }
    }

    private static string PlayerFields(PlayerState p) =>
        string.Join(Sep, p.Id, p.Name, p.X, p.Y, p.Score, p.Owner, p.JoinStamp.ToString(CultureInfo.InvariantCulture));

    private static bool TryPlayer(string[] f, int start, out PlayerState? player)
    {
        player = null;
        if (f.Length != start + 7
            || !TryInt(f[start], out int id) || !TryInt(f[start + 2], out int x) || !TryInt(f[start + 3], out int y)
            || !TryInt(f[start + 4], out int score) || !long.TryParse(f[start + 6], out long stamp))
            return false;
        player = new PlayerState(id, f[start + 1], x, y, score, 0, f[start + 5], stamp);
        return true;
    }

    private static bool TryInt(string text, out int value) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
}
