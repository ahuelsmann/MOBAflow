// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Network;

using Microsoft.Extensions.Logging;

using Simulation;

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

/// <summary>
/// Platform-independent UDP client wrapper for Z21 communication.
/// 
/// Purpose:
/// - Abstracts UDP socket complexity (connect, send, receive, disconnect)
/// - Runs a background receiver loop that fires events for incoming datagrams
/// - Implements retry logic for sending with exponential backoff
/// 
/// Architecture:
/// - Thread-safe: receiver loop runs on background thread
/// - Events are delivered on background thread (caller must dispatch to UI thread if needed)
/// - Backend must remain platform-independent (no MainThread, DispatcherQueue, etc.)
/// 
/// Usage Pattern:
/// 1. Subscribe to Received event
/// 2. Call ConnectAsync(ipAddress, port)
/// 3. Handle Received events (on background thread!)
/// 4. Platform-specific ViewModels dispatch to UI thread if needed
/// 5. Call StopAsync() or Dispose() to cleanup
/// 
/// Z21 Communication Flow:
/// UDP Socket ← ReceiverLoopAsync → Received Event → Z21.OnUdpReceived() → Parse Protocol → Fire Domain Events
/// </summary>
public class UdpWrapper : IUdpClientWrapper
{
    /// <summary>
    /// Raised when a UDP datagram has been received from the Z21.
    /// </summary>
    public event EventHandler<UdpReceivedEventArgs>? Received;

    private UdpClient? _client;
    private CancellationTokenSource? _cts;
    private Task? _receiverTask;
    private bool _lifecycleBusy;
    private readonly Queue<TaskCompletionSource> _lifecycleWaiters = [];
    private bool _disposed;
    private long _sessionId;
    private int _lifecycleWaiterCount;
    private readonly ILogger<UdpWrapper> _logger;
    private readonly Func<UdpClient> _createClient;

    // Performance tracking
    private int _totalSendCount;
    private int _totalRetryCount;
    private int _totalReceiveCount;
    private readonly Stopwatch _performanceTimer = Stopwatch.StartNew();
    private readonly Lock _statsLock = new();
    private readonly Lock _lifecycleLock = new();

    private void IncrementReceiveCount()
    {
        lock (_statsLock)
        {
            _totalReceiveCount++;
        }
    }

    private void IncrementSendAndLogStatsIfNeeded()
    {
        lock (_statsLock)
        {
            _totalSendCount++;
            if (_totalSendCount % 10 != 0)
            {
                return;
            }

            var elapsedSeconds = _performanceTimer.Elapsed.TotalSeconds;
            var sendsPerSecond = _totalSendCount / elapsedSeconds;
            var retriesPerSecond = _totalRetryCount / elapsedSeconds;

            _logger.LogInformation(
                "UDP Performance: {SendCount} total sends, {RetryCount} retries, {SendRate:F2} sends/sec, {RetryRate:F2} retries/sec, {ReceiveCount} receives",
                _totalSendCount, _totalRetryCount, sendsPerSecond, retriesPerSecond, _totalReceiveCount);
        }
    }

    private void IncrementRetryCount()
    {
        lock (_statsLock)
        {
            _totalRetryCount++;
        }
    }

    /// <summary>
    /// Indicates whether the UDP wrapper is connected and ready to send/receive.
    /// </summary>
    public bool IsConnected => _client != null && !_disposed;

    internal int LifecycleWaiterCountForTest => Volatile.Read(ref _lifecycleWaiterCount);

    /// <summary>
    /// Initializes a new instance of the <see cref="UdpWrapper"/> class.
    /// </summary>
    /// <param name="logger">Logger for diagnostics and performance statistics.</param>
    public UdpWrapper(ILogger<UdpWrapper> logger)
        : this(logger, static () => new UdpClient())
    {
    }

    /// <summary>
    /// Creates the wrapper with a factory for its UDP client, so tests can prove that no socket is opened.
    /// </summary>
    internal UdpWrapper(ILogger<UdpWrapper> logger, Func<UdpClient> createClient)
    {
        ArgumentNullException.ThrowIfNull(createClient);
        _createClient = createClient;
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        _logger.LogInformation("UdpWrapper initialized");
    }

