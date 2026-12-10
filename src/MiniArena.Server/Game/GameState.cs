using System.Threading.Channels;
using MiniArena.Shared.Game;

namespace MiniArena.Server.Game;

public sealed record GameSettings(
    TimeSpan MatchDuration,
    TimeSpan ItemRespawnDelay,
    TimeSpan ClaimRaceWindow,
    string NodeId = "A",
    int FirstPlayerId = 1,
    int PlayerIdStep = 1,
    TimeSpan? OrphanGrace = null,
    TimeSpan? ReservationHold = null)
{
    public TimeSpan OrphanGraceOrDefault => OrphanGrace ?? TimeSpan.FromSeconds(15);
    public TimeSpan ReservationHoldOrDefault => ReservationHold ?? TimeSpan.FromSeconds(1);
}

/// <summary>
/// The authoritative game: players, power-ups, scores and the match clock.
///
/// Invariant: every field below is read and written only while holding <see cref="_gate"/>, and every
/// public method is one critical section. Events are written to the outbound channel inside that same
/// critical section, so their order matches the order of the state changes. Writing to an unbounded
/// channel never blocks; no socket I/O happens while the lock is held.
///
/// Each node holds a full replica. Local changes are published as replicated events; changes that arrive
/// from the peer are applied through <c>ApplyRemote</c> (GameState.Replication.cs) under the same lock.
/// </summary>
public sealed partial class GameState
{
    private readonly object _gate = new();
    private readonly GameSettings _settings;
    private readonly ChannelWriter<GameEvent> _events;
    private readonly TimeProvider _clock;
    private readonly Random _random;

    private readonly Dictionary<int, PlayerState> _players = new();
    private readonly Dictionary<int, ItemState> _items = new();
    private readonly Queue<DateTimeOffset> _respawnsDue = new();
    private readonly Dictionary<(int X, int Y), RecentClaim> _recentlyTaken = new();
    private readonly Dictionary<int, ClaimTicket> _pendingClaims = new();
    private readonly Dictionary<int, DateTimeOffset> _reservedForPeer = new();
    private readonly Dictionary<int, DateTimeOffset> _orphanedAt = new();
    private int _nextPlayerId;
    private int _nextItemId = 1;
    private long _sequence;
    private long _replicationSequence;
    private long _lamport;
    private bool _matchRunning;
    private bool _peerAlive;
    private bool _isAuthority = true;
    private DateTimeOffset _matchEndsAt;

    public GameState(GameSettings settings, ChannelWriter<GameEvent> events, TimeProvider clock, Random random)
    {
        _settings = settings;
        _events = events;
        _clock = clock;
        _random = random;
        _nextPlayerId = settings.FirstPlayerId;
    }

    public JoinResult AddPlayer(int sessionId, string name, out PlayerState? player)
    {
        lock (_gate)
        {
            player = null;
            PlayerState? sameName = _players.Values.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));

            // A player whose node died is kept for a grace period; the same name joining this node takes it over.
            if (sameName is not null && sameName.Owner == _settings.NodeId && sameName.SessionId == 0)
            {
                player = sameName with { SessionId = sessionId };
                _players[player.Id] = player;
                _orphanedAt.Remove(player.Id);
                Publish(new PlayerJoined(player, SnapshotLocked()), replicate: false);
                return JoinResult.Resumed;
            }

            if (_players.Count >= GameRules.MaxPlayers)
                return JoinResult.ServerFull;
            if (sameName is not null)
                return JoinResult.NameInUse;

            (int x, int y) = PickEmptyCell() ?? (0, 0);
            player = new PlayerState(_nextPlayerId, name, x, y, Score: 0, sessionId, _settings.NodeId, JoinStamp: _lamport + 1);
            _nextPlayerId += _settings.PlayerIdStep;
            _players.Add(player.Id, player);

