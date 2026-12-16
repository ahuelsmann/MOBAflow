// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using Microsoft.Extensions.Logging;

using Network;

using System.Net;
using System.Threading.Channels;

/// <summary>
/// In-process transport to the simulated Z21. It opens no socket, so it cannot reach a real device, and it
/// accepts only <see cref="SimulatedZ21Address.SimulatorAddress"/>.
/// <para>
/// Delivery contract: capturing a datagram, applying it to the device and queueing its replies run in one
/// serialized section, so the reply order always equals the capture order. <see cref="SendAsync"/> never waits on
/// the receiver; a full reply queue drops and counts the reply. One pump per session raises <see cref="Received"/>
/// in order, outside that section. <see cref="SetFeedback"/> runs in the same section, so a feedback report keeps its
/// place between the replies; it is not a datagram of the app and therefore not captured.
/// </para>
/// <para>
/// Lifecycle contract: connects and stops run one at a time. Stopping or reconnecting closes the session, discards
/// replies still queued and waits until an in-flight delivery has finished; a cancelled reconnect stops waiting and
/// leaves the transport disconnected. A new session is installed only after every earlier pump has ended, so no
/// callback of an old session runs while a new session is active and a send from such a callback fails. Work that a
/// callback started and that outlives it counts as an ordinary caller: it may reconnect and send on the new session.
/// <see cref="Dispose"/> also waits for an in-flight delivery, and nothing is delivered after it returned. From
/// inside a delivery, <see cref="StopAsync"/> and <see cref="Dispose"/> only close the session and never wait, and
/// <see cref="ConnectAsync"/> fails, because waiting there would wait on the running callback itself.
/// </para>
/// </summary>
public sealed class SimulatedZ21Transport : IUdpClientWrapper, ISimulatedZ21
{
    /// <summary>The default number of replies a session queues before it drops further replies.</summary>
    public const int DefaultReplyCapacity = 256;

    /// <summary>The default number of captured datagrams and log entries kept before the oldest are evicted.</summary>
    public const int DefaultCaptureCapacity = 10_000;

    private static readonly Action<ILogger, Exception?> LogReceiverFailed = LoggerMessage.Define(
        LogLevel.Warning, new EventId(1, nameof(LogReceiverFailed)), "A receiver of the simulated Z21 failed");

    private static readonly Action<ILogger, long, Exception?> LogReplyDropped = LoggerMessage.Define<long>(
        LogLevel.Warning, new EventId(2, nameof(LogReplyDropped)),
        "Simulated Z21 reply queue is full; dropped replies so far: {DroppedCount}");

    private static readonly Action<ILogger, Exception?> LogCaptureSinkFailed = LoggerMessage.Define(
        LogLevel.Warning, new EventId(3, nameof(LogCaptureSinkFailed)),
        "The capture sink of the simulated Z21 failed and gets no further datagrams");

    private static readonly AsyncLocal<Delivery?> CurrentDelivery = new();

