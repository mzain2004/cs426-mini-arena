using System.Diagnostics;
using System.Net.Sockets;

namespace MiniArena.Shared.Protocol;

/// <summary>A connection on which the server has accepted JOIN. Dispose to close it.</summary>
public sealed class JoinedConnection : IAsyncDisposable
{
    private readonly IAsyncEnumerator<string> _incoming;

    internal JoinedConnection(ServerEndpoint endpoint, LineConnection connection, IAsyncEnumerator<string> incoming, string welcomeLine)
    {
        Endpoint = endpoint;
        Connection = connection;
        _incoming = incoming;
        WelcomeLine = welcomeLine;
    }

    public ServerEndpoint Endpoint { get; }
    public LineConnection Connection { get; }
    public string WelcomeLine { get; }

    /// <summary>The lines that follow WELCOME. Only one reader may use this at a time.</summary>
    public IAsyncEnumerator<string> Incoming => _incoming;

    public async ValueTask DisposeAsync()
    {
        await _incoming.DisposeAsync().ConfigureAwait(false);
        Connection.Dispose();
    }
}

public enum JoinFailure
{
    ServerFull,
    NameInUse,
    Unreachable
}

public sealed record JoinOutcome(JoinedConnection? Joined, JoinFailure? Failure, string Detail);

/// <summary>
/// Connects to the first node that accepts JOIN, trying the configured nodes in turn. Used for the first
/// connection and again after a node dies: the server recognises the same name and hands the player back
/// its position and score, so reconnecting is the same JOIN command.
/// </summary>
public static class FailoverConnector
{
    private static readonly TimeSpan RetryPause = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan AttemptTimeout = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Keeps cycling through <paramref name="endpoints"/>, beginning with <paramref name="first"/>, until a join
    /// succeeds or <paramref name="window"/> has passed. A name that is still held by the dead node is retried,
    /// because the surviving node may not have noticed the failure yet.
    /// </summary>
    public static async Task<JoinOutcome> JoinAsync(IReadOnlyList<ServerEndpoint> endpoints, int first, string name,
                                                    TimeSpan window, CancellationToken cancellationToken)
    {
        var timer = Stopwatch.StartNew();
        string lastDetail = "no attempt made";
        JoinFailure lastKind = JoinFailure.Unreachable;
        for (int attempt = 0; !cancellationToken.IsCancellationRequested; attempt++)
        {
            ServerEndpoint endpoint = endpoints[(first + attempt) % endpoints.Count];
            (JoinedConnection? joined, string detail, JoinFailure kind, bool retry) = await TryJoinAsync(endpoint, name, cancellationToken).ConfigureAwait(false);
            if (joined is not null)
                return new JoinOutcome(joined, null, detail);

            lastDetail = detail;
            lastKind = kind;
            if (!retry)
                return new JoinOutcome(null, kind, detail);
            if (timer.Elapsed >= window)
                break;
            await Task.Delay(RetryPause, cancellationToken).ConfigureAwait(false);
        }
        return new JoinOutcome(null, lastKind, lastDetail);
    }

    private static async Task<(JoinedConnection? Joined, string Detail, JoinFailure Kind, bool Retry)> TryJoinAsync(
        ServerEndpoint endpoint, string name, CancellationToken cancellationToken)
    {
        var tcp = new TcpClient();
        LineConnection? connection = null;
        IAsyncEnumerator<string>? incoming = null;
        try
        {
            using var attemptTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptTimeout.CancelAfter(AttemptTimeout);

            await tcp.ConnectAsync(endpoint.Host, endpoint.Port, attemptTimeout.Token).ConfigureAwait(false);
            connection = new LineConnection(tcp);
            await connection.WriteLineAsync(ClientMessages.Join(name), attemptTimeout.Token).ConfigureAwait(false);
            incoming = connection.ReadLinesAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);

            if (!await incoming.MoveNextAsync().AsTask().WaitAsync(AttemptTimeout, cancellationToken).ConfigureAwait(false))
                return await Fail(endpoint, "closed the connection before answering JOIN", JoinFailure.Unreachable, retry: true);

            string reply = incoming.Current;
            if (reply.StartsWith(MessageTypes.Welcome + "|", StringComparison.Ordinal))
                return (new JoinedConnection(endpoint, connection, incoming, reply), $"joined {endpoint}", JoinFailure.Unreachable, false);
            if (reply == ErrorCodes.ServerFull)
                return await Fail(endpoint, "server is full", JoinFailure.ServerFull, retry: false);
            JoinFailure kind = reply == ErrorCodes.InvalidName ? JoinFailure.NameInUse : JoinFailure.Unreachable;
            return await Fail(endpoint, $"refused JOIN with '{reply}'", kind, retry: true);
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException or OperationCanceledException or ProtocolException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return await Fail(endpoint, ex.Message, JoinFailure.Unreachable, retry: true);
        }

        async Task<(JoinedConnection?, string, JoinFailure, bool)> Fail(ServerEndpoint failed, string reason, JoinFailure kind, bool retry)
        {
            if (incoming is not null)
                await incoming.DisposeAsync().ConfigureAwait(false);
            connection?.Dispose();
            if (connection is null)
                tcp.Dispose();
            return (null, $"{failed}: {reason}", kind, retry);
        }
    }
}
