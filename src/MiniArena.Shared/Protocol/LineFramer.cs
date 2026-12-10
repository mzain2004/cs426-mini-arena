using System.Text;

namespace MiniArena.Shared.Protocol;

/// <summary>
/// Turns an arbitrary sequence of TCP reads into complete newline-terminated messages.
/// A single read may hold several messages, part of one, or end inside a multi-byte UTF-8 character.
/// </summary>
public sealed class LineFramer
{
    public const int DefaultMaxLineLength = 1024;

    private readonly Decoder _decoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetDecoder();
    private readonly StringBuilder _pending = new();
    private readonly int _maxLineLength;
    private char[] _charBuffer = new char[256];

    public LineFramer(int maxLineLength = DefaultMaxLineLength)
    {
        if (maxLineLength <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxLineLength));
        _maxLineLength = maxLineLength;
    }

    /// <summary>Feeds raw bytes and returns every message completed by them, in arrival order.</summary>
    /// <exception cref="ProtocolException">A message grew past the maximum length without a terminator.</exception>
    public IReadOnlyList<string> Push(ReadOnlySpan<byte> bytes)
    {
        int needed = _decoder.GetCharCount(bytes, flush: false);
        if (needed > _charBuffer.Length)
            _charBuffer = new char[Math.Max(needed, _charBuffer.Length * 2)];

        // The decoder keeps an incomplete trailing UTF-8 sequence internally until the next read.
        int charCount = _decoder.GetChars(bytes, _charBuffer, flush: false);

        List<string>? lines = null;
        int segmentStart = 0;
        for (int i = 0; i < charCount; i++)
        {
            if (_charBuffer[i] != '\n')
                continue;

            _pending.Append(_charBuffer, segmentStart, i - segmentStart);
            EnsureWithinLimit();
            lines ??= new List<string>();
            lines.Add(TakePendingLine());
            segmentStart = i + 1;
        }

        _pending.Append(_charBuffer, segmentStart, charCount - segmentStart);
        EnsureWithinLimit();
        return lines ?? (IReadOnlyList<string>)Array.Empty<string>();
    }

    private string TakePendingLine()
    {
        int length = _pending.Length;
        if (length > 0 && _pending[length - 1] == '\r')
            length--;
        string line = _pending.ToString(0, length);
        _pending.Clear();
        return line;
    }

    private void EnsureWithinLimit()
    {
        if (_pending.Length > _maxLineLength)
            throw new ProtocolException($"Message exceeds {_maxLineLength} characters without a newline.");
    }
}
