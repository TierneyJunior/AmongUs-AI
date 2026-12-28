using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Versioning;
using HarmonyLib;
using UnityEngine;
using E = global::EHR;
using Race = global::EHR.Gamemodes.Deathrace;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    // EHR 8.1.2 defines a Submerged course but neither starting position
    // exists in the random-spawn lookup. The generic race filter also
    // discards both mandatory decon rooms and counts a lift car as a wrong
    // turn. Keep these corrections inside EHR's Local race on the surveyed
    // submarine. Never change the shared tracks, player data or scores.
    private static class SubmergedRace
    {
        private static FieldInfo points;
        private static IntPtr vessel;
        private static Vector2 central;
        private static uint net;
        private static long epoch;
        private static bool installed;
        private const int Upper = (int)E.SubmergedCompatibility.SubmergedSystemTypes.UpperCentral;

        internal static void Install(Harmony harmony)
        {
            if (!E.Main.Version.Equals(TargetVersion)) return;
            try
            {
                var type = typeof(Race).Assembly.GetType("EHR.RandomSpawn+SubmergedSpawnMap", true);
                points = AccessTools.Field(type, "positions");
                if (points?.FieldType != typeof(Dictionary<SystemTypes, Vector2>)) throw new MissingFieldException();
                harmony.Patch(AccessTools.Method(typeof(Race.FixedUpdatePatch), "Postfix"),
                    transpiler: new HarmonyMethod(typeof(SubmergedRace), nameof(RoomChecks)));
                harmony.Patch(AccessTools.Constructor(type, Type.EmptyTypes),
                    postfix: new HarmonyMethod(typeof(SubmergedRace), nameof(StartPoints)));
                installed = true;
            }
            catch (Exception ex)
            {
                events?.LogWarning("Submerged race integration unavailable: " + ex.GetType().Name);
            }
        }

        internal static void Survey(Playfield plan, ShipStatus shipState)
        {
            vessel = IntPtr.Zero;
            if (!installed || plan is not { Map: 6, Provider: "Submerged", Mode: "Deathrace" } ||
                !shipState || !Race.Tracks.TryGetValue((MapNames)6, out var course) || course.Count < 2 ||
                (int)course[0] != Upper || (int)course[^1] != 102 ||
                !Race.CoordinateChecks.ContainsKey(102) ||
                Array.Find(plan.Places, p => p.Room == Upper) is not { } start ||
                !DeckGrid.InWorld(start.X, start.Y)) return;
            central = new Vector2(start.X, start.Y);
            vessel = shipState.Pointer;
            net = shipState.NetId;
            epoch = round;
            events?.LogInfo("Submerged race start points surveyed");
        }

        private static bool Active()
        {
            if (vessel == IntPtr.Zero || epoch != round || lastLocal.Map != 6 ||
                lastLocal.Phase is not (RoomPhase.Intro or RoomPhase.Playing)) return false;
            var c = AmongUsClient.Instance;
            var s = ShipStatus.Instance;
            return c && c.AmHost && c.NetworkMode == NetworkModes.LocalGame && s &&
                s.Pointer == vessel && s.NetId == net && E.Options.CurrentGameMode == E.CustomGameMode.Deathrace;
        }

        private static void StartPoints(object __instance)
        {
            if (!Active() || points.GetValue(__instance) is not Dictionary<SystemTypes, Vector2> mapPoints ||
                !Race.CoordinateChecks.TryGetValue(102, out var marker) || !DeckGrid.InWorld(marker.x, marker.y)) return;
            // This dictionary belongs only to the newly constructed spawn map.
            mapPoints.TryAdd((SystemTypes)102, marker);
            mapPoints.TryAdd((SystemTypes)Upper, central);
            events?.LogInfo("Submerged race start lookup ready");
        }

        private static SystemTypes StartRoom(Dictionary<MapNames, SystemTypes> spawn, MapNames mapName)
        {
            if ((int)mapName != 6 || !Active() || spawn.ContainsKey(mapName)) return spawn[mapName];
            return Race.Clockwise ? (SystemTypes)E.SubmergedCompatibility.SubmergedSystemTypes.UpperLobby :
                (SystemTypes)Upper;
        }

        private static SystemTypes RoomCategory(PlainShipRoom room)
        {
            var id = room.RoomId;
            if (!Active()) return id;
            // Only the hallway exclusion predicate sees this category.
            // EHR reads the actual IDs in every checkpoint comparison.
            if ((int)id is >= 136 and <= 140) return SystemTypes.Hallway;
            return id is SystemTypes.Decontamination2 or SystemTypes.Decontamination3
                ? SystemTypes.Decontamination : id;
        }

        private static IEnumerable<CodeInstruction> RoomChecks(IEnumerable<CodeInstruction> input)
        {
            var code = new List<CodeInstruction>(input);
            var room = AccessTools.PropertyGetter(typeof(PlainShipRoom), "RoomId");
            var spawn = AccessTools.PropertyGetter(typeof(Dictionary<MapNames, SystemTypes>), "Item");
            var gate = code.FindIndex(i => i.LoadsField(AccessTools.Field(typeof(Race), nameof(Race.CoordinateChecks))));
            var category = code.FindIndex(i => i.Calls(room));
            var initial = code.FindIndex(i => i.Calls(spawn));
            // Match the pinned filter, including its two decon constants.
            if (gate < 0 || category <= gate || category - gate > 24 || initial <= category ||
                category + 18 >= code.Count || !code.GetRange(category, 18).Exists(i => i.LoadsConstant(26)) ||
                !code.GetRange(category, 18).Exists(i => i.LoadsConstant(47)) ||
                code.FindAll(i => i.Calls(spawn)).Count != 1) throw new MissingMethodException();
            code[category].opcode = code[initial].opcode = OpCodes.Call;
            code[category].operand = AccessTools.Method(typeof(SubmergedRace), nameof(RoomCategory));
            code[initial].operand = AccessTools.Method(typeof(SubmergedRace), nameof(StartRoom));
            return code;
        }
    }
}
