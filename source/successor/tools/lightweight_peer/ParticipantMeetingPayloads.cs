namespace EHR.LightweightPeer;

/// <summary>
/// Pinned Impostor PC19/18+ receive layouts. Private vote/report/overrule fields are consumed
/// and discarded, never cached, projected or used as permission. Counts are local resource bounds.
/// </summary>
internal static class ParticipantMeetingPayloads
{
    internal static void ConsumeData(byte[] data, bool initial = false)
    {
        // Game.Data invokes initial Deserialize only when the spawn body is nonempty.
        // Empty initializer therefore means no payload evidence, not an empty vote list.
        if (initial && data.Length == 0) return;
        var reader = new WireReader(data);
        var count = reader.PackedUInt32();
        if (count > ProtocolProfile.MaxClients) throw new PeerProtocolException("Meeting vote-area count exceeds bounded profile.");
        for (var i = 0u; i < count; i++)
        {
            var (_, area) = reader.Frame(); // Tag is a private participant association; discard.
            _ = area.Byte(); // votedForId, including wire sentinels.
            _ = area.Bool(); // didReport.
            area.End();
        }
        // WireGameVersion is PC19, newer than Impostor's July 15 2026 JudgeMinVersion.
        // Missing legacy suffix is unsupported, not guessed from remaining-byte count.
        var overrules = ReadCount(reader);
        for (var i = 0; i < overrules; i++)
        {
            var (_, overrule) = reader.Frame();
            _ = overrule.Byte(); // Target, not exported.
            _ = overrule.UInt16(); // Raw nonce; no authority is inferred.
            overrule.End();
        }
        reader.End();
    }

    internal static void ConsumeVotingComplete(WireReader reader)
    {
        var count = ReadCount(reader);
        for (var i = 0; i < count; i++)
        {
            var (_, state) = reader.Frame();
            // Current Impostor reads framed states and disposes them without decoding bodies.
            // Preserve that primary-source contract, bounded by enclosing frame/packet limits;
            // do not import an older client's one-byte body assumption or expose these bytes.
            _ = state.Rest(ProtocolProfile.MaxComponentBytes);
            state.End();
        }
        _ = reader.Byte(); // Exiled player ID, discarded.
        _ = reader.Bool(); // Tie, discarded.
        _ = reader.Bool(); // wasOverruled, required current-version field.
        _ = reader.UInt16(); // overrideId, discarded.
    }

    private static int ReadCount(WireReader reader)
    {
        var count = reader.PackedInt32();
        if (count < 0 || count > ProtocolProfile.MaxClients)
            throw new PeerProtocolException("Meeting list count exceeds bounded profile.");
        return count;
    }
}
