// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend;

using Common.Events;

using Interface;

using Microsoft.Extensions.Logging;

using Model;

using Network;

using Protocol;

using Service;

using System.Net;

/// <summary>
/// Default implementation of <see cref="IZ21"/> for communicating with a Z21 command station.
/// Handles UDP transport, protocol encoding/decoding, keep‑alive, system state polling
/// and raises high‑level events for feedback, system state and version information.
///
/// The implementation is split across multiple partial files by responsibility:
/// <list type="bullet">
/// <item><description><c>Z21.cs</c> — connection lifecycle, fields, events and disposal.</description></item>
/// <item><description><c>Z21.Keepalive.cs</c> — keepalive timer and connection-confirmation logic.</description></item>
/// <item><description><c>Z21.SystemStatePolling.cs</c> — periodic system state polling.</description></item>
/// <item><description><c>Z21.Commands.cs</c> — low-level send, track power and command sending.</description></item>
/// <item><description><c>Z21.Receive.cs</c> — UDP message reception and parsing.</description></item>
/// <item><description><c>Z21.Drive.cs</c> — locomotive drive and accessory/switching commands.</description></item>
/// <item><description><c>Z21.Diagnostics.cs</c> — simulation, debugging and RailCom helpers.</description></item>
/// </list>
/// </summary>
public partial class Z21 : IZ21, IAsyncDisposable
{
    /// <summary>
    /// Raised when a feedback packet has been parsed into a <see cref="FeedbackResult"/>.
    /// </summary>
    public event Feedback? Received;

    /// <summary>
    /// Raised when the Z21 reports a new system state snapshot.
    /// </summary>
    public event SystemStateChanged? OnSystemStateChanged;

    /// <summary>
    /// Raised when the X‑Bus status flags change (emergency stop, track off, etc.).
    /// </summary>
    public event XBusStatusChanged? OnXBusStatusChanged;

    /// <summary>
    /// Raised when version information (serial number, firmware, hardware) changes.
    /// </summary>
    public event VersionInfoChanged? OnVersionInfoChanged;

    /// <summary>
    /// Raised when the connection is lost unexpectedly.
    /// </summary>
    public event Action? OnConnectionLost;

    /// <summary>
    /// Raised when the logical connection state changes (true = connected and responding).
    /// </summary>
    public event Action<bool>? OnConnectedChanged;

    private readonly IUdpClientWrapper _udp;
    private readonly Z21EventPipeline _eventPipeline;
    private readonly ILogger<Z21> _logger;
    private readonly Z21Monitor _trafficMonitor;
    private CancellationTokenSource? _cancellationTokenSource;
    private Timer? _keepaliveTimer;
    private Timer? _systemStatePollingTimer;
    private int _systemStatePollingIntervalSeconds;
    private int _keepAliveFailures;
    private const int MaxKeepaliveFailures = 3;

    // Lock hierarchy (acquire from top to bottom to prevent deadlock):
    // 1. _connectionLock (protects Connect/Disconnect state)
    // 2. _sendLock (protects individual UDP send operations)
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly SemaphoreSlim _connectionLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Lock _xBusStatusLock = new();
    private readonly Dictionary<int, HashSet<int>> _feedbackStatesByGroup = [];
    private readonly Dictionary<int, HashSet<int>> _observedPhysicalPortsByGroup = [];
    private readonly Dictionary<int, Dictionary<int, bool>> _publishedSessionFeedbackStatesByGroup = [];

    private bool _disposed;
    private bool _isConnected;
    private long _statusCacheEpoch;
    private long _sendSessionEpoch;
    private long _publicationEpoch;
    private long _keepaliveGeneration;
    private int _sendLockWaiterCount;
    private XBusStatus? _lastKnownXBusStatus;
    private (IPAddress Address, int Port)? _activeEndpoint;
    private (IPAddress Address, int Port)? _confirmedPhysicalEndpoint;
    private bool _deferConnectionEstablishedEvent;
    private bool _pendingConnectionEstablishedEvent;
    private long _pendingConnectionEstablishedEpoch;
    private readonly List<Action> _deferredConnectPublications = [];

    internal int SendLockWaiterCountForTest => Volatile.Read(ref _sendLockWaiterCount);

    /// <summary>
    /// Gets the traffic monitor that records raw Z21 packets.
    /// </summary>
    public Z21Monitor TrafficMonitor => _trafficMonitor;

    /// <summary>
    /// Current version information of the Z21 (serial number, firmware, hardware).
    /// </summary>
    public Z21VersionInfo? VersionInfo { get; private set; }

