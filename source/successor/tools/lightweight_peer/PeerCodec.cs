namespace EHR.LightweightPeer;

/// <summary>A cardinal heading. Only a single cleared direction can be selected for one step.</summary>
public enum StepHeading : byte { Left = 1, Right = 2, Down = 4, Up = 8 }

internal static class StepHeadingExtensions
{
    internal static (int X, int Y) Unit(this StepHeading heading) => heading switch
    {
        StepHeading.Left => (-1, 0), StepHeading.Right => (1, 0),
        StepHeading.Down => (0, -1), StepHeading.Up => (0, 1),
        _ => throw new PeerProtocolException("Invalid Local walk step.")
    };
}

/// <summary>Original wire-body codecs. Output is not a UDP datagram and has no transport header.</summary>
public static partial class PeerCodec
{
    public static byte[] JoinGame(int gameCode)
    {
        var writer = new WireWriter();
        writer.Frame(1, body => { body.Int32(gameCode); body.Byte(0); });
        return writer.ToArray();
    }

    public static byte[] SceneChange(int gameCode, int clientId)
    {
        RequireClient(clientId);
        return GameData(gameCode, 6, body => { body.PackedInt32(clientId); body.String(ProtocolProfile.OnlineScene, 32); });
    }

    // Slot 1 is the original solo probe. Leave red for the isolated host
    // and green for guests that have not yet selected a color.
    internal static string LocalLabel(int slot) => slot is >= 1 and <= 14
        ? FormattableString.Invariant($"EHRAI{slot:D2}") : throw new PeerProtocolException("Invalid Local label slot.");
    private static byte LocalColor(int slot) => slot switch
    {
        1 => 1, >= 2 and <= 14 => (byte)(slot + 1),
        _ => throw new PeerProtocolException("Invalid Local color slot.")
    };

    internal static byte[] LocalCheckName(int gameCode, int hostId, uint ownControl, int slot = 1)
    {
        RequireClient(hostId);
        if (ownControl == 0) throw new PeerProtocolException("Missing Control for name check.");
        var writer = new WireWriter();
        writer.Frame(6, root =>
        {
            root.Int32(gameCode);
            root.PackedInt32(hostId);
            root.Frame(2, rpc =>
            {
                rpc.PackedUInt32(ownControl);
                rpc.Byte(5);
                rpc.String(LocalLabel(slot), 7);
            });
        });
        return writer.ToArray();
    }

    internal static byte[] LocalCheckColor(int gameCode, int hostId, uint ownControl, int slot = 1)
    {
        RequireClient(hostId);
        if (ownControl == 0) throw new PeerProtocolException("Missing Control for color check.");
        var writer = new WireWriter();
        writer.Frame(6, root =>
        {
            root.Int32(gameCode);
            root.PackedInt32(hostId);
            root.Frame(2, rpc =>
            {
                rpc.PackedUInt32(ownControl);
                rpc.Byte(7);
                rpc.Byte(LocalColor(slot));
            });
        });
        return writer.ToArray();
    }

    public static byte[] Ready(int gameCode, int clientId)
    {
        RequireClient(clientId);
        return GameData(gameCode, 7, body => body.PackedInt32(clientId));
    }

    public static byte[] StartGame(int gameCode)
    {
        var writer = new WireWriter();
        writer.Frame(2, body => body.Int32(gameCode));
        return writer.ToArray();
    }

    // A wire serializer only. This does not establish alive/movable/role/meeting/physics permission.
    public static byte[] TransformData(int gameCode, uint transformNetId, ushort sequence, float x, float y)
    {
        if (transformNetId == 0) throw new PeerProtocolException("Zero component network ID.");
        var quantizedX = QuantizeCoordinate(x);
        var quantizedY = QuantizeCoordinate(y);
        return GameData(gameCode, 1, body =>
        {
            body.PackedUInt32(transformNetId);
            body.UInt16(sequence);
            body.PackedInt32(1);
            body.UInt16(quantizedX);
            body.UInt16(quantizedY);
        });
    }

    // Preserve the ten-sample sequence and 0.10-unit endpoint. The initial
    // route trial reaches the endpoint earlier in the same playback buffer.
    internal const int LobbyStepSamples = 10;
    internal const int StrideSamples = 16;
    internal static byte[] LocalWalkStep(int gameCode, uint transformNetId, ushort sequence,
        float x, float y, int step, StepHeading heading = StepHeading.Left, bool initialRoute = false, int? strideTenths = null)
    {
        if (strideTenths.HasValue && (!initialRoute || step != 0 || strideTenths is < 1 or > 3))
            throw new PeerProtocolException("Invalid Local route stride.");
        if (transformNetId == 0 || step is < 0 or > 3 || (step != 0 && (heading != StepHeading.Left || initialRoute)))
            throw new PeerProtocolException("Invalid Local walk step.");
        int moving = strideTenths is int length ? length * 3 : initialRoute ? 3 : 5;
        int samples = strideTenths.HasValue ? StrideSamples : LobbyStepSamples;
        var unit = heading.Unit();
        return GameData(gameCode, 1, body =>
        {
            body.PackedUInt32(transformNetId);
            body.UInt16(sequence);
            body.PackedInt32(samples);
            for (int index = 1; index <= samples; index++)
            {
                float delta = strideTenths.HasValue ? Math.Min(index, moving) / 30f :
                    0.1f * (step + Math.Min(index, moving) / (float)moving);
                body.UInt16(QuantizeCoordinate(x + unit.X * delta));
                body.UInt16(QuantizeCoordinate(y + unit.Y * delta));
            }
        });
    }

