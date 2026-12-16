// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Manager;
using Moba.Backend.Service;
using Moba.Backend.Service.AutomationTestbench;
using Moba.Common.Configuration;
using Moba.Domain;
using Moba.Domain.Enum;

using Moq;

[TestFixture]
internal static class AutomationScenarioDisposalTests
{
    [Test]
    public static async Task Cancel_WhilePausedWithActiveWhistleAndPendingDelay_RecordsFunctionOffCleanupAndSealsTrace()
    {
        var (project, scenario) = CreateWhistleAndDelayedWorkflowScenario(whistleDelayMs: 0, whistleDurationMs: 500);
        IsolatedAutomationRuntime? capturedRuntime = null;
        var service = new AutomationTestbenchService
        {
            RuntimeCreatedHook = rt => capturedRuntime = rt
        };

        var request = new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        };

        var step1 = await service.SingleStepAsync(request).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(step1.State, Is.EqualTo(AutomationRunnerState.Paused));
            Assert.That(capturedRuntime, Is.Not.Null);
            Assert.That(capturedRuntime!.Scheduler.HasPendingWork, Is.True);
        }

        var cancelled = await service.CancelAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cancelled.Accepted, Is.True);
            Assert.That(cancelled.State, Is.EqualTo(AutomationRunnerState.Cancelled));
            Assert.That(cancelled.RunResult, Is.Not.Null);
            Assert.That(cancelled.RunResult!.Trace.IsSealed, Is.True);
            Assert.That(capturedRuntime.IsDrained, Is.True);
            Assert.That(capturedRuntime.IsInputAdmissionClosed, Is.True);
            Assert.That(capturedRuntime.Scheduler.HasPendingWork, Is.False);

            var whistleEffects = cancelled.RunResult.Trace.RecordedEffects
                .Where(e => e.Kind == AutomationEffectKind.Whistle)
                .ToArray();
            Assert.That(whistleEffects.Select(w => w.IsOn), Is.EqualTo(new bool?[] { true, false }));

            // Delayed second workflow action and future input must not execute after cancellation.
            Assert.That(cancelled.RunResult.Trace.RecordedEffects.Any(e => e.ActionName == "DelayedSecond"), Is.False);
            Assert.That(cancelled.RunResult.FinalState.Counters.Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
        }

        // Zero post-completion inputs or trace mutations allowed.
        var countBeforeLateInput = cancelled.RunResult!.Trace.Entries.Count;
        capturedRuntime.DeliverInput(new FeedbackSyntheticInput { AtTicks = 0, Order = 99, InPort = 1, IsActive = true });
        Assert.That(capturedRuntime.SnapshotTrace().Entries, Has.Count.EqualTo(countBeforeLateInput));
    }

    [Test]
    public static async Task Cancel_WhileWhistleStillWaitingOnInitialDelay_DoesNotEmitSpuriousFunctionOff()
    {
        var (project, scenario) = CreateWhistleAndDelayedWorkflowScenario(whistleDelayMs: 400, whistleDurationMs: 500);
        var service = new AutomationTestbenchService();

        var step1 = await service.SingleStepAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        }).ConfigureAwait(false);
        Assert.That(step1.State, Is.EqualTo(AutomationRunnerState.Paused));

        var cancelled = await service.CancelAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cancelled.State, Is.EqualTo(AutomationRunnerState.Cancelled));
            Assert.That(cancelled.RunResult!.Trace.RecordedEffects.Where(e => e.Kind == AutomationEffectKind.Whistle), Is.Empty);
        }
    }

    [Test]
    public static async Task FailedDrain_FromSchedulerCleanupOrDrainParticipant_RetainsOwnershipAndBlocksReplacement()
    {
        // Natural scheduler fault inside cleanup during CancelAndDrainAsync.
        var clock = new VirtualAutomationClock();
        var scheduler = new DeterministicAutomationWorkScheduler(clock);
        scheduler.StartOwned("failing-cleanup", Guid.NewGuid(), async (_, ct) =>
        {
            try
            {
                await scheduler.DelayAsync(TimeSpan.FromSeconds(5), ct);
            }
            catch (OperationCanceledException)
            {
                throw new InvalidOperationException("Cleanup failed during drain.");
            }
        }, CancellationToken.None);
        await scheduler.DrainCurrentInstantAsync().ConfigureAwait(false);

        await Assert.ThatAsync(
            async () => await scheduler.CancelAndDrainAsync().ConfigureAwait(false),
            Throws.InvalidOperationException).ConfigureAwait(false);

        // Service-level drain failure retains ownership and blocks Play/SingleStep/Restart.
        var (project, scenario) = CreateWhistleAndDelayedWorkflowScenario(whistleDelayMs: 0, whistleDurationMs: 500);
        var service = new AutomationTestbenchService
        {
            RuntimeCreatedHook = rt => rt.RegisterDrainParticipant(() => Task.FromException(new InvalidOperationException("Simulated drain hang")))
        };

        var request = new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        };

        var step1 = await service.SingleStepAsync(request).ConfigureAwait(false);
        Assert.That(step1.State, Is.EqualTo(AutomationRunnerState.Paused));

        var failedCancel = await service.CancelAsync().ConfigureAwait(false);
        var blockedRestart = await service.RestartAsync(request).ConfigureAwait(false);
        var blockedPlay = await service.PlayAsync(request).ConfigureAwait(false);
        var blockedStep = await service.SingleStepAsync(request).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failedCancel.Accepted, Is.False);
            Assert.That(failedCancel.State, Is.EqualTo(AutomationRunnerState.TestbenchError));
            Assert.That(failedCancel.ControlErrorCode, Is.EqualTo("testbench.drain_failed"));
            Assert.That(failedCancel.RunResult!.Trace.IsSealed, Is.True);
            Assert.That(service.HasRetainedDrainFailure, Is.True);

            Assert.That(blockedRestart.Accepted, Is.False);
            Assert.That(blockedRestart.ControlErrorCode, Is.EqualTo("testbench.drain_failed"));
            Assert.That(blockedPlay.Accepted, Is.False);
            Assert.That(blockedPlay.ControlErrorCode, Is.EqualTo("testbench.drain_failed"));
            Assert.That(blockedStep.Accepted, Is.False);
            Assert.That(blockedStep.ControlErrorCode, Is.EqualTo("testbench.drain_failed"));
        }
    }

    [Test]
    public static async Task CancelAndDrainAsync_WhenJourneyManagerCancelPendingWorkThrows_MarksDrainFailureAndResolvesWaiters()
    {
        var clock = new VirtualAutomationClock();
        var scheduler = new DeterministicAutomationWorkScheduler(clock);
        var bus = new AutomationPrivateEventBus(_ => { });
        using var feedback = new SyntheticFeedbackSource(bus, clock);
        using var counters = new InPortCounterService(
            feedback,
            new AppSettings { Counter = { CountOfFeedbackPoints = 2, UseTimerFilter = false } },
            clock,
            NullLogger<InPortCounterService>.Instance,
            InPortCounterPersistence.InMemory);
        using var whistle = new LocomotiveWhistleAutomationService(
            bus,
            new RecordingLocomotiveFunctionCommandGateway(new AutomationTraceRecorder(clock), new Project(), clock),
            NullLogger<LocomotiveWhistleAutomationService>.Instance,
            clock,
            scheduler);
        var failingManager = new Mock<IJourneyManager>();
        failingManager.Setup(m => m.CancelPendingWork()).Throws(new InvalidOperationException("Manager cancel failed"));

        var runtime = new IsolatedAutomationRuntime(
            Guid.NewGuid(),
            new Project(),
            clock,
            scheduler,
            bus,
            feedback,
            counters,
            failingManager.Object,
            whistle,
            new RecordingLocomotiveFunctionCommandGateway(new AutomationTraceRecorder(clock), new Project(), clock),
            new AutomationTraceRecorder(clock));
        try
        {
            await runtime.CancelAndDrainAsync().ConfigureAwait(false);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(runtime.HasDrainFailure, Is.True);
                Assert.That(runtime.IsDrained, Is.False);
                Assert.That(runtime.SnapshotTrace().IsSealed, Is.True);
                Assert.That(runtime.GetFaultDetails().ErrorCode, Is.EqualTo("testbench.drain_failed"));
            }
        }
        finally
        {
            await runtime.DisposeAsync().ConfigureAwait(false);
        }
    }

    [Test]
    public static async Task Restart_DisposesFormerRunAndCreatesFreshCountersCheckpointsClockAndTrace()
    {
        var (project, scenario) = CreateWhistleAndDelayedWorkflowScenario(whistleDelayMs: 0, whistleDurationMs: 200);
        var runtimes = new List<IsolatedAutomationRuntime>();
        var service = new AutomationTestbenchService
        {
            RuntimeCreatedHook = rt => runtimes.Add(rt)
        };

        var request = new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = new AppSettings { Counter = { UseTimerFilter = false } }
        };

        var paused = await service.SingleStepAsync(request).ConfigureAwait(false);
        Assert.That(paused.State, Is.EqualTo(AutomationRunnerState.Paused));

        // Restart with a fresh count seed and verify former runtime drained completely before new run began.
        scenario.InitialState.CounterSeeds.Add(new AutomationCounterSeed { InPort = 1, Count = 20 });
        project.Journeys[0].EventPlan.Events[0].Count = 21;

        var restarted = await service.RestartAsync(request).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(restarted.Accepted, Is.True);
            Assert.That(restarted.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
            Assert.That(runtimes, Has.Count.EqualTo(2));
            Assert.That(runtimes[0].IsDrained, Is.True);
            Assert.That(runtimes[0].IsInputAdmissionClosed, Is.True);
            Assert.That(ReferenceEquals(runtimes[0], runtimes[1]), Is.False);
            Assert.That(restarted.RunResult!.InitialState.Counters.Single(c => c.InPort == 1).Count, Is.EqualTo(20UL));
            Assert.That(restarted.RunResult.FinalState.Counters.Single(c => c.InPort == 1).Count, Is.EqualTo(22UL));
            Assert.That(restarted.RunResult.Trace.Entries[0].Sequence, Is.EqualTo(1L));
            Assert.That(restarted.RunResult.Trace.Entries[0].TimestampUtc, Is.EqualTo(VirtualAutomationClock.EpochUtc));
        }
    }

    private static (Project Project, AutomationScenario Scenario) CreateWhistleAndDelayedWorkflowScenario(int whistleDelayMs, int whistleDurationMs)
    {
        var loco = new Locomotive { Name = "BR 101", DigitalAddress = 7 };
        var wf = new Workflow
        {
            Name = "DelayedWf",
            Actions =
            [
                new WorkflowAction { Name = "ImmediateFirst", Type = ActionType.Command, DelayAfterMs = 1000, Command = new() { BytesBase64 = "BAAQAA==" } },
                new WorkflowAction { Name = "DelayedSecond", Type = ActionType.Command, Command = new() { BytesBase64 = "BAAaAA==" } }
            ]
        };
        var journey = new Journey { Name = "Main" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = wf.Id });

        var project = new Project
        {
            Name = "DisposalProject",
            Locomotives = [loco],
            Workflows = [wf],
            Journeys = [journey],
            LocomotiveWhistleRules =
            [
                new LocomotiveWhistleRule
                {
                    LocomotiveId = loco.Id,
                    InPort = 1,
                    FunctionIndex = 2,
                    DelayMilliseconds = whistleDelayMs,
                    ActiveDurationMilliseconds = whistleDurationMs,
                    Enabled = true
                }
            ]
        };

        var scenario = new AutomationScenario { Name = "DisposalScenario", PlaybackSpeed = 10_000.0 };
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = TimeSpan.FromMilliseconds(2000).Ticks, Order = 0, InPort = 1, IsActive = true });
        return (project, scenario);
    }
}
