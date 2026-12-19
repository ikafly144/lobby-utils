using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using InnerNet;
using System.Collections.Concurrent;
using System.Linq.Expressions;
using UnityEngine;

namespace LobbyUtils;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public readonly record struct LobbyConnectionInfo(
    bool HasClient,
    bool IsConnected,
    string GameState,
    int? GameId,
    string? LobbyCode,
    string? ServerIp,
    int? ServerPort,
    int? ClientId,
    int? HostId,
    bool? IsHost,
    bool? IsInGame,
    string? MatchMakerIp,
    int? MatchMakerPort,
    int? JoinedPlayers,
    int? MaxPlayers
);

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class LobbyManager
{
    private static readonly ConcurrentQueue<LobbyRequest> PendingRequests = new();
    private static readonly object ConnectionInfoLock = new();
    private static readonly object EndpointLock = new();
    private const float QueueDrainReadyDelaySeconds = 0.5f;
    private const float DirectJoinTrackTimeoutSeconds = 30.0f;
    private static string? _lastRequestedServerIp;
    private static int? _lastRequestedServerPort;
    private static string? _lastRequestedMatchMakerIp;
    private static ushort? _lastRequestedMatchMakerPort;
    private static string? _lastRequestedLobbyCode;
    private static bool _directJoinRegionReapplied;
    private static bool _directJoinWasConnected;
    private static float? _directJoinRequestedAt;
    private static float? _readyForJoinSince;
    private static bool _loggedQueueWait;
    private static string? _lastQueueWaitReason;
    private static LobbyConnectionInfo _connectionInfo = new(
        HasClient: false,
        IsConnected: false,
        GameState: InnerNetClient.GameStates.NotJoined.ToString(),
        GameId: null,
        LobbyCode: null,
        ServerIp: null,
        ServerPort: null,
        ClientId: null,
        HostId: null,
        IsHost: null,
        IsInGame: null,
        MatchMakerIp: null,
        MatchMakerPort: null,
        JoinedPlayers: null,
        MaxPlayers: null);
    private static int? _lastGameIdConversionError;

    public static LobbyConnectionInfo GetConnectionInfo()
    {
        lock (ConnectionInfoLock)
        {
            return _connectionInfo;
        }
    }

    public static void RefreshConnectionInfo()
    {
        UpdateConnectionInfo();
    }

    public static void Enqueue(LobbyRequest request, string source)
    {
        PendingRequests.Enqueue(request);
        LobbyUtilsPlugin.PluginLog.LogInfo($"Queued join request from {source}.");
    }

    public static void DrainAndAttemptConnection()
    {
        RefreshConnectionInfo();

        if (PendingRequests.IsEmpty)
        {
            _readyForJoinSince = null;
            _loggedQueueWait = false;
            _lastQueueWaitReason = null;
            return;
        }

        if (!IsReadyToProcessQueue(out string waitReason))
        {
            _readyForJoinSince = null;
            LogQueueWait(waitReason);
            return;
        }

        if (!_readyForJoinSince.HasValue)
        {
            _readyForJoinSince = Time.realtimeSinceStartup;
            LogQueueWait("startup state is stabilizing");
            return;
        }

        if (Time.realtimeSinceStartup - _readyForJoinSince.Value < QueueDrainReadyDelaySeconds)
        {
            return;
        }

        if (_loggedQueueWait)
        {
            LobbyUtilsPlugin.PluginLog.LogInfo("Game is ready. Processing queued join request(s).");
            _loggedQueueWait = false;
            _lastQueueWaitReason = null;
        }

        _readyForJoinSince = null;

        while (PendingRequests.TryDequeue(out var request))
        {
            ProcessRequest(request);
        }
    }

    private static bool IsReadyToProcessQueue(out string reason)
    {
        if (AmongUsClient.Instance == null)
        {
            reason = "AmongUsClient is not initialized";
            return false;
        }

        if (AmongUsClient.Instance.GameState != InnerNetClient.GameStates.NotJoined)
        {
            reason = $"game state is {AmongUsClient.Instance.GameState}";
            return false;
        }

        if (!UnityEngine.Object.FindObjectOfType<MainMenuManager>()?.finishStartup ?? false)
        {
            reason = "main menu is not initialized";
            return false;
        }

        if (!FastDestroyableSingleton<EOSManager>.Instance.HasFinishedLoginFlow())
        {
            reason = "EOS login flow is not finished";
            return false;
        }

        var serverManager = FastDestroyableSingleton<ServerManager>.Instance;
        if (serverManager == null || serverManager.AvailableRegions == null || serverManager.CurrentRegion == null)
        {
            reason = "ServerManager is not initialized";
            return false;
        }

        if (serverManager.state == UpdateState.Connecting)
        {
            reason = "ServerManager is updating servers";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    private static void LogQueueWait(string reason)
    {
        if (_loggedQueueWait && string.Equals(_lastQueueWaitReason, reason, StringComparison.Ordinal))
        {
            return;
        }

        _loggedQueueWait = true;
        _lastQueueWaitReason = reason;
        LobbyUtilsPlugin.PluginLog.LogInfo($"Queued join request is waiting until game preparation finishes ({reason}).");
    }

    private static void UpdateConnectionInfo()
    {
        if (AmongUsClient.Instance == null)
        {
            lock (ConnectionInfoLock)
            {
                _connectionInfo = new LobbyConnectionInfo(
                    HasClient: false,
                    IsConnected: false,
                    GameState: InnerNetClient.GameStates.NotJoined.ToString(),
                    GameId: null,
                    LobbyCode: null,
                    ServerIp: null,
                    ServerPort: null,
                    ClientId: null,
                    HostId: null,
                    IsHost: null,
                    IsInGame: null,
                    MatchMakerIp: null,
                    MatchMakerPort: null,
                    JoinedPlayers: null,
                    MaxPlayers: null);
            }
            return;
        }

        var client = AmongUsClient.Instance;
        string? lobbyCode = TryFormatLobbyCode(client.GameId);
        string? serverIp = GetServerIp();
        int? serverPort = GetServerPort();
        int? gameId = client.GameId != 0 ? client.GameId : null;
        bool isConnected = client.GameState != InnerNetClient.GameStates.NotJoined;

        var sm = FastDestroyableSingleton<ServerManager>.Instance;
        var server = GetPrimaryServer(sm?.CurrentRegion);
        bool hasObservedServer = TryGetObservedServerEndpoint(out string? observedServerIp, out int? observedServerPort);

        string? reapplyIp = null;
        ushort? reapplyPort = null;
        lock (EndpointLock)
        {
            bool expired = _directJoinRequestedAt.HasValue &&
                           (Time.realtimeSinceStartup - _directJoinRequestedAt.Value) > DirectJoinTrackTimeoutSeconds;

            if (isConnected && !string.IsNullOrWhiteSpace(_lastRequestedMatchMakerIp) && _lastRequestedMatchMakerPort.HasValue)
            {
                bool hasReqCode = !string.IsNullOrWhiteSpace(_lastRequestedLobbyCode);
                bool hasObsCode = !string.IsNullOrWhiteSpace(lobbyCode);
                bool matchesLobby = hasReqCode && hasObsCode &&
                                    string.Equals(_lastRequestedLobbyCode, lobbyCode, StringComparison.OrdinalIgnoreCase);
                bool differentLobby = hasReqCode && hasObsCode && !matchesLobby;
                bool matchesObservedServer = hasObservedServer &&
                                             !string.IsNullOrWhiteSpace(_lastRequestedServerIp) &&
                                             string.Equals(_lastRequestedServerIp, observedServerIp, StringComparison.OrdinalIgnoreCase) &&
                                             _lastRequestedServerPort == observedServerPort;

                if (differentLobby)
                {
                    ClearDirectJoinTrackingLocked();
                }
                else if (matchesLobby || (!hasObsCode && matchesObservedServer))
                {
                    _directJoinWasConnected = true;

                    bool targetValid = TryNormalizeMatchMaker(_lastRequestedMatchMakerIp, _lastRequestedMatchMakerPort, out string reqScheme, out string reqHost, out ushort reqPort);
                    if (targetValid && !MatchesNormalizedEndpoint(server, reqScheme, reqHost, reqPort) && !_directJoinRegionReapplied)
                    {
                        _directJoinRegionReapplied = true;
                        reapplyIp = _lastRequestedMatchMakerIp;
                        reapplyPort = _lastRequestedMatchMakerPort;
                    }
                }
                else if (expired)
                {
                    ClearDirectJoinTrackingLocked();
                }
            }
            else if (!isConnected && client.GameState == InnerNetClient.GameStates.NotJoined && PendingRequests.IsEmpty && (_directJoinWasConnected || expired))
            {
                ClearDirectJoinTrackingLocked();
            }
        }

        if (reapplyIp != null)
        {
            LobbyUtilsPlugin.PluginLog.LogInfo($"Detected reverted CurrentRegion during direct-join session; reapplying {reapplyIp}:{reapplyPort}.");
            ApplyMatchMakerRegion(reapplyIp, reapplyPort, "revert-guard");
            server = GetPrimaryServer(sm?.CurrentRegion);
        }

        string? matchMakerIp = server?.Ip;
        int? matchMakerPort = server?.Port;

        lock (ConnectionInfoLock)
        {
            _connectionInfo = new LobbyConnectionInfo(
                HasClient: true,
                IsConnected: isConnected,
                GameState: client.GameState.ToString(),
                GameId: gameId,
                LobbyCode: lobbyCode,
                ServerIp: serverIp,
                ServerPort: serverPort,
                ClientId: client.ClientId,
                HostId: client.HostId,
                IsHost: client.AmHost,
                IsInGame: client.IsInGame,
                MatchMakerIp: matchMakerIp,
                MatchMakerPort: matchMakerPort,
                JoinedPlayers: PlayerControl.AllPlayerControls.Count,
                MaxPlayers: GameManager.Instance?.LogicOptions?.currentGameOptions.MaxPlayers);
        }
    }

    private static void ClearDirectJoinTrackingLocked()
    {
        _lastRequestedServerIp = null;
        _lastRequestedServerPort = null;
        _lastRequestedMatchMakerIp = null;
        _lastRequestedMatchMakerPort = null;
        _lastRequestedLobbyCode = null;
        _directJoinRegionReapplied = false;
        _directJoinWasConnected = false;
        _directJoinRequestedAt = null;
    }

    private static bool TryGetObservedServerEndpoint(out string? observedIp, out int? observedPort)
    {
        observedIp = null;
        observedPort = null;
        try
        {
            var client = AmongUsClient.Instance;
            if (client == null || client.connection == null)
            {
                return false;
            }
            var rawIp = client.networkAddress;
            var port = client.networkPort;
            if (string.IsNullOrWhiteSpace(rawIp) || port <= 0)
            {
                return false;
            }
            observedIp = rawIp.Contains(':') ? $"[{rawIp}]" : rawIp;
            observedPort = port;
            return true;
        }
        catch (System.Exception)
        {
            return false;
        }
    }

    private static string? GetServerIp()
    {
        try
        {
            if (AmongUsClient.Instance.connection == null)
            {
                lock (EndpointLock)
                {
                    return _lastRequestedServerIp;
                }
            }

            var serverIp = AmongUsClient.Instance.networkAddress;
            if (serverIp != null)
            {
                string? address = serverIp.Contains(':') ? $"[{serverIp}]" : serverIp; // Format IPv6 addresses with brackets for consistency
                if (!string.IsNullOrWhiteSpace(address))
                {
                    return address;
                }
            }

            lock (EndpointLock)
            {
                return _lastRequestedServerIp;
            }
        }
        catch (System.Exception ex)
        {
            LobbyUtilsPlugin.PluginLog.LogWarning($"Failed to get server IP: {ex.Message}");
            lock (EndpointLock)
            {
                return _lastRequestedServerIp;
            }
        }
    }

    private static int? GetServerPort()
    {
        try
        {
            if (AmongUsClient.Instance.connection == null)
            {
                lock (EndpointLock)
                {
                    return _lastRequestedServerPort;
                }
            }

            var serverPort = AmongUsClient.Instance.networkPort;
            if (serverPort > 0)
            {
                return serverPort;
            }

            lock (EndpointLock)
            {
                return _lastRequestedServerPort;
            }
        }
        catch (System.Exception ex)
        {
            LobbyUtilsPlugin.PluginLog.LogWarning($"Failed to get server port: {ex.Message}");
            lock (EndpointLock)
            {
                return _lastRequestedServerPort;
            }
        }
    }

    private static string? TryFormatLobbyCode(int gameId)
    {
        if (gameId == 0)
        {
            return null;
        }

        try
        {
            _lastGameIdConversionError = null;
            return GameCode.IntToGameName(gameId);
        }
        catch (System.Exception ex)
        {
            if (_lastGameIdConversionError != gameId)
            {
                _lastGameIdConversionError = gameId;
                LobbyUtilsPlugin.PluginLog.LogWarning($"Lobby code conversion failed for gameId={gameId}: {ex.Message}");
            }

            return null;
        }
    }

    public static bool TryNormalizeMatchMaker(string? rawIp, ushort? rawPort, out string scheme, out string host, out ushort port)
    {
        scheme = "https";
        host = string.Empty;
        port = 0;

        if (string.IsNullOrWhiteSpace(rawIp))
        {
            return false;
        }

        string s = rawIp.Trim();
        bool hasExplicitScheme = false;
        if (s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            scheme = "https";
            hasExplicitScheme = true;
            s = s.Substring("https://".Length);
        }
        else if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            scheme = "http";
            hasExplicitScheme = true;
            s = s.Substring("http://".Length);
        }

        int pathIdx = s.IndexOfAny(['/', '?', '#']);
        if (pathIdx >= 0)
        {
            s = s.Substring(0, pathIdx);
        }
        s = s.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(s))
        {
            return false;
        }

        ushort embeddedPort = 0;
        string parsedHost = s;
        if (s.StartsWith('['))
        {
            int closeBracket = s.IndexOf(']');
            if (closeBracket < 0)
            {
                return false;
            }
            parsedHost = s.Substring(1, closeBracket - 1);
            if (closeBracket + 1 < s.Length)
            {
                if (s[closeBracket + 1] != ':')
                {
                    return false;
                }
                string portText = s.Substring(closeBracket + 2);
                if (!ushort.TryParse(portText, out embeddedPort) || embeddedPort == 0)
                {
                    return false;
                }
            }
        }
        else
        {
            int firstColon = s.IndexOf(':');
            int lastColon = s.LastIndexOf(':');
            if (firstColon >= 0 && firstColon == lastColon)
            {
                string portText = s.Substring(lastColon + 1);
                if (!ushort.TryParse(portText, out embeddedPort) || embeddedPort == 0)
                {
                    return false;
                }
                parsedHost = s.Substring(0, lastColon);
            }
        }

        parsedHost = parsedHost.Trim().ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(parsedHost))
        {
            return false;
        }

        ushort finalPort = rawPort.HasValue && rawPort.Value > 0 ? rawPort.Value : embeddedPort;
        if (finalPort == 0)
        {
            if (!hasExplicitScheme)
            {
                return false;
            }
            finalPort = string.Equals(scheme, "https", StringComparison.OrdinalIgnoreCase) ? (ushort)443 : (ushort)80;
        }

        if (!hasExplicitScheme)
        {
            scheme = finalPort == 443 ? "https" : "http";
        }

        host = parsedHost;
        port = finalPort;
        return true;
    }

    private static ServerInfo? GetPrimaryServer(IRegionInfo? region) => region?.Servers?.FirstOrDefault();

    private static bool MatchesNormalizedEndpoint(ServerInfo? srv, string targetScheme, string targetHost, ushort targetPort)
    {
        return srv != null &&
               TryNormalizeMatchMaker(srv.Ip, srv.Port, out string srvScheme, out string srvHost, out ushort srvPort) &&
               string.Equals(srvScheme, targetScheme, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(srvHost, targetHost, StringComparison.OrdinalIgnoreCase) &&
               srvPort == targetPort;
    }

    private static IRegionInfo? FindMatchingRegion(ServerManager serverManager, string targetScheme, string targetHost, ushort targetPort)
    {
        var regions = serverManager.AvailableRegions;
        if (regions == null)
        {
            return null;
        }

        for (int i = 0; i < regions.Length; i++)
        {
            var region = regions[i];
            if (region == null)
            {
                continue;
            }

            if (MatchesNormalizedEndpoint(GetPrimaryServer(region), targetScheme, targetHost, targetPort))
            {
                return region;
            }
        }

        return null;
    }

    private static bool ApplyMatchMakerRegion(string rawIp, ushort? rawPort, string context)
    {
        if (!TryNormalizeMatchMaker(rawIp, rawPort, out string scheme, out string host, out ushort port))
        {
            LobbyUtilsPlugin.PluginLog.LogWarning($"[{context}] Invalid matchmaker endpoint: '{rawIp}' (port={rawPort?.ToString() ?? "none"}).");
            return false;
        }

        var serverManager = FastDestroyableSingleton<ServerManager>.Instance;
        if (serverManager == null)
        {
            LobbyUtilsPlugin.PluginLog.LogWarning($"[{context}] ServerManager is null; cannot set matchmaker region to {scheme}://{host}:{port}.");
            return false;
        }

        var prevRegion = serverManager.CurrentRegion;
        var prevServer = GetPrimaryServer(prevRegion);
        LobbyUtilsPlugin.PluginLog.LogInfo($"[{context}] Switching region from '{prevRegion?.Name ?? "(none)"}' ({prevServer?.Ip ?? "-"}:{prevServer?.Port ?? 0}) to {scheme}://{host}:{port}.");

        var existing = FindMatchingRegion(serverManager, scheme, host, port);
        if (existing != null)
        {
            serverManager.SetRegion(existing);
        }
        else
        {
            string urlHost = host.Contains(':') ? $"[{host}]" : host;
            var servers = new Il2CppReferenceArray<ServerInfo>([new ServerInfo("http-1", $"{scheme}://{urlHost}", port, false)]);
            var region = new StaticHttpRegionInfo($"{host}:{port}", StringNames.NoTranslation, host, servers).TryCast<IRegionInfo>();
            if (region == null)
            {
                LobbyUtilsPlugin.PluginLog.LogWarning($"[{context}] Failed to construct StaticHttpRegionInfo for {scheme}://{urlHost}:{port}.");
                return false;
            }
            serverManager.AddOrUpdateRegion(region);
            serverManager.SetRegion(region);
        }

        var afterRegion = serverManager.CurrentRegion;
        var afterServer = GetPrimaryServer(afterRegion);
        bool matches = MatchesNormalizedEndpoint(afterServer, scheme, host, port);
        if (matches)
        {
            LobbyUtilsPlugin.PluginLog.LogInfo($"[{context}] Switched region to '{afterRegion?.Name ?? "(none)"}' ({afterServer?.Ip ?? "-"}:{afterServer?.Port ?? 0}).");
        }
        else
        {
            LobbyUtilsPlugin.PluginLog.LogWarning($"[{context}] CurrentRegion after SetRegion does not match target {scheme}://{host}:{port}: got '{afterRegion?.Name ?? "(none)"}' ({afterServer?.Ip ?? "-"}:{afterServer?.Port ?? 0}).");
        }
        return matches;
    }

    private static void ProcessRequest(LobbyRequest request)
    {
        bool hasCode = !string.IsNullOrWhiteSpace(request.LobbyCode);
        string mmHost = string.Empty;
        ushort mmPort = 0;
        bool hasMatchMaker = !string.IsNullOrWhiteSpace(request.MatchMakerIp) &&
                             TryNormalizeMatchMaker(request.MatchMakerIp, request.MatchMakerPort, out _, out mmHost, out mmPort);

        if (!hasCode)
        {
            if (hasMatchMaker)
            {
                LobbyUtilsPlugin.PluginLog.LogWarning("Ignored endpoint-only request. Lobby code is required for joining.");
            }
            return;
        }

        if (!TryConvertCode(request.LobbyCode!, out int gameId))
        {
            LobbyUtilsPlugin.PluginLog.LogError($"Invalid lobby code: {request.LobbyCode}");
            lock (EndpointLock)
            {
                ClearDirectJoinTrackingLocked();
            }
            return;
        }

        lock (EndpointLock)
        {
            _lastRequestedServerIp = request.ServerIp;
            _lastRequestedServerPort = request.ServerPort;
            if (hasMatchMaker)
            {
                _lastRequestedMatchMakerIp = request.MatchMakerIp;
                _lastRequestedMatchMakerPort = mmPort;
                _lastRequestedLobbyCode = request.LobbyCode;
                _directJoinRegionReapplied = false;
                _directJoinWasConnected = false;
                _directJoinRequestedAt = Time.realtimeSinceStartup;
            }
            else
            {
                _lastRequestedMatchMakerIp = null;
                _lastRequestedMatchMakerPort = null;
                _lastRequestedLobbyCode = null;
                _directJoinRegionReapplied = false;
                _directJoinWasConnected = false;
                _directJoinRequestedAt = null;
            }
        }

        if (hasMatchMaker)
        {
            ApplyMatchMakerRegion(request.MatchMakerIp!, mmPort, "direct-join");
            LobbyUtilsPlugin.PluginLog.LogInfo($"Applied custom matchmaker region {mmHost}:{mmPort} for lobby code {request.LobbyCode}");
        }

        AmongUsClient.Instance.StartCoroutine(AmongUsClient.Instance.CoJoinOnlinePublicGame(gameId, request.ServerIp, request.ServerPort, AmongUsClient.MainMenuTarget.OnlineMenu));
        if (hasMatchMaker)
        {
            LobbyUtilsPlugin.PluginLog.LogInfo($"Attempting lobby join with custom endpoint: {request.LobbyCode} via {request.ServerIp}:{request.ServerPort} ({gameId})");
            return;
        }

        LobbyUtilsPlugin.PluginLog.LogInfo($"Attempting lobby join: {request.LobbyCode} ({gameId})");
    }

    private static bool TryConvertCode(string code, out int result)
    {
        try
        {
            result = GameCode.GameNameToInt(code);
            return result != 0;
        }
        catch (System.Exception ex)
        {
            LobbyUtilsPlugin.PluginLog.LogError($"Lobby code conversion failed: {ex.Message}");
            result = 0;
            return false;
        }
    }
}

