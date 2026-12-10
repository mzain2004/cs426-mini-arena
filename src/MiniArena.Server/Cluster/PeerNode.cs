using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using MiniArena.Server.Game;
using MiniArena.Shared.Protocol;

namespace MiniArena.Server.Cluster;

/// <summary>
/// This node's side of the two-node protocol: the link to the peer, replication in both directions, the
/// CLAIM/ACK/NACK handshake, heartbeats and failure detection, and state transfer when a node (re)starts.
/// It is a simplified two-node scheme for this coursework, not a general consensus algorithm: with only two
/// nodes a silent peer cannot be told apart from a partition (see docs/protocol/two-node-limitations.md).
/// </summary>
public sealed class PeerNode
{
    private static readonly TimeSpan ConnectRetryPause = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan FirstLineTimeout = TimeSpan.FromSeconds(5);
    private const int PeerQueueCapacity = 4096;

    private enum PeerPhase
    {
        Unknown,
        Up,
        Down
    }

    private sealed class Link
    {
        public Link(PeerConnection connection) => Connection = connection;

        public PeerConnection Connection { get; }
        public volatile bool Ready;
        public long HeartbeatsReceived;
        public ReplicationCodec.SnapshotReader? Snapshot;
    }

    private readonly ServerConfig _config;
    private readonly GameState _game;
    private readonly Action _detachClients;
    private readonly long _startedAtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private readonly ConcurrentDictionary<int, TaskCompletionSource<ClaimOutcome>> _claimWaiters = new();
    private readonly object _stateGate = new();
    private readonly object _sendGate = new();
    private readonly object _sequenceGate = new();
    private Link? _link;
    private PeerPhase _phase = PeerPhase.Unknown;
    private long _lastSeenFromPeer;
    private CancellationToken _shutdown;

    public PeerNode(ServerConfig config, GameState game, Action detachClients)
    {
        _config = config;
        _game = game;
        _detachClients = detachClients;
        _game.SetAuthority(config.IsPrimary);
    }

    public async Task RunAsync(CancellationToken shutdown)
    {
        _shutdown = shutdown;
        var listener = new TcpListener(_config.GetListenAddress(), _config.ClusterPort);
        listener.Start();
        Log.Info($"Cluster port {listener.LocalEndpoint}: peer is node {_config.PeerNodeId} at {_config.PeerHost}:{_config.PeerClusterPort}, " +
                 $"primary is {_config.PrimaryNodeId}, this node {(_config.DialsPeer ? "dials" : "waits for")} the peer.");

        var tasks = new List<Task> { AcceptLoopAsync(listener, shutdown), WatchStartupAsync(shutdown) };
        if (_config.DialsPeer)
            tasks.Add(DialLoopAsync(shutdown));
        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        finally
        {
            listener.Stop();
        }
    }

    // ---- outgoing events -------------------------------------------------------------------------------

    /// <summary>Called by the dispatcher, in event order, for each change made on this node.</summary>
    public void Forward(GameEvent change)
    {
        lock (_sendGate)
        {
            Link? link = CurrentLink();
            if (link is { Ready: true })
                link.Connection.Send(ReplicationCodec.EncodeReplication(_config.NodeId, change));
        }
    }

    /// <summary>Sends CLAIM for a local collection and finishes it when ACK, NACK or the timeout arrives.</summary>
    public void StartClaim(ClaimTicket ticket)
    {
        var reply = new TaskCompletionSource<ClaimOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        _claimWaiters[ticket.ItemId] = reply;

        Link? link = CurrentLink();
        if (link is { Ready: true })
            link.Connection.Send($"{MessageTypes.Claim}|{ticket.ItemId}|{ticket.PlayerId}|{ticket.Lamport}");
        else
            reply.TrySetResult(ClaimOutcome.PeerDown);

        _ = Task.Run(() => FinishClaimAsync(ticket, reply.Task), CancellationToken.None);
    }

    private async Task FinishClaimAsync(ClaimTicket ticket, Task<ClaimOutcome> reply)
    {
        ClaimOutcome outcome;
        try
        {
            Task first = await Task.WhenAny(reply, Task.Delay(TimeSpan.FromMilliseconds(_config.ClaimTimeoutMs), _shutdown)).ConfigureAwait(false);
            outcome = first == reply ? reply.Result : ClaimOutcome.TimedOut;
        }
        catch (OperationCanceledException)
        {
            outcome = ClaimOutcome.PeerDown;
        }
        _claimWaiters.TryRemove(ticket.ItemId, out _);

        ClaimCompletion completion = _game.CompleteClaim(ticket.ItemId, outcome);
        string what = completion switch
        {
            ClaimCompletion.Awarded => "point awarded",
            ClaimCompletion.RolledBack => "rolled back, player gets ERROR:ITEM_TAKEN",
            _ => "already decided, late reply ignored"
        };
        Log.Info($"Claim item {ticket.ItemId} by player {ticket.PlayerId} (ts {ticket.Lamport}): {outcome} -> {what}.");
    }

