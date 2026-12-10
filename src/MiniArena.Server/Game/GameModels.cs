namespace MiniArena.Server.Game;

/// <summary>
/// A player as the game state stores it. <see cref="Owner"/> is the node whose client controls the player;
/// <see cref="SessionId"/> is the local connection, or 0 when the owner is the peer or the client is away.
/// <see cref="JoinStamp"/> is the Lamport time of the join and decides join conflicts between nodes.
/// </summary>
public sealed record PlayerState(int Id, string Name, int X, int Y, int Score, int SessionId, string Owner, long JoinStamp);

public sealed record ItemState(int Id, int X, int Y);

public sealed record GameSnapshot(
    IReadOnlyList<PlayerState> Players,
    IReadOnlyList<ItemState> Items,
    bool MatchRunning,
    DateTimeOffset MatchEndsAt,
    long LastSequence);

/// <summary>A collection waiting for the peer's answer. Lower (Lamport, node) wins a conflict.</summary>
public sealed record ClaimTicket(int ItemId, int PlayerId, long Lamport, string Node)
{
    /// <summary>True if this claim beats <paramref name="other"/>: lower Lamport timestamp, then lower node ID.</summary>
    public bool Beats(ClaimTicket other) => CompareOrder(Lamport, Node, other.Lamport, other.Node) < 0;

    public static int CompareOrder(long lamportA, string nodeA, long lamportB, string nodeB)
    {
        int byTime = lamportA.CompareTo(lamportB);
        return byTime != 0 ? byTime : string.CompareOrdinal(nodeA, nodeB);
    }
}

public enum ClaimReply
{
    Ack,
    Nack
}

public enum JoinResult
{
    Joined,
    Resumed,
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

/// <summary>Everything a node needs to copy the peer's game, used for restart and resynchronisation.</summary>
public sealed record ReplicaSnapshot(
    long ReplicationSequence,
    long Lamport,
    int NextItemId,
    bool MatchRunning,
    DateTimeOffset MatchEndsAt,
    IReadOnlyList<PlayerState> Players,
    IReadOnlyList<ItemState> Items);
