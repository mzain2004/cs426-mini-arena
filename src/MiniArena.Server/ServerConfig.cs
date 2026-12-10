using System.Net;
using System.Text.Json;

using MiniArena.Server.Game;
using MiniArena.Shared;
using MiniArena.Shared.Game;

namespace MiniArena.Server;

public sealed class ServerConfig
{
    public string NodeId { get; set; } = "A";
    public string ListenAddress { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 5000;
    public int JoinTimeoutSeconds { get; set; } = 15;
    public int OutboundQueueCapacity { get; set; } = 256;
    public int MatchSeconds { get; set; } = 120;
    public int ItemRespawnDelayMs { get; set; } = 1000;
    public int ClaimRaceWindowMs { get; set; } = 250;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip
    };

    /// <summary>Loads --config FILE (if given) and then applies --node, --port and --listen overrides.</summary>
    public static ServerConfig FromArgs(string[] args)
    {
        var options = CommandLine.Parse(args);
        ServerConfig config = options.TryGetValue("config", out string? path)
            ? JsonSerializer.Deserialize<ServerConfig>(File.ReadAllText(path), JsonOptions)
                ?? throw new InvalidDataException($"Config file '{path}' is empty.")
            : new ServerConfig();

        if (options.TryGetValue("node", out string? node))
            config.NodeId = node;
        if (options.TryGetValue("port", out string? port))
            config.Port = int.Parse(port);
        if (options.TryGetValue("listen", out string? listen))
            config.ListenAddress = listen;
        if (options.TryGetValue("match-seconds", out string? matchSeconds))
            config.MatchSeconds = int.Parse(matchSeconds);

        config.Validate();
        return config;
    }

    public IPAddress GetListenAddress() => IPAddress.Parse(ListenAddress);

    public GameSettings ToGameSettings() => new(
        TimeSpan.FromSeconds(MatchSeconds),
        TimeSpan.FromMilliseconds(ItemRespawnDelayMs),
        TimeSpan.FromMilliseconds(ClaimRaceWindowMs));

    private void Validate()
    {
        if (string.IsNullOrWhiteSpace(NodeId))
            throw new InvalidDataException("NodeId must not be empty.");
        if (Port is < IPEndPoint.MinPort or > IPEndPoint.MaxPort)
            throw new InvalidDataException($"Port {Port} is out of range.");
        if (!IPAddress.TryParse(ListenAddress, out _))
            throw new InvalidDataException($"ListenAddress '{ListenAddress}' is not a valid IP address.");
        if (JoinTimeoutSeconds <= 0 || OutboundQueueCapacity <= 0 || MatchSeconds <= 0 || ClaimRaceWindowMs <= 0)
            throw new InvalidDataException("JoinTimeoutSeconds, OutboundQueueCapacity, MatchSeconds and ClaimRaceWindowMs must be positive.");
        if (ItemRespawnDelayMs < 0 || ItemRespawnDelayMs >= GameRules.MaxRespawnDelayMs)
            throw new InvalidDataException($"ItemRespawnDelayMs must be between 0 and {GameRules.MaxRespawnDelayMs - 1} (brief: replaced within 2 s).");
    }
}