            if (_isAuthority && !_matchRunning)
                StartMatchLocked();
            Publish(new PlayerJoined(player, SnapshotLocked()));
            return JoinResult.Joined;
        }
    }

    /// <summary>
    /// Removes the player. When <paramref name="sessionId"/> is given, only if that session still controls the
    /// player: a connection that closes after its player was taken over by a new session must not remove it.
    /// </summary>
    public void RemovePlayer(int playerId, int? sessionId = null)
    {
        lock (_gate)
        {
            if (!_players.TryGetValue(playerId, out PlayerState? player) || (sessionId is not null && player.SessionId != sessionId))
                return;
            RemovePlayerLocked(player);
        }
    }

    private void RemovePlayerLocked(PlayerState player)
    {
        _players.Remove(player.Id);
        _orphanedAt.Remove(player.Id);
        Publish(new PlayerLeft(player.Id, player.Name));
        if (_players.Count == 0)
            _matchRunning = false;
    }

    /// <summary>
    /// Validates and applies one step. Moving onto a power-up claims it in the same critical section,
    /// so no other thread can observe the player on the cell while the item is still unclaimed.
    /// </summary>
    public MoveResult TryMove(int playerId, Direction direction)
    {
        lock (_gate)
        {
            if (!_players.TryGetValue(playerId, out PlayerState? player))
                return MoveResult.NotJoined;

            (int dx, int dy) = direction.ToDelta();
            int x = player.X + dx;
            int y = player.Y + dy;
            if (!GameRules.IsInsideGrid(x, y))
            {
                Publish(new MoveRejected(player.SessionId, player));
                return MoveResult.OutOfBounds;
            }

            player = player with { X = x, Y = y };
            _players[playerId] = player;
            Publish(new PlayerMoved(player));

            ItemState? item = _items.Values.FirstOrDefault(i => i.X == x && i.Y == y);
            if (item is not null)
            {
                switch (StartClaimLocked(playerId, item.Id))
                {
                    case ClaimStart.Collected:
                        return MoveResult.MovedAndCollected;
                    case ClaimStart.Pending:
                        return MoveResult.Moved;
                    default:
                        Publish(new ClaimLost(player.SessionId));
                        return MoveResult.MovedButItemTaken;
                }
            }

            if (LostRaceForCellLocked(playerId, x, y))
            {
                Publish(new ClaimLost(player.SessionId));
                return MoveResult.MovedButItemTaken;
            }
            return MoveResult.Moved;
        }
    }

    /// <summary>
    /// Awards <paramref name="itemId"/> to the player if it still exists. The existence check and the
    /// removal are one atomic step: of any number of concurrent callers, exactly one gets true.
    /// With a live peer the award waits for the peer's ACK (see <c>StartClaimLocked</c>) and this returns false.
    /// </summary>
    public bool TryClaimItem(int playerId, int itemId)
    {
        lock (_gate)
            return StartClaimLocked(playerId, itemId) == ClaimStart.Collected;
    }

    private enum ClaimStart
    {
        Collected,
        Pending,
        Denied
    }

    /// <summary>
    /// With no live peer the item is awarded at once. Otherwise the claim is only recorded here; the item stays
    /// on the grid, nothing is published to clients, and the award happens in <c>CompleteClaim</c> once the peer
    /// has answered. Local players who reach the item meanwhile are refused, so one node never awards it twice.
    /// </summary>
    private ClaimStart StartClaimLocked(int playerId, int itemId)
    {
        if (!_players.ContainsKey(playerId) || !_items.ContainsKey(itemId)
            || _pendingClaims.ContainsKey(itemId) || _reservedForPeer.ContainsKey(itemId))
            return ClaimStart.Denied;

        if (!_peerAlive)
            return CommitClaimLocked(playerId, itemId) ? ClaimStart.Collected : ClaimStart.Denied;

        var ticket = new ClaimTicket(itemId, playerId, ++_lamport, _settings.NodeId);
        _pendingClaims.Add(itemId, ticket);
        Publish(new ClaimRequested(ticket));
        return ClaimStart.Pending;
    }

    private bool CommitClaimLocked(int playerId, int itemId)
    {
        if (!_players.TryGetValue(playerId, out PlayerState? player) || !_items.Remove(itemId, out ItemState? item))
            return false;

        DateTimeOffset now = _clock.GetUtcNow();
        _recentlyTaken[(item.X, item.Y)] = new RecentClaim(playerId, now, new HashSet<int>());
        ScheduleReplacementLocked(now);

        player = player with { Score = player.Score + 1 };
        _players[playerId] = player;
        Publish(new ItemTaken(item.Id, playerId));
        Publish(new ScoreChanged(playerId, player.Score));
        return true;
    }

    /// <summary>
    /// Only the authority node spawns power-ups. Two collections inside one respawn delay would leave 4 items;
    /// the replacement is spawned before TAKEN is published so clients applying events in order never count fewer than 5.
    /// </summary>
    private void ScheduleReplacementLocked(DateTimeOffset now)
    {
        if (!_isAuthority)
            return;
        _respawnsDue.Enqueue(now + _settings.ItemRespawnDelay);
        if (_items.Count < GameRules.MinActiveItems)
        {
            _respawnsDue.Dequeue();
            SpawnItem();
        }
    }

    /// <summary>Adds one power-up on a random empty cell unless the cap is already reached.</summary>
    public ItemState? SpawnItem()
    {
        lock (_gate)
        {
            if (_items.Count >= GameRules.MaxActiveItems)
                return null;
            (int X, int Y)? cell = PickEmptyCell();
            if (cell is null)
                return null;

            var item = new ItemState(_nextItemId++, cell.Value.X, cell.Value.Y);
            _items.Add(item.Id, item);
            _recentlyTaken.Remove((item.X, item.Y));
            Publish(new ItemSpawned(item));
            return item;
        }
    }

    /// <summary>
    /// Periodic housekeeping: fills the grid up to the maximum at start-up, replaces collected items whose
    /// respawn delay has passed, and ends the match when its time is up.
    /// </summary>
    public void Tick()
    {
        lock (_gate)
        {
            DateTimeOffset now = _clock.GetUtcNow();
            if (_isAuthority)
            {
                ReplaceCollectedItemsLocked(now);
                if (_matchRunning && now >= _matchEndsAt)
                    EndMatchLocked();
            }
            ForgetOldClaimsLocked(now);
            ExpireReservationsAndOrphansLocked(now);
        }
    }

    public GameSnapshot GetSnapshot()
    {
        lock (_gate)
            return SnapshotLocked();
    }

    public PlayerState? GetPlayer(int playerId)
    {
        lock (_gate)
            return _players.GetValueOrDefault(playerId);
    }

    private void ReplaceCollectedItemsLocked(DateTimeOffset now)
    {
        // Items never spawned (start-up) have no queue entry; they are added straight away.
        int missingWithoutTimer = GameRules.MaxActiveItems - _items.Count - _respawnsDue.Count;
        for (int i = 0; i < missingWithoutTimer; i++)
            SpawnItem();

        while (_respawnsDue.Count > 0 && _respawnsDue.Peek() <= now)
        {
            _respawnsDue.Dequeue();
            SpawnItem();
        }
    }

    private void ForgetOldClaimsLocked(DateTimeOffset now)
    {
        foreach ((int, int) cell in _recentlyTaken.Where(e => now - e.Value.TakenAt > _settings.ClaimRaceWindow).Select(e => e.Key).ToList())
            _recentlyTaken.Remove(cell);
    }

    /// <summary>
    /// A move cannot express "I am claiming item N", so a player who reaches a cell whose item another
    /// player took within the race window is treated as the loser of that claim and told once.
    /// </summary>
    private bool LostRaceForCellLocked(int playerId, int x, int y)
    {
        if (!_recentlyTaken.TryGetValue((x, y), out RecentClaim? claim)
            || claim.WinnerId == playerId
            || _clock.GetUtcNow() - claim.TakenAt > _settings.ClaimRaceWindow)
            return false;
        return claim.NotifiedLosers.Add(playerId);
    }

    private sealed record RecentClaim(int WinnerId, DateTimeOffset TakenAt, HashSet<int> NotifiedLosers);

    private void StartMatchLocked()
    {
        _matchRunning = true;
        _matchEndsAt = _clock.GetUtcNow() + _settings.MatchDuration;
        Publish(new MatchStarted(_matchEndsAt));
    }

    private void EndMatchLocked()
    {
        int best = _players.Values.Select(p => p.Score).DefaultIfEmpty(0).Max();
        List<PlayerState> leaders = _players.Values.Where(p => p.Score == best).ToList();
        string result = leaders.Count == 1 ? leaders[0].Name : GameRules.DrawResult;
        Publish(new MatchEnded(result, _players.Values.OrderByDescending(p => p.Score).ToArray()));

        foreach (PlayerState player in _players.Values.ToList())
        {
            _players[player.Id] = player with { Score = 0 };
            Publish(new ScoreChanged(player.Id, 0));
        }
        StartMatchLocked();
    }

    private (int X, int Y)? PickEmptyCell()
    {
        var free = new List<(int X, int Y)>();
        for (int y = 0; y < GameRules.GridSize; y++)
        {
            for (int x = 0; x < GameRules.GridSize; x++)
            {
                bool occupied = _players.Values.Any(p => p.X == x && p.Y == y)
                                || _items.Values.Any(i => i.X == x && i.Y == y);
                if (!occupied)
                    free.Add((x, y));
            }
        }
        return free.Count == 0 ? null : free[_random.Next(free.Count)];
    }

    private GameSnapshot SnapshotLocked() => new(
        _players.Values.OrderBy(p => p.Id).ToArray(),
        _items.Values.OrderBy(i => i.Id).ToArray(),
        _matchRunning,
        _matchEndsAt,
        _sequence);

    /// <summary>
    /// Numbers the event and, for changes to the shared game made on this node, also gives it a Lamport
    /// timestamp and a replication sequence number. Both are assigned here, under the lock, so the order the
    /// peer receives equals the order in which this node applied the changes.
    /// </summary>
    private void Publish(GameEvent gameEvent, bool replicate = true)
    {
        GameEvent numbered = gameEvent with { Sequence = ++_sequence };
        if (replicate && gameEvent is IReplicatedEvent)
            numbered = numbered with { Lamport = ++_lamport, ReplicationSequence = ++_replicationSequence };
        _events.TryWrite(numbered);
    }
}
