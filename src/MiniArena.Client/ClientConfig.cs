using System.Text.Json;
using MiniArena.Shared;

namespace MiniArena.Client;

public sealed class ClientConfig
{
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 5000;
    public string? Name { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    /// <summary>Loads --config FILE (if given) and then applies --host, --port and --name overrides.</summary>
    public static ClientConfig FromArgs(string[] args)
    {
        var options = CommandLine.Parse(args);
        ClientConfig config = options.TryGetValue("config", out string? path)
            ? JsonSerializer.Deserialize<ClientConfig>(File.ReadAllText(path), JsonOptions)
                ?? throw new InvalidDataException($"Config file '{path}' is empty.")
            : new ClientConfig();

        if (options.TryGetValue("host", out string? host))
            config.Host = host;
        if (options.TryGetValue("port", out string? port))
            config.Port = int.Parse(port);
        if (options.TryGetValue("name", out string? name))
            config.Name = name;
        return config;
    }
}
