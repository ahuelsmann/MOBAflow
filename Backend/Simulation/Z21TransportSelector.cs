// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Network;

using System.Net;
using System.Net.Sockets;

/// <summary>
/// Chooses the transport of a Z21 connection at connect time under the startup <see cref="Z21TransportPolicy"/>, and
/// fails closed both ways:
/// <list type="bullet">
/// <item>the simulated Z21 (192.0.2.21) goes to the in-process simulator, and only while the simulator is on;</item>
/// <item>every other reserved address, and the simulated Z21 while the simulator is off, fails with
/// <see cref="ReservedZ21AddressException"/>;</item>
/// <item>in simulator-only mode every real address fails with <see cref="RealZ21BlockedException"/>;</item>
/// <item>any other address goes to the real UDP transport, never to the simulator.</item>
/// </list>
/// A refused connect creates no transport and therefore no socket. A failed simulated connect is reported as it is
/// and never falls back to the real transport. Transports are created on first use and decided on a private copy of
/// the address, so a caller that changes its instance afterwards cannot redirect the connection.
/// <para>
/// Lifecycle contract: connects and stops run one at a time, in call order. A switch publishes the new transport only
/// after the old one has stopped, so a later stop always sees the transport it has to stop. <see cref="Dispose"/>
/// does not wait: a connect it overtakes fails with <see cref="ObjectDisposedException"/> and closes its transport, so
/// no socket stays open. Dispose disposes every created transport even when one fails; it logs each failure and
/// never throws. From inside the selector's own <see cref="Received"/> callback a stop only stops the current
/// transport without waiting for its turn, and a connect fails, because waiting there would wait on the callback.
/// This holds for the real UDP transport too: every Z21 connection goes through the selector, so a reconnect from a
/// Received handler, simulated or real, must be started fire-and-forget on another thread.
/// </para>
/// </summary>
public sealed class Z21TransportSelector : IUdpClientWrapper
{
    private const int NoTransport = 0;
    private const int RealTransport = 1;
    private const int SimulatedTransport = 2;

    private static readonly Action<ILogger, Exception?> LogDisposeFailed = LoggerMessage.Define(
        LogLevel.Warning, new EventId(1, nameof(LogDisposeFailed)), "Disposing a Z21 transport failed");

    [ThreadStatic]
    private static Z21TransportSelector? _deliveringSelector;

    private readonly Z21TransportPolicy _policy;
    private readonly Func<IUdpClientWrapper> _createRealTransport;
    private readonly Func<IUdpClientWrapper> _createSimulatedTransport;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private IUdpClientWrapper? _real;
    private IUdpClientWrapper? _simulated;
    private int _activeTransport;
    private Task _lifecycleTail = Task.CompletedTask;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="Z21TransportSelector"/> class.
    /// </summary>
    /// <param name="policy">The startup transport policy; it never changes while the process runs.</param>
    /// <param name="createRealTransport">Creates the real UDP transport, at most once and only when it is needed.</param>
    /// <param name="createSimulatedTransport">Creates the in-process simulated transport, at most once and only when it is needed.</param>
    /// <param name="logger">Logger for transports that fail to dispose; none when omitted.</param>
    public Z21TransportSelector(
        Z21TransportPolicy policy,
        Func<IUdpClientWrapper> createRealTransport,
        Func<IUdpClientWrapper> createSimulatedTransport,
        ILogger<Z21TransportSelector>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(createRealTransport);
        ArgumentNullException.ThrowIfNull(createSimulatedTransport);
        _policy = policy;
        _createRealTransport = createRealTransport;
        _createSimulatedTransport = createSimulatedTransport;
        _logger = logger ?? (ILogger)NullLogger.Instance;
    }

    /// <inheritdoc />
    /// <remarks>
    /// A subscriber may call <see cref="StopAsync"/> or <see cref="Dispose"/> directly. It must not synchronously wait
    /// for a connect, stop or dispose that runs on another thread, because that call may wait for this callback;
    /// fire-and-forget work such as <c>Z21.RecoverConnectionAsync</c> started with <c>Task.Run</c> is supported.
    /// </remarks>
    public event EventHandler<UdpReceivedEventArgs>? Received;

    /// <inheritdoc />
    public bool IsConnected => Active is { IsConnected: true };

    /// <summary>Gets the transport of the current connection; it is one of the two created transports.</summary>
    private IUdpClientWrapper? Active
    {
        get
        {
            lock (_gate)
            {
                return ActiveLocked();
            }
        }
    }

    private bool IsDisposed
    {
        get
        {
            lock (_gate)
            {
                return _disposed;
            }
        }
    }

