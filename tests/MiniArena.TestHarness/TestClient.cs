using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using MiniArena.Shared.Game;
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
    private readonly object _stateGate = new();
    private readonly List<string> _history = new();
    private readonly Dictionary<int, (int X, int Y)> _items = new();
    private readonly Dictionary<int, int> _scores = new();
    private readonly Dictionary<int, int> _takenCount = new();
    private TaskCompletionSource _historyChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _maxItemsSeen;
    private NetworkStream? _stream;
    private Task? _reader;

    public TestClient(string label)
    {
        Label = label;
    }

    public string Label { get; }
    public int PlayerId { get; private set; }
    public int X { get { lock (_stateGate) return _x; } }
    public int Y { get { lock (_stateGate) return _y; } }
    private int _x;
    private int _y;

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
        lock (client._stateGate)
        {
            client._x = int.Parse(fields[2]);
            client._y = int.Parse(fields[3]);
        }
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
                {
                    Track(line);
                    _received.Writer.TryWrite(line);
                }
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

    /// <summary>Items currently on the grid as this client has been told, in server order.</summary>
    public Dictionary<int, (int X, int Y)> Items()
    {
        lock (_stateGate)
            return new Dictionary<int, (int X, int Y)>(_items);
    }

    public int ScoreOf(int playerId)
    {
        lock (_stateGate)
            return _scores.GetValueOrDefault(playerId);
    }

    public Dictionary<int, int> Scores()
    {
        lock (_stateGate)
            return new Dictionary<int, int>(_scores);
    }

    public int MaxItemsSeen
    {
        get { lock (_stateGate) return _maxItemsSeen; }
    }

    /// <summary>Item ids that were announced as TAKEN more than once (must stay empty).</summary>
    public int[] ItemsTakenMoreThanOnce()
    {
        lock (_stateGate)
            return _takenCount.Where(e => e.Value > 1).Select(e => e.Key).ToArray();
    }

    public int TotalTaken()
    {
        lock (_stateGate)
            return _takenCount.Values.Sum();
    }

    /// <summary>Position in the message history; pass it to <see cref="WaitForAsync"/> to look only at later lines.</summary>
    public int Mark()
    {
        lock (_stateGate)
            return _history.Count;
    }

    public string LineAt(int index)
    {
        lock (_stateGate)
            return _history[index];
    }

    public List<string> LinesSince(int mark)
    {
        lock (_stateGate)
            return _history.Skip(mark).ToList();
    }

    /// <summary>Waits until a line at or after <paramref name="mark"/> matches, without consuming anything.</summary>
    public async Task<string> WaitForAsync(int mark, Func<string, bool> match, int timeoutMs = 3000)
    {
        int index = await WaitForIndexAsync(mark, match, timeoutMs);
        lock (_stateGate)
            return _history[index];
    }

    /// <summary>Like <see cref="WaitForAsync"/> but returns the history index of the matching line.</summary>
    public async Task<int> WaitForIndexAsync(int mark, Func<string, bool> match, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (true)
        {
            Task changed;
            lock (_stateGate)
            {
                for (int i = mark; i < _history.Count; i++)
                {
                    if (match(_history[i]))
                        return i;
                }
                changed = _historyChanged.Task;
            }

            TimeSpan remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero || await Task.WhenAny(changed, Task.Delay(remaining)) != changed)
                throw new TestFailure($"{Label}: expected message not received within {timeoutMs} ms.");
        }
    }

    /// <summary>Sends one MOVE and waits for the server's answer: the new POS, or a rejection.</summary>
    public async Task<bool> StepAsync(Direction direction, int timeoutMs = 3000)
    {
        int mark = Mark();
        await SendLineAsync(ClientMessages.Move(direction));
        string reply = await WaitForAsync(mark,
            l => l.StartsWith($"{MessageTypes.Position}|{PlayerId}|", StringComparison.Ordinal) || l == ErrorCodes.InvalidMove,
            timeoutMs);
        return reply != ErrorCodes.InvalidMove;
    }

    private void Track(string line)
    {
        WireMessage message = WireMessage.Parse(line);
        lock (_stateGate)
        {
            _history.Add(line);
            switch (message.Type)
            {
                case MessageTypes.Position when message.TryGetFields(4, out string[] f) && int.Parse(f[0]) == PlayerId:
                    _x = int.Parse(f[2]);
                    _y = int.Parse(f[3]);
                    break;
                case MessageTypes.Item when message.TryGetFields(3, out string[] f):
                    _items[int.Parse(f[0])] = (int.Parse(f[1]), int.Parse(f[2]));
                    _maxItemsSeen = Math.Max(_maxItemsSeen, _items.Count);
                    break;
                case MessageTypes.Taken when message.TryGetFields(2, out string[] f):
                    int itemId = int.Parse(f[0]);
                    _items.Remove(itemId);
                    _takenCount[itemId] = _takenCount.GetValueOrDefault(itemId) + 1;
                    break;
                case MessageTypes.Score when message.TryGetFields(2, out string[] f):
                    _scores[int.Parse(f[0])] = int.Parse(f[1]);
                    break;
            }
            TaskCompletionSource changed = _historyChanged;
            _historyChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            changed.TrySetResult();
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
