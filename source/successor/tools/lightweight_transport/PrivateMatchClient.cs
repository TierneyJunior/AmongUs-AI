using System.Runtime.Versioning;
using System.Threading.Channels;
using EHR.LightweightPeer;
using EHR.PrivateHost;
using Recipient = EHR.LightweightPeer.PeerCodec.PrivateRecipient;

namespace EHR.LightweightTransport;

// Exactly one socket and one writer per manually admitted guest. All mutable
// protocol state, including the participant's plans, belongs to the pump.
[SupportedOSPlatform("windows")]
internal sealed partial class PrivateMatchClient
{
    private readonly object sync = new();
    private readonly Channel<OwnedInbound> incoming = Channel.CreateBounded<OwnedInbound>(512);
    private readonly CancellationTokenSource close = new();
    private readonly ITransportDriver driver;
    private readonly SessionMap map;
    private readonly System.Diagnostics.Process hostProcess;
    private readonly int slot, pid, host;
    private readonly long session;
    private readonly string label;
    private readonly Recipient peer;
    private readonly Task<bool> pump;
    private readonly Func<Room, bool> groupReady;
    private readonly Func<int, long, bool>? mayReturn;
    private readonly LightSwitchPacing switchPacing;
    // PC 7489 / EHR 8.0.3 queues Local options and the welcome at 3 s.
    // Space out scene changes while still requiring current host receipts.
    private const long WelcomeWindow = 3500;
    private long returnedRound = -1, lobbySince;
    private long completeSince;
    private RoomMembers completingRoster;
    private readonly Guid run;
    private Guid owner;
    private int generation;
    private int instrument, serial;
    private Identity identity;
    private Registration registration;
    private bool sceneSent, nameSent, colorSent, appearanceSent, readySent, again, lobbySeen, named;
    private long began, lastHost, lastOwn, sent, endedAt, waitingSince, lastFresh;
    private bool paused = true;
    private volatile bool stopping;
    private long pauseEpoch, appliedPause;
    private volatile bool bound, failedHost;
    private sealed record Confirmation(long Session, long Round, uint Ship, RoomMembers Roster);
    private volatile Confirmation? confirmed;
    private long acknowledgedAt;
    private volatile string? terminal;
    private string status = "connecting", fault = "";
    private Room latest;
    private MatchView? sample;
    private (uint Number, long Revision, long Life, long Round, uint Ship, Guid Owner) observedHud;
    private long noFrame, resumeRevision;
    private bool receivedEnd;
    private readonly Queue<Result> results = new();
    private readonly Queue<Recipient.Utterance> speech = new();
    private long receipt, actions;
    private Ticket? ticket;
    private Input? pending;
    private sealed record Ticket(Guid Run, int Slot, Identity Actor, long Round, long Life, uint Ship,
        uint Meeting, long Revision, long Epoch, long Until, string Key, MatchView Snapshot);
    private sealed record Input(long Id, Ticket Grant, string Kind, int Target, int Number, string Text);
    internal sealed record Result(long Id, long Action, long Round, long Tick, string Kind, string Outcome, string Detail);
    private sealed record Send(byte[] Bytes, DeliveryKind Delivery = DeliveryKind.Reliable);
    internal bool IsBound => bound && !stopping &&
        Environment.TickCount64 - Volatile.Read(ref acknowledgedAt) is >= 0 and <= 500;
    internal bool BoundFor(Room now) => IsBound && confirmed is { } seen &&
        now.Session == seen.Session && now.Round == seen.Round && now.Ship == seen.Ship &&
        now.Members == seen.Roster;
    internal bool PrecedesReturn(int index, long round) => slot >= index || pump.IsCompleted ||
        IsBound && Volatile.Read(ref returnedRound) == round;
    internal static bool ReturnExpired(long elapsed, int index, bool openThroughout) =>
        elapsed > 100000 && (!openThroughout || elapsed > 100000 + index * WelcomeWindow);
    internal bool LostHost => failedHost;
    internal int ClientId { get { lock (sync) return identity.Client; } }
    internal Task<bool> Completion => pump;

