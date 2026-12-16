// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend;

using Common.Events;
using Common.Extension;

using Microsoft.Extensions.Logging;

using Network;

public partial class Z21
{
    #region Keepalive Management
    /// <summary>
    /// Starts a timer that sends periodic status requests to keep the Z21 connection alive.
    /// The Z21 expects regular communication; without it, the connection may timeout after 60 seconds
    /// and the Z21 may become unstable or crash when multiple inactive clients accumulate.
    /// </summary>
    private void StartKeepaliveTimer(long sessionEpoch, CancellationTokenSource? sessionCts)
    {
        if (_disposed)
        {
            return;
        }

        // Ensure any existing timer is stopped first and advance the keepalive generation.
        StopKeepaliveTimer();
        var keepaliveGeneration = Interlocked.Increment(ref _keepaliveGeneration);

        _keepaliveTimer = new Timer(
            _ => SendKeepaliveAsync(sessionEpoch, keepaliveGeneration, sessionCts).Observe(ex => _logger.LogWarning(ex, "Send keepalive failed")),
            null,
            TimeSpan.FromSeconds(30),  // First keepalive after 30 seconds
            TimeSpan.FromSeconds(30)); // Subsequent keepalives every 30 seconds

        _logger.LogDebug("Keepalive timer started (30s interval)");
    }

    /// <summary>
    /// Stops the keepalive timer and invalidates any in-flight keepalive callbacks from that timer.
    /// </summary>
    private void StopKeepaliveTimer()
    {
        Interlocked.Increment(ref _keepaliveGeneration);
        if (_keepaliveTimer != null)
        {
            _keepaliveTimer.Dispose();
            _keepaliveTimer = null;
            _logger.LogDebug("Keepalive timer stopped");
        }
    }

    /// <summary>
    /// Sets IsConnected to true if not already connected and fires OnConnectedChanged event.
    /// Called when Z21 sends any valid response (SystemState, XBusStatus, SerialNumber, etc.)
    /// Starts SystemState polling timer on first successful connection (if enabled).
    /// </summary>
    private void SetConnectedIfNotAlready(Func<bool> isStillCurrent)
    {
        bool deferEstablishedEvent;
        lock (_xBusStatusLock)
        {
            if (_disposed || _isConnected || !isStillCurrent())
            {
                return;
            }

            ConfirmPhysicalEndpointTransitionLocked();
            _isConnected = true;
            deferEstablishedEvent = _deferConnectionEstablishedEvent;
            if (deferEstablishedEvent)
            {
                _pendingConnectionEstablishedEvent = true;
                _pendingConnectionEstablishedEpoch = Volatile.Read(ref _statusCacheEpoch);
            }

            if (_systemStatePollingIntervalSeconds > 0)
            {
                StartSystemStatePollingTimer();
            }
        }

        _logger.LogInformation("Z21 is responding - connection confirmed");
        if (_systemStatePollingIntervalSeconds > 0)
        {
            _logger.LogDebug("SystemState polling enabled ({Interval}s). Note: Z21 also broadcasts SystemState automatically.",
                _systemStatePollingIntervalSeconds);
        }
        else
        {
            _logger.LogDebug("SystemState polling disabled. Using Z21 broadcast-only (flag 0x0100).");
        }

        if (!deferEstablishedEvent)
        {
            InvokeWhileCurrent(OnConnectedChanged, () => !_disposed && isStillCurrent(), handler => handler(true));
            QueueCriticalEventIfCurrent(new Z21ConnectionEstablishedEvent(), () => !_disposed && isStillCurrent());
        }
    }

    /// <summary>
    /// Sends a keepalive message (LAN_X_GET_STATUS) to the Z21.
    /// This prevents the Z21 from timing out inactive connections.
    /// Tracks failures and triggers disconnect after MaxKeepaliveFailures consecutive failures.
    /// </summary>
    private async Task SendKeepaliveAsync(long sessionEpoch, long keepaliveGeneration, CancellationTokenSource? sessionCts)
    {
        if (_disposed || sessionCts == null
            || Volatile.Read(ref _statusCacheEpoch) != sessionEpoch
            || Volatile.Read(ref _keepaliveGeneration) != keepaliveGeneration)
        {
            return;
        }

        CancellationToken sessionToken;
        try
        {
            if (sessionCts.IsCancellationRequested)
            {
                return;
            }

            sessionToken = sessionCts.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        // Check if UDP is still connected before attempting send
        if (!_udp.IsConnected)
        {
            _logger.LogTrace("Keep-Alive skipped: UDP not connected");
            return;
        }

        try
        {
            // Create timeout token (5 seconds)
            using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(
                sessionToken,
                timeoutCts.Token);

            await GetStatusAsync(linkedCts.Token).ConfigureAwait(false);

            lock (_xBusStatusLock)
            {
                if (_disposed || sessionToken.IsCancellationRequested
                    || Volatile.Read(ref _statusCacheEpoch) != sessionEpoch
                    || Volatile.Read(ref _keepaliveGeneration) != keepaliveGeneration)
                {
                    return;
                }

                // Success - reset failure counter atomically under session/generation guard
                if (_keepAliveFailures > 0)
                {
                    _logger.LogInformation("Keep-Alive recovered after {Failures} failures", _keepAliveFailures);
                }
                _keepAliveFailures = 0;
            }
            _logger.LogTrace("Keep-Alive sent successfully");
        }
        catch (OperationCanceledException) when (sessionToken.IsCancellationRequested)
        {
            // Normal during shutdown, don't log
        }
        catch (ObjectDisposedException)
        {
            // Session CTS or Z21 disposed concurrently with timer wakeup
        }
        catch (UdpNotConnectedException ex)
        {
            // UDP disconnected during timer callback - this is expected during shutdown
            _logger.LogTrace(ex, "Keep-Alive skipped: UDP not connected");
        }
        catch (Exception ex)
        {
            int failureCount;
            lock (_xBusStatusLock)
            {
                if (_disposed || sessionToken.IsCancellationRequested
                    || Volatile.Read(ref _statusCacheEpoch) != sessionEpoch
                    || Volatile.Read(ref _keepaliveGeneration) != keepaliveGeneration)
                {
                    return;
                }

                _keepAliveFailures++;
                failureCount = _keepAliveFailures;
            }

            _logger.LogWarning("Keep-Alive failed ({Failures}/{Max}): {Message}",
                failureCount, MaxKeepaliveFailures, ex.Message);

            if (failureCount >= MaxKeepaliveFailures)
            {
                _logger.LogError("Z21 connection lost after {Max} failed Keep-Alives. Disconnecting...",
                    MaxKeepaliveFailures);

                // Trigger disconnect on background thread to avoid deadlock
                HandleConnectionLostAsync(sessionEpoch, keepaliveGeneration)
                    .Observe(innerEx => _logger.LogWarning(innerEx, "Handle connection lost failed"));
            }
        }
    }

    /// <summary>
    /// Handles connection lost scenario - disconnects and raises event if the originating session is still current.
    /// </summary>
    private async Task HandleConnectionLostAsync(long expectedSessionEpoch, long expectedKeepaliveGeneration)
    {
        try
        {
            await DisconnectCoreAsync(
                expectedSessionEpoch,
                expectedKeepaliveGeneration,
                afterDisconnectLocked: () => OnConnectionLost?.Invoke()).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during connection lost handling");
        }
    }
    #endregion
}
