// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using Common.Events;

using System.Runtime.CompilerServices;

/// <summary>
/// Remembers which simulated Z21 belongs to which connection. The key is the connection's own event bus, so a lookup
/// can never return the simulated Z21 of another project. Entries end with their connection; nothing is disposed here.
/// </summary>
public sealed class SimulatedZ21Registry
{
    private readonly ConditionalWeakTable<IEventBus, ISimulatedZ21> _simulators = [];

    /// <summary>Remembers the simulated Z21 of a connection.</summary>
    /// <param name="connectionBus">The event bus of the connection.</param>
    /// <param name="simulator">The simulated Z21 the connection uses.</param>
    public void Add(IEventBus connectionBus, ISimulatedZ21 simulator)
    {
        ArgumentNullException.ThrowIfNull(connectionBus);
        ArgumentNullException.ThrowIfNull(simulator);
        _simulators.AddOrUpdate(connectionBus, simulator);
    }

    /// <summary>Returns the simulated Z21 of a connection, or null when the connection never used one.</summary>
    /// <param name="connectionBus">The event bus of the connection.</param>
    public ISimulatedZ21? Find(IEventBus connectionBus)
    {
        ArgumentNullException.ThrowIfNull(connectionBus);
        return _simulators.TryGetValue(connectionBus, out var simulator) ? simulator : null;
    }
}