    internal PrivateMatchClient(Guid run, int pid, int index, LanAdmissionRequest request,
        Func<LanAdmissionRequest, ITransportDriver> create, Func<Room, bool> groupReady,
        Func<int, long, bool>? mayReturn = null, LightSwitchPacing? switchPacing = null,
        LobbyPacing? lobbyPacing = null)
    {
        if (index < 0 || index >= SessionMap.Slots || !request.EnableExperimental || !request.PrivateTestConfirmed ||
            request.Address != "127.0.0.1" || request.Port != 22023 || run == Guid.Empty || pid <= 0)
            throw new InvalidOperationException("Local match only");
        this.pid = pid;
        this.run = run;
        this.groupReady = groupReady;
        this.mayReturn = mayReturn;
        this.switchPacing = switchPacing ?? new();
        this.lobbyPacing = lobbyPacing ?? new();
        slot = index;
        label = PeerCodec.LocalLabel(slot + 1);
        map = new SessionMap(run, pid, false);
        try
        {
            // Keep the original Windows handle before accepting a fresh room.
            // A later PID lookup, an absent process or a stale map proves nothing.
            hostProcess = System.Diagnostics.Process.GetProcessById(pid);
            _ = hostProcess.SafeHandle;
            var room = map.ReadRoom();
            if (hostProcess.HasExited || !room.Valid(Environment.TickCount64, pid) || room.Phase != RoomPhase.Lobby ||
                room.Occupied >= room.Capacity) throw new InvalidOperationException("No free Local seat");
            host = room.Host;
            session = room.Session;
            peer = new Recipient(host, slot);
            driver = create(request);
            driver.OnData = body => { if (!incoming.Writer.TryWrite(body)) terminal = "overload"; };
            driver.OnTerminal = outcome => terminal = "transport-" + outcome;
            pump = Task.Run(Run);
        }
        catch { hostProcess?.Dispose(); map.Dispose(); throw; }
    }

    internal void Pause(bool value)
    {
        lock (sync)
        {
            if (paused == value) return;
            paused = value;
            ++pauseEpoch;
            if (viewing != null) viewing.Cancel = true;
            ForgetTurn("pause");
            ticket = null;
            if (pending != null) ResultFor(pending.Id, pending.Kind, "cancelled", "pause");
            pending = null;
            speech.Clear();
            sample = null;
        }
    }

    internal Task<bool> Stop()
    {
        lock (sync)
        {
            if (!stopping)
            {
                stopping = true;
                ForgetTurn("stop");
                ticket = null;
                sample = null;
                close.Cancel();
            }
        }
        return pump;
    }

    private void ResultFor(long action, string kind, string outcome, string detail = "")
    {
        lock (sync)
        {
            if (results.Count == 80) results.Dequeue();
            results.Enqueue(new(++receipt, action, latest.Round, Environment.TickCount64, kind, outcome, detail));
        }
    }

    private void Revoke(string why, bool phase = false)
    {
        CancelLobby(why);
        ticket = null;
        sample = null;
        instrument = 0;
        if (pending != null) ResultFor(pending.Id, pending.Kind, "expired", why);
        pending = null;
        speech.Clear();
        CancelActivities(why, phase);
    }

