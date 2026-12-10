using MiniArena.Shared.Game;

namespace MiniArena.Server;

/// <summary>
/// Open client connections on this node. Slots are reserved at accept time, so a fifth socket is refused
/// even while the first four have not sent JOIN yet.
/// </summary>
public sealed class SessionRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<int, ClientSession> _sessions = new();
    private int _nextId = 1;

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

    public void Remove(int sessionId)
    {
        lock (_gate)
            _sessions.Remove(sessionId);
    }

    public ClientSession? Find(int sessionId)
    {
        lock (_gate)
            return _sessions.GetValueOrDefault(sessionId);
    }

    public ClientSession[] GetAll()
    {
        lock (_gate)
            return _sessions.Values.ToArray();
    }
}
