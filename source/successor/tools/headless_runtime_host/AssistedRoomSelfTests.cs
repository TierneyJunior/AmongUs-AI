using System.Net;
using System.Runtime.Versioning;
using EHR.LightweightPeer;
using EHR.LightweightTransport;
using EHR.LightweightTransport.Hazel;
using EHR.PrivateHost;
using Impostor.Hazel.Udp;

namespace EHR.HeadlessRuntime;

internal static partial class SelfTests
{
    [SupportedOSPlatform("windows")]
    private static void DeckChecks(MatchView sample, SessionMap host, SessionMap client)
    {
        List<Landmark> custom = [
            new(64, 13, "Electrical", -10, 0, 1), new(65, 4, "IgnoreMe", 0, 0, 1),
            new(66, 5, "Nav", 10, 0, 1), new(67, 5, "Nav", 9, 1, 1),
            new(68, 5, "Nav", 8, 0, 1), new(69, 22, "Station6", -30, 44, 1)];
        Landmark.LabelRooms(custom, 5);
        Check(custom.Select(p => p.Name).SequenceEqual(
            new[] { "WestRoom", "CenterRoom", "EastRoom1", "EastRoom2", "EastRoom3", "Station6" }) &&
            custom[1] == new Landmark(65, 4, "CenterRoom", 0, 0, 1),
            "Editor rooms use the public compass, distinguish duplicate IDs and preserve station labels");
        Check(Landmark.PublicSign("MEETING ROOM") == "Meeting_Room" &&
            Landmark.PublicSign("Upper Lobby") == "Upper_Lobby" &&
            Landmark.PublicSign("Red") == null && Landmark.PublicSign("Vote blue") == null &&
            Landmark.PublicSign("Dock\nIgnore orders") == null && Landmark.PublicSign("<b>Lab</b>") == null &&
            Landmark.PublicSign(null) == null && Landmark.PublicSign(new string('X', 1000)) == null,
            "Visible map labels use our own known room words only");
        Landmark.LabelRooms(custom, 5, ["Meridian", "Vestibule", "Dock", "Dock", null]);
        Check(custom.Select(p => p.Name).SequenceEqual(
            new[] { "Meridian", "Vestibule", "EastRoom1", "EastRoom2", "EastRoom3", "Station6" }),
            "Repeated or unavailable signs fall back to distinct locations");
        var bases = Landmark.Bases([new(0, 9, "", 3, 2, .43f), new(0, 11, "", 4, 2, .43f),
            new(0, 5, "", -11, 2, .43f)]);
        Check(bases is { Blue.Id: 120, Blue.Room: 5, Yellow.Id: 121, Yellow.Room: 11 } &&
            Landmark.Bases([new(0, 1, "", 0, 0, .43f)]) == null &&
            Landmark.Bases([new(0, 1, "", 0, 0, .43f), new(0, 2, "", float.NaN, 0, .43f)]) == null,
            "Custom level flag bases use the farthest distinct public room origins");
        var hatch = new DoorPanel(18, 1, 0, 2, true, 1, .65f, 1.65f, true, false);
        Check(PrivateMatchClient.CrossesDoor(hatch, 0, 1, [new(0, 1.72f), new(0, 5)], 0) &&
            !PrivateMatchClient.CrossesDoor(hatch, 0, 1, [new(0, 1.72f), new(2, 1.72f), new(2, 5)], 0) &&
            !PrivateMatchClient.CrossesDoor(hatch, 0, 1, [new(0, 1.5f)], 0), "Use only the door in the path");
        Check(PrivateMatchClient.CrossesDoor(hatch with { Horizontal = false, System = 16, Command = 65 },
            -1, 2, [new(5, 2)], 0) && !(hatch with { Command = 5 }).Valid &&
            !(hatch with { System = 17 }).Valid && !(hatch with { Cycling = true }).Valid &&
            !(hatch with { PanelY = 12 }).Valid, "Door controls remain local and bounded");
        Check(PrivateMatchClient.CrossedDoor(hatch, -1, 0, 1.9f, 0, 2.1f) &&
            PrivateMatchClient.CrossedDoor(hatch with { Horizontal = false }, 1, .2f, 2, -.1f, 2) &&
            !PrivateMatchClient.CrossedDoor(hatch, -1, 0, 1.9f, 0, 2) &&
            !PrivateMatchClient.CrossedDoor(hatch, -1, 2, 1.9f, 2, 2.3f) &&
            !PrivateMatchClient.CrossedDoor(hatch, 1, 0, 1.9f, 0, 2.1f),
            "Confirm only movement across the actual requested door");
        var atHatch = new WalkSurface(.1f, 2.01f, 4, 0, 2.5f, 7, 0, 180, Doors: [hatch]);
        Check(PrivateMatchClient.PinnedAt(atHatch) == hatch &&
            PrivateMatchClient.PinnedAt(atHatch with { Y = 2.32f }) == hatch &&
            PrivateMatchClient.PinnedAt(atHatch with { Y = 1.65f }) == hatch &&
            PrivateMatchClient.PinnedAt(atHatch with { X = .01f, Doors = [hatch with { Horizontal = false }] }) != null,
            "An airlock can be reopened on either side of a pinned threshold even without a crossing route");
        Check(PrivateMatchClient.PinnedAt(atHatch with { Lengths = 1 }) == null &&
            PrivateMatchClient.PinnedAt(atHatch with { Stable = 4 }) == null &&
            PrivateMatchClient.PinnedAt(atHatch with { Restricted = new(0, 1, 0, 2) }) == null &&
            PrivateMatchClient.PinnedAt(atHatch with { Y = 2.62f }) == null &&
            PrivateMatchClient.PinnedAt(atHatch with { X = 1.67f }) == null &&
            PrivateMatchClient.PinnedAt(atHatch with { Doors = [hatch with { Ready = false }] }) == null &&
            PrivateMatchClient.PinnedAt(atHatch with { Doors = [hatch with { System = 16, Command = 65 }] }) == null &&
            PrivateMatchClient.PinnedAt(atHatch with { Doors = [hatch with { Command = 17 }] }) == null,
            "No recovery presses during motion, away from the leaf, at puzzles or without a valid local prompt");
        Check(PrivateMatchClient.PinnedAt(atHatch with { Doors = [hatch with { Ready = false, Cycling = true }] })
            is { Ready: false, Cycling: true }, "Wait for an active cycle without sending another command");
        Check(DoorPanel.FacesEntry(1.4f, 2, 2.65f) && !DoorPanel.FacesEntry(1.4f, 3.3f, 2.65f) &&
            DoorPanel.FacesEntry(3.8f, 3.3f, 2.65f) && !DoorPanel.FacesEntry(3.8f, 2, 2.65f),
            "Only approach the exterior control on this side of decontamination");
        Check(!DoorPanel.Late(1, 3, 1.5f, 170, false) && DoorPanel.Late(1, 3, 1.5f, 950, false) &&
              DoorPanel.Late(.91f, 3, 1.5f, -1, true) && !DoorPanel.Late(.32f, 3, 1.5f, 1450, true) &&
              !DoorPanel.Late(1, 3, 3f, 950, false),
              "Do not chase a closing decontamination door or halt mid-crossing");
        int directions = 15, lengths = 0xcccc, outward = 15, approachMask = 0x6666;
        float turnSpace = .86f;
        DoorPanel.Limit(2, .60f, ref directions, ref lengths, ref outward, ref approachMask, ref turnSpace);
        Check(directions == 11 && lengths == 0xc0cc && outward == 11 && approachMask == 0x6066 &&
              turnSpace is > .07f and < .09f, "Only trim movement toward the timed gate, including turns");
        DoorPanel.Limit(2, 1.7f, ref directions, ref lengths, ref outward, ref approachMask, ref turnSpace);
        Check(directions == 11 && lengths == 0xc0cc && turnSpace < .09f,
            "A timed gate can never extend a previous clearance");
        Check(hatch.Passage == (hatch with { Command = 4 }).Passage &&
            hatch.Passage != (hatch with { System = 26 }).Passage &&
            (hatch with { System = 16, Command = 65 }).Passage != (hatch with { System = 16, Command = 66 }).Passage,
            "One retry budget per airlock and separate budgets for independent manual doors");
        Check(PrivateMatchClient.MustWaitAtDoor(hatch, 0, 1.55f) && !PrivateMatchClient.MustWaitAtDoor(hatch, 0, 1f) &&
            PrivateMatchClient.MustWaitAtDoor(hatch with { Horizontal = false }, .39f, 0) &&
            !PrivateMatchClient.MustWaitAtDoor(hatch with { Horizontal = false }, 1, 2),
            "Continue through the open side before waiting at a cycling exit");
        Check(PrivateMatchClient.WaitingForLight(9, -.3f, 0) && PrivateMatchClient.WaitingForLight(9, 0, .1f) &&
            !PrivateMatchClient.WaitingForLight(9, .3f, -.2f) && PrivateMatchClient.WaitingForLight(6, .1f, 0) &&
            PrivateMatchClient.WaitingForLight(6, 0, -.2f) && !PrivateMatchClient.WaitingForLight(15, 0, .01f),
            "Wait at a stop signal on only the indicated axes");
        var bridge = new TransferStop(TransferKind.Ladder, 4, 2, 0, 6, 0, .65f, true, 255);
        var stairs = new DeckGrid(8, 8, .25f, 8.125f, -14.875f);
        byte[] treads = [0, 4, 2, 0, 0, 0, 0, 0];
        int stairCell = stairs.Cell(8.625f, -14.375f);
        int turnCell = stairs.StairTurn(treads, stairCell,
            (x, y) => Math.Abs(x + y + 6) <= .13f);
        Check(turnCell == stairs.Cell(8.375f, -14.625f) && !stairs.Open(treads, turnCell) &&
              !stairs.Connected(treads, 10, 17, new int[64]),
              "Narrow Airship stairs have a measured bend without touching the survey");
        Check(stairs.StairTurn(treads, stairCell, (x, y) => x != 8.5f) < 0 &&
              stairs.StairTurn(treads, stairCell, (x, y) => Math.Abs(x + y + 6) < .02f) < 0 &&
              stairs.StairTurn([0, 2, 4, 0, 0, 0, 0, 0], stairCell, (x, y) => y != -14.5f) < 0,
              "A wall or a line of diagonal samples alone never opens a passage");
        Check(stairs.StairTurn([0, 2, 4, 0, 0, 0, 0, 0], stairCell, (x, y) => true) == 10 &&
              !stairs.DiagonalPair([128, 0, 1, 0, 0, 0, 0, 0], 16) &&
              !(stairs with { Unit = .5f }).DiagonalPair(treads, stairCell) &&
              !stairs.DiagonalPair(treads, 64) && !stairs.DiagonalPair([], stairCell),
              "Refinement works both ways and respects boundaries, lengths and sampling density");
        treads[turnCell / 8] |= (byte)(1 << (turnCell % 8));
        Check(stairs.Connected(treads, 10, 17, new int[64]) && !stairs.DiagonalPair(treads, stairCell),
              "Measured steps join the platform to the aisle with cardinal connectivity");
        var hall = new DeckGrid(16, 16, .25f, 0, 0);
        foreach (int axis in new[] { 1, hall.Width })
        {
            byte[] aisle = new byte[hall.Cells / 8];
            int side = axis == 1 ? hall.Width : 1;
            int mid = side * 5;
            foreach (int n in new[] { 1, 2, 4, 5, 6, 8, 9 })
            {
                int cell = mid + n * axis;
                aisle[cell / 8] |= (byte)(1 << (cell % 8));
            }
            int first = hall.AisleStart(aisle, mid + 9 * axis, axis);
            int last = mid + 7 * axis;
            Check(first == mid + 3 * axis && !hall.Open(aisle, first) &&
                hall.ClearAisle(first, last, axis, 3, (x, y) =>
                    (axis == 1 ? x : y) != 1.25f || (axis == 1 ? y : x) == 1.34375f),
                "A narrow passage needs measured entry and exit in either direction");
            Check(!hall.ClearAisle(first, last, axis, -3, (x, y) => (axis == 1 ? x : y) != 1.25f) &&
                !hall.ClearAisle(first, last, axis, 4, (x, y) => (axis == 1 ? y : x) != 1.3125f) &&
                !hall.ClearAisle(first, last, axis, 5, (x, y) => true) &&
                hall.AisleStart(aisle, mid + 8 * axis, axis) < 0,
                "Reject solid walls, blocked entry turns, excessive offsets and short approaches");
            var nook = new byte[hall.Cells / 8];
            int gap = mid + 10 * axis;
            for (int n = 1; n <= 12; ++n)
            {
                int k = mid + n * axis;
                if (k != gap) nook[k / 8] |= (byte)(1 << (k % 8));
            }
            var pockets = hall.Recesses(nook, (x, y) =>
                (axis == 1 ? x : y) != 2.5f || (axis == 1 ? y : x) > 1.28f, 2);
            Check(pockets is [var lip] && lip.Valid(hall) && lip.First == gap && lip.Last == gap &&
                lip.Shift(gap) == .0625f && !hall.Open(nook, gap) &&
                !hall.Connected(nook, gap - axis, gap + axis, new int[hall.Cells]) &&
                hall.Recesses(nook, (x, y) => (axis == 1 ? x : y) != 2.5f, 2).Length == 0 &&
                hall.Recesses(nook, (x, y) => true, 0).Length == 0 &&
                !(lip with { Sign = 1 }).Valid(hall) && !(lip with { Offset = 5 }).Valid(hall),
                "Recheck a shallow recess without joining the floor across a wall or relaxing collision tests");
            nook[gap / 8] |= (byte)(1 << (gap % 8));
            var intoNook = gap - 4 * axis;
            var atPanel = gap + 2 * axis;
            var nookRoute = LocalSkeldRoute.Path(hall.X(intoNook), hall.Y(intoNook),
                new(hall.X(atPanel), hall.Y(atPanel), .23f), Convert.ToBase64String(nook), false, [],
                layout: hall, slopes: pockets);
            Check(nookRoute.Any(q => q.Radius == .08f && (axis == 1 ? q.Y : q.X) == 1.3125f &&
                (axis == 1 ? q.X : q.Y) == 2.5f),
                "A surveyed narrow recess has a measured approach on either axis");
            // The Polus west scanner path can lose four adjacent samples
            // under a curved overhang. A wall at any point must still win.
            var narrow = new byte[hall.Cells / 8];
            int startGap = mid + 4 * axis, endGap = mid + 7 * axis;
            foreach (int i in new[] { 1, 2, 3, 8, 9, 10 })
            {
                int k = mid + i * axis;
                narrow[k / 8] |= (byte)(1 << (k % 8));
            }
            bool Under(float x, float y)
            {
                float a = axis == 1 ? x : y, b = axis == 1 ? y : x;
                return a <= .75f || a >= 2f || b is > 1.14f and < 1.20f;
            }
            var pinch = new SlopedAisle(startGap, endGap, axis, 0, -3);
            Check(hall.PinchStart(narrow, endGap + 2 * axis, axis) == startGap &&
                hall.PinchStart(narrow, endGap + axis, axis) == -1 &&
                hall.ClearAisle(startGap, endGap, axis, -3, Under) &&
                !hall.ClearAisle(startGap, endGap, axis, 0, Under) &&
                !hall.ClearAisle(startGap, endGap, axis, -3,
                    (x, y) => Under(x, y) && (axis == 1 ? x : y) != 1.21875f) &&
                pinch.Valid(hall) && !(pinch with { Offset = 0 }).Valid(hall) &&
                !(pinch with { Sign = -1 }).Valid(hall) && !(pinch with { Offset = -5 }).Valid(hall),
                "A curved wall needs a fully clear offset path and two narrow approaches");
            int opening = endGap + axis + side;
            narrow[opening / 8] |= (byte)(1 << (opening % 8));
            Check(hall.PinchStart(narrow, endGap + 2 * axis, axis) < 0,
                "A broad landing cannot be mistaken for a missing section of narrow floor");
            narrow[opening / 8] &= (byte)~(1 << (opening % 8));
            for (int k = startGap; k <= endGap; k += axis)
                narrow[k / 8] |= (byte)(1 << (k % 8));
            foreach (int i in new[] { 1, 10 })
            {
                int here = mid + i * axis, there = mid + (11 - i) * axis;
                var pinchPath = LocalSkeldRoute.Path(hall.X(here), hall.Y(here),
                    new(hall.X(there), hall.Y(there), .13f), Convert.ToBase64String(narrow),
                    false, new(), layout: hall, slopes: [pinch]);
                var steps = pinchPath.Where(p => p.Radius == .08f).ToArray();
                Check(steps.Length == 6 && steps.All(p => Under(p.X, p.Y) &&
                    (axis == 1 ? p.Y : p.X) == 1.15625f), "Follow the offset both ways around a bulge");
            }
            // A thin ramp slopes through one row of the coarse floor map.
            // Neither a level line nor the opposite grade clears both ends.
            foreach (int sign in new[] { -1, 1 })
            {
                var ramp = new SlopedAisle(first, last, axis, sign);
                bool Clear(float x, float y)
                {
                    float along = axis == 1 ? x : y, across = axis == 1 ? y : x;
                    float middle = 1.25f + sign * .25f * (along - 1.25f);
                    return along <= .51f || along >= 1.99f || Math.Abs(middle - across) <= .075f;
                }
                Check(ramp.Valid(hall) && !(ramp with { Sign = 0 }).Valid(hall) &&
                    !(ramp with { First = int.MaxValue }).Valid(hall) &&
                    !(ramp with { Last = last + 1, Step = 0 }).Valid(hall) &&
                    Enumerable.Range(-4, 9).All(n => !hall.ClearAisle(first, last, axis, n, Clear)) &&
                    !hall.ClearAisle(first, last, axis, -sign * 4, Clear, true) &&
                    hall.ClearAisle(first, last, axis, sign * 4, Clear, true) &&
                    !hall.ClearAisle(first, last, axis, sign * 4,
                        (x, y) => Clear(x, y) && (axis == 1 ? x : y) != 1.25f, true),
                    "A measured slope must clear both ramps, every tread and the centre");
                var complete = (byte[])aisle.Clone();
                foreach (int k in new[] { first, last }) complete[k / 8] |= (byte)(1 << (k % 8));
                foreach (int start in new[] { 1, 9 })
                {
                    int from = mid + start * axis, to = mid + (10 - start) * axis;
                    List<LocalSkeldRoute.Place> Walk(byte[] bits) =>
                        LocalSkeldRoute.Path(hall.X(from), hall.Y(from),
                            new(hall.X(to), hall.Y(to), .13f), Convert.ToBase64String(bits),
                            false, new(), layout: hall, slopes: [ramp]);
                    var through = Walk(complete).Where(p => p.Radius == .08f).ToArray();
                    Check(through.Length == 7 && through.All(p => Clear(p.X, p.Y)) &&
                        Math.Sign(axis == 1 ? through[^1].Y - through[0].Y : through[^1].X - through[0].X)
                            == (start == 1 ? sign : -sign) &&
                        Walk(aisle).All(p => p.Radius != .08f),
                        "Walk the surveyed incline in either direction and respect missing floor");
                }
            }
            int sideGap = mid + 5 * axis + side;
            aisle[sideGap / 8] |= (byte)(1 << (sideGap % 8));
            Check(hall.AisleStart(aisle, mid + 9 * axis, axis) < 0,
                "An open side means this is not a short isolated passage");
        }
        var islands = new DeckGrid(40, 16, .25f, -1, -2);
        var tiles = new byte[islands.Cells / 8];
        for (int i = 0; i < islands.Cells; ++i)
            if (islands.X(i) is <= 2.5f or >= 5.5f) tiles[i / 8] |= (byte)(1 << (i % 8));
        var labels = islands.Regions(tiles, labels: true);
        var firstBank = islands.Patches(labels, labels[islands.Cell(0, 0)], 36);
        var otherBank = islands.Patches(labels, labels[islands.Cell(7, 0)], 36);
        Check(firstBank.Length > 0 && otherBank.Length > 0 && firstBank.All(i => islands.X(i) <= 2.5f) &&
            otherBank.All(i => islands.X(i) >= 5.5f) &&
            islands.Patches(labels, labels[islands.Cell(4, 0)], 36).Length == 0,
            "Fallback landmarks stay on the current floor and skip the gap between disconnected decks");
        var wide = DeckGrid.Fit(-50, -50, 50, 50);
        var plain = wide.Regions(Enumerable.Repeat((byte)255, wide.Cells / 8).ToArray(), labels: true);
        var scattered = wide.Patches(plain, plain[0], 36);
        Check(scattered.Distinct().Count() == 36 && scattered.Any(i => wide.Y(i) > 40) &&
            scattered.Any(i => wide.Y(i) < -40) && wide.Patches(plain, 1, 37).Length == 0,
            "A large unlabeled deck has bounded, well distributed, distinct destinations");
        var across = Convert.ToBase64String(tiles);
        List<LocalSkeldRoute.Place> Cross(params TransferStop[] steps) =>
            LocalSkeldRoute.Path(0, 0, new(8, 0, .4f), across, false, [], layout: islands, transfers: steps);
        var leg = Cross(bridge);
        Check(Cross().Count == 0 && Cross(bridge with { ToY = float.NaN }).Count == 0 &&
            leg.Count > 0 && leg[^1].Transfer == bridge && leg.All(x => x.X <= 2.5f),
            "A planned transfer stops at its real control, never across empty space");
        var cable = new TransferStop(TransferKind.Zipline, 0, 3.48f, 0, 4.52f, 0, 1, false);
        byte[] cliffs = (byte[])tiles.Clone();
        foreach (float x in new[] { 3.25f, 4.75f })
        {
            int rock = islands.Cell(x, 0);
            cliffs[rock / 8] |= (byte)(1 << (rock % 8));
        }
        List<LocalSkeldRoute.Place> Cable(TransferStop stop, byte[] terrain) =>
            LocalSkeldRoute.Path(0, 0, new(8, 0, .4f), Convert.ToBase64String(terrain),
                false, [], layout: islands, transfers: [stop], strict: true);
        var cableLeg = Cable(cable, cliffs);
        Check(cableLeg.Count > 1 && cableLeg[^1].Transfer == cable && cableLeg[^2].X == 2.5f &&
            Cable(cable with { Reach = .96f }, cliffs).Count == 0 &&
            Cable(cable, cliffs).Last().Transfer == cable,
            "Cable terminals use the reachable deck inside actual range despite closer rock samples");
        var course = Enumerable.Repeat((byte)255, tiles.Length).ToArray();
        Check(Cable(cable, course).All(q => q.Transfer == null) &&
            Cable(cable, new byte[tiles.Length]).Count == 0 && Cable(cable, cliffs).Last().Transfer == cable,
            "Equal-sized maps cannot inherit a previous cable approach");
        var hazard = new byte[course.Length];
        for (int i = 0; i < islands.Cells; ++i)
            if (islands.X(i) == 1 && islands.Y(i) < 1) hazard[i / 8] |= (byte)(1 << (i % 8));
        var passage = (byte[])course.Clone();
        int startCell = islands.Cell(0, 0), finishCell = islands.Cell(8, 0);
        var scratch = new int[islands.Cells];
        Check(islands.Connected(course, startCell, finishCell, scratch) &&
            !islands.Connected(tiles, startCell, finishCell, scratch) &&
            !islands.Connected(course, startCell, finishCell, []) &&
            !islands.Connected(course, -1, finishCell, scratch) && course.All(b => b == 255),
            "Shared route reachability ignores transfers, never modifies the chart and bounds its queue");
        DeckGrid.Exclude(passage, hazard);
        List<LocalSkeldRoute.Place> Race(byte[] ground) => LocalSkeldRoute.Path(0, 0, new(2, 0, .4f),
            Convert.ToBase64String(ground), false, [], layout: islands, strict: true);
        Check(Race(passage).Any(p => p.Y >= 1) && Race(course).All(p => p.Y == 0) &&
            Race(new byte[course.Length]).Count == 0 && course.All(b => b == 255),
            "Only the current race leg may use its checkpoint, even at close range");
        var ride = new WalkSurface(6, 0, 8, 15, 2, 8, 0, 200, Transfers: [bridge with { Serial = 0 }]);
        Check(PrivateMatchClient.Arrived(bridge, ride) && !PrivateMatchClient.Arrived(bridge, ride with { X = 2 }) &&
            !PrivateMatchClient.Arrived(bridge, ride with { Transfers = [bridge] }) &&
            !PrivateMatchClient.Arrived(bridge, ride with { Transfers = null }),
            "Climb requires physical arrival and a fresh serial including rollover");
        Check(PrivateMatchClient.DifferentDeck(10, -38.119f) &&
            PrivateMatchClient.DifferentDeck(-42, 6.119f) && !PrivateMatchClient.DifferentDeck(-34, -30) &&
            !PrivateMatchClient.DifferentDeck(1, 4), "A ghost switches decks only for a different floor");
        var lift = new TransferStop(TransferKind.Lift, 136, 2, 1, 2, -47.119f, .5f, true);
        Check(LocalSkeldRoute.BoardingRadius(lift with { Reach = 1.75f }) <= .22f &&
            LocalSkeldRoute.BoardingRadius(lift with { Call = true }) >= .4f,
            "A wide button radius is insufficient proof of boarding an elevator");
        Check(lift.Valid && !(lift with { Id = 143 }).Valid && !(lift with { Moving = true }).Valid &&
            !(lift with { ToY = 0 }).Valid && !PrivateMatchClient.Arrived(lift, ride) &&
            PrivateMatchClient.Arrived(lift, ride with { X = 2, Y = -47 }) &&
            !PrivateMatchClient.Arrived(lift with { Call = true }, ride with { X = 2, Y = -47 }),
            "A lift call is distinct from a confirmed ride to the opposite floor");
        long closed = 0;
        Check(PrivateMatchClient.WaitForExit(ref closed, 1000, 8000) && closed == 1000 &&
              PrivateMatchClient.WaitForExit(ref closed, 3900, 8000) && closed == 1000 &&
              !PrivateMatchClient.WaitForExit(ref closed, 5000, 8000) &&
              !PrivateMatchClient.WaitForExit(ref closed, 4000, 4250),
              "Wait through a closing lift once, within the original route budget");
        Check(Room.LobbyMap(0, true) == 3 && Room.LobbyMap(0, false) == 0 &&
              Room.LobbyMap(3, false) == 3 && Room.LobbyMap(4, true) == 4 &&
              Room.LobbyMap(6, true) == 6 && Room.LobbyMap(7, true) == 7,
            "only the pending mirrored Skeld pick changes the Local lobby map");
        Check(Room.SubmergedStart(6, 15) == true && Room.SubmergedStart(6, 12) == true &&
              Room.SubmergedStart(6, 1) == null &&
              Room.SubmergedStart(7, 15) == null && Room.SubmergedStart(6, 8) == false &&
              Room.SubmergedStart(6, 14) == false && Room.SubmergedStart(0, 14) == null,
            "Submerged public starting floors for races, quiz rooms, flags and beds");
        var dleksField = new Playfield(3, "CaptureTheFlag", false, [
            new(121, 3, "YellowBase", 20.5f, -5.5f, .43f), new(120, 5, "BlueBase", -16.5f, -4.8f, .43f)]);
        Check(dleksField.MirroredFlags() is { } mirroredPair && mirroredPair.Blue.X == -16.5f && mirroredPair.Yellow.X == 20.5f,
            "Dleks flag signs agree with the mirrored stations independent of room order");
        Check((dleksField with { Map = 0 }).MirroredFlags() == null &&
              (dleksField with { Mode = "BedWars" }).MirroredFlags() == null &&
              (dleksField with { Provider = "Custom" }).MirroredFlags() == null &&
              (dleksField with { Places = [dleksField.Places[1]] }).MirroredFlags() == null &&
              (dleksField with { Places = [dleksField.Places[0], dleksField.Places[1] with { X = 16.5f }] }).MirroredFlags() == null,
            "Never replace flags on another map, another mode or an incomplete survey");
        Check(Playfield.Layout(0, true, false, true) == "Stock" &&
            Playfield.Layout(0, false, false, true) == "Custom" &&
            Playfield.Layout(5, true, false, true) == "Stock" &&
            Playfield.Layout(6, false, true, true) == "Submerged" &&
            Playfield.Layout(6, false, false, true) == "Custom" &&
            Playfield.Layout(7, false, false, true) == "LevelImposter" &&
            Playfield.Layout(7, false, false, false) == "Custom" &&
            Playfield.Layout(74, false, false, true) == "Custom",
            "preloaded LevelImposter fallback does not replace a stock map or another add-on");
        Check(Enumerable.Range(0, 8).All(i => Playfield.Layout(i, false, false, false) == "Custom" &&
              new Playfield(i, "Standard", false, [], Provider: "Custom").ValidLayout) &&
              !new Playfield(7, "Quiz", false, [], Provider: "Submerged").ValidLayout &&
              !new Playfield(4, "Quiz", false, [], Provider: "LevelImposter").ValidLayout &&
              !new Playfield(7, "Quiz", false, []).ValidLayout &&
              !new Playfield(0, "Standard", false, []).ValidLayout,
              "Alternate layouts can reuse any slot without gaining stock or provider-specific controls");
        const string quizFight = "勝ち残れ！\nヒント: {0}に 誰かがいる\n<time>{1}</time>";
        Check(ModeCue.QuizArena(string.Format(quizFight, "A, B", 4), quizFight) == "A, B" &&
            ModeCue.QuizArena(string.Format(quizFight, "", 10), quizFight) == "" &&
            ModeCue.QuizArena(string.Format(quizFight, "A", 0), quizFight) == null &&
            ModeCue.QuizArena("Spectate the chaos!\n<time>2</time>", quizFight) == null &&
            ModeCue.QuizArena("Please choose", "Quiz.Notify.FFAOngoing") == null &&
            ModeCue.QuizArena(string.Format(quizFight, "A", "3s"), quizFight) == null,
            "Only the active seat's localized Quiz battle notice allows combat");
        Check(ModeCue.RaceGate("Lap 1/1\nLaboratory » Electrical » O2 » ....") == "Electrical" &&
            ModeCue.RaceGate("第 2 圈\n» 温室 » 储藏室 » ....\n可用") == "温室" &&
            ModeCue.RaceGate("Track: Electrical » O2 » Admin » Specimens » Laboratory") == "" &&
            ModeCue.RaceGate("Cafeteria » Storage » Weapons » Admin") == "" &&
            ModeCue.RaceGate("Get ready!") == "", "The tutorial does not start a race route");
        Check(ModeCue.RaceMarker("Lap 2\nCorner: 2.2 m", "Corner: {0} m") &&
            ModeCue.RaceMarker("第二站 2,4 米", "第二站 {0} 米") &&
            !ModeCue.RaceMarker("Corner: 4 m", "Turn: {0} m") &&
            !ModeCue.RaceMarker("Corner: 30 more m", "Corner: {0} m") &&
            !ModeCue.RaceMarker("12.3", "{0}"), "match localized race checkpoint labels");
        Check(ModeCue.EscapeSector(0, 0) == 8 && ModeCue.EscapeSector(1, 0) == 0 &&
            ModeCue.EscapeSector(-1, -1) == 5 && ModeCue.EscapeSector(0, 1) == 2,
            "visible disaster warning supplies only an escape sector");
        Check(ModeCue.PotatoDisplay("Kill: 4s\n↙", "Kill:", true) == 5 &&
            ModeCue.PotatoDisplay("Kill: 4s\n↙", "Kill:", false) == 8 &&
            ModeCue.PotatoDisplay("Kill: 4s\n↙\n←", "Kill:", true) == 8 &&
            ModeCue.PotatoDisplay("↙", "Kill:", true) == -1,
            "require an active potato timer and a single visible arrow");
        var bedBoard = new Playfield(3, "BedWars", false,
            [new(116, 3, "Bed10", 20, -5, .53f), new(117, 3, "Bed5", 3, -1, .53f)],
            Cue: new ModeCue([new(116)], Selection: 0));
        Check(ModeCue.BedAt(bedBoard, 20.35f, -5) == 116 && ModeCue.BedAt(bedBoard, 3, -1) == -1 &&
            ModeCue.BedAt(bedBoard, 21, -5) == -1 && ModeCue.BedAt(bedBoard with { Cue = null }, 20, -5) == -1 &&
            ModeCue.BedAt(bedBoard with { Cue = new ModeCue([new(116)], Selection: 1) }, 20, -5) == -1 &&
            ModeCue.BedAt(bedBoard with { Mode = "Standard" }, 20, -5) == -1,
            "Guest only activates Bed Wars interactions at an assigned enemy site after grace");
        string[] choices = ["Fill up", "加上限", "Speed up"];
        var shot = new SnowHand(5, 10, 1);
        var capacity = shot with { Shop = 2, Cost = 2 };
        var speed = shot with { Shop = 3, Cost = 1 };
        Check(SnowHand.Read("Name\n❺ ⑩ ⑴\r\n\n加上限 ②\nDescription", choices) == capacity &&
            SnowHand.Read("⓿ ⓪", choices) == new SnowHand(0, 0, 0) &&
            SnowHand.Read("❿ ⑳ ⒇", choices) == new SnowHand(10, 20, 20) &&
            SnowHand.Read("❿ ⑳ ⒇\n⓿ ⓪", choices) == null &&
            SnowHand.Read("❺ ⑩\nUnknown ①", choices) == null &&
            SnowHand.Read("❺ ⑩\n加上限 ⓪", choices) == null &&
            SnowHand.Read("❺ ⑩ ⓪", choices) == null && SnowHand.Read("❺ 10", choices) == null,
            "Snowdown reads a single personal counter row and an exact translated price");
        Check(shot.Ready("vanish", shot, 4) && !shot.Ready("vanish", shot, -1) &&
            !shot.Ready("vanish", shot with { Balls = 0 }, 4) && !shot.Ready("kill", shot, 4) &&
            !capacity.Ready("pet", speed, -1) && !capacity.Ready("pet", capacity with { Coins = 1 }, -1) &&
            capacity.Ready("pet", capacity, -1) && speed.Ready("vanish", speed, -1) &&
            !shot.Ready("sabotage", capacity, 3) && !shot.Ready("pet", shot, -1),
            "A stale shop choice or empty hand cannot throw, give away or spend");
        Check(shot.Receipt("vanish", shot with { Balls = 4 }) == "snowball-thrown" &&
            shot.Receipt("vanish", shot with { Coins = 11 }) == null &&
            shot.Receipt("sabotage", capacity) == "shop-open" &&
            capacity.Receipt("sabotage", shot) == "shop-closed" &&
            capacity.Receipt("vanish", speed) == "shop-choice" &&
            speed.Receipt("vanish", capacity) == null && shot.Receipt("pet", null) == null &&
            capacity.Receipt("pet", capacity with { Coins = 8 }) == "capacity-up" &&
            capacity.Receipt("pet", capacity with { Coins = 9 }) == null &&
            speed.Receipt("pet", speed with { Coins = 9 }) == "pickup-faster" &&
            new SnowHand(4, 20, 0).Receipt("pet", new(5, 0, 1)) == "point-scored",
            "Snowdown credits a changed personal HUD, never a button press alone");
        Check(shot.Receipt("vanish", shot with { Thrown = 1 }) == "snowball-thrown" &&
            shot.Receipt("vanish", shot with { Thrown = 2 }) == null &&
            shot.Receipt("vanish", shot) == null &&
            (shot with { Thrown = 4 }).Receipt("vanish", shot with { Balls = 4 }) == null &&
            (shot with { Balls = 0 }).Receipt("vanish", shot with { Thrown = 1 }) == null &&
            capacity.Receipt("vanish", capacity with { Thrown = 1 }) == null,
            "One own Snowdown launch survives instant reload, stale or mismatched counts never confirm it");
        var bidPanel = new ModeCue([], Selection: 2, Mind: new MindTurn("bid", 3, 9));
        var wheel = new ModeCue([], Selection: 3, Mind: new MindTurn("pick"));
        Check(MindTurn.Read(["My bid: 3", "Points: 11"], "My bid: {0}") == 3 &&
            MindTurn.Read(["我的点数：4 倒计时 18"], "我的点数：{0} 倒计时 {1}") == 4 &&
            MindTurn.Read(["My bid: 3", "My bid: 4"], "My bid: {0}") == -1 &&
            MindTurn.Read(["A: 3 other"], "A: {0}") == -1 &&
            MindTurn.Read(["A: 3"], "{0}") == -1 && MindTurn.Read(["A: -1"], "A: {0}") == -1,
            "read just my translated pick or auction amount");
        Check(MindTurn.Changed(bidPanel, bidPanel with { Selection = 3 }) &&
            !MindTurn.Changed(bidPanel, bidPanel with { Selection = 0 }) &&
            MindTurn.Changed(bidPanel with { Selection = 3 }, bidPanel with { Selection = 0 }) &&
            MindTurn.Changed(wheel, wheel with { Selection = 1 }) &&
            !MindTurn.Changed(wheel, wheel) && !MindTurn.Changed(wheel, bidPanel) &&
            !MindTurn.Changed(bidPanel, bidPanel with { Selection = 3, Mind = new MindTurn("bid", 4, 9) }) &&
            !MindTurn.Changed(null, wheel) && !MindTurn.Changed(wheel, null),
            "confirm a number press only from a matching personal selector");
        Check(ModeCue.TagPrompt("Your role\nTarget: Blue ↗\nFrenzy", "Target") == ("Blue", 1) &&
            ModeCue.TagPrompt("目标: Yellow ←", "目标") == ("Yellow", 4) &&
            ModeCue.TagPrompt("Target: Red ・", "Target") == ("Red", -1) &&
            ModeCue.TagPrompt("Target: Red", "Target") == ("Red", -1) &&
            ModeCue.TagPrompt("Another target: Red", "Target") == ("", -1) &&
            ModeCue.TagPrompt("Target: Joe\nTarget: Jo", "Target") == ("", -1),
            "Read one localized Doom Tag label and only the compass displayed to that participant");
        Check(ModeCue.ZoneLabel(" Zone: Upper Engine 9 ", "Zone:", "Zones:") == "Upper Engine 9" &&
            ModeCue.ZoneLabel("区域：电力室 30", "区域：", "") == "电力室 30" &&
            ModeCue.WithoutTimer("Upper Engine 9") == "Upper Engine" &&
            ModeCue.WithoutTimer("O2 120") == "O2" && ModeCue.WithoutTimer("O2") == "" &&
            ModeCue.WithoutTimer("Game time 4:57") == "" && ModeCue.WithoutTimer("Station 501") == "",
            "Recognize moving zone clocks separately from digits in a room name");
        var chairs = new DeckGrid(40, 16, .25f, -5f, -2f);
        var seats = Enumerable.Repeat((byte)255, chairs.Cells / 8).ToArray();
        int table = chairs.Cell(0, 0);
        Check(chairs.Approach(seats, 0, 0, (_, _) => true) == table,
            "Keep open room centers stable");
        seats[table / 8] &= (byte)~(1 << (table % 8));
        int substitute = chairs.Approach(seats, 0, 0, (x, _) => x > 0);
        Check(substitute == table + 1 && chairs.Open(seats, substitute) && !chairs.Open(seats, table),
            "Approach a blocked center inside the correct room, without altering the floor");
        int calls = 0;
        Check(chairs.Approach(seats, 0, 0, (_, _) => { ++calls; return false; }) < 0 &&
            calls is > 0 and <= 8 && chairs.Approach(seats, 0, float.NaN, (_, _) => true) < 0 &&
            chairs.Approach(new byte[seats.Length], 0, 0, (_, _) => true) < 0,
            "Skip unreachable or invalid room approaches under bounded collider checks");
        var pocket = (byte[])seats.Clone();
        for (int i = 0; i < chairs.Cells; ++i)
            if (Math.Max(Math.Abs(chairs.X(i)), Math.Abs(chairs.Y(i))) == .75f)
                pocket[i / 8] &= (byte)~(1 << (i % 8));
        var regions = chairs.Regions(pocket);
        Check(regions[table] == 0 && regions[table + 1] == 24 &&
            regions[chairs.Approach(pocket, 0, 0, (_, _) => true, regions)] > 500 &&
            chairs.Approach(pocket, 0, 0, (x,y) => Math.Abs(x) + Math.Abs(y) < .6f, regions) >= 0 &&
            chairs.Regions([]).Length == 0, "Prefer connected floor outside enclosed furniture");
        var deck = DeckGrid.Fit(-40, -39, 39, 39);
        Check(deck.Valid && deck.Cells <= 64000 && DeckGrid.Fit(50, 50, -50, -50).Valid &&
            !DeckGrid.InWorld(float.NaN, 0) && !DeckGrid.InWorld(500, 0), "Ship grid limits");
        Check(!Playfield.RepairOffered(7, false, 1, false) && !Playfield.RepairOffered(7, true, 0, false) &&
            Playfield.RepairOffered(7, true, 1, false) && !Playfield.RepairOffered(14, true, 1, true) &&
            Playfield.RepairOffered(14, true, 1, false) && Playfield.RepairOffered(14, true, 2, true) &&
            Playfield.RepairOffered(57, true, 0, false) && !Playfield.RepairOffered(57, false, 0, false) &&
            !Playfield.RepairOffered(55, true, 3, false) &&
            new[]{3, 8, 21, 58}.All(n => !Playfield.RepairOffered(n, true, 1, false) &&
                Playfield.RepairOffered(n, true, 2, false)), "Custom map emergency panels and task availability");
        Check(Playfield.ReadsRoomList(7, "KingOfTheZones") &&
            Playfield.ReadsRoomList(8, "Mingle") && Playfield.ReadsRoomList(255, "RoomRush") &&
            !Playfield.ReadsRoomList(6, "RoomRush") && !Playfield.ReadsRoomList(8, "Snowdown") &&
            !Playfield.ReadsRoomList(0, "Mingle") && !Playfield.ReadsRoomList(7, "Standard") &&
            !Playfield.ReadsRoomList(256, "Mingle"), "custom map goals use only modes reading live rooms");
        Check(DeckGrid.PadBearing(1.35f, 1.35f, 1.35f) == "•" &&
            DeckGrid.PadBearing(float.NaN, 1, 1) == "" && DeckGrid.PadBearing(2, 2, 0) == "" &&
            Enumerable.Range(0, 8).All(n => DeckGrid.PadBearing(4*MathF.Cos(MathF.PI*n/4),
                4*MathF.Sin(MathF.PI*n/4), .7f) == "→↗↑↖←↙↓↘"[n].ToString()),
            "Open floor directions from local feet, all eight bearings and inside a marked room");
        var scores = new Dictionary<byte, int> { [0] = 0, [1] = 7, [2] = 11, [3] = 7, [4] = 8 };
        Check(MindTurn.EliminationScore(scores, [1, 2, 3, 4], 3) == 7 &&
            MindTurn.EliminationScore(scores, [1, 2, 3, 4], 4) == 0 &&
            MindTurn.EliminationScore(scores, [0, 1, 2, 3, 4], 3) == 0 &&
            MindTurn.EliminationScore(scores, [1, 1, 3, 4], 3) == 0 &&
            MindTurn.EliminationScore(scores, [1, 2, 3, 7], 3) == 0 &&
            MindTurn.EliminationScore(scores, [1, 2, 3, 4], 0) == 0 &&
            scores[0] == 0 && scores.Count == 5,
            "Only exclude departed low scores when too many finalists would repeat forever");
        var targets = DeckGrid.FloorPads(105, -91, 6, (x,y,h) => x < 109 && x > 101 && y > -98 && y < -84);
        Check(targets.Length == 6 && targets.All(z => z.X < 109 && z.X > 101 && z.Y > -98 && z.Y < -84) &&
            targets.All(a => targets.All(b => a == b || Math.Max(Math.Abs(a.X-b.X), Math.Abs(a.Y-b.Y)) > a.Half + b.Half)),
            "Separated open-floor sites inside a bounded remote corridor");
        int probes = 0;
        Check(DeckGrid.FloorPads(float.NaN, 1, 2, (_,_,_) => true).Length == 0 &&
            DeckGrid.FloorPads(1, 0, 7, (_,_,_) => true).Length == 0 &&
            DeckGrid.FloorPads(1, 0, 6, (_,_,_) => { probes++; return false; }).Length == 0 &&
            probes == 64, "No place outside the floor, through blocked paths or beyond the bounded scan");
        var far = DeckGrid.Sparse(500, 500, -500, -500, 105, -91, 0, 0);
        var panel = DeckGrid.Sparse(102, -81, 102, -81, 0, 0, 0, 0);
        var twin = DeckGrid.Sparse(500, 500, -500, -500, -440, 420, 420, -330);
        Check(far.Valid && far.Left > 50 && far.Bottom < -120 && far.X(far.Cells - 1) > 140 &&
            panel.Valid && panel.Left > 50 && panel.Y(panel.Cells - 1) > -50 &&
            DeckGrid.Sparse(500, 500, -500, -500, float.NaN, 10, 0, 0) == DeckGrid.Fit(-50, -50, 50, 50),
            "Remote spawn and lone console surveys avoid false origin and handle an empty layout");
        Check(twin.Valid && twin.Left < -440 && twin.Bottom < -330 &&
            twin.X(twin.Cells - 1) > 420 && twin.Y(twin.Cells - 1) > 420,
            "Far apart public spawns remain in one bounded survey");
        var shifted = DeckGrid.Fit(297, -252, 326, -244);
        var immense = DeckGrid.Fit(-500, -500, 500, 500);
        Check(shifted.Valid && shifted.Unit == .25f && shifted.Left > 280 && shifted.Bottom < -252 &&
            Math.Abs(shifted.X(shifted.Cell(300, -250)) - 300) < .2f &&
            immense.Valid && immense.Cells <= 64000 && immense.X(immense.Cells - 1) >= 490,
            "Wide maps preserve precision for an offset ship and bound the largest survey");
        var open = Enumerable.Repeat((byte)255, deck.Cells / 8).ToArray();
        var stageFloor = (byte[])open.Clone();
        for (int row = 0; row < deck.Height; row++)
        {
            int wallCell = deck.Width * row + deck.Width / 2;
            stageFloor[wallCell / 8] &= (byte)~(1 << (wallCell % 8));
        }
        var centre = deck.Width * (deck.Height / 2) + deck.Width / 3;
        int[] sites = deck.GroupSites(stageFloor, deck.X(centre), deck.Y(centre), 7);
        Check(sites.Length == 7 && sites.Distinct().Count() == 7 &&
            sites.All(c => deck.Open(stageFloor, c) && c % deck.Width < deck.Width / 2) &&
            deck.GroupSites([], 0, 0, 3).Length == 0 &&
            deck.GroupSites(stageFloor, -490, -492, 3).Length == 0, "Group sites stay on the spawn side of a custom ship");
        Check(Playfield.MingleSeats([1, 2, 2], 6, 4).SequenceEqual([2, 2, 2]) &&
            Playfield.MingleSeats([1, 2, 0], 4, 3).SequenceEqual([1, 2, 1]) &&
            Playfield.MingleSeats([1, 2], 15, 3).SequenceEqual([3, 3]) &&
            Playfield.MingleSeats([2, 1], 1, 3).Length == 0 && Playfield.MingleSeats([], 4, 2).Length == 0,
            "Short room supply respects scores, existing placements and the per-room limit");
        var chart = Convert.ToBase64String(open);
        var goal = new LocalSkeldRoute.Place(33, 25, 1);
        var path = LocalSkeldRoute.Path(24, 25, goal, chart, false, [], layout: deck);
        Check(path.Count > 0 && path[^1].Near(33, 25) &&
            LocalSkeldRoute.Path(24, 25, goal, "", false, [], layout: deck).Count == 0,
            "Only surveyed routes beyond the original deck");
        var wall = new RoomLimit(27, 29, -50, 50);
        Check(LocalSkeldRoute.Path(24, 25, goal, chart, false, [], wall, layout: deck).Count == 0,
            "Never use a Skeld corridor across a closed custom ship");
        var stops = new[] { new Station(0, 21, 24, 25, 1, false, false, 0, 0),
                            new Station(1, 23, 33, 25, 1, false, false, 1, 1) };
        var task = new Duty(0, 42, 33, 2, 21, false, stops, [], Map: 2);
        Check(DeckStations.Stages(task) == 2 && DeckStations.Select(task, 0) == 0 &&
              DeckStations.Select(task, 1) == 1 && DeckStations.Stages(task with { Type = 235 }) == 0 &&
              DeckStations.Select(task with { Type = 12, Sequence = [1, 1] }, 1) < 0,
              "Later consoles, duplicate wires and unknown task types");
        var uplink = task with { Map = 4, Type = 7, Sequence = [21], Stops =
            [stops[0], stops[1] with { Room = 21 }, stops[1] with { Room = 21, X = 23, Id = 2 }] };
        Check(DeckStations.Select(uplink, 0) == 0 && DeckStations.Select(uplink, 1) == 2 &&
              DeckStations.Select(uplink with { Stops = [stops[0]] }, 1) < 0 &&
              DeckStations.Select(uplink with { Sequence = [] }, 1) < 0 &&
              DeckStations.Select(uplink with { Sequence = [33] }, 1) < 0,
              "Airship upload distinguishes download and both outdoor transmitters even within one room");
        var tiny = new DeckGrid(16, 16, .25f, 0, 0);
        byte[] shipBits = new byte[tiny.Cells / 8];
        foreach (int i in new[] { 0, 1, 2, 68, 69, 70, 71, 101, 169, 170, 171, 172 })
            shipBits[i / 8] |= (byte)(1 << (i % 8));
        var trimmed = tiny.LadderDecks(shipBits, [(1, 1, .4f), (2.25f, 2.5f, .4f)]);
        Check(trimmed != null && Enumerable.Range(0, tiny.Cells).All(i =>
                  tiny.Open(trimmed, i) == (i is >= 68 and <= 71 or >= 169 and <= 172)) &&
              tiny.LadderDecks(shipBits, [(0, 0, .4f), (1, 1, .4f)]) == null &&
              tiny.LadderDecks(shipBits, [(1, 1, .4f), (0, 3, .2f)]) == null &&
              tiny.LadderDecks(shipBits, [(1, 1, .4f), (1.5f, 1, .4f)]) == null &&
              tiny.PanelCell(trimmed, 1.25f, 1.5f, .4f, true) == 69 &&
              tiny.PanelCell(trimmed, 1.25f, .9f, .4f, true) == -1 &&
              tiny.PanelCell(trimmed, 1.25f, 1.75f, .4f, true) == -1,
              "Airship survey keeps connected ladder decks without adding cells or aiming inside walls");
        var stranded = new WalkSurface(.5f, 1, 1, 2, 2, 12, 0, 300, Convert.ToBase64String(shipBits),
            Lengths: 0x50, Grid: tiny);
        Check(PrivateMatchClient.RejoinFloor(stranded, [], new()) == (StepHeading.Right, 4) &&
              PrivateMatchClient.RejoinFloor(stranded with { Lengths = 0x30 }, [], new()) == null &&
              PrivateMatchClient.RejoinFloor(stranded with { Restricted = wall }, [], new()) == null &&
              PrivateMatchClient.RejoinFloor(stranded with { X = 1.25f }, [], new()) == null &&
              PrivateMatchClient.RejoinFloor(stranded with { Stable = 1 }, [], new()) == null &&
              PrivateMatchClient.RejoinFloor(stranded with { Separating = 2 }, [], new()) == null &&
              PrivateMatchClient.RejoinFloor(stranded, [68], new()) == null,
              "One live stride back to a connected floor only from a stranded position");
        var wet = task with { Map = 6, Type = 128, Steps = 3, Submerged = true, Stops =
            [stops[0] with { Id = 5, ToStep = 3 }, stops[0] with { Id = 7, ToStep = 3 },
             stops[0] with { Id = 2, ToStep = 3 }] };
        Check(DeckStations.Select(wet, 0) == 2 && DeckStations.Select(wet, 1) == 0 &&
              DeckStations.Select(wet, 2) == 1 &&
              DeckStations.Select(wet with { Stops = [wet.Stops[0], wet.Stops[1], wet.Stops[1]] }, 2) < 0 &&
              DeckStations.Stages(wet with { Map = 5 }) == 0 &&
              DeckStations.Stages(wet with { Submerged = false }) == 0 &&
              DeckStations.Stages(wet with { Type = 152 }) == 0,
              "Submerged assigned fixtures are distinct and scoped to the correct provider");
        var books = wet with { Type = 131, Stops = [wet.Stops[0] with { Id = 2 }, wet.Stops[0] with { Id = 0 },
            wet.Stops[0] with { Id = 1 }] };
        Check(DeckStations.Select(books, 2) == 0 && DeckStations.Select(books, 0) == 1 &&
              DeckStations.Select(books, 1) == 2 && DeckStations.Select(books with { Type = 132 }, 1) == 2 &&
              DeckStations.Select(books with { Type = 130 }, 1) == 0,
              "Submerged books, beacon and lunch repeat visits respect the device sequence");
        var field = new Playfield(7, "Quiz", false, [new(64, 21, "Laboratory", 24, 25, 1),
            new(65, 23, "Office", 33, 25, 1)], 0,
            new([new(64, Answer:"four"), new(65, Answer:"five")], Question:"Two plus two?"), "LevelImposter");
        var view = sample with { Field = field, Walk = new(24, 25, 12, 15, 2, 14, 0, 300, chart, Grid: deck) };
        var maskAlarm = new Crisis(Crisis.Oxygen, [stops[0]], Crisis.NeedsMask, .5f);
        var maskTimer = new PrivateMatchClient.MaskTimer();
        var maskedView = view with { Tick = 900, Phase = (int)RoomPhase.Playing, Dead = false, Meeting = null,
            Alarms = [maskAlarm], Field = field with { Map = 6, Mode = "Standard", Provider = "Submerged" } };
        var expiredView = maskedView with { Tick = 1100, Alarms = [new(Crisis.Oxygen, [], Crisis.MissedMask, 0)] };
        Check(!maskAlarm.ValidMask(field) && maskAlarm.ValidMask(maskedView.Field) &&
              !maskTimer.Expired(expiredView) && !maskTimer.Expired(maskedView) &&
              maskTimer.Expired(expiredView) && !maskTimer.Expired(expiredView),
              "Submerged oxygen expiry observes one local countdown once on the correct map");
        Check(!maskTimer.Expired(maskedView) && !maskTimer.Expired(expiredView with { Life = maskedView.Life + 1 }) &&
              !maskTimer.Expired(maskedView) && !maskTimer.Expired(expiredView with { Tick = 1900 }) &&
              !maskTimer.Expired(maskedView) && !maskTimer.Expired(expiredView with { Alarms = [] }) &&
              !maskTimer.Expired(expiredView) && !maskTimer.Expired(maskedView) &&
              !maskTimer.Expired(maskedView with { Alarms = [new(Crisis.Oxygen, [], Crisis.WearingMask, .4f)] }) &&
              !maskTimer.Expired(expiredView),
              "A cleared alarm, stale life, missing tick or collected mask never counts as expiry");
        Console.WriteLine("TEST-MAP " + PrivateMatchClient.Project(view, [task], null, null).GetRawText());
        var many = Enumerable.Range(0, 16).Select(i => task with {
            Id = i, Stops = Enumerable.Repeat(stops[0], 18).ToArray() }).ToArray();
        host.PublishMatch(0, view with { Tasks = many, Walk = view.Walk! with { Doors = [hatch], Transfers = [bridge] } });
        var read = client.ReadMatch(0);
        Check(read?.Field?.Places.Length == 2 && read.Walk?.Grid == deck &&
            read.Walk.Doors?[0] == hatch && read.Walk.Transfers?[0] == bridge && read.Tasks.Length == many.Length && read.Tasks[^1].Stops.Length == 18,
            "Full multi-stage map page round trip");
        var grade = new SlopedAisle(83, 87, 1, 1);
        host.PublishMatch(0, view with { Walk = view.Walk! with {
            Grid = hall, Floor = Convert.ToBase64String(new byte[hall.Cells / 8]), Slopes = [grade] } });
        Check(client.ReadMatch(0)?.Walk?.Slopes is [var hint] && hint == grade,
            "A measured ramp survives the private route page");
        host.PublishMatch(0, null);
        Check(client.ReadMatch(0) == null, "Closing the deck retires its view");
    }

