// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Service.AutomationTestbench;
using Moba.Common.Configuration;
using Moba.Domain;
using Moba.Domain.Enum;

[TestFixture]
internal static class VirtualAutomationClockTests
{
    private static readonly string[] ExpectedThreePhaseEvents =
    [
        "due-timer",
        "input-0",
        "descendant-0-sync",
        "descendant-0-microtask",
        "input-1",
        "descendant-1-sync",
        "descendant-1-microtask",
        "descendant-1-chained-microtask"
    ];

    [Test]
    public static void Clock_EnforcesUtcEpoch2000UtcTimeZoneMonotonicityAndCheckedOverflow()
    {
        var clock = new VirtualAutomationClock();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(VirtualAutomationClock.EpochUtc, Is.EqualTo(new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero)));
            Assert.That(clock.GetUtcNow(), Is.EqualTo(VirtualAutomationClock.EpochUtc));
            Assert.That(clock.LocalTimeZone, Is.EqualTo(TimeZoneInfo.Utc));
            Assert.That(clock.TimestampFrequency, Is.EqualTo(TimeSpan.TicksPerSecond));
            Assert.That(clock.GetTimestamp(), Is.Zero);
        }

        clock.AdvanceBy(TimeSpan.FromMilliseconds(250));
        Assert.That(clock.GetTimestamp(), Is.EqualTo(TimeSpan.FromMilliseconds(250).Ticks));

        Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceBy(TimeSpan.FromTicks(-1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => clock.AdvanceTo(VirtualAutomationClock.EpochUtc));
        Assert.Throws<OverflowException>(() => clock.AddChecked(TimeSpan.MaxValue));
        Assert.Throws<InvalidOperationException>(() =>
            clock.CreateTimer(static _ => { }, null, TimeSpan.FromMilliseconds(10), Timeout.InfiniteTimeSpan));
    }

    [Test]
    public static async Task Scheduler_GetNextInstantTicks_SelectsEarliestInputOrTimerDeadline()
    {
        var clock = new VirtualAutomationClock();
        var scheduler = new DeterministicAutomationWorkScheduler(clock);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(scheduler.GetNextInstantTicks(null), Is.Null);
            Assert.That(scheduler.GetNextInstantTicks(500), Is.EqualTo(500L));
        }

        scheduler.StartOwned("timer-300ms", Guid.NewGuid(), async (_, ct) =>
            await scheduler.DelayAsync(TimeSpan.FromMilliseconds(300), ct), CancellationToken.None);
        await scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);

        var timerTicks = TimeSpan.FromMilliseconds(300).Ticks;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(scheduler.GetNextInstantTicks(null), Is.EqualTo(timerTicks));
            Assert.That(scheduler.GetNextInstantTicks(timerTicks + 1000), Is.EqualTo(timerTicks));
            Assert.That(scheduler.GetNextInstantTicks(timerTicks - 1000), Is.EqualTo(timerTicks - 1000));
        }
    }

    [Test]
    public static async Task Scheduler_ProcessInstantAsync_ExecutesDueTimersInputsWithDescendantsAndMicrotasksBeforeNextInstant()
    {
        var clock = new VirtualAutomationClock();
        var scheduler = new DeterministicAutomationWorkScheduler(clock);
        var events = new List<string>();
        var targetTicks = TimeSpan.FromMilliseconds(100).Ticks;

        scheduler.StartOwned("existing-timer", Guid.NewGuid(), async (_, ct) =>
        {
            await scheduler.DelayAsync(TimeSpan.FromMilliseconds(100), ct);
            events.Add("due-timer");
        }, CancellationToken.None);
        scheduler.StartOwned("future-timer", Guid.NewGuid(), async (_, ct) =>
        {
            await scheduler.DelayAsync(TimeSpan.FromMilliseconds(200), ct);
            events.Add("future-timer");
        }, CancellationToken.None);
        await scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);

        var inputIndex = 0;
        await scheduler.ProcessInstantAsync(
            targetTicks,
            () => true,
            tick =>
            {
                if (tick != targetTicks || inputIndex >= 2)
                {
                    return false;
                }

                var currentOrder = inputIndex++;
                events.Add($"input-{currentOrder}");
                scheduler.StartOwned($"descendant-{currentOrder}", Guid.NewGuid(), async (_, ct) =>
                {
                    events.Add($"descendant-{currentOrder}-sync");
                    await scheduler.DeferTurnAsync(ct);
                    events.Add($"descendant-{currentOrder}-microtask");
                    if (currentOrder == 1)
                    {
                        await scheduler.DeferTurnAsync(ct);
                        events.Add("descendant-1-chained-microtask");
                    }
                }, CancellationToken.None);
                return true;
            }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(clock.GetTimestamp(), Is.EqualTo(targetTicks));
            Assert.That(events, Is.EqualTo(ExpectedThreePhaseEvents));
            Assert.That(scheduler.HasPendingWork, Is.True);
        }
    }

    [Test]
    public static async Task PausedRun_WallTimePasses_VirtualClockAndFutureEffectsRemainFrozen()
    {
        var wf1 = new Workflow
        {
            Name = "Immediate",
            Actions = [new WorkflowAction { Name = "First", Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }]
        };
        var wf2 = new Workflow
        {
            Name = "Future",
            Actions = [new WorkflowAction { Name = "Second", Type = ActionType.Command, Command = new() { BytesBase64 = "BAAaAA==" } }]
        };
        var journey = new Journey { Name = "Main" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = wf1.Id });
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 2, Enabled = true, WorkflowId = wf2.Id });
        var project = new Project { Workflows = [wf1, wf2], Journeys = [journey] };

        var scenario = new AutomationScenario { Name = "PausedFreeze" };
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = TimeSpan.FromMilliseconds(50).Ticks, Order = 0, InPort = 1, IsActive = true });

        var service = new AutomationTestbenchService();
        var paused = await service.SingleStepAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);
        Assert.That(paused.State, Is.EqualTo(AutomationRunnerState.Paused));

        await Task.Delay(80).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(service.State, Is.EqualTo(AutomationRunnerState.Paused));
            Assert.That(service.CurrentVirtualTicks, Is.Zero);
            Assert.That(service.SnapshotCurrentTrace().RecordedEffects, Has.Count.EqualTo(1));
        }

        await service.CancelAsync().ConfigureAwait(false);
    }

    [Test]
    public static async Task EmptyInputScenario_CompletesImmediatelyAtEpochZeroWithSeededSnapshots()
    {
        var stop1 = new Station { Name = "Alpha" };
        var stop2 = new Station { Name = "Beta" };
        var journey = new Journey { Name = "IdleJourney", Stations = [stop1, stop2] };
        var project = new Project { Journeys = [journey] };

        var scenario = new AutomationScenario { Name = "EmptyInputs" };
        scenario.InitialState.CounterSeeds.Add(new AutomationCounterSeed { InPort = 2, Count = 9 });
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState
        {
            JourneyId = journey.Id,
            IsActive = false,
            CurrentStopId = stop2.Id,
            CurrentStopIndex = 1
        });

        var request = new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench
        };

        var playService = new AutomationTestbenchService();
        var playResult = await playService.PlayAsync(request).ConfigureAwait(false);

        var stepService = new AutomationTestbenchService();
        var stepResult = await stepService.SingleStepAsync(request).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(playResult.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
            Assert.That(playResult.RunResult!.Trace.Entries, Is.Empty);
            Assert.That(playResult.RunResult.Trace.IsSealed, Is.True);
            Assert.That(playResult.RunResult.InitialState.Counters.Single(c => c.InPort == 2).Count, Is.EqualTo(9UL));
            Assert.That(playResult.RunResult.FinalState.Journeys.Single().CurrentStopId, Is.EqualTo(stop2.Id));
            Assert.That(playResult.RunResult.FinalState.Journeys.Single().CurrentPos, Is.EqualTo(1));

            Assert.That(stepResult.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
            Assert.That(stepResult.RunResult!.Trace.Entries, Is.Empty);
        }
    }
}