    public static ushort QuantizeCoordinate(float value)
    {
        if (!float.IsFinite(value) || value < -50f || value > 50f)
            throw new PeerProtocolException("Coordinate is not finite or outside the inspected wire range.");
        // Match source: float ReverseLerp intermediate, then double scale, truncation.
        var normalized = (value - -50f) / (50f - -50f);
        return (ushort)(normalized * (double)ushort.MaxValue);
    }

    public static bool IsNewerSequence(ushort candidate, ushort previous)
    {
        var distance = unchecked((ushort)(candidate - previous));
        return distance > 0 && distance < 32768;
    }

    private static void RequireClient(int clientId)
    {
        if (clientId < 0) throw new PeerProtocolException("Client identity must be server assigned and nonnegative.");
    }

    private static byte[] GameData(int gameCode, byte tag, Action<WireWriter> fill)
    {
        var writer = new WireWriter();
        writer.Frame(5, body => { body.Int32(gameCode); body.Frame(tag, fill); });
        return writer.ToArray();
    }

    internal static IReadOnlyList<WireEvent> Decode(ReadOnlyMemory<byte> payload, OfflineObservationMode observationMode = OfflineObservationMode.BaseOnly,
        OfflineInfoBindingProfile infoBindingProfile = OfflineInfoBindingProfile.StrictImpostorServerManaged,
        int? localProbeGame = null, bool localStartSettings = false, bool localReady = false,
        bool pendingSelfPresentation = false, int localPriorGuests = 0, int localGuestLimit = 0,
        int? privateSlot = null)
    {
        if (observationMode is not (OfflineObservationMode.BaseOnly or OfflineObservationMode.Ehr803OwnPrimaryRole))
            throw new PeerProtocolException("Unsupported offline observation selection.");
        if (infoBindingProfile is not (OfflineInfoBindingProfile.StrictImpostorServerManaged or OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation))
            throw new PeerProtocolException("Unsupported offline Info binding selection.");
        if (payload.Length == 0 || payload.Length > ProtocolProfile.MaxMessageBytes)
            throw new PeerProtocolException("Invalid payload size.");
        var reader = new WireReader(payload);
        var events = new List<WireEvent>();
        while (reader.Remaining > 0)
        {
            var (tag, body) = reader.Frame();
            switch (tag)
            {
                case 1:
                    events.Add(ReadPeerJoined(body, privateSlot.HasValue || localGuestLimit is >= 2 and <= 14 ? localProbeGame : null));
                    break;
                case 4:
                    var removedCode = body.Int32();
                    var removedClient = body.Int32();
                    var replacementHost = body.Int32();
                    RequireClient(removedClient);
                    RequireClient(replacementHost);
                    events.Add(new RemovedEvent(removedCode, removedClient, replacementHost, body.Byte()));
                    break;
                case 11:
                    var kickCode = body.Int32();
                    var kickedClient = body.PackedInt32();
                    RequireClient(kickedClient);
                    events.Add(new KickEvent(kickCode, kickedClient, body.Bool()));
                    break;
                case 12:
                    var waitingCode = body.Int32();
                    var waitingClient = body.Int32();
                    RequireClient(waitingClient);
                    events.Add(new WaitForHostEvent(waitingCode, waitingClient));
                    break;
                case 7:
                    events.Add(ReadJoined(body, localProbeGame, localPriorGuests + 1,
                        localGuestLimit is >= 2 and <= 14, privateSlot.HasValue));
                    break;
                case 2:
                    events.Add(new StartEvent(body.Int32()));
                    break;
                case 8:
                    var endCode = body.Int32();
                    var reason = body.Byte();
                    // Normal-mode reasons only; HnS (7, 8), custom reasons and opaque tails fail closed.
                    if (reason > 6) throw new PeerProtocolException("Unsupported end-game reason.");
                    events.Add(new EndEvent(endCode, reason, body.Bool()));
                    break;
                case 10:
                    var privacyCode = body.Int32();
                    if (body.Byte() != 1) throw new PeerProtocolException("Unsupported AlterGame operation.");
                    var isPublic = body.Byte();
                    if (isPublic > 1) throw new PeerProtocolException("Noncanonical privacy boolean.");
                    events.Add(new PrivacyEvent(privacyCode, isPublic == 1));
                    break;
                case 5:
                case 6:
                    var gameCode = body.Int32();
                    int? target = tag == 6 ? body.PackedInt32() : null;
                    while (body.Remaining > 0)
                    {
                        var (nestedTag, nested) = body.Frame();
                        WireEvent next = nestedTag switch
                        {
                            1 => new DataEvent(gameCode, target, nested.PackedUInt32(), nested.Rest(ProtocolProfile.MaxComponentBytes)),
                            2 => ReadRpcObservation(gameCode, target, nested, observationMode,
                                localProbeGame == gameCode, localStartSettings, localReady, pendingSelfPresentation,
                                privateSlot.HasValue ? 14 : localGuestLimit, privateSlot ?? localPriorGuests + 1,
                                privateSlot.HasValue),
                            4 => ReadSpawn(gameCode, target, nested, infoBindingProfile),
                            5 => new DespawnEvent(gameCode, target, nested.PackedUInt32()),
                            6 => ReadScene(gameCode, target, nested),
                            7 => ReadReady(gameCode, target, nested),
                            _ => throw new PeerProtocolException("Unsupported nested tag; compatibility remains unavailable.")
                        };
                        nested.End();
                        events.Add(next);
                        CheckEventCount(events);
                    }
                    break;
                default:
                    throw new PeerProtocolException("Unsupported root tag; compatibility remains unavailable.");
            }
            body.End();
            CheckEventCount(events);
        }
        if (events.Count == 0) throw new PeerProtocolException("Empty event batch.");
        return events;
    }

