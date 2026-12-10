namespace MiniArena.Shared.Protocol;

/// <summary>A received line split into its type and the unparsed remainder.</summary>
public readonly record struct WireMessage(string Type, string Body)
{
    public bool IsError => Type.StartsWith(ErrorCodes.Prefix, StringComparison.Ordinal);

    public static WireMessage Parse(string line)
    {
        int separator = line.IndexOf(MessageTypes.FieldSeparator);
        return separator < 0
            ? new WireMessage(line, string.Empty)
            : new WireMessage(line[..separator], line[(separator + 1)..]);
    }

    /// <summary>
    /// Splits the body into exactly <paramref name="count"/> fields. The last field keeps any further
    /// separators, which is what lets chat text contain '|' without escaping.
    /// </summary>
    public bool TryGetFields(int count, out string[] fields)
    {
        fields = Body.Split(MessageTypes.FieldSeparator, count);
        return fields.Length == count && Body.Length > 0;
    }
}
