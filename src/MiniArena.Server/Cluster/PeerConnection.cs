using System.Diagnostics;
using System.Threading.Channels;
using MiniArena.Shared.Protocol;

namespace MiniArena.Server.Cluster;

/// <summary>
/// The TCP link to the other node. Like a client session it has a bounded outbound queue drained by one writer
/// task, so replication never blocks the game or the event dispatcher. Each line is stamped when queued and is
/// written no earlier than <c>delay</c> later (0 in normal use); the delay keeps order and lets tests make two
/// claims cross on the wire deterministically.
/// </summary>
public sealed class PeerConnection : IDisposable
{
    private readonly LineConnection _connection;
    private readonly Channel<(string Line, long DueTimestamp)> _outbox;
    private readonly CancellationTokenSource _lifetime;
    private readonly long _delayTicks;
    private int _closed;

    public PeerConnection(LineConnection connection, int queueCapacity, TimeSpan delay, CancellationToken shutdown)
    {
        _connection = connection;
        _outbox = Channel.CreateBounded<(string, long)>(new BoundedChannelOptions(queueCapacity)
        {
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdown);
        _delayTicks = (long)(delay.TotalSeconds * Stopwatch.Frequency);
    }

    public CancellationToken Lifetime => _lifetime.Token;
    public string RemoteEndPoint => _connection.RemoteEndPoint;

    /// <summary>Queues a line. If the queue is full the peer is not keeping up and the link is dropped.</summary>
    public void Send(string line)
    {
        if (Volatile.Read(ref _closed) == 1)
            return;
        if (!_outbox.Writer.TryWrite((line, Stopwatch.GetTimestamp() + _delayTicks)))
        {
            Log.Warn("Peer outbound queue full, dropping the link.");
            Close();
        }
    }

    /// <summary>Writes directly; only valid before <see cref="RunWriterAsync"/> has started (used for one-shot replies).</summary>
    public Task WriteNowAsync(string line, CancellationToken cancellationToken) => _connection.WriteLineAsync(line, cancellationToken);

    public IAsyncEnumerable<string> ReadLinesAsync() => _connection.ReadLinesAsync(_lifetime.Token);

    public async Task RunWriterAsync()
    {
        try
        {
            await foreach ((string line, long due) in _outbox.Reader.ReadAllAsync(_lifetime.Token).ConfigureAwait(false))
            {
                long wait = due - Stopwatch.GetTimestamp();
                if (wait > 0)
                    await Task.Delay(TimeSpan.FromSeconds((double)wait / Stopwatch.Frequency), _lifetime.Token).ConfigureAwait(false);
                await _connection.WriteLineAsync(line, _lifetime.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException ex)
        {
            Log.Warn($"Peer write failed ({ex.InnerException?.Message ?? ex.Message}).");
        }
        finally
        {
            Close();
        }
    }

    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) == 1)
            return;
        _outbox.Writer.TryComplete();
        _lifetime.Cancel();
    }

    public void Dispose()
    {
        Close();
        _lifetime.Dispose();
        _connection.Dispose();
    }
}
