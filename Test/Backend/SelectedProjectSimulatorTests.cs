// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Service.ProjectRuntimes;
using Moba.Backend.Simulation;
using Moba.Common.Events;
using Moba.Test.Helpers;

/// <summary>
/// The Monitor page reaches exactly the simulated Z21 of the selected project (#476 S4b): never one of another
/// project, and none for a project with a real Z21 or without a selection.
/// </summary>
[TestFixture]
internal static class SelectedProjectSimulatorTests
{
    [Test]
    public static async Task Current_FollowsTheSelection_AndIsNullForAProjectWithoutASimulator()
    {
        var fixture = new TestProjectRuntimeHost();
        await using var lifetime = fixture.ConfigureAwait(false);
        var simulated = TestProjectRuntimeHost.Project("Simulated", "192.0.2.21");
        var real = TestProjectRuntimeHost.Project("Real", "192.168.0.111");
        await fixture.Host.LoadAsync((Project[])[simulated, real]).ConfigureAwait(false);
        using var simulator = CreateSimulator();
        var registry = new SimulatedZ21Registry();
        registry.Add(fixture.Host.Get(simulated.Id)!.Connection.EventBus, simulator);
        var selected = new SelectedProjectSimulator(fixture.Host, registry);

        var withoutSelection = selected.Current;
        fixture.Host.SelectProject(simulated.Id);
        var forSimulated = selected.Current;
        fixture.Host.SelectProject(real.Id);
        var forReal = selected.Current;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(withoutSelection, Is.Null);
            Assert.That(forSimulated, Is.SameAs(simulator));
            Assert.That(forReal, Is.Null, "A project with a real Z21 never shows or reaches a simulated one.");
        }
    }

    [Test]
    public static void TheRegistry_FindsASimulatorOnlyUnderItsOwnConnection_AndTheLastOneWins()
    {
        using var first = CreateSimulator();
        using var second = CreateSimulator();
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var registry = new SimulatedZ21Registry();

        registry.Add(bus, first);
        registry.Add(bus, second);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(registry.Find(bus), Is.SameAs(second));
            Assert.That(registry.Find(new EventBus(NullLogger<EventBus>.Instance)), Is.Null);
        }
    }

    private static SimulatedZ21Transport CreateSimulator() =>
        new(NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
}