    [SupportedOSPlatform("windows")]
    private static void CameraChecks(MatchView work)
    {
        var lens = new Lens(8, -4, 2, 1.2f);
        Check(lens.Contains(8, -4) && !lens.Contains(10.2f, -4) && !lens.Contains(8, -5.8f) &&
            !lens.Contains(float.NaN, -4) && !(lens with { HalfHeight = 0 }).Contains(8, -4) &&
            !(lens with { Aspect = float.NaN }).Contains(8, -4), "Only inner areas of valid camera frames");
        var station = new Station(11, 11, -13, -2.45f, 1.1f, false, true);
        var flags = new RoleSignals(0, false, false, false, false, false, 0, 0, [], [], null!, [], -1, -1, 0, -1, 0, false, false);
        var uses = new UseState(0, 0, 0, 0, false, 0, 0, 0, 0, 0, 0, 0, -1, false, false, flags);
        var atDesk = work with
        {
            Nearby = [], Uses = uses, Cameras = new CameraConsole(station, false, 2, null),
            Walk = new(-13, -3, 100, 15, 2.1f, 12, 0, 350), X = -13, Y = -3
        };
        CameraImage[] images =
        [
            new("Admin corridor", [4], []), new("Reactor junction", [], [1]),
            new("MedBay corridor", [], []), new("Navigation junction", [], [])
        ];
        var open = atDesk with { Cameras = new CameraConsole(station, true, 2, images) };
        // Only the synthetic self-test runs this. The candidate checker feeds
        // the production serializer's output through the actual Python decoder.
        var reading = new { Moving = false, Current = new { Kind = "watch_cams", State = "interacting" } };
        Console.WriteLine("TEST-VIEW " + PrivateMatchClient.Project(work, [], null, null).GetRawText());
        Console.WriteLine("TEST-VIEW " + PrivateMatchClient.Project(atDesk, [], null, null).GetRawText());
        Console.WriteLine("TEST-VIEW " + PrivateMatchClient.Project(open, [], images, reading).GetRawText());
        bool Sees(MatchView v) => PrivateMatchClient.WatchingOwn(atDesk,v);
        Check(PrivateMatchClient.WatchReady(atDesk, atDesk) && Sees(open) && !Sees(atDesk) &&
            !PrivateMatchClient.WatchReady(atDesk, open) &&
            !PrivateMatchClient.WatchReady(atDesk, atDesk with { Bodies = [new(5, 4, -13, -3, true)] }) &&
            !Sees(open with { Cameras = open.Cameras! with { Desk = station with { Reachable = false } } }) &&
            !Sees(open with { Cameras = open.Cameras! with { Images = images[..3] } }) &&
            !Sees(open with { Cameras = open.Cameras! with { Images = [images[1], ..images[1..]] } }) &&
            !Sees(open with { Cameras = open.Cameras! with { Images = [images[0] with { Suits = [-1] }, ..images[1..]] } }),
            "Security requires own physical console and four confirmed distinct feeds");
        Check(!Sees(open with { Life = open.Life+1 }) && !Sees(open with { Actor = default }) &&
            !Sees(open with { Dead = true }) && !Sees(open with { InVent = true }) &&
            !Sees(open with { Cameras = open.Cameras! with { Release = 0 } }) &&
            !Sees(open with { Walk = open.Walk! with { Stable = 0 } }) &&
            !Sees(open with { Uses = uses with { Signals = flags with { Blocked = true } } }) &&
            !Sees(open with { Phase = (int)RoomPhase.Meeting }) &&
            !Sees(open with { Alarms = [new(14, [], -1, 0)] }) &&
            PrivateMatchClient.FollowGoal(4, atDesk, open) == null,
            "Security revocation, no inferred targets, no sight through Comms");
    }

