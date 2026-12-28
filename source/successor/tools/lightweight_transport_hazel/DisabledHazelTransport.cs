using EHR.LightweightPeer;
using EHR.LightweightTransport;
using Impostor.Hazel;
using Impostor.Hazel.Abstractions;
using Impostor.Hazel.Udp;
using Microsoft.Extensions.ObjectPool;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Hazel.ClientLifecycle.Tests")]
// The host has separate socket-free replay and explicitly opted-in private-LAN composition.
[assembly: InternalsVisibleTo("HeadlessRuntimeHost")]

namespace EHR.LightweightTransport.Hazel;

/// <summary>
/// Binding for the attributed local patched Impostor.Hazel source. Every general-purpose entry stays
/// hard disabled. Explicit experimental private-LAN facades own restricted probe/participant routes.
/// </summary>
public static class DisabledHazelTransport
{
    public const bool SupportsLiveConnections = false;

    public static Task OpenAsync(LiveConnectionRequest request, CancellationToken cancellationToken = default)
        => LiveTransportGate.OpenWithFactoryAsync(request,
            () => new PinnedDriver(TransportLimits.NumericIpv4(request.Address, request.Port)), cancellationToken);

    // The friend harness supplies an already-constructed fake-injected actual source client.
    // This seam never accepts an endpoint or constructs a transport/socket of its own.
    internal static ITransportDriver CreateForOfflineTests(UdpClientConnection client) => new PinnedDriver(client);
    internal static ITransportDriver CreateForMatchReplay(UdpClientConnection client) => new PinnedDriver(client, true);

    // Only the separately reviewed bounded probe calls this after private-target/explicit-opt-in
    // validation. General OpenAsync still rejects unconditionally before reaching its factory.
    internal static ITransportDriver CreateForExperimentalLanProbe(System.Net.IPEndPoint endpoint) => new PinnedDriver(endpoint);

    // Distinct experimental independent-client composition. Still private-target/explicit-opt-in
    // only; general OpenAsync and the bounded probe remain unchanged. One source per participant.
    internal static ITransportDriver CreateForIndependentParticipant(LanAdmissionRequest request)
    {
        if (request is null || !request.EnableExperimental || !request.PrivateTestConfirmed
            || !LanAdmissionProbeRunner.TryCreateEndpoint(request, out var endpoint))
            throw new ArgumentException("Independent participant request refused.");
        return new PinnedDriver(endpoint!);
    }

    internal static ITransportDriver CreateForPrivateMatch(LanAdmissionRequest request)
    {
        if (request is not { EnableExperimental: true, PrivateTestConfirmed: true, Address: "127.0.0.1", Port: 22023 }
            || !LanAdmissionProbeRunner.TryCreateEndpoint(request, out var endpoint))
            throw new ArgumentException("Private Local match request refused.");
        return new PinnedDriver(endpoint!, true);
    }

    // The additional burst capacity is specific to confirmed loopback
    // games. Keep the ordinary adapter and all other profiles unchanged.
    internal static ClientIngressLimits MatchIngress() =>
        new(TransportLimits.MatchQueueCapacity, TransportLimits.MaxPrivateDatagramBytes);

    private sealed class ReaderPoolProvider : IServiceProvider
    {
        public ObjectPool<MessageReader>? Pool { get; set; }
        public object? GetService(Type serviceType)
            => serviceType == typeof(ObjectPool<MessageReader>)
                ? Pool ?? throw new InvalidOperationException("Reader pool is not initialized.")
                : null;
    }

    private sealed class PinnedDriver : ITransportDriver
    {
        private readonly UdpClientConnection connection;
        private readonly bool localMatch;
        private string? receiveFailure;
        public string? PrivateReceiveFailure
        {
            get
            {
                if (!localMatch) return null;
                if (Volatile.Read(ref receiveFailure) is { } detail) return detail;
                // Local enum only. No peer text, exceptions, endpoint or payload.
                return connection.Termination switch
                {
                    ClientTermination.None or ClientTermination.LocalDisconnect or
                        ClientTermination.Disposed or ClientTermination.RemoteDisconnect => null,
                    var why => "source-" + why
                };
            }
        }
        private int disposed;
        public Action<OwnedInbound>? OnData { get; set; }
        public Action<TransportOutcome>? OnTerminal { get; set; }

