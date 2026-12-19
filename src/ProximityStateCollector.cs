using Il2CppInterop.Runtime.InteropTypes.Arrays;
using InnerNet;
using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using System.Text.Json;
using System.Threading;
using UnityEngine;

namespace LobbyUtils;

public sealed record ProximitySnapshotEntry(string Json, long TimestampUtcMs);

[SupportedOSPlatform("windows")]
public static class ProximityStateCollector
{
    private const float UpdateIntervalSeconds = 0.05f; // 20Hz
    private const float MaxOcclusionCheckDistance = 26.0f;

    private static float _nextSampleRealtime;
    private static ProximitySnapshotEntry? _latestSnapshot;
    private static readonly Il2CppStructArray<RaycastHit2D> RayHits = new(8);

    public static ProximitySnapshotEntry? GetLatestSnapshot()
    {
        return Volatile.Read(ref _latestSnapshot);
    }

    public static string? GetLatestSnapshotJson()
    {
        return Volatile.Read(ref _latestSnapshot)?.Json;
    }

    public static void Update()
    {
        float now = Time.realtimeSinceStartup;
        if (now < _nextSampleRealtime)
        {
            return;
        }
        if (_nextSampleRealtime <= 0f)
        {
            _nextSampleRealtime = now + UpdateIntervalSeconds;
        }
        else
        {
            _nextSampleRealtime += UpdateIntervalSeconds;
            if (_nextSampleRealtime <= now)
            {
                _nextSampleRealtime = now + UpdateIntervalSeconds;
            }
        }

        try
        {
            var snapshot = CollectSnapshot();
            var json = JsonSerializer.Serialize(snapshot);
            Volatile.Write(ref _latestSnapshot, new ProximitySnapshotEntry(json, snapshot.TimestampMs));
        }
        catch (Exception ex)
        {
            LobbyUtilsPlugin.PluginLog?.LogDebug($"ProximityStateCollector error: {ex.Message}");
        }
    }

    private static ProximitySnapshot CollectSnapshot()
    {
        var conn = LobbyManager.GetConnectionInfo();
        var client = AmongUsClient.Instance;

        var snapshot = new ProximitySnapshot
        {
            Version = 2,
            TimestampMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            Connected = conn.IsConnected,
            LobbyCode = conn.LobbyCode ?? string.Empty,
            ServerIp = conn.ServerIp ?? string.Empty,
            ServerPort = conn.ServerPort ?? 0,
            MatchMakerIp = conn.MatchMakerIp ?? string.Empty,
            MatchMakerPort = conn.MatchMakerPort ?? 0,
            GameState = conn.GameState,
            HostClientId = conn.HostId ?? 0,
            LocalClientId = conn.ClientId ?? 0,
        };

        if (client == null || !conn.IsConnected)
        {
            snapshot.Phase = "Menu";
            return snapshot;
        }

        snapshot.Phase = DeterminePhase(client);

        var ship = ShipStatus.Instance;
        if (ship != null)
        {
            snapshot.MapId = (int)ship.Type;
            ReadSabotageStates(ship, out bool comms, out bool lights);
            snapshot.CommsSabotaged = comms;
            snapshot.LightsSabotaged = lights;
        }

        ReadCameraState(ship, out bool watchingCams, out var activeCams);
        snapshot.IsWatchingCameras = watchingCams;
        snapshot.ActiveCameras = activeCams;

        var localPlayer = PlayerControl.LocalPlayer;
        Vector2 localPos = Vector2.zero;
        bool hasLocalPos = false;
        if (localPlayer != null)
        {
            snapshot.LocalPlayerId = localPlayer.PlayerId;
            localPos = localPlayer.GetTruePosition();
            hasLocalPos = true;
        }

        var allPlayers = PlayerControl.AllPlayerControls;
        if (allPlayers == null)
        {
            return snapshot;
        }

        bool computeOcclusion = snapshot.Phase == "Tasks" && hasLocalPos;
        Il2CppStructArray<Color32>? playerColors = null;
        Il2CppStructArray<Color32>? shadowColors = null;
        try
        {
            playerColors = Palette.PlayerColors;
            shadowColors = Palette.ShadowColors;
        }
        catch
        {
            // Palette may be unavailable during early initialization; clients fall back to vanilla colors.
        }

        for (int i = 0; i < allPlayers.Count; i++)
        {
            var pc = allPlayers[i];
            if (pc == null)
            {
                continue;
            }

            var data = pc.Data;
            int clientId = client.GetClientIdFromCharacter(pc);
            if (clientId <= 0 && data != null)
            {
                clientId = data.ClientId;
            }

            Vector2 pos = pc.GetTruePosition();
            bool isLocal = localPlayer != null && pc == localPlayer;
            bool isDead = data != null && data.IsDead;
            bool disconnected = data != null && data.Disconnected;
            bool isImpostor = data?.Role != null && data.Role.IsImpostor;
            string name = data?.PlayerName ?? string.Empty;
            int colorId = data?.DefaultOutfit?.ColorId ?? 0;

            bool occluded = false;
            float occlusionFactor = 0f;
            if (computeOcclusion && !isLocal && !isDead && !disconnected)
            {
                ComputeWallOcclusion(localPos, pos, out occluded, out occlusionFactor);
            }

            snapshot.Players.Add(new ProximityPlayerState
            {
                ClientId = clientId,
                PlayerId = pc.PlayerId,
                Name = name,
                ColorId = colorId,
                BodyColor = TryFormatPaletteColor(playerColors, colorId),
                ShadowColor = TryFormatPaletteColor(shadowColors, colorId),
                X = pos.x,
                Y = pos.y,
                IsDead = isDead,
                Disconnected = disconnected,
                InVent = pc.inVent,
                IsImpostor = isImpostor,
                IsLocal = isLocal,
                Occluded = occluded,
                OcclusionFactor = occlusionFactor,
            });
        }

        return snapshot;
    }