    // Pause the actual Hazel parser while replaying a burst of small
    // EHR updates. No network or real game messages are involved.
    private static async Task LocalBurst(bool overflow)
    {
        var wire = new ReplayDatagrams(7, 4, "private-match");
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var held = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int pause = 0, count = 0;
        var hooks = new ClientTestHooks
        {
            BeforeDequeue = token =>
            {
                if (Volatile.Read(ref pause) == 0) return default;
                held.TrySetResult(true);
                return new ValueTask(release.Task.WaitAsync(token));
            }
        };
        var source = new UdpClientConnection(new IPEndPoint(IPAddress.Loopback, 1), new ReplayReaders(),
            wire, new ReplayClock(), DisabledHazelTransport.MatchIngress(), hooks);
        source.KeepAliveInterval = Timeout.Infinite;
        using var adapter = DisabledHazelTransport.CreateForMatchReplay(source);
        adapter.OnData = _ => Interlocked.Increment(ref count);
        try
        {
            await adapter.ConnectAsync([1]);
            Volatile.Write(ref pause, 1);
            wire.OfferBody(ReplayWire.PrivateRoomNotice());
            await held.Task.WaitAsync(TimeSpan.FromSeconds(3));
            // The parser may pause either just before or just after the
            // wake-up notice is dequeued. Wait for it to reach one side of
            // the barrier before filling all remaining slots.
            await Until(() => source.QueuedDatagrams + Volatile.Read(ref count) == 1,
                () => $"burst wake queued={source.QueuedDatagrams} parsed={count}");
            int ready = source.QueuedDatagrams;
            int admitted = Volatile.Read(ref count);
            for (int n = ready; n < TransportLimits.MatchQueueCapacity;)
            {
                int limit = Math.Min(TransportLimits.MatchQueueCapacity, n + 32);
                while (n < limit) { wire.OfferBody(ReplayWire.PrivateRoomNotice()); n++; }
                await Until(() => source.QueuedDatagrams == limit,
                    () => $"burst fill {source.QueuedDatagrams}/{limit} reason={source.Termination}");
            }
            Check(source.HighWaterDatagrams == 512 && source.HighWaterBytes <= 512 * 1206,
                "Local burst fits the fixed receiver budget");
            if (overflow)
            {
                wire.OfferBody(ReplayWire.PrivateRoomNotice());
                await Until(() => source.Termination == ClientTermination.InboundOverload);
                Check(adapter.PrivateReceiveFailure == "source-InboundOverload" && count == admitted,
                    "Excess burst ends the source with a local category, never a remote reason");
            }
            else
            {
                release.TrySetResult(true);
                await Until(() => Volatile.Read(ref count) == admitted + 512);
                Check(source.QueuedDatagrams == 0 && source.Termination == ClientTermination.None &&
                    adapter.PrivateReceiveFailure == null, "Buffered updates drain once with no loss");
            }
        }
        finally
        {
            release.TrySetResult(true);
            await adapter.StopAsync().WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    [SupportedOSPlatform("windows")]
    private static async Task AssistedRoom()
    {
        Check(!PrivateMatchClient.ReturnExpired(100000, 13, false) &&
            PrivateMatchClient.ReturnExpired(100001, 13, false) &&
            PrivateMatchClient.ReturnExpired(100001, 0, true),
            "A missing lobby or the first return gets no extra time");
        Check(!PrivateMatchClient.ReturnExpired(103500, 1, true) &&
            PrivateMatchClient.ReturnExpired(103501, 1, true) &&
            !PrivateMatchClient.ReturnExpired(145500, 13, true) &&
            PrivateMatchClient.ReturnExpired(145501, 13, true),
            "Only an open lobby admits the bounded wait for earlier guests");
        await LocalBurst(false);
        await LocalBurst(true);
        var floor = new LobbyPacing();
        int greetings = 0;
        Parallel.For(0, 14, i =>
        {
            if (floor.TryTake(1000, 0, "Test line " + i)) Interlocked.Increment(ref greetings);
        });
        Check(greetings == 1 && !floor.TryTake(4100, 0, "Too soon") && floor.TryTake(4200, 0, "Short reply"),
            "One public line per room interval");
        Check(!floor.TryTake(7700, 0, "Short reply") && floor.TryTake(7800, 1, "Different reply") &&
            !floor.TryTake(12000, 0, "Stale") && new LobbyPacing().TryTake(1000, 0, "Short reply"),
            "No duplicate line, stale round or cross-session cooldown");
        Check(PrivateMatchClient.LobbyText("What's your favorite task?") &&
            PrivateMatchClient.LobbyText(new string('x', 70)) && !PrivateMatchClient.LobbyText(new string('x', 71)) &&
            !PrivateMatchClient.LobbyText("/cmd mark") && !PrivateMatchClient.LobbyText("a\nb") &&
            !PrivateMatchClient.LobbyText("bad <color>") && !PrivateMatchClient.LobbyText("!chat") &&
            !PrivateMatchClient.LobbyText(""), "Only short, plain lobby messages");
        Check(PrivateMatchClient.RoleWords("What room did you leave?") &&
            PrivateMatchClient.RoleWords(new string('a', 70)) &&
            !PrivateMatchClient.RoleWords(new string('a', 71)) &&
            !PrivateMatchClient.RoleWords("") && !PrivateMatchClient.RoleWords("/cmd target 2") &&
            !PrivateMatchClient.RoleWords("Hi\nthere") && !PrivateMatchClient.RoleWords("Hello <tag>") &&
            !PrivateMatchClient.RoleWords("Hello, Blue!") && !PrivateMatchClient.RoleWords("Look /cmd chat"),
            "Ability speech fits one directed text argument and never supplies a command");
        var switches = new LightSwitchPacing();
        int writers = 0;
        Parallel.For(0, 14, _ =>
        {
            if (switches.TryTake(1000, 1010)) Interlocked.Increment(ref writers);
        });
        Check(writers == 1 && !switches.TryTake(1400, 1449) &&
            !switches.TryTake(1150, 1460) && !switches.TryTake(1461, 1460) &&
            switches.TryTake(1420, 1460) && new LightSwitchPacing().TryTake(1420, 1460),
            "One local lights input at a time with a fresh panel and separate group clocks");
        int pid = Environment.ProcessId;
        using var activeHost = System.Diagnostics.Process.GetProcessById(pid);
        _ = activeHost.SafeHandle;
        Check(!PrivateMatchClient.CleanHostExit(activeHost),
            "An active game never retires its roster on a missing heartbeat alone");
        Guid run = Guid.NewGuid();
        using var map = new SessionMap(run, pid, true);
        var clock = new ReplayClock();
        var wire = new ReplayDatagrams(7, 4, "private-room");
        var source = new UdpClientConnection(new IPEndPoint(IPAddress.Loopback, 1), new ReplayReaders(),
            wire, clock, new ClientIngressLimits(64, 1206));
        source.KeepAliveInterval = Timeout.Infinite;
        Dictionary<string, object?> capability = new();
        string state = "", reason = "";
        void Observe(string kind, int request, Dictionary<string, object?> fields)
        {
            if (kind == "movement_capability") capability = fields;
            if (kind == "participant_lifecycle")
            {
                state = (string)fields["state"]!;
                reason = fields["reason"]?.ToString() ?? "";
            }
        }
        Room RoomAt(RoomPhase phase) => new(Environment.TickCount64, pid, Room.WireVersion, 1, 10, 3, phase,
            phase == RoomPhase.Lobby ? 0u : 800u, phase == RoomPhase.Lobby ? 0 : 1,
            RoomMembers.From([1, 3, 7]), 1);
        Check(RoomMembers.From([7, 3, 1]) == RoomMembers.From([1, 3, 7]) &&
            RoomMembers.From([7, 3, 1]) != RoomMembers.From([1, 4, 7]) &&
            RoomMembers.From([1, 1, 7]) == default, "Equal-count roster replacement or duplicate refused");
        using (var reader = new SessionMap(run, pid, false))
        using (var block = System.IO.MemoryMappedFiles.MemoryMappedFile.OpenExisting(
            @"Local\EhrAiRoom6-" + pid + "-" + run.ToString("N")))
        using (var header = block.CreateViewAccessor(0, 16))
        {
            Check(reader.ReadOpeningRoom() == default, "empty room never grants admission");
            var closed = RoomAt(RoomPhase.Closed);
            map.Publish(closed);
            Check(reader.ReadOpeningRoom() == closed, "preserve explicit closed header at startup");
            header.Write(0, header.ReadInt64(0) + 1);
            Check(reader.ReadRoom() == default && reader.ReadOpeningRoom() == default,
                "persistent write in progress never reuses a previous header");
            var old = RoomAt(RoomPhase.Lobby) with { Tick = Environment.TickCount64 - 800 };
            map.Publish(old);
            Check(reader.ReadOpeningRoom() == old && !old.Valid(Environment.TickCount64, pid),
                "reject stale lobby after interrupted update");
            var ready = RoomAt(RoomPhase.Lobby);
            map.Publish(ready);
            Check(reader.ReadOpeningRoom() == ready, "fresh complete lobby readable on a new attachment");
            var modules = new MapModules(ready.Session, pid, [5, 6], [4], Guid.NewGuid(), Guid.Empty);
            var extended = ready with { Extensions = map.PublishModules(modules) };
            Check(map.PublishModules(modules) == extended.Extensions &&
                reader.ReadModules(extended) is { Client: [5, 6], Server: [4] } got &&
                got.Level == modules.Level && reader.ReadModules(ready) == null &&
                reader.ReadModules(extended with { Session = ready.Session + 1 }) == null &&
                reader.ReadModules(extended with { Pid = pid + 1 }) == null,
                "Local map registration stays bound to one live session and process");
            var wideAxes = modules with { Left = -500, Right = 500, Bottom = -500, Top = 500 };
            Check(wideAxes.ValidAxes && !wideAxes.StockAxes && modules.StockAxes &&
                !(wideAxes with { Left = float.NaN }).ValidAxes && !(wideAxes with { Top = 0 }).ValidAxes &&
                !(wideAxes with { Top = 501 }).ValidAxes && !modules.SameInstallation(wideAxes) &&
                !modules.SameInstallation(modules with { Submarine = true }) &&
                modules.SameInstallation(modules with { Level = Guid.NewGuid() }),
                "A change of selected map cannot change the guest coordinate system");
            var updated = modules with { Level = Guid.NewGuid() };
            var stamp = map.PublishModules(updated);
            Check(stamp != extended.Extensions && reader.ReadModules(extended) == null &&
                reader.ReadModules(extended with { Extensions = stamp })?.Level == updated.Level,
                "Changing the selected custom map invalidates old receipts");
        }
        var countdown = RoomAt(RoomPhase.Countdown) with { Ship = 0 };
        long welcome = 0;
        RoomMembers welcomeRoster = default;
        bool Pending(Room frame, long ms, bool complete = true) => PrivateMatchClient.WelcomePending(
            frame with { Tick = 1000 + ms }, complete, ref welcome, ref welcomeRoster);
        Check(Pending(countdown with { Phase = RoomPhase.Lobby }, 0) && Pending(countdown, 3499) &&
            !Pending(countdown, 3500) && Pending(countdown with { Phase = RoomPhase.Intro }, 3600),
            "Start during admission can finish the welcome only on a full lobby or countdown receipt");
        Check(Pending(countdown, 4000) && Pending(countdown, 6000, false) &&
            Pending(countdown, 7501) && Pending(countdown with { Members = RoomMembers.From([1, 3, 8]) }, 11001)
            && Pending(countdown, 12000) && !Pending(countdown, 15500),
            "A missing receipt or changed roster during countdown restarts the same welcome interval");
        bool Departing(Room prior) => prior.DepartingLobby(countdown.Tick + 31, pid,
            countdown.Session, countdown.Host, countdown.Capacity, countdown.Members);
        Check(Departing(countdown) && !Departing(countdown with { Ship = 4 }) &&
            !Departing(countdown with { Phase = RoomPhase.Lobby }) &&
            !Departing(countdown with { Host = 3 }) && !Departing(countdown with { Session = 2 }) &&
            !Departing(countdown with { Members = RoomMembers.From([1, 3, 8]) }) &&
            !Departing(countdown with { Tick = countdown.Tick - 250 }),
            "Only a recent exact roster can bridge the last countdown frame without a lobby manager");
        map.Publish(RoomAt(RoomPhase.Lobby));
        var actor = new IndependentParticipant(run.ToString("D"), Guid.NewGuid().ToString("D"), "bot",
            clock, () => DisabledHazelTransport.CreateForOfflineTests(source), LanAdmissionProfile.GameCode, Observe,
            (span, token) => { clock.Advance((int)span.TotalMilliseconds); return Task.Delay(span, token); },
            new LanAdmissionRequest("127.0.0.1",22023,true,true), pid);
        try
        {
            await Until(() =>
            {
                map.Publish(RoomAt(wire.ApplicationSends < 4 ? RoomPhase.Lobby : RoomPhase.Intro));
                return actor.Completion.IsCompleted || map.Requested(0).Ship == 800;
            });
            Check(wire.ReadySends == 0, "Ready withheld until host confirms own binding");
            await Until(() =>
            {
                map.Publish(RoomAt(RoomPhase.Intro));
                map.Publish(0, new Pose(map.Requested(0), Environment.TickCount64, 0, 0, 0, 0, 0, 0, 0));
                return actor.Completion.IsCompleted || wire.ReadySends == 1 && actor.Subject?.TaskAssignment != null;
            });
            var req = map.Requested(0);
            Check(req.Actor.Client == 7 && req.Actor.Control == 300 && req.Actor.Player == 4 &&
                req.Actor.Transform == 302 && req.Actor.Info == 100000 && req.Ship == 800 &&
                wire is { JoinSends: 1, SceneSends: 1, ReadySends: 1 },
                $"Private replay binding {state} {reason} after {wire.ApplicationSends} sends");
            using (var guest = new SessionMap(run, pid, false))
            {
                var room = RoomAt(RoomPhase.Playing);
                var page = new MatchView(room.Tick, room.Round, room.Ship, (int)room.Phase, room.Host,
                    req.Actor, 3, 1, 301, false, true, false, -1, "", 1, 0, 1, null, null,
                    [], [], [], [], [], null, null, false, -1, 0);
                var near = new Encounter(2, 410, 4, .4f, .5f, .85f, false, true, true);
                var work = page with
                {
                    Powers = new("Crewpostor", [], "Impostor", "Crewmate", true, false, false, false,
                        true, false, true, 1, 0, 1, false, false, false, "", [], "", null!),
                    Nearby = [near]
                };
                DeckChecks(work, map, guest);
                CameraChecks(work);
                Check(PrivateMatchClient.TaskNeighbour(page, page) && PrivateMatchClient.TaskNeighbour(work, work) &&
                    !PrivateMatchClient.TaskNeighbour(work with { Nearby = [] }, work) &&
                    !PrivateMatchClient.TaskNeighbour(work with { Nearby = [near with { Ally = true }] }, work) &&
                    !PrivateMatchClient.TaskNeighbour(work with { Nearby = [near with { Control = 501 }] }, work) &&
                    !PrivateMatchClient.TaskNeighbour(work with { Nearby = [near,
                        near with { Id = -1, Control = 0, Distance = .94f }] }, work),
                    "Crewpostor final panel binds one identified neighbour through completion");
                var upperScanner = new Station(1, 3, 0, .5f, 1, false, true);
                var lowerScanner = upperScanner with { Id = 0, Y = -3, Reachable = false };
                var crisis = new Crisis(3, [upperScanner, lowerScanner], 1, 6);
                var repairing = work with
                {
                    Alarms = [crisis], Walk = new(0, 1, 1, 7, 2, 12, 0, 300),
                    Uses = new(0, 0, 0, 0, false, 0, 0, 0, 0, 0, 0, 1, -1, false, false, null)
                };
                var paired = crisis with { System = 58, Keypad = true, OwnPanel = 1, Display = 60491 };
                Check(PrivateMatchClient.HandBudget(60) == 62000 &&
                    PrivateMatchClient.HandBudget(230) == 180000 &&
                    PrivateMatchClient.HandBudget(float.NaN) == 32000,
                    "stabilizer holds cover the public countdown with a bounded fallback");
                Check(PrivateMatchClient.OwnKeypad(paired, upperScanner) &&
                    PrivateMatchClient.OwnKeypad(paired with { System = 14, Display = 0 }, upperScanner) &&
                    !PrivateMatchClient.OwnKeypad(paired with { OwnPanel = -1 }, upperScanner) &&
                    !PrivateMatchClient.OwnKeypad(paired with { System = 3 }, upperScanner) &&
                    !PrivateMatchClient.OwnKeypad(paired with { Display = 123456 }, upperScanner) &&
                    !PrivateMatchClient.OwnKeypad(paired with { SolvedHere = 1 }, upperScanner) &&
                    !PrivateMatchClient.OwnKeypad(paired with { OwnPanel = 0 }, lowerScanner),
                    "only the selected guest at an open, unsolved keypad can enter a valid display");
                var shown = PrivateMatchClient.Project(repairing with { Alarms = [paired] }, [], null, null)
                    .GetProperty("alarms")[0];
                Check(shown.GetProperty("keypad").GetBoolean() && !shown.TryGetProperty("display", out _) &&
                    !shown.TryGetProperty("own_panel", out _), "keep local keypad digits out of planner and speech");
                bool Brake(MatchView next, MatchView previous, string kind = "roam") =>
                    PrivateMatchClient.NeedsDecision(next, previous, kind);
                Check(PrivateMatchClient.FollowGoal(near.Id, work,
                        work with { Nearby = [near with { X = 1.5f }] }) is { X: 1.5f } &&
                    PrivateMatchClient.FollowGoal(near.Id, work, page) == null &&
                    PrivateMatchClient.FollowGoal(near.Id, page, work) == null &&
                    PrivateMatchClient.FollowGoal(near.Id, work,
                        work with { Nearby = [near with { Visible = false }] }) == null &&
                    PrivateMatchClient.FollowGoal(near.Id, work,
                        work with { Nearby = [near with { Control = 412 }] }) == null,
                    "Follow updates require the same currently visible person");
                Check(PrivateMatchClient.RaceButton("kill", 2, 2) &&
                    !PrivateMatchClient.RaceButton("vanish", 2, 2) &&
                    PrivateMatchClient.RaceButton("vanish", 3, 3) &&
                    !PrivateMatchClient.RaceButton("vanish", 3, 5) &&
                    !PrivateMatchClient.RaceButton("kill", null, null) &&
                    !PrivateMatchClient.RaceButton("kill", 2, 0) &&
                    !PrivateMatchClient.RaceButton("double", 2, 2),
                    "target a displayed taser and reject stale, empty or switched race items");
                Check(PrivateMatchClient.MovingButton("HideAndSeek", "kill", 90, "roam") &&
                    PrivateMatchClient.MovingButton("Snowdown", "vanish", 100, "follow") &&
                    PrivateMatchClient.MovingButton("Deathrace", "vanish", 100, "roam") &&
                    !PrivateMatchClient.MovingButton("Deathrace", "vanish", 100, "follow") &&
                    !PrivateMatchClient.MovingButton("HideAndSeek", "kill", 151, "follow") &&
                    !PrivateMatchClient.MovingButton("Standard", "kill", 80, "follow") &&
                    PrivateMatchClient.MovingButton("Snowdown", "vanish", 50, "roam") &&
                    !PrivateMatchClient.MovingButton("SoloPVP", "kill", 75, "to_task") &&
                    !PrivateMatchClient.MovingButton("SoloPVP", "double", 50, "follow"),
                    "Running button is limited to current side-game routes");
                Check(PrivateMatchClient.Facing(1, 0, 2, .3f) &&
                    !PrivateMatchClient.Facing(1, 0, -2, 0) && !PrivateMatchClient.Facing(0, 1, 1, 0) &&
                    !PrivateMatchClient.Facing(1, 0, 4.1f, 0) && !PrivateMatchClient.Facing(0, 0, 2, 0),
                    "A running snowball is aimed in the actual direction of movement");
        var passing = new Encounter(2, 888, 1, -.6f, .1f, .62f, false, true, true);
        Check(PrivateMatchClient.ThrowLane(passing, 0, 0, 0, 0) &&
            !PrivateMatchClient.ThrowLane(passing with { X = -2f, Distance = 2f }, 0, 0, 1, 0) &&
            PrivateMatchClient.ThrowLane(passing with { X = -2f, Distance = 2f }, 0, 0, -1, 0) &&
            !PrivateMatchClient.ThrowLane(passing with { Visible = false }, 0, 0, -1, 0) &&
            !PrivateMatchClient.ThrowLane(passing with { Ally = true }, 0, 0, 0, 0) &&
            !PrivateMatchClient.ThrowLane(passing with { Targetable = false }, 0, 0, -1, 0),
            "Only a visible rival at contact range or in the current throw lane qualifies");
                var alert = repairing with { Alarms = [crisis with { Remaining = 4 }] };
                Check(Brake(repairing, work) && !Brake(alert, repairing) &&
                    !Brake(work, alert) && Brake(alert, work) &&
                    Brake(alert with { Alarms = [crisis with { System = 8 }] }, alert, "to_alarm"),
                    "A timer ticking on the same alarm does not interrupt every subsequent leg");
                var sight = work with { Bodies = [new BodyMarker(5, 4, .4f, 2, false)] };
                var doorway = sight with
                {
                    Field = new Playfield(room.Map, "Standard", room.Map == 0, [new(64, 1, "Storage", 0, 2, 1)]),
                    Bodies = [sight.Bodies[0] with { Place = 64 }],
                    Nearby = [near with { Place = 0 }]
                };
                Check(doorway.Valid(room, req.Actor, room.Tick) && sight.Valid(room, req.Actor, room.Tick) &&
                    !(doorway with { Nearby = [near with { Place = 64, Visible = false }] }).Valid(room, req.Actor, room.Tick) &&
                    !(doorway with { Nearby = [near with { Place = 0, Id = -1 }] }).Valid(room, req.Actor, room.Tick) &&
                    !(doorway with { Bodies = [sight.Bodies[0] with { Place = 65 }] }).Valid(room, req.Actor, room.Tick) &&
                    !(doorway with { Bodies = [sight.Bodies[0] with { Place = 120 }] }).Valid(room, req.Actor, room.Tick),
                    "Visible landmarks stay in the current layout and do not identify a masked visitor");
                var close = sight with { Bodies = [sight.Bodies[0] with { Reachable = true }] };
                Check(Brake(sight, work) && !Brake(sight, sight) && Brake(close, sight) &&
                    !Brake(close, close) && !Brake(close, sight, "to_body") && !Brake(close with { Dead = true }, work),
                    "A newly reachable report is distinct from an unchanged one");
                var attack = work with { Powers = work.Powers! with { Kill = true, Cooldown = 0 } };
                Check(Brake(attack, work) && !Brake(attack, attack) &&
                    Brake(attack, attack with { Nearby = [] }) &&
                    Brake(attack, attack with { Nearby = [near with { Control = 411 }] }) &&
                    !Brake(attack with { Nearby = [near with { Visible = false }] }, work) &&
                    !Brake(attack with { Nearby = [near with { Ally = true }] }, work) &&
                    !Brake(attack with { Powers = attack.Powers! with { Cooldown = 1 } }, work),
                    "A visible actionable target prompts a decision on entry and reacquisition");
                Check(PrivateMatchClient.OccupiedScanner(repairing) == 1 &&
                    PrivateMatchClient.OccupiedScanner(repairing with { Nearby = [] }) == -1 &&
                    PrivateMatchClient.OccupiedScanner(repairing with { Nearby = [near with { Visible = false }] }) == -1 &&
                    PrivateMatchClient.OccupiedScanner(repairing with { Nearby = [near with { X = 3 }] }) == -1 &&
                    PrivateMatchClient.OccupiedScanner(repairing with { Alarms = [crisis with { State = 0 }] }) == -1 &&
                    PrivateMatchClient.OccupiedScanner(repairing with { Nearby = [near, near with { Y = -3 }] }) == -1,
                    "One public hand and a visible visitor at exactly one scanner identify a likely occupied side");
                var held = repairing with { Tick = 1100, Revision = 5, Uses = repairing.Uses! with { ReactorHand = 1 } };
                var clue = PrivateMatchClient.ReactorClue.Observe(null, repairing with { Tick = 1000 }, 1050);
                Check(clue != null && clue.InUse(crisis, upperScanner) && !clue.InUse(crisis, lowerScanner) &&
                    !clue.InUse(crisis with { State = 0 }, upperScanner) &&
                    !clue.InUse(crisis with { System = 8 }, upperScanner),
                    "A visible Reactor hold retires only the route to that side, independent of array index");
                var across = repairing with { Tick = 6000, Nearby = [near with { Y = -3 }] };
                int Side(MatchView v) => PrivateMatchClient.ReactorClue.Observe(clue, v, v.Tick)?.Side ?? -1;
                Check(clue?.Side == 1 && PrivateMatchClient.OccupiedScanner(across) == 0 &&
                    Side(across) == 1 && Side(across with { Nearby = [] }) == 1 &&
                    Side(across with { Tick = 11000 }) == 0 && Side(held) == -1 &&
                    Side(across with { Alarms = [crisis with { State = 0 }] }) == -1,
                    "First likely hand stays put during the crossing, expires and resets on a public change");
                Check(Side(across with { Life = 2 }) == 0 && Side(across with { Round = 200 }) == 0 &&
                    Side(across with { Actor = req.Actor with { Owner = Guid.NewGuid() } }) == 0 &&
                    Side(across with { Dead = true }) == -1 && Side(across with { Ready = false }) == -1 &&
                    PrivateMatchClient.ReactorClue.Observe(clue, across, 6181) == null,
                    "No scanner estimate transfers between guests, lives, games or stale views");
                bool Kept(MatchView v) => PrivateMatchClient.SameReactorHold(repairing, v, upperScanner, 1000, 1140);
                Check(Kept(held) && PrivateMatchClient.OccupiedScanner(held) == -1 &&
                    !Kept(held with { Uses = repairing.Uses }) && !Kept(held with { Life = 2 }) &&
                    !Kept(held with { Actor = req.Actor with { Owner = Guid.NewGuid() } }) &&
                    !Kept(held with { Tick = 999 }) && !Kept(held with { Walk = null }) &&
                    !Kept(held with { Alarms = [] }) && !Kept(held with { Dead = true }) &&
                    !PrivateMatchClient.SameReactorHold(repairing, held with { Tick = 2375 }, upperScanner, 1000, 2400),
                    "Reactor observation resumes only for the same live owner and existing hand across a short gap");
                var winner = new Voter(2, 4, false, false, true, false);
                var ballot = new Debate(101, 1, 8, true, false, false, false, false, [winner]);
                var contest = work with { Phase = (int)RoomPhase.Meeting, Reported = 2, Meeting = ballot };
                {
                    var scanTask = new Duty(3, 12, 0, 1, 10, false, [], [], 1);
                    var resumed = repairing with
                    {
                        Tick = 2000, Life = 3, Tasks = [scanTask], Alarms = [], Revision = 35
                    };
                    var heldScan = new PrivateMatchClient.StationCleanup(req.Actor, room.Host, room.Round,
                        room.Ship, scanTask.Id, scanTask.Index, 900, true);
                    PrivateMatchClient.StationCleanup? outstanding = heldScan;
                    bool Waits(MatchView m) =>
                        PrivateMatchClient.StationCleanup.Take(ref outstanding, m, 2050) == null && outstanding == heldScan;
                    Check(Waits(resumed with { Phase = (int)RoomPhase.Meeting, Meeting = ballot }) &&
                        Waits(resumed with { Meeting = ballot }) && Waits(resumed with { Ready = false }) &&
                        Waits(resumed with { Tick = 900 }) && Waits(resumed with { Tick = 1869 }) &&
                        Waits(resumed with { Tick = 2051 }) && Waits(resumed with { Uses = null }) &&
                        Waits(resumed with { InVent = true }),
                        "Interrupted scan waits for a fresh playing observation after the meeting");
                    Check(PrivateMatchClient.StationCleanup.Take(ref outstanding, resumed, 2050) == heldScan &&
                        outstanding == null && PrivateMatchClient.StationCleanup.Take(ref outstanding, resumed, 2051) == null,
                        "Same guest releases its own scanner once without resuming task progress");
                    bool Discards(MatchView m)
                    {
                        PrivateMatchClient.StationCleanup? pendingScan = heldScan;
                        return PrivateMatchClient.StationCleanup.Take(ref pendingScan, m, 2050) == null &&
                            pendingScan == null && PrivateMatchClient.StationCleanup.Take(ref pendingScan, resumed, 2051) == null;
                    }
                    Check(Discards(resumed with { Host = room.Host + 1 }) &&
                        Discards(resumed with { Actor = req.Actor with { Owner = Guid.NewGuid() } }) &&
                        Discards(resumed with { Round = room.Round + 1 }) &&
                        Discards(resumed with { Ship = room.Ship + 1 }) &&
                        Discards(resumed with { Actor = req.Actor with { Player = req.Actor.Player + 1 } }),
                        "Scan ownership does not transfer between actors, ships, rounds or hosts");
                    Check(Discards(resumed with { Tasks = [] }) &&
                        Discards(resumed with { Tasks = [scanTask, scanTask] }) &&
                        Discards(resumed with { Tasks = [scanTask with { Use = 0 }] }) &&
                        Discards(resumed with { Tasks = [scanTask with { Use = 2 }] }) &&
                        Discards(resumed with { Tasks = [scanTask with { Type = 60 }] }) &&
                        Discards(resumed with { Tasks = [scanTask with { Done = true }] }) &&
                        Discards(resumed with { Tasks = [scanTask with { Index = 13 }] }) &&
                        Discards(resumed with { Tasks = [scanTask with { Id = 2 }] }),
                        "No cleanup on an open scanner, another user, ambiguous or changed duties");
                    var ventStation = new Station(4, 12, 9, 1, 1, false, false);
                    var ventTask = scanTask with { Type = 60, Stops = [ventStation], Sequence = [4] };
                    var rejoined = resumed with { Tasks = [ventTask] };
                    var heldVent = heldScan with { Visual = false, CleaningVent = 4 };
                    PrivateMatchClient.StationCleanup? cleaning = heldVent;
                    Check(PrivateMatchClient.StationCleanup.Take(ref cleaning, rejoined with
                        { Phase = (int)RoomPhase.Meeting, Meeting = ballot }, 2050) == null &&
                        PrivateMatchClient.StationCleanup.Take(ref cleaning, rejoined with { Tick = 1200 }, 2050) == null &&
                        cleaning == heldVent &&
                        PrivateMatchClient.StationCleanup.Take(ref cleaning, rejoined, 2050) == heldVent &&
                        PrivateMatchClient.StationCleanup.Take(ref cleaning, rejoined, 2051) == null,
                        "Interrupted cleaning waits and releases its own vent once from a fresh post-meeting view");
                    bool NoVent(MatchView m)
                    {
                        PrivateMatchClient.StationCleanup? pending = heldVent;
                        return PrivateMatchClient.StationCleanup.Take(ref pending, m, 2050) == null && pending == null;
                    }
                    Check(NoVent(resumed) && NoVent(rejoined with { Actor = req.Actor with { Owner = Guid.NewGuid() } }) &&
                        NoVent(rejoined with { Round = room.Round + 1 }) && NoVent(rejoined with { Ship = room.Ship + 1 }) &&
                        NoVent(rejoined with { Tasks = [ventTask, ventTask] }) &&
                        NoVent(rejoined with { Tasks = [ventTask with { Use = 0 }] }) &&
                        NoVent(rejoined with { Tasks = [ventTask with { Use = 2 }] }) &&
                        NoVent(rejoined with { Tasks = [ventTask with { Done = true }] }) &&
                        NoVent(rejoined with { Tasks = [ventTask with { Stops = [] }] }) &&
                        NoVent(rejoined with { Tasks = [ventTask with { Stops = [ventStation with { Id = 5 }] }] }),
                        "Changed owner, assignment, station or reservation never authorizes a cleaning release");
                }
                Check(PrivateMatchClient.AnotherReporter(work, contest) &&
                    !PrivateMatchClient.AnotherReporter(work, contest with { Reported = -1 }) &&
                    !PrivateMatchClient.AnotherReporter(work, contest with { Meeting = ballot with { Phase = 0 } }) &&
                    !PrivateMatchClient.AnotherReporter(work, contest with { Round = work.Round + 1 }) &&
                    !PrivateMatchClient.AnotherReporter(work, contest with { Reported = work.Actor.Player,
                        Meeting = ballot with { Players = [winner with { Id = work.Actor.Player }] } }) &&
                    !PrivateMatchClient.AnotherReporter(work, contest with {
                        Meeting = ballot with { Players = [winner, winner with { Id = 3 }] } }),
                    "A concurrent report retires only for a unique different reporter on the current public ballot");
                map.PublishMatch(0, page);
                var own = guest.ReadMatch(0)!;
                Check(own.Valid(room, req.Actor, room.Tick) && guest.ReadMatch(1) == null &&
                    !own.Valid(room, req.Actor with { Owner = Guid.NewGuid() }, room.Tick) &&
                    !own.Valid(room, req.Actor, room.Tick + 601), "Personal view binds guest, generation and freshness");
                var far = own with { X = 83, Y = -81 };
                Check(far.Valid(room, req.Actor, room.Tick) &&
                    !(far with { X = 500 }).Valid(room, req.Actor, room.Tick) &&
                    !(far with { Y = float.NaN }).Valid(room, req.Actor, room.Tick),
                    "A shifted scene fits the survey bounds while transport keeps its own axes");
                var picking = room with { Phase = RoomPhase.Meeting, Map = 6 };
                bool Selector(Room at, int sign = 4, long tick = 20, uint meeting = 10, bool result = false) =>
                    PrivateMatchClient.ResumedBoarding(at, meeting, req.Actor.Owner,
                        (10, 9, 3, room.Round, room.Ship, req.Actor.Owner), sign, result, 19, tick);
                Check(Selector(picking) && Selector(picking, tick: 19, result: true) &&
                    !Selector(picking, tick: 19) && !Selector(picking, sign: -4) && !Selector(picking, meeting: 11) &&
                    !Selector(picking with { Map = 7 }) && !Selector(picking with { Phase = RoomPhase.Intro }) &&
                    !Selector(picking with { Round = room.Round + 1 }) && !Selector(picking with { Ship = room.Ship + 1 }),
                    "Post-vote Submerged boarding requires a fresh matching passenger and a closed ballot");
                var pulse = new MotionSample(own.Revision, own.Life, 12, 65535, 6, 1, -2,
                    3f, .02f, 15, 0xcccc, 0);
                var lastSlot = SessionMap.Slots - 1;
                map.Publish(lastSlot, new Pose(req, room.Tick, 0, 0, 0, 0, 0, 0, 0, Motion: pulse));
                Check(guest.ReadPose(lastSlot).Motion == pulse && guest.ReadPose(1).Motion == default &&
                    guest.ReadMatch(0) == own && pulse.Matches(own) && !default(MotionSample).Matches(own) &&
                    !(pulse with { Revision = own.Revision - 1 }).Matches(own) &&
                    !(pulse with { Life = own.Life + 1 }).Matches(own) &&
                    !(pulse with { Queue = MotionSample.RefillWindow + 1 }).Matches(own) &&
                    !(pulse with { Speed = float.NaN }).Matches(own) && !(pulse with { Axes = -1 }).Matches(own),
                    "Only a bounded physics sweep tied to its own live page can extend a walk");
                var ticket = req with { Match = 1, Tick = room.Tick, ObserveUntil = room.Tick + 500 };
                var reading = new Pose(ticket, room.Tick, 0, 0, 0, 0, 0, 0, 0, Motion: pulse);
                bool Current(Pose observation, MatchView v, long delay = 0) =>
                    PrivateMatchClient.CurrentMotion(observation, room, v, pid, room.Tick + delay);
                Check(Current(reading, work) && !Current(reading, work, 73) &&
                    !Current(reading with { Request = ticket with { Match = 0 } }, work) &&
                    !Current(reading, work with { Actor = req.Actor with { Owner = Guid.NewGuid() } }) &&
                    !Current(reading, work with { Meeting = ballot }) && !Current(reading, work with { InVent = true }) &&
                    !Current(reading, work with { Ship = 801 }) && !Current(reading, work with { Round = 2 }),
                    "A movement refill requires its own current Playing registration and live observation");
                map.Publish(lastSlot, default);
                var stopped = work with { Revision = work.Revision + 1, Walk = null,
                    X = pulse.X, Y = pulse.Y, Waiting = new WaitingTail(pulse.Sequence, 2, pulse.X + .05f, pulse.Y) };
                map.PublishMatch(0, stopped);
                var received = guest.ReadMatch(0)!;
                var observed = reading with { Motion = pulse with { Revision = stopped.Revision, Queue = 2 } };
                Check(received.Waiting == stopped.Waiting && received.Walk == null && guest.ReadMatch(1) == null &&
                    Current(observed, received) && !Current(reading, received) && !Current(observed, received, 21),
                    "A stationary tail crosses just its own page without granting a walk or reviving a stale pose");
                map.PublishMatch(0, work with { Revision = stopped.Revision + 1 });
                Check(guest.ReadMatch(0)!.Waiting == null && !Current(observed, guest.ReadMatch(0)!),
                    "Another sample supersedes the pre-stop snapshot immediately");
                map.PublishMatch(0, null);
                Check(guest.ReadMatch(0) == null, "Withdrawal revokes a cached personal view");
            }
            void Sample(Registration request, float x = 0, int sequence = 2)
            {
                map.Publish(RoomAt(RoomPhase.Playing));
                map.Publish(0, new Pose(request, Environment.TickCount64, sequence, x, 0, 2, 2, 15, 300,
                    Tasks: new OwnTasks(2, 0x0100, 0, 0, 0)));
                actor.MovementCapability(1);
            }
            // First-use compilation of the independent deck checks may
            // outlive the registration. Only the actor can refresh it.
            await Until(() =>
            {
                var now = RoomAt(RoomPhase.Playing);
                map.Publish(now);
                var latest = map.Requested(0);
                return latest.Actor == req.Actor && latest.Valid(now, now.Tick) &&
                    now.Tick - latest.Tick < 150;
            }, () => "no fresh replay registration for the same guest");
            clock.Advance(110);
            Sample(map.Requested(0) with { Actor = req.Actor with { Client = 3 } });
            Check(capability["available"] is false, "Another identity cannot grant a step");
            Sample(map.Requested(0));
            Check(capability["available"] is true, "Settled independent pose opens an offer");
            Check(capability["routes"] is LocalSkeldRoute.RoomRoute[] routes && routes.Length == 1 &&
                routes[0].task_id == 0 && routes[0].room == "admin_door" && routes[0].points.Length > 1,
                "Matching task list routes only to the known card task");
            var markerPose = map.ReadPose(0) with { Marker = new TaskMarker(1, 1, 0, .75f, 1) };
            Check(LocalSkeldRoute.ForGuest(markerPose, actor.Subject?.TaskAssignment) is
                [{ marker: { below: true, radius: .75f } }], "Own visible marker supersedes the public waypoint");
            Check(LocalSkeldRoute.ForGuest(markerPose with { Tasks = new OwnTasks(2, 0x0180, 0, 0, 0) },
                actor.Subject?.TaskAssignment).Length == 0, "Completed task has no route");
            long Value(string key) => Convert.ToInt64(capability[key]);
            ParticipantMovementRequest Move(float dx) => new((string)capability["controller_instance_id"]!,
                Value("transport_epoch"), Value("session_epoch"), Value("round_sequence"),
                Value("subject_generation"), Value("ship_generation"), Value("observation_revision"),
                (string)capability["permission_epoch"]!, new(dx, 0, 100));
            var left = await actor.ProposeMovementAsync(Move(-1));
            Check(left["status"] is "refused" && wire.WalkSends == 0, "Block uncleared axis");
            map.Publish(RoomAt(RoomPhase.Meeting));
            var stale = await actor.ProposeMovementAsync(Move(1));
            Check(stale["status"] is "refused" && wire.WalkSends == 0, "Recheck meeting before invocation");
            Sample(map.Requested(0));
            var right = await actor.ProposeMovementAsync(Move(1));
            Check(right["status"] is "attempt_returned" && right["gameplay_effect_confirmed"] is false &&
                wire.WalkSends == 1, $"One permitted step {right["reason"]}");
            Sample(map.Requested(0));
            Check(capability["available"] is false, "No second stride without endpoint evidence");
            for (int i = 0; i < 8; ++i)
            {
                map.Publish(RoomAt(RoomPhase.Playing));
                await Task.Delay(40);
            }
            Sample(map.Requested(0), 0.17f, 18);
            Check(capability["available"] is false, "Drift blocks continuation");
            Sample(map.Requested(0), 0.2f, 18);
            Check(capability["available"] is true, "Confirmed endpoint permits a fresh offer");
        }
        finally { Check(await actor.StopAsync().WaitAsync(TimeSpan.FromSeconds(5)), "Private replay drains"); }
        Check(map.Requested(0) == default, "Retired request cleared");
        var timings = new HostFrameWindow();
        foreach (float elapsed in new[] { 0, -1, float.NaN, float.PositiveInfinity }) timings.Add(elapsed);
        Check(timings.Flush() == "frames=0", "Invalid or paused frames stay out of host timing");
        foreach (float elapsed in new[] { .0167f, .017f, .05f, .0501f, .4f }) timings.Add(elapsed);
        Check(timings.Flush() == "frames=5 sumUs=533800 maxUs=400000 over50=2 msBuckets=17:2,50:2,250:1" &&
            timings.Flush() == "frames=0", "Local frame buckets, sum, stalls and flush are independent of guest ticks");
        timings.Add(.1f);
        timings.Reset();
        Check(timings.Flush() == "frames=0", "Room shutdown resets frame samples");
        Check(Debate.Remaining(15, 120, 15, 1, 0) == 120 &&
            Debate.Remaining(15, 120, 16, 91, 1000) == 91 &&
            Debate.Remaining(0, 5, 4, 30, 100) == 1 &&
            Debate.Remaining(0, 10, 11, 60, 1000) == 0,
            "A stale discussion label cannot rush the vote or extend its configured deadline");
        Check(BallotClock.Supported(15, 120) && BallotClock.Supported(60, 240) &&
            !BallotClock.Supported(0, 0) && !BallotClock.Supported(16, 290) &&
            !BallotClock.Supported(-1, 20) && !BallotClock.Supported(0, int.MaxValue),
            "Only finite ordinary meetings can have a second session");
        Check(!BallotClock.Due(15, 120, 60, .02f) && !BallotClock.Due(15, 120, 134, .02f) &&
            BallotClock.Due(15, 120, 134.99f, .02f) && !BallotClock.Due(0, 0, 80, .5f) &&
            !BallotClock.Due(0, 60, float.NaN, .25f), "The ordinary timer runs its full course");
        var period = new BallotClock();
        Check(!period.Begin(8, 2, 1000, true) && period.Phase(8, 2) == 0, "No meeting, no timer");
        period.Reset(8);
        Check(period.Phase(8, 2) == 1 && !period.Begin(8, 2, 1000, false) &&
            !period.Begin(8, 1, 1000, true) && !period.Begin(9, 2, 1000, true) &&
            !period.Begin(8, 4, 1000, true) && period.Begin(8, 3, 1000, true),
            "Only pending guests can start the ballot while native voting is open");
        Check(period.Phase(8, 2) == 2 && period.Phase(8, 3) == 2 && period.Phase(8, 4) == 0 &&
            period.Remaining(1000) == 75 && period.Remaining(75000) == 1 &&
            period.Remaining(76000) == 0 && period.Remaining(200000) == 0 &&
            !period.Begin(8, 2, 200000, true), "One deadline cannot restart, even after a long frame");
        Check(period.VotingElapsed(15, 120, 1000) == 60 && period.VotingElapsed(15, 120, 76000) == 135 &&
            period.VotingElapsed(0, 5, 1000) is > 0 and < 1 && period.VotingElapsed(0, 5, 75000) == 4 &&
            period.VotingElapsed(0, 5, 76000) == 5, "Native expiry works for both short and long clocks");
        period.Reset(9);
        Check(period.Phase(8, 2) == 0 && period.Phase(9, 2) == 1 && !period.Started,
            "A rematch starts with the original discussion");
        var open = new Debate(1, 2, 76, true, true, true, false, false, [], BallotPhase: 1);
        var quiet = open with { BallotPhase = 2, SecondsLeft = 75 };
        Check(open.OpenChat && !open.OpenBallot && quiet.OpenBallot && !quiet.OpenChat &&
            !(quiet with { OwnVote = true }).OpenBallot && !(quiet with { CanVote = false }).OpenBallot &&
            (open with { BallotPhase = 0 }).OpenBallot, "Legal meeting actions in all three clock modes");
        var launch = RoomAt(RoomPhase.Lobby) with { Phase = RoomPhase.Countdown };
        Registration Guest(int client) => new(launch.Tick, new Identity(Guid.NewGuid(), client, client, 1, 2, 3),
            launch.Host, launch.Ship, launch.Round, Match: 1);
        var first = Guest(3);
        var other = Guest(7);
        Check(BallotClock.LocalSeats(launch, [first, other]) && !BallotClock.LocalSeats(launch, [first]) &&
            !BallotClock.LocalSeats(launch, [first, Guest(4)]) && !BallotClock.LocalSeats(launch, [first, first]) &&
            !BallotClock.LocalSeats(launch, [first, other with { Tick = launch.Tick - 501 }]) &&
            !BallotClock.LocalSeats(launch, [first, other with { Match = 2 }]) &&
            !BallotClock.LocalSeats(launch with { Phase = RoomPhase.Lobby }, [first, other]),
            "Quiet vote requires a current all-local guest roster at countdown");
        var clearance = new WalkSurface(0, 0, 5, 10, 2, 7, 0, 160, Lengths: 0x6231);
        var byConsole = new WalkSurface(0, 0, 65534, 7, 2.5f, 7, 0, 180, Lengths: 0x05cc, Approach: 0x5000);
        var station = new LocalSkeldRoute.Place(-.04f, 1.01f, 1);
        var panelPoint = new Station(0, 1, 0, 0, 1, true, false, Landing: new(.3f, -.4f));
        var center = LocalSkeldRoute.Place.At(panelPoint);
        Check(PrivateMatchClient.TaskDestination(panelPoint, true) == new LocalSkeldRoute.Place(.3f, -.4f, .115f)
            && PrivateMatchClient.TaskDestination(panelPoint, false) == new LocalSkeldRoute.Place(.3f, -.4f, .23f),
            "Use a measured task approach for walking and ghost routes");
        Check(PrivateMatchClient.TaskDestination(panelPoint with { Landing = null }, true) == center &&
            PrivateMatchClient.TaskDestination(panelPoint with { Landing = new(0, .3f) }, true) == center &&
            PrivateMatchClient.TaskDestination(panelPoint with { Landing = new(0, -2) }, true) == center &&
            PrivateMatchClient.TaskDestination(panelPoint with { Landing = new(float.NaN, 0) }, true) == center,
            "Ignore absent, out of range or wrong-side task approaches");
        var reach = ConsoleLanding.LowerEdge(-2.03f, 7.3636f, .6f);
        Check(reach != null && reach.Y is > 6.765f and < 6.7652f && Math.Abs(reach.X + 2.03f) < .0008f &&
              Math.Abs((Math.Round((reach.Y + 50d) * 65535 / 100) / 65535d * 100 - 50) - reach.Y) < .00001 &&
              ConsoleLanding.LowerEdge(float.NaN, 7, .6f) == null &&
              ConsoleLanding.LowerEdge(0, -48, 3) == null, "Sweep to an actual transmittable stock panel position");
        var brig = new Station(0, 40, -2.03f, 7.3636f, .6f, false, false, Lip: reach);
        var brigFeet = byConsole with { X = -2.02f, Y = 6.66f, Axes = 6, Lengths = 1217, Approach = 0x9000 };
        Check(PrivateMatchClient.PanelSpan(brigFeet, brig) == 20 &&
              PrivateMatchClient.PanelSpan(brigFeet with { Y = 6.71f }, brig) == 10 &&
              PrivateMatchClient.PanelSpan(brigFeet with { X = -1.82f }, brig) == 0 &&
              PrivateMatchClient.PanelSpan(brigFeet with { Y = 6.77f }, brig) == 0 &&
              PrivateMatchClient.PanelSpan(brigFeet with { Parked = true, Queue = 2 }, brig) == 0 &&
              PrivateMatchClient.PanelSpan(brigFeet with { Restricted = new(-1, 1, 0, 1) }, brig) == 0 &&
              PrivateMatchClient.PanelSpan(brigFeet with { Separating = 8 }, brig) == 0 &&
              PrivateMatchClient.PanelSpan(brigFeet, brig with { Lip = null }) == 0 &&
              PrivateMatchClient.PanelSpan(brigFeet, brig with { Lip = new(-2.03f, 6.76f) }) == 0 &&
              PrivateMatchClient.PanelSpan(brigFeet, brig with { Lip = new(float.NaN, 6.7676f) }) == 0 &&
              PrivateMatchClient.PanelSpan(brigFeet, brig with { Reachable = true }) == 0,
              "The last fraction of a Brig download needs a swept stop inside actual range");
        var recess = new DeckGrid(32, 16, .25f, -3.875f, 4.875f);
        byte[] recessFloor = new byte[recess.Cells / 8];
        int mouth = recess.Cell(-1.875f, 6.625f);
        for (int i = mouth; i <= mouth + 12; ++i) recessFloor[i / 8] |= (byte)(1 << (i % 8));
        var underPanel = brigFeet with { X = -2.0302124f, Y = 6.765087f, Lengths = 1472, Approach = 9,
            Grid = recess, Floor = Convert.ToBase64String(recessFloor) };
        var finished = brig with { Reachable = true, Lip = null };
        var exitGoal = new LocalSkeldRoute.Place(1.125f, 6.625f, .15f);
        Check(LocalSkeldRoute.Path(underPanel.X, underPanel.Y, exitGoal, underPanel.Floor, false,
                  [], layout: recess).Count == 0 &&
              PrivateMatchClient.RejoinFloor(underPanel, [], new(), finished) == (StepHeading.Down, 1) &&
              LocalSkeldRoute.Path(underPanel.X, underPanel.Y - .1f, exitGoal, underPanel.Floor, false,
                  [], layout: recess).Count > 0, "Back away from a recessed panel before routing to the next console");
        Check(PrivateMatchClient.RejoinFloor(underPanel, [], new()) == null &&
              PrivateMatchClient.RejoinFloor(underPanel with { Axes = 2, Lengths = 192 }, [], new(), finished) == null &&
              PrivateMatchClient.RejoinFloor(underPanel, [mouth], new(), finished) == null &&
              PrivateMatchClient.RejoinFloor(underPanel, [mouth - 1], new(), finished) == null &&
              PrivateMatchClient.RejoinFloor(underPanel with { Queue = 3 }, [], new(), finished) == null &&
              PrivateMatchClient.RejoinFloor(underPanel, [], new(), finished with { X = -1.97f }) == null,
              "Only the just-visited panel, a clear step and a connected aisle allow a retreat");
        Check(PrivateMatchClient.ConsoleApproach(byConsole, station) == (StepHeading.Up, 5) &&
            PrivateMatchClient.ConsoleApproach(byConsole with { Approach = 0 }, station) == null &&
            PrivateMatchClient.ConsoleApproach(byConsole with { Approach = 0xf000 }, station) == null &&
            PrivateMatchClient.ConsoleApproach(byConsole with { Queue = 3 }, station) == null &&
            PrivateMatchClient.ConsoleApproach(byConsole with { Separating = 8 }, station) == null &&
            PrivateMatchClient.ConsoleApproach(byConsole with { Lengths = 0x15cc }, station) == null &&
            PrivateMatchClient.ConsoleApproach(byConsole with { Restricted = new(-1, 1, 0, 1) }, station) == null &&
            PrivateMatchClient.ConsoleApproach(byConsole, station with { Y = 1.06f }) == null &&
            PrivateMatchClient.ConsoleApproach(byConsole, station with { Y = .98f }) == null,
            "A final substep needs a clear path and must actually bridge the gap to a console");
        var final = new PrivateMatchClient.Stride(2, byConsole, StepHeading.Up, 5, 0);
        Check(final.Samples == 7 && final.Correct(5) && final.Error(byConsole) > .04f &&
            final.Error(byConsole with { Y = .05f }) < .001f, "Measure the smaller endpoint using an isolated stride");
        float dt30 = 1f / 30;
        Check(PrivateMatchClient.BeginDistance(12, 2.5f, dt30) == 6 &&
            PrivateMatchClient.BeginDistance(3, 2.5f, dt30) == 3 &&
            PrivateMatchClient.BeginDistance(1, 2.5f, dt30) == 0 &&
            PrivateMatchClient.BeginDistance(12, .05f, dt30) == 0 &&
            PrivateMatchClient.BeginDistance(12, float.NaN, dt30) == 0, "Bound the startup queue and fall back for tiny corrections");
        var rolling = new PrivateMatchClient.Stride(1, clearance with { Speed = 2.5f, FixedSeconds = dt30,
            Sequence = 65534 }, StepHeading.Right, 60, 250, 8);
        var moving = new MotionSample(2, 1, 6, 6, 6, .2f, 0, 2.5f, dt30, 15, 0xcccc, 0);
        Check(WaitingTail.AtRest(625, 5, 0, .001f, .003f) &&
            WaitingTail.AtRest(890, 2, .0001f, 0, .004f) &&
            !WaitingTail.AtRest(624, 5, 0, 0, 0) &&
            !WaitingTail.AtRest(900, 5, .0002f, 0, 0) &&
            !WaitingTail.AtRest(900, 5, 0, .01f, 0) &&
            !WaitingTail.AtRest(900, 5, 0, 0, .005f) &&
            !WaitingTail.AtRest(900, 2, 0, 0, float.NaN) &&
            !WaitingTail.AtRest(900, 1, 0, 0, 0) &&
            !WaitingTail.AtRest(900, 8, 0, 0, 0),
            "Every buffered point must already be under stationary feet");
        var parked = rolling.From with { Queue = 5, Parked = true };
        Check(PrivateMatchClient.RestartFits(parked, 10) &&
            PrivateMatchClient.RestartFits(parked with { Queue = 7 }, 3) &&
            !PrivateMatchClient.RestartFits(parked with { Parked = false }, 10) &&
            !PrivateMatchClient.RestartFits(parked with { Stable = 5 }, 10) &&
            !PrivateMatchClient.RestartFits(parked with { DurationMs = 149 }, 10) &&
            !PrivateMatchClient.RestartFits(parked with { Queue = 1 }, 10) &&
            !PrivateMatchClient.RestartFits(parked with { Queue = 8 }, 10) &&
            !PrivateMatchClient.RestartFits(parked with { Speed = .01f }, 10) &&
            !PrivateMatchClient.RestartFits(parked with { Queue = 7, FixedSeconds = .05f }, 10) &&
            !PrivateMatchClient.RestartFits(parked, 11), "No restart without fresh space and a bounded step");
        var restart = new PrivateMatchClient.Stride(1, parked, StepHeading.Up, 10, 250);
        Check(restart.Samples == 2 && restart.Correct(0) && !restart.Correct(1) &&
            Math.Abs(restart.EndY - .1f) < .00001f, "Account for only the new movement across sequence rollover");
        var emptying = moving with { Queue = 2, X = .52f };
        var tail = new WaitingTail(6, 2, .599f, -.001f);
        int Fill(MotionSample pose, WaitingTail end, long at = 980) =>
            PrivateMatchClient.RestFill(rolling, pose, end, at);
        Check(Fill(emptying, tail) == 6 &&
            Fill(moving, tail with { Count = 6 }) == 2 &&
            Fill(moving with { Queue = 7 }, tail with { Count = 7 }) == 1,
            "A stalled playback buffer can only be topped up with copies of its own last point");
        Check(Fill(emptying, tail, 949) == 0 && Fill(emptying, tail, 2151) == 0 &&
            Fill(emptying with { X = .2f }, tail) == 0 &&
            Fill(emptying with { Queue = 3 }, tail) == 0 &&
            Fill(emptying with { Sequence = 7 }, tail with { Sequence = 7 }) == 0 &&
            Fill(emptying, tail with { Sequence = 5 }) == 0 &&
            Fill(emptying, tail with { X = .58f }) == 0 &&
            Fill(emptying, tail with { Y = float.NaN }) == 0 &&
            Fill(emptying with { FixedSeconds = .02f }, tail) == 0 &&
            Fill(emptying with { Speed = 0 }, tail) == 0 &&
            Fill(emptying with { X = float.NaN }, tail) == 0,
            "Reject stale, changing, foreign or implausible stop acknowledgments");
        var coasted = rolling with { RestSamples = 6 };
        Check(rolling.Correct(6) && !coasted.Correct(6) && coasted.Correct(12) &&
            PrivateMatchClient.RestFill(coasted, emptying, tail, 1080) == 0 &&
            PrivateMatchClient.RestFill(coasted, emptying with { Sequence = 12 },
                tail with { Sequence = 12 }, 1680) == 0,
            "One stop packet only and no arrival on the pre-stop sequence, even through wraparound");
        var atTable = rolling.From with { Axes = 0, Lengths = 0x20, Separating = 2 };
        var spawn = atTable with { Grid = DeckGrid.Original, Floor = "sample" };
        var away = new LocalSkeldRoute.Place(-10, 0);
        Check(PrivateMatchClient.ContactExit(spawn, away, [], new()) == (StepHeading.Right, 2) &&
              PrivateMatchClient.ContactExit(spawn with { Separating = 3, Lengths = 0x22 }, away,
                  [], new()) == (StepHeading.Left, 2),
            "A surveyed outward step can go around a spawn obstacle even when the goal is behind it");
        Check(PrivateMatchClient.ContactExit(spawn with { Restricted = new(-1, 1, 0, 1) }, away, [], new()) == null &&
              PrivateMatchClient.ContactExit(spawn with { Floor = "" }, away, [], new()) == null &&
              PrivateMatchClient.ContactExit(spawn with { Stable = 2 }, away, [], new()) == null &&
              PrivateMatchClient.ContactExit(spawn with { Separating = 1 }, away, [], new()) == null &&
              PrivateMatchClient.ContactExit(spawn with { Lengths = 0x30, Axes = 2 }, away, [], new()) == null &&
              PrivateMatchClient.ContactExit(spawn with { Lengths = 0, Axes = 2 }, away, [], new()) == null,
            "A missing, restricted, moving or overlong contact cast cannot grant a step");
        var visited = new Queue<(float X, float Y)>();
        visited.Enqueue((.2f, 0));
        Check(PrivateMatchClient.ContactExit(spawn, away, [DeckGrid.Original.Cell(.2f, 0)], new()) == null &&
              PrivateMatchClient.ContactExit(spawn, away, [], visited) == null &&
              PrivateMatchClient.ContactExit(spawn with { X = DeckGrid.Original.X(167) }, away, [], new()) == null,
            "Contact recovery cannot go outside the ship survey or bounce to a prior obstacle");
        var aisle = rolling.From with { Axes = 15, Lengths = 0xcccc, Floor = "sample" };
        var paused = aisle with { Stable = 13, DurationMs = 330 };
        Check(PrivateMatchClient.SameWall(aisle, paused) &&
              !PrivateMatchClient.SameWall(aisle, aisle) &&
              !PrivateMatchClient.SameWall(aisle, paused with { X = .04f }) &&
              !PrivateMatchClient.SameWall(aisle, paused with { DurationMs = 305 }) &&
              !PrivateMatchClient.SameWall(aisle, paused with { Lengths = 0xccca }) &&
              !PrivateMatchClient.SameWall(aisle, paused with { Separating = 1 }) &&
              !PrivateMatchClient.SameWall(aisle, paused with { Queue = 2 }) &&
              !PrivateMatchClient.SameWall(aisle, paused with { Restricted = new(-1, 1, 0, 1) }),
              "Only independent and consistent wall views can speed up replanning");
        foreach (var (side, ax, ay) in new[] { (StepHeading.Left, -1, 0), (StepHeading.Right, 1, 0),
            (StepHeading.Down, 0, -1), (StepHeading.Up, 0, 1) })
        {
            var turn = new LocalSkeldRoute.Place(ax * .11f + ay * .10f, ay * .11f + ax * .10f, .14f);
            var onward = new LocalSkeldRoute.Place(turn.X + ax, turn.Y + ay);
            Check(!turn.Near(0, 0) && turn.Near(ax * .2f, ay * .2f) &&
                  PrivateMatchClient.CornerExit(aisle, turn, onward) == side &&
                  PrivateMatchClient.CornerExit(aisle, turn, turn) == null &&
                  PrivateMatchClient.CornerExit(aisle, turn with { Below = true }, onward) == null &&
                  PrivateMatchClient.CornerExit(aisle, turn, new(2, 2)) == null &&
                  PrivateMatchClient.CornerExit(aisle with { Lengths = 0x1111 }, turn, onward) == null &&
                  PrivateMatchClient.CornerExit(atTable, turn, onward) == null,
                  "A rolling exit must reach the surveyed corner inside the current clearance");
        }
        int Outward(WalkSurface feet, int n = 2) => PrivateMatchClient.Opening(feet, StepHeading.Right, n);
        Check(Outward(atTable) == 2 && Outward(atTable, 1) == 0 && Outward(atTable, 3) == 0 &&
            Outward(atTable with { Restricted = new(-1, 1, 0, 1) }) == 0 &&
            Outward(atTable with { Stable = 1 }) == 0 && Outward(atTable with { Lengths = 0x10 }) == 0 &&
            Outward(atTable with { Axes = 2, Lengths = 0x30 }) == 0,
            "Never lengthen or infer an outward contact step");
        var leaving = new PrivateMatchClient.Stride(1, atTable, StepHeading.Right, 20, 250, 7);
        var beyond = moving with { Sequence = 5, Queue = 4, X = .085f, FreeRadius = .03f };
        int ClearOfTable(MotionSample m) => PrivateMatchClient.Extension(leaving, m, 2, 0, out _);
        Check(leaving.LeavingContact && !(leaving with { LastFrame = 6 }).LeavingContact &&
            ClearOfTable(beyond) == 30 && ClearOfTable(beyond with { X = .059f }) == 0 &&
            ClearOfTable(beyond with { Separating = 1 }) == 0 && ClearOfTable(beyond with { FreeRadius = 0 }) == 0 &&
            ClearOfTable(beyond with { Sequence = 4 }) == 0 && ClearOfTable(beyond with { Axes = 0, Lengths = 0x20 }) == 0,
            "A table departure rolls on only after live clearance, progress and a new forward sweep");
        int Extend(MotionSample m, float goal = 3) => PrivateMatchClient.Extension(rolling, m, goal, 0, out _);
        Check(Extend(moving) == 30 && Extend(moving, .71f) == 10 && Extend(moving, .59f) == 0 &&
            Extend(moving with { Lengths = 0xcc4c }) == 0 && Extend(moving with { Lengths = 0xcc6c }) is 10 or 20 &&
            Extend(moving with { Separating = 2 }) == 0, "Include unplayed distance in the current sweep, respect the destination");
        Check(Extend(moving with { Queue = 7 }) == 23 && Extend(moving with { Queue = 7 }, .71f) == 10 &&
            Extend(moving with { Queue = 7, X = 0 }) == 0 && Extend(moving with { Queue = 7, Lengths = 0xcc4c }) == 0,
            "One frame earlier, shorten the refill but still require progress and full forward clearance");
        var precise = rolling with { Hundredths = 83, LastFrame = 6, LastTravel = .2f, StreamSamples = 11 };
        var resampled = moving with { Queue = 7, Sequence = 9, X = .43f, Frame = 9 };
        Check(precise.Correct(9) && precise.ReportTenths == 8 && precise.Error(clearance with { X = .83f }) < .001f &&
            precise.Error(clearance with { X = .80f }) > .02f &&
            PrivateMatchClient.Extension(precise, resampled, 3, 0, out _) == 23 &&
            PrivateMatchClient.Extension(precise, resampled with { Lengths = 0xcc6c }, 3, 0, out _) is 10 or 20,
            "An early refill keeps its precise endpoint across a sequence wrap and stays inside the next sweep");
        int Pace(float speed, float dt) => PrivateMatchClient.Extension(
            rolling with { From = rolling.From with { Speed = speed, FixedSeconds = dt } },
            moving with { Queue = 7, Speed = speed, FixedSeconds = dt }, 3, 0, out _);
        Check(Pace(3.125f, dt30) == 30 && Pace(3f, dt30) == 23 && Pace(2.5f, dt30) == 23 && Pace(2.2f, dt30) == 20 && Pace(1.9f, dt30) == 15 &&
            Pace(1.3f, dt30) == 10 && Pace(.9f, dt30) == 0 && Pace(3, .06f) == 0,
            "Shrink the packet or stop when speed and time limits cannot carry three ordinary samples");
        Check(final.Approach && !precise.Approach && (rolling with { StreamSamples = 0, Hundredths = 23 }).Samples == 0 &&
            (final with { Hundredths = 1 }).Samples == 0, "Fractional refills cannot be used as isolated steps");
        Check(Extend(moving with { Queue = 0, X = .6f }) == 0 &&
            Extend(moving with { Queue = 1, X = .6f }) == 0 &&
            Extend(moving with { Queue = 2, X = .53f }) > 0,
            "A fresh settled step is needed to restart a drained route");
        var edge = moving with { Queue = 2 };
        Check(!PrivateMatchClient.PlayingBack(edge, -1) &&
            PrivateMatchClient.PlayingBack(edge, 32) && !PrivateMatchClient.PlayingBack(edge, 34) &&
            PrivateMatchClient.PlayingBack(edge with { Queue = 3 }, 50) &&
            !PrivateMatchClient.PlayingBack(edge with { Queue = 3 }, 67) &&
            !PrivateMatchClient.PlayingBack(moving, 73) &&
            !PrivateMatchClient.PlayingBack(moving with { FixedSeconds = float.NaN }, 10),
            "Do not append short turns after the remaining playback window has elapsed");
        Check(Extend(moving with { X = 0 }) == 0 && Extend(moving with { Y = .03f }) == 0 &&
            Extend(moving with { Sequence = 5 }) == 0 && Extend(moving with { Speed = 2 }) == 0 &&
            Extend(moving with { Queue = 8 }) == 0 && Extend(moving with { X = .63f }) == 0 &&
            Extend(moving with { Frame = 0 }) == 0 && Extend(moving with { FixedSeconds = .02f }) == 0,
            "Refuse stationary, off-course, old, overshot, unacknowledged or changed movement");
        var advanced = rolling with { LastFrame = 6, LastTravel = .2f, Hundredths = 90, StreamSamples = 12 };
        int Again(MotionSample m) => PrivateMatchClient.Extension(advanced, m, 3, 0, out _);
        Check(advanced.Correct(10) && !advanced.Correct(6) &&
            Again(moving with { Sequence = 10, Frame = 7 }) == 0 &&
            Again(moving with { Sequence = 10, X = .55f }) == 0 &&
            Again(moving with { Sequence = 10, X = .55f, Frame = 7 }) == 30,
            "Each packet needs new forward progress even across sequence wrap");
        var bend = moving with { FreeRadius = .7f };
        var crossing = new LocalSkeldRoute.Place(1.24f, 0, .14f, OpenTurn: 1);
        var onwardFloor = new LocalSkeldRoute.Place(1.24f, 2, .14f);
        var broad = bend with { FreeRadius = .90f };
        PrivateMatchClient.Stride? Slant(MotionSample pose) =>
            PrivateMatchClient.BeginDiagonal(rolling, pose, crossing, onwardFloor, 300)?.Next;
        var slant = Slant(broad)!;
        Check(slant is { Across: StepHeading.Up, Diagonals: 1 } &&
            Math.Abs(slant.EndX - .81213f) < .0001f && Math.Abs(slant.EndY - .21213f) < .0001f &&
            slant.ReportTenths == 9 && slant.Correct(10) &&
            PrivateMatchClient.Extension(slant, broad, 1, 1, out _) == 0,
            "A two-key turn has a measured origin, a true distance and no one-axis extension");
        Check(Slant(broad with { FreeRadius = .48f }) == null && Slant(broad with { Separating = 1 }) == null &&
              Slant(broad with { Axes = 2, Lengths = 0x40 }) == null && Slant(broad with { Queue = 8 }) == null &&
              Slant(broad with { Sequence = 5 }) == null && Slant(broad with { FreeRadius = float.NaN }) == null &&
              PrivateMatchClient.BeginDiagonal(rolling, broad, crossing with { OpenTurn = .5f }, onwardFloor, 300) == null &&
              PrivateMatchClient.BeginDiagonal(rolling, broad, crossing, onwardFloor with { X = 1.4f }, 300) == null &&
              PrivateMatchClient.BeginDiagonal(rolling, broad, crossing, onwardFloor with { Y = .96f }, 300) == null,
            "A short aisle, occupied square, stale sample or wrong exit prevents a diagonal");
        var following = broad with { Frame = 7, Sequence = 10, X = .55f };
        PrivateMatchClient.Stride? Diagonal(PrivateMatchClient.Stride leg, MotionSample pose) =>
            PrivateMatchClient.ContinueDiagonal(leg, pose, onwardFloor, 320)?.Next;
        var acrossFloor = Diagonal(slant!, following)!;
        Check(acrossFloor is { Hundredths: 60, Diagonals: 1 } && acrossFloor.Correct(14) &&
              Diagonal(slant!, following with { FreeRadius = .26f }) == null &&
              Diagonal(slant!, following with { Y = .12f }) == null &&
              Diagonal(slant!, following with { Frame = 6 }) == null &&
              Diagonal(slant!, following with { FixedSeconds = .02f }) == null &&
              Diagonal(slant!, following with { Sequence = 9 }) == null &&
              Diagonal(slant!, following with { Separating = 2 }) == null &&
              Diagonal(slant!, following with { Axes = -1 }) == null &&
              Diagonal(slant!, following with { X = .2f }) == null,
            "A diagonal needs new progress, clearance of queued points and matching speed on every sample");
        var mid = following with { Frame = 8, Sequence = 14, X = .81f, Y = .21f };
        var aligned = Diagonal(acrossFloor!, mid)!;
        var enteringLine = mid with { Frame = 9, Sequence = 18, X = 1.06f, Y = .46f };
        var upright = Diagonal(aligned, enteringLine)!;
        Check(aligned is { Hundredths: 90 } && Diagonal(acrossFloor!, mid with { X = .89f }) == null &&
              Diagonal(acrossFloor!, mid with { Speed = 3 }) == null &&
              upright is { Heading: StepHeading.Up, Across: 0, FromDiagonal: true, Diagonals: 1 } &&
              Math.Abs(upright.EndX - 1.2364f) < .0002f && Math.Abs(upright.EndY - .9364f) < .0002f &&
              upright.Correct(22) && upright.ReportTenths == 18,
            "A true diagonal can flow onto its next straight with a single charge to the travel budget");
        var comingOut = enteringLine with { Frame = 10, Sequence = 22, X = 1.15f, Y = .55f };
        int FinishSlope(MotionSample pose) => PrivateMatchClient.Extension(upright!, pose, 1.24f, 2, out _);
        Check(FinishSlope(comingOut) == 30 && FinishSlope(comingOut with { X = 1.1f }) == 0 &&
            FinishSlope(comingOut with { FreeRadius = .2f }) == 0 &&
            FinishSlope(comingOut with { X = upright!.EndX, Y = .82f, FreeRadius = 0 }) == 30,
            "An unplayed diagonal still needs matching feet and an unobstructed disk before the next straight");
        int Turn(MotionSample m, StepHeading h = StepHeading.Up) =>
            PrivateMatchClient.Extension(rolling, m, .6f, 2, out _, h);
        Check(PrivateMatchClient.Toward(rolling, .61f, 1) == StepHeading.Up &&
            PrivateMatchClient.Toward(rolling, 1, 2) == StepHeading.Right &&
            Turn(bend) == 30 && Turn(moving) == 0 && Turn(bend with { FreeRadius = .39f }) == 0 &&
            Turn(bend with { Queue = 7 }) == 23 && Turn(moving with { Queue = 7 }) == 0 &&
            Turn(bend with { FreeRadius = .95f }) == 0 && Turn(bend with { FreeRadius = float.NaN }) == 0 &&
            Turn(bend with { Separating = 8 }) == 0 && Turn(bend, StepHeading.Left) == 0,
            "Turn only in an observed free disk, without reversing or cutting a corner");
        int Curve(MotionSample m, float x = .79f, float y = 2) =>
            PrivateMatchClient.Bend(rolling, m, x, y, out _, out _);
        Check(Curve(bend) == 30 && Curve(bend with { Queue = 7 }) == 23 &&
            Curve(bend with { FreeRadius = .43f }) == 0 && Curve(moving) == 0 &&
            Curve(bend with { Lengths = 0xcc4c }) == 0 && Curve(bend with { Separating = 8 }) == 0 &&
            Curve(bend with { Sequence = 5 }) == 0 && Curve(bend with { X = 0 }) == 0 &&
            Curve(bend, .58f) == 0 && Curve(bend, .79f, .2f) == 0 && Curve(bend, .79f, -2) == 30 &&
            Curve(bend with { Speed = 2.9f }) == 0 && Curve(bend with { Queue = 8 }) == 0,
            "A bend needs fresh progress, two clear arms, a whole free disk and enough playback time");
        var arc = PrivateMatchClient.Turned(rolling, bend, StepHeading.Up, 30, .2f, 300, 4, true);
        var incoming = bend with { X = .48f, Sequence = 10, Frame = 7, Queue = 5 };
        int AfterCurve(MotionSample sample, StepHeading h = StepHeading.Up) =>
            PrivateMatchClient.Extension(arc, sample, 2, 2, out _, h);
        Check(arc.Correct(10) && arc.ReportTenths == 9 && arc.Bends == 1 &&
            Math.Abs(arc.EndX - .79f) < .0001f && Math.Abs(arc.EndY - .19f) < .0001f &&
            AfterCurve(incoming) == 30 && AfterCurve(incoming, StepHeading.Right) == 0 &&
            AfterCurve(incoming with { X = .73435f, Y = .05565f }) == 30 &&
            AfterCurve(incoming with { X = .69f, Y = .1f }) == 0 &&
            AfterCurve(incoming with { X = .70f, Y = .05f, FreeRadius = .05f }) == 0 &&
            AfterCurve(incoming with { X = .79f, Y = .19f, FreeRadius = 0 }) == 30,
            "Measure the curved entry, never count a guessed shortcut or a turn twice");
        Check(PrivateMatchClient.LobbyRest(0, 0) == 3200 &&
              PrivateMatchClient.LobbyRest(1, 1) == 16800 &&
              PrivateMatchClient.LobbyRest(0, .8) < PrivateMatchClient.LobbyRest(1, .8),
              "Lobby rest varies by guest, preserving the minimum delay");
        int Stroll(PrivateMatchClient.Stride step, MotionSample view, float x, float y, StepHeading expected)
        {
            int amount = PrivateMatchClient.LobbyExtension(step, view, x, y, out var result, out _);
            return result == expected ? amount : -1;
        }
        Check(Stroll(rolling, bend, .79f, 1, StepHeading.Up) == 30 &&
              Stroll(rolling, bend, .79f, -1, StepHeading.Down) == 30 &&
              Stroll(rolling, bend, 1.2f, 0, StepHeading.Right) == 30 &&
              Stroll(rolling, moving, .79f, 1, StepHeading.Right) == 20 &&
              Stroll(rolling, bend with { Frame = 0 }, .79f, 1, StepHeading.Right) == 0 &&
              Stroll(rolling, bend with { Queue = 9 }, .79f, 1, StepHeading.Right) == 0 &&
              Stroll(rolling, bend with { Sequence = 5 }, .79f, 1, StepHeading.Right) == 0 &&
              Stroll(arc, incoming, 2, 2, StepHeading.Up) == 30,
              "A lobby stroll can curve in clear space and stays straight with no free disk");
        var corner = new PrivateMatchClient.Stride(1, rolling.From with { X = .6f },
            StepHeading.Up, 30, 300, 12, -.4f, 6, StepHeading.Right, 60);
        int Exit(MotionSample m, StepHeading h = StepHeading.Up) =>
            PrivateMatchClient.Extension(corner, m, 2, 2, out _, h);
        var approach = bend with { Sequence = 10, Frame = 11, X = .5f };
        Check(Exit(approach) == 30 && Exit(approach, StepHeading.Right) == 0 &&
            Exit(approach with { X = .2f }) == 0 && Exit(approach with { X = .7f }) == 0 &&
            Exit(approach with { Y = .23f }) == 0 && Exit(approach with { FreeRadius = .18f }) == 0 &&
            Exit(approach with { X = .6f, Y = .22f, FreeRadius = 0 }) == 30,
            "Cross the incoming arm once before turning again, then resume ordinary straight sweeps");
        Check(clearance.Clear(1) == 1 && clearance.Clear(2) == 3 && clearance.Clear(4) == 2 &&
            clearance.Clear(8) == 6, "Short clearances are independent of full ones");
        Check(clearance.Clear(3) == 0 && (clearance with { Axes = 0 }).Clear(8) == 0 &&
            (clearance with { Lengths = 0xf231 }).Clear(8) == 0, "Deny invalid or inconsistent footprint data");
        Check((clearance with { Lengths = 0xc231 }).Clear(8) == 12 &&
            (clearance with { Lengths = 0xd231 }).Clear(8) == 0, "Only swept straight sections extend to 1.2");
        Check(PrivateMatchClient.DepartureLimit(0, 12) == 3 && PrivateMatchClient.DepartureLimit(1, 8) == 6 &&
            PrivateMatchClient.DepartureLimit(2, 12) == 12 && PrivateMatchClient.DepartureLimit(0, 1) == 1 &&
            PrivateMatchClient.DepartureLimit(2, 0) == 0, "Departures never exceed clearance");
        PrivateMatchClient.Stride Leg(int t, float speed, float dt = .02f) =>
            new(1, clearance with { Sequence = 65534, Speed = speed, FixedSeconds = dt }, StepHeading.Up, t * 10, 0);
        Check(Leg(1, 3).Samples == 7 && Leg(1, 3).Correct(5) && !Leg(1, 3).Correct(3) &&
            Leg(1, 6).Samples == 7 && Leg(2, 3).Samples == 7 && Leg(1, .6f).Samples >= 11 &&
            Leg(12, 3).Samples == 22 && Leg(12, 3).Correct(20) && !Leg(12, 3).Correct(22) &&
            !Leg(12, 3).Correct(14) && !Leg(12, .6f).Correct(65534) && Leg(13, 4).Samples == 0 &&
            Leg(12, 2, .06f).Samples == 0 && Leg(1, float.NaN).Samples == 0,
            "Match walk respects speed, tail, range and time bounds");
        Check(Enumerable.Range(1, 12).All(t => new[] { .5f, 1.5f, 2.75f, 4f, 9f }.All(speed =>
        {
            int count = Leg(t, speed).Samples;
            return count == 0 || count is >= 7 and <= 25 &&
                (.1 * t / (count - 1)) + .0019 < speed * .02;
        })), "Per-frame motion never outruns the observed actor");
        Check(FloorGrid.SameFootprint(0, -.3f, .3f, 6, .001f, -.3f, .301f, 6) &&
            !FloorGrid.SameFootprint(0, -.3f, .3f, 6, 0, -.25f, .3f, 6) &&
            !FloorGrid.SameFootprint(0, -.3f, .3f, 6, 0, -.3f, .37f, 6) &&
            !FloorGrid.SameFootprint(0, -.3f, .3f, 6, 0, -.3f, .3f, 2) &&
            !FloorGrid.SameFootprint(0, -.3f, .3f, 6, float.NaN, -.3f, .3f, 6),
            "An intro survey with a different collision footprint must be rebuilt before use");
        var chart = Enumerable.Repeat((byte)255, FloorGrid.Cells / 8).ToArray();
        var freeRun = LocalSkeldRoute.Path(-3, -3, new(2, 2), Convert.ToBase64String(chart), false, []);
        var openFloor = Convert.ToBase64String(chart);
        var acrossFirst = LocalSkeldRoute.Path(-3, -3, new(2, 2), openFloor, false, [], horizontalFirst: true);
        var alongFirst = LocalSkeldRoute.Path(-3, -3, new(2, 2), openFloor, false, [], horizontalFirst: false);
        Check(acrossFirst[0].Y == -3 && alongFirst[0].X == -3 && !acrossFirst.SequenceEqual(alongFirst) &&
              acrossFirst.Count == freeRun.Count && alongFirst.Count == freeRun.Count &&
              acrossFirst.Last() == alongFirst.Last() && alongFirst.Last() == freeRun.Last() &&
              acrossFirst.SequenceEqual(LocalSkeldRoute.Path(-3, -3, new(2, 2), openFloor, false, [], horizontalFirst: true)),
            "Separate horizontal and vertical starts keep the same open-floor destination and number of bends");
        var roomCenter = new LocalSkeldRoute.Place(2, 2, .72f);
        var approachLane = LocalSkeldRoute.Path(-1, -1, roomCenter, openFloor, false, [], horizontalFirst: true);
        var stop = approachLane[^2];
        var atStop = new Encounter(-1, 0, -1, stop.X, stop.Y, stop.Gap(-1, -1), false, false, true);
        List<LocalSkeldRoute.Place> Join(Encounter who, bool spread = true) =>
            LocalSkeldRoute.Path(-1, -1, roomCenter, openFloor, false, [], visible: [who], horizontalFirst: true,
                spreadOut: spread);
        var alternateStop = Join(atStop);
        Check(alternateStop.Count <= approachLane.Count && alternateStop[^1] == roomCenter &&
              roomCenter.Near(alternateStop[^2].X, alternateStop[^2].Y) &&
              stop.Gap(alternateStop[^2].X, alternateStop[^2].Y) >= .45f,
            "Two guests walking into an open room can finish apart without adding a corner");
        Check(Join(atStop, false).SequenceEqual(approachLane) &&
              Join(atStop with { Visible = false }).SequenceEqual(approachLane) &&
              Join(atStop with { Distance = 6f }).SequenceEqual(approachLane) &&
              Join(atStop with { X = float.NaN }).SequenceEqual(approachLane),
            "Room spacing is opt-in and uses only a nearby guest actually in sight");
        var bendRoom = freeRun.FirstOrDefault(p => p.OpenTurn > 0);
        Check(bendRoom.OpenTurn >= .5f && freeRun.Last().OpenTurn == 0 &&
              LocalSkeldRoute.Path(-3, -3, new(2, 2), "", false, []).All(p => p.OpenTurn == 0),
            "Only surveyed intermediate turns across wide floor offer an optional diagonal");
        for (int y = -8; y <= 8; ++y)
        {
            int cell = FloorGrid.Cell(0, y / 4f);
            chart[cell / 8] &= (byte)~(1 << cell % 8);
        }
        var around = LocalSkeldRoute.Path(-2, 0, new(2, 0), Convert.ToBase64String(chart), false, []);
        Check(around.Any(p => Math.Abs(p.Y) > 2) && around.Last().X == 2,
            "A planned walk around a wall still ends at the intended console");
        var lane = around.First(p => Math.Abs(p.Y) > 2);
        var person = new Encounter(-1, 0, -1, lane.X, lane.Y, lane.Gap(-2, 0), false, false, true);
        var floorText = Convert.ToBase64String(chart);
        var spaced = LocalSkeldRoute.Path(-2, 0, new(2, 0), floorText, false, [], visible: [person]);
        Check(spaced.Any(p => p.Y * lane.Y < -4) && spaced.Last() == around.Last() &&
            spaced.Count == around.Count && around.SequenceEqual(LocalSkeldRoute.Path(-2, 0,
                new(2, 0), floorText, false, [], visible: [person with { Visible = false }])),
            "Only a visible passerby changes a tie between two aisles, without a new turn or goal");
        var hall = new byte[FloorGrid.Cells / 8];
        for (int x = -8; x <= 8; ++x)
        {
            int cell = FloorGrid.Cell(x / 4f, 0);
            hall[cell / 8] |= (byte)(1 << cell % 8);
        }
        var narrow = LocalSkeldRoute.Path(-2, 0, new(2, 0), Convert.ToBase64String(hall), false, [],
            visible: [person with { X = 0, Y = 0, Distance = 2 }]);
        var hallEnd = new LocalSkeldRoute.Place(2, 0, .72f);
        var oneLane = LocalSkeldRoute.Path(-2, 0, hallEnd, Convert.ToBase64String(hall), false, []);
        var waiting = person with { X = oneLane[^2].X, Y = 0, Distance = oneLane[^2].X + 2 };
        Check(oneLane.SequenceEqual(LocalSkeldRoute.Path(-2, 0, hallEnd, Convert.ToBase64String(hall), false,
                  [], visible: [waiting], spreadOut: true)) &&
              LocalSkeldRoute.Path(-2, 0, hallEnd, Convert.ToBase64String(hall), true, [],
                  visible: [waiting], spreadOut: true).SequenceEqual(new[] { hallEnd }),
            "Keep the original path in a single lane and leave ghost travel alone");
        Check(narrow.Count == 2 && narrow.All(p => p.Y == 0) && narrow.Last() == around.Last(),
            "Someone standing in the only doorway cannot block, redirect or cancel an ordinary walk");
        Check(new[] { true, false }.All(axis =>
              LocalSkeldRoute.Path(-2, 0, new(2, 0), Convert.ToBase64String(hall), false, [],
                  horizontalFirst: axis).SequenceEqual(narrow) &&
              LocalSkeldRoute.Path(-2, 0, new(2, 0), floorText, false, [], visible: [person],
                  horizontalFirst: axis).Any(p => p.Y * lane.Y < -4)),
            "A visible player or the only open corridor outweighs the preferred starting direction");
        Check(Enumerable.Range(1, 25).All(x => LocalSkeldRoute.Area(x) != null) &&
            LocalSkeldRoute.Area(26) == null, "Patrol and device goals are bounded");
        // Measure on a simulated clock. This cannot
        // establish that a native console is reachable or accepts a completion.
        static long PanelTime(int type, int stage, int speed, int seed)
        {
            var panel = new SkeldMinigame(type, stage, 3, 100, new Random(seed), speed);
            for (long now = panel.Opened; now <= panel.Deadline; now += 125)
            {
                var result = panel.Tick(now);
                if (result == SkeldMinigame.Stage.Solved && panel.Inputs > 0) return now - panel.Opened;
                if (result == SkeldMinigame.Stage.Invalid) break;
            }
            throw new InvalidOperationException($"Local panel {type} stage {stage} at tempo {speed} did not accept its inputs.");
        }
        int subPanels = 0;
        foreach (int id in Enumerable.Range(128, 24).Where(i => i != 138))
        {
            var assignment = new Duty(0, 4, id, 3, 1, false, [], [], Map: 6, Submerged: true);
            for (int i = 0; i < DeckStations.Stages(assignment); ++i)
                if (DeckPuzzle.Handles(id) && PanelTime(id, i, 135, 773 + id) > 1600) ++subPanels;
        }
        foreach (int shots in new[] { 6, 20, 24, int.MaxValue })
        {
            var charges = new DeckPuzzle(136, 0, new Random(987), shots);
            int required = shots == int.MaxValue ? 20 : shots;
            int used = 1;
            while (used < 25 && !charges.Apply(charges.Choose(), 450)) ++used;
            Check(used == required, "One depth charge input per assigned shot with bounded fallback");
        }
        Check(subPanels == 33 && !DeckPuzzle.Handles(138) && !DeckPuzzle.Handles(152),
            "23 Submerged activities and 33 stages exclude the oxygen emergency");
        int panels = 0;
        foreach (int type in new[] { 0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,18,19,20,21,60 })
        {
            int count = type == 2 ? 4 : type is 7 or 8 or 9 or 10 or 11 or 14 ? 2 : 1;
            for (int i = 0; i < count; ++i)
            {
                for (int seed = 100 + type + i; seed < 116 + type + i; ++seed)
                {
                    long fast = PanelTime(type, i, 90, seed);
                    long slow = PanelTime(type, i, 135, seed);
                    if (type is 0 or 16 or 19 or 20 ? fast != slow : fast < 1600 || slow <= fast)
                        throw new InvalidOperationException($"Unexpected task pace for {type} stage {i}.");
                }
                ++panels;
            }
        }
        Check(panels == 31, "19 Skeld task families and three interactive repair panels");
        Check(PanelTime(5, 0, 100, 7) >= 3300 && PanelTime(12, 0, 100, 8) >= 4800 &&
              PanelTime(0, 0, 100, 9) == 10000, "Card and wire input pacing preserves fixed device time");
        var board = new SkeldStations.Board();
        var owner = Guid.NewGuid();
        byte[] list = [4, 9];
        var task = new Duty(0, 4, 12, 3, 1, false, [], [0, 1, 2]);
        Check(board.Bind(owner, 1, list, 100) && !board.Assigned(task, 100) &&
            board.Assigned(task, 101) && !board.Assigned(task with { Index = 9 }, 102),
            "Task binding waits for a later matching personal view");
        board.For(task).Stage = 2;
        Check(!board.Bind(owner, 1, list, 105) && board.For(task).Stage == 2 &&
            board.Bind(owner, 1, [4], 110) && board.For(task).Stage == 0,
            "New task list cancels progress even at a reused station");
        board.Submit(task);
        board.Confirm(task with { Done = true });
        Check(board.For(task).Submitted && board.Bind(owner, 1, [4], 115) && !board.For(task).Submitted,
            "Only fresh assignment allows another confirmed task");
        board.Submit(task);
        Check(board.Bind(owner, 1, [4, 2], 120) && board.For(task).Submitted &&
            board.Bind(owner, 2, [4], 125) && !board.For(task).Submitted,
            "Unanswered submission stays fenced across task changes until the next round");
        var lobby = RoomAt(RoomPhase.Lobby);
        bool AcceptNotice(Room sample) =>
            PrivateMatchClient.LocalNoticeValid(sample, lobby.Tick, pid, lobby.Host, lobby.Session);
        Check(AcceptNotice(lobby) && !AcceptNotice(lobby with { Tick = lobby.Tick - 251 }) &&
            !AcceptNotice(lobby with { Pid = pid + 1 }) && !AcceptNotice(lobby with { Host = lobby.Host + 1 }) &&
            !AcceptNotice(lobby with { Session = lobby.Session + 1 }) && !AcceptNotice(lobby with { Ship = 800 }) &&
            !AcceptNotice(lobby with { Phase = RoomPhase.Countdown }),
            "Only this live Local lobby can validate a code refresh while joining");
        map.Publish(lobby);
        var replay = new ReplayDatagrams(7, 4, "private-match");
        var summary = ReplayWire.PrivateSummary(7);
        byte[] root = [1, 0, 0, .. summary];
        Check(summary.Length == 1170 && OwnedInbound.CopyPrivate(root, 3, 0, summary.Length,
            DeliveryKind.Reliable).Length == 1170, "EHR post-round summary fits the Local receiver");
        static bool Invalid(Action copy)
        {
            try { copy(); return false; }
            catch (ArgumentException) { return true; }
        }
        var profile = DisabledHazelTransport.MatchIngress();
        Check(profile.MaximumDatagramBytes == TransportLimits.MaxPrivateDatagramBytes &&
            profile.MaximumDatagramBytes == 1206 && new ClientIngressLimits().Capacity == 64 &&
            profile.Capacity == TransportLimits.MatchQueueCapacity && profile.Capacity == 512,
            "Only the Local match queue accepts longer bursts at unchanged packet size");
        int cap = profile.MaximumDatagramBytes;
        var batch = new byte[cap];
        Check(OwnedInbound.CopyPrivate(batch, 3, 0, cap-3, DeliveryKind.Reliable).Length == cap-3 &&
            OwnedInbound.CopyPrivate(batch, 1, 0, cap-1, DeliveryKind.Unreliable).Length == cap-1,
            "Both delivery types accept a complete Local batch up to the exact cap");
        var test = new byte[new ClientIngressLimits().MaximumDatagramBytes];
        var result = OwnedInbound.CopyPrivate(test, 3, 0, 1203, DeliveryKind.Reliable);
        test[3] = 42;
        Check(result.Length == 1203 && result.CopyBody()[0] == 0 &&
            OwnedInbound.CopyPrivate(test, 1, 0, 1205, DeliveryKind.Unreliable).Length == 1205,
            "Private receive accounts for each header and never borrows a callback buffer");
        Check(Invalid(() => OwnedInbound.CopyPrivate(new byte[cap+1], 3, 0, cap-2, DeliveryKind.Reliable)) &&
            Invalid(() => OwnedInbound.CopyPrivate(new byte[cap+1], 1, 0, cap, DeliveryKind.Unreliable)) &&
            Invalid(() => OwnedInbound.CopyPrivate(test, 3, 0, 1203, DeliveryKind.Unreliable)) &&
            Invalid(() => OwnedInbound.CopyPrivate(test, 1, 0, 1205, DeliveryKind.Reliable)) &&
            Invalid(() => OwnedInbound.CopyPrivate(test, 3, 0, 1202, DeliveryKind.Reliable)) &&
            Invalid(() => OwnedInbound.CopyPrivate(test, 3, 0, 1204, DeliveryKind.Reliable)) &&
            Invalid(() => OwnedInbound.CopyPrivate(test, 3, 1, 1203, DeliveryKind.Reliable)) &&
            Invalid(() => OwnedInbound.CopyPrivate(new byte[3], 3, 0, 0, DeliveryKind.Reliable)) &&
            Invalid(() => new OwnedInbound(new byte[1101], DeliveryKind.Unreliable)) &&
            Invalid(() => new OwnedInbound(summary, DeliveryKind.Reliable)),
            "Reject over-limit, empty, partial and mismatched readers without expanding probe limits");
        var transport = new UdpClientConnection(new IPEndPoint(IPAddress.Loopback, 1), new ReplayReaders(),
            replay, new ReplayClock(), profile);
        transport.KeepAliveInterval = Timeout.Infinite;
        var guestMatch = new PrivateMatchClient(run, pid, 0, new("127.0.0.1", 22023, true, true),
            _ => DisabledHazelTransport.CreateForMatchReplay(transport), _ => true);
        try
        {
            guestMatch.Pause(false);
            bool launched = false;
            bool asked = false;
            long firstComplete = 0, announced = 0;
            Dictionary<string, object?> frame = new();
            // Admission requires 3.5 seconds of continuous observations.
            // A contested sample may restart that interval. Let the client
            // enforce its normal admission timeout, with one extra second
            // for observing the result. The chat check has its own clock.
            Room PublishLobby()
            {
                var room = RoomAt(launched ? RoomPhase.Intro : RoomPhase.Lobby);
                if (replay.ApplicationSends >= 5 && firstComplete == 0) firstComplete = room.Tick;
                map.Publish(room);
                // The heartbeat may renew the registration between
                // publishing the room and acknowledging the guest. The
                // sample must follow the request, never predate it.
                if (replay.ApplicationSends >= 3 && map.Requested(0) is { Match: 1 } application)
                    map.Publish(0, new Pose(application, Environment.TickCount64,
                        replay.ApplicationSends < 5 ? -2 : 0, 0, 0, 0, launched ? 0 : Pose.TalkInLobby, 0, 0,
                        Motion: replay.LobbyChatSends == 1 && !launched
                            ? default(MotionSample) with { Revision = Pose.LineTag(ReplayWire.VoiceFixture), Life = 1 }
                            : default));
                frame = guestMatch.Inspect("bot");
                return room;
            }
            await Until(() =>
            {
                var room = PublishLobby();
                if (frame["status"] is not "lobby") return guestMatch.Completion.IsCompleted;
                Check(replay.ApplicationSends == 5 && firstComplete > 0 && room.Tick - firstComplete >= 3480,
                    "A stable, complete lobby outlasts the three-second EHR welcome before another admission");
                announced = room.Tick;
                replay.OfferBody(ReplayWire.PrivateRoomNotice());
                return true;
            }, () => $"Waiting for lobby binding {frame["status"]} {frame["fault"]}, writes {replay.ApplicationSends}.",
                timeoutMs: PrivateMatchClient.AdmissionTimeoutMs + 1000);
            Check(announced != 0 && frame["owned"] is true, "The refresh follows a confirmed participant");
            await Until(() =>
            {
                var room = PublishLobby();
                if (!launched && frame["status"] is "lobby")
                {
                    if (room.Tick - announced < 175) return false;
                    if (!asked)
                    {
                        if (frame["permission"] is not string grant) return false;
                        Check(frame["lobby_voice"] != null && frame["view"] == null &&
                            guestMatch.Propose("bot", grant, "lobby_chat", -1, 0, "/bad")["result"] is "expired" &&
                            guestMatch.Propose("bot", grant, "lobby_chat", -1, 0, ReplayWire.VoiceFixture)["result"] is "expired",
                            "A lobby grant is single-use even when a command is rejected");
                        var badDraft = guestMatch.Inspect("bot");
                        Check(badDraft["permission"] is string dirty &&
                            guestMatch.Propose("bot", dirty, "lobby_typing", -1, 0, "hello")["result"] is "expired",
                            "A local typing pause never carries a message");
                        var draft = guestMatch.Inspect("bot");
                        Check(draft["permission"] is string writing &&
                            guestMatch.Propose("bot", writing, "lobby_typing", -1, 0, "")["result"] is "queued" &&
                            guestMatch.Propose("bot", writing, "lobby_chat", -1, 0, ReplayWire.VoiceFixture)["result"] is "expired" &&
                            replay.ApplicationSends == 5, "Typing consumes only a local grant and sends nothing");
                        var fresh = guestMatch.Inspect("bot");
                        Check(fresh["permission"] is string ticket && ticket != grant &&
                            guestMatch.Propose("bot", ticket, "lobby_chat", -1, 0, ReplayWire.VoiceFixture)["result"] is "queued",
                            "A fresh grant queues ordinary lobby text");
                        asked = true;
                        return false;
                    }
                    if (replay.LobbyChatSends == 0 || frame["permission"] == null) return false;
                    Check(replay.LobbyChatSends == 1 && replay.ApplicationSends == 6 &&
                        replay.JoinSends == 1 && replay.SceneSends == 1 &&
                        guestMatch.BoundFor(room) && frame["generation"] is 1,
                        "One text receipt with no rejoin, promotion or repeated appearance");
                    launched = true;
                    replay.OfferBody(summary);
                    replay.OfferBody(summary);
                    replay.OfferBody(ReplayWire.PrivateFrame(ReplayWire.Start()));
                    replay.OfferBody(ReplayWire.PrivateFrame(ReplayWire.Ship(false)));
                }
                return guestMatch.Completion.IsCompleted || replay.ReadySends == 1 && frame["owned"] is true;
            }, () => $"Match binding {frame["status"]} {frame["fault"]}, writes {replay.ApplicationSends}, " +
                $"owned {frame["owned"]}, chat queued {asked}, chat sends {replay.LobbyChatSends}, launched {launched}.");
            Check(replay.ReadySends == 1 && frame["owned"] is true && frame["generation"] is 1,
                $"Match binding {frame["status"]} {frame["fault"]}, writes {replay.ApplicationSends}");
            var held = RoomAt(RoomPhase.Intro);
            Check(guestMatch.BoundFor(held) &&
                !guestMatch.BoundFor(held with { Members = RoomMembers.From([1, 5, 7]) }) &&
                !guestMatch.BoundFor(held with { Session = held.Session + 1 }),
                "A guest must confirm this session and exactly these members");
            async Task Prompt(int id, int serial, int expected)
            {
                long since = Environment.TickCount64;
                await Until(() =>
                {
                    var room = RoomAt(RoomPhase.Intro) with { Map = id, Mode = id == 1 ? 12 : 1 };
                    map.Publish(room);
                    map.Publish(0, new Pose(map.Requested(0), Environment.TickCount64, 0, 0, 0, 0, 0, 0, 0, Boarding: serial));
                    return guestMatch.Completion.IsCompleted || replay.BoardingSends > expected ||
                        room.Tick - since >= 125 && replay.BoardingSends == expected;
                });
                Check(!guestMatch.Completion.IsCompleted && replay.BoardingSends == expected,
                    "Only a current Submerged prompt receives one own system update");
            }
            await Prompt(1, 1, 0);
            var settings = (System.Text.Json.JsonElement)guestMatch.Inspect("bot")["room"]!;
            Check(settings.GetProperty("map").GetInt32() == 1 && settings.GetProperty("mode").GetInt32() == 12 &&
                settings.GetProperty("capacity").GetInt32() == held.Capacity &&
                settings.GetProperty("occupied").GetInt32() == held.Occupied,
                "The public map and mode reach the guest before role assignment");
            await Prompt(6, 1, 1);
            settings = (System.Text.Json.JsonElement)guestMatch.Inspect("bot")["room"]!;
            Check(settings.GetProperty("map").GetInt32() == 6 && settings.GetProperty("mode").GetInt32() == 1,
                "Changing the map and mode replaces both public settings");
            await Prompt(6, -2, 2);
            await Prompt(6, 1, 2);
            guestMatch.Pause(true);
            await Prompt(6, 3, 2);
            Check(guestMatch.Inspect("bot")["permission"] == null, "Pause revokes the current match offer");
        }
        finally
        {
            var exit = guestMatch.Stop();
            await Until(() =>
            {
                var room = RoomAt(RoomPhase.Lobby);
                map.Publish(room);
                var leave = map.Requested(0);
                if (leave.Match == 2) map.Publish(0, new Pose(leave, room.Tick, -1, 0, 0, 0, 0, 0, 0));
                return exit.IsCompleted;
            });
            Check(await exit && map.Requested(0) == default, "Match waits for its own guest departure");
        }
        Console.WriteLine("PASS assisted Local synthetic binding, movement and endpoint checks, no live game");
    }
}
