using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Versioning;
using HarmonyLib;
using InnerNet;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    // EHR 8.0.3's Windows MapRoom.Start postfix fills two unrelated timer
    // caches from one pointer. On The Skeld, DoorsUpdate can then try to
    // read a dictionary through the wrong IL2CPP type. Normalize only the
    // display caches, after EHR. Do not touch door state or any game option.
    private static FieldInfo timedDisplay, automaticDisplay, doorIcons;
    private static long loggedDoorRound = -1;

    private void InstallDoorOverlay()
    {
        var type = typeof(global::EHR.Main).Assembly.GetType("EHR.Patches.MapRoomDoorsUpdatePatch", true);
        FieldInfo Cache<T>(string name)
        {
            var field = type.GetField(name, BindingFlags.Static | BindingFlags.Public);
            if (field == null || field.FieldType != typeof(T))
                throw new InvalidOperationException("Unsupported EHR door display.");
            return field;
        }
        timedDisplay = Cache<DoorsSystemType>("DoorsSystemType");
        automaticDisplay = Cache<AutoDoorsSystemType>("AutoDoorsSystemType");
        doorIcons = Cache<Dictionary<SystemTypes, AutoOpenDoor>>("AutoOpenDoors");
        patches.Patch(AccessTools.Method(typeof(MapRoom), "Start"), postfix:
            new HarmonyMethod(typeof(PrivateHostPlugin), nameof(RefreshDoorDisplay))
            {
                after = new[] { "com.gurge44.endlesshostroles" }, priority = Priority.Last
            });
    }

    private static void RefreshDoorDisplay()
    {
        var client = AmongUsClient.Instance;
        if (map == null || !client || !client.AmHost || client.NetworkMode != NetworkModes.LocalGame ||
            !GameManager.Instance || GameManager.Instance.LogicOptions == null ||
            GameManager.Instance.LogicOptions.MapId != 0 || !global::EHR.Main.Version.Equals(TargetVersion) ||
            global::EHR.Options.CurrentGameMode != global::EHR.CustomGameMode.Standard) return;

        bool both = timedDisplay.GetValue(null) != null && automaticDisplay.GetValue(null) != null;
        timedDisplay.SetValue(null, null);
        automaticDisplay.SetValue(null, null);
        try
        {
            var shipState = ShipStatus.Instance;
            if (!shipState || !shipState.Systems.TryGetValue(SystemTypes.Doors, out var doors) || doors == null)
                return;
            var automatic = doors.TryCast<AutoDoorsSystemType>();
            var timed = doors.TryCast<DoorsSystemType>();
            if ((automatic == null) == (timed == null)) throw new InvalidOperationException();
            if (automatic != null && doorIcons.GetValue(null) is Dictionary<SystemTypes, AutoOpenDoor> icons)
            {
                // OpenableDoor wrappers may be typed only as their base class.
                icons.Clear();
                foreach (var door in shipState.AllDoors)
                    if (door && door.TryCast<AutoOpenDoor>() is { } item) icons[door.Room] = item;
            }
            timedDisplay.SetValue(null, timed);
            automaticDisplay.SetValue(null, automatic);
            if (loggedDoorRound != round)
            {
                loggedDoorRound = round;
                events.LogInfo($"Local door display checked (two caches: {both}, automatic: {automatic != null})");
            }
        }
        catch (Exception ex)
        {
            events.LogWarning("Local door timers unavailable (" + ex.GetType().Name + ")");
        }
    }
}
