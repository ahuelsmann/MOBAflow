// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using Discovery;

using Protocol;

using System.Net.Sockets;

/// <summary>
/// Adds the simulated Z21 to the Z21 finder under the startup <see cref="Z21TransportPolicy"/>:
/// <list type="bullet">
/// <item>off: the physical search unchanged;</item>
/// <item>simulator enabled: the physical results plus the simulated Z21, listed last; when the network search fails
/// with a <see cref="SocketException"/>, <see cref="Z21NetworkSearchFailedException"/> still carries the simulated
/// Z21. Any other exception and a cancellation pass through unchanged;</item>
/// <item>simulator-only: only the simulated Z21; the physical search never runs.</item>
/// </list>
/// Single-target discovery never returns the simulated Z21, so nothing can pick it automatically.
/// </summary>
public sealed class SimulatedZ21DiscoveryService : IZ21DiscoveryService
{
    private readonly Z21TransportPolicy _policy;
    private readonly IZ21DiscoveryService _physical;

    /// <summary>
    /// Initializes a new instance of the <see cref="SimulatedZ21DiscoveryService"/> class.
    /// </summary>
    /// <param name="policy">The startup transport policy.</param>
    /// <param name="physical">The search of the local network.</param>
    public SimulatedZ21DiscoveryService(Z21TransportPolicy policy, IZ21DiscoveryService physical)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(physical);
        _policy = policy;
        _physical = physical;
    }

    /// <summary>Gets the finder entry of the simulated Z21; this one instance is the only simulated entry.</summary>
    public static DiscoveredZ21 SimulatedZ21 { get; } =
        new(SimulatedZ21Address.SimulatorAddress.ToString(), Z21Protocol.DefaultPort, SimulatedZ21Device.SerialNumber);

    /// <summary>
    /// Returns true only for the entry this finder adds itself (<see cref="SimulatedZ21"/>, compared by reference).
    /// A physical result is never the simulator, even at the simulator's address or with its serial number.
    /// </summary>
    /// <param name="entry">A finder entry.</param>
    public static bool IsOwnEntry(DiscoveredZ21? entry) => ReferenceEquals(entry, SimulatedZ21);

    /// <inheritdoc />
    public Task<string?> DiscoverZ21Async(string? preferredIpAddress = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _policy.Mode == Z21TransportMode.SimulatorOnly
            ? Task.FromResult<string?>(null)
            : _physical.DiscoverZ21Async(preferredIpAddress, cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DiscoveredZ21>> DiscoverAllAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (_policy.Mode)
        {
            case Z21TransportMode.SimulatorOnly:
                return [SimulatedZ21];
            case Z21TransportMode.SimulatorEnabled:
                IReadOnlyList<DiscoveredZ21> found;
                try
                {
                    found = await _physical.DiscoverAllAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (SocketException ex)
                {
                    // A socket error after cancellation is the cancellation; other errors are not network failures.
                    cancellationToken.ThrowIfCancellationRequested();
                    throw new Z21NetworkSearchFailedException([SimulatedZ21], ex);
                }

                return [.. found.Where(z21 => !SimulatedZ21Address.IsReserved(z21.IpAddress)), SimulatedZ21];
            default:
                return await _physical.DiscoverAllAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
