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
/// in order, outside that section. Stopping or reconnecting closes the session, waits until an in-flight delivery
/// has finished (unless called from inside that delivery) and discards replies still queued; a new session's pump
/// starts only after the previous pump has ended.
/// </para>
/// </summary>
public sealed class SimulatedZ21Transport : IUdpClientWrapper, ISimulatedZ21Inspector
{
    /// <summary>The default number of replies a session queues before it drops further replies.</summary>
    public const int DefaultReplyCapacity = 256;

    private static readonly Action<ILogger, Exception?> LogReceiverFailed = LoggerMessage.Define(
        LogLevel.Warning, new EventId(1, nameof(LogReceiverFailed)), "A receiver of the simulated Z21 failed");

    private static readonly Action<ILogger, long, Exception?> LogReplyDropped = LoggerMessage.Define<long>(
        LogLevel.Warning, new EventId(2, nameof(LogReplyDropped)),
        "Simulated Z21 reply queue is full; dropped replies so far: {DroppedCount}");

    private static readonly AsyncLocal<Session?> DeliveringSession = new();

    private readonly ILogger<SimulatedZ21Transport> _logger;
    private readonly SimulatedZ21Device _device;
    private readonly TimeProvider _timeProvider;
    private readonly int _replyCapacity;
    private readonly Lock _gate = new();
    private readonly List<SimulatedZ21WireFrame> _wireFrames = [];
    private readonly List<SimulatedZ21LogEntry> _log = [];
    private Session? _session;
    private Task _lastPump = Task.CompletedTask;
    private long _sequence;
    private long _droppedReplies;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SimulatedZ21Transport"/> class.
    /// </summary>
    /// <param name="logger">Logger for receiver failures and dropped replies.</param>
    /// <param name="device">The simulated device this transport talks to.</param>
    /// <param name="timeProvider">Clock for capture timestamps.</param>
    /// <param name="replyCapacity">Replies a session queues before it drops further replies.</param>
    public SimulatedZ21Transport(
        ILogger<SimulatedZ21Transport> logger,
        SimulatedZ21Device device,
        TimeProvider timeProvider,
        int replyCapacity = DefaultReplyCapacity)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(replyCapacity);
        _logger = logger;
        _device = device;
        _timeProvider = timeProvider;
        _replyCapacity = replyCapacity;
    }

    /// <inheritdoc />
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

    /// <summary>Gets or sets a fault the next connects throw after the previous session ended; for tests.</summary>
    internal Exception? ConnectFault { get; set; }

    /// <inheritdoc />
    public async Task ConnectAsync(IPAddress address, int port = 21105, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(address);
        if (!SimulatedZ21Address.IsSimulator(address))
        {
            throw new ArgumentException($"The simulated Z21 transport only connects to {SimulatedZ21Address.SimulatorAddress}.", nameof(address));
        }

        cancellationToken.ThrowIfCancellationRequested();
        await StopAsync().ConfigureAwait(false);
        if (ConnectFault is { } fault)
        {
            throw fault;
        }

        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _session?.Close();
            var session = new Session(new IPEndPoint(SimulatedZ21Address.SimulatorAddress, port), _replyCapacity);
            var previousPump = _lastPump;
            _device.StartSession();
            session.Pump = Task.Run(() => PumpAsync(session, previousPump), CancellationToken.None);
            _lastPump = session.Pump;
            _session = session;
        }
    }

    /// <inheritdoc />
    public Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3)
    {
        ArgumentNullException.ThrowIfNull(data);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate)
        {
            if (_disposed || _session is not { } session)
            {
                throw new UdpNotConnectedException();
            }

            var copy = data.ToArray();
            var sequence = ++_sequence;
            _wireFrames.Add(new SimulatedZ21WireFrame(sequence, _timeProvider.GetUtcNow(), copy));
            var result = _device.Apply(copy);
            _log.Add(new SimulatedZ21LogEntry(sequence, result.Outcome, result.Description));
            foreach (var reply in result.Replies)
            {
                if (!session.Replies.Writer.TryWrite(reply))
                {
                    LogReplyDropped(_logger, Interlocked.Increment(ref _droppedReplies), null);
                }
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync()
    {
        Session? session;
        lock (_gate)
        {
            session = _session;
            _session = null;
            session?.Close();
        }

        // From inside a delivery the pump cannot be awaited; it ends after this delivery and the next pump waits for it.
        if (session is null || ReferenceEquals(DeliveringSession.Value, session))
        {
            return;
        }

        await session.Pump.ConfigureAwait(false);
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
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _session?.Close();
            _session = null;
        }
    }

    private async Task PumpAsync(Session session, Task previousPump)
    {
        // A pump never faults, so awaiting the previous one only orders the sessions.
        await previousPump.ConfigureAwait(false);
        await foreach (var reply in session.Replies.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
        {
            if (session.IsClosed)
            {
                break;
            }

            Deliver(session, reply);
        }
    }

    private void Deliver(Session session, ReadOnlyMemory<byte> reply)
    {
        DeliveringSession.Value = session;
        try
        {
            Received?.Invoke(this, new UdpReceivedEventArgs(reply.ToArray(), session.Endpoint));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Like a socket receiver, the pump survives a failing subscriber so later replies still arrive.
            LogReceiverFailed(_logger, ex);
        }
        finally
        {
            DeliveringSession.Value = null;
        }
    }

    private sealed class Session(IPEndPoint endpoint, int replyCapacity)
    {
        private int _closed;

        public IPEndPoint Endpoint { get; } = endpoint;

        public Channel<ReadOnlyMemory<byte>> Replies { get; } = Channel.CreateBounded<ReadOnlyMemory<byte>>(
            new BoundedChannelOptions(replyCapacity) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });

        public Task Pump { get; set; } = Task.CompletedTask;

        public bool IsClosed => Volatile.Read(ref _closed) != 0;

        public void Close()
        {
            Interlocked.Exchange(ref _closed, 1);
            Replies.Writer.TryComplete();
        }
    }
}
