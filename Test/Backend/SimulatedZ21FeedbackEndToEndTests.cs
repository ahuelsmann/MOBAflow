// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Interface;
using Moba.Backend.Service;
using Moba.Backend.Simulation;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Domain;
using Moba.Test.Helpers;

using Moq;

using System.Collections.Concurrent;

/// <summary>
/// A feedback input of the simulated Z21 runs a journey event through the real <see cref="Moba.Backend.Z21"/>, its
/// parser and the InPort counters (#476 S4a), including an input of module 11 (#595).
/// </summary>
[TestFixture]
[Category("Integration")]
internal static class SimulatedZ21FeedbackEndToEndTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    [TestCase(1)]
    [TestCase(80)]
    [TestCase(81)]
    public static async Task AnOccupiedInput_CountsOncePerActivation_AndRunsTheJourneyEvent(int inPort)
    {
        var workflow = new Workflow { Name = "Announcement" };
        var journey = new Journey
        {
            IsActive = true,
            EventPlan = new JourneyEventPlan { Events = [new JourneyEvent { InPort = (uint)inPort, Count = 2, WorkflowId = workflow.Id }] }
        };
        var executed = new ConcurrentQueue<Guid>();
        using var transport = new SimulatedZ21Transport(
            NullLogger<SimulatedZ21Transport>.Instance, new SimulatedZ21Device(), TimeProvider.System);
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        using var z21 = TestRuntimes.CreateZ21(transport, bus);
        using var runtimes = new TestRuntimes();
        using var runtime = runtimes.Create(z21, new TestRuntimeOptions
        {
            WorkflowService = Workflows(executed),
            Settings = new AppSettings { Counter = new CounterSettings { CountOfFeedbackPoints = 160, UseTimerFilter = false } },
            EventBus = bus
        });
        await runtime.ActivateProjectAsync(new Project { Journeys = [journey], Workflows = [workflow] }).ConfigureAwait(false);
        await z21.ConnectAsync(SimulatedZ21Address.SimulatorAddress).ConfigureAwait(false);
        await WaitUntilAsync(() => (transport.GetState().BroadcastFlags & 0x02) != 0).ConfigureAwait(false);

        transport.SetFeedback(inPort, occupied: true);
        transport.SetFeedback(inPort, occupied: true);
        transport.SetFeedback(inPort, occupied: false);
        await WaitUntilAsync(() => Count() == 1).ConfigureAwait(false);
        var executedAfterFirst = executed.Count;
        transport.SetFeedback(inPort, occupied: true);
        await WaitUntilAsync(() => !executed.IsEmpty && Count() == 2).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(executedAfterFirst, Is.Zero, "The event waits for the second activation.");
            Assert.That(Count(), Is.EqualTo(2), "A repeated state and a release do not count.");
            Assert.That(executed, Is.EqualTo(new[] { journey.Id }));
        }

        int Count() => (int)runtime.Current.InPortCounters.Single(counter => counter.InPort == inPort).Count;
    }

    private static IWorkflowService Workflows(ConcurrentQueue<Guid> executed)
    {
        var workflows = new Mock<IWorkflowService>();
        workflows.Setup(service => service.ExecuteAsync(It.IsAny<WorkflowExecutionRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((WorkflowExecutionRequest request, CancellationToken _) =>
            {
                executed.Enqueue(request.Context.CurrentJourney!.Id);
                return new WorkflowExecutionResult
                {
                    ExecutionId = Guid.NewGuid(),
                    WorkflowId = request.Workflow.Id,
                    SourceCorrelationId = request.SourceCorrelationId,
                    Status = WorkflowExecutionStatus.Succeeded
                };
            });
        return workflows.Object;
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
