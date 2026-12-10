using System.Net;
using System.Net.Sockets;
using MiniArena.Shared.Game;
using MiniArena.Shared.Protocol;

namespace MiniArena.Server;

public sealed class ArenaServer
{
    private static readonly TimeSpan RejectWriteTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShutdownGracePeriod = TimeSpan.FromSeconds(3);

    private enum LineOutcome
    {
        Continue,
        Disconnect
    }

    private readonly ServerConfig _config;
    private readonly PlayerRegistry _registry = new();
    private readonly object _handlersGate = new();
    private readonly HashSet<Task> _handlers = new();

    public ArenaServer(ServerConfig config)
    {
        _config = config;
    }

    public async Task RunAsync(CancellationToken shutdown)
    {
        var listener = new TcpListener(_config.GetListenAddress(), _config.Port);
        listener.Start();
        Log.Info($"Node {_config.NodeId} listening on {listener.LocalEndpoint} (max {GameRules.MaxPlayers} players).");

        try
        {
            while (!shutdown.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(shutdown).ConfigureAwait(false);
                TrackHandler(Task.Run(() => HandleConnectionAsync(client, shutdown), CancellationToken.None));
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
        }
        finally
        {
            listener.Stop();
            Log.Info("Listener stopped; closing client sessions.");
            foreach (ClientSession session in _registry.GetAllSessions())
                session.Close();
            await WaitForHandlersAsync().ConfigureAwait(false);
            Log.Info("Server stopped.");
        }
    }

    private void TrackHandler(Task handler)
    {
        lock (_handlersGate)
            _handlers.Add(handler);

        handler.ContinueWith(completed =>
        {
            lock (_handlersGate)
                _handlers.Remove(completed);
        }, TaskScheduler.Default);
    }

    private async Task WaitForHandlersAsync()
    {
        Task[] pending;
        lock (_handlersGate)
            pending = _handlers.ToArray();
        await Task.WhenAny(Task.WhenAll(pending), Task.Delay(ShutdownGracePeriod)).ConfigureAwait(false);
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken shutdown)
    {
        using var connection = new LineConnection(client);
        string remote = connection.RemoteEndPoint;

        if (!_registry.TryAdmit(id => new ClientSession(id, connection, _config.OutboundQueueCapacity, shutdown), out ClientSession? session))
        {
            Log.Warn($"Rejected {remote}: server full.");
            await TrySendRejectionAsync(connection, ErrorCodes.ServerFull).ConfigureAwait(false);
            return;
        }

        Log.Info($"Session {session!.Id} connected from {remote}.");
        try
        {
            await RunSessionAsync(session).ConfigureAwait(false);
        }
        finally
        {
            PlayerInfo? departed = _registry.Remove(session.Id);
            session.DisposeResources();
            if (departed is not null)
            {
                Log.Info($"Player {departed.Id} '{departed.Name}' left.");
                Broadcast(ServerMessages.Left(departed.Id, departed.Name));
            }
            Log.Info($"Session {session.Id} closed.");
        }
    }

    private static async Task TrySendRejectionAsync(LineConnection connection, string message)
    {
        using var timeout = new CancellationTokenSource(RejectWriteTimeout);
        try
        {
            await connection.WriteLineAsync(message, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or SocketException)
        {
            Log.Warn($"Could not deliver {message}: {ex.Message}");
        }
    }

    private async Task RunSessionAsync(ClientSession session)
    {
        Task writer = session.RunWriterAsync();

        using var joinDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(_config.JoinTimeoutSeconds));
        using CancellationTokenRegistration expiry = joinDeadline.Token.Register(() =>
        {
            if (_registry.GetPlayer(session.Id) is null)
            {
                Log.Warn($"Session {session.Id}: no JOIN within {_config.JoinTimeoutSeconds}s, closing.");
                session.Close();
            }
        });

        bool quitRequested = false;
        try
        {
            await foreach (string line in session.ReadLinesAsync().ConfigureAwait(false))
            {
                if (HandleLine(session, line) == LineOutcome.Disconnect)
                {
                    quitRequested = true;
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException ex)
        {
            Log.Warn($"Session {session.Id}: connection lost ({ex.InnerException?.Message ?? ex.Message}).");
        }
        catch (ProtocolException ex)
        {
            Log.Warn($"Session {session.Id}: protocol violation, closing ({ex.Message}).");
        }

        if (quitRequested)
            await session.FlushAndCloseAsync(writer).ConfigureAwait(false);
        else
            session.Close();
        await writer.ConfigureAwait(false);
    }

    private LineOutcome HandleLine(ClientSession session, string line)
    {
        if (line.Length == 0)
            return LineOutcome.Continue;

        WireMessage message = WireMessage.Parse(line);
        switch (message.Type)
        {
            case MessageTypes.Join:
                HandleJoin(session, message);
                return LineOutcome.Continue;
            case MessageTypes.Move:
                HandleMove(session, message);
                return LineOutcome.Continue;
            case MessageTypes.Chat:
                HandleChat(session, message);
                return LineOutcome.Continue;
            case MessageTypes.Quit:
                Log.Info($"Session {session.Id}: QUIT received.");
                return LineOutcome.Disconnect;
            default:
                Log.Warn($"Session {session.Id}: unknown command '{Truncate(line)}'.");
                session.Send(ErrorCodes.BadCommand);
                return LineOutcome.Continue;
        }
    }

    private void HandleJoin(ClientSession session, WireMessage message)
    {
        string name = TextSanitizer.CleanName(message.Body);
        if (name.Length == 0)
        {
            session.Send(ErrorCodes.InvalidName);
            return;
        }

        switch (_registry.TryJoin(session.Id, name, out PlayerInfo player, out PlayerInfo[] others))
        {
            case JoinResult.AlreadyJoined:
                session.Send(ErrorCodes.AlreadyJoined);
                return;
            case JoinResult.NameInUse:
                Log.Warn($"Session {session.Id}: name '{name}' already in use.");
                session.Send(ErrorCodes.InvalidName);
                return;
        }

        Log.Info($"Session {session.Id} joined as '{player.Name}' at ({player.X},{player.Y}).");
        session.Send(ServerMessages.Welcome(player.Id, player.X, player.Y));
        foreach (PlayerInfo other in others)
            session.Send(ServerMessages.Position(other.Id, other.Name, other.X, other.Y));
        Broadcast(ServerMessages.Position(player.Id, player.Name, player.X, player.Y));
    }

    private void HandleMove(ClientSession session, WireMessage message)
    {
        if (!DirectionExtensions.TryParseWireName(message.Body, out Direction direction))
        {
            Log.Warn($"Session {session.Id}: invalid direction '{Truncate(message.Body)}'.");
            session.Send(ErrorCodes.BadCommand);
            return;
        }

        switch (_registry.TryMove(session.Id, direction, out PlayerInfo? player))
        {
            case MoveResult.NotJoined:
                session.Send(ErrorCodes.NotJoined);
                break;
            case MoveResult.OutOfBounds:
                Log.Info($"Player {player!.Id} '{player.Name}': MOVE|{direction.ToWireName()} rejected at ({player.X},{player.Y}).");
                // Resynchronise the client to the position the server still holds.
                session.Send(ErrorCodes.InvalidMove);
                session.Send(ServerMessages.Position(player.Id, player.Name, player.X, player.Y));
                break;
            case MoveResult.Moved:
                Log.Info($"Player {player!.Id} '{player.Name}': MOVE|{direction.ToWireName()} -> ({player.X},{player.Y}).");
                Broadcast(ServerMessages.Position(player.Id, player.Name, player.X, player.Y));
                break;
        }
    }

    private void HandleChat(ClientSession session, WireMessage message)
    {
        PlayerInfo? player = _registry.GetPlayer(session.Id);
        if (player is null)
        {
            session.Send(ErrorCodes.NotJoined);
            return;
        }

        string text = TextSanitizer.CleanChat(message.Body);
        if (text.Length == 0)
        {
            session.Send(ErrorCodes.BadCommand);
            return;
        }

        Log.Info($"Chat from {player.Id} '{player.Name}': {text}");
        Broadcast(ServerMessages.Chat(player.Id, player.Name, text));
    }

    // The recipient list is copied under the registry lock and messages are queued after it is released.
    // Each POS carries an absolute position, so two broadcasts racing each other cannot leave a client
    // with a wrong final position for a player whose own moves are processed sequentially.
    private void Broadcast(string line)
    {
        foreach (ClientSession recipient in _registry.GetJoinedSessions())
            recipient.Send(line);
    }

    private static string Truncate(string line) => line.Length <= 60 ? line : line[..60] + "...";
}
