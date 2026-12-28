using System;
using System.Collections.Generic;
using System.Runtime.Versioning;
using UnityEngine;
using E = global::EHR;

namespace EHR.PrivateHost;

[SupportedOSPlatform("windows")]
public sealed partial class PrivateHostPlugin
{
    private static int displayedMap = -1, displayedMode = -1;

    // This runs on the host's main thread. A map mod may keep an existing
    // MapId, so use the instantiated geometry, never just its option number.
    private static void LobbyProfile(int id, E.CustomGameMode mode)
    {
        if (id == displayedMap && (int)mode == displayedMode) return;
        displayedMap = id;
        displayedMode = (int)mode;
        events?.LogInfo($"Local lobby map={id} mode={mode}");
    }

    private static string ModeLabel(int id) => (E.CustomGameMode)id switch
    {
        E.CustomGameMode.SoloPVP => "Solo PVP",
        E.CustomGameMode.FFA => "Free For All",
        E.CustomGameMode.StopAndGo => "Stop and Go",
        E.CustomGameMode.HotPotato => "Hot Potato",
        E.CustomGameMode.HideAndSeek => "Hide and Seek",
        E.CustomGameMode.CaptureTheFlag => "Capture the Flag",
        E.CustomGameMode.NaturalDisasters => "Natural Disasters",
        E.CustomGameMode.RoomRush => "Room Rush",
        E.CustomGameMode.KingOfTheZones => "King of the Zones",
        E.CustomGameMode.TheMindGame => "The Mind Game",
        E.CustomGameMode.BedWars => "Bed Wars",
        E.CustomGameMode.DoomTag => "Doom Tag",
        _ => ((E.CustomGameMode)id).ToString()
    };

    private static bool RegularVote => displayedMode == (int)E.CustomGameMode.Standard;

    // Match EHR's own Game Modes picker even if the host switches maps
    // after picking a mode. Never inject modes hidden by the map provider.
    private static string ModeNotice(int mapId, int modeId) => MapClients.Blocker.Length != 0
        ? MapClients.Blocker : (E.CustomGameMode)modeId switch
    {
        E.CustomGameMode.NaturalDisasters when mapId == 6 && E.SubmergedCompatibility.Loaded
            => "EHR skips Natural Disasters on Submerged.",
        E.CustomGameMode.CaptureTheFlag or E.CustomGameMode.Quiz or E.CustomGameMode.BedWars or
            E.CustomGameMode.Deathrace when mapId == 7 && E.Modules.LevelImposterCompatibility.IsInstalled &&
            E.Modules.LevelImposterCompatibility.IsLevelImposterMap
            => "Choose another EHR mode for LevelImposter.",
        _ => ""
    };

    private static string ModeTip(int id) => (E.CustomGameMode)id switch
    {
        E.CustomGameMode.SoloPVP => "Back away while your attack recharges.",
        E.CustomGameMode.FFA => "Keep an exit in sight before a fight.",
        E.CustomGameMode.StopAndGo => "Each arrow controls a different direction.",
        E.CustomGameMode.HotPotato => "Pass the potato before time runs out.",
        E.CustomGameMode.HideAndSeek => "Watch the danger meter while doing tasks.",
        E.CustomGameMode.Speedrun => "Finish tasks to stay in the race.",
        E.CustomGameMode.CaptureTheFlag or E.CustomGameMode.BedWars
            when displayedMap == 6 && E.SubmergedCompatibility.Loaded
            => "Choose Lower Deck. Team bases are downstairs.",
        E.CustomGameMode.CaptureTheFlag => "Bring their flag back to your base.",
        E.CustomGameMode.NaturalDisasters => "Steer clear of warning markers.",
        E.CustomGameMode.RoomRush => "Reach a listed room before time runs out.",
        E.CustomGameMode.KingOfTheZones => "Hold a marked room to score for your team.",
        E.CustomGameMode.Quiz when displayedMap == 6 && E.SubmergedCompatibility.Loaded
            => "Choose Upper Deck. The answer rooms are upstairs.",
        E.CustomGameMode.Quiz => "Walk to the room beside your answer.",
        E.CustomGameMode.TheMindGame => "Watch your pick before the timer ends.",
        E.CustomGameMode.BedWars => "Stay in your room during the grace period.",
        E.CustomGameMode.Deathrace when displayedMap == 6 && E.SubmergedCompatibility.Loaded
            => "Choose Upper Deck. The race starts upstairs.",
        E.CustomGameMode.Deathrace => "Hit each checkpoint in order.",
        E.CustomGameMode.Mingle => "Match the group size shown for the room.",
        E.CustomGameMode.Snowdown when displayedMap >= 6 => "No shop? Set the coin limit to 20 in EHR.",
        E.CustomGameMode.Snowdown => "Face your target before you throw.",
        E.CustomGameMode.DoomTag => "Check your target before tagging.",
        _ => ""
    };

