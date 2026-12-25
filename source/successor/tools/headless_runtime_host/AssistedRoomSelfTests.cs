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
                var alert = repairing with { Alarms = [crisis with { Remaining = 4 }] };
                Check(Brake(repairing, work) && !Brake(alert, repairing) &&
                    !Brake(work, alert) && Brake(alert, work) &&
                    Brake(alert with { Alarms = [crisis with { System = 8 }] }, alert, "to_alarm"),
                    "A timer ticking on the same alarm does not interrupt every subsequent leg");
                var sight = work with { Bodies = [new BodyMarker(5, 4, .4f, 2, false)] };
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
            Check(req.Actor.Client == 7 && req.Actor.Control == 300 && req.Actor.Player == 4 &&
                req.Actor.Transform == 302 && req.Actor.Info == 100000 && req.Ship == 800 &&
                wire is { JoinSends: 1, SceneSends: 1, ReadySends: 1 },
                $"Private replay binding {state} {reason} after {wire.ApplicationSends} sends");
            void Sample(Registration request, float x = 0, int sequence = 2)
            {
                map.Publish(RoomAt(RoomPhase.Playing));
                map.Publish(0, new Pose(request, Environment.TickCount64, sequence, x, 0, 2, 2, 15, 300,
                    new OwnTasks(2, 0x0100, 0, 0, 0)));
                actor.MovementCapability(1);
            }
            clock.Advance(110);
            Sample(req with { Actor = req.Actor with { Client = 3 } });
            Check(capability["available"] is false, "Another identity cannot grant a step");
            Sample(req);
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
        var test = new byte[new ClientIngressLimits().MaximumDatagramBytes];
        Check(test.Length == TransportLimits.MaxPrivateDatagramBytes, "Private socket and reader share a datagram limit");
        var result = OwnedInbound.CopyPrivate(test, 3, 0, 1203, DeliveryKind.Reliable);
        test[3] = 42;
        Check(result.Length == 1203 && result.CopyBody()[0] == 0 &&
            OwnedInbound.CopyPrivate(test, 1, 0, 1205, DeliveryKind.Unreliable).Length == 1205,
            "Private receive accounts for each header and never borrows a callback buffer");
        Check(Invalid(() => OwnedInbound.CopyPrivate(new byte[1207], 3, 0, 1204, DeliveryKind.Reliable)) &&
            Invalid(() => OwnedInbound.CopyPrivate(new byte[1207], 1, 0, 1206, DeliveryKind.Unreliable)) &&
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
            replay, new ReplayClock(), new ClientIngressLimits(64, 1206));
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
            await Until(() =>
            {
                var room = RoomAt(launched ? RoomPhase.Intro : RoomPhase.Lobby);
                if (replay.ApplicationSends >= 5 && firstComplete == 0) firstComplete = room.Tick;
                map.Publish(room);
                if (replay.ApplicationSends >= 3)
                    map.Publish(0, new Pose(map.Requested(0), room.Tick,
                        replay.ApplicationSends < 5 ? -2 : 0, 0, 0, 0, launched ? 0 : Pose.TalkInLobby, 0, 0,
                        Motion: replay.LobbyChatSends == 1 && !launched
                            ? default(MotionSample) with { Revision = Pose.LineTag(ReplayWire.VoiceFixture), Life = 1 }
                            : default));
                frame = guestMatch.Inspect("bot");
                if (!launched && frame["status"] is "lobby")
                {
                    if (announced == 0)
                    {
                        Check(replay.ApplicationSends == 5 && firstComplete > 0 && room.Tick - firstComplete >= 3480,
                            "A stable, complete lobby outlasts the three-second EHR welcome before another admission");
                        announced = room.Tick;
                        replay.OfferBody(ReplayWire.PrivateRoomNotice());
                        return false;
                    }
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
                    replay.OfferBody(ReplayWire.PrivateFrame(ReplayWire.Start()));
                    replay.OfferBody(ReplayWire.PrivateFrame(ReplayWire.Ship(false)));
                }
                return guestMatch.Completion.IsCompleted || replay.ReadySends == 1 && frame["owned"] is true;
            }, () => $"Match binding {frame["status"]} {frame["fault"]}, writes {replay.ApplicationSends}, " +
                $"owned {frame["owned"]}, sent refresh {announced != 0}, launched {launched}.");
            Check(replay.ReadySends == 1 && frame["owned"] is true && frame["generation"] is 1,
                $"Match binding {frame["status"]} {frame["fault"]}, writes {replay.ApplicationSends}");
            var held = RoomAt(RoomPhase.Intro);
            Check(guestMatch.BoundFor(held) &&
                !guestMatch.BoundFor(held with { Members = RoomMembers.From([1, 5, 7]) }) &&
                !guestMatch.BoundFor(held with { Session = held.Session + 1 }),
                "A guest must confirm this session and exactly these members");
            guestMatch.Pause(true);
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
