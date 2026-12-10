using System.Net.Sockets;
using System.Threading.Channels;
using MiniArena.Server.Cluster;
using MiniArena.Server.Game;
using MiniArena.Shared.Game;
using MiniArena.Shared.Protocol;

namespace MiniArena.Server;

public sealed class ArenaServer
{
    private static readonly TimeSpan RejectWriteTimeout = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan ShutdownGracePeriod = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan GameTickInterval = TimeSpan.FromMilliseconds(100);

    private enum LineOutcome
    {
        Continue,
        Disconnect
    }

    private readonly ServerConfig _config;
    private readonly SessionRegistry _sessions = new();
    private readonly Channel<GameEvent> _events = Channel.CreateUnbounded<GameEvent>(new UnboundedChannelOptions { SingleReader = true });
    private readonly GameState _game;
    private readonly EventDispatcher _dispatcher;
    private readonly PeerNode? _peer;
    private readonly object _handlersGate = new();
    private readonly HashSet<Task> _handlers = new();

    public ArenaServer(ServerConfig config)
    {
        _config = config;
        _game = new GameState(config.ToGameSettings(), _events.Writer, TimeProvider.System, new Random());
        _peer = config.ClusterEnabled ? new PeerNode(config, _game, CloseAllClientSessions) : null;
        _dispatcher = new EventDispatcher(_events.Reader, _sessions, TimeProvider.System, _peer);
    }

    public async Task RunAsync(CancellationToken shutdown)
    {
        var listener = new TcpListener(_config.GetListenAddress(), _config.Port);
        listener.Start();
        Log.Info($"Node {_config.NodeId} listening on {listener.LocalEndpoint} (max {GameRules.MaxPlayers} players, match {_config.MatchSeconds}s).");

        Task dispatcher = _dispatcher.RunAsync(shutdown);
        Task ticker = RunGameClockAsync(shutdown);
        Task peer = _peer?.RunAsync(shutdown) ?? Task.CompletedTask;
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
            foreach (ClientSession session in _sessions.GetAll())
                session.Close();
            await WaitForHandlersAsync().ConfigureAwait(false);
            await Task.WhenAll(dispatcher, ticker, peer).ConfigureAwait(false);
            Log.Info("Server stopped.");
        }
    }

    /// <summary>After a state transfer replaces the game, clients reconnect and are re-attached to their players by name.</summary>
    private void CloseAllClientSessions()
    {
        foreach (ClientSession session in _sessions.GetAll())
            session.Close();
    }

    private async Task RunGameClockAsync(CancellationToken shutdown)
    {
        using var timer = new PeriodicTimer(GameTickInterval);
        try
        {
            while (await timer.WaitForNextTickAsync(shutdown).ConfigureAwait(false))
                _game.Tick();
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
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

        if (!_sessions.TryAdmit(id => new ClientSession(id, connection, _config.OutboundQueueCapacity, shutdown), out ClientSession? session))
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
            if (session.PlayerId != 0)
            {
                PlayerState? player = _game.GetPlayer(session.PlayerId);
                _game.RemovePlayer(session.PlayerId, session.Id);
                Log.Info($"Player {session.PlayerId} '{player?.Name}' left.");
            }
            _sessions.Remove(session.Id);
            session.DisposeResources();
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
        session.Writer = writer;

        using var joinDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(_config.JoinTimeoutSeconds));
        using CancellationTokenRegistration expiry = joinDeadline.Token.Register(() =>
        {
            if (session.PlayerId == 0)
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
                return HandleJoin(session, message);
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

    private LineOutcome HandleJoin(ClientSession session, WireMessage message)
    {
        if (session.PlayerId != 0)
        {
            session.Send(ErrorCodes.AlreadyJoined);
            return LineOutcome.Continue;
        }

        string name = TextSanitizer.CleanName(message.Body);
        if (name.Length == 0 || string.Equals(name, GameRules.DrawResult, StringComparison.OrdinalIgnoreCase))
        {
            session.Send(ErrorCodes.InvalidName);
            return LineOutcome.Continue;
        }

        JoinResult result = _game.AddPlayer(session.Id, name, out PlayerState? player);
        switch (result)
        {
            case JoinResult.ServerFull:
                Log.Warn($"Session {session.Id}: join refused, {GameRules.MaxPlayers} players already in the game.");
                session.Send(ErrorCodes.ServerFull);
                return LineOutcome.Disconnect;
            case JoinResult.NameInUse:
                Log.Warn($"Session {session.Id}: name '{name}' already in use.");
                session.Send(ErrorCodes.InvalidName);
                return LineOutcome.Continue;
        }

        session.PlayerId = player!.Id;
        string how = result == JoinResult.Resumed ? $"resumed player {player.Id} with score {player.Score}" : $"joined as player {player.Id}";
        Log.Info($"Session {session.Id} {how} '{player.Name}' at ({player.X},{player.Y}).");
        return LineOutcome.Continue;
    }

    private void HandleMove(ClientSession session, WireMessage message)
    {
        if (!DirectionExtensions.TryParseWireName(message.Body, out Direction direction))
        {
            Log.Warn($"Session {session.Id}: invalid direction '{Truncate(message.Body)}'.");
            session.Send(ErrorCodes.BadCommand);
            return;
        }
        if (session.PlayerId == 0)
        {
            session.Send(ErrorCodes.NotJoined);
            return;
        }

        MoveResult result = _game.TryMove(session.PlayerId, direction);
        switch (result)
        {
            case MoveResult.OutOfBounds:
                Log.Info($"Player {session.PlayerId}: MOVE|{direction.ToWireName()} rejected (outside grid).");
                break;
            case MoveResult.MovedAndCollected:
                Log.Info($"Player {session.PlayerId}: MOVE|{direction.ToWireName()} collected a power-up.");
                break;
            case MoveResult.MovedButItemTaken:
                Log.Info($"Player {session.PlayerId}: MOVE|{direction.ToWireName()} reached a power-up already taken.");
                break;
        }
    }

    private void HandleChat(ClientSession session, WireMessage message)
    {
        PlayerState? player = session.PlayerId == 0 ? null : _game.GetPlayer(session.PlayerId);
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
        _game.PostChat(player.Id, text);
    }

    private static string Truncate(string line) => line.Length <= 60 ? line : line[..60] + "...";
}
