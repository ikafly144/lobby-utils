using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LobbyUtils;

public sealed class ProximityVec2
{
    [JsonPropertyName("x")]
    public float X { get; set; }

    [JsonPropertyName("y")]
    public float Y { get; set; }
}

public sealed class ProximityPlayerState
{
    [JsonPropertyName("clientId")]
    public int ClientId { get; set; }

    [JsonPropertyName("playerId")]
    public int PlayerId { get; set; }

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("colorId")]
    public int ColorId { get; set; }

    [JsonPropertyName("bodyColor")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BodyColor { get; set; }

    [JsonPropertyName("shadowColor")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ShadowColor { get; set; }

    [JsonPropertyName("x")]
    public float X { get; set; }

    [JsonPropertyName("y")]
    public float Y { get; set; }

    [JsonPropertyName("isDead")]
    public bool IsDead { get; set; }

    [JsonPropertyName("disconnected")]
    public bool Disconnected { get; set; }

    [JsonPropertyName("inVent")]
    public bool InVent { get; set; }

    [JsonPropertyName("isImpostor")]
    public bool IsImpostor { get; set; }

    [JsonPropertyName("isLocal")]
    public bool IsLocal { get; set; }

    [JsonPropertyName("occluded")]
    public bool Occluded { get; set; }

    [JsonPropertyName("occlusionFactor")]
    public float OcclusionFactor { get; set; }
}

public sealed class ProximitySnapshot
{
    [JsonPropertyName("v")]
    public int Version { get; set; } = 2;

    [JsonPropertyName("ts")]
    public long TimestampMs { get; set; }

    [JsonPropertyName("connected")]
    public bool Connected { get; set; }

    [JsonPropertyName("lobbyCode")]
    public string LobbyCode { get; set; } = string.Empty;

    [JsonPropertyName("serverIp")]
    public string ServerIp { get; set; } = string.Empty;

    [JsonPropertyName("serverPort")]
    public int ServerPort { get; set; }

    [JsonPropertyName("matchMakerIp")]
    public string MatchMakerIp { get; set; } = string.Empty;

    [JsonPropertyName("matchMakerPort")]
    public int MatchMakerPort { get; set; }

    [JsonPropertyName("gameState")]
    public string GameState { get; set; } = string.Empty;

    [JsonPropertyName("phase")]
    public string Phase { get; set; } = "Menu";

    [JsonPropertyName("mapId")]
    public int MapId { get; set; } = -1;

    [JsonPropertyName("hostClientId")]
    public int HostClientId { get; set; }

    [JsonPropertyName("localClientId")]
    public int LocalClientId { get; set; }

    [JsonPropertyName("localPlayerId")]
    public int LocalPlayerId { get; set; } = -1;

    [JsonPropertyName("commsSabotaged")]
    public bool CommsSabotaged { get; set; }

    [JsonPropertyName("lightsSabotaged")]
    public bool LightsSabotaged { get; set; }

    [JsonPropertyName("isWatchingCameras")]
    public bool IsWatchingCameras { get; set; }

    [JsonPropertyName("activeCameras")]
    public List<ProximityVec2>? ActiveCameras { get; set; }

    [JsonPropertyName("players")]
    public List<ProximityPlayerState> Players { get; set; } = [];
}
