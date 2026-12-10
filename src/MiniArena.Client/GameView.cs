namespace MiniArena.Client;

public sealed record PlayerView(int Id, string Name, int X, int Y);

/// <summary>
/// Client-side copy of what the server has told us. Written by the receive task, read by the renderer
/// on the input task, so all access goes through <see cref="_gate"/>.
/// </summary>
public sealed class GameView
{
    private const int MaxLogLines = 8;

    private readonly object _gate = new();
    private readonly Dictionary<int, PlayerView> _players = new();
    private readonly Queue<string> _log = new();
    private int? _selfId;

    public sealed record Snapshot(int? SelfId, PlayerView[] Players, string[] Log);

    public void SetSelf(int id)
    {
        lock (_gate)
            _selfId = id;
    }

    public void UpsertPlayer(PlayerView player)
    {
        lock (_gate)
            _players[player.Id] = player;
    }

    public void RemovePlayer(int id)
    {
        lock (_gate)
            _players.Remove(id);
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
            return new Snapshot(_selfId, _players.Values.OrderBy(p => p.Id).ToArray(), _log.ToArray());
    }
}
