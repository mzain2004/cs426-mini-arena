namespace MiniArena.Server.Game;

/// <summary>
/// A change to the game, or a message tied to one. State events are numbered under the game-state
/// lock, so their <see cref="Sequence"/> is the exact order in which changes were applied.
/// </summary>
public abstract record GameEvent
{
    public long Sequence { get; init; }
}

public sealed record PlayerJoined(PlayerState Player, GameSnapshot Snapshot) : GameEvent;
public sealed record PlayerLeft(int PlayerId, string Name) : GameEvent;
public sealed record PlayerMoved(PlayerState Player) : GameEvent;
public sealed record ItemSpawned(ItemState Item) : GameEvent;
public sealed record ItemTaken(int ItemId, int PlayerId) : GameEvent;
public sealed record ScoreChanged(int PlayerId, int Score) : GameEvent;
public sealed record MatchStarted(DateTimeOffset EndsAt) : GameEvent;
public sealed record MatchEnded(string Result, IReadOnlyList<PlayerState> FinalStandings) : GameEvent;

// Sent only to the session that caused them.
public sealed record MoveRejected(int SessionId, PlayerState Player) : GameEvent;
public sealed record ClaimLost(int SessionId) : GameEvent;

public sealed record ChatPosted(int PlayerId, string Name, string Text) : GameEvent;
