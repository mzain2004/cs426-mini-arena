namespace MiniArena.Server.Game;

/// <summary>
/// A change to the game, or a message tied to one. State events are numbered under the game-state
/// lock, so their <see cref="Sequence"/> is the exact order in which changes were applied.
/// </summary>
public abstract record GameEvent
{
    public long Sequence { get; init; }

    /// <summary>Lamport timestamp of a replicated event, assigned together with <see cref="ReplicationSequence"/>.</summary>
    public long Lamport { get; init; }

    /// <summary>This node's replication sequence number; 0 when the event is not forwarded to the peer.</summary>
    public long ReplicationSequence { get; init; }
}

/// <summary>Marks events that change the shared game and are therefore forwarded to the other node.</summary>
public interface IReplicatedEvent
{
}

public sealed record PlayerJoined(PlayerState Player, GameSnapshot? Snapshot) : GameEvent, IReplicatedEvent;
public sealed record PlayerLeft(int PlayerId, string Name) : GameEvent, IReplicatedEvent;
public sealed record PlayerMoved(PlayerState Player) : GameEvent, IReplicatedEvent;
public sealed record ItemSpawned(ItemState Item) : GameEvent, IReplicatedEvent;
public sealed record ItemTaken(int ItemId, int PlayerId) : GameEvent, IReplicatedEvent;
public sealed record ScoreChanged(int PlayerId, int Score) : GameEvent, IReplicatedEvent;
public sealed record MatchStarted(DateTimeOffset EndsAt) : GameEvent, IReplicatedEvent;
public sealed record MatchEnded(string Result, IReadOnlyList<PlayerState> FinalStandings) : GameEvent, IReplicatedEvent;
public sealed record ChatPosted(int PlayerId, string Name, string Text) : GameEvent, IReplicatedEvent;

// Local only: sent to the session that caused them, or consumed by the peer link.
public sealed record MoveRejected(int SessionId, PlayerState Player) : GameEvent;
public sealed record ClaimLost(int SessionId) : GameEvent;
public sealed record ClaimRequested(ClaimTicket Ticket) : GameEvent;
public sealed record PlayerEvicted(int SessionId, string ErrorCode) : GameEvent;
