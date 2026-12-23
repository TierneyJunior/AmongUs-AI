// Local client lifetime repair of Impostor.Hazel afbf4e4. See ../../UPSTREAM.md.
using System;
using System.Collections.Generic;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Impostor.Hazel.Abstractions;
using Microsoft.Extensions.ObjectPool;

namespace Impostor.Hazel.Udp
{
    /// <summary>A single-attempt client with bounded ingress and observable asynchronous shutdown.</summary>
    public class UdpClientConnection : UdpConnection, IAsyncDisposable
    {
        private readonly object _lifetime = new object();
        private readonly IClientDatagramTransport _transport;
        private readonly IClientClock _clock;
        private readonly ClientIngressLimits _limits;
        private readonly ClientTestHooks _hooks;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly CancellationTokenSource _deadlineStop = new CancellationTokenSource();
        private readonly CancellationTokenSource _farewellStop = new CancellationTokenSource();
        private readonly TaskCompletionSource<bool> _connectOutcome = NewCompletion<bool>();
        private readonly TaskCompletionSource<bool> _operationsDrained = NewCompletion<bool>();
        private readonly TaskCompletionSource<ClientTermination> _completion = NewCompletion<ClientTermination>();
        private readonly TaskCompletionSource<bool> _closeRequested = NewCompletion<bool>();
        private readonly AsyncLocal<int> _callbackDepth = new AsyncLocal<int>();
        private Task _receiveTask = Task.CompletedTask;
        private Task _parserTask = Task.CompletedTask;
        private Task _maintenanceTask = Task.CompletedTask;
        private Task _connectTask = Task.CompletedTask;
        private Task _deadlineTask = Task.CompletedTask;
        private Task _farewellTask = Task.CompletedTask;
        private Task _farewellDeadlineTask = Task.CompletedTask;
        private Task _disconnectNotificationTask = Task.CompletedTask;
        private bool _started;
        private bool _connectAttempted;
        private bool _terminal;
        private int _activeOperations;
        private int _queueCount;
        private int _queueBytes;
        private int _highWaterCount;
        private int _highWaterBytes;
        private int _maintenanceStarts;
        private long _nextPing = long.MaxValue;
        private long _connectDeadline;
        private ClientTermination _termination;
        private Exception _terminalException;
        private Exception _cleanupException;
        private int _closeStarted;
        private int _farewellOutcome;
        private long _farewellDeadline;

        // A conservative local courtesy budget, not a wire/protocol timeout or a drain guarantee.
        public const int DisconnectGraceMilliseconds = 250;

        public UdpClientConnection(IPEndPoint remoteEndPoint, ObjectPool<MessageReader> readerPool, IPMode ipMode = IPMode.IPv4)
            : this(remoteEndPoint, readerPool, new ClientIngressLimits(), ipMode) { }

        /// <summary>Creates a client with an explicit validated inbound profile. This creates a socket;
        /// callers must enforce authorization/live gates before invoking it.</summary>
        public UdpClientConnection(IPEndPoint remoteEndPoint, ObjectPool<MessageReader> readerPool,
            ClientIngressLimits limits, IPMode ipMode = IPMode.IPv4)
            : this(remoteEndPoint, readerPool, CreateProfileTransport(remoteEndPoint, readerPool, limits), new ClientClock(), limits, null, ipMode) { }

        private static IClientDatagramTransport CreateProfileTransport(IPEndPoint endpoint,
            ObjectPool<MessageReader> readerPool, ClientIngressLimits limits)
        {
            if (endpoint == null) throw new ArgumentNullException(nameof(endpoint));
            if (readerPool == null) throw new ArgumentNullException(nameof(readerPool));
            if (limits == null) throw new ArgumentNullException(nameof(limits));
            return ClientDatagramTransport.Factory();
        }

        internal UdpClientConnection(IPEndPoint remoteEndPoint, ObjectPool<MessageReader> readerPool,
            IClientDatagramTransport transport, IClientClock clock, ClientIngressLimits limits = null,
            ClientTestHooks hooks = null, IPMode ipMode = IPMode.IPv4)
            : base(null, readerPool, limits ?? new ClientIngressLimits())
        {
            EndPoint = remoteEndPoint ?? throw new ArgumentNullException(nameof(remoteEndPoint));
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _limits = limits ?? new ClientIngressLimits();
            _hooks = hooks;
            IPMode = ipMode;
        }

