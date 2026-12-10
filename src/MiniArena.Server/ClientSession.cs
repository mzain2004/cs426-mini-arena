using System.Threading.Channels;
using MiniArena.Shared.Protocol;

namespace MiniArena.Server;

/// <summary>
/// One connected client. Incoming lines are read on the handler task; outgoing lines go through a
/// bounded queue drained by a dedicated writer task, so broadcasting never waits on a slow socket
/// and two threads never write to the same stream at once.
/// </summary>
public sealed class ClientSession
{
    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(2);

    private readonly LineConnection _connection;
    private readonly Channel<string> _outbox;
    private readonly CancellationTokenSource _lifetime;
    private int _closed;
    private int _outboxCompleted;

    public ClientSession(int id, LineConnection connection, int queueCapacity, CancellationToken serverShutdown)
    {
        Id = id;
        _connection = connection;
        _outbox = Channel.CreateBounded<string>(new BoundedChannelOptions(queueCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(serverShutdown);
    }

    public int Id { get; }

    /// <summary>The writer task started for this session; set by the server so the session can flush itself on request.</summary>
    public Task? Writer { get; set; }

    /// <summary>Set once JOIN succeeds; 0 before that.</summary>
    public int PlayerId { get; set; }

    /// <summary>Set by the dispatcher when it delivers this session's join snapshot; from then on it gets broadcasts.</summary>
    public bool ReceivesBroadcasts { get; set; }
    public string RemoteEndPoint => _connection.RemoteEndPoint;
    public CancellationToken Lifetime => _lifetime.Token;
    public bool IsClosed => Volatile.Read(ref _closed) == 1;

    /// <summary>Queues a line without blocking. A client whose queue is full is disconnected.</summary>
    public void Send(string line)
    {
        if (Volatile.Read(ref _outboxCompleted) == 1 || _outbox.Writer.TryWrite(line))
            return;

        // Send may run on the dispatcher; closing is pushed to the thread pool so that cancellation
        // callbacks never run on the caller's stack.
        Log.Warn($"Session {Id}: outbound queue full, disconnecting slow client.");
        ThreadPool.QueueUserWorkItem(_ => Close());
    }

    /// <summary>Queues a final line, gives the writer a moment to deliver it, then closes the connection.</summary>
    public void SendAndClose(string line)
    {
        Send(line);
        _ = FlushAndCloseAsync(Writer ?? Task.CompletedTask);
    }

    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1)
            return;
        CompleteOutbox();
        _lifetime.Cancel();
    }

    public IAsyncEnumerable<string> ReadLinesAsync() => _connection.ReadLinesAsync(_lifetime.Token);

    public async Task RunWriterAsync()
    {
        try
        {
            await foreach (string line in _outbox.Reader.ReadAllAsync(_lifetime.Token).ConfigureAwait(false))
                await _connection.WriteLineAsync(line, _lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException ex)
        {
            Log.Warn($"Session {Id}: write failed ({ex.InnerException?.Message ?? ex.Message}).");
        }
        finally
        {
            Close();
        }
    }

    /// <summary>Stops accepting new lines, gives the writer a short time to deliver what is queued, then closes.</summary>
    public async Task FlushAndCloseAsync(Task writerTask)
    {
        CompleteOutbox();
        await Task.WhenAny(writerTask, Task.Delay(FlushTimeout)).ConfigureAwait(false);
        Close();
    }

    private void CompleteOutbox()
    {
        Volatile.Write(ref _outboxCompleted, 1);
        _outbox.Writer.TryComplete();
    }

    public void DisposeResources()
    {
        _lifetime.Dispose();
    }
}