    // Pinned receive layouts. Cosmetic values are discarded; own task assignments have a
    // separate source profile and transactional reducer. No RPC grants policy/visibility authority.
    private static WireEvent ReadRpcObservation(int code, int? target, WireReader body, OfflineObservationMode mode,
        bool localProbe, bool localStartSettings, bool localReady, bool pendingSelfPresentation, int localGuestLimit,
        int localSlot, bool assisted)
    {
        var source = body.PackedUInt32();
        if (source == 0) throw new PeerProtocolException("Zero RPC source component ID.");
        var call = body.Byte();
        uint? info = null;
        bool botLabel = false;
        bool botColor = false;
        switch (call)
        {
            case 116 or 117 when localProbe:
                // EHR 8.0.3 Modules/RPC.cs SyncAllPlayerNames / SyncAllClientRealNames.
                // The key domains and count encodings differ. Never retain name contents.
                bool clients = call == 117;
                string rejected = clients ? "Unaccepted lobby RPC ClientNames." : "Unaccepted lobby RPC PlayerNames.";
                if (target.HasValue || body.Remaining < (clients ? 1 : 4))
                    throw new PeerProtocolException(rejected);
                // All supported Local counts fit in one canonical packed byte.
                int nameCount = clients ? body.Byte() : body.Int32();
                if (nameCount < 1 || nameCount > (localGuestLimit is >= 2 and <= 14 ? localGuestLimit + 1 : 2))
                    throw new PeerProtocolException(rejected);
                var keys = new int[nameCount];
                for (int i = 0; i < nameCount; i++)
                {
                    keys[i] = clients ? body.Int32() : body.Byte();
                    if ((clients ? keys[i] <= 0 : keys[i] >= 254) || Array.IndexOf(keys, keys[i], 0, i) >= 0)
                        throw new PeerProtocolException(rejected);
                    body.DiscardString(128);
                }
                return new LobbyNamesReceiptEvent(code, source, clients, keys);
            case 2 when localProbe:
                if (body.Remaining == 0) throw new PeerProtocolException("Empty Local SyncSettings.");
                LobbyPayloads.ValidateLocalSettings(body);
                return new LobbySettingsReceiptEvent(code, target, source);
            case 18 when localProbe:
                // SetStartCounter. The Local probe consumes the packed receive
                // layout only. No fallback to a fixed int or retained countdown.
                if (target.HasValue) throw new PeerProtocolException("Unaccepted lobby RPC StartCounter.");
                _ = body.PackedUInt32();
                _ = body.Byte(); // Signed counter, discarded without interpretation.
                return new LobbyCounterReceiptEvent(code, source);
            case 4: // Exiled: empty body; EHR also sends targeted presentation exile.
                return new ExileReceiptEvent(code, target, source);
            case 13: // SendChat: one Hazel UTF-8 string; private/server replies may target self.
                body.DiscardString(ProtocolProfile.MaxMessageBytes);
                return new ChatReceiptEvent(code, target, source);
            case 0: // PlayAnimation: task-type byte, not task completion evidence.
            case 11: // ReportDeadBody: target byte, not an accepted meeting transition.
                if (target.HasValue) throw new PeerProtocolException("Participant presentation requires broadcast route.");
                _ = body.Byte();
                return new ParticipantPresentationReceiptEvent(code, source);
            case 38: // SetLevel: one canonical packed uint32, not policy input.
                if (target.HasValue) throw new PeerProtocolException("Level receipt requires broadcast route.");
                _ = body.PackedUInt32();
                return new ParticipantPresentationReceiptEvent(code, source);
            case 15: // SetScanner: canonical boolean and scanner-count byte, presentation only.
                if (target.HasValue) throw new PeerProtocolException("Scanner receipt requires broadcast route.");
                _ = body.Bool(); _ = body.Byte();
                return new ParticipantPresentationReceiptEvent(code, source);
            case 16: // SendChatNote: player byte and note-type byte, private values discarded.
                if (target.HasValue) throw new PeerProtocolException("Chat-note receipt requires broadcast route.");
                _ = body.Byte(); _ = body.Byte();
                return new ParticipantPresentationReceiptEvent(code, source);
            case 14: // StartMeeting, on a participant Control: one target byte, not retained.
                if (target.HasValue) throw new PeerProtocolException("StartMeeting requires broadcast route.");
                _ = body.Byte();
                return new MeetingStartReceiptEvent(code, source);
            case 22: // MeetingHud.Close: empty body; outer End rejects suffixes.
                return new MeetingHudReceiptEvent(code, target, source, OfflineMeetingReceiptKind.CloseReceived);
            case 23: // Current-version framed states and outcome suffix, all private values discarded.
                ParticipantMeetingPayloads.ConsumeVotingComplete(body);
                return new MeetingHudReceiptEvent(code, target, source, OfflineMeetingReceiptKind.VotingCompleteReceived);
            case 24: // CastVote broadcast by host; nonhost command-to-host is not our receive route.
                if (target.HasValue) throw new PeerProtocolException("CastVote receipt requires broadcast route.");
                _ = body.Byte(); _ = body.Byte();
                return new MeetingPrivateUpdateEvent(code, null, source);
            case 25: // ClearVote can be addressed to this client. No vote field is retained.
                return new MeetingPrivateUpdateEvent(code, target, source);
            case 19: case 20: case 34: // Physics vent RPCs: exactly one canonical packed int32.
                if (target.HasValue) throw new PeerProtocolException("Traversal observation requires broadcast route.");
                return new VentObservationEvent(code, source, call, body.PackedInt32());
            case 31: // Physics ClimbLadder: ladderId byte, lastClimbLadderSid byte.
                if (target.HasValue) throw new PeerProtocolException("Traversal observation requires broadcast route.");
                return new LadderObservationEvent(code, source, body.Byte(), body.Byte());
            case 32: // PlayerControl.UsePlatform: no body.
                if (target.HasValue) throw new PeerProtocolException("Platform receipt requires broadcast route.");
                return new ParticipantTransitReceiptEvent(code, source);
            case 52: // PlayerControl.UseZipline: fromTop boolean, deliberately not retained.
                if (target.HasValue) throw new PeerProtocolException("Zipline receipt requires broadcast route.");
                _ = body.Bool();
                return new ParticipantTransitReceiptEvent(code, source);
            case 21: // SnapTo: compressed Vector2, then minSid. Receive-only, not a movement ACK.
                return new SnapToObservationEvent(code, target, source, body.UInt16(), body.UInt16(), body.UInt16());
            case 104 when mode == OfflineObservationMode.Ehr803OwnPrimaryRole || (localProbe && localStartSettings):
                // SyncCustomSettings: source emits repeated id/value pairs and exact -1 terminator.
                for (var pairs = 0; ; pairs++)
                {
                    var optionId = body.PackedInt32();
                    if (optionId == -1) break;
                    if (optionId < 0 || pairs >= ProtocolProfile.MaxMessageBytes / 2)
                        throw new PeerProtocolException("Unsupported settings terminator or excessive option count.");
                    _ = body.PackedInt32(); // Never retain option IDs/values or apply settings.
                }
                return new EhrSettingsReceiptEvent(code, target, source);
            case 105 when mode == OfflineObservationMode.Ehr803OwnPrimaryRole:
                if (target.HasValue) throw new PeerProtocolException("Death reason receipt requires broadcast route.");
                var affectedPlayer = body.Byte();
                if (affectedPlayer >= 254) throw new PeerProtocolException("Nonparticipant death-reason target.");
                _ = body.Int32(); // Raw enum cast in source, not a local death/effect setter.
                _ = body.Bool();
                return new EhrDeathReasonReceiptEvent(code, source, affectedPlayer);
            // EHR 8.0.3 SetCustomRole and SyncGeneralOptions share a broadcast prefix.
            // Only pass binding keys to the Local reducer, never role or option values.
            case 108 when localProbe && localStartSettings && localReady:
            case 128 when mode == OfflineObservationMode.Ehr803OwnPrimaryRole || (localProbe && localStartSettings && localReady):
                if (target.HasValue && localReady) throw new PeerProtocolException("Directed Local assignment.");
                if (target.HasValue) throw new PeerProtocolException("General options require the inspected broadcast route.");
                var player = body.Byte();
                if (player >= 254) throw new PeerProtocolException("Nonparticipant general-options target.");
                var role = ReadDeclaredRole(body);
                if (call == 108)
                {
                    _ = body.Bool();
                    return new LocalAssignmentReceiptEvent(code, source, player);
                }
                var dead = body.Bool();
                var deathReason = body.PackedInt32();
                // EHR GameState.cs declares default etc = -1. Other values retain an
                // original upper bound, not a full declaration of the upstream enum.
                if (deathReason < -1 || deathReason > 65535) throw new PeerProtocolException("Death reason exceeds bounded observation profile.");
                var cooldown = body.Single();
                var speed = body.Single();
                if (!float.IsFinite(cooldown) || !float.IsFinite(speed)) throw new PeerProtocolException("Nonfinite general options.");
                if (localReady) return new LocalAssignmentReceiptEvent(code, source, player);
                return new GeneralOptionsObservationEvent(code, source, player, role, dead, deathReason, cooldown, speed);
            case 12: // MurderPlayer receive: packed target Control net ID and int32 result flags.
                if (target.HasValue && !(localProbe && (assisted ||
                        localStartSettings && localReady && localGuestLimit is >= 1 and <= 14)))
                    throw new PeerProtocolException("Murder receipt requires broadcast route.");
                var affectedControl = body.PackedUInt32();
                var murderFlags = body.Int32();
                // EHR 8.0.3 ExtendedPlayerControl.cs:1825 sends FailedProtected to
                // the owner with its own Control as both source and target.
                if (target.HasValue && (affectedControl != source || murderFlags != 4))
                    throw new PeerProtocolException("Unsupported murder target or undeclared result flags.");
                if (affectedControl == 0 || (murderFlags & ~15) != 0)
                    throw new PeerProtocolException("Unsupported murder target or undeclared result flags.");
                // Do not retain flags, infer death, or manufacture a successful gameplay effect.
                return new MurderReceiptEvent(code, target, source, affectedControl);
            case 1: // PlayerControl.CompleteTask: one canonical packed uint32 task ID.
                if (target.HasValue) throw new PeerProtocolException("Task completion receipt requires broadcast route.");
                _ = body.PackedUInt32(); // Receipt is not task-completion proof; do not retain foreign IDs.
                return new TaskCompletionReceiptEvent(code, source);
            case 49: // PlayerPhysics.Pet: two compressed Vector2s, never retained.
                _ = body.UInt16(); _ = body.UInt16(); _ = body.UInt16(); _ = body.UInt16();
                return new ParticipantPetReceiptEvent(code, target, source, false);
            case 50: // CancelPet: empty; EHR also emits this on Control for presentation.
                return new ParticipantPetReceiptEvent(code, target, source,
                    mode == OfflineObservationMode.Ehr803OwnPrimaryRole);
            case 45: // ProtectPlayer; EHR also uses an exact targeted-self reset encoding.
            case 46: // Shapeshift: packed target Control and animation boolean.
                var effectTarget = body.PackedUInt32();
                if (effectTarget == 0) throw new PeerProtocolException("Role-effect target cannot be zero.");
                if (call == 45 && target.HasValue && (mode == OfflineObservationMode.Ehr803OwnPrimaryRole
                    || (localProbe && localStartSettings && localReady)))
                {
                    // Pinned EHR ResetAbilityCooldown writes self NetObject + Write(int 0),
                    // not the native one-byte color. Admit only this exact source-backed shape.
                    if (effectTarget != source || body.Int32() != 0)
                        throw new PeerProtocolException("Unsupported targeted EHR cooldown-reset receipt.");
                    if (mode == OfflineObservationMode.BaseOnly)
                        return new LocalResetReceiptEvent(code, target.Value, source);
                }
                else
                {
                    if (target.HasValue) throw new PeerProtocolException("Role-effect receipt requires broadcast route.");
                    if (call == 45) _ = body.Byte(); else _ = body.Bool();
                }
                return new ParticipantRoleEffectReceiptEvent(code, target, source, effectTarget, call == 45);
            case 56: // RejectShapeshift is empty and may target this client.
                return new ParticipantRoleEffectReceiptEvent(code, target, source, null, false);
            case 63: // StartVanish: empty body.
            case 65: // StartAppear: animation boolean.
                if (target.HasValue) throw new PeerProtocolException("Visibility receipt requires broadcast route.");
                if (call == 65) _ = body.Bool();
                return new ParticipantRoleEffectReceiptEvent(code, null, source, null, false);
            case 44: // PlayerControl.SetRole: ushort vanilla role followed by override boolean.
                if (target.HasValue && mode != OfflineObservationMode.Ehr803OwnPrimaryRole
                    && !(localProbe && localStartSettings && (localReady || pendingSelfPresentation)))
                    throw new PeerProtocolException("Targeted vanilla role receipt requires explicit EHR profile.");
                var vanillaRole = body.UInt16();
                if (!DeclaredVanillaRole(vanillaRole))
                    throw new PeerProtocolException("Undeclared vanilla role in pinned receive profile.");
                bool replace = body.Bool(); // Never reproduce native role effects.
                if (pendingSelfPresentation && (!replace || !target.HasValue))
                    throw new PeerProtocolException("Targeted vanilla role receipt requires explicit EHR profile.");
                return new VanillaRoleReceiptEvent(code, target, source);
            case 29: // NetworkedPlayerInfo.SetTasks: packed count followed by map-task index bytes.
                if (target.HasValue) throw new PeerProtocolException("Task assignment requires the inspected broadcast route.");
                var count = body.PackedInt32();
                if (count < 0 || count > 64) throw new PeerProtocolException("Task assignment count exceeds the bounded profile.");
                var indices = new byte[count];
                for (var index = 0; index < count; index++) indices[index] = body.Byte();
                return new TaskAssignmentEvent(code, source, indices);
            case 6: // SetName: fixed uint32 Info ID, UTF-8 string, optional EHR false flag.
                info = body.UInt32();
                bool ehrName = mode == OfflineObservationMode.Ehr803OwnPrimaryRole || (localProbe && target.HasValue);
                botLabel = body.DiscardAndCompare(ehrName ? ProtocolProfile.MaxMessageBytes : 128,
                    localProbe ? System.Text.Encoding.ASCII.GetBytes(LocalLabel(localSlot)) : default);
                if (ehrName && body.Remaining == 1)
                {
                    if (body.Bool()) throw new PeerProtocolException("Unsupported EHR blocked-name flag.");
                }
                break;
            case 8: // SetColor: fixed uint32 Info ID and one color byte.
                info = body.UInt32();
                botColor = body.Byte() == LocalColor(localSlot) && localProbe;
                break;
            case 39: case 40: case 41: case 42: case 43:
                body.DiscardString(128);
                _ = body.Byte(); // Cosmetic sequence is consumed, not a local action/actor sequence.
                break;
            default:
                if (mode == OfflineObservationMode.Ehr803OwnPrimaryRole)
                    return ReadRoleObservation(code, target, source, call, body);
                // Classify only known lobby call headers from build 7489 and EHR 8.0.3.
                // No body access, unsupported-call forwarding or role-specific diagnostics.
                if (localProbe)
                    throw new PeerProtocolException(call switch
                    {
                        5 => "Unaccepted lobby RPC CheckName.",
                        7 => "Unaccepted lobby RPC CheckColor.",
                        60 => "Unaccepted lobby RPC LobbyExpiring.",
                        61 => "Unaccepted lobby RPC ExtendTimer.",
                        102 => "Unaccepted lobby RPC Version.",
                        103 => "Unaccepted lobby RPC RetryVersion.",
                        104 => "Unaccepted lobby RPC CustomSettings.",
                        106 when localReady => "Unaccepted Local EndGame RPC.",
                        111 => "Unaccepted lobby RPC LobbyTimer.",
                        120 => "Unaccepted lobby RPC Popup.",
                        126 => "Unaccepted lobby RPC LobbyObject.",
                        130 => "Unaccepted lobby RPC Notification.",
                        _ => "Unsupported RPC observation."
                    });
                throw new PeerProtocolException("Unsupported RPC observation.");
        }
        if (info == 0) throw new PeerProtocolException("Zero cosmetic Info component ID.");
        // This narrow profile supports broadcasts. EHR explicitly writes targeted SetName
        // as well; no targeted route is inferred for another call or profile.
        if (localProbe && target.HasValue && call != 6)
            throw new PeerProtocolException(call == 8 ? "Directed Local color." : "Directed Local cosmetic item.");
        if (target.HasValue && !(call == 6 && (localProbe || mode == OfflineObservationMode.Ehr803OwnPrimaryRole)))
            throw new PeerProtocolException("Unsupported targeted cosmetic observation.");
        return new LobbyCosmeticEvent(code, target, source, info, call, botLabel, botColor);
    }

