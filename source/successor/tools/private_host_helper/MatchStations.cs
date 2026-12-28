using System;
using System.Collections.Generic;
using System.Linq;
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
        private sealed record Fixture(global::Console Device, int First, int Last)
        {
            internal string Chart;
            internal Vector2 Center, PreviousShift;
            internal ConsoleLanding Landing;
        }
        private static readonly Dictionary<TaskTypes, List<Fixture>> fixtures = new();
        private static IntPtr fixtureShip;
        private static long fixtureRound;

        private static void IndexConsoles()
        {
            var s = ShipStatus.Instance;
            if (fixtureShip == s.Pointer && fixtureRound == round && fixtures.Count != 0) return;
            fixtures.Clear();
            if (s.AllConsoles == null || s.AllConsoles.Length > 512) return;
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
            if (E.SubmergedCompatibility.IsSubmerged())
                events?.LogInfo("Submerged console groups " + string.Join(" ", fixtures
                    .Where(x => (int)x.Key is >= 128 and <= 152).OrderBy(x => (int)x.Key)
                    .Select(x => (int)x.Key + "=" + x.Value.Select(f => f.Device.ConsoleId).Distinct().Count())));
        }

        // Prefer an approach on the usable side of the console, including
        // panels mounted in a wall. Cache only static, public geometry.
        // The real use check below still runs at the guest's observed feet.
        private ConsoleLanding PanelLanding(Fixture f, Vector2 target, Vector2 shift)
        {
            var c = f.Device;
            bool deck = field is { Provider: "Stock", Map: 4 } && field.Mode != "Deathrace";
            if (field.Skeld || !chartChecked || chart.Length == 0 || chartRound != round ||
                !(deck || c.onlySameRoom || c.checkWalls || c.onlyFromBelow)) return null;
            if (ReferenceEquals(f.Chart, chart) && (f.Center - target).sqrMagnitude < .0025f &&
                (f.PreviousShift - shift).sqrMagnitude < .0025f) return f.Landing;
            f.Center = target;
            f.PreviousShift = shift;
            f.Chart = chart;
            f.Landing = null;
            var anchor = target - offset;
            float reach = c.UsableDistance;
            bool Inside(float x, float y)
            {
                var pt = new Vector2(x, y) + offset;
                return Vector2.Distance(pt, target) <= reach - .06f &&
                    (!c.onlyFromBelow || pt.y < target.y - .1f) &&
                    (!c.onlySameRoom || c.InRoom(pt)) &&
                    (!c.checkWalls || Line(pt, target, Constants.ShipAndObjectsMask));
            }
            int at = deck ? grid.PanelCell(floor, anchor.x, anchor.y, reach, c.onlyFromBelow) : -1;
            if (at >= 0)
            {
                // Several breaker levers are mounted over closed wall cavities.
                // The Cargo Bay download also falls between two grid rows.
                var origin = new Vector2(grid.X(at), grid.Y(at));
                var toward = (anchor - origin).normalized;
                var filter = new ContactFilter2D();
                filter.SetLayerMask(chartMask);
                filter.useTriggers = false;
                for (int i = 0; i <= 4; ++i)
                {
                    var candidate = origin + toward * (.05f * i);
                    if (i > 0 && !FloorClear(candidate + offset, filter, padding)) break;
                    if (!Inside(candidate.x, candidate.y)) continue;
                    var point = candidate + offset + shift;
                    return f.Landing = new(point.x, point.y);
                }
            }
            int cell = grid.Approach(floor, anchor.x, anchor.y, Inside, surveyRegions);
            if (cell >= 0)
            {
                var point = new Vector2(grid.X(cell), grid.Y(cell)) + offset + shift;
                f.Landing = new(point.x, point.y);
            }
            return f.Landing;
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
                c.onlyFromBelow, close, f.First, f.Last, PanelLanding(f, there, shift));
        }

        // The Brig console is just above a lip. This ephemeral correction
        // belongs to the assigned guest, never to the shared floor chart.
        private Station UploadEdge(Station stop, global::Console c, PlayerControl p, Vector2 feet, Vector2 shift)
        {
            if (stop.Reachable || stop.Landing != null || field.Mode != "Standard" ||
                ticks < 6 || p.Data.IsDead || !p.CanMove || p.inVent) return stop;
            Vector2 target = c.transform.position;
            var point = ConsoleLanding.LowerEdge(stop.X, stop.Y, stop.Range);
            if (point == null) return stop;
            var edge = new Vector2(point.X, point.Y) - shift;
            var delta = edge - feet;
            if (!(delta.y > 0 && delta.sqrMagnitude <= .04f) ||
                (c.onlySameRoom && !c.InRoom(edge)) ||
                (c.checkWalls && !Line(edge, target, Constants.ShipAndObjectsMask)) ||
                !PanelSweep(p, delta)) return stop;
            return stop with { Lip = point };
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
                    item.Id >= (uint)assigned.Count || (uint)item.Index > 254 ||
                    (field.Skeld && (item.Index >= Types.Length || Types[item.Index] != (byte)item.TaskType))) continue;
                int id = (int)item.Id;
                var info = assigned[id];
                if (info == null || info.Id != item.Id || !seen.Add(id)) return Array.Empty<Duty>();
                int steps = item.MaxStep;
                var seq = new List<int>();
                var stops = new List<Station>();
                var type = item.TaskType;
                bool submarine = field.Map == 6 && field.Provider == "Submerged" &&
                    (int)type is >= 128 and <= 137 or >= 139 and <= 151;
                if (type == TaskTypes.DivertPower && item.TryCast<DivertPowerTask>() is { } divert)
                    seq.Add((int)divert.TargetSystem);
                // AirshipUploadTask uses two outdoor signal panels instead
                // of the fixed EndAt field on an ordinary UploadDataTask.
                bool signal = type == TaskTypes.UploadData && field is { Provider: "Stock", Map: 4 } &&
                    item.TryCast<AirshipUploadTask>() != null;
                if (!signal && type == TaskTypes.UploadData && item.TryCast<UploadDataTask>() is { } upload)
                    seq.Add((int)upload.EndAt);
                if (type is TaskTypes.FixWiring or TaskTypes.VentCleaning && item.Data != null &&
                    item.Data.Length <= 16)
                    foreach (byte number in item.Data) seq.Add(number);
                if (!info.Complete && fixtures.TryGetValue(type, out var options))
                    foreach (var f in options)
                    {
                        var c = f.Device;
                        if (!c) continue;
                        if (signal)
                        {
                            // A start panel can itself be on the Viewing Deck.
                            // The outdoor panels have no step-zero restriction.
                            bool sender = f.First == 0 && f.Last == 255;
                            if (sender && seq.Count == 0) seq.Add((int)c.Room);
                            if (!sender && (f.First != 0 || f.Last != 0 || c.Room != item.StartAt)) continue;
                            var spot = Describe(f, feet, shift);
                            if (spot != null && stops.Count < 24)
                                stops.Add(sender ? spot with { FromStep = 1, ToStep = 1 } :
                                    UploadEdge(spot, c, p, feet, shift));
                            continue;
                        }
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
                        if (!field.Skeld)
                        {
                            // On other decks the room ID and number of consoles
                            // belong to this ship, not the Skeld task catalogue.
                            // Keep the first-step filter and explicit later stages.
                            later = type switch
                            {
                                TaskTypes.FixWiring => seq.Contains(c.ConsoleId),
                                TaskTypes.DivertPower or TaskTypes.UploadData => seq.Contains((int)c.Room),
                                TaskTypes.FuelEngines or TaskTypes.EmptyChute or TaskTypes.EmptyGarbage or
                                TaskTypes.WaterPlants or TaskTypes.FixWeatherNode or TaskTypes.OpenWaterways or
                                TaskTypes.ReplaceWaterJug or TaskTypes.ResetBreakers or TaskTypes.PickUpTowels or
                                TaskTypes.SortRecords or TaskTypes.StartFans or TaskTypes.CollectShells or
                                TaskTypes.CollectSamples or TaskTypes.CollectVegetables or TaskTypes.ReplaceParts => true,
                                _ when submarine && (int)type == 131 => c.ConsoleId == 2,
                                _ when submarine && (int)type == 132 => c.ConsoleId == 1,
                                _ when submarine && (int)type is 128 or 133 => false,
                                _ => f.First > 0
                            };
                        }
                        if (!later && !item.ValidConsole(c)) continue;
                        var marker = Describe(f, feet, shift);
                        if (marker != null && stops.Count < 24) stops.Add(marker);
                    }
                int use = 0;
                if (!info.Complete && submarine && (int)type == 129 && !Submarine.SharkInSight(item))
                    use = 2;
                if (type == TaskTypes.SubmitScan && ShipStatus.Instance.Systems.TryGetValue(SystemTypes.MedBay, out var scanner)
                    && scanner.TryCast<MedScanSystem>() is { } med)
                    use = med.CurrentUser == p.PlayerId ? 1 : med.CurrentUser == byte.MaxValue ? 0 : 2;
                if (type == TaskTypes.VentCleaning && ShipStatus.Instance.Systems.TryGetValue(SystemTypes.Ventilation, out var system)
                    && system.TryCast<VentilationSystem>() is { } ventilation && ventilation.PlayersCleaningVents.ContainsKey(p.PlayerId))
                    use = 1;
                result.Add(new Duty(id, item.Index, (int)type, steps, (int)item.StartAt, info.Complete,
                    stops.ToArray(), seq.ToArray(), use, field.Skeld ? -1 : field.Map, submarine));
            }
            return result.ToArray();
        }

        // LevelImposter can have Electrical in Systems with neither a
        // lights task nor any switches. Activating it makes AddSystemTask
        // throw every frame. Read public map fixtures once per ship.
        private static bool HasRepair(ShipStatus ship, SystemTypes system)
        {
            TaskTypes kind = system switch
            {
                SystemTypes.Reactor => TaskTypes.ResetReactor,
                SystemTypes.Laboratory => TaskTypes.ResetSeismic,
                SystemTypes.HeliSabotage => TaskTypes.StopCharles,
                SystemTypes.Comms => TaskTypes.FixComms,
                SystemTypes.Electrical => TaskTypes.FixLights,
                SystemTypes.LifeSupp => TaskTypes.RestoreOxy,
                SystemTypes.MushroomMixupSabotage => TaskTypes.MushroomMixupSabotage,
                _ => (TaskTypes)255
            };
            if (ship.SpecialTasks == null || ship.SpecialTasks.Length > 256) return false;
            bool present = false;
            foreach (var item in ship.SpecialTasks)
                if (item && item.TaskType == kind) { present = true; break; }
            if (!present) return false;
            var ids = new HashSet<int>();
            if (fixtures.TryGetValue(kind, out var panels))
                foreach (var f in panels)
                {
                    var c = f.Device;
                    if (c && c.isActiveAndEnabled && c.gameObject.activeInHierarchy &&
                        c.UsableDistance is >= .1f and <= 5f) ids.Add(c.ConsoleId);
                }
            bool paired = system == SystemTypes.Comms &&
                ship.Systems[system].TryCast<HqHudSystemType>() != null;
            return Playfield.RepairOffered((int)system, present, ids.Count, paired);
        }

        private SystemTypes CriticalSystem() =>
            (field.Systems & (1L << (int)SystemTypes.HeliSabotage)) != 0 ? SystemTypes.HeliSabotage :
            (field.Systems & (1L << (int)SystemTypes.Laboratory)) != 0 && (field.Map == 2 ||
                (field.Systems & (1L << (int)SystemTypes.Reactor)) == 0) ? SystemTypes.Laboratory : SystemTypes.Reactor;

        private static bool OutfitsMixed() =>
            ShipStatus.Instance.Systems.TryGetValue(SystemTypes.MushroomMixupSabotage, out var raw) &&
            raw.TryCast<MushroomMixupSabotageSystem>() is { IsActive: true };

        private Crisis[] ReadAlarms(PlayerControl p, Vector2 feet, Vector2 shift, out bool emergency)
        {
            IndexConsoles();
            var systems = ShipStatus.Instance.Systems;
            var alerts = new List<Crisis>();
            // Resolve the live ship's implementation. Map changes and custom
            // layouts can replace single dials with paired consoles.
            void Probe(SystemTypes system, TaskTypes type)
            {
                if (!systems.TryGetValue(system, out var raw)) return;
                var places = new List<Station>();
                int state = -1, owner = -1, display = -1, solved = -1;
                float left = 0;
                HqHudSystemType hq = null;
                HeliSabotageSystem heli = null;
                LifeSuppSystemType life = null;
                SwitchSystem lights = null;
                switch (system)
                {
                    case SystemTypes.Reactor:
                    case SystemTypes.Laboratory:
                        if (raw.TryCast<ReactorSystemType>() is not { IsActive: true } reactor) return;
                        left = Math.Max(0, reactor.Countdown);
                        // Only the public indicator, never another user's hand.
                        state = reactor.UserCount > 0 ? 1 : 0;
                        break;
                    case SystemTypes.LifeSupp:
                        life = raw.TryCast<LifeSuppSystemType>();
                        if (life is not { IsActive: true }) return;
                        left = Math.Max(0, life.Countdown);
                        break;
                    case SystemTypes.Electrical:
                        lights = raw.TryCast<SwitchSystem>();
                        if (lights is not { IsActive: true }) return;
                        break;
                    case SystemTypes.Comms:
                        hq = raw.TryCast<HqHudSystemType>();
                        if (hq == null)
                        {
                            if (raw.TryCast<HudOverrideSystemType>() is not { IsActive: true }) return;
                            break;
                        }
                        if (!hq.IsActive) return;
                        state = hq.CompletedConsoles?.Count > 0 ? 1 : 0;
                        if (hq.ActiveConsoles != null)
                            foreach (var entry in hq.ActiveConsoles)
                                if (entry.Item1 == p.PlayerId) owner = entry.Item2;
                        break;
                    case SystemTypes.HeliSabotage:
                        heli = raw.TryCast<HeliSabotageSystem>();
                        if (!heli || !heli.IsActive) return;
                        left = Math.Max(0, heli.Countdown);
                        state = heli.CompletedConsoles?.Count > 0 ? 1 : 0;
                        if (heli.ActiveConsoles != null)
                            foreach (var entry in heli.ActiveConsoles)
                                if (entry.PlayerId == p.PlayerId) owner = entry.ConsoleId;
                        break;
                    default: return;
                }
                if (fixtures.TryGetValue(type, out var consoles))
                    foreach (var f in consoles)
                    {
                        var stop = Describe(f, feet, shift);
                        if (stop == null || life != null && life.GetConsoleComplete(stop.Id)) continue;
                        if (stop.Reachable)
                        {
                            if (lights != null) state = (lights.ExpectedSwitches ^ lights.ActualSwitches) & 31;
                            // Only the local console shows success. Only a
                            // guest who opened it sees its changing digits.
                            if (stop.Id is 0 or 1 && (hq != null || heli))
                            {
                                if ((hq?.CompletedConsoles ?? heli?.CompletedConsoles)?.Contains((byte)stop.Id) == true)
                                    solved = stop.Id;
                                else if (owner == stop.Id)
                                    display = hq != null ? hq.TargetNumber : heli.TargetCode;
                            }
                        }
                        places.Add(stop);
                    }
                alerts.Add(new Crisis((int)system, places.ToArray(), state, left, hq != null || heli,
                    solved, owner, display));
            }
            Probe(SystemTypes.Electrical, TaskTypes.FixLights);
            Probe(SystemTypes.Comms, TaskTypes.FixComms);
            var critical = CriticalSystem();
            Probe(critical, critical switch
            {
                SystemTypes.Laboratory => TaskTypes.ResetSeismic,
                SystemTypes.HeliSabotage => TaskTypes.StopCharles,
                _ => TaskTypes.ResetReactor
            });
            if (field.Map == 6 && field.Provider == "Submerged")
            {
                int state = Submarine.Mask(p, out float remaining);
                if (state >= 0)
                {
                    var stations = new List<Station>();
                    if (state == Crisis.NeedsMask && fixtures.TryGetValue((TaskTypes)152, out var masks))
                        foreach (var f in masks)
                        {
                            var point = Describe(f, feet, shift);
                            if (point != null && (feet.y > -6.19f) == (point.Y - shift.y > -6.19f) &&
                                stations.Count < 8) stations.Add(point);
                        }
                    alerts.Add(new Crisis(Crisis.Oxygen, stations.ToArray(), state, remaining));
                }
            }
            else Probe(SystemTypes.LifeSupp, TaskTypes.RestoreOxy);
            if (OutfitsMixed()) alerts.Add(new Crisis((int)SystemTypes.MushroomMixupSabotage,
                Array.Empty<Station>(), -1, 0));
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
            int room = (int)SystemTypes.Cafeteria;
            if (!field.Skeld)
                foreach (var zone in s.AllRooms)
                    if (zone && zone.roomArea && zone.roomArea.OverlapPoint(there)) { room = (int)zone.RoomId; break; }
            return new Station(-1, room, there.x + shift.x, there.y + shift.y,
                b.UsableDistance, b.onlyFromBelow, close);
        }

        private Passage[] Vents(PlayerControl p, Vector2 feet, Vector2 shift)
        {
            var choices = new List<Passage>();
            var vents = ShipStatus.Instance.AllVents;
            if (vents == null) return Array.Empty<Passage>();
            foreach (var vent in vents)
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
            if (choices.Count > 32)
                choices = choices.OrderByDescending(q => q.Reachable).ThenBy(q => q.Id).Take(32).ToList();
            return choices.ToArray();
        }

        private static int Inside(byte id) =>
            ShipStatus.Instance.Systems.TryGetValue(SystemTypes.Ventilation, out var raw) &&
            raw.TryCast<VentilationSystem>() is { } vent && vent.PlayersInsideVents.TryGetValue(id, out byte place)
                ? place : -1;
    }
}