    /// <inheritdoc />
    public async Task ConnectAsync(IPAddress address, int port = 21105, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        ArgumentNullException.ThrowIfNull(address);
        var target = Snapshot(address);
        var useSimulator = ChooseSimulator(target);
        if (IsInsideDelivery())
        {
            throw new InvalidOperationException("The Z21 transport cannot connect from inside its own Received callback.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        var turn = await EnterLifecycleAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await ConnectInTurnAsync(useSimulator, target, port, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            turn.TrySetResult();
        }
    }

    /// <inheritdoc />
    public Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3)
    {
        ArgumentNullException.ThrowIfNull(data);
        var active = Active ?? throw new UdpNotConnectedException();
        return active.SendAsync(data, cancellationToken, maxRetries);
    }

    /// <inheritdoc />
    public async Task StopAsync()
    {
        // Inside the callback the transport only closes its session; waiting for the turn could wait on ourselves.
        if (IsInsideDelivery())
        {
            if (Active is { } current)
            {
                await current.StopAsync().ConfigureAwait(false);
            }

            return;
        }

        var turn = await EnterLifecycleAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (!IsDisposed && Active is { } active)
            {
                await active.StopAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            turn.TrySetResult();
        }
    }

    /// <inheritdoc />
    /// <remarks>Every created transport is disposed, even when one fails; each failure is logged.</remarks>
    public void Dispose()
    {
        IUdpClientWrapper?[] transports;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            transports = [_real, _simulated];
            _activeTransport = NoTransport;
        }

        foreach (var transport in transports.OfType<IUdpClientWrapper>())
        {
            transport.Received -= OnTransportReceived;
            DisposeQuietly(transport);
        }
    }

    private static IPAddress Snapshot(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetworkV6
            ? new IPAddress(address.GetAddressBytes(), address.ScopeId)
            : new IPAddress(address.GetAddressBytes());

    private async Task ConnectInTurnAsync(bool useSimulator, IPAddress target, int port, CancellationToken cancellationToken)
    {
        var kind = useSimulator ? SimulatedTransport : RealTransport;
        IUdpClientWrapper? previous;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            previous = _activeTransport == kind ? null : ActiveLocked();
        }

        // The old transport stops before the new one is published or even created.
        if (previous is not null)
        {
            await previous.StopAsync().ConfigureAwait(false);
            lock (_gate)
            {
                _activeTransport = NoTransport;
            }
        }

        IUdpClientWrapper transport;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            transport = useSimulator
                ? _simulated ??= Subscribe(_createSimulatedTransport())
                : _real ??= Subscribe(_createRealTransport());
            _activeTransport = kind;
        }

        await transport.ConnectAsync(target, port, cancellationToken).ConfigureAwait(false);

        // A Dispose that overtook this connect leaves no open socket behind.
        if (IsDisposed)
        {
            await StopQuietlyAsync(transport).ConfigureAwait(false);
            DisposeQuietly(transport);
            throw new ObjectDisposedException(nameof(Z21TransportSelector), "The Z21 transport was disposed while it connected.");
        }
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

    private IUdpClientWrapper? ActiveLocked() => _activeTransport switch
    {
        RealTransport => _real,
        SimulatedTransport => _simulated,
        _ => null
    };

    private bool IsInsideDelivery() => ReferenceEquals(_deliveringSelector, this);

    /// <summary>Returns true for the simulator, false for the real transport, or throws when neither is allowed.</summary>
    private bool ChooseSimulator(IPAddress address)
    {
        if (SimulatedZ21Address.IsSimulator(address) && _policy.Mode != Z21TransportMode.Off)
        {
            return true;
        }

        if (SimulatedZ21Address.IsReserved(address))
        {
            throw new ReservedZ21AddressException(address);
        }

        if (_policy.Mode == Z21TransportMode.SimulatorOnly)
        {
            throw new RealZ21BlockedException(address);
        }

        return false;
    }

    private IUdpClientWrapper Subscribe(IUdpClientWrapper transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        transport.Received += OnTransportReceived;
        return transport;
    }

    private async Task StopQuietlyAsync(IUdpClientWrapper transport)
    {
        try
        {
            await transport.StopAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ReportDisposeFailure(ex);
        }
    }

    private void DisposeQuietly(IUdpClientWrapper transport)
    {
        try
        {
            transport.Dispose();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Dispose never throws; the next transport is still disposed.
            ReportDisposeFailure(ex);
        }
    }

    private void ReportDisposeFailure(Exception failure)
    {
        try
        {
            LogDisposeFailed(_logger, failure);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // A failing logger must not stop the cleanup of the remaining transports.
        }
    }

    private void OnTransportReceived(object? sender, UdpReceivedEventArgs e)
    {
        // Only the transport of the current connection reaches the subscribers.
        if (!ReferenceEquals(sender, Active))
        {
            return;
        }

        var outer = _deliveringSelector;
        _deliveringSelector = this;
        try
        {
            Received?.Invoke(this, e);
        }
        finally
        {
            _deliveringSelector = outer;
        }
    }
}