    /// <summary>
    /// Initializes a new instance of the <see cref="Z21"/> class.
    /// </summary>
    /// <param name="udp">UDP wrapper used for low-level packet transport.</param>
    /// <param name="eventBus">Event bus for publishing domain events.</param>
    /// <param name="logger">Logger for diagnostics.</param>
    /// <param name="trafficMonitor">Traffic monitor for packet logging.</param>
    public Z21(IUdpClientWrapper udp, IEventBus eventBus, ILogger<Z21> logger, Z21Monitor trafficMonitor)
    {
        ArgumentNullException.ThrowIfNull(udp);
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(trafficMonitor);
        _udp = udp;
        _logger = logger;
        _trafficMonitor = trafficMonitor;
        _eventPipeline = new Z21EventPipeline(eventBus, logger);
        _udp.Received += OnUdpReceived;
    }

    /// <summary>
    /// Current system state of the Z21 (voltage, current, temperature, etc.)
    /// </summary>
    public SystemState CurrentSystemState { get; private set; } = new() { CentralState = Protocol.Z21Protocol.CentralState.TrackVoltageOff };

    /// <summary>
    /// Indicates whether the Z21 is currently connected AND has responded.
    /// Only returns true after Z21 has sent a valid response (SystemState, XBusStatus, or VersionInfo).
    /// </summary>
    public bool IsConnected => _isConnected;

    /// <inheritdoc />
    public Z21EventPipelineSnapshot EventPipelineSnapshot => _eventPipeline.GetSnapshot();

    /// <summary>
    /// Connect to Z21.
    /// Sets broadcast flags to receive all events, which keeps the connection alive automatically.
    /// Also starts a keepalive timer that sends periodic status requests every 30 seconds.
    /// 
    /// Connection is non-blocking: method returns immediately after sending initial commands.
    /// IsConnected becomes true only when Z21 responds (via OnConnectedChanged event).
    /// This matches the behavior of the official Roco Z21 app.
    /// </summary>
    /// <param name="address">IP address of the Z21.</param>
    /// <param name="port">UDP port of the Z21 (default: 21105).</param>
    /// <param name="cancellationToken">Enables the controlled cancellation of long-running operations.</param>
    public async Task ConnectAsync(IPAddress address, int port = Z21Protocol.DefaultPort, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        await WaitLockAsync(_connectionLock, cancellationToken).ConfigureAwait(false);
        var transportSwapStarted = false;
        var udpConnected = false;
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();

            long sessionEpoch;
            CancellationTokenSource sessionCts;
            CancellationToken sessionToken;
            bool wasPreviouslyConnected;
            bool hadSessionFeedback;
            // Hold _sendLock only across the transport swap so no queued or logging SendAsync from the prior
            // station can resolve and transmit on the replacement socket before the send epoch advances.
            await WaitLockAsync(_sendLock, cancellationToken).ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                cancellationToken.ThrowIfCancellationRequested();

                transportSwapStarted = true;
                StopKeepaliveTimer();

                // Stop any previous receiver before clearing the status cache so late packets from the
                // prior connection cannot repopulate _lastKnownXBusStatus before the new session starts.
                if (_udp.IsConnected)
                {
                    await _udp.StopAsync().ConfigureAwait(false);
                }

                // Reset session state first; physical R-Bus endpoint transition commits only once the new session
                // actually receives a valid response from the central (never on a silent target switch).
                var previousActiveEndpoint = _activeEndpoint;
                lock (_xBusStatusLock)
                {
                    wasPreviouslyConnected = _isConnected;
                    hadSessionFeedback = _publishedSessionFeedbackStatesByGroup.Count > 0;
                    sessionEpoch = ResetSessionStateLocked(clearFeedbackState: false);
                    _activeEndpoint = (address, port);
                    _deferConnectionEstablishedEvent = true;
                    _pendingConnectionEstablishedEvent = false;
                }

                sessionCts = ReplaceCancellationTokenSource(cancellationToken);
                sessionToken = sessionCts.Token;

                await ConnectTransportAndAdvanceSendEpochAsync(
                    address,
                    port,
                    sessionToken,
                    previousActiveEndpoint,
                    sessionEpoch,
                    onTransportConnected: () => udpConnected = true,
                    afterResetBeforeConnect: () =>
                    {
                        if (_disposed)
                        {
                            return;
                        }

                        if (wasPreviouslyConnected || hadSessionFeedback)
                        {
                            _eventPipeline.TryEnqueueCritical(new Z21ConnectionLostEvent());
                        }

                        if (wasPreviouslyConnected)
                        {
                            OnConnectedChanged?.Invoke(false);
                        }
                    }).ConfigureAwait(false);
            }
            finally
            {
                ReleaseLockSafely(_sendLock);
            }

