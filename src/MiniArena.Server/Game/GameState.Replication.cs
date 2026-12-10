using System.Security.Cryptography;
using System.Text;
using MiniArena.Shared.Game;
using MiniArena.Shared.Protocol;

namespace MiniArena.Server.Game;

public enum ClaimOutcome
{
    Acknowledged,
    Rejected,
    PeerDown,
    TimedOut
}

public enum ClaimCompletion
{
    Awarded,
    RolledBack,
    Stale
}

public sealed record ClaimDecision(ClaimReply Reply, string Explanation);

public sealed record StateReport(string Hash, string Players, string Items, int PlayerCount, int ItemCount, long ReplicationSequence, long Lamport);

// Peer-facing part of the game state: applying the other node's changes, the claim handshake, failure
// handling and state transfer. Every method is one critical section on the same lock as the rest of the class.
public sealed partial class GameState
{
    public long Lamport
    {
        get { lock (_gate) return _lamport; }
    }

    public void SetPeerAlive(bool alive)
    {
        lock (_gate)
            _peerAlive = alive;
    }

    /// <summary>The authority node spawns power-ups and ends matches; the other node only applies what it is told.</summary>
    public void SetAuthority(bool authority)
    {
        lock (_gate)
        {
            if (authority == _isAuthority)
                return;
            _isAuthority = authority;
            if (authority)
            {
                // The replacement timers belonged to the previous authority; Tick refills from the item count.
                _respawnsDue.Clear();
                if (!_matchRunning && _players.Count > 0)
                    StartMatchLocked();
            }
        }
    }

    /// <summary>Applies one change made on the peer. Not forwarded again; local clients are still told about it.</summary>
    public void ApplyRemote(GameEvent change, long remoteLamport)
    {
        lock (_gate)
        {
            _lamport = Math.Max(_lamport, remoteLamport) + 1;
            switch (change)
            {
                case PlayerJoined joined:
                    ApplyJoinLocked(joined.Player);
                    break;
                case PlayerLeft left when _players.Remove(left.PlayerId, out PlayerState? gone):
                    _orphanedAt.Remove(gone.Id);
                    Publish(new PlayerLeft(gone.Id, gone.Name), replicate: false);
                    if (_players.Count == 0)
                        _matchRunning = false;
                    break;
                case PlayerMoved moved when _players.TryGetValue(moved.Player.Id, out PlayerState? current):
                    PlayerState updated = current with { X = moved.Player.X, Y = moved.Player.Y };
                    _players[updated.Id] = updated;
                    Publish(new PlayerMoved(updated), replicate: false);
                    break;
                case ItemSpawned spawned:
                    _items[spawned.Item.Id] = spawned.Item;
                    _nextItemId = Math.Max(_nextItemId, spawned.Item.Id + 1);
                    _recentlyTaken.Remove((spawned.Item.X, spawned.Item.Y));
                    Publish(new ItemSpawned(spawned.Item), replicate: false);
                    break;
                case ItemTaken taken:
                    ApplyTakenLocked(taken);
                    break;
                case ScoreChanged score when _players.TryGetValue(score.PlayerId, out PlayerState? scorer):
                    _players[scorer.Id] = scorer with { Score = score.Score };
                    Publish(new ScoreChanged(score.PlayerId, score.Score), replicate: false);
                    break;
                case MatchStarted started:
                    _matchRunning = true;
                    _matchEndsAt = started.EndsAt;
                    Publish(new MatchStarted(started.EndsAt), replicate: false);
                    break;
                case MatchEnded ended:
                    Publish(new MatchEnded(ended.Result, _players.Values.OrderByDescending(p => p.Score).ToArray()), replicate: false);
                    break;
                case ChatPosted chat:
                    Publish(new ChatPosted(chat.PlayerId, chat.Name, chat.Text), replicate: false);
                    break;
            }
        }
    }

    public void PostChat(int playerId, string text)
    {
        lock (_gate)
        {
            if (_players.TryGetValue(playerId, out PlayerState? player))
                Publish(new ChatPosted(player.Id, player.Name, text));
        }
    }

    private void ApplyJoinLocked(PlayerState joined)
    {
        PlayerState player = joined with { SessionId = 0 };
        _players[player.Id] = player;
        Publish(new PlayerJoined(player, Snapshot: null), replicate: false);
        if (_isAuthority && !_matchRunning)
            StartMatchLocked();
        EvictJoinLosersLocked();
    }

