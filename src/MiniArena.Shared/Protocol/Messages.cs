using MiniArena.Shared.Game;

namespace MiniArena.Shared.Protocol;

public static class ClientMessages
{
    public static string Join(string name) => $"{MessageTypes.Join}|{TextSanitizer.CleanName(name)}";
    public static string Move(Direction direction) => $"{MessageTypes.Move}|{direction.ToWireName()}";
    public static string Chat(string text) => $"{MessageTypes.Chat}|{TextSanitizer.CleanChat(text)}";
    public static string Quit() => MessageTypes.Quit;
}

public static class ServerMessages
{
    public static string Welcome(int playerId, int x, int y) => $"{MessageTypes.Welcome}|{playerId}|{x}|{y}";
    public static string Position(int playerId, string name, int x, int y) => $"{MessageTypes.Position}|{playerId}|{name}|{x}|{y}";
    public static string Chat(int playerId, string name, string text) => $"{MessageTypes.Chat}|{playerId}|{name}|{text}";
    public static string Left(int playerId, string name) => $"{MessageTypes.Left}|{playerId}|{name}";
}
