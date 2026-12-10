using MiniArena.Shared.Game;

namespace MiniArena.Server;

public sealed record PlayerInfo(int Id, string Name, int X, int Y);

public enum JoinResult
{
    Joined,
    AlreadyJoined,
    NameInUse
}

public enum MoveResult
{
    Moved,
    OutOfBounds,
    NotJoined
}

/// <summary>
/// Connected sessions and joined players. Every read or write of the two dictionaries happens under
/// <see cref="_gate"/>; callers receive copies and send network messages only after the lock is released.
/// </summary>
public sealed class PlayerRegistry
{
    private static readonly (int X, int Y)[] SpawnPoints =
    {
        (0, 0),
        (GameRules.GridSize - 1, GameRules.GridSize - 1),
        (GameRules.GridSize - 1, 0),
        (0, GameRules.GridSize - 1)
    };

    private readonly object _gate = new();
    private readonly Dictionary<int, ClientSession> _sessions = new();
    private readonly Dictionary<int, PlayerInfo> _players = new();
    private int _nextId = 1;

    /// <summary>
    /// Reserves one of the <see cref="GameRules.MaxPlayers"/> slots at connect time, so a fifth socket is
    /// refused even while the first four have not sent JOIN yet.
    /// </summary>
    public bool TryAdmit(Func<int, ClientSession> createSession, out ClientSession? session)
    {
        lock (_gate)
        {
            if (_sessions.Count >= GameRules.MaxPlayers)
            {
                session = null;
                return false;
            }

            session = createSession(_nextId++);
            _sessions.Add(session.Id, session);
            return true;
        }
    }

    public JoinResult TryJoin(int sessionId, string name, out PlayerInfo player, out PlayerInfo[] others)
    {
        lock (_gate)
        {
            others = _players.Values.ToArray();
            if (_players.TryGetValue(sessionId, out PlayerInfo? existing))
            {
                player = existing;
                return JoinResult.AlreadyJoined;
            }
            if (_players.Values.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                player = null!;
                return JoinResult.NameInUse;
            }

            (int x, int y) = SpawnPoints.First(point => !_players.Values.Any(p => p.X == point.X && p.Y == point.Y));
            player = new PlayerInfo(sessionId, name, x, y);
            _players.Add(sessionId, player);
            return JoinResult.Joined;
        }
    }

    /// <summary>Applies one step. On rejection <paramref name="player"/> holds the unchanged, last legal position.</summary>
    public MoveResult TryMove(int sessionId, Direction direction, out PlayerInfo? player)
    {
        lock (_gate)
        {
            if (!_players.TryGetValue(sessionId, out player))
                return MoveResult.NotJoined;

            (int dx, int dy) = direction.ToDelta();
            int x = player.X + dx;
            int y = player.Y + dy;
            if (!GameRules.IsInsideGrid(x, y))
                return MoveResult.OutOfBounds;

            player = player with { X = x, Y = y };
            _players[sessionId] = player;
            return MoveResult.Moved;
        }
    }

    public PlayerInfo? GetPlayer(int sessionId)
    {
        lock (_gate)
        {
            return _players.GetValueOrDefault(sessionId);
        }
    }

    /// <summary>Frees the slot. Returns the player record if the session had joined.</summary>
    public PlayerInfo? Remove(int sessionId)
    {
        lock (_gate)
        {
            _sessions.Remove(sessionId);
            _players.Remove(sessionId, out PlayerInfo? player);
            return player;
        }
    }

    public ClientSession[] GetJoinedSessions()
    {
        lock (_gate)
        {
            return _sessions.Values.Where(s => _players.ContainsKey(s.Id)).ToArray();
        }
    }

    public ClientSession[] GetAllSessions()
    {
        lock (_gate)
        {
            return _sessions.Values.ToArray();
        }
    }
}
