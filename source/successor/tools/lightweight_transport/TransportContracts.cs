using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using EHR.LightweightPeer;

[assembly: InternalsVisibleTo("LightweightTransport.Tests")]
[assembly: InternalsVisibleTo("LightweightTransport.Hazel")]
[assembly: InternalsVisibleTo("Hazel.ClientLifecycle.Tests")]
[assembly: InternalsVisibleTo("HeadlessRuntimeHost")]

namespace EHR.LightweightTransport;

/// <summary>Inputs never enable this checkpoint, including after October 20.</summary>
public sealed record LiveConnectionRequest(string Address, int Port, string Profile, bool RequestedEnable, DateTimeOffset RequestedAt);

public static class LiveTransportGate
{
    public const bool SupportsLiveConnections = false;

    public static Task OpenAsync(LiveConnectionRequest request, CancellationToken cancellationToken = default)
        => OpenWithFactoryAsync(request, () => throw new InvalidOperationException("No runtime driver registered."), cancellationToken);

    internal static Task OpenWithFactoryAsync(LiveConnectionRequest? request,
        Func<ITransportDriver> factory, CancellationToken cancellationToken = default)
    {
        // Unconditional, BEFORE inspecting input or invoking a factory. No feature flag, date,
        // configuration value, environment variable or cancellation outcome enables live work.
        return Task.FromException(new NotSupportedException("Live transport is disabled in this checkpoint."));
    }
}

internal enum DriverState { NotConnected, Connecting, Connected }
internal enum TransportOutcome
{
    TransportConnected, Cancelled, ConnectDeadline, ConnectReturnedNotConnected, ConnectFailed,
    RemoteDisconnected, LocalDisconnected, Disposed, HealthStateLost, LifetimeExpired,
    MalformedInbound, InboundOverflow, ProtocolRejected, SendFailed, SendStateLost, ProtocolRemoved
}
internal enum WriteOutcome { AttemptReturned, Empty, Busy, RateLimited, StaleOrTerminal, RejectedState, Failed }
internal enum FarewellOutcome { NotRequested, Pending, SendReturned, SendFailed, DeadlineExpired, Aborted }
internal sealed record ConnectReceipt(long Epoch, TransportOutcome Outcome);

/// <summary>AttemptReturned is not delivery, ACK, admission, or game success.</summary>
internal sealed record WriteReceipt(long Epoch, long Attempt, WriteOutcome Outcome)
{
    public bool DeliveryConfirmed => false;
    public bool Acknowledged => false;
}

internal sealed record TransportSnapshot(long Epoch, bool Connected, bool Terminal,
    TransportOutcome? TerminalReason, int InboundCount, int OutboundCount, int SendAttempts,
    long LastCallbackArrivalOrdinal, PeerSnapshot? Protocol);

/// <summary>Local milestones only. CloseRequested and farewell results never prove remote removal.</summary>
internal sealed record TransportCleanupSnapshot(long Epoch, bool CloseRequested, bool CompletionSucceeded,
    bool CompletionFaulted, FarewellOutcome Farewell, bool HasTerminalError);

internal static class TransportLimits
{
    public const int MaxApplicationBytes = 1100; // Original conservative profile policy, not a universal MTU.
    // EHR Bed Wars regularly emits more than 700 individual updates per
    // second. Buffer a short burst at the original datagram size. Both
    // receiver stages stay bounded at 512, and overload still ends play.
    public const int MaxPrivateDatagramBytes = 1206;
    public const int MatchQueueCapacity = 512;
    public static int PrivateHeaderBytes(DeliveryKind kind) =>
        kind == DeliveryKind.Reliable ? 3 : 1;
    public const int MaxInboundMessages = 8;
    public const int MaxOutboundMessages = 4;
    public const int MaxAdmissionAttempts = 8;
    public static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan HealthInterval = TimeSpan.FromMilliseconds(100);
    public static readonly TimeSpan MinSendInterval = TimeSpan.FromMilliseconds(100);

    public static bool ValidDelivery(DeliveryKind delivery)
        => delivery is DeliveryKind.Reliable or DeliveryKind.Unreliable;