    private static string? TryFormatPaletteColor(Il2CppStructArray<Color32>? colors, int colorId)
    {
        if (colors == null || colorId < 0 || colorId >= colors.Length)
        {
            return null;
        }
        var c = colors[colorId];
        return $"#{c.r:X2}{c.g:X2}{c.b:X2}";
    }

    private static string DeterminePhase(AmongUsClient client)
    {
        if (client.GameState == InnerNetClient.GameStates.Joined)
        {
            return "Lobby";
        }
        if (IntroCutscene.Instance != null)
        {
            return "Intro";
        }
        if (ExileController.Instance != null)
        {
            return "Exile";
        }
        if (MeetingHud.Instance != null)
        {
            return "Meeting";
        }
        if (client.GameState == InnerNetClient.GameStates.Started)
        {
            return "Tasks";
        }
        return "Lobby";
    }

    private static void ReadSabotageStates(ShipStatus ship, out bool commsSabotaged, out bool lightsSabotaged)
    {
        commsSabotaged = false;
        lightsSabotaged = false;
        var systems = ship.Systems;
        if (systems == null)
        {
            return;
        }

        if (systems.TryGetValue(SystemTypes.Comms, out var commsSys) && commsSys != null)
        {
            var hudOverride = commsSys.TryCast<HudOverrideSystemType>();
            if (hudOverride != null && hudOverride.IsActive)
            {
                commsSabotaged = true;
            }
            else
            {
                var hqHud = commsSys.TryCast<HqHudSystemType>();
                if (hqHud != null && hqHud.IsActive)
                {
                    commsSabotaged = true;
                }
            }
        }

        if (systems.TryGetValue(SystemTypes.Electrical, out var elecSys) && elecSys != null)
        {
            var switchSys = elecSys.TryCast<SwitchSystem>();
            if (switchSys != null && switchSys.IsActive)
            {
                lightsSabotaged = true;
            }
        }
    }

    private static void ReadCameraState(ShipStatus? ship, out bool isWatching, out List<ProximityVec2>? cameras)
    {
        isWatching = false;
        cameras = null;

        var minigame = Minigame.Instance;
        if (minigame == null)
        {
            return;
        }

        var surv = minigame.TryCast<SurveillanceMinigame>();
        if (surv != null)
        {
            isWatching = true;
            if (!surv.isStatic && ship != null && ship.AllCameras != null)
            {
                cameras = new List<ProximityVec2>(ship.AllCameras.Count);
                for (int i = 0; i < ship.AllCameras.Count; i++)
                {
                    var cam = ship.AllCameras[i];
                    if (cam == null) continue;
                    var pos = cam.transform.position;
                    cameras.Add(new ProximityVec2 { X = pos.x, Y = pos.y });
                }
            }
            return;
        }

        var planetSurv = minigame.TryCast<PlanetSurveillanceMinigame>();
        if (planetSurv != null)
        {
            isWatching = true;
            if (!planetSurv.isStatic && planetSurv.survCameras != null)
            {
                int idx = planetSurv.currentCamera;
                if (idx >= 0 && idx < planetSurv.survCameras.Count)
                {
                    var cam = planetSurv.survCameras[idx];
                    if (cam != null)
                    {
                        var pos = cam.transform.position;
                        cameras = [new ProximityVec2 { X = pos.x, Y = pos.y }];
                    }
                }
            }
        }
    }

    private static void ComputeWallOcclusion(Vector2 from, Vector2 to, out bool occluded, out float occlusionFactor)
    {
        occluded = false;
        occlusionFactor = 0f;

        Vector2 diff = to - from;
        float dist = diff.magnitude;
        if (dist <= 0.05f || dist > MaxOcclusionCheckDistance)
        {
            return;
        }

        Vector2 dir = diff / dist;
        int hits = Physics2D.RaycastNonAlloc(from, dir, RayHits, dist, Constants.ShadowMask);
        if (hits > 0)
        {
            occluded = true;
            occlusionFactor = Math.Min(1.0f, 0.70f + 0.30f * (hits - 1));
        }
    }
}