        public PinnedDriver(System.Net.IPEndPoint endpoint, bool localMatch = false)
            : this(CreateClient(endpoint, localMatch), localMatch) { }

        private static UdpClientConnection CreateClient(System.Net.IPEndPoint endpoint, bool localMatch)
        {
            var provider = new ReaderPoolProvider();
            var pool = new DefaultObjectPool<MessageReader>(new MessageReaderPolicy(provider), maximumRetained: 16);
            provider.Pool = pool; // Assign BEFORE MessageReaderPolicy.Create/Get can resolve it.
            // IMPORTANT: this constructor creates a real socket. General OpenAsync never reaches
            // it; only separately validated experimental private-LAN composition may. Compilation/fake tests do not.
            // Client lifetime changes live in the reviewed source project, not this adapter.
            return localMatch ? new UdpClientConnection(endpoint, pool, MatchIngress(), IPMode.IPv4)
                : new UdpClientConnection(endpoint, pool, IPMode.IPv4);
        }

        public PinnedDriver(UdpClientConnection client, bool localMatch = false)
        {
            this.localMatch = localMatch;
            connection = client ?? throw new ArgumentNullException(nameof(client));
            // Public fields, not multicast async events: install exactly one adapter-owned handler.
            connection.DataReceived = ReceiveBorrowed;
            connection.Disconnected = ReceiveDisconnect;
        }

        public Task Completion => connection.Completion;
        public Task CloseRequested => connection.CloseRequested;
        public FarewellOutcome Farewell => connection.FarewellOutcome switch
        {
            ClientFarewellOutcome.Pending => FarewellOutcome.Pending,
            ClientFarewellOutcome.SendReturned => FarewellOutcome.SendReturned,
            ClientFarewellOutcome.SendFailed => FarewellOutcome.SendFailed,
            ClientFarewellOutcome.DeadlineExpired => FarewellOutcome.DeadlineExpired,
            ClientFarewellOutcome.Aborted => FarewellOutcome.Aborted,
            _ => FarewellOutcome.NotRequested
        };
        public bool HasTerminalError => connection.TerminalException is not null;
        public Task StopAsync()
        {
            Dispose();
            return connection.StopAsync(); // Same source task and caller-context self-join guard.
        }

        public DriverState State => Volatile.Read(ref disposed) != 0 ? DriverState.NotConnected : connection.State switch
        {
            ConnectionState.Connected => DriverState.Connected,
            ConnectionState.Connecting => DriverState.Connecting,
            _ => DriverState.NotConnected
        };

        public async ValueTask ConnectAsync(byte[] helloBody)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            RequireBody(helloBody);
            // BODY only. Hazel itself adds transport-version zero and the Hello nonce.
            // The local source honors this budget; the controller also owns its independent deadline.
            await connection.ConnectAsync((byte[])helloBody.Clone(), checked((int)TransportLimits.ConnectTimeout.TotalMilliseconds)).ConfigureAwait(false);
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            if (State != DriverState.Connected)
                throw new InvalidOperationException("Connect returned without a connected transport.");
        }