    private static string MapLabel(int id) => id switch
    {
        7 when E.Modules.LevelImposterCompatibility.IsInstalled &&
            E.Modules.LevelImposterCompatibility.IsLevelImposterMap => "LevelImposter",
        0 => "The Skeld", 1 => "MIRA HQ", 2 => "Polus", 3 => "Dleks",
        4 => "Airship", 5 => "The Fungle", 6 when E.SubmergedCompatibility.Loaded => "Submerged",
        _ => "Custom " + id
    };

    private sealed partial class Slot
    {
        private static long layoutRound, layoutSession;
        private static uint layoutShip;
        private static IntPtr layoutObject;
        private static DeckGrid grid = DeckGrid.Original;
        private static Playfield field;
        private static readonly List<(Landmark Origin, Collider2D Area)> roomOutlines = new();

        private static void Discover(long roundId)
        {
            var shipState = ShipStatus.Instance;
            if (!shipState || roundId <= 0) return;
            if (layoutSession == session && layoutRound == roundId && layoutShip == shipState.NetId &&
                layoutObject == shipState.Pointer && field != null) return;
            customBoard = null;
            temporarySites.Clear();
            int id = GameManager.Instance.LogicOptions.MapId;
            var mode = E.Options.CurrentGameMode;
            // Query only the compatibility APIs already provided by EHR. A
            // different mod using slot 6 or 7 must never inherit their rules.
            bool submerged = id == 6 && E.SubmergedCompatibility.IsSubmerged();
            bool customLevel = id == 7 && E.Modules.LevelImposterCompatibility.IsInstalled &&
                E.Modules.LevelImposterCompatibility.IsLevelImposterMap;
            var places = new List<Landmark>();
            float left = 500, bottom = 500, right = -500, top = -500;
            void Include(Vector2 point)
            {
                if (!DeckGrid.InWorld(point.x, point.y)) return;
                left = Math.Min(left, point.x);
                bottom = Math.Min(bottom, point.y);
                right = Math.Max(right, point.x);
                top = Math.Max(top, point.y);
            }
            // Only fixed fixtures, public room outlines and names from
            // our own dictionary for visible LevelImposter signs.
            if (id >= 7) TryOpenFloor();
            var legend = customLevel ? MapClients.VisibleLegend() : null;
            if (markedFloor && shipState == markedFloor)
            {
                legend ??= new Dictionary<int, string>();
                foreach (var pair in floorSigns) legend[pair.Key] = pair.Value;
            }
            var signs = new List<string>();
            bool west = false, east = false, admin = false;
            seenPlaces.Clear();
            roomOutlines.Clear();
            var rooms = shipState.AllRooms;
            if (rooms != null && rooms.Length <= 256)
                foreach (var r in rooms)
                {
                    if (!r || !r.roomArea || !r.roomArea.enabled || !r.roomArea.gameObject.activeInHierarchy) continue;
                    var bounds = r.roomArea.bounds;
                    Vector2 center = bounds.center;
                    if (!DeckGrid.InWorld(center.x, center.y)) continue;
                    Include(bounds.min);
                    Include(bounds.max);
                    Include(center);
                    if (places.Count >= 40) continue;
                    if (!r.roomArea.OverlapPoint(center)) center = r.roomArea.ClosestPoint(center);
                    if (!DeckGrid.InWorld(center.x, center.y)) continue;
                    int number = (int)r.RoomId;
                    west |= number == 13 && center.x < -10 && center.y < -7;
                    east |= number == 5 && center.x > 11 && center.y < 0;
                    admin |= number == 6 && center.x > 1 && center.x < 7;
                    string name = RoomToken(r.RoomId, submerged, places.Count);
                    // Both pressure locks are on the lower deck. Upper and
                    // Lower in their visible names refer to the two ends of Ballast.
                    if (submerged) name = r.RoomId switch
                    {
                        SystemTypes.Hallway => center.y > -6.19f ? "UpperHallway" : "LowerHallway",
                        SystemTypes.Decontamination2 => "UpperDecontamination",
                        SystemTypes.Decontamination3 => "LowerDecontamination",
                        SystemTypes.Engine => "EngineRoom",
                        _ => name
                    };
                    float radius = Math.Clamp(Math.Min(bounds.extents.x, bounds.extents.y) * .7f, .62f, 1.55f);
                    places.Add(new(64 + places.Count, number, name, center.x, center.y, radius));
                    roomOutlines.Add((places[^1], r.roomArea));
                    if (legend != null)
                        signs.Add(legend.TryGetValue(r.GetInstanceID(), out var sign) ? sign : null);
                }
            var consoles = shipState.AllConsoles;
            bool stationsOnly = places.Count < 3;
            if (consoles != null && consoles.Length <= 512)
                foreach (var c in consoles)
                {
                    if (!c || !c.isActiveAndEnabled) continue;
                    Vector2 point = c.transform.position;
                    Include(point);
                    // Some custom ships omit room colliders but have public
                    // panels. Use distinct fixed landmarks on those layouts.
                    if (!stationsOnly || places.Count >= 40 ||
                        !DeckGrid.InWorld(point.x, point.y) ||
                        places.Exists(q => Math.Abs(q.X - point.x) + Math.Abs(q.Y - point.y) < 3)) continue;
                    places.Add(new(64 + places.Count, (int)c.Room, "Station" + (places.Count + 1),
                        point.x, point.y, 1.15f));
                }

            // The shipped layout contains 14 rooms plus seven corridor volumes.
            // Check fixed, labeled fixtures and the assignment table instead of
            // rejecting corridors or assuming every map using slot 0 is The Skeld.
            bool skeld = !customLevel && !submerged && id == 0 && west && east && admin &&
                shipState.Type == ShipStatus.MapType.Ship &&
                places.Exists(q => q.Room == (int)SystemTypes.Reactor && q.X < -18 && q.Y < -2) &&
                places.Exists(q => q.Room == (int)SystemTypes.Cafeteria && Math.Abs(q.X) < 4 && q.Y > 0) &&
                HasOriginalTasks(shipState);
            if (id == 0 && !skeld && !customLevel && !submerged)
                events?.LogInfo($"Local alternate layout type={(int)shipState.Type} landmarks={west}/{east}/{admin}" +
                    $" reactor={places.Exists(q => q.Room == (int)SystemTypes.Reactor && q.X < -18 && q.Y < -2)}" +
                    $" cafeteria={places.Exists(q => q.Room == (int)SystemTypes.Cafeteria && Math.Abs(q.X) < 4 && q.Y > 0)}" +
                    $" fixtures={HasOriginalTasks(shipState)}");
            // Replacement maps can reuse any stock slot. Require both the
            // native ship and its defining public rooms before enabling a
            // fixed course, spawn menu, shortcut, flag or bed location.
            bool Has(SystemTypes room) => roomOutlines.Exists(r => r.Origin.Room == (int)room);
            bool native = id switch
            {
                0 => skeld,
                1 => shipState.TryCast<MiraShipStatus>() && Has(SystemTypes.Launchpad) && Has(SystemTypes.Balcony),
                2 => shipState.TryCast<PolusShipStatus>() && Has(SystemTypes.Specimens) && Has(SystemTypes.Laboratory),
                3 => shipState.Type == ShipStatus.MapType.Ship &&
                     places.Exists(q => q.Room == (int)SystemTypes.Reactor && q.X > 16) &&
                     places.Exists(q => q.Room == (int)SystemTypes.Nav && q.X < -10),
                4 => shipState.TryCast<AirshipStatus>() && Has(SystemTypes.Engine) && Has(SystemTypes.MainHall),
                // Beach and Jungle scenery need not include active room
                // colliders. Lookout and Mining Pit have usable room bounds.
                5 => shipState.Type == ShipStatus.MapType.Fungle && shipState.TryCast<FungleShipStatus>() &&
                     Has(SystemTypes.Lookout) && Has(SystemTypes.MiningPit),
                _ => false
            };
            string provider = Playfield.Layout(id, native, submerged, customLevel);
            if (provider is "Custom" or "LevelImposter")
            {
                Landmark.LabelRooms(places, roomOutlines.Count, signs.ToArray());
                if (legend != null)
                    events?.LogInfo($"Local room signs recognized={places.FindAll(p => signs.Contains(p.Name)).Count} total={roomOutlines.Count}");
                for (int i = 0; i < roomOutlines.Count; i++)
                    roomOutlines[i] = (places[i], roomOutlines[i].Area);
            }
            if (mode == E.CustomGameMode.CaptureTheFlag)
            {
                if (customLevel && rooms != null && rooms.Length <= 256)
                {
                    // EHR's LevelImposter rules use the most distant pair
                    // of public room origins, keeping the first room per ID.
                    var origins = new List<Landmark>();
                    foreach (var room in rooms)
                    {
                        if (!room || origins.Exists(r => r.Room == (int)room.RoomId)) continue;
                        Vector2 pos = room.transform.position;
                        if (DeckGrid.InWorld(pos.x, pos.y))
                            origins.Add(new(0, (int)room.RoomId, "", pos.x, pos.y, .43f));
                    }
                    if (Landmark.Bases(origins) is { } ends)
                    {
                        places.Add(ends.Blue);
                        places.Add(ends.Yellow);
                        Include(new Vector2(ends.Blue.X, ends.Blue.Y));
                        Include(new Vector2(ends.Yellow.X, ends.Yellow.Y));
                    }
                }
                else if (provider is "Stock" or "Submerged") AddBases(id, places);
            }
            if (mode == E.CustomGameMode.BedWars && provider is "Stock" or "Submerged")
            {
                AddBeds(id, places);
                foreach (var site in places)
                    if (site.Id >= 110) Include(new Vector2(site.X, site.Y));
            }
            if (mode == E.CustomGameMode.Deathrace &&
                ((id == 5 && provider == "Stock") || (id == 6 && provider == "Submerged")))
            {
                // These three public checkpoints are in passageways. Their
                // room IDs are racing labels, not actual ship rooms.
                for (int n = id == 5 ? 100 : 101; n <= (id == 5 ? 100 : 102); ++n)
                {
                    if (!E.Gamemodes.Deathrace.CoordinateChecks.TryGetValue(n, out var pos) ||
                        !DeckGrid.InWorld(pos.x, pos.y)) continue;
                    places.Add(new(n + 10, n, "Checkpoint" + n, pos.x, pos.y, .85f));
                    Include(pos);
                }
            }
            IndexDoors(shipState);
            IndexTransfers(shipState, submerged);
            grid = skeld ? DeckGrid.Original : stationsOnly && provider != "Stock"
                ? DeckGrid.Sparse(left, bottom, right, top, shipState.InitialSpawnCenter.x,
                    shipState.InitialSpawnCenter.y, shipState.MeetingSpawnCenter.x, shipState.MeetingSpawnCenter.y)
                : DeckGrid.Fit(left, bottom, right, top);
            long systems = 0;
            if (provider != "Stock") IndexConsoles();
            foreach (int code in new[] { 3, 7, 8, 14, 21, 57, 58 })
                if (shipState.Systems.ContainsKey((SystemTypes)code) &&
                    (provider == "Stock" || HasRepair(shipState, (SystemTypes)code)))
                    systems |= 1L << code;
            // Submerged redirects the visible Life Support control (8) to its
            // own oxygen system (130). Both decks need working dispensers.
            if (provider == "Submerged" && Submarine.HasMasks(out _) &&
                fixtures.TryGetValue((TaskTypes)152, out var dispensers) &&
                dispensers.Exists(f => f.Device && f.Device.transform.position.y > -6.19f) &&
                dispensers.Exists(f => f.Device && f.Device.transform.position.y < -6.19f))
                systems |= 1L << (int)SystemTypes.LifeSupp;
            if (provider != "Stock") events?.LogInfo($"Local map emergency controls: {systems:X}");
            field = new Playfield(id, mode.ToString(), skeld, places.ToArray(), systems, Provider: provider);
            patchLabels = Array.Empty<int>();
            patchSets.Clear();
            layoutShip = shipState.NetId;
            layoutRound = roundId;
            layoutSession = session;
            layoutObject = shipState.Pointer;
            chartRound = 0;
            slopes = Array.Empty<SlopedAisle>();
            chartChecked = false;
            chart = "";
            chartCursor = 0;
            surveyRegions = Array.Empty<int>();
            floor = new byte[grid.Cells / 8];
            events?.LogInfo($"Local ship map={id} mode={mode} provider={provider} places={places.Count} skeld={skeld} grid={grid.Width}x{grid.Height}");
        }