    private readonly ILogger<SimulatedZ21Transport> _logger;
    private readonly SimulatedZ21Device _device;
    private readonly TimeProvider _timeProvider;
    private readonly int _replyCapacity;
    private readonly int _captureCapacity;
    private readonly Lock _gate = new();
    private readonly Lock _deliveryFence = new();
    private readonly Queue<SimulatedZ21WireFrame> _wireFrames = new();
    private readonly Queue<SimulatedZ21LogEntry> _log = new();
    private ISimulatedZ21CaptureSink? _captureSink;
    private Session? _session;
    private Task _lastPump = Task.CompletedTask;
    private Task _lifecycleTail = Task.CompletedTask;
    private long _sequence;
    private long _droppedReplies;
    private long _evictedCaptures;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SimulatedZ21Transport"/> class.
    /// </summary>
    /// <param name="logger">Logger for receiver failures and dropped replies.</param>
    /// <param name="device">The simulated device this transport talks to.</param>
    /// <param name="timeProvider">
    /// Clock for capture timestamps. It is read inside the serialized section, so that timestamps follow the capture
    /// order, and must not wait on this transport.
    /// </param>
    /// <param name="replyCapacity">Replies a session queues before it drops further replies.</param>
    /// <param name="captureCapacity">Captured datagrams and log entries kept before the oldest are evicted.</param>
    /// <param name="captureSink">Also gets every captured datagram; a sink that fails is dropped.</param>
    public SimulatedZ21Transport(
        ILogger<SimulatedZ21Transport> logger,
        SimulatedZ21Device device,
        TimeProvider timeProvider,
        int replyCapacity = DefaultReplyCapacity,
        int captureCapacity = DefaultCaptureCapacity,
        ISimulatedZ21CaptureSink? captureSink = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(replyCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(captureCapacity);
        _logger = logger;
        _device = device;
        _timeProvider = timeProvider;
        _replyCapacity = replyCapacity;
        _captureCapacity = captureCapacity;
        _captureSink = captureSink;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Subscribers run one after another on the session's pump. A subscriber may call <see cref="StopAsync"/> or
    /// <see cref="Dispose"/> directly; later subscribers of that delivery are then skipped. A subscriber must not
    /// synchronously wait for a <see cref="ConnectAsync"/> (reconnect), <see cref="StopAsync"/> or
    /// <see cref="Dispose"/> running on another thread, for example by joining a <c>Task.Run</c>, because that call
    /// waits for the subscriber's own delivery to finish. Fire-and-forget work such as
    /// <c>Z21.RecoverConnectionAsync</c> started with <c>Task.Run</c> is supported: it waits for the delivery and then
    /// reconnects.
    /// </remarks>
    public event EventHandler<UdpReceivedEventArgs>? Received;

    /// <inheritdoc />
    public bool IsConnected
    {
        get
        {
            lock (_gate)
            {
                return _session is not null && !_disposed;
            }
        }
    }

    /// <inheritdoc />
    public long DroppedReplyCount => Interlocked.Read(ref _droppedReplies);

    /// <inheritdoc />
    public long EvictedCaptureCount => Interlocked.Read(ref _evictedCaptures);

    /// <summary>Gets or sets a fault the next connects throw after the previous session ended; for tests.</summary>
    internal Exception? ConnectFault { get; set; }

    /// <summary>Gets or sets an action a connect runs after the earlier pumps ended, before it installs the session; for tests.</summary>
    internal Action? BeforeSessionInstall { get; set; }

    /// <inheritdoc />
    public async Task ConnectAsync(IPAddress address, int port = 21105, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(address);
        if (!SimulatedZ21Address.IsSimulator(address))
        {
            throw new ArgumentException($"The simulated Z21 transport only connects to {SimulatedZ21Address.SimulatorAddress}.", nameof(address));
        }

        if (IsInsideDelivery())
        {
            throw new InvalidOperationException("The simulated Z21 cannot connect from inside its own Received callback.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var turn = await EnterLifecycleAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var previousPump = CloseCurrentSession();

            // Every earlier pump ends before a new session exists; a cancelled wait installs nothing.
            await previousPump.WaitAsync(cancellationToken).ConfigureAwait(false);
            if (ConnectFault is { } fault)
            {
                throw fault;
            }

            BeforeSessionInstall?.Invoke();

            // A cancellation that arrived after the earlier pumps ended still installs no session.
            cancellationToken.ThrowIfCancellationRequested();

            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var session = new Session(this, new IPEndPoint(SimulatedZ21Address.SimulatorAddress, port), _replyCapacity);
                _device.StartSession();
                session.Pump = Task.Run(() => PumpAsync(session), CancellationToken.None);
                _lastPump = session.Pump;
                _session = session;
            }
        }
        finally
        {
            turn.TrySetResult();
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Like the socket transport, every failure is reported through the returned task, never thrown synchronously:
    /// a missing payload faults it with <see cref="ArgumentNullException"/>, a cancelled token cancels it, and a send
    /// without a session faults it with <see cref="UdpNotConnectedException"/>. Any other failure, for example of the
    /// injected clock, faults it too. The one exception is <see cref="OutOfMemoryException"/>, which is thrown
    /// synchronously. A send that fails before its capture captures and applies nothing.
    /// </remarks>
    public Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3)
    {
        if (data is null)
        {
            return Task.FromException(new ArgumentNullException(nameof(data)));
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        try
        {
            return Send(data);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return Task.FromException(ex);
        }
    }

    /// <inheritdoc />
    public async Task StopAsync()
    {
        // Inside a delivery the running callback is the pump; closing is enough and the next connect waits for it.
        if (IsInsideDelivery())
        {
            _ = CloseCurrentSession();
            return;
        }

        var turn = await EnterLifecycleAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await CloseCurrentSession().ConfigureAwait(false);
        }
        finally
        {
            turn.TrySetResult();
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SimulatedZ21WireFrame> GetWireFrames()
    {
        lock (_gate)
        {
            return [.. _wireFrames];
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SimulatedZ21LogEntry> GetLog()
    {
        lock (_gate)
        {
            return [.. _log];
        }
    }

    /// <inheritdoc />
    public SimulatedZ21State GetState()
    {
        lock (_gate)
        {
            return _device.State;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SimulatedZ21LocoState> GetLocos()
    {
        lock (_gate)
        {
            return _device.Locos;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<int> GetSubscribedLocos()
    {
        lock (_gate)
        {
            return _device.SubscribedLocos;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<SimulatedZ21TurnoutState> GetTurnouts()
    {
        lock (_gate)
        {
            return _device.Turnouts;
        }
    }

    /// <inheritdoc />
    public SimulatedZ21FeedbackOutcome SetFeedback(int inPort, bool occupied)
    {
        long droppedSoFar;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (IsCallbackOfAnEndedSession())
            {
                throw new UdpNotConnectedException();
            }

            if (_device.SetFeedback(inPort, occupied) is not { } report)
            {
                return SimulatedZ21FeedbackOutcome.Unchanged;
            }

            if (_session is not { } session)
            {
                return SimulatedZ21FeedbackOutcome.NotConnected;
            }

            if (!_device.ReportsFeedback)
            {
                return SimulatedZ21FeedbackOutcome.NotSubscribed;
            }

            if (session.Replies.Writer.TryWrite(new QueuedReply(session.Epoch, report)))
            {
                return SimulatedZ21FeedbackOutcome.Reported;
            }

            droppedSoFar = Interlocked.Increment(ref _droppedReplies);
        }

        // Outside the gate, as in Send.
        LogReplyDropped(_logger, droppedSoFar, null);
        return SimulatedZ21FeedbackOutcome.Dropped;
    }

    /// <inheritdoc />
    public IReadOnlyList<int> GetOccupiedInPorts()
    {
        lock (_gate)
        {
            return _device.OccupiedInPorts;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// Waits for an in-flight <see cref="Received"/> delivery unless called from inside it; a subscriber must therefore
    /// not synchronously wait for a Dispose running on another thread.
    /// </remarks>
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _session?.Close();
            _session = null;
        }

        // Fence: an in-flight delivery finishes before any Dispose returns, also a repeated one that runs at the same
        // time, and later ones see the closed state.
        // The fence is re-entrant, so a Dispose from inside a delivery does not wait on itself.
        lock (_deliveryFence)
        {
        }
    }

    /// <summary>Captures, applies and queues one datagram in the serialized section.</summary>
    private Task Send(byte[] data)
    {
        long droppedSoFar = 0;
        Exception? sinkFailure = null;
        lock (_gate)
        {
            // A callback of an ended session never reaches a newer session.
            if (_disposed || _session is not { } session || IsCallbackOfAnEndedSession())
            {
                return Task.FromException(new UdpNotConnectedException());
            }

            // The clock is read before anything is captured, so its failure leaves no trace.
            var timestamp = _timeProvider.GetUtcNow();

            // The gate is re-entrant: a clock that stops or disposes this transport has closed the session by now.
            if (_disposed || !ReferenceEquals(_session, session))
            {
                return Task.FromException(new UdpNotConnectedException());
            }

            var copy = data.ToArray();
            var sequence = ++_sequence;
            // Both buffers are bounded; the oldest entries make room and are counted.
            if (_wireFrames.Count >= _captureCapacity)
            {
                _wireFrames.Dequeue();
                Interlocked.Increment(ref _evictedCaptures);
            }

            if (_log.Count >= _captureCapacity)
            {
                _log.Dequeue();
            }

            var frame = new SimulatedZ21WireFrame(sequence, timestamp, copy);
            _wireFrames.Enqueue(frame);
            var result = _device.Apply(copy);
            var entry = new SimulatedZ21LogEntry(sequence, result.Outcome, result.Description)
            {
                ReceivedAt = timestamp,
                Drive = result.Drive
            };
            _log.Enqueue(entry);
            if (result.EndsSubscription)
            {
                // LAN_LOGOFF: replies still queued for the client are removed, so they are never delivered and free
                // their queue slots; a reply the pump already took is dropped by its epoch; an in-flight one completes.
                session.DiscardQueuedReplies();
            }

            // All replies of one datagram belong to the same epoch.
            var epoch = session.Epoch;
            foreach (var reply in result.Replies)
            {
                if (!session.Replies.Writer.TryWrite(new QueuedReply(epoch, reply)))
                {
                    droppedSoFar = Interlocked.Increment(ref _droppedReplies);
                }
            }

            // Last, so a failing sink never costs the app a reply.
            try
            {
                _captureSink?.Capture(frame, entry);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _captureSink = null;
                sinkFailure = ex;
            }
        }

        if (sinkFailure is not null)
        {
            LogCaptureSinkFailed(_logger, sinkFailure);
        }

        // Outside the gate: the gate is re-entrant, so a logger that sends would otherwise run inside this section.
        if (droppedSoFar > 0)
        {
            LogReplyDropped(_logger, droppedSoFar, null);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Waits for the lifecycle turn: connects and stops run one at a time, in call order. The returned turn must be
    /// completed when the operation ends. A cancelled wait still hands the turn on only after the previous one ended.
    /// </summary>
    private async Task<TaskCompletionSource> EnterLifecycleAsync(CancellationToken cancellationToken)
    {
        var turn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task previous;
        lock (_gate)
        {
            previous = _lifecycleTail;
            _lifecycleTail = turn.Task;
        }

        try
        {
            await previous.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            _ = previous.ContinueWith(
                _ => turn.TrySetResult(),
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            throw;
        }

        return turn;
    }

    /// <summary>
    /// Closes the current session. Its broadcast flags and loco subscriptions end with it, even when no new session
    /// follows (a cancelled reconnect); the loco state of the device stays.
    /// </summary>
    private Task CloseCurrentSession()
    {
        lock (_gate)
        {
            if (_session is { } session)
            {
                session.Close();
                _session = null;
                _device.EndSession();
            }

            return _lastPump;
        }
    }

    /// <summary>
    /// True only on the pump's own stack while a callback runs. Work a callback starts on another thread, for example
    /// <c>Task.Run(() => z21.RecoverConnectionAsync(...))</c>, inherits the marker through its execution context but is
    /// not inside the delivery: it may wait for the pump, so its connects and stops wait like any other caller's.
    /// </summary>
    private bool IsInsideDelivery() =>
        CurrentDelivery.Value is { IsActive: true } delivery
        && ReferenceEquals(delivery.Session.Owner, this)
        && delivery.ThreadId == Environment.CurrentManagedThreadId;

    /// <summary>True while a callback of an earlier session still runs; it never acts on a newer session. Called under the gate.</summary>
    private bool IsCallbackOfAnEndedSession() =>
        CurrentDelivery.Value is { IsActive: true } delivery
        && ReferenceEquals(delivery.Session.Owner, this)
        && !ReferenceEquals(delivery.Session, _session);

    private async Task PumpAsync(Session session)
    {
        await foreach (var reply in session.Replies.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
        {
            if (session.IsClosed)
            {
                break;
            }

            Deliver(session, reply);
        }
    }

    private void Deliver(Session session, QueuedReply queued)
    {
        lock (_deliveryFence)
        {
            // A reply of a closed session, or one produced before LAN_LOGOFF, is dropped. Closing, disposing and
            // LAN_LOGOFF all happen under the gate, so one check under it is ordered with each of them. A LAN_LOGOFF
            // captured after this check lets this one delivery complete (the in-flight window), like a datagram
            // already on the wire.
            lock (_gate)
            {
                if (session.IsClosed || _disposed || queued.Epoch != session.Epoch)
                {
                    return;
                }
            }

            var reply = queued.Data;

            var delivery = new Delivery(session);
            CurrentDelivery.Value = delivery;
            try
            {
                if (Received is not { } handlers)
                {
                    return;
                }

                var args = new UdpReceivedEventArgs(reply.ToArray(), session.Endpoint);
                foreach (var handler in handlers.GetInvocationList().Cast<EventHandler<UdpReceivedEventArgs>>())
                {
                    // A subscriber that stopped or disposed the transport ends this delivery for the remaining ones.
                    if (session.IsClosed || Volatile.Read(ref _disposed))
                    {
                        break;
                    }

                    InvokeSubscriber(handler, args);
                }
            }
            finally
            {
                // Work the callback started keeps the marker through its execution context; it is only active now.
                delivery.End();
                CurrentDelivery.Value = null;
            }
        }
    }

    private void InvokeSubscriber(EventHandler<UdpReceivedEventArgs> handler, UdpReceivedEventArgs args)
    {
        try
        {
            handler(this, args);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Like a socket receiver, the pump survives a failing subscriber so later replies still arrive.
            LogReceiverFailed(_logger, ex);
        }
    }

    private sealed class Delivery(Session session)
    {
        private int _ended;

        public Session Session { get; } = session;

        public int ThreadId { get; } = Environment.CurrentManagedThreadId;

        public bool IsActive => Volatile.Read(ref _ended) == 0;

        public void End() => Interlocked.Exchange(ref _ended, 1);
    }

    /// <summary>A queued reply and the subscription epoch it was produced in.</summary>
    private readonly record struct QueuedReply(long Epoch, ReadOnlyMemory<byte> Data);

    private sealed class Session(SimulatedZ21Transport owner, IPEndPoint endpoint, int replyCapacity)
    {
        private int _closed;
        private long _epoch;

        public SimulatedZ21Transport Owner { get; } = owner;

        public IPEndPoint Endpoint { get; } = endpoint;

        // Not single-reader: besides the pump, DiscardQueuedReplies drains the queue.
        public Channel<QueuedReply> Replies { get; } = Channel.CreateBounded<QueuedReply>(
            new BoundedChannelOptions(replyCapacity) { SingleReader = false, FullMode = BoundedChannelFullMode.Wait });

        /// <summary>Gets the subscription epoch; <c>LAN_LOGOFF</c> starts a new one.</summary>
        public long Epoch => Interlocked.Read(ref _epoch);

        /// <summary>
        /// Makes every reply produced so far stale and removes the queued ones, so they free their queue slots and the
        /// pump drops one it already took. Called under the transport's gate.
        /// </summary>
        public void DiscardQueuedReplies()
        {
            Interlocked.Increment(ref _epoch);
            while (Replies.Reader.TryRead(out _))
            {
                // Each queued reply is stale; removing it frees its slot.
            }
        }

        public Task Pump { get; set; } = Task.CompletedTask;

        public bool IsClosed => Volatile.Read(ref _closed) != 0;

        public void Close()
        {
            Interlocked.Exchange(ref _closed, 1);
            Replies.Writer.TryComplete();
        }
    }
}
