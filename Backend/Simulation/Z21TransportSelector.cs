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
/// <see cref="Dispose"/> disposes every created transport even when one fails; it logs each failure and never throws.
/// </summary>
public sealed class Z21TransportSelector : IUdpClientWrapper
{
    private const int NoTransport = 0;
    private const int RealTransport = 1;
    private const int SimulatedTransport = 2;

    private static readonly Action<ILogger, Exception?> LogDisposeFailed = LoggerMessage.Define(
        LogLevel.Warning, new EventId(1, nameof(LogDisposeFailed)), "Disposing a Z21 transport failed");

    private readonly Z21TransportPolicy _policy;
    private readonly Func<IUdpClientWrapper> _createRealTransport;
    private readonly Func<IUdpClientWrapper> _createSimulatedTransport;
    private readonly ILogger _logger;
    private readonly Lock _gate = new();
    private IUdpClientWrapper? _real;
    private IUdpClientWrapper? _simulated;
    private int _activeTransport;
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

    /// <inheritdoc />
    public async Task ConnectAsync(IPAddress address, int port = 21105, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);
        ArgumentNullException.ThrowIfNull(address);
        var target = Snapshot(address);
        var useSimulator = ChooseSimulator(target);
        cancellationToken.ThrowIfCancellationRequested();

        IUdpClientWrapper transport;
        IUdpClientWrapper? previous;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            transport = useSimulator
                ? _simulated ??= Subscribe(_createSimulatedTransport())
                : _real ??= Subscribe(_createRealTransport());
            previous = ActiveLocked();
            _activeTransport = useSimulator ? SimulatedTransport : RealTransport;
        }

        // The other transport of a former connection ends before this one starts.
        if (previous is not null && !ReferenceEquals(previous, transport))
        {
            await previous.StopAsync().ConfigureAwait(false);
        }

        await transport.ConnectAsync(target, port, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task SendAsync(byte[] data, CancellationToken cancellationToken = default, int maxRetries = 3)
    {
        ArgumentNullException.ThrowIfNull(data);
        var active = Active ?? throw new UdpNotConnectedException();
        return active.SendAsync(data, cancellationToken, maxRetries);
    }

    /// <inheritdoc />
    public Task StopAsync() => Active?.StopAsync() ?? Task.CompletedTask;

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
            try
            {
                transport.Dispose();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Dispose never throws; the next transport is still disposed.
                LogDisposeFailed(_logger, ex);
            }
        }
    }

    private IUdpClientWrapper? ActiveLocked() => _activeTransport switch
    {
        RealTransport => _real,
        SimulatedTransport => _simulated,
        _ => null
    };

    private static IPAddress Snapshot(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetworkV6
            ? new IPAddress(address.GetAddressBytes(), address.ScopeId)
            : new IPAddress(address.GetAddressBytes());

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

    private void OnTransportReceived(object? sender, UdpReceivedEventArgs e)
    {
        // Only the transport of the current connection reaches the subscribers.
        if (ReferenceEquals(sender, Active))
        {
            Received?.Invoke(this, e);
        }
    }
}
