// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Interface;
using Moba.Backend.Service;
using Moba.Backend.Service.Validation;
using Moba.Backend.Simulation;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Common.Multiplex;
using Moba.Common.Validation;
using Moba.Domain;
using Moba.Test.Helpers;

using System.Net;

/// <summary>
/// The shipped sample <c>Samples/simulated-layout.json</c> loads without findings and does what the user guide
/// promises on the simulated Z21 (#476 S5).
/// </summary>
[TestFixture]
[Category("Integration")]
internal static class SimulatedZ21SampleSolutionTests
{
    private const int SampleInPort = 1;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [Test]
    public static async Task TheSample_UsesOnlyTheSimulatedZ21_AndHasNoDiagnostics()
    {
        var project = await LoadProjectAsync().ConfigureAwait(false);
        var diagnostics = new ProjectDiagnosticsService(
            new DigitalAddressConflictDetector(new DefaultMultiplexerProvider()),
            new InterlockingDefinitionValidator(), new LocomotiveTrainReferenceAnalyzer());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(SimulatedZ21Address.IsSimulator(IPAddress.Parse(project.Z21.IpAddress)), Is.True);
            Assert.That(project.Z21.Port, Is.EqualTo(Z21Endpoint.DefaultPort));
            Assert.That(diagnostics.Analyze(project), Is.Empty);
            Assert.That(project.Workflows.SelectMany(workflow => workflow.FindStructureIssues()), Is.Empty);
            Assert.That(project.Stations.Select(station => (station.Id, station.Name)),
                Is.EqualTo(project.Journeys.Single().Stations.Select(station => (station.Id, station.Name))),
                "The journey refers to the stations of the project.");
        }
    }

    [Test]
    public static async Task EachOccupiedReport_MovesTheSampleJourneyToItsNextStop()
    {
        var project = await LoadProjectAsync().ConfigureAwait(false);
        using var transport = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        using var z21 = TestRuntimes.CreateZ21(transport, bus);
        using var runtimes = new TestRuntimes();
        List<IWorkflowActionHandler> handlers = [TestWorkflowServices.ChangeJourneyStop()];
        var executor = new ActionExecutor(handlers, NullLogger<ActionExecutor>.Instance);
        using var runtime = runtimes.Create(z21, new TestRuntimeOptions
        {
            WorkflowService = TestWorkflowServices.Workflow(executor),
            Settings = new AppSettings { Counter = new CounterSettings { CountOfFeedbackPoints = 1, UseTimerFilter = false } },
            EventBus = bus
        });
        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);
        await z21.ConnectAsync(IPAddress.Parse(project.Z21.IpAddress), project.Z21.Port).ConfigureAwait(false);
        await WaitUntilAsync(() => (transport.GetState().BroadcastFlags & 0x02) != 0).ConfigureAwait(false);

        var start = CurrentStop();
        transport.SetFeedback(SampleInPort, occupied: true);
        await WaitUntilAsync(() => CurrentStop() == "Lakeside").ConfigureAwait(false);
        transport.SetFeedback(SampleInPort, occupied: false);
        transport.SetFeedback(SampleInPort, occupied: true);
        await WaitUntilAsync(() => CurrentStop() == "South Station").ConfigureAwait(false);

        Assert.That(start, Is.EqualTo("North Station"));

        string CurrentStop() => runtime.Current.JourneyStates.Values.Single().CurrentStationName;
    }

    [Test]
    public static async Task AFreeReport_NeverCountsAndLeavesTheJourneyInPlace()
    {
        const uint barrierInPort = 2;
        var project = await LoadProjectAsync().ConfigureAwait(false);
        using var transport = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        using var z21 = TestRuntimes.CreateZ21(transport, bus);
        var settings = new AppSettings { Counter = new CounterSettings { CountOfFeedbackPoints = 2, UseTimerFilter = false } };
        using var counters = TestRuntimes.Counters(z21, settings);
        List<IWorkflowActionHandler> handlers = [TestWorkflowServices.ChangeJourneyStop()];
        var executor = new ActionExecutor(handlers, NullLogger<ActionExecutor>.Instance);
        using var runtime = TestRuntimes.Create(z21, counters, new TestRuntimeOptions
        {
            WorkflowService = TestWorkflowServices.Workflow(executor),
            Settings = settings,
            EventBus = bus
        });
        await runtime.ActivateProjectAsync(project).ConfigureAwait(false);
        await z21.ConnectAsync(IPAddress.Parse(project.Z21.IpAddress), project.Z21.Port).ConfigureAwait(false);
        await WaitUntilAsync(() => (transport.GetState().BroadcastFlags & 0x02) != 0).ConfigureAwait(false);

        transport.SetFeedback(SampleInPort, occupied: true);
        await WaitUntilAsync(() => CurrentStop() == "Lakeside").ConfigureAwait(false);
        transport.SetFeedback(SampleInPort, occupied: false);
        // Reports reach the counters in the order the Z21 sends them, and counting is synchronous. Once the
        // later report on the barrier input is counted, the free report before it has been handled.
        transport.SetFeedback((int)barrierInPort, occupied: true);
        await WaitUntilAsync(() => Count(barrierInPort) == 1).ConfigureAwait(false);

        // Journeys act only on published counts (JourneyManager.OnInPortCounted), so an unchanged count is the
        // proof that the free report cannot move the journey. The stop is a plain sanity check, not a barrier.
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Count(SampleInPort), Is.EqualTo(1), "A free report must not count.");
            Assert.That(CurrentStop(), Is.EqualTo("Lakeside"));
        }

        ulong Count(uint inPort) => counters.GetSnapshot().Single(counter => counter.InPort == inPort).Count;
        string CurrentStop() => runtime.Current.JourneyStates.Values.Single().CurrentStationName;
    }

    private static async Task<Project> LoadProjectAsync()
    {
        var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "TestFile", "simulated-layout.json");
        var validation = JsonValidationService.Validate(
            await File.ReadAllTextAsync(path).ConfigureAwait(false), Solution.CurrentSchemaVersion);
        Assert.That(validation.IsValid, Is.True, validation.ErrorMessage);

        var solution = new Solution();
        await solution.LoadAsync(path).ConfigureAwait(false);
        return solution.Projects.Single();
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (!condition())
        {
            Assert.That(DateTime.UtcNow, Is.LessThan(deadline), "The condition was not met in time.");
            await Task.Delay(5).ConfigureAwait(false);
        }
    }
}