        private static bool HasOriginalTasks(ShipStatus s)
        {
            int index = 0;
            foreach (var tasks in new[] { s.CommonTasks, s.LongTasks, s.ShortTasks })
            {
                if (tasks == null || tasks.Length > Types.Length - index) return false;
                foreach (var task in tasks)
                    if (!task || (int)task.TaskType != Types[index++]) return false;
            }
            return index == Types.Length;
        }

        private static string RoomToken(SystemTypes room, bool submerged, int index) =>
            submerged && (int)room is >= 128 and <= 140
                ? ((E.SubmergedCompatibility.SubmergedSystemTypes)room).ToString() :
            Enum.IsDefined(typeof(SystemTypes), room) ? room.ToString() : "Room" + (index + 1);

        private static int[] surveyRegions = Array.Empty<int>();

        private static void FinishSurvey()
        {
            if (roomOutlines.Count > 0)
            {
                // The grid uses network body positions, whereas the room
                // checks use feet. Start from the original outline even if
                // this is a second survey with a different footprint.
                int adjusted = 0, missed = 0;
                var sizes = surveyRegions = grid.Regions(floor);
                Submarine.CheckLandings(grid, sizes, offset);
                // Open space outside the hull can be the largest region.
                // Compare only regions that include an actual room.
                int largest = 0;
                var measured = new List<(int Room, int Region)>();
                var separate = new List<string>();
                var surveyed = (Landmark[])field.Places.Clone();
                foreach (var (origin, area) in roomOutlines)
                {
                    if (!area || !area.enabled || !area.gameObject.activeInHierarchy) continue;
                    float x = origin.X - offset.x, y = origin.Y - offset.y;
                    int cell = grid.Approach(floor, x, y, (u, v) =>
                        area.OverlapPoint(new Vector2(u + offset.x, v + offset.y)), sizes);
                    surveyed[origin.Id - 64] = origin;
                    if (cell < 0) { ++missed; continue; }
                    measured.Add((origin.Room, sizes[cell]));
                    largest = Math.Max(largest, sizes[cell]);
                    // Even an unobstructed centre is measured at the feet.
                    // Use its certified body cell for both the route and the
                    // connectivity check. Restoring the original centre can
                    // move the goal back across a thin wall.
                    bool shifted = cell != grid.Cell(x, y);
                    if (shifted) ++adjusted;
                    surveyed[origin.Id - 64] = origin with
                    {
                        X = grid.X(cell), Y = grid.Y(cell),
                        Radius = shifted ? Math.Min(.85f, origin.Radius) : origin.Radius
                    };
                }
                if (field is { Provider: "Stock", Mode: "Quiz", Map: 0 or 2 or 3 })
                {
                    // EHR counts an unassigned corridor or a Hallway for
                    // "Outside". Aim between the answer rooms. Never aim
                    // outside the hull, or use these anchors on a replacement.
                    surveyed = Array.FindAll(surveyed, q => q.Id != 109);
                    bool Corridor(float x, float y)
                    {
                        Vector2 feet = new(x + offset.x, y + offset.y);
                        foreach (var (spot, outline) in roomOutlines)
                            if (spot.Room != (int)SystemTypes.Hallway && outline && outline.enabled &&
                                outline.OverlapPoint(feet)) return false;
                        return true;
                    }
                    (float x, float y) = field.Map switch
                    {
                        0 => (-17f, -5.25f), 3 => (17f, -5.25f), _ => (8.5f, -12.75f)
                    };
                    int exit = grid.Approach(floor, x, y, Corridor, sizes);
                    if (exit >= 0 && sizes[exit] > 0 && measured.Exists(m => m.Region == sizes[exit]))
                        surveyed = [.. surveyed, new Landmark(109, (int)SystemTypes.Outside,
                            "Outside", grid.X(exit), grid.Y(exit), .42f)];
                    events?.LogInfo($"Local Quiz corridor measured={Array.Exists(surveyed, p => p.Id == 109)}");
                }
                if (field.Mode == "BedWars")
                {
                    // Compare the floor at each fixed base to the floor at
                    // its starting square. No player or bed state is logged.
                    var reach = new List<string>(8);
                    foreach (var marker in surveyed)
                    {
                        if (marker.Id is < 110 or > 119) continue;
                        int at = grid.Approach(floor, marker.X, marker.Y,
                            (x, y) => MathF.Pow(x - marker.X, 2) + MathF.Pow(y - marker.Y, 2)
                                <= marker.Radius * marker.Radius, sizes);
                        reach.Add($"{marker.Id}/{(at < 0 ? 0 : sizes[at])}");
                    }
                    events?.LogInfo($"Local base approaches marker/cells={string.Join(",", reach)}");
                }
                field = field with { Places = surveyed };
                SubmergedRace.Survey(field, ShipStatus.Instance);
                foreach (var sample in measured)
                    if (sample.Region < largest) separate.Add($"{sample.Room}/{sample.Region}");
                if (separate.Count > 0)
                    events?.LogInfo($"Local floor main={largest} separate rooms/cells={string.Join(",", separate)}");
                events?.LogInfo($"Local room approaches measured={roomOutlines.Count} shifted={adjusted} unavailable={missed}");
            }
            patchSets.Clear();
            patchLabels = field.Places.Length < 3 ? grid.Regions(floor, labels: true) : Array.Empty<int>();
            chart = Convert.ToBase64String(floor);
        }

