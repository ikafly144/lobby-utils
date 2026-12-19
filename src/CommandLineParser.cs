using BepInEx.Logging;
using System;

namespace LobbyUtils;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public static class CommandLineParser
{
    public static LobbyRequest? Parse(string[] args, ManualLogSource logger)
    {
        string? lobbyCode = null;
        string? serverIp = null;
        ushort? serverPort = null;
        string? matchMakerIp = null;
        ushort? matchMakerPort = null;

        for (int i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--lobby-code", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                lobbyCode = args[i + 1];
                i++;
                continue;
            }

            if (string.Equals(args[i], "--server-ip", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                serverIp = args[i + 1];
                i++;
                continue;
            }

            if (string.Equals(args[i], "--server-port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                if (ushort.TryParse(args[i + 1], out var parsed))
                {
                    serverPort = parsed;
                }
                else
                {
                    logger.LogWarning($"Ignored invalid --server-port value: {args[i + 1]}");
                }
                i++;
                continue;
            }

            if (string.Equals(args[i], "--matchmaker-ip", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                matchMakerIp = args[i + 1];
                i++;
                continue;
            }

            if (string.Equals(args[i], "--matchmaker-port", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                if (ushort.TryParse(args[i + 1], out var parsed))
                {
                    matchMakerPort = parsed;
                }
                else
                {
                    logger.LogWarning($"Ignored invalid --matchmaker-port value: {args[i + 1]}");
                }
                i++;
            }
        }

        if (!string.IsNullOrWhiteSpace(lobbyCode) && !string.IsNullOrWhiteSpace(serverIp) && serverPort.HasValue)
        {
            if (!string.IsNullOrWhiteSpace(matchMakerIp))
            {
                if (LobbyManager.TryNormalizeMatchMaker(matchMakerIp, matchMakerPort, out _, out _, out ushort normalizedPort))
                {
                    logger.LogInfo($"Parsed CLI lobby code, server endpoint, and matchmaker endpoint: {lobbyCode} via {serverIp}:{serverPort.Value} with matchmaker {matchMakerIp}:{normalizedPort}");
                    return new LobbyRequest(lobbyCode, serverIp, serverPort.Value, matchMakerIp, normalizedPort);
                }
                logger.LogWarning($"Ignored invalid matchmaker endpoint: {matchMakerIp} (port={matchMakerPort?.ToString() ?? "none"}). Both --matchmaker-ip and --matchmaker-port (or a scheme/embedded port) are required.");
            }
            else if (matchMakerPort.HasValue)
            {
                logger.LogWarning("Both --matchmaker-ip and --matchmaker-port are required to use custom matchmaker join.");
            }
            logger.LogInfo($"Parsed CLI lobby code and server endpoint: {lobbyCode} via {serverIp}:{serverPort.Value}");
            return new LobbyRequest(lobbyCode, serverIp, serverPort.Value, null, null);
        }

        return null;
    }
}