        // Distinguish our expected local terminal-admission rejection from a real transport or
        // subscriber ObjectDisposedException. Only this class's terminal guard creates this type.
        private sealed class ClientStoppedException : ObjectDisposedException
        {
            public ClientStoppedException() : base(nameof(UdpClientConnection)) { }
        }

        private static TaskCompletionSource<T> NewCompletion<T>() =>
            new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<ClientTermination> Completion => _completion.Task;
        /// <summary>Completes after the one close invocation was attempted. This is not I/O quiescence.</summary>
        public Task CloseRequested => _closeRequested.Task;
        public ClientFarewellOutcome FarewellOutcome => (ClientFarewellOutcome)Volatile.Read(ref _farewellOutcome);
        public ClientTermination Termination { get { lock (_lifetime) return _termination; } }
        public Exception TerminalException { get { lock (_lifetime) return _terminalException; } }
        internal int QueuedDatagrams { get { lock (_lifetime) return _queueCount; } }
        internal int QueuedBytes { get { lock (_lifetime) return _queueBytes; } }
        internal int HighWaterDatagrams { get { lock (_lifetime) return _highWaterCount; } }
        internal int HighWaterBytes { get { lock (_lifetime) return _highWaterBytes; } }
        internal int MaintenanceStarts => Volatile.Read(ref _maintenanceStarts);
        internal bool OwnedTasksCompleted => _receiveTask.IsCompleted && _parserTask.IsCompleted &&
            _maintenanceTask.IsCompleted && _connectTask.IsCompleted && _deadlineTask.IsCompleted &&
            _farewellTask.IsCompleted && _farewellDeadlineTask.IsCompleted && _disconnectNotificationTask.IsCompleted;
        internal override bool UsesOwnedClientLifetime => true;
        internal override long ClientMilliseconds => _clock.Milliseconds;
        internal override void ClientReliablePacketPublished(Packet packet) =>
            _hooks?.AfterReliablePacketPublished?.Invoke(packet);

        public override Task StartAsync()
        {
            lock (_lifetime)
            {
                ThrowIfTerminal();
                if (_started) return Task.CompletedTask;
                _started = true;
                // Tasks are registered under the same lock as the irreversible terminal latch.
                _parserTask = Task.Run(ParseAsync);
                _maintenanceTask = Task.Run(MaintainAsync);
            }
            return Task.CompletedTask;
        }

        public override ValueTask ConnectAsync(byte[] bytes = null, int timeout = 5000) =>
            ConnectAsync(bytes, timeout, CancellationToken.None);

        public async ValueTask ConnectAsync(byte[] bytes, int timeout, CancellationToken cancellationToken)
        {
            if (timeout <= 0) throw new ArgumentOutOfRangeException(nameof(timeout));
            bool admitted = false;
            try
            {
                lock (_lifetime)
                {
                    ThrowIfTerminal();
                    if (_connectAttempted) throw new InvalidOperationException("A client instance supports one connect attempt.");
                    _connectAttempted = true;
                    // Own the public observer too, including its cancellation registration. The core
                    // worker alone does not cover this method's final continuation.
                    _activeOperations++;
                    admitted = true;
                    if (!cancellationToken.IsCancellationRequested)
                    {
                        _state = ConnectionState.Connecting;
                        var ownedBytes = bytes == null ? null : (byte[])bytes.Clone();
                        _connectDeadline = _clock.Milliseconds + timeout;
                        _deadlineTask = Task.Run(ObserveConnectDeadlineAsync);
                        _connectTask = Task.Run(() => ConnectCoreAsync(ownedBytes));
                    }
                }
                using (cancellationToken.Register(() => RequestStop(ClientTermination.ConnectCancelled)))
                {
                    bool connected = await _connectOutcome.Task.ConfigureAwait(false);
                    lock (_lifetime)
                    {
                        if (connected && !_terminal && _state == ConnectionState.Connected) return;
                        if (_termination == ClientTermination.ConnectCancelled)
                            throw new OperationCanceledException(cancellationToken);
                        if (_termination == ClientTermination.ConnectTimeout)
                            throw new TimeoutException("The Hazel connect deadline elapsed.");
                        throw new HazelException("The Hazel client terminated before connect completed.", _terminalException);
                    }
                }
            }
            finally { if (admitted) EndOperation(); }
        }