    // EHR 8.0.3 ce23f0d050f617a59507e5bb0fbfff751d4b5134, RPC.cs and CustomRoles.cs.
    // Original receive-only projection: exact primitive bodies, no raw RPC escape hatch or encoder.
    private static RoleObservationEvent ReadRoleObservation(int code, int? target, uint source, byte call, WireReader body)
    {
        if (target.HasValue) throw new PeerProtocolException("Role observations require the inspected broadcast route.");
        if (call is not (108 or 124)) throw new PeerProtocolException("Unsupported role observation call.");
        var player = body.Byte();
        if (player >= 254) throw new PeerProtocolException("Nonparticipant role target.");
        if (call == 108)
        {
            var role = ReadDeclaredRole(body);
            return new SetRoleObservationEvent(code, source, player, role, body.Bool());
        }
        var operation = body.PackedInt32();
        return operation switch
        {
            1 => new RemoveRoleObservationEvent(code, source, player, ReadDeclaredRole(body)),
            2 => new RemoveRoleObservationEvent(code, source, player, null),
            _ => throw new PeerProtocolException("Unsupported role removal operation.")
        };
    }

    private static int ReadDeclaredRole(WireReader body)
    {
        var role = body.PackedInt32();
        // Stricter local bounds than the upstream enum cast. 500 is the subrole sentinel.
        if (role is not (>= 0 and <= 461 or >= 500 and <= 622))
            throw new PeerProtocolException("Undeclared role value in bounded projection.");
        return role;
    }

