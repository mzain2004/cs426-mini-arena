using System.Runtime.InteropServices;
using MiniArena.Server;

ServerConfig config;
try
{
    config = ServerConfig.FromArgs(args);
}
catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException or FormatException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine($"Configuration error: {ex.Message}");
    Console.Error.WriteLine("Usage: MiniArena.Server [--config config/node-a.json] [--node A] [--port 5000] [--listen 0.0.0.0]");
    return 2;
}

Log.SetNode(config.NodeId);
using var shutdown = new CancellationTokenSource();

// Ctrl+C and SIGTERM both trigger the same graceful shutdown; background processes started from
// scripts ignore SIGINT, so SIGTERM is the signal the test scripts use.
void RequestShutdown(PosixSignalContext context)
{
    context.Cancel = true;
    Log.Info($"Shutdown requested ({context.Signal}).");
    shutdown.Cancel();
}
using var onInterrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, RequestShutdown);
using var onTerminate = PosixSignalRegistration.Create(PosixSignal.SIGTERM, RequestShutdown);

try
{
    await new ArenaServer(config).RunAsync(shutdown.Token);
    return 0;
}
catch (System.Net.Sockets.SocketException ex)
{
    Log.Error($"Could not start listener on {config.ListenAddress}:{config.Port}: {ex.Message}");
    return 1;
}
