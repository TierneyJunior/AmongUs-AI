using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using UnityEngine;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private sealed partial class Slot
    {
        // The public course and the runner's own next checkpoint determine
        // legal rooms. Never query Deathrace.Data or anyone else's progress.
        private sealed record RaceZone(int Room, RoomLimit Bounds, Collider2D Contact,
            RoomLimit Exclude, byte[] Cells, RoomLimit Exact, byte[] Core);
        private static int[] pathBuffer = Array.Empty<int>();

        private static readonly List<RaceZone> raceZones = new();
        private static readonly Dictionary<(int From, int To), string> raceCharts = new();
        private long runnerRound;
        private int priorCheckpoint, raceCheckpoint;

        private static void IndexRace()
        {
            raceZones.Clear();
            raceCharts.Clear();
            if (field.Mode != "Deathrace") return;
            if (pathBuffer.Length < grid.Cells) pathBuffer = new int[grid.Cells];
            int map = field.Map;
            var spawn = map switch
            {
                0 or 3 => SystemTypes.Cafeteria, 1 => SystemTypes.Launchpad,
                2 => SystemTypes.Dropship, 4 => SystemTypes.MainHall, _ => SystemTypes.Outside
            };
            foreach (var (point, area) in roomOutlines)
            {
                var room = (SystemTypes)point.Room;
                if (!area || room == spawn || room is SystemTypes.Outside or SystemTypes.Hallway) continue;
                if (field.Provider == "Submerged" ? (int)room is >= 136 and <= 140 :
                    room is SystemTypes.Decontamination2 or SystemTypes.Decontamination3) continue;
                bool touch = map switch
                {
                    0 or 3 => room is SystemTypes.MedBay or SystemTypes.Cafeteria or SystemTypes.LifeSupp
                        or SystemTypes.Electrical,
                    2 => room is SystemTypes.LifeSupp or SystemTypes.Storage or SystemTypes.Laboratory
                        or SystemTypes.Comms or SystemTypes.Weapons or SystemTypes.Admin,
                    4 => room is SystemTypes.Electrical or SystemTypes.Security or SystemTypes.Engine
                        or SystemTypes.Showers or SystemTypes.MainHall,
                    5 => room == SystemTypes.Dropship,
                    _ => field.Provider is "Submerged" or "LevelImposter"
                };
                // These rectangles overlap. EHR gives the smaller room priority.
                var smaller = (map, room) switch
                {
                    (1, SystemTypes.LockerRoom) => SystemTypes.Decontamination,
                    (1, SystemTypes.Cafeteria) => SystemTypes.Storage,
                    (2, SystemTypes.Electrical) => SystemTypes.Security,
                    _ => SystemTypes.Hallway
                };
                RoomLimit exclude = null;
                if (smaller != SystemTypes.Hallway)
                {
                    var inside = roomOutlines.Find(p => p.Origin.Room == (int)smaller).Area;
                    if (inside) exclude = Box(inside.bounds, 0);
                }
                raceZones.Add(new(point.Room, Box(area.bounds, .14f), touch ? area : null,
                    exclude, new byte[floor.Length], Box(area.bounds, 0), new byte[floor.Length]));
            }

            static RoomLimit Box(Bounds b, float gap) =>
                new(b.min.x - gap, b.max.x + gap, b.min.y - gap, b.max.y + gap);
        }

        // Runs in the time-sliced geometry survey. On irregular rooms EHR
        // checks contact with the feet as well as the enclosing rectangle.
        private static void IndexRaceCell(int cell, Vector2 feet)
        {
            float x = grid.X(cell), y = grid.Y(cell);
            foreach (var zone in raceZones)
            {
                if (!zone.Bounds.Within(x, y) || zone.Exclude?.Within(x, y) == true) continue;
                float distance = zone.Contact ? Vector2.Distance(zone.Contact.ClosestPoint(feet), feet) : 0;
                if (distance > padding + .06f) continue;
                zone.Cells[cell / 8] |= (byte)(1 << (cell % 8));
                // Leave a margin around the actual feet on a tight passage.
                if (zone.Exact.Within(x, y) && distance <= feetRadius + .03f)
                    zone.Core[cell / 8] |= (byte)(1 << (cell % 8));
            }
        }

        private string PassageChart(Playfield own, string area)
        {
            if (own.Mode != "Deathrace") return Floor(lastRound);
            if (own.Cue?.Goals is not { Length: 1 } goals) return "";
            var gate = Array.Find(own.Places, x => x.Id == goals[0].Place);
            if (gate == null) return "";
            if (runnerRound != layoutRound)
            {
                runnerRound = layoutRound;
                priorCheckpoint = Array.Find(own.Places, x => x.Name == area)?.Room ?? -1;
                // There can be a frame of latency between the public start
                // teleport and our own position. The tutorial shows both ends.
                if ((own.Provider is "Stock" or "Submerged") &&
                    global::EHR.Gamemodes.Deathrace.Tracks.TryGetValue((MapNames)own.Map, out var course) &&
                    course.Count > 1)
                {
                    if (gate.Room == (int)course[0]) priorCheckpoint = (int)course[^1];
                    if (gate.Room == (int)course[^1]) priorCheckpoint = (int)course[0];
                }
                raceCheckpoint = gate.Room;
            }
            if (raceCheckpoint != gate.Room)
            {
                priorCheckpoint = raceCheckpoint;
                raceCheckpoint = gate.Room;
            }
            string original = Floor(lastRound);
            if (original.Length == 0 || gate.Id is >= 110 and <= 112) return original;
            var key = (priorCheckpoint, raceCheckpoint);
            if (raceCharts.TryGetValue(key, out var known)) return known;
            var legal = (byte[])floor.Clone();
            foreach (var zone in raceZones)
                if (zone.Room != priorCheckpoint && zone.Room != raceCheckpoint)
                    DeckGrid.Exclude(legal, zone.Cells);
            // Only trim the extra clearance on single-deck routes when
            // there is no wider walking path. A disconnected ladder course
            // or a vent leg is expected to have two separate floor patches.
            if (own.Map <= 3 && own.Cue.Shortcut == null &&
                Array.Find(own.Places, q => q.Room == priorCheckpoint) is { } source)
            {
                int at = grid.Cell(source.X, source.Y), dest = grid.Cell(gate.X, gate.Y);
                if (!grid.Connected(legal, at, dest, pathBuffer))
                {
                    var tight = (byte[])floor.Clone();
                    foreach (var zone in raceZones)
                        if (zone.Room != priorCheckpoint && zone.Room != raceCheckpoint)
                            DeckGrid.Exclude(tight, zone.Core);
                    bool narrow = grid.Connected(tight, at, dest, pathBuffer);
                    if (narrow) legal = tight;
                    bool open = narrow || grid.Connected(floor, at, dest, pathBuffer);
                    events?.LogInfo($"Local race passage {priorCheckpoint}->{raceCheckpoint} narrow={narrow} open={open}");
                }
            }
            if (raceCharts.Count >= 48) raceCharts.Clear();
            return raceCharts[key] = Convert.ToBase64String(legal);
        }
    }
}
