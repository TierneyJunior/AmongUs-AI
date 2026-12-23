using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using UnityEngine;
using E = global::EHR;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class Slot
    {
        // A console's geometry is public. Its task association comes only from
        // this guest's assignment, never from the host's highlighted console.
        private sealed record Fixture(global::Console Device, int First, int Last);
        private static readonly Dictionary<TaskTypes, List<Fixture>> fixtures = new();
        private static IntPtr fixtureShip;
        private static long fixtureRound;

        private static void IndexConsoles()
        {
            var s = ShipStatus.Instance;
            if (fixtureShip == s.Pointer && fixtureRound == round && fixtures.Count != 0) return;
            fixtures.Clear();
            if (s.AllConsoles == null || s.AllConsoles.Length > 160) return;
            foreach (var c in s.AllConsoles)
            {
                if (!c) continue;
                var seen = new HashSet<TaskTypes>();
                void Add(TaskTypes type, int lo, int hi)
                {
                    if (!seen.Add(type)) return;
                    if (!fixtures.TryGetValue(type, out var set)) fixtures[type] = set = new List<Fixture>();
                    set.Add(new Fixture(c, lo, hi));
                }
                if (c.ValidTasks != null)
                    foreach (var grant in c.ValidTasks)
                        if (grant != null) Add(grant.taskType, grant.taskStep.min, grant.taskStep.max);
                if (c.TaskTypes != null)
                    foreach (var type in c.TaskTypes) Add(type, 0, 255);
            }
            fixtureShip = s.Pointer;
            fixtureRound = round;
        }

        private Station Describe(Fixture f, Vector2 from, Vector2 shift)
        {
            var c = f.Device;
            if (!c || !c.isActiveAndEnabled || !c.gameObject.activeInHierarchy ||
                c.UsableDistance is < 0.1f or > 5f) return null;
            Vector2 there = c.transform.position;
            bool close = Vector2.Distance(from, there) <= c.UsableDistance &&
                (!c.onlyFromBelow || from.y <= there.y) && (!c.onlySameRoom || c.InRoom(from)) &&
                (!c.checkWalls || Line(from, there, Constants.ShipAndObjectsMask));
            return new Station(c.ConsoleId, (int)c.Room, there.x + shift.x, there.y + shift.y, c.UsableDistance,
                c.onlyFromBelow, close, f.First, f.Last);
        }

        private Duty[] Duties(PlayerControl p, Vector2 feet, Vector2 shift)
        {
            IndexConsoles();
            var assigned = p.Data.Tasks;
            var tasks = p.myTasks;
            if (assigned == null || assigned.Count is < 1 or > 30 || tasks == null ||
                tasks.Count > 48) return Array.Empty<Duty>();
            var result = new List<Duty>();
            var seen = new HashSet<int>();
            foreach (var raw in tasks)
            {
                var item = raw ? raw.TryCast<NormalPlayerTask>() : null;
                if (!item || !item.Owner || item.Owner.Pointer != p.Pointer ||
                    item.Id >= (uint)assigned.Count || item.Index is < 0 or >= 30 ||
                    Types[item.Index] != (byte)item.TaskType) continue;
                int id = (int)item.Id;
                var info = assigned[id];
                if (info == null || info.Id != item.Id || !seen.Add(id)) return Array.Empty<Duty>();
                int steps = item.MaxStep;
                var seq = new List<int>();
                var stops = new List<Station>();
                var type = item.TaskType;
                if (type == TaskTypes.DivertPower && item.TryCast<DivertPowerTask>() is { } divert)
                    seq.Add((int)divert.TargetSystem);
                if (type == TaskTypes.UploadData && item.TryCast<UploadDataTask>() is { } upload)
                    seq.Add((int)upload.EndAt);
                if (type is TaskTypes.FixWiring or TaskTypes.VentCleaning && item.Data != null &&
                    item.Data.Length <= 16)
                    foreach (byte number in item.Data) seq.Add(number);
                if (!info.Complete && fixtures.TryGetValue(type, out var options))
                    foreach (var f in options)
                    {
                        var c = f.Device;
                        if (!c) continue;
                        // Vanilla only shares the completion bit. Later normal steps
                        // are advanced by the owning client. Include their fixtures.
                        bool later = type switch
                        {
                            TaskTypes.FixWiring => seq.Contains(c.ConsoleId),
                            TaskTypes.FuelEngines => c.Room is SystemTypes.Storage or SystemTypes.UpperEngine or SystemTypes.LowerEngine,
                            TaskTypes.EmptyChute or TaskTypes.EmptyGarbage => c.Room == SystemTypes.Storage,
                            TaskTypes.AlignEngineOutput => c.Room == SystemTypes.LowerEngine,
                            TaskTypes.DivertPower or TaskTypes.UploadData => seq.Contains((int)c.Room),
                            _ => false
                        };
                        if (!later && !item.ValidConsole(c)) continue;
                        var marker = Describe(f, feet, shift);
                        if (marker != null) stops.Add(marker);
                    }
                int use = 0;
                if (type == TaskTypes.SubmitScan && ShipStatus.Instance.Systems.TryGetValue(SystemTypes.MedBay, out var scanner)
                    && scanner.TryCast<MedScanSystem>() is { } med)
                    use = med.CurrentUser == p.PlayerId ? 1 : med.CurrentUser == byte.MaxValue ? 0 : 2;
                if (type == TaskTypes.VentCleaning && ShipStatus.Instance.Systems.TryGetValue(SystemTypes.Ventilation, out var system)
                    && system.TryCast<VentilationSystem>() is { } ventilation && ventilation.PlayersCleaningVents.ContainsKey(p.PlayerId))
                    use = 1;
                result.Add(new Duty(id, item.Index, (int)type, steps, (int)item.StartAt, info.Complete,
                    stops.ToArray(), seq.ToArray(), use));
            }
            return result.ToArray();
        }

        private Crisis[] ReadAlarms(PlayerControl p, Vector2 feet, Vector2 shift, out bool emergency)
        {
            IndexConsoles();
            var systems = ShipStatus.Instance.Systems;
            var alerts = new List<Crisis>();
            void Probe(SystemTypes system, TaskTypes type)
            {
                if (!systems.TryGetValue(system, out var raw) || !E.Utils.IsActive(system)) return;
                var places = new List<Station>();
                int state = -1;
                float left = 0;
                if (system == SystemTypes.Reactor && raw.TryCast<ReactorSystemType>() is { } reactor)
                {
                    left = Math.Max(0, reactor.Countdown);
                    // The alarm displays 0/2 or 1/2. Never supply the other
                    // user's name, position or choice of scanner.
                    if (reactor.UserConsolePairs != null)
                    {
                        state = 0;
                        foreach (var _ in reactor.UserConsolePairs) { state = 1; break; }
                    }
                }
                if (system == SystemTypes.LifeSupp && raw.TryCast<LifeSuppSystemType>() is { } oxygen)
                    left = Math.Max(0, oxygen.Countdown);
                if (fixtures.TryGetValue(type, out var consoles))
                    foreach (var f in consoles)
                    {
                        var stop = Describe(f, feet, shift);
                        if (stop == null) continue;
                        if (system == SystemTypes.LifeSupp && raw.TryCast<LifeSuppSystemType>() is { } life &&
                            life.GetConsoleComplete(stop.Id)) continue;
                        if (stop.Reachable && system == SystemTypes.Electrical && raw.TryCast<SwitchSystem>() is { } lights)
                            state = (lights.ExpectedSwitches ^ lights.ActualSwitches) & 31;
                        places.Add(stop);
                    }
                alerts.Add(new Crisis((int)system, places.ToArray(), state, left));
            }
            Probe(SystemTypes.Electrical, TaskTypes.FixLights);
            Probe(SystemTypes.Comms, TaskTypes.FixComms);
            Probe(SystemTypes.Reactor, TaskTypes.ResetReactor);
            Probe(SystemTypes.LifeSupp, TaskTypes.RestoreOxy);
            emergency = alerts.Count > 0;
            return alerts.ToArray();
        }
        private static bool SabotageReady() =>
            ShipStatus.Instance.Systems.TryGetValue(SystemTypes.Sabotage, out var sys) &&
            sys.TryCast<SabotageSystemType>() is { } sab && !sab.AnyActive && sab.Timer <= 0;

        private Station Button(PlayerControl p, Vector2 feet, Vector2 shift)
        {
            var s = ShipStatus.Instance;
            var b = s.EmergencyButton;
            if (!b || !b.isActiveAndEnabled || p.RemainingEmergencies <= 0 || s.EmergencyCooldown > 0) return null;
            Vector2 there = b.transform.position;
            bool close = Vector2.Distance(there, feet) <= b.UsableDistance &&
                (!b.onlyFromBelow || feet.y < there.y) && Line(feet, there, Constants.ShadowMask);
            return new Station(-1, (int)SystemTypes.Cafeteria, there.x + shift.x, there.y + shift.y,
                b.UsableDistance, b.onlyFromBelow, close);
        }

        private Passage[] Vents(PlayerControl p, Vector2 feet, Vector2 shift)
        {
            var choices = new List<Passage>();
            foreach (var vent in ShipStatus.Instance.AllVents)
            {
                if (!vent || !vent.isActiveAndEnabled || vent.Id is < 0 or > 254) continue;
                Vector2 there = vent.transform.position;
                bool close = Vector2.Distance(feet, there) <= vent.UsableDistance &&
                    Line(feet, there, Constants.ShipAndObjectsMask);
                var links = new List<int>();
                if (vent.Left) links.Add(vent.Left.Id);
                if (vent.Center) links.Add(vent.Center.Id);
                if (vent.Right) links.Add(vent.Right.Id);
                choices.Add(new Passage(vent.Id, there.x + shift.x, there.y + shift.y, vent.UsableDistance, close,
                    (close || p.inVent) && Access.CanEnter(p, vent.Id), links.ToArray()));
            }
            return choices.ToArray();
        }

        private static int Inside(byte id) =>
            ShipStatus.Instance.Systems.TryGetValue(SystemTypes.Ventilation, out var raw) &&
            raw.TryCast<VentilationSystem>() is { } vent && vent.PlayersInsideVents.TryGetValue(id, out byte place)
                ? place : -1;
    }
}