            // Use the captured local sessionToken across startup sends so concurrent disposal clearing
            // _cancellationTokenSource cannot throw NullReferenceException or ObjectDisposedException.
            // Small delay between commands to prevent Z21 overload
            await SendHandshakeAsync(sessionToken).ConfigureAwait(false);
            await Task.Delay(50, sessionToken).ConfigureAwait(false);

            await SetBroadcastFlagsAsync(sessionToken).ConfigureAwait(false);
            await Task.Delay(50, sessionToken).ConfigureAwait(false);

            // Request initial status - this should trigger a response
            await GetStatusAsync(sessionToken).ConfigureAwait(false);

            // Request version information (serial number, hardware type, firmware version)
            await Task.Delay(50, sessionToken).ConfigureAwait(false);
            await RequestVersionInfoAsync(sessionToken).ConfigureAwait(false);

            // Start keepalive timer atomically with disposal check so Dispose cannot slip between timer start and return.
            lock (_xBusStatusLock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                StartKeepaliveTimer(sessionEpoch, sessionCts);
            }

            // SystemState polling is started AUTOMATICALLY when Z21 first responds
            // This prevents overloading the Z21 before connection is established
            // See: SetConnectedIfNotAlready()

            _logger.LogInformation("Z21 connection initiated to {Address}:{Port}. Waiting for response", address, port);