        public async ValueTask SendBodyAsync(byte[] body, DeliveryKind delivery)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref disposed) != 0, this);
            RequireBody(body);
            var messageType = delivery switch
            {
                DeliveryKind.Reliable => MessageType.Reliable,
                DeliveryKind.Unreliable => MessageType.Unreliable,
                _ => throw new ArgumentException("Unsupported delivery kind.")
            };
            if (State != DriverState.Connected) throw new InvalidOperationException("Transport is not connected.");
            // BODY only; SendBytes owns transport framing/reliability. Do not add an envelope.
            await connection.SendBytes((byte[])body.Clone(), messageType).ConfigureAwait(false);
            if (State != DriverState.Connected) throw new InvalidOperationException("Transport state was lost during send.");
            // A normal return is only a send attempt, not remote delivery or ACK.
        }

        public async ValueTask DisconnectAsync()
        {
            if (Volatile.Read(ref disposed) != 0) return;
            // Only the explicit normal operator path calls this. The source owns one bounded
            // courtesy attempt; a return still does not confirm delivery or remote cleanup.
            // Fixed bounded local reason. Do not echo remote strings or user identifiers.
            await connection.Disconnect("bounded adapter disconnect").ConfigureAwait(false);
        }

        private ValueTask ReceiveBorrowed(DataReceivedEventArgs args)
        {
            if (Volatile.Read(ref disposed) != 0) return ValueTask.CompletedTask;
            string stage = "sender";
            try
            {
                if (!ReferenceEquals(args.Sender, connection)) throw new ArgumentException("Unexpected sender.");
                stage = "delivery";
                var delivery = args.Type switch
                {
                    MessageType.Reliable => DeliveryKind.Reliable,
                    MessageType.Unreliable => DeliveryKind.Unreliable,
                    _ => throw new ArgumentException("Unsupported inbound delivery.")
                };
                var reader = args.Message;
                stage = "extent";
                if (localMatch && (reader.Buffer.Length == 0 || reader.Buffer[0] != (byte)args.Type))
                    throw new ArgumentException("Inconsistent private header.");
                var received = localMatch ?
                    OwnedInbound.CopyPrivate(reader.Buffer, reader.Offset, reader.Position, reader.Length, delivery) :
                    new OwnedInbound(BorrowedReaderCopy.Data(reader.Buffer, reader.Offset, reader.Position, reader.Length), delivery);
                stage = "consumer";
                OnData?.Invoke(received);
            }
            catch (Exception)
            {
                if (localMatch)
                {
                    var detail = stage == "extent" && args.Message is { } reader
                        ? $"{stage}-{(args.Type == MessageType.Reliable ? "r" : "u")}-{reader.Length}-at{reader.Offset}-pos{reader.Position}"
                        : stage;
                    Interlocked.CompareExchange(ref receiveFailure, detail, null);
                }
                OnTerminal?.Invoke(TransportOutcome.MalformedInbound);
            }
            // Never retain, Copy(), recycle or Dispose the borrowed root callback reader.
            return ValueTask.CompletedTask;
        }

        private ValueTask ReceiveDisconnect(DisconnectedEventArgs args)
        {
            if (Volatile.Read(ref disposed) != 0) return ValueTask.CompletedTask;
            var outcome = TransportOutcome.RemoteDisconnected;
            try
            {
                var reader = args.Message;
                if (reader is not null)
                    _ = BorrowedReaderCopy.Disconnect(reader.Buffer, reader.Offset, reader.Position, reader.Length);
                // Reason and optional copied payload deliberately are not retained or logged.
            }
            catch (Exception)
            {
                if (localMatch) Interlocked.CompareExchange(ref receiveFailure, "disconnect", null);
                outcome = TransportOutcome.MalformedInbound;
            }
            OnTerminal?.Invoke(outcome);
            return ValueTask.CompletedTask;
        }

        private static void RequireBody(byte[] body)
        {
            ArgumentNullException.ThrowIfNull(body);
            if (body.Length is < 1 or > TransportLimits.MaxApplicationBytes)
                throw new ArgumentException("Body exceeds the bounded transport profile.");
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            OnData = null;
            OnTerminal = null;
            // Non-null no-op delegates avoid relying on nullable annotations of the pinned package.
            connection.DataReceived = _ => ValueTask.CompletedTask;
            connection.Disconnected = _ => ValueTask.CompletedTask;
            connection.Dispose();
            // Synchronous request only. The owner separately awaits the exact source Completion.
        }
    }
}