        private static int[] patchLabels = Array.Empty<int>();
        private static readonly Dictionary<int, Landmark[]> patchSets = new();

        // For maps without enough authored landmarks, use only this guest's
        // current floor. A ladder or teleport can change the component.
        // The cached sets contain static floor samples, never player positions.
        private static Playfield WithPatches(Playfield own, Vector2 body)
        {
            if (chart.Length == 0 || patchLabels.Length != grid.Cells ||
                !DeckGrid.InWorld(body.x, body.y)) return own;
            int here = grid.Cell(body.x, body.y);
            if (Math.Abs(grid.X(here) - body.x) > grid.Unit ||
                Math.Abs(grid.Y(here) - body.y) > grid.Unit) return own;
            int component = patchLabels[here];
            if (component == 0) return own;
            if (!patchSets.TryGetValue(component, out var places))
            {
                if (patchSets.Count >= 32) patchSets.Clear();
                var points = new List<Landmark>(field.Places);
                foreach (int cell in grid.Patches(patchLabels, component, 36 - points.Count))
                    points.Add(new(64 + points.Count, 0, "Area" + (points.Count + 1),
                        grid.X(cell), grid.Y(cell), .7f));
                patchSets[component] = places = points.ToArray();
            }
            return own with { Places = places };
        }
    }
}