            // Note: IsConnected will be set to true when Z21 responds (in OnUdpReceived)
            // This is handled by the _connectionTcs logic in the message handlers
        }
        catch
        {
            if (transportSwapStarted)
            {
                StopKeepaliveTimer();

                if (udpConnected)
                {
                    try
                    {
                        await _udp.StopAsync().ConfigureAwait(false);
                    }
                    catch (Exception stopEx)
                    {
                        _logger.LogWarning(stopEx, "Failed to stop UDP wrapper after aborted ConnectAsync");
                    }
                }

                await CancelAndDisposeCancellationTokenSourceAsync().ConfigureAwait(false);
                ResetAndNotifySessionEnded();
            }

            throw;
        }
        finally
        {
            ReleaseLockSafely(_connectionLock);
        }
    }

    /// <summary>
    /// Disconnect from Z21.
    /// Sends LAN_LOGOFF to immediately free the client slot on the Z21.
    /// Without this, the Z21 waits 60 seconds before removing inactive clients.
    /// </summary>
    public async Task DisconnectAsync()
    {
        await DisconnectCoreAsync(expectedSessionEpoch: null).ConfigureAwait(false);
    }

    private async Task<bool> DisconnectCoreAsync(
        long? expectedSessionEpoch,
        long? expectedKeepaliveGeneration = null,
        Action? afterDisconnectLocked = null)
    {
        if (_disposed)
        {
            return false;
        }

        try
        {
            await WaitLockAsync(_connectionLock, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or OperationCanceledException)
        {
            return false;
        }

        try
        {
            if (_disposed)
            {
                return false;
            }

            if (expectedSessionEpoch.HasValue && Volatile.Read(ref _statusCacheEpoch) != expectedSessionEpoch.Value)
            {
                return false;
            }

            if (expectedKeepaliveGeneration.HasValue && Volatile.Read(ref _keepaliveGeneration) != expectedKeepaliveGeneration.Value)
            {
                return false;
            }

            // Step 1: Stop timers FIRST to prevent new callbacks from starting
            StopKeepaliveTimer();
            StopSystemStatePollingTimer();

            // Step 2: Small delay to allow any in-flight timer callbacks to complete
            // This prevents race condition where timer callback starts just before timer.Dispose()
            await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);

            // Step 3: Only send LAN_LOGOFF if UDP is connected
            if (_udp.IsConnected)
            {
                // Send LAN_LOGOFF to immediately free client slot on Z21
                // This is critical for development: without it, the Z21 keeps "zombie clients"
                // and can hit the 20-client limit after many debug sessions
                try
                {
                    await _udp.SendAsync(Z21Command.BuildLogoff(), CancellationToken.None).ConfigureAwait(false);
                    _logger.LogInformation("LAN_LOGOFF sent to Z21");
                }
                catch (Exception ex)
                {
                    // Don't fail disconnect if logoff fails (e.g., network already down)
                    _logger.LogWarning("Failed to send LAN_LOGOFF: {Message}", ex.Message);
                }
            }

            // Step 4: Cancel token source (this will cancel any pending async operations)
            await CancelAndDisposeCancellationTokenSourceAsync().ConfigureAwait(false);

            // Step 5: Stop UDP before resetting state so late callbacks from this session are invalidated first.
            await _udp.StopAsync().ConfigureAwait(false);
            Interlocked.Increment(ref _sendSessionEpoch);

            // Step 6: Reset connection state and failure counter (preserve R-Bus cache for same-station reconnects)
            ResetAndNotifySessionEnded(afterDisconnectLocked);

            _logger.LogInformation("Z21 disconnected successfully");
            return true;
        }
        finally
        {
            ReleaseLockSafely(_connectionLock);
        }
    }

    private async Task<bool> ConnectTransportAndAdvanceSendEpochAsync(
        IPAddress address,
        int port,
        CancellationToken transportConnectToken,
        (IPAddress Address, int Port)? previousActiveEndpoint,
        long sessionEpoch,
        Action? onTransportConnected = null,
        Action? afterResetBeforeConnect = null)
    {
        afterResetBeforeConnect?.Invoke();

        try
        {
            await _udp.ConnectAsync(address, port, transportConnectToken).ConfigureAwait(false);
            onTransportConnected?.Invoke();
        }
        catch
        {
            lock (_xBusStatusLock)
            {
                _activeEndpoint = previousActiveEndpoint;
                _deferConnectionEstablishedEvent = false;
                _pendingConnectionEstablishedEvent = false;
                _deferredConnectPublications.Clear();
            }

            throw;
        }

        Interlocked.Increment(ref _sendSessionEpoch);

        var shouldQueueDeferredEstablished = false;
        Action[]? deferredPublications = null;
        lock (_xBusStatusLock)
        {
            _deferConnectionEstablishedEvent = false;
            if (_pendingConnectionEstablishedEvent && !_disposed && _isConnected && _pendingConnectionEstablishedEpoch == sessionEpoch)
            {
                _pendingConnectionEstablishedEvent = false;
                shouldQueueDeferredEstablished = true;
            }

            if (_deferredConnectPublications.Count > 0)
            {
                if (!_disposed && Volatile.Read(ref _statusCacheEpoch) == sessionEpoch)
                {
                    deferredPublications = [.. _deferredConnectPublications];
                }

                _deferredConnectPublications.Clear();
            }
        }

        Func<bool> isDeferredSessionCurrent = () => !_disposed && Volatile.Read(ref _statusCacheEpoch) == sessionEpoch;
        if (shouldQueueDeferredEstablished)
        {
            InvokeWhileCurrent(OnConnectedChanged, isDeferredSessionCurrent, handler => handler(true));
            QueueCriticalEventIfCurrent(new Z21ConnectionEstablishedEvent(), isDeferredSessionCurrent);
        }

        if (deferredPublications != null)
        {
            foreach (var publish in deferredPublications)
            {
                if (!isDeferredSessionCurrent())
                {
                    break;
                }

                publish();
            }
        }

        return true;
    }

    private void ResetAndNotifySessionEnded(Action? afterDisconnectLocked = null)
    {
        bool wasConnected;
        bool hadSessionFeedback;
        lock (_xBusStatusLock)
        {
            wasConnected = _isConnected;
            hadSessionFeedback = _publishedSessionFeedbackStatesByGroup.Count > 0;
            ResetSessionStateLocked(clearFeedbackState: false);
        }

        if (_disposed)
        {
            return;
        }

        try
        {
            if (wasConnected || hadSessionFeedback)
            {
                _eventPipeline.TryEnqueueCritical(new Z21ConnectionLostEvent());
            }

            if (wasConnected)
            {
                OnConnectedChanged?.Invoke(false);
            }
        }
        finally
        {
            afterDisconnectLocked?.Invoke();
        }
    }

    private static bool AreSamePhysicalCentral((IPAddress Address, int Port) first, (IPAddress Address, int Port) second)
    {
        if (!first.Address.Equals(second.Address))
        {
            return false;
        }

        if (first.Port == second.Port)
        {
            return true;
        }

        // Standard and alternative Z21 UDP ports address the same physical central.
        return first.Port is Z21Protocol.DefaultPort or Z21Protocol.AlternativePort
            && second.Port is Z21Protocol.DefaultPort or Z21Protocol.AlternativePort;
    }

    private void ConfirmPhysicalEndpointTransitionLocked()
    {
        if (_activeEndpoint is not { } active)
        {
            return;
        }

        if (_confirmedPhysicalEndpoint is { } confirmed && !AreSamePhysicalCentral(confirmed, active))
        {
            _feedbackStatesByGroup.Clear();
            _observedPhysicalPortsByGroup.Clear();
        }

        _confirmedPhysicalEndpoint = active;
    }

    private long ResetSessionStateLocked(bool clearConnectedState = true, bool clearFeedbackState = true)
    {
        var epoch = Interlocked.Increment(ref _statusCacheEpoch);
        if (clearConnectedState)
        {
            _isConnected = false;
            Interlocked.Increment(ref _publicationEpoch);
            CurrentSystemState = new SystemState { CentralState = Protocol.Z21Protocol.CentralState.TrackVoltageOff };
            VersionInfo = null;
        }
        _lastKnownXBusStatus = null;
        _deferredConnectPublications.Clear();
        _keepAliveFailures = 0;
        _publishedSessionFeedbackStatesByGroup.Clear();
        if (clearFeedbackState)
        {
            _feedbackStatesByGroup.Clear();
            _observedPhysicalPortsByGroup.Clear();
        }
        StopSystemStatePollingTimer();
        return epoch;
    }

    private CancellationTokenSource ReplaceCancellationTokenSource(CancellationToken cancellationToken)
    {
        var previousCts = _cancellationTokenSource;
        var nextCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cancellationTokenSource = nextCts;
        if (previousCts != null)
        {
            previousCts.Cancel();
            previousCts.Dispose();
        }
        return nextCts;
    }

    private async Task CancelAndDisposeCancellationTokenSourceAsync()
    {
        var cts = Interlocked.Exchange(ref _cancellationTokenSource, null);
        if (cts != null)
        {
            await cts.CancelAsync().ConfigureAwait(false);
            cts.Dispose();
        }
    }

    private async Task WaitLockAsync(SemaphoreSlim semaphore, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        CancellationTokenSource linkedCts;
        try
        {
            linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
        }
        catch (ObjectDisposedException)
        {
            throw new ObjectDisposedException(nameof(Z21));
        }

        using (linkedCts)
        {
            var trackSendWaiter = ReferenceEquals(semaphore, _sendLock);
            if (trackSendWaiter)
            {
                Interlocked.Increment(ref _sendLockWaiterCount);
            }

            try
            {
                await semaphore.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                throw new ObjectDisposedException(nameof(Z21));
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested && _disposed)
            {
                throw new ObjectDisposedException(nameof(Z21));
            }
            finally
            {
                if (trackSendWaiter)
                {
                    Interlocked.Decrement(ref _sendLockWaiterCount);
                }
            }
        }
    }

    private static void ReleaseLockSafely(SemaphoreSlim semaphore)
    {
        try
        {
            semaphore.Release();
        }
        catch (ObjectDisposedException)
        {
            // Dispose/DisposeAsync may run concurrently with an in-flight async operation.
        }
    }

    #region Dispose
    /// <summary>
    /// Disposes timers, cancellation tokens and synchronization primitives.
    /// Does not own the underlying UDP wrapper or event bus.
    /// </summary>
    public void Dispose()
    {
        lock (_xBusStatusLock)
        {
            if (_disposed) return;

            _disposed = true;
            Interlocked.Increment(ref _sendSessionEpoch);
            ResetSessionStateLocked(clearConnectedState: false);
            StopKeepaliveTimer();
        }

        _udp.Received -= OnUdpReceived;

        _disposeCts.Cancel();
        _disposeCts.Dispose();

        _cancellationTokenSource?.Cancel();
        _cancellationTokenSource?.Dispose();
        _cancellationTokenSource = null;

        _eventPipeline.Cancel();

        _sendLock.Dispose();
        _connectionLock.Dispose();

        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Drains accepted application events before releasing Z21 resources.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        lock (_xBusStatusLock)
        {
            if (_disposed) return;

            _disposed = true;
            Interlocked.Increment(ref _sendSessionEpoch);
            ResetSessionStateLocked(clearConnectedState: false);
            StopKeepaliveTimer();
        }

        _udp.Received -= OnUdpReceived;

        await _disposeCts.CancelAsync().ConfigureAwait(false);
        _disposeCts.Dispose();

        await CancelAndDisposeCancellationTokenSourceAsync().ConfigureAwait(false);

        await _eventPipeline.DisposeAsync().ConfigureAwait(false);

        _sendLock.Dispose();
        _connectionLock.Dispose();

        GC.SuppressFinalize(this);
    }

    #endregion
}