    private static void CheckEventCount(List<WireEvent> events)
    {
        if (events.Count > ProtocolProfile.MaxEvents) throw new PeerProtocolException("Too many events.");
    }

    // Standalone read-only receipt for a sequential private lobby check. It
    // cannot be passed to the offline session to authorize scene or game data.
    internal static JoinedEvent ReadLocalRosterReceipt(ReadOnlyMemory<byte> payload, int code, int expectedOthers)
    {
        if (expectedOthers is < 1 or >= ProtocolProfile.MaxClients
            || payload.Length == 0 || payload.Length > ProtocolProfile.MaxMessageBytes)
            throw new PeerProtocolException("Invalid lobby receipt bounds.");
        var reader = new WireReader(payload);
        var (tag, body) = reader.Frame();
        if (tag != 7) throw new PeerProtocolException("Expected JoinedGame.");
        var receipt = ReadJoined(body, code, expectedOthers);
        body.End();
        reader.End();
        if (!receipt.LocalHostMarker || receipt.GameCode != code || receipt.Clients.Length != expectedOthers)
            throw new PeerProtocolException("Unexpected Local roster.");
        return receipt;
    }

    internal static PeerJoinedEvent ReadLocalArrival(ReadOnlyMemory<byte> payload)
    {
        if (payload.Length == 0 || payload.Length > ProtocolProfile.MaxMessageBytes)
            throw new PeerProtocolException("Invalid arrival size.");
        var reader = new WireReader(payload);
        var (tag, body) = reader.Frame();
        if (tag != 1) throw new PeerProtocolException("Expected JoinGame.");
        var arrival = ReadPeerJoined(body);
        body.End();
        reader.End();
        return arrival;
    }

