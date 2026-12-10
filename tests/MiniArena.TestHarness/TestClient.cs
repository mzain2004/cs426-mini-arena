using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using MiniArena.Shared.Protocol;

namespace MiniArena.TestHarness;

/// <summary>
/// Scriptable raw TCP client. Unlike the game client it can write arbitrary byte sequences, which is
/// how coalesced and fragmented frames are produced on purpose.
/// </summary>
public sealed class TestClient : IAsyncDisposable
{
    private readonly TcpClient _tcp = new() { NoDelay = true };
    private readonly Channel<string> _received = Channel.CreateUnbounded<string>();
    private readonly CancellationTokenSource _stop = new();
    private readonly TaskCompletionSource _closedByServer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private NetworkStream? _stream;
    private Task? _reader;

    public TestClient(string label)
    {
        Label = label;
    }

    public string Label { get; }
    public int PlayerId { get; private set; }
    public int X { get; private set; }
    public int Y { get; private set; }

    public static async Task<TestClient> ConnectAsync(string label, string host, int port)
    {
        var client = new TestClient(label);
        await client._tcp.ConnectAsync(host, port);
        client._stream = client._tcp.GetStream();
        client._reader = client.ReadLoopAsync();
        return client;
    }

    public static async Task<TestClient> JoinAsync(string name, string host, int port)
    {
        TestClient client = await ConnectAsync(name, host, port);
        await client.SendLineAsync(ClientMessages.Join(name));
        string welcome = await client.ExpectAsync(l => l.StartsWith(MessageTypes.Welcome + "|", StringComparison.Ordinal));
        string[] fields = welcome.Split('|');
        client.PlayerId = int.Parse(fields[1]);
        client.X = int.Parse(fields[2]);
        client.Y = int.Parse(fields[3]);
        return client;
    }

    public Task SendLineAsync(string line) => SendRawAsync(Encoding.UTF8.GetBytes(line + "\n"));

    public async Task SendRawAsync(byte[] bytes)
    {
        await _stream!.WriteAsync(bytes);
        await _stream.FlushAsync();
    }

    /// <summary>Waits for the first line matching <paramref name="match"/>, discarding others.</summary>
    public async Task<string> ExpectAsync(Func<string, bool> match, int timeoutMs = 3000)
    {
        using var timeout = new CancellationTokenSource(timeoutMs);
        try
        {
            while (true)
            {
                string line = await _received.Reader.ReadAsync(timeout.Token);
                if (match(line))
                    return line;
            }
        }
        catch (OperationCanceledException)
        {
            throw new TestFailure($"{Label}: expected message not received within {timeoutMs} ms.");
        }
        catch (ChannelClosedException)
        {
            throw new TestFailure($"{Label}: connection closed before the expected message arrived.");
        }
    }

    /// <summary>Collects every line that arrives during the given window.</summary>
    public async Task<List<string>> CollectAsync(int windowMs)
    {
        var lines = new List<string>();
        using var window = new CancellationTokenSource(windowMs);
        try
        {
            while (true)
                lines.Add(await _received.Reader.ReadAsync(window.Token));
        }
        catch (Exception ex) when (ex is OperationCanceledException or ChannelClosedException)
        {
        }
        return lines;
    }

    /// <summary>True if the server closes the connection within the timeout.</summary>
    public async Task<bool> WaitForCloseAsync(int timeoutMs = 3000)
    {
        Task finished = await Task.WhenAny(_closedByServer.Task, Task.Delay(timeoutMs));
        return finished == _closedByServer.Task;
    }

    /// <summary>Drops the connection with a TCP reset instead of a clean close, simulating a crashed client.</summary>
    public void Abort()
    {
        _tcp.Client.LingerState = new LingerOption(true, 0);
        _tcp.Client.Close();
    }

    private async Task ReadLoopAsync()
    {
        var framer = new LineFramer();
        byte[] buffer = new byte[4096];
        try
        {
            while (true)
            {
                int read = await _stream!.ReadAsync(buffer, _stop.Token);
                if (read == 0)
                    break;
                foreach (string line in framer.Push(buffer.AsSpan(0, read)))
                    _received.Writer.TryWrite(line);
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException or SocketException)
        {
        }
        finally
        {
            _closedByServer.TrySetResult();
            _received.Writer.TryComplete();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        _tcp.Dispose();
        if (_reader is not null)
            await _reader;
        _stop.Dispose();
    }
}

public sealed class TestFailure : Exception
{
    public TestFailure(string message) : base(message)
    {
    }
}
