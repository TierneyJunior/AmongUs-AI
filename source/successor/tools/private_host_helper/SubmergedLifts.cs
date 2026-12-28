using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using BepInEx.Unity.IL2CPP;
using Il2CppInterop.Runtime.InteropTypes;
using UnityEngine;
using E = global::EHR;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private static partial class Submarine
    {
        private sealed record Panel(MonoBehaviour Button, int Code, Vector2 Point, float Reach,
            Vector2 Cabin, Vector2 Other, object Car, object State, MethodInfo Inside, MethodInfo CanUse,
            FieldInfo Moving, FieldInfo Upper);

        private static readonly List<Panel> panels = new();
        internal static bool HasLifts => panels.Count != 0;
        private const float Split = -6.19f;
        private static object ReadField(object owner, string field) =>
            owner?.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public)?.GetValue(owner);
        private static object ReadReference(object owner, string name)
        {
            var box = ReadField(owner, name);
            return box?.GetType().GetProperty("Value")?.GetValue(box);
        }

        // Index the map's public controls and cabin footprints once per ship.
        // Reflection keeps the optional map assembly out of the install.
        internal static void IndexLifts(ShipStatus vessel, bool enabled, Action<PlainDoor> link)
        {
            panels.Clear();
            if (!enabled || !E.SubmergedCompatibility.IsSubmerged()) return;
            try
            {
                if (!IL2CPPChainloader.Instance.Plugins.TryGetValue(E.SubmergedCompatibility.SubmergedGuid, out var plug))
                    return;
                var type = plug.Instance.GetType().Assembly.GetType("Submerged.Systems.Elevator.ElevatorConsole");
                if (type == null || !typeof(MonoBehaviour).IsAssignableFrom(type)) return;
                var lookup = typeof(Component).GetMethods(BindingFlags.Instance | BindingFlags.Public)
                    .Single(m => m.Name == "GetComponentsInChildren" && m.IsGenericMethodDefinition &&
                        m.GetParameters() is [{ ParameterType: var t }] && t == typeof(bool));
                var canUse = type.GetMethod("CanUse", new[] { typeof(NetworkedPlayerInfo),
                    typeof(bool).MakeByRefType(), typeof(bool).MakeByRefType() });
                var reach = type.GetProperty("UsableDistance");
                if (canUse == null || reach == null || lookup.MakeGenericMethod(type)
                    .Invoke(vessel, new object[] { true }) is not IEnumerable buttons) return;
                int count = 0;
                foreach (var item in buttons)
                {
                    if (++count > 64) { panels.Clear(); return; }
                    if (item is not MonoBehaviour button || !button || reach.GetValue(item) is not float range ||
                        range is not (>= .15f and <= 3)) continue;
                    var car = ReadReference(item, "elevator");
                    var system = ReadField(car, "system");
                    if (system is not Il2CppObjectBase state ||
                        ReadField(system, "systemTypes") is not SystemTypes code ||
                        (int)code is < 136 or > 140 || !vessel.Systems.TryGetValue(code, out var registered) ||
                        registered == null || state.Pointer != registered.Pointer ||
                        ReadReference(car, "upperElevatorCollider") is not BoxCollider2D upper || !upper ||
                        ReadReference(car, "lowerElevatorCollider") is not BoxCollider2D lower || !lower) continue;
                    var inside = car.GetType().GetMethod("GetInElevator", new[] { typeof(PlayerControl) });
                    var moving = system.GetType().GetField("moving");
                    var target = system.GetType().GetField("upperDeckIsTargetFloor");
                    if (inside == null || moving == null || target == null) continue;
                    Vector2 a = upper.transform.TransformPoint(upper.offset);
                    Vector2 b = lower.transform.TransformPoint(lower.offset);
                    Vector2 point = button.transform.position;
                    if (a.y <= Split || b.y >= Split || Math.Abs(a.x - b.x) > 2 ||
                        Math.Abs(a.y - b.y - 48.119f) > 2) continue;
                    bool top = point.y > Split;
                    panels.Add(new(button, (int)code, point, range, top ? a : b, top ? b : a,
                        car, system, inside, canUse, moving, target));
                }
                var doors = new HashSet<IntPtr>();
                foreach (var panel in panels)
                {
                    foreach (var name in new[] { "upperInnerDoor", "upperOuterDoor", "lowerInnerDoor", "lowerOuterDoor" })
                        if (ReadReference(panel.Car, name) is PlainDoor door && door && door.myCollider &&
                            doors.Add(door.Pointer)) link(door);
                }
                events?.LogInfo($"Submerged elevator controls={panels.Count} doors={doors.Count}");
            }
            catch (Exception)
            {
                panels.Clear();
                events?.LogWarning("Submerged elevator controls unavailable");
            }
        }

        // A compact map diagnostic. Only the installed ship's button and
        // cabin geometry is included, never guest positions or assignments.
        internal static void CheckLandings(DeckGrid grid, int[] regions, Vector2 offset)
        {
            if (panels.Count == 0) return;
            foreach (var deck in panels.GroupBy(p => (p.Code, Top: p.Point.y > Split)))
            {
                var car = deck.First().Cabin;
                var labels = deck.Select(p =>
                {
                    var b = p.Point - offset;
                    return FormattableString.Invariant($"{b.x:F2},{b.y:F2} r{p.Reach:F2} n{regions[grid.Cell(b.x, b.y)]}");
                });
                events?.LogInfo(FormattableString.Invariant(
                    $"Lift {deck.Key.Code} car {car.x:F2},{car.y:F2} n{regions[grid.Cell(car.x, car.y)]} panels {string.Join(" / ", labels)}"));
            }
        }

        internal static void LiftOptions(List<TransferStop> result, PlayerControl p, Vector2 pos, Vector2 shift)
        {
            if (panels.Count == 0) return;
            try
            {
                Vector2 feet = pos - shift;
                bool top = pos.y > Split;
                for (int code = 136; code <= 140; ++code)
                {
                    Panel best = null;
                    bool call = false, moving = false, ready = false;
                    float least = float.PositiveInfinity;
                    foreach (var panel in panels)
                    {
                        if (panel.Code != code || (panel.Point.y > Split) != top || !panel.Button ||
                            !panel.Button.isActiveAndEnabled) continue;
                        float distance = Vector2.Distance(feet, panel.Point);
                        float depth = Vector2.Distance(panel.Point, panel.Cabin);
                        // At a distance, route toward the public outer panel.
                        // Only check the lift lights and button at the car.
                        bool near = Vector2.Distance(feet, panel.Cabin) < 5;
                        bool busy = near && panel.Moving.GetValue(panel.State) is true;
                        bool away = !near || (panel.Upper.GetValue(panel.State) is true) != top;
                        bool can = false;
                        if (near && !busy && distance <= panel.Reach + .05f &&
                            panel.Inside.Invoke(panel.Car, new object[] { p }) is bool riding && riding != away)
                        {
                            object[] args = { p.Data, false, false };
                            panel.CanUse.Invoke(panel.Button, args);
                            can = args[1] is true && args[2] is true;
                        }
                        float cost = (can ? -100 : 0) + (away ? -depth : depth) + distance * .05f;
                        if (cost >= least) continue;
                        best = panel;
                        call = away;
                        moving = busy;
                        ready = can;
                        least = cost;
                    }
                    if (best == null) continue;
                    Vector2 here = best.Point + shift;
                    var stop = new TransferStop(TransferKind.Lift, code, here.x, here.y, best.Other.x,
                        best.Other.y, best.Reach, ready, Call: call, Moving: moving);
                    if (stop.Valid) result.Add(stop);
                }
            }
            catch (Exception)
            {
                panels.Clear();
                events?.LogWarning("Submerged lift stopped reporting its public controls");
            }
        }
    }
}
