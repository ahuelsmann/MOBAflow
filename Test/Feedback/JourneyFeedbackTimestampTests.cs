// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Feedback;

using Microsoft.Extensions.Logging.Abstractions;
using Moba.Backend;
using Moba.Backend.Interface;
using Moba.Backend.Manager;
using Moba.Backend.Service;
using Moba.Common.Events;
using Moba.Contracts.Runtime;
using Moba.Domain;
using Moba.Domain.Enum;
using Moba.Test.Helpers;
using Moq;
using static FeedbackTimeTestData;

/// <summary>Edge cases of #142 slice 1B-2b: a station event keeps the instant of its own feedback.</summary>
[TestFixture]
internal sealed partial class JourneyFeedbackTimestampTests
{
    [Test]
    public async Task E4_QueuedStop_KeepsTheInstantOfItsOwnFeedback()
    {
        using var fixture = new JourneyFixture(pauseFirstWorkflow: true);

        Raise(fixture.Z21, 1);
        await fixture.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        fixture.Clock.Now = SecondHalfPastTwo;
        Raise(fixture.Z21, 1);
        fixture.ReleaseFirst.SetResult();
        await fixture.BothReached.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        Assert.That(fixture.Reached, Has.Count.EqualTo(2));
        AssertExact(fixture.Reached[0].FeedbackOccurredAt, FirstHalfPastTwo, TimeSpan.FromHours(2));
        AssertExact(fixture.Reached[1].FeedbackOccurredAt, SecondHalfPastTwo, TimeSpan.FromHours(1));
    }

    [Test]
    public async Task E4_PublishedStationEvents_CarryTheInstantOfTheirOwnFeedback()
    {
        var plan = new PausableJourney(pauseFirstWorkflow: true);
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var published = new List<JourneyStationReachedEvent>();
        var bothPublished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bus.Subscribe<JourneyStationReachedEvent>(reached =>
        {
            published.Add(reached);
            if (published.Count == 2) bothPublished.TrySetResult();
        });
        using var runtimes = new TestRuntimes();
        using var runtime = CreateRuntime(runtimes, plan, bus);
        await runtime.ActivateProjectAsync(plan.Project).ConfigureAwait(false);

        Raise(plan.Z21, 1);
        await plan.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        plan.Clock.Now = SecondHalfPastTwo;
        Raise(plan.Z21, 1);
        plan.ReleaseFirst.SetResult();
        await bothPublished.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        Assert.That(published, Has.Count.EqualTo(2));
        AssertExact(published[0].OccurredAt, FirstHalfPastTwo, TimeSpan.FromHours(2));
        AssertExact(published[1].OccurredAt, SecondHalfPastTwo, TimeSpan.FromHours(1));
    }

