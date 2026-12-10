using System.Text;
using MiniArena.Shared.Game;

namespace MiniArena.Shared.Protocol;

/// <summary>
/// Removes characters that would break framing or field parsing. Newlines are control characters,
/// so user text can never terminate a message early.
/// </summary>
public static class TextSanitizer
{
    public static string CleanName(string raw) =>
        Clean(raw, GameRules.MaxNameLength, allowSeparator: false).Trim();

    public static string CleanChat(string raw) =>
        Clean(raw, GameRules.MaxChatLength, allowSeparator: true).Trim();

    private static string Clean(string raw, int maxLength, bool allowSeparator)
    {
        var builder = new StringBuilder(Math.Min(raw.Length, maxLength));
        foreach (char c in raw)
        {
            if (builder.Length == maxLength)
                break;
            if (char.IsControl(c) || (!allowSeparator && c == MessageTypes.FieldSeparator))
                continue;
            builder.Append(c);
        }
        return builder.ToString();
    }
}
