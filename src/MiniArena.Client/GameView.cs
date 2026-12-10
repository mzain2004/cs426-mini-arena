namespace MiniArena.Client;

public sealed record PlayerView(int Id, string Name, int X, int Y, int Score);

public sealed record ItemView(int Id, int X, int Y);

/// <summary>
/// Client-side copy of what the server has told us. Written by the receive task, read by the renderer
/// on both tasks, so all access goes through <see cref="_gate"/>.
/// </summary>
public sealed class GameView
{
    private const int MaxLogLines = 8;

    private readonly object _gate = new();
    private readonly Dictionary<int, PlayerView> _players = new();
    private readonly Dictionary<int, ItemView> _items = new();
    private readonly Queue<string> _log = new();
    private int? _selfId;
    private DateTimeOffset? _matchEndsAt;

    public sealed record Snapshot(int? SelfId, PlayerView[] Players, ItemView[] Items, int? SecondsLeft, string[] Log);

    /// <summary>Forgets the server's picture of the game before a new connection repopulates it; the log is kept.</summary>
    public void ResetGame()
    {
        lock (_gate)
        {
            _players.Clear();
            _items.Clear();
            _selfId = null;
            _matchEndsAt = null;
        }
    }

    public void SetSelf(int id)
    {
        lock (_gate)
            _selfId = id;
    }

    public string? NameOf(int playerId)
    {
        lock (_gate)
            return _players.GetValueOrDefault(playerId)?.Name;
    }

    public void SetPosition(int id, string name, int x, int y)
    {
        lock (_gate)
        {
            int score = _players.GetValueOrDefault(id)?.Score ?? 0;
            _players[id] = new PlayerView(id, name, x, y, score);
        }
    }

    public void SetScore(int id, int score)
    {
        lock (_gate)
        {
            if (_players.TryGetValue(id, out PlayerView? player))
                _players[id] = player with { Score = score };
        }
    }

    public void RemovePlayer(int id)
    {
        lock (_gate)
            _players.Remove(id);
    }

    public void AddItem(ItemView item)
    {
        lock (_gate)
            _items[item.Id] = item;
    }

    public void RemoveItem(int id)
    {
        lock (_gate)
            _items.Remove(id);
    }

    public void SetMatchRemaining(int seconds)
    {
        lock (_gate)
            _matchEndsAt = DateTimeOffset.UtcNow.AddSeconds(seconds);
    }

    public void AddLog(string line)
    {
        lock (_gate)
        {
            _log.Enqueue($"{DateTime.Now:HH:mm:ss} {line}");
            while (_log.Count > MaxLogLines)
                _log.Dequeue();
        }
    }

    public Snapshot TakeSnapshot()
    {
        lock (_gate)
        {
            int? secondsLeft = _matchEndsAt is null
                ? null
                : Math.Max(0, (int)Math.Ceiling((_matchEndsAt.Value - DateTimeOffset.UtcNow).TotalSeconds));
            return new Snapshot(_selfId, _players.Values.OrderBy(p => p.Id).ToArray(),
                                _items.Values.ToArray(), secondsLeft, _log.ToArray());
        }
    }
}
