// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Service.ProjectRuntimes;

using Simulation;

/// <summary>The simulated Z21 on the connection of the selected project's runtime, for the Monitor page.</summary>
public sealed class SelectedProjectSimulator(ProjectRuntimeHost host, SimulatedZ21Registry simulators) : ISelectedSimulatedZ21
{
    // The host owns the runtimes; this proxy only reads the selected one.
    private readonly Func<ProjectRuntime?> _selected = host is null
        ? throw new ArgumentNullException(nameof(host))
        : () => host.Selected;

    private readonly SimulatedZ21Registry _simulators = simulators ?? throw new ArgumentNullException(nameof(simulators));

    /// <inheritdoc />
    public ISimulatedZ21? Current => _selected() is { } runtime ? _simulators.Find(runtime.Connection.EventBus) : null;
}
