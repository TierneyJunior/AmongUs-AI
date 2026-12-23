using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("LightweightTransport")]
[assembly: InternalsVisibleTo("LightweightPeerTests")]

namespace EHR.LightweightPeer;

/// <summary>Explicit source-derived receive profile. This is not native game compatibility.</summary>
public enum ParticipantBootstrapProfile { None, Pc19SkeldStrict }

/// <summary>
/// A reducer-created lifecycle fence, never an ActorEpoch or SubjectObservationEpoch.
/// Reference identity, not caller-supplied fields, is checked before attempting lifecycle Ready.
/// </summary>
public sealed class BootstrapEpoch
{
    internal BootstrapEpoch(RoundEpoch round, long generation) { Round = round; Generation = generation; }
    public RoundEpoch Round { get; }
    public long Generation { get; }
}

/// <summary>Only structural layout evidence is retained. No ship system values or action permissions.</summary>
public sealed record ParticipantBootstrapReceipt(ParticipantBootstrapProfile Profile, uint ShipNetId,
    RoundEpoch Round, long Generation, string LayoutRevision);
