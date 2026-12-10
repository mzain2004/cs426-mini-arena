namespace MiniArena.Shared;

/// <summary>Parses "--key value" pairs. Keys are case-insensitive.</summary>
public static class CommandLine
{
    public static Dictionary<string, string> Parse(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Unexpected argument '{args[i]}'. Use --key value.");
            if (i + 1 >= args.Length)
                throw new ArgumentException($"Missing value for '{args[i]}'.");
            options[args[i][2..]] = args[++i];
        }
        return options;
    }
}
