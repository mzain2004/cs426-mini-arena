namespace MiniArena.Server.Game;

/// <summary>A player as the game state stores it. <see cref="SessionId"/> is the local connection that controls it.</summary>
public sealed record PlayerState(int Id, string Name, int X, int Y, int Score, int SessionId);

public sealed record ItemState(int Id, int X, int Y);

public sealed record GameSnapshot(
    IReadOnlyList<PlayerState> Players,
    IReadOnlyList<ItemState> Items,
    bool MatchRunning,
    DateTimeOffset MatchEndsAt,
    long LastSequence);

public enum JoinResult
{
    Joined,
    ServerFull,
    NameInUse
}

public enum MoveResult
{
    Moved,
    MovedAndCollected,
    MovedButItemTaken,
    OutOfBounds,
    NotJoined
}
