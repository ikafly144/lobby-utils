using BepInEx.Logging;
using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Threading.Tasks;

namespace LobbyUtils;

[SupportedOSPlatform("windows")]
public static class ProximityIPCServer
{
    private const string PipeNamePrefix = "LobbyUtilsProximityPipe";
    private const int StreamIntervalMs = 50; // 20Hz

    public static string PipeName { get; } = $"{PipeNamePrefix}-{Environment.ProcessId}";
    private static ManualLogSource? _logger;

    public static void Start(ManualLogSource logger)
    {
        _logger = logger;
        _logger.LogInfo($"Proximity IPC server started on pipe '{PipeName}' (pid={Environment.ProcessId}).");
        Task.Run(RunServerLoop);
    }

    private static async Task RunServerLoop()
    {
        while (true)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.InOut,
                    2,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await pipe.WaitForConnectionAsync();
                _logger?.LogDebug("Proximity IPC client connected.");

                using var writer = new StreamWriter(pipe) { AutoFlush = true };
                string? lastSent = null;
                int idleTicks = 0;

                while (pipe.IsConnected)
                {
                    var json = ProximityStateCollector.GetLatestSnapshotJson();
                    if (!string.IsNullOrEmpty(json))
                    {
                        // Always stream at 20Hz while connected so the client detects fresh state/heartbeats,
                        // or at least send when changed or every 10 ticks (500ms) for heartbeat.
                        if (!string.Equals(json, lastSent, StringComparison.Ordinal) || idleTicks >= 10)
                        {
                            await writer.WriteLineAsync(json);
                            lastSent = json;
                            idleTicks = 0;
                        }
                        else
                        {
                            idleTicks++;
                        }
                    }

                    await Task.Delay(StreamIntervalMs);
                }
            }
            catch (IOException)
            {
                // Client disconnected normally.
                await Task.Delay(200);
            }
            catch (UnauthorizedAccessException authEx)
            {
                _logger?.LogError($"Proximity IPC permission error: {authEx.Message}");
                await Task.Delay(1000);
            }
            catch (Exception ex)
            {
                _logger?.LogWarning($"Proximity IPC error: {ex.Message}");
                await Task.Delay(500);
            }
        }
    }
}
