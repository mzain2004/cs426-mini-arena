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

    // Two-node cluster. Leaving PeerHost empty (or passing --standalone) runs a single node as in Parts 1 and 2.
    public string PeerHost { get; set; } = string.Empty;
    public string PeerNodeId { get; set; } = string.Empty;
    public string PrimaryNodeId { get; set; } = string.Empty;

    /// <summary>Internal port where this node accepts the peer link and answers STATE queries.</summary>
    public int ClusterPort { get; set; }

    /// <summary>The peer's ClusterPort.</summary>
    public int PeerClusterPort { get; set; }
    public int HeartbeatIntervalMs { get; set; } = 1000;
    public int HeartbeatMissLimit { get; set; } = 3;
    public int ClaimTimeoutMs { get; set; } = 500;
    public int OrphanGraceSeconds { get; set; } = 15;

    /// <summary>Test aid: every line sent to the peer is held back this long, so claims made at both nodes cross in flight.</summary>
    public int PeerSendDelayMs { get; set; }

    public bool ClusterEnabled => PeerHost.Length > 0;
    public bool IsPrimary => !ClusterEnabled || PrimaryNodeId == NodeId;

    /// <summary>The node with the lower ID dials the peer; the other waits for the connection.</summary>
    public bool DialsPeer => string.CompareOrdinal(NodeId, PeerNodeId) < 0;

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
        if (options.TryGetValue("peer-delay-ms", out string? peerDelay))
            config.PeerSendDelayMs = int.Parse(peerDelay);
        if (options.ContainsKey("standalone"))
            config.PeerHost = string.Empty;

        config.Validate();
        return config;
    }

    public IPAddress GetListenAddress() => IPAddress.Parse(ListenAddress);

    /// <summary>
    /// In a cluster the nodes hand out player IDs from interleaved sequences (1,3,5... and 2,4,6...) so that
    /// two players joining at the same moment on different nodes never get the same ID.
    /// </summary>
    public GameSettings ToGameSettings() => new(
        TimeSpan.FromSeconds(MatchSeconds),
        TimeSpan.FromMilliseconds(ItemRespawnDelayMs),
        TimeSpan.FromMilliseconds(ClaimRaceWindowMs),
        NodeId,
        FirstPlayerId: ClusterEnabled && !DialsPeer ? 2 : 1,
        PlayerIdStep: ClusterEnabled ? 2 : 1,
        OrphanGrace: TimeSpan.FromSeconds(OrphanGraceSeconds),
        ReservationHold: TimeSpan.FromMilliseconds(ClaimTimeoutMs * 2));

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
        if (ClusterEnabled)
            ValidateCluster();
        if (ItemRespawnDelayMs < 0 || ItemRespawnDelayMs >= GameRules.MaxRespawnDelayMs)
            throw new InvalidDataException($"ItemRespawnDelayMs must be between 0 and {GameRules.MaxRespawnDelayMs - 1} (brief: replaced within 2 s).");
    }

    private void ValidateCluster()
    {
        if (string.IsNullOrWhiteSpace(PeerNodeId) || PeerNodeId == NodeId)
            throw new InvalidDataException("PeerNodeId must be set and different from NodeId.");
        if (PrimaryNodeId != NodeId && PrimaryNodeId != PeerNodeId)
            throw new InvalidDataException("PrimaryNodeId must be NodeId or PeerNodeId.");
        foreach (int port in new[] { ClusterPort, PeerClusterPort })
        {
            if (port is < IPEndPoint.MinPort + 1 or > IPEndPoint.MaxPort)
                throw new InvalidDataException("ClusterPort and PeerClusterPort must be valid ports.");
        }
        if (ClusterPort == Port)
            throw new InvalidDataException("ClusterPort must differ from the client Port.");
        if (HeartbeatIntervalMs <= 0 || HeartbeatMissLimit <= 0 || ClaimTimeoutMs <= 0 || OrphanGraceSeconds <= 0 || PeerSendDelayMs < 0)
            throw new InvalidDataException("Heartbeat, claim timeout and orphan grace settings must be positive.");
    }
}
