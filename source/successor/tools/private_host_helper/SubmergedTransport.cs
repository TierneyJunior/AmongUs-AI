using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Versioning;
using BepInEx.Unity.IL2CPP;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using E = global::EHR;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private void InstallSubmerged()
    {
        if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(E.SubmergedCompatibility.SubmergedGuid, out var plugin))
            return;
        try
        {
            var spawn = plugin.Instance.GetType().Assembly.GetType("Submerged.SpawnIn.SubmarineSpawnInSystem");
            var step = spawn?.GetMethod("Deteriorate", new[] { typeof(float) });
            if (step == null || step.ReturnType != typeof(void) || step.IsStatic)
                throw new MissingMethodException();
            patches.Patch(AccessTools.Method(typeof(ShipStatus), nameof(ShipStatus.PrespawnStep)),
                prefix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(OpenLocalBoarding)));
            patches.Patch(step, prefix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(WaitForLocalBoarding)));
            patches.Patch(AccessTools.Method(typeof(ShipStatus), nameof(ShipStatus.Awake)),
                prefix: new HarmonyMethod(typeof(PrivateHostPlugin), nameof(PrepareLocalSubmerged)));
            localBoarding = true;
            SubmergedRace.Install(patches);
            var oxygen = plugin.Instance.GetType().Assembly.GetType("Submerged.Systems.Oxygen.SubmarineOxygenSystem");
            if (oxygen?.GetMethod("Serialize") is { IsStatic: false } write)
                patches.Patch(write, prefix: new HarmonyMethod(typeof(Submarine), nameof(Submarine.RecordExpiry)));
        }
        catch (Exception ex)
        {
            Log.LogWarning("Submerged boarding compatibility unavailable: " + ex.GetType().Name);
        }
    }

    // EHR marks every participant disconnected for a short time while roles
    // are being assigned. Submerged normally advances once all connected
    // players are ready. An empty roster can advance straight past Done.
    // Keep the initial countdown still until the real selector opens.
    // Never alter the roster, the ready set, or the selected deck.
    private static bool localBoarding;
    private static IntPtr pendingBoarding;
    private static long boardingUntil;

    private static bool WaitingForSelector(ShipStatus vessel) =>
        pendingBoarding != IntPtr.Zero && Environment.TickCount64 < boardingUntil &&
        vessel && vessel.Pointer == pendingBoarding && AmongUsClient.Instance &&
        AmongUsClient.Instance.AmHost && AmongUsClient.Instance.NetworkMode == NetworkModes.LocalGame;

    private static bool WaitForLocalBoarding() =>
        pendingBoarding == IntPtr.Zero || !WaitingForSelector(ShipStatus.Instance);

    private static void OpenLocalBoarding(ShipStatus __instance)
    {
        if (pendingBoarding == IntPtr.Zero || !__instance || __instance.Pointer != pendingBoarding) return;
        pendingBoarding = IntPtr.Zero;
        events?.LogInfo("Submerged local boarding open");
    }

    // v19 creates the Social Medium system in ShipStatus.Awake. Older
    // submarine bundles predate that field, so spawning their ship fails
    // before any of its systems are set up. Use the installed game's prefab
    // on the live instance only. Leave both source assets alone.
    private static void PrepareLocalSubmerged(ShipStatus __instance)
    {
        try
        {
            pendingBoarding = IntPtr.Zero;
            if (!__instance || (int)__instance.Type != 6 || !E.SubmergedCompatibility.Loaded ||
                !__instance.gameObject.scene.IsValid()) return;
            var c = AmongUsClient.Instance;
            if (!c || !c.AmHost || c.NetworkMode != NetworkModes.LocalGame ||
                !GameManager.Instance || GameManager.Instance.LogicOptions?.currentGameOptions?.GameMode !=
                    AmongUs.GameOptions.GameModes.Normal ||
                !IL2CPPChainloader.Instance.Plugins.TryGetValue(E.SubmergedCompatibility.SubmergedGuid, out var plugin))
                return;
            pendingBoarding = __instance.Pointer;
            boardingUntil = Environment.TickCount64 + 60000;
            if (__instance.socialMediumFeedSystemPrefab) return;
            var loader = plugin.Instance.GetType().Assembly.GetType("Submerged.Map.MapLoader");
            if (loader?.GetProperty("Skeld")?.GetValue(null) is ShipStatus stock &&
                stock && stock.socialMediumFeedSystemPrefab && stock.Pointer != __instance.Pointer)
            {
                __instance.socialMediumFeedSystemPrefab = stock.socialMediumFeedSystemPrefab;
                events?.LogInfo("Submerged using installed v19 feed system on local ship");
            }
            else events?.LogWarning("Submerged needs a v19 feed system");
        }
        catch (Exception ex)
        {
            events?.LogWarning("Submerged ship preparation unavailable: " + ex.GetType().Name);
        }
    }

    // Optional map integration. Read the public selector state once for the
    // entire room. Never load another plugin or use its private player list.
    private static partial class Submarine
    {
        private static int seenFrame = -1, ticket, stage, previous;
        private static IntPtr current;
        private static uint ship;
        private static bool unsupported;
        private static PropertyInfo singleton;
        private static FieldInfo phase;
        private const int SystemId = (int)E.SubmergedCompatibility.SubmergedSystemTypes.SubmarineSpawnInSystem;

        // This is the appearance indicator from this player's own task list.
        // Never use another player's clock or assume an unknown clock is open.
        private static bool sharkChecked;
        private static MethodInfo sharkCast;
        private static FieldInfo visible;

        internal static bool SharkInSight(NormalPlayerTask task)
        {
            try
            {
                if (!sharkChecked)
                {
                    sharkChecked = true;
                    if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(E.SubmergedCompatibility.SubmergedGuid, out var plugin))
                        return false;
                    var shark = plugin.Instance.GetType().Assembly.GetType(
                        "Submerged.Minigames.CustomMinigames.SpotWhaleShark.WhaleSharkTask");
                    if (shark == null || !typeof(NormalPlayerTask).IsAssignableFrom(shark)) return false;
                    visible = shark.GetField("visible", BindingFlags.Public | BindingFlags.Instance);
                    if (visible?.FieldType == typeof(bool))
                        sharkCast = typeof(Il2CppObjectBase).GetMethod("TryCast", Type.EmptyTypes)?.MakeGenericMethod(shark);
                }
                return sharkCast?.Invoke(task, null) is { } own && visible.GetValue(own) is true;
            }
            catch (Exception ex)
            {
                sharkCast = null;
                events?.LogWarning("Submerged task timer unavailable: " + ex.GetType().Name);
                return false;
            }
        }

        private static bool oxygenChecked;
        private static PropertyInfo oxygenInstance;
        private static FieldInfo countdown, masks, oxygenExpired, oxygenRecent;

        private static IntPtr expiredOxygen;
        private static long expiredAt;

        // Serialize clears the one-frame event. Latch that public notice so
        // slower guest observations can receive it too. Do not inspect the
        // writer, change the event or infer death from a missing timer.
        internal static void RecordExpiry(object __instance)
        {
            try
            {
                var client = AmongUsClient.Instance;
                if (!client || !client.AmHost || client.NetworkMode != NetworkModes.LocalGame ||
                    __instance is not Il2CppObjectBase current || oxygenExpired?.GetValue(current) is not true ||
                    !ShipStatus.Instance || (int)ShipStatus.Instance.Type != 6) return;
                expiredOxygen = current.Pointer;
                expiredAt = Environment.TickCount64;
            }
            catch (Exception) { expiredOxygen = IntPtr.Zero; }
        }

        internal static bool HasMasks(out Il2CppObjectBase system)
        {
            system = null;
            try
            {
                if (!oxygenChecked)
                {
                    oxygenChecked = true;
                    if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(E.SubmergedCompatibility.SubmergedGuid, out var plugin))
                        return false;
                    var type = plugin.Instance.GetType().Assembly.GetType("Submerged.Systems.Oxygen.SubmarineOxygenSystem");
                    countdown = type?.GetField("countdown");
                    masks = type?.GetField("playersWithMask");
                    oxygenExpired = type?.GetField("doKillCheckSerialized");
                    oxygenRecent = type?.GetField("recentlyActive");
                    if (countdown?.FieldType == typeof(float) && masks?.FieldType == typeof(HashSet<byte>) &&
                        oxygenExpired?.FieldType == typeof(bool) && oxygenRecent?.FieldType == typeof(float))
                        oxygenInstance = type.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                    if (oxygenInstance == null) events?.LogWarning("Submerged mask API unavailable");
                }
                if (oxygenInstance?.GetValue(null) is not Il2CppObjectBase live ||
                    !ShipStatus.Instance.Systems.TryGetValue((SystemTypes)Crisis.Oxygen, out var entry) ||
                    entry == null || live.Pointer != entry.Pointer) return false;
                system = live;
                return true;
            }
            catch (Exception ex)
            {
                oxygenInstance = null;
                events?.LogWarning("Submerged mask API unavailable: " + ex.GetType().Name);
                return false;
            }
        }

        // Mirror the mask arrow on the guest's deck. Read just this suit's
        // indicator. Do not enumerate or publish who else collected a mask.
        internal static int Mask(PlayerControl player, out float remaining)
        {
            remaining = 0;
            try
            {
                if (!HasMasks(out var live) || countdown.GetValue(live) is not float left ||
                    masks.GetValue(live) is not HashSet<byte> flags) return -1;
                bool own = flags.Contains(player.PlayerId);
                if (left is > 0 and < 10000)
                {
                    remaining = left;
                    return own ? Crisis.WearingMask : Crisis.NeedsMask;
                }
                // Cleared emergencies and meetings do not trigger expiry.
                bool expired = oxygenExpired.GetValue(live) is true ||
                    expiredOxygen == live.Pointer && Environment.TickCount64 - expiredAt is >= 0 and < 500;
                return !own && left == 10000 && expired &&
                    oxygenRecent.GetValue(live) is float recent && recent > 0 ? Crisis.MissedMask : -1;
            }
            catch (Exception ex)
            {
                oxygenInstance = null;
                events?.LogWarning("Submerged mask indicator unavailable: " + ex.GetType().Name);
                return -1;
            }
        }

        internal static int Boarding(Room room)
        {
            if (room.Map != 6 || room.Ship == 0 || room.Round < 1 ||
                room.Phase is not (RoomPhase.Intro or RoomPhase.Playing or RoomPhase.Meeting) ||
                !E.SubmergedCompatibility.IsSubmerged() || ShipStatus.Instance.NetId != room.Ship ||
                MeetingHud.Instance || WaitingForSelector(ShipStatus.Instance)) return 0;
            if (seenFrame == Time.frameCount && ship == room.Ship) return stage * ticket;
            seenFrame = Time.frameCount;
            stage = 0;
            try
            {
                var vessel = ShipStatus.Instance;
                if (ship != room.Ship || current != vessel.Pointer)
                {
                    ship = room.Ship;
                    current = vessel.Pointer;
                    previous = 0;
                    unsupported = true;
                    if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(E.SubmergedCompatibility.SubmergedGuid, out var plugin))
                        return 0;
                    var system = plugin.Instance.GetType().Assembly.GetType("Submerged.SpawnIn.SubmarineSpawnInSystem");
                    singleton = system?.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                    phase = system?.GetField("currentState", BindingFlags.Public | BindingFlags.Instance);
                    unsupported = system == null || singleton?.PropertyType != system || phase?.FieldType.IsEnum != true;
                    if (unsupported) events?.LogWarning("Submerged boarding API unavailable");
                }
                if (unsupported || !vessel.Systems.TryGetValue((SystemTypes)SystemId, out var entry) ||
                    singleton.GetValue(null) is not Il2CppObjectBase live || entry == null ||
                    entry.Pointer != live.Pointer) return 0;
                stage = phase.GetValue(live)?.ToString() switch { "Loading" => 1, "Spawning" => -1, _ => 0 };
                if (stage == 0 && previous != 0)
                {
                    events?.LogInfo("Submerged boarding closed at " + phase.GetValue(live));
                    previous = 0;
                }
                if (stage != 0 && stage != previous)
                {
                    ticket = ticket is <= 0 or >= int.MaxValue ? 1 : ticket + 1;
                    previous = stage;
                    events?.LogInfo(stage > 0 ? "Submerged loading" : "Submerged deck selection");
                }
                return stage * ticket;
            }
            catch (Exception)
            {
                unsupported = true;
                stage = 0;
                events?.LogWarning("Submerged boarding data unavailable for this ship");
                return 0;
            }
        }
    }
}