        private async Task ConnectCoreAsync(byte[] bytes)
        {
            try
            {
                lock (_lifetime) { if (_terminal) return; }
                // The published core task owns this admitted operation, including a blocking
                // synchronous transport prefix. Never hold terminal admission across that call.
                _hooks?.BeforeConnectSubmission?.Invoke();
                lock (_lifetime) { if (_terminal) return; }
                _stop.Token.ThrowIfCancellationRequested();
                await _transport.ConnectAsync(EndPoint, _stop.Token).ConfigureAwait(false);
                lock (_lifetime) { if (_terminal) return; }
                RestartConnection(); // Extension code must not hold the terminal-admission lock.
                lock (_lifetime)
                {
                    if (_terminal) return;
                    StartAsync();
                    _receiveTask = Task.Run(ReceiveAsync);
                }
                await SendHello(bytes, AcknowledgeHello).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (ClientStoppedException) { } // Expected local admission rejection during terminal drain.
            catch (Exception error) { RequestStop(ClientTermination.TransportFault, error); }
        }

        private async Task ObserveConnectDeadlineAsync()
        {
            try
            {
                while (!_deadlineStop.IsCancellationRequested)
                {
                    long remaining = _connectDeadline - _clock.Milliseconds;
                    if (remaining <= 0)
                    {
                        bool stopped;
                        lock (_lifetime)
                            stopped = !_terminal && _state == ConnectionState.Connecting &&
                                LatchStopLocked(ClientTermination.ConnectTimeout, null);
                        if (stopped) CompleteStopSignals();
                        return;
                    }
                    await _clock.DelayAsync((int)Math.Min(remaining, int.MaxValue), _deadlineStop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (_deadlineStop.IsCancellationRequested) { }
            catch (Exception error) { RequestStop(ClientTermination.TransportFault, error); }
        }

        private void AcknowledgeHello()
        {
            bool timedOut;
            lock (_lifetime)
            {
                if (_terminal || _state != ConnectionState.Connecting) return;
                timedOut = _clock.Milliseconds >= _connectDeadline;
                if (timedOut) LatchStopLocked(ClientTermination.ConnectTimeout, null);
                else
                {
                    _state = ConnectionState.Connected;
                    SchedulePingLocked();
                    _connectOutcome.TrySetResult(true);
                }
            }
            if (timedOut) CompleteStopSignals();
            else
            {
                try { _deadlineStop.Cancel(); }
                catch (ObjectDisposedException) { } // Concurrent completed stop already cancelled it.
            }
        }

        protected virtual void RestartConnection() { }
        protected virtual async ValueTask ResendPacketsIfNeeded() { await ManageReliablePackets().ConfigureAwait(false); }

        private async Task ReceiveAsync()
        {
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    byte[] bytes;
                    try { bytes = await _transport.ReceiveAsync(_stop.Token).ConfigureAwait(false); }
                    // Windows can complete a pending receive with WSA_OPERATION_ABORTED
                    // when Close wins the race with cancellation of the receive token.
                    catch (System.Net.Sockets.SocketException error) when (
                        error.SocketErrorCode == System.Net.Sockets.SocketError.OperationAborted &&
                        Volatile.Read(ref _closeStarted) != 0)
                    {
                        return;
                    }
                    lock (_lifetime)
                    {
                        if (_terminal) return;
                        if (!ValidDatagram(bytes))
                        {
                            LatchStopLocked(ClientTermination.InvalidDatagram, null);
                        }
                        else if (Pipeline.Writer.TryWrite(bytes))
                        {
                            _queueCount++;
                            _queueBytes += bytes.Length;
                            _highWaterCount = Math.Max(_highWaterCount, _queueCount);
                            _highWaterBytes = Math.Max(_highWaterBytes, _queueBytes);
                            continue;
                        }
                        else
                        {
                            // This single producer never waits or spawns pending writers.
                            LatchStopLocked(ClientTermination.InboundOverload, null);
                        }
                    }
                    CompleteStopSignals();
                    return;
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested) { }
            catch (Exception error) { RequestStop(ClientTermination.TransportFault, error); }
        }

        private bool ValidDatagram(byte[] bytes)
        {
            if (bytes == null || bytes.Length == 0 || bytes.Length > _limits.MaximumDatagramBytes) return false;
            switch (bytes[0])
            {
                case (byte)MessageType.Reliable:
                case (byte)UdpSendOption.Ping:
                case (byte)UdpSendOption.Acknowledgement:
                    // Preserve upstream ACK behavior: 3-byte ID, optional bitmap ONLY at length 4.
                    // Longer ACK payloads remain ignored as upstream, within this profile's size cap.
                    return bytes.Length >= 3;
                case (byte)UdpSendOption.Hello: return bytes.Length >= 4;
                default: return true; // Unreliable, disconnect, and upstream's unknown-option fallback.
            }
        }

        private async Task ParseAsync()
        {
            MessageReader reader = null;
            try
            {
                reader = new MessageReader(_readerPool);
                while (!_stop.IsCancellationRequested)
                {
                    if (_hooks?.BeforeDequeue != null)
                        await _hooks.BeforeDequeue(_stop.Token).ConfigureAwait(false);
                    if (!await Pipeline.Reader.WaitToReadAsync(_stop.Token).ConfigureAwait(false)) break;
                    byte[] bytes;
                    lock (_lifetime)
                    {
                        if (_terminal) break;
                        if (!Pipeline.Reader.TryRead(out bytes)) continue;
                        _queueCount--;
                        _queueBytes -= bytes.Length;
                    }
                    reader.Update(bytes);
                    await HandleReceive(reader, bytes.Length).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (ClientStoppedException) { } // Expected local admission rejection during terminal drain.
            catch (Exception error) { RequestStop(ClientTermination.ParserFault, error); }
            finally
            {
                // Do not put this private root reader into a static/shared pool with retained bytes.
                reader?.Update(Array.Empty<byte>());
            }
        }

        internal override async ValueTask HandleReceive(MessageReader message, int bytesReceived)
        {
            lock (_lifetime) { if (_terminal) return; }
            await base.HandleReceive(message, bytesReceived).ConfigureAwait(false);
        }

        protected override async ValueTask InvokeDataReceived(MessageReader message, MessageType messageType)
        {
            Func<DataReceivedEventArgs, ValueTask> handler;
            lock (_lifetime)
            {
                if (_terminal) return;
                handler = DataReceived;
                if (handler == null) return;
                // Reserve callback admission, including after the reliable ACK await. A previously
                // admitted callback is in flight; never execute subscriber code while holding this lock.
                _activeOperations++;
            }
            _callbackDepth.Value++;
            try { await handler(new DataReceivedEventArgs(this, message, messageType)).ConfigureAwait(false); }
            catch (Exception error) { RequestStop(ClientTermination.ParserFault, error); }
            finally { _callbackDepth.Value--; EndOperation(); }
        }

        private async Task MaintainAsync()
        {
            Interlocked.Increment(ref _maintenanceStarts);
            try
            {
                while (!_stop.IsCancellationRequested)
                {
                    await _clock.DelayAsync(100, _stop.Token).ConfigureAwait(false);
                    lock (_lifetime) { if (_terminal) return; }
                    await ResendPacketsIfNeeded().ConfigureAwait(false);
                    bool ping;
                    lock (_lifetime)
                    {
                        if (_terminal) return;
                        ping = _state == ConnectionState.Connected && _clock.Milliseconds >= _nextPing;
                        if (ping) SchedulePingLocked();
                    }
                    if (ping) await SendOwnedClientKeepAlive().ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
            catch (ClientStoppedException) { } // Expected local admission rejection during terminal drain.
            catch (Exception error) { RequestStop(ClientTermination.MaintenanceFault, error); }
        }

        internal override void ResetOwnedClientKeepAlive()
        {
            lock (_lifetime) { if (!_terminal) SchedulePingLocked(); }
        }
        private void SchedulePingLocked() => _nextPing = KeepAliveInterval == Timeout.Infinite ||
            _state != ConnectionState.Connected ? long.MaxValue : _clock.Milliseconds + KeepAliveInterval;

        private void BeginOperation(bool requireConnected)
        {
            lock (_lifetime)
            {
                ThrowIfTerminal();
                if (requireConnected && _state != ConnectionState.Connected)
                    throw new InvalidOperationException("The client is not connected.");
                _activeOperations++;
            }
        }
        private void EndOperation()
        {
            lock (_lifetime)
            {
                _activeOperations--;
                if (_terminal && _activeOperations == 0) _operationsDrained.TrySetResult(true);
            }
        }
        private void ThrowIfTerminal()
        {
            if (_terminal) throw new ClientStoppedException();
        }

        public override async ValueTask SendBytes(byte[] bytes, MessageType sendOption = MessageType.Unreliable)
        {
            BeginOperation(true);
            try { await base.SendBytes(bytes, sendOption).ConfigureAwait(false); }
            finally { EndOperation(); }
        }
        public override async ValueTask SendAsync(IMessageWriter message)
        {
            BeginOperation(true);
            try { await base.SendAsync(message).ConfigureAwait(false); }
            finally { EndOperation(); }
        }
        protected override async ValueTask WriteBytesToConnection(byte[] bytes, int length)
        {
            BeginOperation(false);
            try
            {
                lock (_lifetime) { ThrowIfTerminal(); }
                // Admission is atomic; invocation is deliberately outside the lock. An already
                // admitted call may race close, but remains owned until its real prefix/continuation
                // returns. Stop observed at the final checks suppresses the native call.
                _hooks?.BeforeSendSubmission?.Invoke();
                lock (_lifetime) { ThrowIfTerminal(); }
                _stop.Token.ThrowIfCancellationRequested();
                await _transport.SendAsync(bytes.AsMemory(0, length), _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { throw; }
            catch (ClientStoppedException) { throw; }
            catch (Exception error)
            {
                RequestStop(ClientTermination.TransportFault, error);
                throw;
            }
            finally { EndOperation(); }
        }

        /// <summary>
        /// Revokes locally at the terminal admission latch. A connected operator disconnect admits one bare
        /// type-9 courtesy attempt, bounded by a local monotonic deadline before close is requested.
        /// Neither a send return nor close proves delivery, remote removal, or completed cleanup.
        /// Completion still joins the actual send and every callback if either ignores cancellation.
        /// </summary>
        public override ValueTask Disconnect(string reason, MessageWriter writer = null)
        {
            if (writer != null)
            {
                RequestStop(ClientTermination.LocalDisconnect);
                throw new NotSupportedException("Disconnect payloads are unsupported; the client stopped locally without transmitting the supplied payload.");
            }
            bool courtesy = false;
            lock (_lifetime)
            {
                if (_terminal) return ValueTask.CompletedTask;
                if (_state == ConnectionState.Connected)
                {
                    _farewellDeadline = checked(_clock.Milliseconds + DisconnectGraceMilliseconds);
                    // Reserve notification ownership before the terminal barrier can drain.
                    _activeOperations++;
                    Volatile.Write(ref _farewellOutcome, (int)ClientFarewellOutcome.Pending);
                    LatchStopLocked(ClientTermination.LocalDisconnect, null);
                    // Publish every actual worker under the same admission lock. The deadline does
                    // not await the sender, a subscriber, or cancellation before requesting close.
                    _farewellDeadlineTask = Task.Run(ObserveFarewellDeadlineAsync);
                    _farewellTask = Task.Run(SendFarewellAsync);
                    _disconnectNotificationTask = Task.Run(() => NotifyNormalDisconnectAsync(reason));
                    courtesy = true;
                }
            }
            if (!courtesy) return NotifyAndStopAsync(ClientTermination.LocalDisconnect, reason, null);
            // The irreversible admission latch already stops new work. The one physical-close
            // winner cancels ordinary I/O, avoiding concurrent cancellation/disposal owners.
            return new ValueTask(_disconnectNotificationTask);
        }

        private async Task SendFarewellAsync()
        {
            try
            {
                // This reservation admits the sole new courtesy operation after logical terminal.
                // Previously admitted ordinary calls may still race their final check with stop.
                // Abort/deadline may close I/O; every admitted call remains owned until it returns.
                bool admitted;
                lock (_lifetime)
                {
                    admitted = Volatile.Read(ref _closeStarted) == 0 &&
                        _clock.Milliseconds < _farewellDeadline;
                }
                if (!admitted)
                {
                    SetFarewellOutcome(_clock.Milliseconds >= _farewellDeadline
                        ? ClientFarewellOutcome.DeadlineExpired : ClientFarewellOutcome.Aborted);
                    return;
                }
                // Never hold the lifetime lock across the transport's synchronous prefix. The
                // close watchdog remains independent even if that prefix blocks. The fresh byte
                // array also avoids the public mutable EmptyDisconnectBytes instance.
                await _transport.SendAsync(new byte[] { (byte)UdpSendOption.Disconnect }, _farewellStop.Token).ConfigureAwait(false);
                SetFarewellOutcome(_clock.Milliseconds >= _farewellDeadline
                    ? ClientFarewellOutcome.DeadlineExpired : ClientFarewellOutcome.SendReturned);
            }
            catch (OperationCanceledException) when (_farewellStop.IsCancellationRequested)
            {
                SetFarewellOutcome(ClientFarewellOutcome.Aborted);
            }
            catch (Exception error)
            {
                RecordCleanupError(error);
                SetFarewellOutcome(ClientFarewellOutcome.SendFailed);
            }
            finally { CloseTransportOnce(); }
        }

        private async Task ObserveFarewellDeadlineAsync()
        {
            try
            {
                while (!_farewellStop.IsCancellationRequested)
                {
                    long remaining = _farewellDeadline - _clock.Milliseconds;
                    if (remaining <= 0)
                    {
                        SetFarewellOutcome(ClientFarewellOutcome.DeadlineExpired);
                        CloseTransportOnce();
                        return;
                    }
                    await _clock.DelayAsync((int)Math.Min(remaining, int.MaxValue), _farewellStop.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (_farewellStop.IsCancellationRequested) { }
            catch (Exception error)
            {
                RecordCleanupError(error);
                SetFarewellOutcome(ClientFarewellOutcome.SendFailed);
                CloseTransportOnce();
            }
        }

        private void SetFarewellOutcome(ClientFarewellOutcome outcome) =>
            Interlocked.CompareExchange(ref _farewellOutcome, (int)outcome, (int)ClientFarewellOutcome.Pending);

        private async Task NotifyNormalDisconnectAsync(string reason)
        {
            try
            {
                await _closeRequested.Task.ConfigureAwait(false);
                await InvokeDisconnectHandlerAsync(reason, null).ConfigureAwait(false);
            }
            finally { EndOperation(); }
        }

        protected override ValueTask DisconnectRemote(string reason, MessageReader reader) =>
            NotifyAndStopAsync(ClientTermination.RemoteDisconnect, reason, reader);
        internal override ValueTask DisconnectInternal(HazelInternalErrors error, string reason) =>
            NotifyAndStopAsync(ClientTermination.ReliableTimeout, reason, null);

        private async ValueTask NotifyAndStopAsync(ClientTermination termination, string reason, MessageReader reader)
        {
            bool admitted;
            lock (_lifetime)
            {
                admitted = !_terminal;
                if (admitted) _activeOperations++; // Includes callback in observable quiescence.
            }
            if (!admitted)
            {
                // An already-admitted parser/maintenance path may discover a nonlocal terminal
                // condition while normal courtesy is pending. It still requests abortive close.
                if (termination != ClientTermination.LocalDisconnect) RequestStop(termination);
                return;
            }
            try
            {
                if (!RequestStop(termination)) return;
                await InvokeDisconnectHandlerAsync(reason, reader).ConfigureAwait(false);
            }
            finally { EndOperation(); }
        }

        private async ValueTask InvokeDisconnectHandlerAsync(string reason, MessageReader reader)
        {
            _callbackDepth.Value++;
            try
            {
                var handler = Disconnected;
                if (handler != null) await handler(new DisconnectedEventArgs(reason, reader)).ConfigureAwait(false);
            }
            catch (Exception error) { RecordCleanupError(error); }
            finally { _callbackDepth.Value--; }
        }

        // The client overrides both public and remote/internal disconnect paths. A protected
        // fallback remains abortive; shared/server SendDisconnect behavior is unchanged.
        protected override ValueTask<bool> SendDisconnect(MessageWriter data = null)
        {
            bool stopped = RequestStop(ClientTermination.LocalDisconnect);
            if (data != null) throw new NotSupportedException("The bounded client does not transmit disconnect payloads.");
            return new ValueTask<bool>(stopped);
        }

        private bool LatchStopLocked(ClientTermination reason, Exception error)
        {
            if (_terminal) return false;
            _terminal = true;
            _termination = reason;
            _terminalException = error;
            _state = ConnectionState.NotConnected;
            _nextPing = long.MaxValue;
            _connectOutcome.TrySetResult(false);
            Pipeline.Writer.TryComplete();
            if (_activeOperations == 0) _operationsDrained.TrySetResult(true);
            return true;
        }

        private bool RequestStop(ClientTermination reason, Exception error = null)
        {
            bool latched;
            lock (_lifetime)
            {
                latched = LatchStopLocked(reason, error);
                if (error != null) _terminalException ??= error;
            }
            // A later abort request must still close a pending normal courtesy phase, without
            // replacing its first terminal reason. Logical terminal and physical close differ.
            SetFarewellOutcome(ClientFarewellOutcome.Aborted);
            CloseTransportOnce();
            return latched;
        }

        private void CompleteStopSignals()
        {
            SetFarewellOutcome(ClientFarewellOutcome.Aborted);
            CloseTransportOnce();
        }

        private void CancelOrdinaryOperations()
        {
            CancelSafely(_stop);
            CancelSafely(_deadlineStop);
        }

        private void CancelSafely(CancellationTokenSource cancellation)
        {
            try { cancellation.Cancel(); }
            catch (ObjectDisposedException) { } // A concurrent fully completed stop already cancelled it.
            catch (Exception error) { RecordReleaseError(error); }
        }

        private void CloseTransportOnce()
        {
            if (Interlocked.Exchange(ref _closeStarted, 1) != 0) return;
            // Close is attempted before cancellation callbacks or subscribers. This milestone is
            // not completion: uncooperative native continuations remain owned and awaited below.
            try { _transport.Close(); }
            catch (Exception error) { RecordReleaseError(error); }
            finally { _closeRequested.TrySetResult(true); }
            CancelOrdinaryOperations();
            CancelSafely(_farewellStop);
            _ = FinishStopAsync(); // The one close winner owns this fault-observing finalizer.
        }

        private void RecordCleanupError(Exception error)
        {
            lock (_lifetime) { _terminalException ??= error; }
        }

        private void RecordReleaseError(Exception error)
        {
            RecordCleanupError(error);
            Interlocked.CompareExchange(ref _cleanupException, error, null);
        }

        private async Task FinishStopAsync()
        {
            try
            {
                Task[] tasks;
                lock (_lifetime) tasks = new[] { _receiveTask, _parserTask, _maintenanceTask, _connectTask,
                    _deadlineTask, _farewellTask, _farewellDeadlineTask, _disconnectNotificationTask };
                // WhenAll never substitutes a deadline for an actual owned I/O continuation.
                var cleanupErrors = new List<Exception>();
                try { await Task.WhenAll(tasks).ConfigureAwait(false); }
                catch (Exception error) { RecordCleanupError(error); cleanupErrors.Add(error); }
                await _operationsDrained.Task.ConfigureAwait(false);
                lock (_lifetime)
                {
                    while (Pipeline.Reader.TryRead(out _)) { }
                    _queueCount = 0;
                    _queueBytes = 0;
                }
                // Failure in one independent release must not skip the remaining releases.
                if (_cleanupException != null) cleanupErrors.Add(_cleanupException);
                void Release(Action action)
                {
                    try { action(); }
                    catch (Exception error) { RecordCleanupError(error); cleanupErrors.Add(error); }
                }
                Release(() => base.Dispose(true));
                OnInternalDisconnect = null;
                Release(_transport.Dispose);
                Release(_stop.Dispose);
                Release(_deadlineStop.Dispose);
                Release(_farewellStop.Dispose);
                _receiveTask = _parserTask = _maintenanceTask = _connectTask = _deadlineTask =
                    _farewellTask = _farewellDeadlineTask = _disconnectNotificationTask = Task.CompletedTask;
                if (cleanupErrors.Count == 0) _completion.TrySetResult(_termination);
                else _completion.TrySetException(new AggregateException("Client resource release failed after owned work drained.", cleanupErrors));
            }
            catch (Exception error)
            {
                RecordCleanupError(error);
                _completion.TrySetException(error);
            }
        }

        public override void Stop() => RequestStop(ClientTermination.Disposed);
        public Task<ClientTermination> StopAsync()
        {
            RequestStop(ClientTermination.Disposed);
            if (_callbackDepth.Value != 0)
                throw new InvalidOperationException("Inside a client callback, request Stop/Dispose and await Completion only from its owner.");
            return Completion;
        }
        public async ValueTask DisposeAsync() { await StopAsync().ConfigureAwait(false); }
        protected override void Dispose(bool disposing) => RequestStop(ClientTermination.Disposed);
    }
}
