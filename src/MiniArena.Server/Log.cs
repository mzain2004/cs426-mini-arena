namespace MiniArena.Server;

/// <summary>Timestamped console log. The thread id makes concurrent handlers visible in the evidence logs.</summary>
public static class Log
{
    private static string _nodeId = "?";

    public static void SetNode(string nodeId) => _nodeId = nodeId;

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message) => Write("ERROR", message);

    private static void Write(string level, string message) =>
        Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} [{_nodeId}] [T{Environment.CurrentManagedThreadId:D2}] {level,-5} {message}");
}