    [Test]
    public void E5_JourneyDisplayTime_UsesTheInjectedZone()
    {
        using var fixture = new JourneyFixture(pauseFirstWorkflow: false);

        Raise(fixture.Z21, 1);

        var shown = fixture.Manager.GetState(fixture.Journey.Id)!.LastFeedbackTime;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(shown, Is.EqualTo(new DateTime(2026, 10, 25, 2, 30, 0)));
            Assert.That(shown?.Kind, Is.EqualTo(DateTimeKind.Unspecified), "It is not the machine's local time.");
        }
    }

    [Test]
    public void E5_JourneyDisplayTime_InTheMachineZone_ConvertsBackExactly()
    {
        using var fixture = new JourneyFixture(pauseFirstWorkflow: false);
        fixture.Clock.Zone = TimeZoneInfo.Local;

        Raise(fixture.Z21, 1);

        // A local DateTime remembers which pass of the repeated hour it means, so it converts back exactly.
        var shown = fixture.Manager.GetState(fixture.Journey.Id)!.LastFeedbackTime;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(shown?.Kind, Is.EqualTo(DateTimeKind.Local));
            Assert.That(shown?.ToUniversalTime(), Is.EqualTo(FirstHalfPastTwo.UtcDateTime));
        }
    }

    [Test]
    public async Task E6_ResetWhileAStopIsQueued_ReportsNoStation()
    {
        using var fixture = new JourneyFixture(pauseFirstWorkflow: true);

        Raise(fixture.Z21, 1);
        await fixture.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        fixture.Manager.Reset(fixture.Journey);
        fixture.ReleaseFirst.SetResult();
        await fixture.FirstFinished.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(fixture.Reached, Is.Empty);
            Assert.That(fixture.Manager.GetState(fixture.Journey.Id)!.LastFeedbackTime, Is.Null);
        }
    }

    [Test]
    public async Task E8_AStopWithoutAFeedbackInstant_PublishesNoArrival()
    {
        var plan = new PausableJourney(pauseFirstWorkflow: false);
        var bus = new EventBus(NullLogger<EventBus>.Instance);
        var published = new List<JourneyStationReachedEvent>();
        bus.Subscribe<JourneyStationReachedEvent>(published.Add);
        using var runtimes = new TestRuntimes();
        using var runtime = CreateRuntime(runtimes, plan, bus);
        await runtime.ActivateProjectAsync(plan.Project).ConfigureAwait(false);
        // The session already knows a feedback time: exactly that time must not be reused.
        var state = new JourneySessionState { JourneyId = plan.Journey.Id, LastFeedbackTime = new DateTime(2026, 10, 25, 2, 30, 0, DateTimeKind.Local) };

        runtime.OnJourneyStationChanged(null, StationChange(null));
        Assert.That(published, Is.Empty);
        runtime.OnJourneyStationChanged(null, StationChange(FirstHalfPastTwo));
        Assert.That(published, Has.Count.EqualTo(1), "Only the missing instant suppressed the first event.");

        StationChangedEventArgs StationChange(DateTimeOffset? occurredAt) => new()
        {
            JourneyId = plan.Journey.Id,
            Station = plan.Journey.Stations[1],
            SessionState = state,
            FeedbackOccurredAt = occurredAt
        };
    }

    [Test]
    public async Task E8_AStopWithoutAFeedbackInstant_MovesTheJourneyButClaimsNoTime()
    {
        using var fixture = new JourneyFixture(pauseFirstWorkflow: false);
        var withoutInstant = new InPortCounterSnapshot(1, 1, LastFeedbackTime: null, LastLapTime: null);

        await fixture.Manager.ProcessAsync(new InPortCountedEventArgs(withoutInstant, Guid.NewGuid())).ConfigureAwait(false);

        Assert.That(fixture.Reached, Has.Count.EqualTo(1));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(fixture.Reached[0].FeedbackOccurredAt, Is.Null);
            Assert.That(fixture.Manager.GetState(fixture.Journey.Id)!.CurrentStationId, Is.EqualTo(fixture.Journey.Stations[1].Id));
        }
    }

    private static MobaRuntimeService CreateRuntime(TestRuntimes runtimes, PausableJourney plan, IEventBus bus) =>
        runtimes.Create(plan.Z21.Object, new TestRuntimeOptions
        {
            WorkflowService = plan.Workflows.Object,
            Settings = Settings(),
            EventBus = bus,
            Clock = plan.Clock
        });

    /// <summary>Lets a test hand over a counted feedback without going through the counter.</summary>
    private sealed partial class DirectJourneyManager(Project project, ActionExecutionContext context, JourneyManagerDependencies dependencies)
        : JourneyManager(project, context, dependencies, NullLogger<JourneyManager>.Instance)
    {
        public Task ProcessAsync(InPortCountedEventArgs args) => ProcessCountedFeedbackAsync(args);
    }

    /// <summary>An active journey whose first two activations each move it one stop further.</summary>
    private partial class PausableJourney
    {
        private int _executions;

        public PausableJourney(bool pauseFirstWorkflow)
        {
            var workflow = new Workflow { Name = "Next stop" };
            Journey = new Journey
            {
                IsActive = true,
                Stations = [new Station { Name = "First" }, new Station { Name = "Second" }, new Station { Name = "Third" }],
                EventPlan = new JourneyEventPlan
                {
                    Events =
                    [
                        new JourneyEvent { InPort = 1, Count = 1, WorkflowId = workflow.Id },
                        new JourneyEvent { InPort = 1, Count = 2, WorkflowId = workflow.Id }
                    ]
                }
            };
            Project = new Project { Journeys = [Journey], Workflows = [workflow] };
            Workflows.Setup(item => item.ExecuteAsync(It.IsAny<WorkflowExecutionRequest>(), It.IsAny<CancellationToken>()))
                .Returns(async (WorkflowExecutionRequest request, CancellationToken _) =>
                {
                    var isFirst = Interlocked.Increment(ref _executions) == 1;
                    try
                    {
                        if (isFirst && pauseFirstWorkflow)
                        {
                            FirstStarted.SetResult();
                            await ReleaseFirst.Task.ConfigureAwait(false);
                        }

                        var action = new WorkflowAction
                        {
                            Type = ActionType.ChangeJourneyStop,
                            ChangeJourneyStop = new ChangeJourneyStopActionPayload { MoveToNextStop = true }
                        };
                        await TestWorkflowServices.ChangeJourneyStop()
                            .ExecuteAsync(action, request.Context, CancellationToken.None).ConfigureAwait(false);
                    }
                    finally
                    {
                        if (isFirst) FirstFinished.TrySetResult();
                    }

                    return new WorkflowExecutionResult
                    {
                        ExecutionId = Guid.NewGuid(),
                        WorkflowId = request.Workflow.Id,
                        SourceCorrelationId = request.SourceCorrelationId,
                        Status = WorkflowExecutionStatus.Succeeded
                    };
                });
        }

        public Project Project { get; }

        public Mock<IWorkflowService> Workflows { get; } = new();

        public Mock<IZ21> Z21 { get; } = new();

        public ZonedClock Clock { get; } = new(FirstHalfPastTwo);

        public Journey Journey { get; }

        public TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReleaseFirst { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource FirstFinished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>The same journey, driven by a journey manager without a runtime around it.</summary>
    private sealed partial class JourneyFixture : PausableJourney, IDisposable
    {
        private readonly InPortCounterService _counters;

        public JourneyFixture(bool pauseFirstWorkflow)
            : base(pauseFirstWorkflow)
        {
            _counters = TestRuntimes.Counters(Z21.Object, Settings(), Clock);
            Manager = new DirectJourneyManager(
                Project,
                new ActionExecutionContext { Z21 = Z21.Object },
                TestRuntimes.JourneyDependencies(_counters, Workflows.Object, clock: Clock));
            Manager.StationChanged += (_, args) =>
            {
                Reached.Add(args);
                if (Reached.Count == 2) BothReached.TrySetResult();
            };
        }

        public DirectJourneyManager Manager { get; }

        public List<StationChangedEventArgs> Reached { get; } = [];

        public TaskCompletionSource BothReached { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Dispose()
        {
            Manager.Dispose();
            _counters.Dispose();
        }
    }
}