    public static IPEndPoint NumericIpv4(string address, int port)
    {
        if (port is < 1 or > 65535 || !IPAddress.TryParse(address, out var parsed)
            || parsed.AddressFamily != AddressFamily.InterNetwork)
            throw new ArgumentException("Only a numeric IPv4 endpoint and a valid port are supported.");
        return new IPEndPoint(parsed, port);
    }
}

/// <summary>Immutable bounded operation selection. Probe caps are deliberately unchanged.</summary>
internal sealed class TransportOperationPolicy
{
    private TransportOperationPolicy(TimeSpan maxLifetime, int maxSendAttempts, bool participantLifecycle)
    {
        if (maxLifetime <= TimeSpan.Zero || maxLifetime > TimeSpan.FromHours(6)
            || maxSendAttempts < 1 || maxSendAttempts > 216_000)
            throw new ArgumentOutOfRangeException(nameof(maxLifetime));
        MaxLifetime = maxLifetime;
        MaxSendAttempts = maxSendAttempts;
        ParticipantLifecycle = participantLifecycle;
    }
    internal static TransportOperationPolicy Probe { get; } =
        new(TransportLimits.MaxLifetime, TransportLimits.MaxAdmissionAttempts, false);
    internal static TransportOperationPolicy LocalIntro { get; } =
        new(TimeSpan.FromSeconds(30), TransportLimits.MaxAdmissionAttempts, false);
    // Sequential joins, labels, colors and the host's countdown share the
    // first 29 seconds. Five writes per guest, ending at its own Ready.
    internal static TransportOperationPolicy LocalGroupIntro { get; } =
        new(TimeSpan.FromSeconds(45), 5, false);
    internal static TransportOperationPolicy LocalGroupStep { get; } =
        new(TimeSpan.FromSeconds(45), 6, false);
    internal static TransportOperationPolicy LocalGroupCourse { get; } =
        new(TimeSpan.FromSeconds(55), 5 + MaxCourseSteps, false);
    // Separate opt-in Local course. Five admission writes and at most twelve
    // movement writes for the first guest. The stationary peer cannot step.
    internal const int MaxCourseSteps = 12;
    internal static TransportOperationPolicy LocalCourse { get; } =
        new(TimeSpan.FromSeconds(40), 5 + MaxCourseSteps, false);
    internal const int MaxWaypointSteps = 40;
    internal static TransportOperationPolicy LocalWaypoints { get; } =
        new(TimeSpan.FromSeconds(65), 5 + MaxWaypointSteps, false);
    internal const int MaxExtendedSteps = 64;
    // V11 only. Five setup writes and one write per confirmed stride.
    internal const int MaxLongRouteSteps = 160;
    internal static TransportOperationPolicy LocalLongRoute { get; } =
        new(TimeSpan.FromSeconds(160), 5 + MaxLongRouteSteps, false);
    internal static TransportOperationPolicy LocalExtended { get; } =
        new(TimeSpan.FromSeconds(85), 5 + MaxExtendedSteps, false);
    internal bool IsAdmissionProbe => this == Probe || this == LocalIntro || this == LocalCourse || this == LocalWaypoints
        || this == LocalExtended || this == LocalLongRoute || this == LocalGroupIntro || this == LocalGroupStep || this == LocalGroupCourse;
    internal static TransportOperationPolicy ParticipantRuntime { get; } =
        new(TimeSpan.FromHours(6), 216_000, true);
    internal TimeSpan MaxLifetime { get; }
    internal int MaxSendAttempts { get; }
    internal bool ParticipantLifecycle { get; }
}

/// <summary>One atomic reducer/controller view. ReadyAttempted never means ACK or delivery.</summary>
internal sealed record AtomicParticipantContext(long TransportEpoch, PeerSnapshot Snapshot,
    OfflineOwnSubjectObservation? Subject, ParticipantBootstrapReceipt? BootstrapReceipt,
    BootstrapEpoch? BootstrapEpoch, bool ReadyAttempted);

/// <summary>Owned application body. No Hazel header, nonce, retransmission or wire-order claim.</summary>
internal sealed class OwnedInbound
{
    private readonly byte[] bytes;
    public DeliveryKind Delivery { get; }
    public int Length => bytes.Length;
    public OwnedInbound(ReadOnlySpan<byte> body, DeliveryKind delivery)
        : this(body, delivery, false) { }

