// Local EHR client-only lifetime seams. See ../../UPSTREAM.md and LICENSE.
using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace Impostor.Hazel.Udp
{
    internal interface IClientDatagramTransport : IDisposable
    {
        ValueTask ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken);
        ValueTask<byte[]> ReceiveAsync(CancellationToken cancellationToken);
        ValueTask SendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken);
        void Close();
    }

    internal interface IClientClock
    {
        long Milliseconds { get; }
        ValueTask DelayAsync(int milliseconds, CancellationToken cancellationToken);
    }

    internal sealed class ClientClock : IClientClock
    {
        public long Milliseconds => (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency));
        public ValueTask DelayAsync(int milliseconds, CancellationToken cancellationToken) =>
            new ValueTask(Task.Delay(milliseconds, cancellationToken));
    }

    /// <summary>Immutable local inbound profile; these are not server protocol maxima.</summary>
    public sealed class ClientIngressLimits
    {
        public const int MaximumCapacity = 4096;
        public const int MaximumAcceptedDatagramBytes = 65507;
        public ClientIngressLimits(int capacity = 64, int maximumDatagramBytes = 1206)
        {
            if (capacity < 1 || capacity > MaximumCapacity) throw new ArgumentOutOfRangeException(nameof(capacity));
            if (maximumDatagramBytes < 4 || maximumDatagramBytes > MaximumAcceptedDatagramBytes)
                throw new ArgumentOutOfRangeException(nameof(maximumDatagramBytes));
            Capacity = capacity;
            MaximumDatagramBytes = maximumDatagramBytes;
        }
        public int Capacity { get; }
        public int MaximumDatagramBytes { get; }
    }

    // Pauses at actual production dequeue/publication boundaries, never an alternative model.
    internal sealed class ClientTestHooks
    {
        public Func<CancellationToken, ValueTask> BeforeDequeue { get; set; }
        public Action<UdpConnection.Packet> AfterReliablePacketPublished { get; set; }
        // Actual admission-to-submission boundaries; neither hook substitutes transport behavior.
        public Action BeforeConnectSubmission { get; set; }
        public Action BeforeSendSubmission { get; set; }
    }

    public enum ClientTermination
    {
        None, Disposed, LocalDisconnect, RemoteDisconnect, InboundOverload,
        InvalidDatagram, ConnectTimeout, ConnectCancelled, TransportFault, ParserFault,
        MaintenanceFault, ReliableTimeout
    }

    /// <summary>Local courtesy-send status only; none of these values confirms remote removal.</summary>
    public enum ClientFarewellOutcome
    {
        NotRequested, Pending, SendReturned, SendFailed, DeadlineExpired, Aborted
    }

    internal sealed class ClientDatagramTransport : IClientDatagramTransport
    {
        // Tests replace this with a throwing counter before exercising any public gate.
        internal static Func<IClientDatagramTransport> Factory = () => new ClientDatagramTransport();
        private readonly UdpClient _socket = new UdpClient { DontFragment = false };
        public ValueTask ConnectAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _socket.Connect(endpoint);
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.CompletedTask;
        }
        public async ValueTask<byte[]> ReceiveAsync(CancellationToken cancellationToken) =>
            (await _socket.ReceiveAsync(cancellationToken).ConfigureAwait(false)).Buffer;
        public async ValueTask SendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken)
        {
            await _socket.SendAsync(bytes, cancellationToken).ConfigureAwait(false);
        }
        public void Close() => _socket.Close();
        public void Dispose() => _socket.Dispose();
    }
}
