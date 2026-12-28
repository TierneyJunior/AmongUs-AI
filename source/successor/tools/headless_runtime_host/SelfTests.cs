using System.Collections.Concurrent;
using System.Net;
using EHR.LightweightPeer;
using EHR.LightweightTransport;
using EHR.LightweightTransport.Hazel;
using Impostor.Hazel.Udp;

namespace EHR.HeadlessRuntime;

internal static partial class SelfTests
{
    private static int assertions;
    private static void Check(bool condition,string name)
    { if(!condition)throw new InvalidOperationException(name);assertions++; }
    private static async Task Until(Func<bool> predicate, Func<string>? describe = null, int timeoutMs = 8000)
    {
        long started = Environment.TickCount64;
        while(!predicate())
        {
            if (Environment.TickCount64 - started >= timeoutMs)
                throw new TimeoutException(describe == null ? "Source chain deadline." : "Source chain deadline. " + describe());
            await Task.Delay(5);
        }
    }
    // Exercise the independent v2 participant, not the two-slot v1 replay actor.
    // The shared fixture broadcasts identical roster traffic. Neither mode
    // provides a native host, a human participant or real seat capacity.
    private static async Task IndependentSlots(int count, bool shared = false)
    {
        string run = Guid.NewGuid().ToString("D"), process = Guid.NewGuid().ToString("D");
        var entries = new List<(IndependentParticipant Actor, ReplayDatagrams Wire, UdpClientConnection Source)>();
        var observations = new ConcurrentDictionary<string, Dictionary<string, object?>>();
        var capabilities = new ConcurrentDictionary<string, Dictionary<string, object?>>();
        var lifecycle = new ConcurrentDictionary<string, Dictionary<string, object?>>();
        var leaks = new ConcurrentQueue<string>();
        static string Slot(int i) => $"ai-{i:D2}";
        static byte Player(int i) => (byte)(i < 9 ? i : i + 1); // Player 9 is the fixture host.
        var roster = shared ? new ReplayWire.Roster(Enumerable.Range(0,count)
            .Select(i => (20+i,Player(i))).ToArray()) : null;
        try
        {
            for (int i = 0; i < count; i++)
            {
                int client = 20 + i;
                byte player = Player(i);
                string slot = Slot(i);
                var clock = new ReplayClock();
                var wire = roster is null ? new ReplayDatagrams(client, player, "valid")
                    : new ReplayDatagrams(client, player, roster);
                var source = new UdpClientConnection(new IPEndPoint(IPAddress.Loopback, 1),
                    new ReplayReaders(), wire, clock, new ClientIngressLimits(64, 1206));
                source.KeepAliveInterval = Timeout.Infinite;
                void Observe(string kind, int request, Dictionary<string, object?> fields)
                {
                    if (!Equals(fields["slot"], slot) ||
                        fields.GetValueOrDefault("subject") is SubjectDto subject &&
                        (subject.client_id != client || subject.player_id != player) ||
                        fields.GetValueOrDefault("action_ownership_available") is true)
                        leaks.Enqueue(slot);
                    if (kind == "participant_observation") observations[slot] = fields;
                    if (kind == "participant_lifecycle") lifecycle[slot] = fields;
                    if (kind == "movement_capability") capabilities[slot] = fields;
                }
                var actor = new IndependentParticipant(run, process, slot, clock,
                    () => DisabledHazelTransport.CreateForOfflineTests(source), ReplayWire.Code, Observe,
                    (span, token) => { clock.Advance((int)span.TotalMilliseconds); return Task.Delay(span, token); });
                entries.Add((actor, wire, source));
            }
            await Until(() => observations.Count == count && observations.Values.All(e =>
                e["available"] is true && e["motion"] is MotionDto && e["task_assignment"] is not null));
            Check(observations.Values.Select(e => e["controller_instance_id"]).Distinct().Count() == count,
                "Each independent slot has a distinct controller");
            for (int i = 0; i < count; i++)
            {
                var entry = entries[i];
                var observed = observations[Slot(i)];
                Check(observed["subject"] is SubjectDto && observed["observation_only"] is true &&
                      observed["motion"] is MotionDto motion && motion.quantized_x == 10000 + Player(i) &&
                      Equals(observed["run_id"],run) && Equals(observed["sidecar_instance_id"],process) &&
                      Equals(observed["controller_instance_id"],lifecycle[Slot(i)]["controller_instance_id"]),
                      "Only own motion and identity published");
                if (shared)
                {
                    uint client = (uint)(20+i);
                    var tasks = System.Text.Json.JsonSerializer.SerializeToElement(observed["task_assignment"])
                        .GetProperty("entries");
                    Check(observed["subject"] is SubjectDto subject && subject.control_net_id == 1000+3*client &&
                        subject.transform_net_id == 1002+3*client && subject.info_net_id == 100000+client &&
                        tasks.GetArrayLength() == 1 && tasks[0].GetProperty("map_task_index").GetByte() == Player(i),
                        "Only own assignment and object bindings from a common roster");
                }
                entry.Actor.MovementCapability(i + 1);
                var assessment = capabilities[Slot(i)];
                Check(assessment["available"] is false && assessment["permission_epoch"] is null &&
                      entry.Wire is { HelloSends:1, JoinSends:1, SceneSends:1, ReadySends:1, ApplicationSends:3 },
                      "Offline readiness cannot grant movement");
            }
            Check(await entries[0].Actor.StopAsync().WaitAsync(TimeSpan.FromSeconds(8)) &&
                observations[Slot(0)]["available"] is false && observations[Slot(0)]["subject"] is null,
                "Stopping one actor retires its observation");
            var broadcast = roster?.Motion(3,20000);
            for (int i = 1; i < count; i++)
                entries[i].Wire.OfferBody(broadcast ?? ReplayWire.Motion(3, (ushort)(20000 + i), 32767));
            await Until(() => Enumerable.Range(1, count - 1).All(i =>
                observations[Slot(i)]["motion"] is MotionDto m && m.quantized_x == 20000 + (shared ? Player(i) : i)));
            Check(!entries.Skip(1).Any(e => e.Actor.Completion.IsCompleted), "Remaining slots still running");
        }
        catch (TimeoutException)
        {
            foreach (var (slot, state) in lifecycle)
                Console.Error.WriteLine($"{slot} state={state["state"]} reason={state["reason"]}");
            throw;
        }
        finally
        {
            var drained = await Task.WhenAll(entries.Select(e => e.Actor.StopAsync())).WaitAsync(TimeSpan.FromSeconds(10));
            Check(drained.All(ok => ok) && entries.All(e => e.Source.OwnedTasksCompleted),
                "All participant sources drained");
        }
        Check(leaks.IsEmpty && lifecycle.Count == count && lifecycle.Values.All(e =>
            e["cleanup_completed"] is true && e["cleanup_faulted"] is false && e["gameplay_enabled"] is false),
            "No slot crossover, missing cleanup or gameplay claim");
        string fixture = shared ? "one synthetic roster plus a simulated host" : "isolated fake peers";
        Console.WriteLine($"PASS {count} independent participants with {fixture}, no live game");
    }