public static unsafe class FastDestroyableSingleton<T> where T : MonoBehaviour
{
    private static readonly IntPtr _fieldPtr;
    private static readonly Func<IntPtr, T> _createObject;
    static FastDestroyableSingleton()
    {
        _fieldPtr = IL2CPP.GetIl2CppField(Il2CppClassPointerStore<DestroyableSingleton<T>>.NativeClassPtr, nameof(DestroyableSingleton<T>._instance));
        var constructor = typeof(T).GetConstructor(new[] { typeof(IntPtr) });
        var ptr = Expression.Parameter(typeof(IntPtr));
        var create = Expression.New(constructor!, ptr);
        var lambda = Expression.Lambda<Func<IntPtr, T>>(create, ptr);
        _createObject = lambda.Compile();
    }

    public static T Instance
    {
        get
        {
            IntPtr objectPointer;
            IL2CPP.il2cpp_field_static_get_value(_fieldPtr, &objectPointer);
            return objectPointer == IntPtr.Zero ? DestroyableSingleton<T>.Instance : _createObject(objectPointer);
        }
    }
}

[HarmonyPatch(typeof(MainMenuManager), nameof(MainMenuManager.LateUpdate))]
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class MainMenuManagerPatch
{
    public static void Postfix()
    {
        LobbyManager.DrainAndAttemptConnection();
        ProximityStateCollector.Update();
    }
}

[HarmonyPatch(typeof(AmongUsClient), nameof(AmongUsClient.Update))]
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class AmongUsClientUpdatePatch
{
    public static void Postfix()
    {
        LobbyManager.DrainAndAttemptConnection();
        ProximityStateCollector.Update();
    }
}

[HarmonyPatch(typeof(DiscordManager), nameof(DiscordManager.Start))]
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class DiscordManagerStartPatch
{
    public static bool Prefix()
    {
        return false;
    }
}


[HarmonyPatch(typeof(DiscordManager), nameof(DiscordManager.FixedUpdate))]
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class DiscordManagerFixedUpdatePatch
{
    public static bool Prefix()
    {
        return false;
    }
}
