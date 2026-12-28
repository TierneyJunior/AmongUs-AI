namespace EHR.LightweightPeer;

public static partial class PeerCodec
{
    // A separate consumer for a single PC 7489 Local guest. The diagnostic decoder
    // stays exhaustive. Here unneeded length-delimited presentation and object data
    // never enter the decision process. A rejected packet retires this connection.
    internal sealed partial class PrivateRecipient(int expectedHost, int slot, ReactorMapClient? modules = null,
        PositionAxis? horizontal = null, PositionAxis? vertical = null)
    {
        private readonly PositionAxis xpos = horizontal ?? new(-50, 50);
        private readonly PositionAxis ypos = vertical ?? new(-50, 50);
        internal const int Code = 32;
        private readonly HashSet<int> members = new();
        private readonly Dictionary<uint, (int client, int player, uint physics, uint transform)> speakers = new();
        private readonly Dictionary<uint, (int client, int player)> infos = new();
        private readonly Queue<Utterance> inbox = new();
        private int subject = -1;
        private long utterance;
        // Each peer keeps a short window of public lobby chat that it
        // received. It never enters the match inbox or operator history.
        private readonly Queue<Utterance> lobbyChat = new();
        // Color changes this guest received while waiting, keyed by the
        // current character. Never guess a color from a seat or player ID.
        private readonly Dictionary<uint, int> lobbySuits = new();
        internal int LobbySuit => lobbySuits.GetValueOrDefault(Control, -1);
        internal long LobbyVersion { get; private set; }
        internal void ForgetLobby()
        {
            if (lobbyChat.Count != 0) ++LobbyVersion;
            lobbyChat.Clear();
        }
        internal Utterance[] LobbyLines(long now) =>
            lobbyChat.Where(x => now - x.Tick is >= 0 and <= 45000).ToArray();
        private readonly Queue<(long At, string Code)> notices = new();
        private uint titled;
        private long titleAt;
        private long alertStarted, alertEnded;
        private string title = "";
        private static readonly System.Text.RegularExpressions.Regex markup =
            new("<[^>]{1,160}>", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        internal string[] Notices(long now)
        {
            while (notices.Count != 0 && now - notices.Peek().At > 7400) notices.Dequeue();
            return notices.Select(n => n.Code).Distinct().ToArray();
        }
        internal void ClearNotices()
        {
            notices.Clear();
            clues.Clear();
            quiz = null;
            sum = null;
            shieldAt = 0;
            alertStarted = alertEnded = 0;
            titled = 0;
            title = "";
        }
        private void Notice(string value, bool addressed, long now)
        {
            if (value.Length > 2300) return;
            string text = markup.Replace(value, "").ToLowerInvariant();
            ReadChallenge(title, text, addressed, now);
            if (addressed) Interpret(title, text, now);
            // System notices are titled chat envelopes on this build. Never
            // attribute them to the public player whose object EHR borrowed.
            string cue = (title, text) switch
            {
                _ when title.Contains("exorcist") && !text.Contains("over") => "silence",
                _ when title.Contains("daybreak") => "daybreak",
                _ when !addressed => "",
                _ when Meeting != 0 && string.IsNullOrWhiteSpace(text) &&
                    title.Contains("you hold the winning briefcase") => "case-full",
                _ when Meeting != 0 && string.IsNullOrWhiteSpace(text) &&
                    title.Contains("you hold an empty briefcase") => "case-empty",
                _ when title.Contains("oracle vision") && text.Contains("appears to be") =>
                    text.Contains("crewmate") ? "maybe-crew" : text.Contains("neutral") ? "maybe-neutral" : "maybe-evil",
                _ when title.Contains("inspector") && text.Contains("same team") =>
                    text.Contains("not in the same team") ? "different" : "similar",
                _ when title.Contains("crystal ball") && (text.Contains("killing") || text.Contains("conceal")) => "maybe-evil",
                _ when title.Contains("crystal ball") => "fortune",
                _ when title.Contains("negotiator") && text.Contains("pick one") => "negotiat",
                _ when title.Contains("underworld") && text.Contains("/ms") => "medium",
                _ when title.Contains("underworld") && text.Contains("denying") => "denied",
                _ when title.Contains("underworld") => "contact",
                _ when title.Contains("jail") => "jail",
                _ when title.Contains("death note") => "notebook",
                _ when title.Contains("quiz master") && text.Contains("answer") => "question",
                _ when text.Contains("out of uses") => "empty",
                _ when text.Contains("decree") => "decree",
                _ when text.Contains("successfully") && text.Contains("target") => "marked",
                _ when text.Contains("suspicious") => "suspicious",
                _ => ""
            };
            if (cue.Length == 0) return;
            if (notices.Count >= 12) notices.Dequeue();
            notices.Enqueue((now, cue));
        }
        internal int Client { get; private set; } = -1;
        internal int Player { get; private set; } = -1;
        internal int MemberCount => members.Count;
        internal void CopyTransportIds(Span<int> buffer)
        {
            int i = 0;
            foreach (int id in members) buffer[i++] = id;
        }
        internal uint Control { get; private set; }
        internal uint Transform { get; private set; }
        internal uint Physics { get; private set; }
        internal uint Info { get; private set; }
        internal uint Ship { get; private set; }
        // A prefab number is not a map ID. Remember only server-owned roots
        // seen in this round. The Local host must independently confirm its
        // actual ShipStatus.NetId before any ready message or player action.
        private readonly HashSet<uint> roots = new();
        internal bool ConfirmShip(uint current)
        {
            if (!Started || Ended || Departed || current == 0) return false;
            if (Ship == 0 && roots.Contains(current)) Ship = current;
            return Ship == current;
        }
        internal uint Meeting { get; private set; }
        internal string? PersonalGhost { get; private set; }
        internal bool ResultSeen { get; private set; }
        internal void RetireMeeting(uint confirmed)
        {
            if (confirmed == 0 || confirmed != Meeting) return;
            Meeting = 0;
            ResultSeen = false;
            inbox.Clear();
            ClearNotices();
        }
        internal int Generation { get; private set; }
        internal long RoomNotice { get; private set; }
        internal bool Started { get; private set; }
        internal bool Ended { get; private set; }
        internal bool Waiting { get; private set; }
        internal bool Named { get; private set; }
        internal bool Colored { get; private set; }
        internal bool Departed { get; private set; }
        internal bool Owned => !Departed && !Ended && Client >= 0 && Client != expectedHost &&
            Control != 0 && Physics != 0 && Transform != 0 && Info != 0 && Player >= 0 && subject == Player;
        internal int EndReason { get; private set; } = -1;
        internal byte[]? Assignment { get; private set; }
        internal sealed record Utterance(long Sequence, long Tick, uint Meeting, int Player, string Text,
            int Color = -1);
        internal Utterance[] TakeSpeech(uint current, long now)
        {
            var batch = new List<Utterance>();
            while (inbox.TryDequeue(out var line))
                if (current != 0 && current == Meeting && line.Meeting == current && now - line.Tick is >= 0 and <= 12000)
                    batch.Add(line);
            return batch.ToArray();
        }

        private static void Check(bool ok, string reason)
        {
            if (!ok) throw new PeerProtocolException(reason);
        }

        private int rootType, partType, bodyLength;
        // Record only the envelope type, byte count and a finite diagnostic
        // category. Do not log body bytes, player metadata or exception text.
        internal string Rejection(PeerProtocolException error)
        {
            string kind = error.Message switch
            {
                "Duplicate joined client ID." => "duplicate",
                "Invalid private roster." => "count",
                "Unexpected trailing bytes." => "suffix",
                "object-id" => "object-id",
                "character" => "character",
                "prop-owner" or "prop-shape" or "prop-target" or "prop-flags" or "prop-early" => error.Message,
                "initial-tag" => "component",
                "info-structure" => "info",
                "Truncated field." => "short",
                "Truncated message frame." => "length",
                "JoinedGame unknown platform tag." or "JoinGame unknown platform tag." => "platform",
                "JoinedGame unknown platform layout." or "JoinGame unknown platform layout." => "platform-shape",
                "String exceeds byte limit." => "text-length",
                _ => "schema"
            };
            return $"frame-{rootType}-{partType}-{bodyLength}-{kind}";
        }

        internal void Receive(ReadOnlyMemory<byte> data, bool reliable, long now)
        {
            rootType = partType = bodyLength = 0;
            Check(data.Length is > 0 and <= ProtocolProfile.MaxMessageBytes, "packet-size");
            var wire = new WireReader(data);
            int events = 0;
            while (wire.Remaining != 0)
            {
                var (tag, b) = wire.Frame();
                rootType = tag;
                partType = 0;
                bodyLength = b.Remaining;
                Check(++events <= ProtocolProfile.MaxEvents, "event-count");
                if (tag == 7)
                {
                    var joined = ReadJoined(b, Code, assisted: true);
                    Check(reliable && joined.Code == Code && joined.HostId == expectedHost && joined.LocalHostMarker &&
                        joined.ClientId != expectedHost && joined.Clients.Contains(expectedHost) &&
                        (Client < 0 || Ended), "local-join");
                    members.Clear();
                    speakers.Clear();
                    lobbySuits.Clear();
                    infos.Clear();
                    inbox.Clear();
                    ClearNotices();
                    Client = joined.ClientId;
                    foreach (int other in joined.Clients) members.Add(other);
                    members.Add(Client);
                    Player = subject = -1;
                    Control = Transform = Physics = Info = Ship = Meeting = 0;
                    roots.Clear();
                    // A Local code refresh can precede Joined in the same
                    // receive batch. Keep its timestamp until a newer pose.
                    ResultSeen = false;
                    Started = Ended = Waiting = Named = Colored = false;
                    PersonalGhost = null;
                    Assignment = null;
                    ++Generation;
                }
                else if (tag == 1)
                {
                    var arrival = ReadPeerJoined(b, Code);
                    Check(reliable && arrival.Code == Code && arrival.HostId == expectedHost &&
                        arrival.ClientId != Client && !Started, "local-arrival");
                    members.Add(arrival.ClientId);
                    Check(members.Count <= 15, "local-capacity");
                }
                else
                {
                    Check(b.Int32() == Code, "wrong-room");
                    switch (tag)
                    {
                        case 0:
                            // Local can also repeat its code during admission.
                            // This is only a freshness barrier. It grants no
                            // identity, membership, host status or ownership.
                            Check(!Started && !Ended && !Departed && b.Remaining == 0, "unexpected-room-code");
                            RoomNotice = now;
                            break;
                        case 2:
                            Check(reliable && Owned && !Started, "unbound-start");
                            Started = true;
                            break;
                        case 4:
                            int removed = b.Int32();
                            Check(reliable && b.Int32() == expectedHost && removed != expectedHost, "host-replaced");
                            _ = b.Byte();
                            if (removed == Client) Departed = true;
                            Remove(removed);
                            break;
                        case 5: case 6:
                            int? target = tag == 6 ? b.PackedInt32() : null;
                            if (target.HasValue && target != Client || Ended || Departed) continue;
                            while (b.Remaining > 0)
                            {
                                var (kind, item) = b.Frame();
                                partType = kind;
                                bodyLength = item.Remaining;
                                Check(++events <= ProtocolProfile.MaxEvents, "event-count");
                                if (!reliable) continue;
                                switch (kind)
                                {
                                    case 4:
                                        var spawn = ReadSpawn(Code, target, item,
                                            OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation);
                                        if (modules != null && spawn.SpawnType == 4 && spawn.Owner != expectedHost)
                                            modules.OnSpawn(item, spawn.Owner == Client && spawn.Flags == 1);
                                        item.End();
                                        Spawn(spawn);
                                        break;
                                    case 5:
                                        Despawn(item.PackedUInt32());
                                        item.End();
                                        break;
                                    case 2: Rpc(item, target == null, now); break;
                                }
                            }
                            break;
                        case 8:
                            Check(Started && reliable, "unexpected-end");
                            PersonalGhost = null;
                            EndReason = b.Byte();
                            _ = b.Bool();
                            Started = Named = Colored = false;
                            Ended = true;
                            RetireMeeting(Meeting);
                            Ship = 0;
                            roots.Clear();
                            Assignment = null;
                            inbox.Clear();
                            break;
                        case 10:
                            Check(b.Byte() == 1 && !b.Bool(), "public-room");
                            break;
                        case 11:
                            if (b.PackedInt32() == Client) Departed = true;
                            _ = b.Bool();
                            break;
                        case 12:
                            Check(reliable && Ended && b.Int32() == Client, "unexpected-wait");
                            Waiting = true;
                            break;
                        default: throw new PeerProtocolException("root-" + tag);
                    }
                }
                b.End();
            }
        }

        private void Remove(int client)
        {
            members.Remove(client);
            foreach (var id in speakers.Where(p => p.Value.client == client).Select(p => p.Key).ToArray())
            {
                lobbySuits.Remove(id);
                speakers.Remove(id);
            }
            foreach (var id in infos.Where(p => p.Value.client == client).Select(p => p.Key).ToArray())
                infos.Remove(id);
        }

        private void Despawn(uint id)
        {
            if (id != 0 && (id == Control || id == Info || id == Transform || id == Physics)) Departed = true;
            RetireMeeting(id);
            roots.Remove(id);
            if (id == Ship) Ship = 0;
            lobbySuits.Remove(id);
            speakers.Remove(id);
            infos.Remove(id);
        }

        private void Spawn(SpawnEvent e)
        {
            var parts = e.Components;
            Check(parts.All(part => part.Tag == 1), "initial-tag");
            var id = parts[0].NetId;
            var r = new WireReader(parts[0].InitialData);
            if (Started && e.SpawnType is not (0 or 1 or 4 or 11) && e.Owner == -2 && e.Flags == 0 &&
                e.To == null && roots.Count < 64) roots.Add(id);
            switch (e.SpawnType)
            {
                case 4:
                    // EHR creates flags, snowballs and cosmetic bodies with
                    // SpawnFlags.None. The two presentation bytes can mirror
                    // a real player. Never interpret them as an identity.
                    if (e.Flags == 0)
                    {
                        Check(Started && !Ended, "prop-early");
                        Check(e.To == null, "prop-target");
                        Check(e.Owner == -2, "prop-owner");
                        Check(parts.Length == 3 && parts[0].InitialData.Length == 2 &&
                            parts[1].InitialData.Length == 0 && parts[2].InitialData.Length == 6, "prop-shape");
                        foreach (var part in parts)
                        {
                            uint net = part.NetId;
                            Check(net != Ship && net != Meeting && !roots.Contains(net) &&
                                !infos.ContainsKey(net) && !speakers.ContainsKey(net) &&
                                !speakers.Values.Any(x => net == x.physics || net == x.transform), "object-id");
                        }
                        break;
                    }
                    Check(e.Flags == 1 && e.Owner >= 0, "prop-flags");
                    Check(parts.Length == 3 && members.Contains(e.Owner) &&
                        parts[1].InitialData.Length == 0 && parts[2].InitialData.Length == 6, "character");
                    _ = r.Bool();
                    int actor = r.Byte();
                    r.End();
                    var character = (e.Owner, actor, parts[1].NetId, parts[2].NetId);
                    if (speakers.TryGetValue(id, out var prior))
                    {
                        Check(!Started && prior == character, "owner-conflict");
                        break;
                    }
                    Check(actor < 15 && speakers.Count < 15 &&
                        !speakers.Values.Any(s => s.client == e.Owner || s.player == actor) &&
                        speakers.TryAdd(id, character), "ambiguous-character");
                    if (e.Owner != Client) break;
                    Check(Control == 0 && (subject == -1 || actor == subject), "own-control");
                    Control = id;
                    Physics = parts[1].NetId;
                    Transform = parts[2].NetId;
                    Player = actor;
                    break;
                case 11:
                    Check(parts.Length == 1 && e.Flags == 0 && e.Owner == -2, "info-structure");
                    int player = r.Byte(), client = r.PackedInt32();
                    Check(player < 15, "info-player-range");
                    Check(members.Contains(client), client < 0 ? "info-unassigned" : "info-nonmember");
                    // The targeted scene snapshot and the spawn broadcast can
                    // overlap. Dedupe only the exact same network identity
                    // in this generation, never a name, seat or player alone.
                    if (infos.TryGetValue(id, out var old))
                    {
                        Check(!Started && old == (client, player), "owner-conflict");
                        break;
                    }
                    Check(infos.Count < 15, "info-overflow");
                    Check(!infos.Values.Any(s => s.client == client || s.player == player), "info-conflict");
                    infos.Add(id, (client, player));
                    if (client != Client) break;
                    Check(Info == 0 && (Player == -1 || Player == player), "own-info");
                    subject = player;
                    Info = id;
                    break;
                case 0: case 1:
                    Check(Started && parts.Length == 1 && e.Owner == -2 && e.Flags == 0, "match-object");
                    if (e.SpawnType == 0) { Check(Ship == 0, "second-ship"); Ship = id; }
                    else
                    {
                        Check(Meeting == 0, "second-meeting");
                        Meeting = id; ResultSeen = false; inbox.Clear(); ClearNotices();
                    }
                    break;
            }
        }

        private void Rpc(WireReader r, bool broadcast, long now)
        {
            uint source = r.PackedUInt32();
            byte call = r.Byte();
            if (call == byte.MaxValue && modules != null && !Started && source != 0 &&
                speakers.TryGetValue(source, out var sender) && sender.client == expectedHost)
            {
                modules.OnHostMap(r, now);
                return;
            }
            if (!Owned || source == 0) return;
            if (Started && source == Control && call == 44)
            {
                // Pinned RoleTypes on the guest's own SetRole. A prospective
                // EHR assignment is not evidence that a ghost button exists.
                PersonalGhost = null;
                if (r.Remaining != 3) return;
                var role = r.UInt16();
                _ = r.Bool();
                PersonalGhost = role switch
                {
                    4 => "GuardianAngel", 6 => "CrewmateGhost",
                    7 => "ImpostorGhost", 21 => "SpiritGuide", _ => null
                };
                return;
            }
            if (!broadcast && Started && Meeting == 0 && source == Ship && call == 35 &&
                r.Remaining is >= 3 and <= 7)
            {
                // A short, addressed Reactor pulse is visible to this guest.
                // It carries no victim, cause or location. Multiplayer alarms
                // and someone else's system update are not personal clues.
                if (r.Byte() != 3 || r.PackedUInt32() != Control || r.Remaining != 1) return;
                switch (r.Byte())
                {
                    case 128: alertStarted = now; break;
                    case 16 when alertStarted > 0 && now - alertStarted is >= 0 and <= 5000:
                        alertEnded = now;
                        alertStarted = 0;
                        break;
                }
                return;
            }
            if (!broadcast && Started && source == Control && call == 12 && Meeting == 0 && r.Remaining is >= 5 and <= 9)
            {
                // A private FailedProtected animation on our own screen.
                // Never treat a remote murder, or the animation, as a kill.
                uint recipient = r.PackedUInt32();
                if (recipient != 0 && r.Remaining == 4 && r.Int32() == 4)
                {
                    shieldAt = now;
                    shieldObject = recipient;
                }
                return;
            }
            // The host may conclude the HUD via an RPC without separately
            // despawning the object. Do not read ballots or infer play here.
            if (Started && source == Meeting && call is 22 or 23)
            {
                ResultSeen = true;
                return;
            }
            if (!Started && source == Control && call == 6)
            {
                if (r.UInt32() == Info && r.String(ProtocolProfile.MaxMessageBytes) == LocalLabel(slot + 1))
                    Named = true;
            }
            else if (!Started && call == 8 && (source == Control || broadcast))
            {
                lobbySuits.Remove(source);
                if (r.Remaining < 5) return;
                uint info = r.UInt32();
                int color = r.Byte();
                if (color >= 18) return;
                if (source == Control && info == Info) Colored = true;
                if (speakers.TryGetValue(source, out var suit) && members.Contains(suit.client) &&
                    infos.TryGetValue(info, out var pair) && pair == (suit.client, suit.player))
                    lobbySuits[source] = color;
            }
            else if (Started && source == Info && call == 29)
            {
                int n = r.PackedInt32();
                Check(n is >= 0 and <= 30 && r.Remaining == n, "personal-tasks");
                Assignment = r.Rest(n);
            }
            else if (Started && Meeting != 0 && call == 6 && speakers.ContainsKey(source))
            {
                uint info = r.UInt32();
                if (!infos.ContainsKey(info)) return;
                var raw = r.String(ProtocolProfile.MaxMessageBytes);
                titled = 0;
                if (raw.Length <= 512 && (raw.Contains('★') || raw.Contains('<') || raw.Contains('⚠') ||
                    raw.Contains('[') || raw.Length > 32))
                {
                    title = markup.Replace(raw, "").ToLowerInvariant();
                    titleAt = now;
                    titled = source;
                }
            }
            else if (call == 13 && WaitingRoom && broadcast &&
                speakers.TryGetValue(source, out var other) && other.client != Client && members.Contains(other.client))
            {
                string line = r.String(ProtocolProfile.MaxMessageBytes).Trim();
                if (r.Remaining != 0 || other.player is < 0 or > 14 ||
                    source == titled && now - titleAt is >= 0 and <= 250 ||
                    line.Length is 0 or > 120 || line[0] is '/' or '!' ||
                    line.Any(c => c is '<' or '>' or '\\' || char.IsControl(c))) return;
                if (lobbyChat.Count >= 6) lobbyChat.Dequeue();
                lobbyChat.Enqueue(new(++LobbyVersion, now, 0, other.player, line,
                    lobbySuits.GetValueOrDefault(source, -1)));
            }
            else if (call == 13 && Started && Meeting != 0 &&
                speakers.TryGetValue(source, out var speaker) && members.Contains(speaker.client))
            {
                string text = r.String(ProtocolProfile.MaxMessageBytes).Trim();
                if (source == titled && now - titleAt is >= 0 and <= 120)
                {
                    Notice(text, !broadcast, now);
                    titled = 0;
                    title = "";
                    return;
                }
                if (!broadcast || speaker.client == Client) return;
                if (r.Remaining != 0 || text.Length is 0 or > 120 || text[0] is '/' or '!' ||
                    text.Any(c => c is '<' or '>' or '\\' || char.IsControl(c))) return;
                if (inbox.Count >= 24) inbox.Dequeue();
                inbox.Enqueue(new(++utterance, now, Meeting, speaker.player, text));
            }
        }
    }
}
