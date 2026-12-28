using System;
using System.Runtime.Versioning;
using InnerNet;
using UnityEngine;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    // Among Us creates this menu locally. Observe the real picker opening, even
    // when the host closes it before the first guest frame. Never read the
    // host's chosen location or put arbitrary coordinates into a command.
    private static long spawnAt, spawnRound;
    private static uint spawnShip;
    private static int spawnMenu;

    private static void AirshipMenu(SpawnInMinigame __instance)
    {
        try
        {
            var c = AmongUsClient.Instance;
            var shipState = ShipStatus.Instance;
            if (!c || !c.AmHost || c.NetworkMode != NetworkModes.LocalGame ||
                c.GameState != InnerNetClient.GameStates.Started || !__instance ||
                !shipState || !shipState.TryCast<AirshipStatus>() || shipState.NetId == 0 ||
                GameManager.Instance?.LogicOptions?.MapId != 4 || __instance.Locations == null ||
                __instance.Locations.Length is < 3 or > 16) return;
            int mask = 0;
            foreach (var option in __instance.Locations)
            {
                Vector2 point = option.Location;
                int key = (Mathf.RoundToInt(10 * point.x), Mathf.RoundToInt(10 * point.y)) switch
                {
                    (-7,85) => 0, (-7,-10) => 1, (-70,-115) => 2,
                    (335,-15) => 3, (200,105) => 4, (155,0) => 5, _ => -1
                };
                if (key >= 0) mask |= 1 << key;
            }
            spawnMenu = mask;
            spawnShip = shipState.NetId;
            spawnRound = round;
            spawnAt = Environment.TickCount64;
            events?.LogInfo($"Airship spawn menu available mask={mask} step={CustomNetworkTransform.SNAP_TO_SEQUENCE_ID_BUFFER}");
        }
        catch (Exception e) { events?.LogWarning("Airship menu unavailable " + e.GetType().Name); }
    }

    private sealed partial class Slot
    {
        private static SpawnMenu SpawnPrompt(Room room, PlayerControl p)
        {
            if (room.Phase != RoomPhase.Playing || room.Round != spawnRound || room.Ship != spawnShip ||
                spawnAt == 0 || room.Tick - spawnAt is < 0 or > 17500 || spawnMenu == 0 ||
                field is not { Map: 4, Provider: "Stock" } || p.Data.IsDead || p.inVent || !p.NetTransform)
                return null;
            int step = CustomNetworkTransform.SNAP_TO_SEQUENCE_ID_BUFFER;
            if (step is <= 0 or > 1024) return null;
            return new(spawnAt, spawnMenu, p.NetTransform.lastSequenceId, step);
        }
    }
}