    /// <summary>
    /// Two nodes can accept a join at the same moment and together exceed four players or reuse a name.
    /// Both nodes see the same set after replication and remove the same players: the one with the later
    /// (join Lamport time, owner node, id). Removal is computed, not replicated, so the nodes cannot disagree.
    /// </summary>
    private void EvictJoinLosersLocked()
    {
        foreach (IGrouping<string, PlayerState> group in _players.Values
                     .GroupBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
        {
            foreach (PlayerState loser in group.OrderBy(JoinOrder).Skip(1))
                EvictLocked(loser, ErrorCodes.InvalidName);
        }

        while (_players.Count > GameRules.MaxPlayers)
            EvictLocked(_players.Values.OrderBy(JoinOrder).Last(), ErrorCodes.ServerFull);
    }

    private static (long, string, int) JoinOrder(PlayerState p) => (p.JoinStamp, p.Owner, p.Id);

    private void EvictLocked(PlayerState loser, string errorCode)
    {
        _players.Remove(loser.Id);
        _orphanedAt.Remove(loser.Id);
        Publish(new PlayerLeft(loser.Id, loser.Name), replicate: false);
        if (loser.SessionId != 0)
            Publish(new PlayerEvicted(loser.SessionId, errorCode));
    }

    private void ApplyTakenLocked(ItemTaken taken)
    {
        _reservedForPeer.Remove(taken.ItemId);
        if (_pendingClaims.Remove(taken.ItemId, out ClaimTicket? mine)
            && _players.TryGetValue(mine.PlayerId, out PlayerState? loser))
            Publish(new ClaimLost(loser.SessionId));

        if (!_items.Remove(taken.ItemId, out ItemState? item))
            return;

        DateTimeOffset now = _clock.GetUtcNow();
        _recentlyTaken[(item.X, item.Y)] = new RecentClaim(taken.PlayerId, now, new HashSet<int>());
        ScheduleReplacementLocked(now);
        Publish(new ItemTaken(taken.ItemId, taken.PlayerId), replicate: false);
    }

    /// <summary>
    /// The peer asks whether it may collect <paramref name="itemId"/>. If this node has its own claim pending
    /// for the same item, the lower (Lamport timestamp, node ID) wins; the other node makes the same comparison
    /// on its side, so exactly one claim survives.
    /// </summary>
    public ClaimDecision ReceiveClaim(ClaimTicket remote)
    {
        lock (_gate)
        {
            _lamport = Math.Max(_lamport, remote.Lamport) + 1;
            if (!_items.ContainsKey(remote.ItemId))
                return new ClaimDecision(ClaimReply.Nack, $"item {remote.ItemId} is no longer on this node's grid");

            if (_pendingClaims.TryGetValue(remote.ItemId, out ClaimTicket? mine))
            {
                string comparison = $"local (ts {mine.Lamport}, node {mine.Node}) vs remote (ts {remote.Lamport}, node {remote.Node})";
                if (mine.Beats(remote))
                    return new ClaimDecision(ClaimReply.Nack, $"conflict on item {remote.ItemId}: {comparison}, local claim wins");

                _pendingClaims.Remove(remote.ItemId);
                if (_players.TryGetValue(mine.PlayerId, out PlayerState? loser))
                    Publish(new ClaimLost(loser.SessionId));
                Reserve(remote.ItemId);
                return new ClaimDecision(ClaimReply.Ack, $"conflict on item {remote.ItemId}: {comparison}, remote claim wins, local claim rolled back");
            }

            Reserve(remote.ItemId);
            return new ClaimDecision(ClaimReply.Ack, $"item {remote.ItemId} reserved for the peer's player {remote.PlayerId}");
        }

        void Reserve(int itemId) => _reservedForPeer[itemId] = _clock.GetUtcNow() + _settings.ReservationHoldOrDefault;
    }

    /// <summary>
    /// Finishes this node's own pending claim. On Acknowledged or PeerDown the player is awarded the point;
    /// otherwise the claim is dropped before any client was told, and the player gets ERROR:ITEM_TAKEN.
    /// </summary>
    public ClaimCompletion CompleteClaim(int itemId, ClaimOutcome outcome)
    {
        lock (_gate)
        {
            if (!_pendingClaims.Remove(itemId, out ClaimTicket? ticket))
                return ClaimCompletion.Stale;

            bool award = outcome is ClaimOutcome.Acknowledged or ClaimOutcome.PeerDown;
            if (award && CommitClaimLocked(ticket.PlayerId, itemId))
                return ClaimCompletion.Awarded;

            if (_players.TryGetValue(ticket.PlayerId, out PlayerState? player))
                Publish(new ClaimLost(player.SessionId));
            return ClaimCompletion.RolledBack;
        }
    }

    /// <summary>
    /// The peer is gone. This node continues alone: unanswered claims are awarded, reservations made for the peer
    /// are dropped, and the peer's players are kept as orphans so their clients can reconnect here.
    /// </summary>
    public int HandlePeerFailure()
    {
        lock (_gate)
        {
            _peerAlive = false;
            foreach (ClaimTicket ticket in _pendingClaims.Values.ToList())
                CompleteClaim(ticket.ItemId, ClaimOutcome.PeerDown);
            _reservedForPeer.Clear();

            DateTimeOffset now = _clock.GetUtcNow();
            int adopted = 0;
            foreach (PlayerState player in _players.Values.Where(p => p.Owner != _settings.NodeId).ToList())
            {
                _players[player.Id] = player with { Owner = _settings.NodeId, SessionId = 0 };
                _orphanedAt[player.Id] = now;
                adopted++;
            }
            return adopted;
        }
    }

    private void ExpireReservationsAndOrphansLocked(DateTimeOffset now)
    {
        foreach (int itemId in _reservedForPeer.Where(r => r.Value <= now).Select(r => r.Key).ToList())
            _reservedForPeer.Remove(itemId);

        TimeSpan grace = _settings.OrphanGraceOrDefault;
        foreach (int playerId in _orphanedAt.Where(o => now - o.Value > grace).Select(o => o.Key).ToList())
        {
            if (_players.TryGetValue(playerId, out PlayerState? player))
                RemovePlayerLocked(player);
            _orphanedAt.Remove(playerId);
        }
    }

    public ReplicaSnapshot ExportReplica()
    {
        lock (_gate)
            return new ReplicaSnapshot(_replicationSequence, _lamport, _nextItemId, _matchRunning, _matchEndsAt,
                                       _players.Values.OrderBy(p => p.Id).ToArray(),
                                       _items.Values.OrderBy(i => i.Id).ToArray());
    }

    /// <summary>
    /// Replaces this node's game with the peer's. <paramref name="peerHasSeenFromUs"/> is the highest replication
    /// sequence number of ours the peer has applied; continuing from it keeps our numbers above anything the
    /// peer would treat as a duplicate after this node restarted.
    /// </summary>
    public void LoadReplica(ReplicaSnapshot replica, long peerHasSeenFromUs)
    {
        lock (_gate)
        {
            DateTimeOffset now = _clock.GetUtcNow();
            _players.Clear();
            _orphanedAt.Clear();
            foreach (PlayerState player in replica.Players)
            {
                _players[player.Id] = player with { SessionId = 0 };
                if (player.Owner == _settings.NodeId)
                    _orphanedAt[player.Id] = now;
            }

            _items.Clear();
            foreach (ItemState item in replica.Items)
                _items[item.Id] = item;
            _pendingClaims.Clear();
            _reservedForPeer.Clear();
            _recentlyTaken.Clear();
            _respawnsDue.Clear();

            _nextItemId = Math.Max(replica.NextItemId, _items.Keys.DefaultIfEmpty(0).Max() + 1);
            while (_players.ContainsKey(_nextPlayerId))
                _nextPlayerId += _settings.PlayerIdStep;
            _matchRunning = replica.MatchRunning;
            _matchEndsAt = replica.MatchEndsAt;
            _lamport = Math.Max(_lamport, replica.Lamport) + 1;
            _replicationSequence = Math.Max(_replicationSequence, peerHasSeenFromUs);
        }
    }

    /// <summary>Canonical text and hash of the replicated game (players, positions, scores, items), for comparing nodes.</summary>
    public StateReport DescribeState()
    {
        lock (_gate)
        {
            string players = string.Join(";", _players.Values.OrderBy(p => p.Id).Select(p => $"{p.Id}:{p.Name}@{p.X},{p.Y}={p.Score}"));
            string items = string.Join(";", _items.Values.OrderBy(i => i.Id).Select(i => $"{i.Id}@{i.X},{i.Y}"));
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"P[{players}]I[{items}]")))[..16];
            return new StateReport(hash, players, items, _players.Count, _items.Count, _replicationSequence, _lamport);
        }
    }
}
