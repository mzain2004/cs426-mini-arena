using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;

namespace MiniArena.Shared.Protocol;

/// <summary>Newline-framed text I/O over a connected TCP socket.</summary>
public sealed class LineConnection : IDisposable
{
    private const int ReceiveBufferSize = 4096;
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly LineFramer _framer = new();

    public LineConnection(TcpClient client)
    {
        _client = client;
        _client.NoDelay = true;
        _stream = client.GetStream();
    }

    public string RemoteEndPoint => _client.Client.RemoteEndPoint?.ToString() ?? "unknown";

    /// <summary>Yields complete messages until the peer closes the connection.</summary>
    public async IAsyncEnumerable<string> ReadLinesAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[ReceiveBufferSize];
        while (true)
        {
            int read = await _stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
                yield break;

            foreach (string line in _framer.Push(buffer.AsSpan(0, read)))
                yield return line;
        }
    }

    /// <summary>Writes one message. Callers must not issue concurrent writes on the same connection.</summary>
    public async Task WriteLineAsync(string line, CancellationToken cancellationToken)
    {
        byte[] payload = Utf8.GetBytes(line + "\n");
        await _stream.WriteAsync(payload, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        _stream.Dispose();
        _client.Dispose();
    }
}
