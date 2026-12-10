using System.Threading.Channels;
using MiniArena.Server.Cluster;
using MiniArena.Server.Game;
using MiniArena.Shared.Protocol;

namespace MiniArena.Server;

/// <summary>
/// The only consumer of the game-event channel. It turns events into protocol lines and queues them on
/// the client sessions and forwards changes made on this node to the peer. Because one task handles events
/// strictly in sequence order, every client, and the peer, sees changes in the order the game state applied
/// them, for example never a TAKEN before its ITEM.
/// </summary>
public sealed class EventDispatcher
{
    private readonly ChannelReader<GameEvent> _events;
    private readonly SessionRegistry _sessions;
    private readonly TimeProvider _clock;
    private readonly PeerNode? _peer;

    public EventDispatcher(ChannelReader<GameEvent> events, SessionRegistry sessions, TimeProvider clock, PeerNode? peer)
    {
        _events = events;
        _sessions = sessions;
        _clock = clock;
        _peer = peer;
    }

    public async Task RunAsync(CancellationToken shutdown)
    {
        try
        {
            await foreach (GameEvent gameEvent in _events.ReadAllAsync(shutdown).ConfigureAwait(false))
                Dispatch(gameEvent);
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
        }
    }

    private void Dispatch(GameEvent gameEvent)
    {
        if (gameEvent.ReplicationSequence != 0)
            _peer?.Forward(gameEvent);

        switch (gameEvent)
        {
            case PlayerJoined joined:
                SendJoinSnapshot(joined);
                Broadcast(ServerMessages.Position(joined.Player.Id, joined.Player.Name, joined.Player.X, joined.Player.Y),
                          ServerMessages.Score(joined.Player.Id, joined.Player.Score));
                break;
            case PlayerLeft left:
                Broadcast(ServerMessages.Left(left.PlayerId, left.Name));
                break;
            case PlayerMoved moved:
                Broadcast(ServerMessages.Position(moved.Player.Id, moved.Player.Name, moved.Player.X, moved.Player.Y));
                break;
            case ItemSpawned spawned:
                Broadcast(ServerMessages.Item(spawned.Item.Id, spawned.Item.X, spawned.Item.Y));
                break;
            case ItemTaken taken:
                Broadcast(ServerMessages.Taken(taken.ItemId, taken.PlayerId));
                break;
            case ScoreChanged score:
                Broadcast(ServerMessages.Score(score.PlayerId, score.Score));
                break;
            case MatchStarted started:
                Broadcast(ServerMessages.Match(SecondsUntil(started.EndsAt)));
                break;
            case MatchEnded ended:
                Log.Info($"Match over: {ended.Result} ({string.Join(", ", ended.FinalStandings.Select(p => $"{p.Name} {p.Score}"))}).");
                Broadcast(ServerMessages.GameOver(ended.Result));
                break;
            case MoveRejected rejected:
                SendTo(rejected.SessionId, ErrorCodes.InvalidMove,
                       ServerMessages.Position(rejected.Player.Id, rejected.Player.Name, rejected.Player.X, rejected.Player.Y));
                break;
            case ClaimLost lost:
                SendTo(lost.SessionId, ErrorCodes.ItemTaken);
                break;
            case ChatPosted chat:
                Broadcast(ServerMessages.Chat(chat.PlayerId, chat.Name, chat.Text));
                break;
            case ClaimRequested requested:
                _peer?.StartClaim(requested.Ticket);
                break;
            case PlayerEvicted evicted:
                Log.Warn($"Session {evicted.SessionId} evicted after a join conflict with the peer ({evicted.ErrorCode}).");
                _sessions.Find(evicted.SessionId)?.SendAndClose(evicted.ErrorCode);
                break;
        }
    }

    private void SendJoinSnapshot(PlayerJoined joined)
    {
        ClientSession? session = joined.Snapshot is null ? null : _sessions.Find(joined.Player.SessionId);
        if (session is null)
            return;

        GameSnapshot snapshot = joined.Snapshot!;
        session.Send(ServerMessages.Welcome(joined.Player.Id, joined.Player.X, joined.Player.Y));
        session.Send(ServerMessages.Match(SecondsUntil(snapshot.MatchEndsAt)));
        foreach (PlayerState player in snapshot.Players)
        {
            session.Send(ServerMessages.Position(player.Id, player.Name, player.X, player.Y));
            session.Send(ServerMessages.Score(player.Id, player.Score));
        }
        foreach (ItemState item in snapshot.Items)
            session.Send(ServerMessages.Item(item.Id, item.X, item.Y));
        session.ReceivesBroadcasts = true;
    }

    private void Broadcast(params string[] lines)
    {
        foreach (ClientSession session in _sessions.GetAll())
        {
            if (!session.ReceivesBroadcasts)
                continue;
            foreach (string line in lines)
                session.Send(line);
        }
    }

    private void SendTo(int sessionId, params string[] lines)
    {
        ClientSession? session = _sessions.Find(sessionId);
        if (session is null)
            return;
        foreach (string line in lines)
            session.Send(line);
    }

    private int SecondsUntil(DateTimeOffset moment) =>
        Math.Max(0, (int)Math.Ceiling((moment - _clock.GetUtcNow()).TotalSeconds));
}
