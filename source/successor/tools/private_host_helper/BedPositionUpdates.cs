using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using HarmonyLib;
using UnityEngine;
using E = global::EHR;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    // EHR 8.1.2 sends a SnapTo per object per physics tick on Local.
    // With four beds, eight shops and fourteen generators, the repeated
    // datagrams can crowd out the host's own acknowledgements. Only the
    // base method is position maintenance. Gameplay and sprite changes
    // run separately, including the generator's own update.
    private static class BedPositionUpdates
    {
        private readonly record struct Sent(IntPtr Actor, Vector2 Point, long Next);
        private static readonly Dictionary<E.CustomNetObject, Sent> sent = new();
        private static long session, epoch, seen;
        private static uint vessel;
        private static int delayed;
        private static bool installed;

        internal static void Install(Harmony harmony)
        {
            if (!E.Main.Version.Equals(TargetVersion)) return;
            try
            {
                var method = AccessTools.DeclaredMethod(typeof(E.CustomNetObject), "OnFixedUpdate", Type.EmptyTypes);
                if (method == null || method.IsStatic || method.ReturnType != typeof(void)) return;
                harmony.Patch(method, prefix: new HarmonyMethod(typeof(BedPositionUpdates), nameof(Due)));
                installed = true;
            }
            catch (Exception ex)
            {
                events?.LogWarning("Bed Wars position pacing unavailable: " + ex.GetType().Name);
            }
        }

        internal static void Reset()
        {
            if (delayed > 0) events?.LogInfo($"Bed Wars retained {delayed} duplicate positions locally");
            sent.Clear();
            vessel = 0;
            seen = epoch = session = delayed = 0;
        }

        // Called for a bound guest on the Unity thread only.
        internal static void Observe(Room room)
        {
            if (!installed || room.Ship == 0 || room.Round <= 0 ||
                room.Phase is not (RoomPhase.Intro or RoomPhase.Playing)) return;
            if (room.Session != session || room.Round != epoch || room.Ship != vessel)
            {
                Reset();
                session = room.Session;
                epoch = room.Round;
                vessel = room.Ship;
            }
            seen = room.Tick;
        }

        private static bool Due(E.CustomNetObject __instance)
        {
            if (vessel == 0 || !watchRoom || lastLocal.Session != session ||
                lastLocal.Round != epoch || lastLocal.Ship != vessel ||
                lastLocal.Mode != (int)E.CustomGameMode.BedWars ||
                lastLocal.Phase is not (RoomPhase.Intro or RoomPhase.Playing)) return true;
            long now = Environment.TickCount64;
            if (now - seen is < 0 or > 500) return true;
            try
            {
                var type = __instance.GetType();
                if (type.Assembly != typeof(E.CustomNetObject).Assembly ||
                    type.FullName is not ("EHR.BedWarsItemGenerator" or "EHR.BedWarsShop" or
                        "EHR.BlueBed" or "EHR.GreenBed" or "EHR.RedBed" or "EHR.YellowBed")) return true;
                var client = AmongUsClient.Instance;
                if (!client || !client.AmHost || client.NetworkMode != NetworkModes.LocalGame ||
                    !__instance.playerControl) return true;
                var actor = __instance.playerControl.Pointer;
                var point = __instance.Position;
                bool known = sent.TryGetValue(__instance, out var old);
                if (known && old.Actor == actor && old.Point.x == point.x && old.Point.y == point.y && now < old.Next)
                {
                    ++delayed;
                    return false;
                }
                // Send the first position and every change immediately. Spread
                // unchanged refreshes across subsequent physics ticks.
                if (!known && sent.Count >= 64) sent.Clear();
                sent[__instance] = new Sent(actor, point, now + (known ? 520 : 100 + sent.Count % 26 * 20));
            }
            catch (Exception ex)
            {
                installed = false;
                Reset();
                events?.LogWarning("Bed Wars position pacing stopped: " + ex.GetType().Name);
            }
            return true;
        }
    }
}
