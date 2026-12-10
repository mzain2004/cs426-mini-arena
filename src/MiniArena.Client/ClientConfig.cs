using System.Text.Json;
using MiniArena.Shared;
using MiniArena.Shared.Protocol;

namespace MiniArena.Client;

public sealed class ClientConfig
{
    public List<ServerEndpoint> Servers { get; set; } = new() { new ServerEndpoint("127.0.0.1", 5000) };

    /// <summary>How long to keep trying the nodes in turn after a connection is lost (brief: within 5 seconds).</summary>
    public int ReconnectSeconds { get; set; } = 5;
    public string? Name { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    /// <summary>
    /// Loads --config FILE (if given), then applies --name and either --servers host:port,host:port or the
    /// single-server shortcut --host/--port.
    /// </summary>
    public static ClientConfig FromArgs(string[] args)
    {
        var options = CommandLine.Parse(args);
        ClientConfig config = options.TryGetValue("config", out string? path)
            ? JsonSerializer.Deserialize<ClientConfig>(File.ReadAllText(path), JsonOptions)
                ?? throw new InvalidDataException($"Config file '{path}' is empty.")
            : new ClientConfig();

        if (options.TryGetValue("servers", out string? servers))
            config.Servers = servers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(ParseEndpoint).ToList();
        else if (options.ContainsKey("host") || options.ContainsKey("port"))
            config.Servers = new List<ServerEndpoint> { new(options.GetValueOrDefault("host", "127.0.0.1"), int.Parse(options.GetValueOrDefault("port", "5000"))) };
        if (options.TryGetValue("name", out string? name))
            config.Name = name;
        if (options.TryGetValue("reconnect-seconds", out string? reconnect))
            config.ReconnectSeconds = int.Parse(reconnect);

        if (config.Servers.Count == 0 || config.ReconnectSeconds <= 0)
            throw new InvalidDataException("At least one server and a positive ReconnectSeconds are required.");
        return config;
    }

    private static ServerEndpoint ParseEndpoint(string text)
    {
        int colon = text.LastIndexOf(':');
        if (colon <= 0 || !int.TryParse(text[(colon + 1)..], out int port))
            throw new FormatException($"'{text}' is not host:port.");
        return new ServerEndpoint(text[..colon], port);
    }
}
