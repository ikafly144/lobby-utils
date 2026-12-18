using BepInEx.Logging;
using System;
using System.IO;
using System.IO.Pipes;
using System.Runtime.Versioning;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LobbyUtils;

[SupportedOSPlatform("windows")]
public static class ProximityIPCServer
{
    private const string PipeNamePrefix = "LobbyUtilsProximityPipe";
    private const int StreamIntervalMs = 50; // 20Hz
    private const int WriteTimeoutMs = 1000;
    private const int HeartbeatTicks = 10; // 500ms
    private const long MaxSnapshotAgeMs = 1500;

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
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

                await pipe.WaitForConnectionAsync();
                _logger?.LogDebug("Proximity IPC client connected.");

                string? lastSent = null;
                int idleTicks = 0;

                while (pipe.IsConnected)
                {
                    var entry = ProximityStateCollector.GetLatestSnapshot();
                    if (entry != null)
                    {
                        long ageMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - entry.TimestampUtcMs;
                        if (ageMs <= MaxSnapshotAgeMs)
                        {
                            bool changed = !string.Equals(entry.Json, lastSent, StringComparison.Ordinal);
                            if (changed || ++idleTicks >= HeartbeatTicks)
                            {
                                var payload = Encoding.UTF8.GetBytes(entry.Json + "\n");
                                using var writeCts = new CancellationTokenSource(WriteTimeoutMs);
                                try
                                {
                                    await pipe.WriteAsync(payload, writeCts.Token);
                                }
                                catch (OperationCanceledException)
                                {
                                    _logger?.LogWarning("Proximity IPC write timed out; disconnecting stalled client.");
                                    break;
                                }
                                lastSent = entry.Json;
                                idleTicks = 0;
                            }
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