    private static JoinedEvent ReadJoined(WireReader body, int? localProbeGame, int expectedOthers = 1,
        bool group = false, bool assisted = false)
    {
        var gameCode = body.Int32();
        var clientId = body.Int32();
        var hostId = body.Int32();
        RequireClient(clientId);
        RequireClient(hostId);
        var count = body.PackedUInt32();
        if (count >= ProtocolProfile.MaxClients) throw new PeerProtocolException("Too many joined clients including self.");
        if (assisted && count is < 1 or > 14) throw new PeerProtocolException("Invalid private roster.");
        var clients = new HashSet<int>();
        var localHostMarker = false;
        for (uint index = 0; index < count; index++)
        {
            var id = body.PackedInt32();
            RequireClient(id);
            if (id == clientId || !clients.Add(id)) throw new PeerProtocolException("Duplicate joined client ID.");
            // Read every entry even after the host. The normal probe still
            // allows the Local marker only in a host-only initial roster.
            localHostMarker |= ReadClientMetadata(body, joinedRoster: true,
                localHost: localProbeGame == gameCode && (assisted || count == expectedOthers) && id == hostId,
                localPeer: (assisted || group && count == expectedOthers) && localProbeGame == gameCode && id != hostId);
        }
        return new JoinedEvent(gameCode, clientId, hostId, clients.ToArray(), localHostMarker);
    }