    private OwnedInbound(ReadOnlySpan<byte> body, DeliveryKind delivery, bool localMatch)
    {
        int limit = localMatch ?
            TransportLimits.MaxPrivateDatagramBytes - TransportLimits.PrivateHeaderBytes(delivery) :
            TransportLimits.MaxApplicationBytes;
        if (body.Length < 1 || body.Length > limit || !TransportLimits.ValidDelivery(delivery))
            throw new ArgumentException("Invalid application body or delivery.");
        bytes = body.ToArray();
        Delivery = delivery;
    }
    public byte[] CopyBody() => (byte[])bytes.Clone();

    internal static OwnedInbound CopyPrivate(byte[]? source, int offset, int position, int length, DeliveryKind kind)
    {
        // Only the root callback from the pinned private client has this
        // layout. Never turn a partial view or trailing bytes into a frame.
        if (source == null || offset != TransportLimits.PrivateHeaderBytes(kind) || position != 0 ||
            length < 1 || length != source.Length - offset)
            throw new ArgumentException("Invalid private reader extent.");
        return new OwnedInbound(source.AsSpan(offset, length), kind, true);
    }
}

internal interface ITransportDriver : IDisposable
{
    /// <summary>The actual owned source completion; terminal state or deadline expiry is insufficient.</summary>
    Task Completion { get; }
    Task CloseRequested { get; }
    FarewellOutcome Farewell { get; }
    bool HasTerminalError { get; }
    // Only local, payload-free diagnostics. Never record remote strings.
    string? PrivateReceiveFailure => null;
    // Requests abort and checks callback self-join in the caller's execution context.
    Task StopAsync();
    DriverState State { get; }
    Action<OwnedInbound>? OnData { get; set; }
    Action<TransportOutcome>? OnTerminal { get; set; }
    ValueTask ConnectAsync(byte[] helloBody);
    ValueTask SendBodyAsync(byte[] body, DeliveryKind delivery);
    ValueTask DisconnectAsync();
}

/// <summary>Monotonic clock and one-shot callbacks. Schedule must not invoke inline.</summary>
internal interface ITransportClock
{
    // Shared monotonic timebase for same-machine observations only.
    long HostTick => Environment.TickCount64;
    TimeSpan Now { get; }
    IDisposable Schedule(TimeSpan delay, Action callback);
}

/// <summary>
/// Pure helper for a borrowed reader view. It never owns/disposes a Hazel reader.
/// Ordinary callbacks require Position=0 and an exact logical extent. Disconnect callbacks
/// tolerate only the pinned one-byte header discrepancy, and cap the copied physical extent.
/// </summary>
internal static class BorrowedReaderCopy
{
    public static byte[] Data(byte[]? buffer, int offset, int position, int length)
    {
        if (buffer is null || offset < 0 || position != 0 || length < 1
            || length > TransportLimits.MaxApplicationBytes || offset > buffer.Length
            || length > buffer.Length - offset)
            throw new ArgumentException("Invalid borrowed data extent.");
        return buffer.AsSpan(offset, length).ToArray();
    }

    public static byte[] Disconnect(byte[]? buffer, int offset, int position, int length)
    {
        if (buffer is null)
        {
            if (offset == 0 && position == 0 && length == 0) return Array.Empty<byte>();
            throw new ArgumentException("Invalid absent disconnect data.");
        }
        if (offset < 0 || offset > buffer.Length || position != 0 || length < 0)
            throw new ArgumentException("Invalid borrowed disconnect extent.");
        var physicalLength = buffer.Length - offset;
        // The known upstream defect is exactly one unremoved disconnect header, not arbitrary slack.
        if (length > physicalLength && !(offset == 1 && length == buffer.Length))
            throw new ArgumentException("Unsupported disconnect length discrepancy.");
        var count = Math.Min(length, physicalLength);
        if (count > TransportLimits.MaxApplicationBytes)
            throw new ArgumentException("Disconnect data exceeds the bounded profile.");
        return buffer.AsSpan(offset, count).ToArray();
    }
}