    private async Task<bool> Run()
    {
        bool drained = true;
        string stage = "connect";
        // These are local application-message counters, never ballots,
        // acknowledgements, addresses, or a source of permission.
        long lastLoop = 0, longestLoop = 0, received = 0, lastReceive = 0, lastPulse = 0;
        int maxReliable = 0, maxUnreliable = 0;
        void Pulse(long now, string outcome)
        {
            long age = lastReceive == 0 ? -1 : now - lastReceive;
            ResultFor(0, "link", outcome, $"in{received}-out{sent}-idle{age}-gap{longestLoop}");
            lastPulse = now;
            longestLoop = 0;
        }
        try
        {
            began = lastHost = lastOwn = waitingSince = Environment.TickCount64;
            var hello = HazelEnvelopeCodec.HelloBody(new(label, "EHRHeadless", 0, 1, 0));
            await driver.ConnectAsync(hello).AsTask().WaitAsync(TimeSpan.FromSeconds(4), close.Token);
            var room = map.ReadRoom();
            if (!room.Valid(Environment.TickCount64, pid) || room.Host != host || room.Session != session ||
                room.Phase != RoomPhase.Lobby || room.Occupied >= room.Capacity)
                throw new PeerProtocolException("lost-seat");
            stage = "join";
            await Write(new(PeerCodec.JoinGame(Recipient.Code)));
            while (!close.IsCancellationRequested)
            {
                if (terminal != null || driver.State != DriverState.Connected) { fault = terminal ?? "closed"; break; }
                long now = Environment.TickCount64;
                if (lastLoop != 0) longestLoop = Math.Max(longestLoop, now - lastLoop);
                lastLoop = now;
                if (slot == 0 && now - Math.Max(began, lastPulse) >= 15000) Pulse(now, "sample");
                if (now - began >= 6 * 3600_000 || sent >= 216000) { fault = "lifetime"; break; }
                stage = "read";
                for (int i = 0; i < 128 && incoming.Reader.TryRead(out var body); ++i)
                {
                    ++received;
                    lastReceive = now;
                    // The first accepted frame outside the former application
                    // bounds identifies which boundary a real room exercises.
                    if (body.Delivery == DeliveryKind.Reliable)
                    {
                        if (maxReliable <= 1200 && body.Length > 1200)
                            ResultFor(0, "link", "received", $"r{body.Length}");
                        maxReliable = Math.Max(maxReliable, body.Length);
                    }
                    else
                    {
                        if (maxUnreliable <= TransportLimits.MaxApplicationBytes && body.Length > TransportLimits.MaxApplicationBytes)
                            ResultFor(0, "link", "received", $"u{body.Length}");
                        maxUnreliable = Math.Max(maxUnreliable, body.Length);
                    }
                    try
                    {
                        long prior = peer.RoomNotice;
                        peer.Receive(body.CopyBody(), body.Delivery == DeliveryKind.Reliable, now);
                        if (peer.RoomNotice > prior)
                        {
                            if (!LocalNoticeValid(map.ReadRoom(), Environment.TickCount64, pid, host, session) ||
                                (lobbySeen && generation == peer.Generation &&
                                    (!peer.Owned || latest.Phase != RoomPhase.Lobby)))
                                throw new PeerProtocolException("unexpected-room-code");
                            bound = false;
                            if (!lobbySeen) completeSince = 0;
                            ResultFor(0, "room", "refresh", lobbySeen ? "local-code" : "joining-code");
                        }
                    }
                    catch (PeerProtocolException ex)
                    {
                        ResultFor(0, "receive", "rejected", peer.Rejection(ex));
                        throw;
                    }
                }
                if (peer.Departed) { fault = "removed"; break; }
                if (incoming.Reader.TryPeek(out _)) continue;
                stage = "pump";
                Task? delivery = null;
                lock (sync)
                {
                    if (stopping) break;
                    var next = Tick(map.ReadRoom(), Environment.TickCount64);
                    if (next != null)
                    {
                        // Hand off to this guest's transport before Pause or Stop
                        // can acknowledge cancellation. Never await I/O under sync.
                        stage = "send";
                        delivery = Write(next);
                    }
                }
                if (delivery != null) await delivery;
                await Task.Delay(15, close.Token);
            }
        }
        catch (OperationCanceledException) when (close.IsCancellationRequested) { }
        catch (PeerProtocolException ex)
        {
            // Protocol messages below are locally generated constants. Never log remote payloads.
            fault = ex.Message.Length <= 40 && ex.Message.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
                ? ex.Message : "invalid-" + stage;
            if (fault is "host-replaced" or "public-room" or "wrong-room" or "host-lost" or "owner-conflict")
                failedHost = true;
        }
        catch (Exception ex) { fault = stage + "-" + ex.GetType().Name; }
        finally
        {
            lock (sync)
            {
                bound = false;
                if (fault != "") Pulse(Environment.TickCount64, "closed");
                if (driver.PrivateReceiveFailure is { } reason) ResultFor(0, "link", "rejected", reason);
                ResultFor(0, "link", "largest", $"r{maxReliable}-u{maxUnreliable}");
                Revoke("disconnected", true);
                status = fault == "" ? "stopping" : "failed";
            }
            try
            {
                if (driver.State == DriverState.Connected)
                    await driver.DisconnectAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(2));
            }
            catch { drained = false; }
            try { await driver.StopAsync().WaitAsync(TimeSpan.FromSeconds(4)); }
            catch { drained = false; }
            drained &= driver.Completion.IsCompletedSuccessfully && driver.Farewell is not
                (FarewellOutcome.Pending or FarewellOutcome.DeadlineExpired or FarewellOutcome.SendFailed);
            driver.OnData = null;
            driver.OnTerminal = null;
            try
            {
                driver.Dispose();
                // An inbound remove/despawn ends play immediately. Only the
                // original host can confirm that the occupied seat is free.
                if (named && identity.Valid(host) && !receivedEnd && !failedHost)
                    drained &= await ConfirmDeparture();
                if (owner != Guid.Empty && map.Requested(slot).Actor.Owner == owner) map.Bind(slot, default);
            }
            catch { drained = false; }
            finally
            {
                hostProcess.Dispose();
                map.Dispose();
            }
            lock (sync)
            {
                if (!drained) fault = "shutdown-failed";
                status = fault == "" ? "closed" : "failed";
            }
        }
        return drained;
    }

    private async Task Write(Send command)
    {
        ++sent;
        await driver.SendBodyAsync(command.Bytes, command.Delivery).AsTask().WaitAsync(TimeSpan.FromSeconds(2));
    }

    internal static bool CleanHostExit(System.Diagnostics.Process boundHost) =>
        boundHost.HasExited && boundHost.ExitCode == 0;

    private async Task<bool> ConfirmDeparture()
    {
        long until = Environment.TickCount64 + 3500;
        while (Environment.TickCount64 < until)
        {
            var room = map.ReadRoom();
            long now = Environment.TickCount64;
            // An explicit disconnect from this same server retires the entire room.
            // Missing or stale heartbeats alone never count as a departure.
            if (room.Phase == RoomPhase.Closed && room.Version == Room.WireVersion && room.Host == host &&
                room.Session == session &&
                room.Pid == pid && room.Tick >= lastHost && now - room.Tick is >= 0 and < 9000)
            {
                failedHost = true;
                ResultFor(0, "room", "closed");
                return true;
            }
            // Closing the entire game can retire the server before the final
            // room update. A clean exit of this captured process ends all its
            // seats. It never releases a seat on a running or replacement host.
            // Transport completion and farewell checks above still must pass.
            if (CleanHostExit(hostProcess))
            {
                failedHost = true;
                ResultFor(0, "room", "closed", "host-exit");
                return true;
            }
            if (room.Valid(now, pid) && room.Host == host && room.Session == session &&
                map.Requested(slot).Actor.Owner == owner)
            {
                var ack = map.ReadPose(slot);
                if (ack.Sequence == -1 && ack.Request.Match == 2 && ack.Request.Actor == identity &&
                    ack.Request.Valid(room, now) && now - ack.Tick is >= 0 and <= 250)
                {
                    ResultFor(0, "departure", "confirmed");
                    return true;
                }
                map.Bind(slot, new(now, identity, host, room.Ship, room.Round, 0, 2));
            }
            await Task.Delay(50);
        }
        ResultFor(0, "departure", "unknown");
        return false;
    }

    private bool SameMembers(Room room)
    {
        if (peer.MemberCount != room.Occupied || room.Members.Count != room.Occupied) return false;
        Span<int> ids = stackalloc int[room.Occupied];
        peer.CopyTransportIds(ids);
        return room.Members == RoomMembers.From(ids);
    }

    internal static bool LocalNoticeValid(Room room, long now, int pid, int host, long session) =>
        room.Valid(now, pid) && room.Host == host && room.Session == session &&
        room.Phase == RoomPhase.Lobby && room.Ship == 0;

    private Send? Tick(Room room, long now)
    {
        if (room.Valid(now, pid) && (room.Host != host || room.Session != session))
            throw new PeerProtocolException("host-replaced");
        if (appliedPause != pauseEpoch)
        {
            peer.ClearNotices();
            Revoke("pause");
            appliedPause = pauseEpoch;
            // A map entry from the same clock tick could predate Resume.
            lastFresh = now + 1;
        }
        if (peer.Ended)
        {
            if (!receivedEnd)
            {
                ResultFor(0, "end", "confirmed", peer.EndReason.ToString());
                receivedEnd = true;
                bound = false;
                endedAt = now;
                lobbySince = 0;
                Revoke("end", true);
                if (map.Requested(slot).Actor.Owner == owner) map.Bind(slot, default);
                registration = default;
            }
            status = peer.Waiting ? "waiting-host" : "ended";
            if (room.Valid(now, pid) && room.Host != host) throw new PeerProtocolException("host-replaced");
            // The Local server uses a different waiting-room roster before the
            // host chooses Play Again. Stay dormant until the original host is
            // present in a fresh lobby. Preserve connections, never replace one.
            bool hostBack = room.Valid(now, pid) && room.Host == host &&
                room.Phase == RoomPhase.Lobby && room.Ship == 0 && room.Tick > endedAt &&
                room.Round == latest.Round;
            bool open = hostBack && room.Occupied < room.Capacity;
            // Keep the host's original deadline. Only an already observed,
            // still open lobby permits the time reserved for earlier slots.
            if (ReturnExpired(now - endedAt, slot, hostBack && (again || open && lobbySince != 0)))
                throw new PeerProtocolException("return-timeout");
            if (!open) lobbySince = 0;
            else if (lobbySince == 0) lobbySince = room.Tick;
            // As on first admission, let the previous owner finish spawning
            // before requesting another seat. A fresh scene can otherwise send
            // the same new player information both directly and by broadcast.
            if (!again && open && room.Tick - lobbySince >= WelcomeWindow &&
                (mayReturn == null || mayReturn(slot, room.Round)))
            {
                again = true;
                ResultFor(0, "return", "requested");
                return new(PeerCodec.JoinGame(Recipient.Code));
            }
            return null;
        }
        if (generation != peer.Generation)
        {
            generation = peer.Generation;
            owner = Guid.NewGuid();
            observedHud = default;
            resumeRevision = noFrame = 0;
            completeSince = 0;
            identity = default;
            lastHost = lastOwn = waitingSince = now;
            sceneSent = nameSent = colorSent = appearanceSent = readySent = receivedEnd = again = named =
                lobbySeen = bound = false;
            Revoke("new-identity", true);
            ResultFor(0, "join", "confirmed");
        }
        if (!room.Valid(now, pid))
        {
            status = "host-unavailable";
            bound = false;
            completeSince = 0;
            Revoke("host-unavailable");
            if (now - lastHost > 5000) throw new PeerProtocolException("host-lost");
            return null;
        }
        if (room.Host != host) throw new PeerProtocolException("host-replaced");
        lastHost = now;
        if (latest.Round != room.Round || latest.Phase != room.Phase)
            Revoke("phase", true);
        latest = room;
        if (!lobbySeen && now - waitingSince > 14000) throw new PeerProtocolException("admission-timeout");
        if (peer.Client < 0) { status = "joining"; return null; }
        if (!sceneSent)
        {
            status = "scene";
            sceneSent = true;
            return new(PeerCodec.SceneChange(Recipient.Code, peer.Client));
        }
        if (!peer.Owned) { status = "spawning"; return null; }
        var actor = new Identity(owner, peer.Client, peer.Player, peer.Control, peer.Transform, peer.Info);
        if (!actor.Valid(host) || identity.Owner != Guid.Empty && identity != actor)
            throw new PeerProtocolException("owner-conflict");
        identity = actor;
        var reg = map.Requested(slot);
        if (reg.Actor.Owner != Guid.Empty && reg.Actor.Owner != owner) throw new PeerProtocolException("owner-conflict");
        if (!registration.Valid(room, now) || registration.Actor != identity || now - registration.Tick >= 100 ||
            registration.Instrument != instrument || registration.Serial != serial)
        {
            registration = new(now, actor, host, room.Ship, room.Round, now + 600, 1, instrument, serial);
            map.Bind(slot, registration);
        }
        var ack = map.ReadPose(slot);
        now = Environment.TickCount64;
        bool owned = ack.Request.Actor == actor && ack.Request.Match == 1 && ack.Request.Valid(room, now) &&
            ack.Tick >= ack.Request.Tick && now - ack.Tick is >= 0 and <= 250 &&
            ack.Tick > peer.RoomNotice && room.Tick > peer.RoomNotice;
        if (owned) lastOwn = now;
        if (now - lastOwn > 6000) throw new PeerProtocolException("binding-lost");
        bool agrees = owned && ack.Sequence >= 0 && SameMembers(room);
        // EHR may still be distributing the previous guest's initial
        // information when the host first reports the outfit complete.
        // Require the same roster on fresh observations before the next
        // manual addition or Play Again join can leave this process.
        bool settling = !lobbySeen && room.Phase == RoomPhase.Lobby;
        if (settling)
        {
            if (!agrees || !appearanceSent) completeSince = 0;
            else if (completeSince == 0 || completingRoster != room.Members)
            {
                completingRoster = room.Members;
                completeSince = room.Tick;
            }
            else if (room.Tick - completeSince >= WelcomeWindow) settling = false;
        }
        if (agrees && !settling)
        {
            if (confirmed is not { } last || last.Session != room.Session || last.Round != room.Round ||
                last.Ship != room.Ship || last.Roster != room.Members)
                confirmed = new(room.Session, room.Round, room.Ship, room.Members);
            Volatile.Write(ref acknowledgedAt, now);
            bound = true;
        }
        else bound = false;
        if (room.Phase is RoomPhase.Lobby or RoomPhase.Countdown)
        {
            status = room.Phase == RoomPhase.Countdown ? "countdown" : "binding";
            if (owned && ack.Sequence >= 0 && !agrees) status = "roster-mismatch";
            if (peer.Started || room.Phase != RoomPhase.Lobby) return null;
            if (!named && (owned || peer.Named)) named = true;
            if (!nameSent && !named)
            {
                nameSent = true;
                return new(PeerCodec.LocalCheckName(Recipient.Code, host, peer.Control, slot + 1));
            }
            if (owned && named && !colorSent)
            {
                colorSent = true;
                return new(PeerCodec.LocalCheckColor(Recipient.Code, host, peer.Control, slot + 1));
            }
            if (owned && colorSent && !appearanceSent)
            {
                appearanceSent = true;
                ResultFor(0, "appearance", "sent");
                return new(peer.InitialAppearance());
            }
            if (owned && appearanceSent && (ack.Sequence == -2 || agrees && settling)) status = "initializing";
            if (bound && named && appearanceSent)
            {
                status = "lobby";
                if (!lobbySeen) ResultFor(0, "binding", "confirmed");
                lobbySeen = true;
                Volatile.Write(ref returnedRound, room.Round);
                return LobbyLife(room, ack, now);
            }
            return null;
        }
        if (!peer.Started || !lobbySeen || !owned || peer.Ship == 0 || peer.Ship != room.Ship)
        {
            status = "synchronizing";
            if (sample != null) Revoke("sync");
            return null;
        }
        if (!bound)
        {
            status = "roster-mismatch";
            Revoke("roster-mismatch");
            return null;
        }
        if (room.Phase == RoomPhase.Intro)
        {
            status = "intro";
            if (!readySent && groupReady(room))
            {
                readySent = true;
                ResultFor(0, "ready", "sent");
                return new(PeerCodec.Ready(Recipient.Code, peer.Client));
            }
            return null;
        }
        if (!readySent || room.Phase is not (RoomPhase.Meeting or RoomPhase.Playing)) return null;
        var fresh = map.ReadMatch(slot);
        now = Environment.TickCount64;
        // The host deliberately withholds the field of play between a
        // vote and respawn. Preserve the HUD receipt until real play resumes.
        if (room.Phase == RoomPhase.Meeting && observedHud.Number != 0 && room.Valid(now, pid) &&
            fresh != null && fresh.Valid(room, identity, now) && fresh.Ready &&
            fresh.Physics == peer.Physics && fresh.Meeting == null)
        {
            status = "transition";
            if (sample != null) Revoke("phase", true);
            noFrame = 0;
            return null;
        }
        if (!room.Valid(now, pid) || fresh == null || !fresh.Valid(room, identity, now) || !fresh.Ready || fresh.Physics != peer.Physics ||
            fresh.Powers == null || !HudMatches(fresh, room))
        {
            status = "awaiting-view";
            if (sample != null) Revoke("observation");
            if (noFrame == 0) noFrame = now;
            else if (noFrame > 0 && now - noFrame > 4000)
            {
                noFrame = -1;
                ResultFor(0, "observation", "waiting", fresh == null ? "page" :
                    !fresh.Valid(room, identity, now) ? "invalid" : fresh.Physics != peer.Physics ? "physics" :
                    !fresh.Ready || fresh.Powers == null ? "powers" : "hud");
            }
            return null;
        }
        noFrame = 0;
        if (fresh.Dead)
        {
            var own = fresh.Powers;
            string delivered = peer.PersonalGhost ?? "CrewmateGhost";
            bool canSabotage = delivered == "ImpostorGhost" && own.Sabotage;
            fresh = fresh with
            {
                Powers = own with { Basis = delivered, Sabotage = canSabotage },
                CanSabotage = fresh.CanSabotage && canSabotage
            };
        }
        if (sample != null && (fresh.Life != sample.Life || fresh.Dead != sample.Dead ||
            fresh.Meeting?.Number != sample.Meeting?.Number ||
            fresh.Powers?.Basis != sample.Powers?.Basis)) Revoke("life", true);
        if (fresh.Tick < lastFresh) return null;
        lastFresh = fresh.Tick;
        BindTasks(fresh, now);
        status = fresh.Meeting != null ? "meeting" : room.Phase == RoomPhase.Meeting
            ? "transition" : fresh.Dead ? "ghost" : "playing";
        var lines = peer.TakeSpeech(peer.Meeting, now);
        if (paused) return null;
        if (fresh.Meeting is { } meeting && !fresh.Dead)
        {
            foreach (var line in lines)
            {
                if (!meeting.Players.Any(x => x.Id == line.Player && !x.Dead && !x.Disconnected)) continue;
                if (speech.Count == 24) speech.Dequeue();
                speech.Enqueue(line);
            }
        }
        if (sample == null || sample.Revision < fresh.Revision)
        {
            codes = peer.PersonalNotices(now, fresh.Powers?.Role ?? "", fresh.Meeting?.Number ?? 0,
                raw =>
                {
                    if (fresh.Meeting == null || string.IsNullOrWhiteSpace(raw)) return -1;
                    string key = UseState.Mark(raw);
                    int found = -1;
                    foreach (var r in fresh.Meeting.Players)
                    {
                        if (r.Color < 0 || r.Disconnected || key.Length == 0 || r.NameKey != key) continue;
                        if (found >= 0) return -1;
                        found = r.Id;
                    }
                    return found;
                },
                obj => fresh.Nearby.FirstOrDefault(q => q.Control == obj && q.Visible && q.Color >= 0)?.Id ?? -1);
            sample = fresh;
            OnFrame(fresh, now);
        }
        if (now - fresh.Tick > 300 || !groupReady(room)) return null;
        return Dispatch(fresh, now);
    }

    // A network HUD can stay registered after its voting results. Require
    // the same guest's previously observed HUD, followed by a later life and
    // a current Playing view on the same ship. If no Close RPC arrived,
    // wait for two separate host updates. A timer alone never grants a turn.
    private bool HudMatches(MatchView fresh, Room room)
    {
        if (fresh.Meeting != null)
        {
            resumeRevision = 0;
            if (fresh.Meeting.Number != peer.Meeting) return false;
            observedHud = (peer.Meeting, fresh.Revision, fresh.Life, room.Round, room.Ship, identity.Owner);
            return true;
        }
        if (peer.Meeting == 0) { observedHud = default; resumeRevision = 0; return true; }
        var old = observedHud;
        if (room.Phase != RoomPhase.Playing || old.Number != peer.Meeting || old.Round != room.Round ||
            old.Ship != room.Ship || old.Owner != identity.Owner || fresh.Life <= old.Life ||
            fresh.Revision <= old.Revision || fresh.Tick < lastFresh) return false;
        if (!peer.ResultSeen)
        {
            if (resumeRevision == 0) resumeRevision = fresh.Revision;
            if (fresh.Revision <= resumeRevision) return false;
        }
        ResultFor(0, "hud", "retired", peer.ResultSeen ? "result-and-play" : "successive-play");
        peer.RetireMeeting(old.Number);
        observedHud = default;
        resumeRevision = 0;
        return true;
    }
}