    private static PeerJoinedEvent ReadPeerJoined(WireReader body, int? localGroupGame = null)
    {
        var code = body.Int32();
        var client = body.Int32();
        var host = body.Int32();
        RequireClient(client);
        RequireClient(host);
        ReadClientMetadata(body, joinedRoster: false, localPeer: localGroupGame == code && client != host);
        return new PeerJoinedEvent(code, client, host);
    }

    private static bool ReadClientMetadata(WireReader body, bool joinedRoster, bool localHost = false, bool localPeer = false)
    {
        body.DiscardString(128);
        var (platform, platformBody) = body.Frame();
        // VM build 7489 wrote 0xff for this roster entry. Consume exactly
        // one bounded string and no suffix. Never assign it a platform or identity.
        // Only a host entry may establish the Local marker. The explicit
        // group reader may consume this same empty-platform layout for a
        // peer, but it contributes nothing to host or player identity.
        if (platform > 10 && !((localHost || localPeer) && platform == 255))
        {
            // Diagnostic only. Check the candidate frame in isolation without
            // retrying at other offsets or accepting an unknown platform.
            bool knownShape;
            try
            {
                platformBody.DiscardString(128);
                knownShape = platformBody.Remaining is 0 or 8;
            }
            catch (PeerProtocolException) { knownShape = false; }
            if (joinedRoster)
                throw new PeerProtocolException(knownShape
                    ? "JoinedGame unknown platform tag." : "JoinedGame unknown platform layout.");
            throw new PeerProtocolException(knownShape
                ? "JoinGame unknown platform tag." : "JoinGame unknown platform layout.");
        }
        platformBody.DiscardString(128);
        if (platform is 9 or 10) _ = platformBody.UInt64();
        platformBody.End();
        _ = body.PackedUInt32();
        body.DiscardString(128);
        body.DiscardString(256);
        return localHost && platform == 255;
    }

    private static SceneEvent ReadScene(int code, int? target, WireReader body)
    {
        var client = body.PackedInt32();
        RequireClient(client);
        if (body.String(32) != ProtocolProfile.OnlineScene) throw new PeerProtocolException("Unsupported scene observation.");
        return new SceneEvent(code, target, client);
    }

    internal static bool DeclaredVanillaRole(ushort role) => role is <= 10 or 12 or 18 or 19 or 21;

    private static ReadyEvent ReadReady(int code, int? target, WireReader body)
    {
        var client = body.PackedInt32();
        RequireClient(client);
        return new ReadyEvent(code, target, client);
    }

    private static SpawnEvent ReadSpawn(int gameCode, int? target, WireReader body, OfflineInfoBindingProfile infoBindingProfile)
    {
        var spawnType = body.PackedUInt32();
        var owner = body.PackedInt32();
        if (!(spawnType == 11 && infoBindingProfile == OfflineInfoBindingProfile.Pc19SubjectAssociatedInfoObservation)
            && (owner < -4 || owner == -1)) throw new PeerProtocolException("Unsupported object owner.");
        var flags = body.Byte();
        var count = body.PackedInt32();
        if (count < 1 || count > ProtocolProfile.MaxComponents) throw new PeerProtocolException("Invalid component count.");
        var components = new List<SpawnComponent>();
        var ids = new HashSet<uint>();
        for (var index = 0; index < count; index++)
        {
            var netId = body.PackedUInt32();
            if (netId == 0 || !ids.Add(netId)) throw new PeerProtocolException("Invalid or duplicate component ID.");
            var (tag, initial) = body.Frame();
            components.Add(new SpawnComponent(netId, tag, initial.Rest(ProtocolProfile.MaxComponentBytes)));
        }
        return new SpawnEvent(gameCode, target, spawnType, owner, flags, components.ToArray());
    }
}

internal abstract record WireEvent(int GameCode);
internal sealed record JoinedEvent(int Code, int ClientId, int HostId, int[] Clients, bool LocalHostMarker) : WireEvent(Code);
internal sealed record StartEvent(int Code) : WireEvent(Code);
internal sealed record EndEvent(int Code, byte Reason, bool ShowAd) : WireEvent(Code);
internal sealed record WaitForHostEvent(int Code, int ClientId) : WireEvent(Code);
internal sealed record PrivacyEvent(int Code, bool IsPublic) : WireEvent(Code);
internal abstract record RelayEvent(int Code, int? Target) : WireEvent(Code);
internal sealed record SpawnComponent(uint NetId, byte Tag, byte[] InitialData);
internal sealed record SpawnEvent(int Code, int? To, uint SpawnType, int Owner, byte Flags, SpawnComponent[] Components) : RelayEvent(Code, To);
internal sealed record DataEvent(int Code, int? To, uint NetId, byte[] Data) : RelayEvent(Code, To);
internal sealed record DespawnEvent(int Code, int? To, uint NetId) : RelayEvent(Code, To);