    private static void RenderedNames()
    {
        const string name = "Test Guest";
        static string Tint(string raw) => EHR.PrivateHost.RenderedName.Tone(raw, name);
        const string id = "<#8cffffff>12</color> ";
        const string nested = "<#ff1919>" + id + name;
        Check(Tint(nested) == "ff1919", "Meeting name after EHR trims the last close tag");
        Check(Tint(nested + "</color>★") == "ff1919", "Meeting label followed by a mark");
        Check(Tint("<size=1.6><#ff1919>Mayor</color></size>\r\n" + nested) == "ff1919", "Title above the name");
        Check(Tint("<color=black>Test Guest</color>") == "000000", "Plain target name");
        Check(Tint("<#8cFFFFff>Test Guest") == "8cffff", "Visible eight-digit color");
        Check(Tint("<red>Test Guest</color>") == "ff0000", "Text color");
        Check(Tint("<#8cffff><#ff1919ff>4</color> Test Guest") == "8cffff", "ID is not the name color");
        Check(Tint("<#ff1919ff>4</color> Test Guest") == "", "Uncolored name after red ID");
        Check(Tint(nested + "2") == "" && Tint(nested.ToLowerInvariant()) == "", "Exact visible name only");
        Check(Tint(nested.Replace("#ff1919", "#ff191980")) == "", "Non-opaque name");
        Check(Tint("<size=0>" + nested) == "" && Tint("<size=0><#ff1919>Test Guest</color></size>") == "", "Camouflage");
        Check(Tint("<#ff1919><#abccdeff>title</color> Test Guest") == "", "Unknown nested label");
        Check(Tint("<#ff1919><#abccdeff>25</color> Test Guest") == "", "Out-of-range prefix");
        Check(Tint("<size=2><#ff1919>Test Guest</color></size>\nGuest") == "", "Title alone is not a name");
        Check(Tint("Other\n<#ff1919>Test Guest") == "", "A suffix is not a name");
        Check(Tint("<#ff1919>Test Guest</color>" + new string('x', 4096)) == "", "Size limit");
    }