    // ---- links -----------------------------------------------------------------------------------------

    private Link? CurrentLink()
    {
        lock (_stateGate)
            return _link;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken shutdown)
    {
        try
        {
            while (!shutdown.IsCancellationRequested)
            {
                TcpClient client = await listener.AcceptTcpClientAsync(shutdown).ConfigureAwait(false);
                _ = Task.Run(() => HandleClusterConnectionAsync(client, shutdown), CancellationToken.None);
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
        }
    }

    /// <summary>The first line tells a peer (HELLO) from a diagnostic STATE query.</summary>
    private async Task HandleClusterConnectionAsync(TcpClient client, CancellationToken shutdown)
    {
        using var connection = new PeerConnection(new LineConnection(client), PeerQueueCapacity, TimeSpan.FromMilliseconds(_config.PeerSendDelayMs), shutdown);
        await using IAsyncEnumerator<string> lines = connection.ReadLinesAsync().GetAsyncEnumerator(connection.Lifetime);
        try
        {
            if (!await lines.MoveNextAsync().AsTask().WaitAsync(FirstLineTimeout, shutdown).ConfigureAwait(false))
                return;

            if (lines.Current == MessageTypes.State)
            {
                await connection.WriteNowAsync(DescribeState(), shutdown).ConfigureAwait(false);
                return;
            }
            await RunLinkAsync(connection, lines, lines.Current).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException or ProtocolException or SocketException)
        {
            Log.Warn($"Cluster connection from {connection.RemoteEndPoint} ended: {ex.Message}");
        }
    }

    private async Task DialLoopAsync(CancellationToken shutdown)
    {
        try
        {
            while (!shutdown.IsCancellationRequested)
            {
                try
                {
                    var tcp = new TcpClient();
                    using (var attempt = CancellationTokenSource.CreateLinkedTokenSource(shutdown))
                    {
                        attempt.CancelAfter(FirstLineTimeout);
                        await tcp.ConnectAsync(_config.PeerHost, _config.PeerClusterPort, attempt.Token).ConfigureAwait(false);
                    }

                    using var connection = new PeerConnection(new LineConnection(tcp), PeerQueueCapacity, TimeSpan.FromMilliseconds(_config.PeerSendDelayMs), shutdown);
                    await using IAsyncEnumerator<string> lines = connection.ReadLinesAsync().GetAsyncEnumerator(connection.Lifetime);
                    await RunLinkAsync(connection, lines, firstLine: null).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is SocketException or IOException or OperationCanceledException or ProtocolException)
                {
                    if (shutdown.IsCancellationRequested)
                        return;
                }
                await Task.Delay(ConnectRetryPause, shutdown).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (shutdown.IsCancellationRequested)
        {
        }
    }

    private async Task RunLinkAsync(PeerConnection connection, IAsyncEnumerator<string> lines, string? firstLine)
    {
        var link = new Link(connection);
        Link? replaced;
        lock (_stateGate)
        {
            replaced = _link;
            _link = link;
        }
        replaced?.Connection.Close();

        Log.Info($"Peer link established with {connection.RemoteEndPoint}.");
        Task writer = connection.RunWriterAsync();
        Task heartbeats = RunHeartbeatsAsync(link);
        connection.Send($"{MessageTypes.Hello}|{_config.NodeId}|{_startedAtMs}");
        try
        {
            if (firstLine is not null)
                HandleLine(link, firstLine);
            while (await lines.MoveNextAsync().ConfigureAwait(false))
                HandleLine(link, lines.Current);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ProtocolException)
        {
            Log.Warn($"Peer link read ended: {ex.InnerException?.Message ?? ex.Message}");
        }
        finally
        {
            connection.Close();
            await Task.WhenAll(writer, heartbeats).ConfigureAwait(false);
            OnLinkClosed(link);
        }
    }

    private void HandleLine(Link link, string line)
    {
        WireMessage message = WireMessage.Parse(line);
        switch (message.Type)
        {
            case MessageTypes.Hello:
                HandleHello(link, message);
                break;
            case MessageTypes.Heartbeat:
                Interlocked.Increment(ref link.HeartbeatsReceived);
                break;
            case MessageTypes.Replicate:
                HandleReplication(link, message.Body);
                break;
            case MessageTypes.Claim:
                HandleClaim(link, message);
                break;
            case MessageTypes.Ack:
            case MessageTypes.Nack:
                HandleClaimReply(message);
                break;
            case MessageTypes.SyncRequest:
                SendSnapshot(link);
                break;
            case MessageTypes.Snapshot:
                HandleSnapshotLine(link, message.Body);
                break;
            default:
                Log.Warn($"Peer sent an unknown message '{(line.Length <= 60 ? line : line[..60])}'.");
                break;
        }
    }

    // ---- handshake and state transfer -------------------------------------------------------------------

    private void HandleHello(Link link, WireMessage message)
    {
        string[] fields = message.Body.Split(MessageTypes.FieldSeparator);
        if (fields.Length != 2 || fields[0] != _config.PeerNodeId || !long.TryParse(fields[1], out long peerStartedMs))
        {
            Log.Error($"Peer introduced itself as '{message.Body}', expected node {_config.PeerNodeId}; closing the link.");
            link.Connection.Close();
            return;
        }

        // The node that started later holds the older copy of the game, so it asks for the other's state.
        bool weAreNewer = _startedAtMs != peerStartedMs
            ? _startedAtMs > peerStartedMs
            : string.CompareOrdinal(_config.NodeId, _config.PeerNodeId) > 0;
        if (weAreNewer)
        {
            Log.Info($"Requesting a state transfer from node {_config.PeerNodeId} (this node started later).");
            link.Connection.Send(MessageTypes.SyncRequest);
        }
    }

    private void SendSnapshot(Link link)
    {
        // Taking the snapshot and queueing it happen inside the send gate, so every later REPL is queued behind it
        // and every earlier one carries a sequence number the receiver already treats as a duplicate.
        lock (_sendGate)
        {
            ReplicaSnapshot snapshot = _game.ExportReplica();
            long seen;
            lock (_sequenceGate)
                seen = _lastSeenFromPeer;
            foreach (string line in ReplicationCodec.EncodeSnapshot(snapshot, seen))
                link.Connection.Send(line);
            Log.Info($"Sent state snapshot: {snapshot.Players.Count} players, {snapshot.Items.Count} items, replication sequence {snapshot.ReplicationSequence}.");
            MarkReady(link);
        }
    }

    private void HandleSnapshotLine(Link link, string body)
    {
        link.Snapshot ??= new ReplicationCodec.SnapshotReader();
        var finished = link.Snapshot.Add(body);
        if (finished is null)
            return;

        (ReplicaSnapshot snapshot, long peerSeenFromUs) = finished.Value;
        link.Snapshot = null;
        lock (_sequenceGate)
        {
            _game.LoadReplica(snapshot, peerSeenFromUs);
            _lastSeenFromPeer = snapshot.ReplicationSequence;
        }
        Log.Info($"Loaded state snapshot: {snapshot.Players.Count} players, {snapshot.Items.Count} items, peer sequence {snapshot.ReplicationSequence}.");
        _detachClients();
        MarkReady(link);
    }

    private void MarkReady(Link link)
    {
        link.Ready = true;
        lock (_stateGate)
            _phase = PeerPhase.Up;
        _game.SetPeerAlive(true);
        UpdateAuthority();
        Log.Info("Peer link ready: replicating in both directions.");
    }

    // ---- incoming protocol messages ----------------------------------------------------------------------

    private void HandleReplication(Link link, string body)
    {
        if (!link.Ready)
            return;
        if (!ReplicationCodec.TryDecodeReplication(body, out long sequence, out string node, out long lamport, out GameEvent? change))
        {
            Log.Warn($"Ignoring malformed REPL '{(body.Length <= 60 ? body : body[..60])}'.");
            return;
        }

        lock (_sequenceGate)
        {
            if (sequence <= _lastSeenFromPeer)
            {
                Log.Info($"REPL {sequence} from {node} is a duplicate (last applied {_lastSeenFromPeer}); ignored.");
                return;
            }
            if (sequence > _lastSeenFromPeer + 1)
            {
                Log.Warn($"REPL gap: expected {_lastSeenFromPeer + 1}, got {sequence}. Requesting a state transfer.");
                link.Ready = false;
                link.Connection.Send(MessageTypes.SyncRequest);
                return;
            }
            _game.ApplyRemote(change!, lamport);
            _lastSeenFromPeer = sequence;
        }
    }

    private void HandleClaim(Link link, WireMessage message)
    {
        if (!message.TryGetFields(3, out string[] f) || !int.TryParse(f[0], out int itemId)
            || !int.TryParse(f[1], out int playerId) || !long.TryParse(f[2], out long lamport))
        {
            Log.Warn($"Ignoring malformed CLAIM '{message.Body}'.");
            return;
        }

        ClaimDecision decision = _game.ReceiveClaim(new ClaimTicket(itemId, playerId, lamport, _config.PeerNodeId));
        Log.Info($"CLAIM item {itemId} from {_config.PeerNodeId} (player {playerId}, ts {lamport}): {decision.Reply.ToString().ToUpperInvariant()} - {decision.Explanation}.");
        link.Connection.Send($"{(decision.Reply == ClaimReply.Ack ? MessageTypes.Ack : MessageTypes.Nack)}|{itemId}");
    }

    private void HandleClaimReply(WireMessage message)
    {
        if (!int.TryParse(message.Body, out int itemId))
        {
            Log.Warn($"Ignoring malformed {message.Type} '{message.Body}'.");
            return;
        }
        if (_claimWaiters.TryGetValue(itemId, out TaskCompletionSource<ClaimOutcome>? waiter))
            waiter.TrySetResult(message.Type == MessageTypes.Ack ? ClaimOutcome.Acknowledged : ClaimOutcome.Rejected);
    }

    // ---- liveness ---------------------------------------------------------------------------------------

    /// <summary>
    /// Sends HB every interval and counts intervals in which none arrived. After the configured number of
    /// consecutive misses the link is closed, which declares the peer failed.
    /// </summary>
    private async Task RunHeartbeatsAsync(Link link)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(_config.HeartbeatIntervalMs));
        long lastCount = 0;
        int missed = 0;
        bool firstInterval = true;
        try
        {
            while (await timer.WaitForNextTickAsync(link.Connection.Lifetime).ConfigureAwait(false))
            {
                link.Connection.Send($"{MessageTypes.Heartbeat}|{_config.NodeId}");

                // The peer's first HB is still on its way after the very first interval, so that one is not counted.
                long count = Interlocked.Read(ref link.HeartbeatsReceived);
                missed = count == lastCount && !firstInterval ? missed + 1 : 0;
                lastCount = count;
                firstInterval = false;
                if (missed > 0)
                    Log.Warn($"Missed heartbeat {missed}/{_config.HeartbeatMissLimit} from node {_config.PeerNodeId}.");
                if (missed >= _config.HeartbeatMissLimit)
                {
                    Log.Warn($"Node {_config.PeerNodeId} declared failed: {missed} heartbeats missed.");
                    link.Connection.Close();
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>If no peer ever shows up within the failure-detection time, the peer counts as down at start-up.</summary>
    private async Task WatchStartupAsync(CancellationToken shutdown)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(_config.HeartbeatIntervalMs * _config.HeartbeatMissLimit), shutdown).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        bool declared = false;
        lock (_stateGate)
        {
            if (_phase == PeerPhase.Unknown)
            {
                _phase = PeerPhase.Down;
                declared = true;
            }
        }
        if (declared)
        {
            Log.Warn($"Node {_config.PeerNodeId} did not connect after start-up; continuing alone.");
            UpdateAuthority();
        }
    }

    private void OnLinkClosed(Link link)
    {
        lock (_stateGate)
        {
            if (_link != link)
                return;
            _link = null;
            _phase = PeerPhase.Down;
        }
        link.Ready = false;
        if (_shutdown.IsCancellationRequested)
            return;

        int adopted = _game.HandlePeerFailure();
        UpdateAuthority();
        Log.Warn($"Peer link to node {_config.PeerNodeId} lost; continuing alone. {adopted} players of the peer wait for their clients to reconnect here.");
    }

    /// <summary>The configured primary spawns and times the match; so does the survivor once its peer is down.</summary>
    private void UpdateAuthority()
    {
        bool authority;
        lock (_stateGate)
            authority = _config.IsPrimary || _phase == PeerPhase.Down;
        _game.SetAuthority(authority);
    }

    private string DescribeState()
    {
        StateReport report = _game.DescribeState();
        PeerPhase phase;
        lock (_stateGate)
            phase = _phase;
        return $"{MessageTypes.State}|{_config.NodeId}|{report.Hash}|{report.PlayerCount}|{report.ItemCount}|{report.Players}|{report.Items}|{phase}|{report.ReplicationSequence}|{report.Lamport}";
    }
}
