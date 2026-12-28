using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using HarmonyLib;
using UnityEngine;
using E = global::EHR;
using GM = global::EHR.Gamemodes;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    // EHR 8.1.2 exposes The Mind Game on LevelImposter but throws
    // for map 7 in its spawn lookup. These hooks are for the local
    // game rules. No group identity or other player data enters a view.
    private sealed partial class Slot
    {
        private static Type boardType;
        private static FieldInfo coordinates, allowedRooms, groupCount, mingleCounts, mingleRooms, roomCap;
        private static readonly Dictionary<SystemTypes, Vector2> temporarySites = new();
        private static object customBoard;
        private static bool boardReady;

        internal static void InstallStages(Harmony harmony)
        {
            if (!E.Main.Version.Equals(TargetVersion)) return;
            InstallFloorGames(harmony);
            try
            {
                var ctf = typeof(GM.CaptureTheFlag);
                var team = AccessTools.Inner(ctf, "CTFTeam");
                var lookup = AccessTools.DeclaredMethod(ctf, "GetFlagBase", new[] { team });
                flagTable = AccessTools.DeclaredField(ctf, "FlagBases");
                if (team?.IsEnum != true || !lookup.IsStatic || lookup.ReturnType != typeof((Vector2, SystemTypes)) ||
                    flagTable?.IsStatic != true ||
                    !typeof(System.Collections.IDictionary).IsAssignableFrom(flagTable.FieldType) ||
                    !Enum.GetNames(team).SequenceEqual(new[] { "Blue", "Yellow" }))
                    throw new MissingMemberException();
                var prefix = AccessTools.Method(typeof(Slot), nameof(MirroredFlag)).MakeGenericMethod(team);
                harmony.Patch(lookup, prefix: new HarmonyMethod(prefix));
            }
            catch (Exception ex) { events?.LogWarning("Local Dleks flags unavailable: " + ex.GetType().Name); }
            try
            {
                var checker = typeof(E.Main).Assembly.GetType("EHR.GameEndChecker", true);
                var predicate = AccessTools.Inner(checker, "RoomRushGameEndPredicate");
                var test = AccessTools.DeclaredMethod(predicate, "CheckForGameEnd",
                    new[] { typeof(GameOverReason).MakeByRefType() });
                var tick = AccessTools.Method(typeof(GM.RoomRush.FixedUpdatePatch), "Postfix", Type.EmptyTypes);
                if (test?.ReturnType != typeof(bool) || tick?.ReturnType != typeof(void))
                    throw new MissingMethodException();
                rushCheck = AccessTools.Method(checker, "ForceCheckEnd", Type.EmptyTypes).CreateDelegate<Action>();
                harmony.Patch(test, prefix: new HarmonyMethod(typeof(Slot), nameof(WaitForRushEliminations)));
                harmony.Patch(tick, prefix: new HarmonyMethod(typeof(Slot), nameof(BeginRushTick)),
                    finalizer: new HarmonyMethod(typeof(Slot), nameof(FinishRushTick)));
            }
            catch (Exception ex) { events?.LogWarning("Local Room Rush timing unavailable: " + ex.GetType().Name); }
            try
            {
                var game = typeof(GM.TheMindGame);
                finalistLimit = AccessTools.Field(game, "MaxPlayersForRound4");
                scoreTable = AccessTools.Field(game, "Points");
                var machine = AccessTools.Method(game, "OnGameStart", Type.EmptyTypes)?
                    .GetCustomAttribute<IteratorStateMachineAttribute>()?.StateMachineType;
                if (machine == null || scoreTable?.FieldType != typeof(Dictionary<byte, int>) ||
                    finalistLimit?.FieldType != typeof(int)) throw new MissingMemberException();
                harmony.Patch(AccessTools.Method(machine, "MoveNext", Type.EmptyTypes),
                    transpiler: new HarmonyMethod(typeof(Slot), nameof(ThirdRoundCut)));
            }
            catch (Exception ex) { events?.LogWarning("Local finalist check unavailable: " + ex.GetType().Name); }
            try
            {
                var assembly = typeof(E.Main).Assembly;
                var revive = assembly.GetType("EHR.PlayerControlRevivePatch", true);
                // The original role transition still runs. Bound the
                // exception strictly to its synchronous temporary setup.
                harmony.Patch(AccessTools.Method(typeof(E.AntiBlackout), "SetOptimalRoleTypes", Type.EmptyTypes),
                    prefix: new HarmonyMethod(typeof(Slot), nameof(BeginEjection)),
                    finalizer: new HarmonyMethod(typeof(Slot), nameof(FinishEjection)));
                harmony.Patch(AccessTools.Method(revive, "Postfix", new[] { typeof(PlayerControl) }),
                    prefix: new HarmonyMethod(typeof(Slot), nameof(CommitRevival)));
            }
            catch (Exception ex)
            {
                events?.LogWarning("Custom ejection handling unavailable: " + ex.GetType().Name);
            }
            try
            {
                var assembly = typeof(E.Main).Assembly;
                var type = assembly.GetType("EHR.RandomSpawn+SpawnMap", true);
                boardType = assembly.GetType("EHR.RandomSpawn+SkeldSpawnMap", true);
                coordinates = AccessTools.Field(boardType, "positions");
                allowedRooms = AccessTools.Field(typeof(GM.TheMindGame), "AllRooms");
                groupCount = AccessTools.Field(typeof(GM.TheMindGame), "NumGroupsForRound1");
                var lookup = AccessTools.Method(type, "GetSpawnMap", Type.EmptyTypes);
                if (lookup?.ReturnType != type || !type.IsAssignableFrom(boardType) ||
                    coordinates?.FieldType != typeof(Dictionary<SystemTypes, Vector2>) || coordinates.IsStatic ||
                    allowedRooms?.FieldType != typeof(List<SystemTypes>) || groupCount?.FieldType != typeof(int))
                    throw new MissingMemberException();
                var control = assembly.GetType("EHR.ExtendedPlayerControl", true);
                harmony.Patch(AccessTools.Method(control, "IsInRoom", new[] { typeof(PlayerControl), typeof(SystemTypes) }),
                    postfix: new HarmonyMethod(typeof(Slot), nameof(AtGroupSite)));
                var offer = AccessTools.Method(typeof(Slot), nameof(OfferBoard)).MakeGenericMethod(type);
                harmony.Patch(lookup, prefix: new HarmonyMethod(offer));
                boardReady = true;
            }
            catch (Exception ex)
            {
                events?.LogWarning("Custom group locations unavailable: " + ex.GetType().Name);
            }
            try
            {
                mingleCounts = AccessTools.Field(typeof(GM.Mingle), "RequiredPlayerCount");
                mingleRooms = AccessTools.Field(typeof(GM.Mingle), "AllRooms");
                roomCap = AccessTools.Field(typeof(GM.Mingle), "MaxRequiredPlayersPerRoom");
                if (mingleCounts?.FieldType != typeof(Dictionary<SystemTypes, int>) ||
                    mingleRooms?.FieldType != typeof(HashSet<SystemTypes>) || roomCap?.FieldType != typeof(int))
                    throw new MissingFieldException();
                harmony.Patch(AccessTools.Method(typeof(GM.Mingle), "StartNewRound", Type.EmptyTypes),
                    postfix: new HarmonyMethod(typeof(Slot), nameof(CheckMingleRooms)));
            }
            catch (Exception ex)
            {
                events?.LogWarning("Small custom Mingle rooms unavailable: " + ex.GetType().Name);
            }
        }

        // In 8.1.2 SetDead runs the end check inside the loop of players
        // who missed the same deadline. Wait for the enclosing tick so EHR
        // can resolve the last two eliminations together, including a draw.
        // Never write the winner, player data or the global end-check flag.
        [ThreadStatic] private static int rushDepth, rushChecks;
        private static Action rushCheck;

        private static void BeginRushTick() => rushDepth++;

        private static bool WaitForRushEliminations(ref GameOverReason __0, ref bool __result)
        {
            if (rushDepth == 0 || rushCheck == null) return true;
            try
            {
                if (CurrentCrewField()?.Mode != "RoomRush" || !CurrentStructure()) return true;
            }
            catch (Exception) { return true; }
            rushChecks++;
            __0 = GameOverReason.ImpostorsByKill;
            __result = false;
            return false;
        }

        private static void FinishRushTick()
        {
            if (rushDepth <= 0 || --rushDepth != 0 || rushChecks == 0) return;
            int count = rushChecks;
            rushChecks = 0;
            try
            {
                rushCheck();
                if (count > 1) events?.LogInfo($"Local Room Rush settled {count} end checks together");
            }
            catch (Exception ex) { events?.LogWarning("Local Room Rush end check failed: " + ex.GetType().Name); }
        }

        [ThreadStatic] private static bool preparingEjection;
        private static void BeginEjection(out bool __state)
        {
            __state = preparingEjection;
            preparingEjection = true;
        }

        private static void FinishEjection(bool __state) => preparingEjection = __state;

        // When only two remain EHR briefly presents a third living
        // character to keep the exile screen working. Its LI integration
        // treats PlayerControl.Revive as a permanent change 200 ms later.
        // Skip only that extra callback during this temporary transition.
        // Real revives and the actual game and exile code are untouched.
        private static bool CommitRevival()
        {
            if (!preparingEjection || !E.AntiBlackout.SkipTasks) return true;
            try
            {
                var s = ShipStatus.Instance;
                if (s && s.Pointer == layoutObject && s.NetId == layoutShip &&
                    CurrentCrewField() is { Provider: "LevelImposter", Map: 7 } && E.Main.LIMap)
                {
                    events?.LogInfo("Local temporary exile role kept out of map revival sync");
                    return false;
                }
            }
            catch (Exception) { /* Let EHR handle an unrecognized situation. */ }
            return true;
        }

        private static FieldInfo scoreTable, finalistLimit;

        // Match only the normal-score comparison in round three. Don't
        // touch the auction, displayed scores, tiebreaks or final ranking.
        private static IEnumerable<CodeInstruction> ThirdRoundCut(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var values = AccessTools.PropertyGetter(typeof(Dictionary<byte, int>), "Values");
            var minimum = ((Func<IEnumerable<int>, int>)Enumerable.Min).Method;
            var alive = AccessTools.Method(typeof(E.Main), nameof(E.Main.EnumerateAlivePlayerControls), Type.EmptyTypes);
            var matches = Enumerable.Range(2, code.Count - 4).Where(i =>
                code[i-2].LoadsField(scoreTable) && code[i-1].Calls(values) && code[i].Calls(minimum) &&
                code[i+1].opcode == OpCodes.Stfld && code[i+1].operand is FieldInfo { Name: "lowestScore" } &&
                code[i+2].Calls(alive)).ToArray();
            if (matches.Length != 1) throw new MissingMethodException();
            code[matches[0]].operand = AccessTools.Method(typeof(Slot), nameof(FinalistScore));
            return code;
        }

        private static int FinalistScore(IEnumerable<int> values)
        {
            int initial = values.Min();
            try
            {
                if (CurrentCrewField()?.Mode != "TheMindGame" || !CurrentStructure() ||
                    E.Options.CurrentGameMode != E.CustomGameMode.TheMindGame ||
                    finalistLimit.GetValue(null) is not int limit ||
                    scoreTable.GetValue(null) is not Dictionary<byte, int> table ||
                    !ReferenceEquals(values, table.Values)) return initial;
                var survivors = E.Main.EnumerateAlivePlayerControls().Select(p => p.PlayerId).ToArray();
                int next = MindTurn.EliminationScore(table, survivors, limit);
                if (next > initial)
                    events?.LogInfo("Local round three ignored eliminated scores above the finalist limit");
                return next;
            }
            catch (Exception) { return initial; }
        }

        // EHR 8.1.2 offers CTF on Dleks but omits it from FlagBases. Leave
        // EHR's dictionary intact and defer to any existing map definition.
        // Once flags spawn they belong to this ship until the match ends,
        // even if the host dismisses the AI while humans keep playing.
        private static FieldInfo flagTable;
        private static ShipStatus flagShip;
        private static (Landmark Blue, Landmark Yellow) flagSites;

        private static bool MirroredFlag<T>(T __0, ref (Vector2, SystemTypes) __result) where T : struct, Enum
        {
            try
            {
                var client = AmongUsClient.Instance;
                var ship = ShipStatus.Instance;
                if (!client || !client.AmHost || client.NetworkMode != NetworkModes.LocalGame ||
                    !ship || (int)E.Main.CurrentMap != 3 || E.Options.CurrentGameMode != E.CustomGameMode.CaptureTheFlag ||
                    flagTable.GetValue(null) is not System.Collections.IDictionary originals ||
                    originals.Contains(E.Main.CurrentMap)) return true;

                if (!flagShip || flagShip.Pointer != ship.Pointer)
                {
                    if (ship.Pointer != layoutObject || ship.NetId != layoutShip ||
                        lastLocal.Phase is not (RoomPhase.Intro or RoomPhase.Playing) ||
                        CurrentCrewField()?.MirroredFlags() is not { } sites) return true;
                    flagSites = sites;
                    flagShip = ship;
                    events?.LogInfo("Local Dleks flag bases ready at Navigation and Reactor");
                }
                var site = __0.ToString() switch { "Blue" => flagSites.Blue, "Yellow" => flagSites.Yellow, _ => null };
                if (site == null) return true;
                __result = (new Vector2(site.X, site.Y), (SystemTypes)site.Room);
                return false;
            }
            catch (Exception) { return true; }
        }

        private static bool CustomStage(string mode)
        {
            var s = ShipStatus.Instance;
            return s && s.Pointer == layoutObject && s.NetId == layoutShip &&
                lastLocal.Phase is RoomPhase.Intro or RoomPhase.Playing &&
                CurrentCrewField() is { Provider: "LevelImposter" or "Custom" } f &&
                f.Map == (int)E.Main.CurrentMap && f.Mode == mode && E.Options.CurrentGameMode.ToString() == mode;
        }

        private static void CheckMingleRooms()
        {
            try
            {
                if (!CustomStage("Mingle") || E.GameStates.IsEnded ||
                    mingleCounts.GetValue(null) is not Dictionary<SystemTypes, int> counts ||
                    mingleRooms.GetValue(null) is not HashSet<SystemTypes> options ||
                    roomCap.GetValue(null) is not int cap || counts.Count == 0 ||
                    counts.Keys.All(options.Contains)) return;
                // With too few rooms EHR's empty random selection returns
                // zero, then overwrites that entry for each further group.
                var rooms = options.Where(k => roomOutlines.Any(p => p.Origin.Room == (int)k)).ToArray();
                if (rooms.Length == 0) return;
                int[] seats = Playfield.MingleSeats(rooms.Select(k => counts.GetValueOrDefault(k)).ToArray(),
                    E.Main.AllAlivePlayerControlsCount, Math.Min(15, cap));
                if (seats.Length != rooms.Length) return;
                counts.Clear();
                for (int i = 0; i < rooms.Length; ++i)
                    if (seats[i] > 0) counts[rooms[i]] = seats[i];
                events?.LogInfo($"Local Mingle slots fitted to {counts.Count} physical rooms");
            }
            catch (Exception ex) { events?.LogWarning("Mingle layout unavailable: " + ex.GetType().Name); }
        }

        private static bool OfferBoard<T>(ref T __result)
        {
            try
            {
                if (!boardReady || !CustomStage("TheMindGame")) return true;
                if (customBoard is T known) { __result = known; return false; }
                if (allowedRooms.GetValue(null) is not List<SystemTypes> allowed ||
                    groupCount.GetValue(null) is not int requested || requested is < 1 or > 7) return true;
                // Reuse only the shape of EHR's concrete container, never
                // stock coordinates, and never change a shared spawn map.
                object instance = Activator.CreateInstance(boardType);
                var sites = (Dictionary<SystemTypes, Vector2>)coordinates.GetValue(instance);
                sites.Clear();
                foreach (var (room, area) in roomOutlines)
                {
                    var key = (SystemTypes)room.Room;
                    if (!area || !allowed.Contains(key)) continue;
                    var spot = field.Places[room.Id - 64];
                    if (chart.Length > 0 && !grid.Open(floor, grid.Cell(spot.X, spot.Y))) continue;
                    sites.TryAdd(key, new Vector2(spot.X, spot.Y));
                }
                int physical = sites.Count;
                if (physical < requested)
                {
                    var anchor = physical > 0 ? sites.First().Value : (Vector2)ShipStatus.Instance.InitialSpawnCenter;
                    if (!DeckGrid.InWorld(anchor.x, anchor.y)) return true;
                    var cells = grid.GroupSites(floor, anchor.x, anchor.y, requested);
                    var used = ShipStatus.Instance.AllRooms.Select(p => p.RoomId).ToHashSet();
                    // Only the round-one group table sees these local IDs.
                    // They never become ship systems, player tags or rooms
                    // in chat. Preserve group count even on a tiny floor.
                    for (int k = 254; sites.Count < requested && k >= 1; --k)
                    {
                        var key = (SystemTypes)k;
                        if (used.Contains(key) || allowed.Contains(key)) continue;
                        Vector2 location = anchor;
                        for (int i = cells.Length - 1; i >= 0; --i)
                        {
                            var point = new Vector2(grid.X(cells[i]), grid.Y(cells[i]));
                            if (sites.Values.Any(p => (point - p).sqrMagnitude < 1)) continue;
                            location = point;
                            break;
                        }
                        sites.Add(key, location);
                        temporarySites.Add(key, location);
                    }
                    allowed.AddRange(temporarySites.Keys);
                }
                customBoard = instance;
                __result = (T)instance;
                events?.LogInfo($"Local group locations rooms={physical} additional={temporarySites.Count}");
                return false;
            }
            catch (Exception ex)
            {
                events?.LogWarning("Custom group board unavailable: " + ex.GetType().Name);
                return true;
            }
        }

        private static void AtGroupSite(PlayerControl __0, SystemTypes __1, ref bool __result)
        {
            // The ordinary room check has already run. For an extra site
            // allow the same small amount of walking for humans and bots.
            if (__result || temporarySites.Count == 0 || !temporarySites.TryGetValue(__1, out var point)) return;
            try
            {
                if (customBoard != null && __0 && CustomStage("TheMindGame") &&
                    ((Vector2)__0.transform.position - point).sqrMagnitude <= 2.25f) __result = true;
            }
            catch (Exception) { /* EHR retains the original result. */ }
        }
    }
}