internal sealed record PeerJoinedEvent(int Code, int ClientId, int HostId) : WireEvent(Code);
internal sealed record RemovedEvent(int Code, int ClientId, int HostId, byte Reason) : WireEvent(Code);
internal sealed record KickEvent(int Code, int ClientId, bool IsBan) : WireEvent(Code);
internal sealed record SceneEvent(int Code, int? To, int ClientId) : RelayEvent(Code, To);
internal sealed record ReadyEvent(int Code, int? To, int ClientId) : RelayEvent(Code, To);
// No name, color, cosmetic identifier or sequence survives decoding.
internal sealed record LobbyCosmeticEvent(int Code, int? To, uint SourceNetId, uint? InfoNetId, byte Call, bool BotLabel, bool BotColor) : RelayEvent(Code, To);
// Foreign task bytes exist only in the validated uncommitted batch, never a retained foreign cache.
internal sealed record TaskAssignmentEvent(int Code, uint InfoNetId, byte[] MapTaskIndices) : RelayEvent(Code, null);

// These bounded values live only in the uncommitted receive batch; foreign roles are never retained.
internal abstract record RoleObservationEvent(int Code, uint SourceNetId, byte TargetPlayerId) : RelayEvent(Code, null);
internal sealed record SetRoleObservationEvent(int Code, uint SourceNetId, byte TargetPlayerId, int RoleId, bool ReplaceAllAddons)
    : RoleObservationEvent(Code, SourceNetId, TargetPlayerId);
internal sealed record RemoveRoleObservationEvent(int Code, uint SourceNetId, byte TargetPlayerId, int? RemovedRoleId)
    : RoleObservationEvent(Code, SourceNetId, TargetPlayerId);

internal sealed record GeneralOptionsObservationEvent(int Code, uint SourceNetId, byte TargetPlayerId,
    int RoleId, bool Dead, int DeathReason, float KillCooldown, float RawSpeed) : RelayEvent(Code, null);
internal sealed record SnapToObservationEvent(int Code, int? To, uint TransformNetId,
    ushort QuantizedX, ushort QuantizedY, ushort Sequence) : RelayEvent(Code, To);

// Own-only acceptance happens transactionally in the reducer; foreign values are never retained.
internal abstract record TraversalObservationEvent(int Code, uint PhysicsNetId) : RelayEvent(Code, null);
internal sealed record VentObservationEvent(int Code, uint PhysicsNetId, byte Call, int VentId)
    : TraversalObservationEvent(Code, PhysicsNetId);
internal sealed record LadderObservationEvent(int Code, uint PhysicsNetId, byte LadderId, byte SequenceId)
    : TraversalObservationEvent(Code, PhysicsNetId);

// Role value and override flag are validated then discarded, even for the own actor.
internal sealed record VanillaRoleReceiptEvent(int Code, int? To, uint ControlNetId) : RelayEvent(Code, To);
internal sealed record LocalResetReceiptEvent(int Code, int ToClient, uint ControlNetId) : RelayEvent(Code, ToClient);
internal sealed record LocalAssignmentReceiptEvent(int Code, uint ControlNetId, byte Subject) : RelayEvent(Code, null);

internal sealed record TaskCompletionReceiptEvent(int Code, uint ControlNetId) : RelayEvent(Code, null);

internal sealed record MurderReceiptEvent(int Code, int? Recipient, uint ControlNetId, uint AffectedControlNetId) : RelayEvent(Code, Recipient);

internal sealed record MeetingStartReceiptEvent(int Code, uint ControlNetId) : RelayEvent(Code, null);
internal sealed record MeetingHudReceiptEvent(int Code, int? To, uint MeetingNetId, OfflineMeetingReceiptKind Kind)
    : RelayEvent(Code, To);
internal sealed record MeetingPrivateUpdateEvent(int Code, int? To, uint MeetingNetId) : RelayEvent(Code, To);

// Carries only structural routing, never message text or a command to execute.
internal sealed record ChatReceiptEvent(int Code, int? To, uint ControlNetId) : RelayEvent(Code, To);

internal sealed record LobbyNamesReceiptEvent(int Code, uint ControlNetId, bool ClientKeys, int[] Keys) : RelayEvent(Code, null);
internal sealed record LobbySettingsReceiptEvent(int Code, int? Recipient, uint ControlNetId) : RelayEvent(Code, Recipient);
internal sealed record LobbyCounterReceiptEvent(int Code, uint ControlNetId) : RelayEvent(Code, null);

internal sealed record EhrSettingsReceiptEvent(int Code, int? To, uint ControlNetId) : RelayEvent(Code, To);
internal sealed record EhrDeathReasonReceiptEvent(int Code, uint ControlNetId, byte PlayerId) : RelayEvent(Code, null);

internal sealed record ParticipantPresentationReceiptEvent(int Code, uint ControlNetId) : RelayEvent(Code, null);

internal sealed record ParticipantTransitReceiptEvent(int Code, uint ControlNetId) : RelayEvent(Code, null);

internal sealed record ExileReceiptEvent(int Code, int? To, uint ControlNetId) : RelayEvent(Code, To);

internal sealed record ParticipantRoleEffectReceiptEvent(int Code, int? To, uint ControlNetId, uint? TargetControlNetId, bool AffectsTarget) : RelayEvent(Code, To);

internal sealed record ParticipantPetReceiptEvent(int Code, int? To, uint SourceNetId, bool AllowEhrControl) : RelayEvent(Code, To);
