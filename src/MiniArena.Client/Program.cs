using MiniArena.Client;
using MiniArena.Shared.Protocol;

ClientConfig config;
try
{
    config = ClientConfig.FromArgs(args);
}
catch (Exception ex) when (ex is ArgumentException or InvalidDataException or IOException or FormatException or System.Text.Json.JsonException)
{
    Console.Error.WriteLine($"Configuration error: {ex.Message}");
    Console.Error.WriteLine("Usage: MiniArena.Client [--config config/client.json] [--servers 127.0.0.1:5000,127.0.0.1:5001] [--host H --port P] [--name Alice]");
    return 2;
}

if (Console.IsInputRedirected)
{
    Console.Error.WriteLine("The game client needs an interactive terminal for keyboard input.");
    return 2;
}

string name = TextSanitizer.CleanName(config.Name ?? string.Empty);
while (name.Length == 0)
{
    Console.Write("Enter your player name: ");
    name = TextSanitizer.CleanName(Console.ReadLine() ?? string.Empty);
}

string reason = await new GameClient(config, name).RunAsync();
Console.WriteLine();
Console.WriteLine(reason);
return 0;