    public static async Task<int> Run()
    {
        try
        {
            RenderedNames();
            if (OperatingSystem.IsWindows()) await AssistedRoom();
            var events=new ConcurrentQueue<(string Type,Dictionary<string,object?> Fields)>();
            void Emit(string type,int request,Dictionary<string,object?> fields)=>events.Enqueue((type,fields));
            string run=Guid.NewGuid().ToString("D"), process=Guid.NewGuid().ToString("D");
            var a=new ParticipantActor(run,process,"alpha",7,7,"valid",Emit);
            var b=new ParticipantActor(run,process,"beta",8,8,"valid",Emit);
            try
            {
                await Until(()=>a.ReadyCount==1 && b.ReadyCount==1 && events.Count(e=>e.Type=="observation")>=2 && a.PostReadyAssignmentObserved && b.PostReadyAssignmentObserved);
                Check(a.SendCount==3 && b.SendCount==3,"Hello→Join→Scene→Ready actual application path");
                Check(a.TransportEpoch==1 && b.TransportEpoch==1,"Independent controller epoch-one identities");
                Check(a.OwnedProjectionAbsent && b.OwnedProjectionAbsent,"Subject profile never owned IDs");
                Check(a.PostReadyAssignmentObserved && b.PostReadyAssignmentObserved,"EHR roles/tasks arrive after Ready without duplicate Ready or owned capability");
                Dictionary<string,object?> Latest(string slot) => events.Last(e=>e.Type=="observation"
                    && ((ProposalContext)e.Fields["context"]!).slot==slot).Fields;
                a.ReceiveReplay(ReplayWire.GeneralOptions(7,float.MaxValue,float.MinValue));
                await Until(()=>Latest("alpha")["general_options"] is GeneralOptionsDto {raw_speed:float.MaxValue});
                var extreme=(GeneralOptionsDto)Latest("alpha")["general_options"]!;
                Check(extreme.death_reason==-1,"EHR default opaque death reason -1 survives receive projection");
                var extremeJson=System.Text.Json.JsonSerializer.Serialize(extreme);
                Check(extremeJson.Contains("3.4028235E+38") && extremeJson.Contains("-3.4028235E+38"),"Binary32 max has .NET shortest round-trip JSON spelling");
                Console.WriteLine("FINITE_OPTIONS_JSON " + extremeJson);
                a.ReceiveReplay(ReplayWire.GeneralOptions(7,1.25f));
                b.ReceiveReplay(ReplayWire.GeneralOptions(8,0.75f));
                await Until(()=>Latest("alpha")["general_options"] is GeneralOptionsDto {raw_speed:1.25f}
                    && Latest("beta")["general_options"] is GeneralOptionsDto {raw_speed:0.75f});
                Check(((GeneralOptionsDto)Latest("alpha")["general_options"]!).raw_speed==1.25f
                    && ((GeneralOptionsDto)Latest("beta")["general_options"]!).raw_speed==0.75f,"Two independent own options projections");
                Check(Latest("alpha")["motion"] is null && Latest("beta")["motion"] is null,"Options invalidate old motion");
                a.ReceiveReplay(ReplayWire.Motion(10,12345,23456));
                b.ReceiveReplay(ReplayWire.Motion(10,54321,43210));
                await Until(()=>Latest("alpha")["motion"] is MotionDto && Latest("beta")["motion"] is MotionDto);
                var motionA=(MotionDto)Latest("alpha")["motion"]!;
                var motionB=(MotionDto)Latest("beta")["motion"]!;
                Check(motionA.quantized_x==12345 && motionB.quantized_x==54321,"Two source/controller/reducer own samples isolated");
                a.Advance(250); a.Snapshot(991);
                var repeated=(MotionDto)Latest("alpha")["motion"]!;
                Check(repeated.revision==motionA.revision && repeated.received_at_ms==motionA.received_at_ms
                    && repeated.sample_age_ms>=250,"Snapshot does not renew source sample");
                a.ReceiveReplay(ReplayWire.Motion(10,12345,23456));
                await Task.Delay(30); a.Snapshot(992);
                repeated=(MotionDto)Latest("alpha")["motion"]!;
                Check(repeated.revision==motionA.revision && repeated.received_at_ms==motionA.received_at_ms,
                    "Equal transform does not renew source sample");
                a.ReceiveReplay(ReplayWire.Snap(11,22222,33333));
                await Until(()=>Latest("alpha")["motion"] is MotionDto {kind:"snap_to"});
                var snapped=(MotionDto)Latest("alpha")["motion"]!;
                Check(snapped.revision>motionA.revision && snapped.received_at_ms>=motionA.received_at_ms
                    && snapped.quantized_x==22222,"Snap receive advances own sample");
                a.ReceiveReplay(ReplayWire.Snap(11,22222,33333));
                await Task.Delay(30); a.Snapshot(993);
                Check(((MotionDto)Latest("alpha")["motion"]!).revision==snapped.revision,"Equal SnapTo is idempotent");
                Check(((MotionDto)Latest("beta")["motion"]!).revision==motionB.revision
                    && a.SendCount==3 && b.SendCount==3 && a.OwnedProjectionAbsent && b.OwnedProjectionAbsent,
                    "Observations cause no movement writes or owned identities");
                var beforeOptionsReplay=(ProposalContext)Latest("alpha")["context"]!;
                var optionsRevision=((GeneralOptionsDto)Latest("alpha")["general_options"]!).revision;
                a.Advance(250); a.ReceiveReplay(ReplayWire.GeneralOptions(7,1.25f));
                await Until(()=>((ProposalContext)Latest("alpha")["context"]!).subject_generation>beforeOptionsReplay.subject_generation);
                var afterOptionsReplay=(MotionDto)Latest("alpha")["motion"]!;
                Check(afterOptionsReplay.revision==snapped.revision
                    && afterOptionsReplay.received_at_ms==snapped.received_at_ms
                    && afterOptionsReplay.sample_age_ms>=250
                    && ((GeneralOptionsDto)Latest("alpha")["general_options"]!).revision==optionsRevision,
                    "Equal options delivery revokes proposal generation without refreshing sample or option revision");
                a.HoldReplayPublication(true);
                var beforeMotion=Latest("alpha");
                a.ReceiveReplay(ReplayWire.Motion(12,11111,44444));
                await Until(()=>a.ReceivedMotionRevision>snapped.revision);
                Check(a.Propose((ProposalContext)beforeMotion["context"]!,
                    (string)beforeMotion["observation_ref"]!,"wait")=="stale",
                    "Received newer sample invalidates proposal before publication");
                a.HoldReplayPublication(false);
                await Until(()=>Latest("alpha")["motion"] is MotionDto {sequence:12});
                var first=events.Last(e=>e.Type=="observation" && ((ProposalContext)e.Fields["context"]!).slot=="alpha").Fields;
                var context=(ProposalContext)first["context"]!;var reference=(string)first["observation_ref"]!;
                Check(a.Propose(context,reference,"wait")=="accepted","Original proposal accepted as non-wire wait");
                Check(a.Propose(context,reference,"wait")=="stale","Proposal cannot be reused");
                Check(a.SendCount==3,"Wait emits zero packets");
                a.Advance(20000); b.Advance(20000);
                await Task.Delay(40);
                Check(!a.Terminal && !b.Terminal,"Runtime survives old 15 second probe ceiling");
                // A Ready send starts the synthetic host's response. Wait for
                // this round's assignment to traverse the reducer and be
                // published before injecting another end-of-round message.
                bool Assigned(ParticipantActor actor,long round) =>
                    actor.ReadyCount==round && actor.RoundSequence==round && actor.PostReadyAssignmentObserved &&
                    ((ProposalContext)Latest(actor.Slot)["context"]!).round_sequence==round;
                string Describe(ParticipantActor actor) =>
                    $"{actor.Slot} round={actor.RoundSequence} ready={actor.ReadyCount} assigned={actor.PostReadyAssignmentObserved} terminal={actor.Terminal}";
                for(long round=2;round<=4;round++)
                {
                    a.ReplayRound(); b.ReplayRound();
                    await Until(()=>Assigned(a,round) && Assigned(b,round),
                        ()=>$"Expected round {round}. {Describe(a)}. {Describe(b)}.");
                    Check(a.RoundSequence==round && b.RoundSequence==round,"Current independent round sequence");
                    Check(a.Propose(context,reference,"wait")=="stale","Old-round result never obtains fresh token");
                }
                Check(a.SendCount==12 && b.SendCount==12,"More than eight lifecycle sends in same connection");
                Check(a.TransportEpoch==1 && b.TransportEpoch==1,"No reconnect to escape send/lifetime budgets");
                Check(await a.StopAsync(),"Actor A actual source drain");
                Check(a.SourceTasksCompleted,"Actor A owns all source tasks");
                b.ReplayRound();await Until(()=>Assigned(b,5),()=>Describe(b));
                Check(!b.Terminal,"Actor B survives independent A stop");
                Check(await b.StopAsync(),"Actor B actual source drain");
            }
            finally {await Task.WhenAll(a.StopAsync(),b.StopAsync());}
            foreach(string scenario in new[]{"malformed","start-only"})
            {
                var invalid=new ParticipantActor(run,process,"alpha",7,7,scenario,Emit);
                try
                {
                    await Until(()=>invalid.SendCount>=2);
                    await Task.Delay(180);
                    Check(invalid.ReadyCount==0,"Incomplete/malformed bootstrap emits zero Ready");
                    if(scenario=="start-only")
                    {
                        invalid.Advance(11000); await Until(()=>invalid.Terminal);
                        Check(invalid.ReadyCount==0,"Missing bootstrap expires bounded10 second lifecycle deadline");
                    }
                    Check(await invalid.StopAsync(),"Unsupported bootstrap actual source cleanup");
                }
                finally {await invalid.StopAsync();}
            }
            var held=new ParticipantActor(run,process,"alpha",7,7,"valid",Emit);
            try
            {
                await Until(()=>held.ReadyCount==1);
                var sendsBeforeHold=held.SendCount;
                await held.HoldReceiveAsync().WaitAsync(TimeSpan.FromSeconds(8));
                var closing=held.StopAsync();
                Check(!closing.IsCompleted && !held.DrainSucceeded && !held.SourceTasksCompleted,
                    "Acknowledged held actual source receive does not falsely drain");
                Check(held.SendCount==sendsBeforeHold,"Receive barrier emits no application sends");
                held.ReleaseReceive();Check(await closing,"Released actual source receive joins");
            }
            finally
            {
                held.ReleaseReceive();
                await held.StopAsync();
            }
            foreach (int size in new[] { 1, 2, 5, 15 }) await IndependentSlots(size);
            foreach (int size in new[] { 1, 2, 5, 15 }) await IndependentSlots(size, shared:true);
            Check(Program.NativeFactoryCalls==0,"No live factory allocated");
            Check(!LiveTransportGate.SupportsLiveConnections && !ProtocolProfile.SupportsLiveConnections,"General gates remain disabled");
            Console.WriteLine($"PASS {assertions} connected source-runtime assertions; fake datagrams, native compatibility unverified.");
            return 0;
        }
        catch(Exception error)
        {Console.Error.WriteLine($"FAIL {error}");return 1;}
    }
}