    /// <summary>
    /// Connects the wrapper to the remote endpoint and starts the receiver loop.
    /// If already connected, closes the existing connection first.
    /// </summary>
    /// <param name="address">Z21 IP address</param>
    /// <param name="port">Z21 UDP port (default: 21105)</param>
    /// <param name="cancellationToken">Token to cancel the operation</param>
    /// <exception cref="ReservedZ21AddressException">The address is reserved for Z21 simulation; no socket is opened.</exception>
    public async Task ConnectAsync(IPAddress address, int port = 21105, CancellationToken cancellationToken = default)
    {
        // Check if already disposed
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(UdpWrapper), "Cannot connect after disposal");
        }

        // Validate and connect with a private copy: a caller mutating its IPAddress instance later (for example
        // while a reconnect waits for StopAsync) cannot redirect the socket. The simulation range never reaches
        // a real socket, in any host and on any port.
        ArgumentNullException.ThrowIfNull(address);
        var remoteAddress = address.AddressFamily == AddressFamily.InterNetworkV6
            ? new IPAddress(address.GetAddressBytes(), address.ScopeId)
            : new IPAddress(address.GetAddressBytes());
        SimulatedZ21Address.ThrowIfReserved(remoteAddress);

        cancellationToken.ThrowIfCancellationRequested();

        await EnterLifecycleGateAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(UdpWrapper), "Cannot connect after disposal");
            }

            cancellationToken.ThrowIfCancellationRequested();

            // If already connected, stop the existing connection first while holding the lifecycle gate.
            if (_client != null)
            {
                _logger.LogInformation("Closing existing connection before reconnecting...");
                await StopCoreAsync().ConfigureAwait(false);
            }

            _logger.LogInformation("Connecting to {Address}:{Port}", remoteAddress, port);

            UdpClient? sessionClient = null;
            CancellationTokenSource? sessionCts = null;
            try
            {
                sessionClient = _createClient();
                sessionClient.Connect(remoteAddress, port);
                sessionClient.DontFragment = false;
                sessionClient.EnableBroadcast = false;

                sessionCts = new CancellationTokenSource();
                var sessionToken = sessionCts.Token;
                lock (_lifecycleLock)
                {
                    if (_disposed)
                    {
                        throw new ObjectDisposedException(nameof(UdpWrapper), "Cannot connect after disposal");
                    }

                    var activeClient = sessionClient;
                    _client = activeClient;
                    _cts = sessionCts;
                    var sessionId = Interlocked.Increment(ref _sessionId);
                    _receiverTask = Task.Run(() => ReceiverLoopAsync(activeClient, sessionToken, sessionId), sessionToken);
                    sessionClient = null;
                    sessionCts = null;
                }
            }
            finally
            {
                sessionCts?.Dispose();
                sessionClient?.Dispose();
            }

            _logger.LogInformation("UDP client connected and receiver loop started");
        }
        finally
        {
            ExitLifecycleGate();
        }
    }

    /// <summary>
    /// Background loop that continuously receives UDP datagrams and raises Received events.
    /// Runs on a background thread until cancellation is requested or an unrecoverable error occurs.
    /// </summary>
    private async Task ReceiverLoopAsync(UdpClient sessionClient, CancellationToken cancellationToken, long sessionId)
    {
        _logger.LogInformation("UDP Receiver loop started");

        try
        {
            while (!cancellationToken.IsCancellationRequested && ReferenceEquals(_client, sessionClient))
            {
                // A null result ends the loop: cancellation or an unrecoverable socket error.
                var result = await TryReceiveAsync(sessionClient, cancellationToken).ConfigureAwait(false);
                if (result is null || cancellationToken.IsCancellationRequested || !ReferenceEquals(_client, sessionClient))
                {
                    break;
                }

                Received?.Invoke(this, new UdpReceivedEventArgs(
                    result.Value.Buffer,
                    result.Value.RemoteEndPoint,
                    () => Volatile.Read(ref _sessionId) == sessionId));
            }
        }
        finally
        {
            _logger.LogInformation("UDP Receiver loop stopped. Stats: {SendCount} sends, {RetryCount} retries, {ReceiveCount} receives",
                _totalSendCount, _totalRetryCount, _totalReceiveCount);
        }
    }

    private async Task<UdpReceiveResult?> TryReceiveAsync(UdpClient client, CancellationToken cancellationToken)
    {
        try
        {
            // Check cancellation before blocking receive
            if (cancellationToken.IsCancellationRequested)
            {
                _logger.LogDebug("Receiver loop cancelled before receive");
                return null;
            }

            var result = await client.ReceiveAsync(cancellationToken).ConfigureAwait(false);

            IncrementReceiveCount();

            _logger.LogDebug("Received {Length} bytes from {Endpoint}: {Data}",
                result.Buffer.Length,
                result.RemoteEndPoint,
                BitConverter.ToString(result.Buffer).Replace("-", " "));
            return result;
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug("Receiver loop cancelled during receive");
            return null;
        }
        catch (SocketException ex)
        {
            _logger.LogError("Socket error in receiver loop: {Error}", ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Sends a UDP datagram with retry logic and exponential backoff.
    /// Retries up to maxRetries times with delays: 50ms, 100ms, 200ms, etc.
    /// </summary>
    /// <param name="data">Byte array to send to Z21</param>
    /// <param name="cancellationToken">Token to cancel the operation</param>
    /// <param name="maxRetries">Maximum number of retry attempts (default: 3)</param>
    /// <exception cref="UdpNotConnectedException">Thrown if not connected</exception>
    /// <exception cref="SocketException">Thrown if all retry attempts fail</exception>
    public async Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3)
    {
        // Thread-safe check: Capture client reference to prevent null reference during disconnect
        var client = _client;
        if (client == null || _disposed)
        {
            throw new UdpNotConnectedException();
        }

        var sendStartTime = Stopwatch.StartNew();
        int attempt = 0;
        int delayMs = 50;

        IncrementSendAndLogStatsIfNeeded();

        _logger.LogDebug("Sending {Length} bytes (attempt 1/{MaxRetries}): {Data}",
            data.Length, maxRetries, BitConverter.ToString(data).Replace("-", " "));

        while (true)
        {
            try
            {
                // Use captured client reference for thread-safety
                await client.SendAsync(data, cancellationToken).ConfigureAwait(false);

                sendStartTime.Stop();
                _logger.LogDebug("Send successful in {ElapsedMs}ms", sendStartTime.ElapsedMilliseconds);

                return;
            }
            catch (SocketException ex) when (attempt < maxRetries)
            {
                attempt++;

                IncrementRetryCount();

                _logger.LogWarning("Send attempt {Attempt}/{MaxRetries} failed: {Error}. Retrying in {DelayMs}ms",
                    attempt, maxRetries, ex.Message, delayMs);
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
                delayMs *= 2;
            }
        }
    }

    /// <summary>
    /// Stops the receiver loop and closes the UDP client.
    /// Waits for the receiver task to complete gracefully.
    /// Allows reconnection after stop (unlike Dispose which is final).
    /// </summary>
    public async Task StopAsync()
    {
        await EnterLifecycleGateAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            ExitLifecycleGate();
        }
    }

    private async Task EnterLifecycleGateAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        TaskCompletionSource waiter;
        lock (_lifecycleLock)
        {
            if (!_lifecycleBusy)
            {
                _lifecycleBusy = true;
                return;
            }

            waiter = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _lifecycleWaiters.Enqueue(waiter);
        }

        Interlocked.Increment(ref _lifecycleWaiterCount);
        try
        {
            await waiter.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (!waiter.TrySetCanceled(cancellationToken))
            {
                ExitLifecycleGate();
            }

            throw;
        }
        finally
        {
            Interlocked.Decrement(ref _lifecycleWaiterCount);
        }
    }

    private void ExitLifecycleGate()
    {
        lock (_lifecycleLock)
        {
            while (_lifecycleWaiters.TryDequeue(out var next))
            {
                if (next.TrySetResult())
                {
                    return;
                }
            }

            _lifecycleBusy = false;
        }
    }

    private async Task StopCoreAsync()
    {
        _logger.LogDebug("StopAsync called - stopping UDP client");

        CancellationTokenSource? ctsToStop;
        Task? receiverToWait;
        UdpClient? clientToClose;
        lock (_lifecycleLock)
        {
            // Invalidate the current session immediately and detach only this session's resources
            // so a concurrent ConnectAsync cannot have its newer resources disposed after await.
            Interlocked.Increment(ref _sessionId);
            ctsToStop = _cts;
            receiverToWait = _receiverTask;
            clientToClose = _client;
            _cts = null;
            _receiverTask = null;
            _client = null;
        }

        if (ctsToStop is { IsCancellationRequested: false })
        {
            await ctsToStop.CancelAsync().ConfigureAwait(false);
        }

        CloseUdpClient(clientToClose);

        if (receiverToWait != null)
        {
            try
            {
                await WaitForReceiverTaskAsync(receiverToWait).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.LogWarning("StopAsync receiver error: {Message}", ex.Message);
            }
        }

        ctsToStop?.Dispose();

        _logger.LogInformation("UDP client stopped successfully");
    }

    private async Task WaitForReceiverTaskAsync(Task receiverTask)
    {
        var completedTask = await Task.WhenAny(receiverTask, Task.Delay(2000, CancellationToken.None)).ConfigureAwait(false);
        if (completedTask != receiverTask)
        {
            _logger.LogWarning("Receiver task did not complete within timeout");
        }
    }

    /// <summary>
    /// Disposes resources and cancels the receiver loop.
    /// After Dispose, the wrapper cannot be reused.
    /// Calls StopAsync() synchronously to ensure proper cleanup.
    /// </summary>
    public void Dispose()
    {
        CancellationTokenSource? ctsToDispose;
        UdpClient? clientToClose;
        lock (_lifecycleLock)
        {
            if (_disposed) return;
            _disposed = true;
            Interlocked.Increment(ref _sessionId);
            ctsToDispose = _cts;
            clientToClose = _client;
            _cts = null;
            _receiverTask = null;
            _client = null;
        }

        // Dispose must remain synchronous. Perform a best-effort, non-blocking shutdown.
        try
        {
            if (ctsToDispose is { IsCancellationRequested: false })
            {
                ctsToDispose.Cancel();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during dispose");
        }

        ctsToDispose?.Dispose();
        CloseUdpClient(clientToClose);
        _logger.LogInformation("UdpWrapper disposed");
    }

    private void CloseUdpClient(UdpClient? client)
    {
        if (client == null)
        {
            return;
        }

        try
        {
            client.Close();
            client.Dispose();
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Error closing UDP client: {Message}", ex.Message);
        }
    }
}
