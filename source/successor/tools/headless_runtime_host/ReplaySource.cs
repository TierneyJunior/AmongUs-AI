using System.Net;
using System.Text;
using System.Threading.Channels;
using EHR.LightweightPeer;
using EHR.LightweightTransport;
using Impostor.Hazel;
using Impostor.Hazel.Udp;
using Microsoft.Extensions.ObjectPool;

namespace EHR.HeadlessRuntime;

// A bounded, socket-free datagram peer. This is only the replay dependency, not a replacement
// decoder/controller: bytes traverse the actual attributed patched Hazel source client.
internal sealed class ReplayDatagrams : IClientDatagramTransport
{
    private readonly Channel<byte[]> inbound = Channel.CreateBounded<byte[]>(64);
    private readonly object ordering = new();
    private ushort nonce;
    private readonly int self;
    private readonly byte player;
    private readonly string scenario;
    private readonly ReplayWire.Roster? roster;
    private int closed;
    public int ApplicationSends { get; private set; }
    public int ReadySends { get; private set; }
    public int BoardingSends { get; private set; }
    public int HelloSends { get; private set; }
    public int SceneSends { get; private set; }
    public int JoinSends { get; private set; }
    internal int WalkSends { get; private set; }
    internal int LobbyChatSends { get; private set; }
    public int NativeAllocations => 0;
    private int holdReceiveDrain;
    private readonly TaskCompletionSource<bool> receiveHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource<bool> ReleaseReceive { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public ReplayDatagrams(int self, byte player, string scenario)
    { this.self = self; this.player = player; this.scenario = scenario; }
    internal ReplayDatagrams(int self, byte player, ReplayWire.Roster roster)
        : this(self, player, "valid") { this.roster = roster; }
    public ValueTask ConnectAsync(IPEndPoint ignored, CancellationToken token)
    { token.ThrowIfCancellationRequested(); return ValueTask.CompletedTask; }
    public async ValueTask<byte[]> ReceiveAsync(CancellationToken token)
    {
        var packet = await inbound.Reader.ReadAsync(token);
        if (Volatile.Read(ref holdReceiveDrain) != 0)
        {
            // Replay-only barrier inside the actual owned source receive operation.
            // Cancellation cannot pretend this receive returned before explicit release.
            receiveHeld.TrySetResult(true);
            await ReleaseReceive.Task;
            token.ThrowIfCancellationRequested();
        }
        return packet;
    }
    public Task HoldReceiveAsync()
    {
        Volatile.Write(ref holdReceiveDrain, 1);
        // Wake an already pending read, or cover the gap before the next read. This
        // synthetic ACK never goes over a socket and is not an application send.
        OfferRaw([10, 0, 0]);
        return receiveHeld.Task;
    }
    public ValueTask SendAsync(ReadOnlyMemory<byte> bytes, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (Volatile.Read(ref closed) != 0) throw new ObjectDisposedException(nameof(ReplayDatagrams));
        var data = bytes.ToArray();
        if (data.Length < 1) throw new InvalidOperationException("Empty source output.");
        if (data[0] is 8 or 1 or 12)
        {
            if (data.Length < 3) throw new InvalidOperationException("Invalid source header.");
            OfferRaw([10, data[1], data[2]]);
        }
        if (data[0] == 8) { HelloSends++; return ValueTask.CompletedTask; }
        if (data[0] is 9 or 10 or 12) return ValueTask.CompletedTask;
        if (scenario is "private-room" or "private-match")
        {
            const int game = LanAdmissionProfile.GameCode;
            if (data[0] == 0 && data.AsSpan(1).SequenceEqual(ReplayWire.ExpectedStep()))
            { ++WalkSends; return ValueTask.CompletedTask; }
            if (data[0] != 1) throw new InvalidOperationException("Unexpected assisted datagram.");
            var command = data.AsSpan(3);
            if (command.SequenceEqual(PeerCodec.JoinGame(game)))
            {
                ++JoinSends;
                if (scenario == "private-match") OfferBody(ReplayWire.PrivateRoomNotice());
                OfferBody(ReplayWire.PrivateJoined(self));
                if (scenario == "private-match") OfferBody(ReplayWire.PrivateRoomNotice());
            }
            else if (command.SequenceEqual(PeerCodec.SceneChange(game, self)))
            { ++SceneSends; OfferBody(ReplayWire.PrivateFrame(ReplayWire.Lobby(self, player, true))); }
            else if (command.SequenceEqual(ReplayWire.ExpectedCosmetic(5)))
                OfferBody(ReplayWire.PrivateName());
            else if (scenario == "private-match" && command.SequenceEqual(ReplayWire.ExpectedCosmetic(7)))
            { if (ApplicationSends != 3) throw new InvalidOperationException("Unexpected color order."); }
            else if (scenario == "private-match" && command.SequenceEqual(ReplayWire.ExpectedAppearance()))
            {
                if (ApplicationSends != 4) throw new InvalidOperationException("Unexpected profile order.");
                OfferBody(ReplayWire.PrivateRoomNotice());
            }
            else if (scenario == "private-room" && command.SequenceEqual(ReplayWire.ExpectedCosmetic(7)))
            {
                OfferBody(ReplayWire.PrivateFrame(ReplayWire.Start()));
                OfferBody(ReplayWire.PrivateFrame(ReplayWire.Ship(false)));
            }
            else if (scenario == "private-match" && command.SequenceEqual(ReplayWire.ExpectedBoarding()))
                ++BoardingSends;
            else if (scenario == "private-match" && command.SequenceEqual(ReplayWire.ExpectedLobbyChat()))
                ++LobbyChatSends;
            else if (command.SequenceEqual(PeerCodec.Ready(game, self)))
            {
                ++ReadySends;
                if (scenario == "private-match")
                {
                    OfferBody(ReplayWire.PrivateObject(80, 254));
                    OfferBody(ReplayWire.PrivateObject(83, player));
                }
                OfferBody(ReplayWire.PrivateReset(self));
                OfferBody(ReplayWire.PrivateFrame(ReplayWire.AfterReady(player)));
            }
            else throw new InvalidOperationException("Unexpected private command.");
            ++ApplicationSends;
            return ValueTask.CompletedTask;
        }
        if (data[0] != 1) throw new InvalidOperationException("No unreliable application route.");
        var body = data.AsSpan(3).ToArray();
        ApplicationSends++;
        if (body.AsSpan().SequenceEqual(PeerCodec.JoinGame(ReplayWire.Code)))
        { JoinSends++; OfferBody(roster?.Joined(self) ?? ReplayWire.Joined(self)); }
        else if (body.AsSpan().SequenceEqual(PeerCodec.SceneChange(ReplayWire.Code, self)))
        {
            SceneSends++;
            if (roster is null) OfferBody(ReplayWire.Lobby(self, player));
            else foreach (var part in roster.LobbyParts) OfferBody(part);
            OfferBody(ReplayWire.Start());
            if (scenario != "start-only") OfferBody(ReplayWire.Ship(scenario == "malformed"));
        }
        else if (body.AsSpan().SequenceEqual(PeerCodec.Ready(ReplayWire.Code, self)))
        {
            ReadySends++;
            // The fake EHR host deliberately assigns role/tasks only after actual self Ready.
            // Role/tasks traverse the reducer; only own allowlisted options/motion enter IPC.
            if (roster is not null) OfferBody(roster.AssignmentsAndMotion);
            else OfferBody(ReplayWire.AfterReady(player).Concat(ReplayWire.GeneralOptions(player,1f))
                .Concat(ReplayWire.Motion(2,(ushort)(10000+player),32767)).ToArray());
        }
        else throw new InvalidOperationException("Unexpected application output.");
        return ValueTask.CompletedTask;
    }
    public void OfferBody(byte[] body)
    {
        // The replay driver and the in-process host can both write. Publish
        // reliable messages in the same order as their assigned sequence.
        lock (ordering)
        {
            var id = checked(++nonce);
            OfferRaw(new byte[] {1, (byte)(id >> 8), (byte)id}.Concat(body).ToArray());
        }
    }
    private void OfferRaw(byte[] body)
    {
        if (body.Length > 1206 || !inbound.Writer.TryWrite(body))
            throw new InvalidOperationException("Replay ingress bound.");
    }
    public void EndRound() => OfferBody(ReplayWire.End());
    public void Close() { Interlocked.Exchange(ref closed, 1); }
    public void Dispose() => Close();
}

internal sealed class ReplayClock : IClientClock, ITransportClock
{
    private sealed class Entry : IDisposable
    {
        public required long Due;
        public required Action Fire;
        public bool Cancelled;
        public void Dispose() => Cancelled = true;
    }
    private readonly object sync = new();
    private readonly List<Entry> entries = [];
    private long milliseconds;
    public long Milliseconds { get { lock (sync) return milliseconds; } }
    public TimeSpan Now => TimeSpan.FromMilliseconds(Milliseconds);
    public IDisposable Schedule(TimeSpan delay, Action callback)
    {
        if (delay <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(delay));
        lock(sync)
        {
            var entry = new Entry { Due = checked(milliseconds + (long)delay.TotalMilliseconds), Fire = callback };
            entries.Add(entry); return entry;
        }
    }
    public async ValueTask DelayAsync(int delay, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var scheduled = Schedule(TimeSpan.FromMilliseconds(delay), () => done.TrySetResult(true));
        using var registration = token.Register(() => done.TrySetCanceled(token));
        await done.Task;
    }
    public void Advance(int delta)
    {
        if (delta < 0 || delta > 60000) throw new ArgumentOutOfRangeException(nameof(delta));
        Entry[] due;
        lock(sync)
        {
            milliseconds = checked(milliseconds + delta);
            due = entries.Where(e => e.Due <= milliseconds && !e.Cancelled).ToArray();
            entries.RemoveAll(e => e.Cancelled || e.Due <= milliseconds);
        }
        foreach (var entry in due) if (!entry.Cancelled) entry.Fire();
    }
}

internal sealed class ReplayReaders : ObjectPool<MessageReader>
{
    public override MessageReader Get() => new(this);
    public override void Return(MessageReader reader) => reader.Reset();
}

// Source-layout fixture writer. Values are deliberately private to this fake wire endpoint.
// None are observations, model inputs or evidence of actual native initialization.
internal static class ReplayWire
{
    public const int Code = 0x12345678;
    private static byte[] Raw(Action<BinaryWriter> fill)
    { using var s = new MemoryStream(); using(var w = new BinaryWriter(s, Encoding.UTF8, true)) fill(w); return s.ToArray(); }
    private static byte[] Frame(byte tag, Action<BinaryWriter> fill) => Raw(w =>
    { var body = Raw(fill); w.Write(checked((ushort)body.Length)); w.Write(tag); w.Write(body); });
    private static void Packed(BinaryWriter w, int value)
    { uint n = unchecked((uint)value); while(n >= 128) { w.Write((byte)(n | 128)); n >>= 7; } w.Write((byte)n); }
    private static void Text(BinaryWriter w, string value)
    { var bytes = Encoding.UTF8.GetBytes(value); Packed(w,bytes.Length); w.Write(bytes); }
    private static byte[] Data(params byte[][] children) => Frame(5,w => { w.Write(Code); foreach(var c in children) w.Write(c); });
    private static byte[] Spawn(int prefab,int owner,int id,byte[] body,byte flags=0) => Frame(4,w =>
    { Packed(w,prefab); Packed(w,owner); w.Write(flags); Packed(w,1); Packed(w,id); w.Write(Frame(1,p => p.Write(body))); });
    public static byte[] Joined(int self) => Frame(7,w =>
    {
        w.Write(Code); w.Write(self); w.Write(1); Packed(w,1); Packed(w,1); Text(w,"Host");
        w.Write(Frame(2,p => Text(p,"Steam"))); Packed(w,1); Text(w,""); Text(w,"");
    });
    public static byte[] Start() => Frame(2,w => w.Write(Code));
    internal static byte[] PrivateFrame(byte[] frame)
    {
        BitConverter.GetBytes(LanAdmissionProfile.GameCode).CopyTo(frame, 3);
        return frame;
    }
    internal static byte[] PrivateRoomNotice() => Frame(0, w => w.Write(LanAdmissionProfile.GameCode));
    internal static byte[] PrivateJoined(int self) => Frame(7,w =>
    {
        w.Write(LanAdmissionProfile.GameCode); w.Write(self); w.Write(1); Packed(w,2);
        foreach (int id in new[] { 1, 3 })
        {
            Packed(w,id); Text(w,"Member"); w.Write(Frame(255,p => Text(p,"")));
            Packed(w,1); Text(w,""); Text(w,"");
        }
    });
    internal static byte[] PrivateName() => PrivateFrame(Data(Frame(2,w =>
    { Packed(w,300); w.Write((byte)6); w.Write((uint)100000); Text(w,"EHRAI01"); })));
    // Match the length of an EHR result after a ten-seat Local game. This
    // synthetic text is ignored in the lobby, before any discussion exists.
    internal static byte[] PrivateSummary(int self) => Frame(6,w =>
    {
        w.Write(LanAdmissionProfile.GameCode); Packed(w,self);
        w.Write(Frame(2,p => { Packed(p,400); p.Write((byte)13); Text(p, new string('x', 1154)); }));
    });
    // Two server-owned scene props. The second displays this guest's
    // player number and must not replace its real control or transform.
    internal static byte[] PrivateObject(int first, int display) => PrivateFrame(Data(Frame(4, w =>
    {
        Packed(w, 4); Packed(w, -2); w.Write((byte)0); Packed(w, 3);
        Packed(w, first); w.Write(Frame(1, p => { p.Write((byte)0); p.Write((byte)display); }));
        Packed(w, first + 1); w.Write(Frame(1, _ => {}));
        Packed(w, first + 2); w.Write(Frame(1, p => p.Write(new byte[6])));
    })));
    internal static byte[] PrivateReset(int self) => Frame(6,w =>
    {
        w.Write(LanAdmissionProfile.GameCode); Packed(w,self);
        w.Write(Frame(2,p => { Packed(p,300); p.Write((byte)12); Packed(p,300); p.Write(4); }));
    });
    internal const string VoiceFixture = "Test lobby message 31.";
    internal static byte[] ExpectedBoarding() => PrivateFrame(Data(Frame(2, w =>
    {
        Packed(w, 800); w.Write((byte)35); w.Write((byte)143); Packed(w, 300); w.Write((byte)0);
    })));
    internal static byte[] ExpectedLobbyChat() => Frame(5, w =>
    {
        w.Write(LanAdmissionProfile.GameCode);
        w.Write(Frame(2,p => { Packed(p,300); p.Write((byte)13); Text(p,VoiceFixture); }));
    });
    internal static byte[] ExpectedAppearance() => Frame(5, w =>
    {
        w.Write(LanAdmissionProfile.GameCode);
        w.Write(Frame(2,p => { Packed(p,300); p.Write((byte)38); Packed(p,1); }));
        byte call = 39;
        foreach (var id in new[] { "hat_EmptyHat", "skin_EmptySkin", "pet_EmptyPet", "visor_EmptyVisor", "nameplate_NoPlate" })
            w.Write(Frame(2,p => { Packed(p,300); p.Write(call++); Text(p,id); p.Write((byte)1); }));
    });
    internal static byte[] ExpectedCosmetic(byte call) => Frame(6,w =>
    {
        w.Write(LanAdmissionProfile.GameCode); Packed(w,1);
        w.Write(Frame(2,p => { Packed(p,300); p.Write(call);
            if (call == 5) Text(p,"EHRAI01"); else p.Write((byte)1); }));
    });
    internal static byte[] ExpectedStep() => PrivateFrame(Data(Frame(1,w =>
    {
        Packed(w,302); w.Write((ushort)3); Packed(w,16);
        for (int i=1; i<=16; ++i)
        { w.Write(PeerCodec.QuantizeCoordinate(Math.Min(6,i)/30f)); w.Write((ushort)32767); }
    })));
    public static byte[] End() => Frame(8,w => {w.Write(Code); w.Write((byte)0); w.Write((byte)0);});
    public static byte[] Lobby(int self, byte player, bool local = false) => Data(
        Frame(4,w =>
        {
            Packed(w,4); Packed(w,self); w.Write((byte)1); Packed(w,3);
            Packed(w,300); w.Write(Frame(1,p => { p.Write((byte)1); p.Write(player); }));
            Packed(w,301); w.Write(Frame(1,_ => {}));
            Packed(w,302); w.Write(Frame(1,p => {p.Write((ushort)1);p.Write((ushort)32767);p.Write((ushort)32767);}));
        }),
        Spawn(11,-2,100000,Raw(w =>
        {
            w.Write(player); Packed(w,self); w.Write((byte)1); w.Write((byte)0); Text(w,"Self"); Packed(w,0);
            for(int i=0;i<5;i++) Text(w,""); for(int i=0;i<5;i++) w.Write((byte)0);
            Packed(w,1); w.Write((byte)0); w.Write((ushort)0); w.Write((byte)0); w.Write((byte)0); Text(w,"");Text(w,"");
        })),
        Frame(4,w =>
        {
            Packed(w,4); Packed(w,1); w.Write((byte)1); Packed(w,3);
            Packed(w,400); w.Write(Frame(1,p => {p.Write((byte)1);p.Write((byte)9);}));
            Packed(w,401); w.Write(Frame(1,_ => {}));
            Packed(w,402); w.Write(Frame(1,p => p.Write(new byte[6])));
        }),
        Spawn(10,-2,900,Frame(4,w =>
        {
            var options = Options();
            if (local) options[0] = checked((byte)(options.Length - 1));
            w.Write(options);
        })));
    public static byte[] AfterReady(byte player) => Data(
        Frame(2,w => {Packed(w,400);w.Write((byte)108);w.Write(player);Packed(w,130);w.Write((byte)0);}),
        Frame(2,w => {Packed(w,100000);w.Write((byte)29);Packed(w,2);w.Write(new byte[]{0,1});}));
    public static byte[] Motion(ushort sequence, ushort x, ushort y) => Data(
        Frame(1,w => {Packed(w,302);w.Write(sequence);Packed(w,1);w.Write(x);w.Write(y);}));
    public static byte[] Snap(ushort sequence, ushort x, ushort y) => Data(
        Frame(2,w => {Packed(w,302);w.Write((byte)21);w.Write(x);w.Write(y);w.Write(sequence);}));
    public static byte[] GeneralOptions(byte player, float speed, float cooldown = 17.5f) => Data(
        Frame(2,w => {Packed(w,400);w.Write((byte)128);w.Write(player);Packed(w,130);
            w.Write(false);Packed(w,-1);w.Write(cooldown);w.Write(speed);}));
    // Self-test only. All receivers get the same host, net IDs, assignments and
    // motion stream. Only Joined's recipient and list of other clients vary.
    internal sealed class Roster
    {
        private readonly (int Client, byte Player)[] bots;
        internal byte[][] LobbyParts { get; }
        internal byte[] AssignmentsAndMotion { get; }
        internal Roster((int Client, byte Player)[] entries)
        {
            bots = entries.ToArray();
            if (bots.Length is < 1 or > 15) throw new ArgumentOutOfRangeException(nameof(entries));
            var spawns = new List<byte[]>();
            var updates = new List<byte[]>();
            foreach (var (client, player) in bots.Append((1, (byte)9)))
            {
                int control = client == 1 ? 400 : 1000 + client * 3;
                spawns.Add(Frame(4, w =>
                {
                    Packed(w,4); Packed(w,client); w.Write((byte)1); Packed(w,3);
                    Packed(w,control); w.Write(Frame(1,p => { p.Write((byte)1); p.Write(player); }));
                    Packed(w,control+1); w.Write(Frame(1,_ => {}));
                    Packed(w,control+2); w.Write(Frame(1,p => p.Write(new byte[6])));
                }));
                spawns.Add(Spawn(11,-2,100000+client,Raw(w =>
                {
                    w.Write(player); Packed(w,client); w.Write((byte)1); w.Write((byte)0);
                    Text(w,client == 1 ? "Host" : $"AI{client}"); Packed(w,0);
                    for (int i=0;i<5;i++) Text(w,"");
                    for (int i=0;i<5;i++) w.Write((byte)0);
                    Packed(w,1); w.Write((byte)0); w.Write((ushort)0);
                    w.Write((byte)0); w.Write((byte)0); Text(w,""); Text(w,"");
                })));
                updates.Add(Frame(2,w =>
                { Packed(w,100000+client); w.Write((byte)29); Packed(w,1); w.Write(player); }));
            }
            spawns.Add(Spawn(10,-2,900,Frame(4,w => w.Write(Options((byte)(bots.Length+1))))));
            LobbyParts = spawns.Chunk(16).Select(part => Data(part)).ToArray();
            AssignmentsAndMotion = Data(updates.ToArray()).Concat(Motion(2,10000)).ToArray();
        }
        internal byte[] Joined(int self) => Frame(7,w =>
        {
            w.Write(Code); w.Write(self); w.Write(1); Packed(w,bots.Length);
            foreach (int client in bots.Select(b => b.Client).Prepend(1).Where(c => c != self))
            {
                Packed(w,client); Text(w,client == 1 ? "Host" : $"AI{client}");
                w.Write(Frame(2,p => Text(p,"Steam"))); Packed(w,1); Text(w,""); Text(w,"");
            }
        });
        internal byte[] Motion(ushort sequence, int offset) => Data(bots.Reverse().Select(b =>
            Frame(1,w =>
            {
                Packed(w,1000+b.Client*3+2); w.Write(sequence); Packed(w,1);
                w.Write(checked((ushort)(offset+b.Player))); w.Write((ushort)32767);
            })).ToArray());
    }
    private static byte[] Options(byte maxPlayers = 15) => Raw(w =>
    {
        Packed(w,0); w.Write((byte)12); w.Write(Frame(0,b =>
        {
            b.Write(new byte[]{1,0,100,maxPlayers}); b.Write((uint)256); b.Write((byte)0);
            b.Write(1f);b.Write(1f);b.Write(1.5f);b.Write(30f);
            b.Write(new byte[]{1,1,2});b.Write(1);b.Write(new byte[]{2,1});b.Write(15);b.Write(120);
            b.Write(new byte[]{0,15,1,1,0,1,2});Packed(b,0);
        }));
    });
    public static byte[] Ship(bool malformed) => Data(Spawn(0,-2,800,Raw(w =>
    {
        w.Write(Frame(3,p => {p.Write(73.25f);Packed(p,0);}));
        w.Write(Frame(7,p => p.Write(new byte[]{11,5,127})));
        w.Write(Frame(8,p => {p.Write(42.5f);Packed(p,0);}));
        w.Write(Frame(10,p => Packed(p,0)));
        w.Write(Frame(11,p => p.Write((byte)0)));
        w.Write(Frame(14,p => p.Write((byte)0)));
        w.Write(Frame(16,p => p.Write(Enumerable.Repeat((byte)1,13).ToArray())));
        w.Write(Frame(17,p => p.Write(12.25f)));
        if (!malformed) w.Write(Frame(37,p => {Packed(p,0);Packed(p,0);}));
    })));
}
