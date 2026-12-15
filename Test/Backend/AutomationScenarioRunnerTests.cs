// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Service.AutomationTestbench;
using Moba.Common.Configuration;
using Moba.Domain;
using Moba.Domain.Enum;

[TestFixture]
internal static class AutomationScenarioRunnerTests
{
    private static readonly string[] ExpectedFirstAction = ["First"];
    private static readonly string[] ExpectedTwoActions = ["First", "Second"];
    private static readonly string[] ExpectedThreeActions = ["First", "Second", "Third"];

    [Test]
    public static async Task Play_InvalidScenario_TransitionsThroughValidatingToInvalidScenarioWithoutEffects()
    {
        var project = new Project { Name = "InvalidTest" };
        var scenario = new AutomationScenario { Name = "   " };
        var service = new AutomationTestbenchService();
        var transitions = new List<(AutomationRunnerState From, AutomationRunnerState To)>();
        service.StateChanged += (_, e) => transitions.Add((e.PreviousState, e.CurrentState));

        var result = await service.PlayAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Accepted, Is.True);
            Assert.That(result.State, Is.EqualTo(AutomationRunnerState.InvalidScenario));
            Assert.That(result.RunResult, Is.Not.Null);
            Assert.That(result.RunResult!.Status, Is.EqualTo(AutomationRunStatus.InvalidScenario));
            Assert.That(result.RunResult.ValidationIssues, Is.Not.Empty);
            Assert.That(result.RunResult.Trace.Entries, Is.Empty);
            Assert.That(transitions, Is.EqualTo(new[]
            {
                (AutomationRunnerState.Idle, AutomationRunnerState.Validating),
                (AutomationRunnerState.Validating, AutomationRunnerState.InvalidScenario)
            }));
        }

        // Recoverable from InvalidScenario: a subsequent valid Play succeeds.
        var (validProject, validScenario) = CreateTimedScenario(delayAfterMs: 0, secondInputDelayMs: 0);
        var validResult = await service.PlayAsync(new AutomationRunRequest
        {
            Project = validProject,
            Scenario = validScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        }).ConfigureAwait(false);

        Assert.That(validResult.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
    }

    [Test]
    public static async Task InvalidControls_FromIdlePausedRunningAndTerminal_PreserveStateAndReturnRecoverableError()
    {
        var (project, scenario) = CreateTimedScenario(delayAfterMs: 0, secondInputDelayMs: 5000);
        var waitEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pacer = new AutomationPlaybackPacer(async (delay, ct) =>
        {
            waitEntered.TrySetResult();
            await Task.Delay(delay, ct).ConfigureAwait(false);
        });
        var service = new AutomationTestbenchService(new AutomationScenarioValidator(), pacer);

        // Idle invalid controls.
        var pauseFromIdle = await service.PauseAsync().ConfigureAwait(false);
        var cancelFromIdle = await service.CancelAsync().ConfigureAwait(false);
        var resumeFromIdle = await service.PlayAsync().ConfigureAwait(false);
        var stepFromIdle = await service.SingleStepAsync().ConfigureAwait(false);
        var badSpeedZero = service.SetPlaybackSpeed(0.0);
        var badSpeedNeg = service.SetPlaybackSpeed(-2.5);
        var badSpeedNaN = service.SetPlaybackSpeed(double.NaN);
        var badSpeedInf = service.SetPlaybackSpeed(double.PositiveInfinity);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(pauseFromIdle.Accepted, Is.False);
            Assert.That(cancelFromIdle.Accepted, Is.False);
            Assert.That(resumeFromIdle.Accepted, Is.False);
            Assert.That(stepFromIdle.Accepted, Is.False);
            Assert.That(badSpeedZero.Accepted, Is.False);
            Assert.That(badSpeedNeg.Accepted, Is.False);
            Assert.That(badSpeedNaN.Accepted, Is.False);
            Assert.That(badSpeedInf.Accepted, Is.False);
            Assert.That(service.State, Is.EqualTo(AutomationRunnerState.Idle));
            Assert.That(service.CurrentPlaybackSpeed, Is.EqualTo(1.0));
        }

        // Start Running and verify Running invalid controls without holding admission across the pacer wait.
        var request = new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        };
        var playTask = service.PlayAsync(request);
        await waitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        var playWhileRunning = await service.PlayAsync(request).ConfigureAwait(false);
        var resumeWhileRunning = await service.PlayAsync().ConfigureAwait(false);
        var stepWhileRunning = await service.SingleStepAsync(request).ConfigureAwait(false);
        var stepNoArgWhileRunning = await service.SingleStepAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(service.State, Is.EqualTo(AutomationRunnerState.Running));
            Assert.That(playWhileRunning.Accepted, Is.False);
            Assert.That(resumeWhileRunning.Accepted, Is.False);
            Assert.That(stepWhileRunning.Accepted, Is.False);
            Assert.That(stepNoArgWhileRunning.Accepted, Is.False);
        }

        // Pause and verify Paused invalid controls.
        var pauseResult = await service.PauseAsync().ConfigureAwait(false);
        var playAfterPause = await playTask.ConfigureAwait(false);
        var pauseWhilePaused = await service.PauseAsync().ConfigureAwait(false);
        var otherScenario = new AutomationScenario { Name = "Different" };
        var playOtherWhilePaused = await service.PlayAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = otherScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(pauseResult.Accepted, Is.True);
            Assert.That(pauseResult.State, Is.EqualTo(AutomationRunnerState.Paused));
            Assert.That(playAfterPause.State, Is.EqualTo(AutomationRunnerState.Paused));
            Assert.That(pauseWhilePaused.Accepted, Is.False);
            Assert.That(playOtherWhilePaused.Accepted, Is.False);
            Assert.That(service.State, Is.EqualTo(AutomationRunnerState.Paused));
        }

        var cancelled = await service.CancelAsync().ConfigureAwait(false);
        var pauseAfterCancel = await service.PauseAsync().ConfigureAwait(false);
        var cancelAfterCancel = await service.CancelAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cancelled.Accepted, Is.True);
            Assert.That(cancelled.State, Is.EqualTo(AutomationRunnerState.Cancelled));
            Assert.That(pauseAfterCancel.Accepted, Is.False);
            Assert.That(cancelAfterCancel.Accepted, Is.False);
            Assert.That(service.State, Is.EqualTo(AutomationRunnerState.Cancelled));
        }
    }

    [Test]
    public static async Task Pause_InterruptsPlaybackWaitQuickly_WithoutAdvancingVirtualTimeOrFutureEffects()
    {
        var (project, scenario) = CreateTimedScenario(delayAfterMs: 0, secondInputDelayMs: 30_000);
        var waitEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pacer = new AutomationPlaybackPacer(async (delay, ct) =>
        {
            waitEntered.TrySetResult();
            await Task.Delay(delay, ct).ConfigureAwait(false);
        });
        var service = new AutomationTestbenchService(new AutomationScenarioValidator(), pacer);
        var request = new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        };

        var playTask = service.PlayAsync(request);
        await waitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        var startedPauseAt = DateTimeOffset.UtcNow;
        var pauseResult = await service.PauseAsync().ConfigureAwait(false);
        var pauseElapsed = DateTimeOffset.UtcNow - startedPauseAt;
        var epochResult = await playTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(pauseElapsed, Is.LessThan(TimeSpan.FromSeconds(2)), "Pause must interrupt playback pacing instead of waiting 30s.");
            Assert.That(pauseResult.State, Is.EqualTo(AutomationRunnerState.Paused));
            Assert.That(epochResult.State, Is.EqualTo(AutomationRunnerState.Paused));
            Assert.That(service.CurrentVirtualTicks, Is.Zero);
            Assert.That(service.SnapshotCurrentState().Counters.Single(c => c.InPort == 1).Count, Is.EqualTo(1UL));
            Assert.That(service.SnapshotCurrentTrace().RecordedEffects, Has.Count.EqualTo(1));
        }

        // Speed up for resume and complete the remaining input cleanly.
        Assert.That(service.SetPlaybackSpeed(1_000_000.0).Accepted, Is.True);
        var resumed = await service.PlayAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(resumed.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
            Assert.That(resumed.RunResult!.FinalState.Counters.Single(c => c.InPort == 1).Count, Is.EqualTo(2UL));
            Assert.That(resumed.RunResult.Trace.RecordedEffects, Has.Count.EqualTo(2));
        }
    }

    [Test]
    public static async Task SingleStep_AdvancesOneVirtualInstantAtATime_AndReachesTerminalOnLastInstant()
    {
        var workflow1 = new Workflow
        {
            Name = "DelayedTwoStep",
            Actions =
            [
                new WorkflowAction { Name = "First", Type = ActionType.Command, DelayAfterMs = 100, Command = new() { BytesBase64 = "BAAQAA==" } },
                new WorkflowAction { Name = "Second", Type = ActionType.Command, Command = new() { BytesBase64 = "BAAaAA==" } }
            ]
        };
        var workflow2 = new Workflow
        {
            Name = "ThirdStep",
            Actions = [new WorkflowAction { Name = "Third", Type = ActionType.Command, Command = new() { BytesBase64 = "BAAwAA==" } }]
        };
        var journey = new Journey { Name = "Main" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = workflow1.Id });
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 2, Enabled = true, WorkflowId = workflow2.Id });
        var project = new Project { Workflows = [workflow1, workflow2], Journeys = [journey] };

        var scenario = new AutomationScenario { Name = "StepScenario" };
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = TimeSpan.FromMilliseconds(250).Ticks, Order = 0, InPort = 1, IsActive = true });

        var service = new AutomationTestbenchService();
        var request = new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        };

        // Step 1: processes t=0 (input 1 + First action) and pauses before t=100ms.
        var step1 = await service.SingleStepAsync(request).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(step1.Accepted, Is.True);
            Assert.That(step1.State, Is.EqualTo(AutomationRunnerState.Paused));
            Assert.That(service.CurrentVirtualTicks, Is.Zero);
            Assert.That(service.SnapshotCurrentTrace().RecordedEffects.Select(e => e.ActionName), Is.EqualTo(ExpectedFirstAction));
        }

        // Step 2: advances to t=100ms (Second action) and pauses before t=250ms.
        var step2 = await service.SingleStepAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(step2.Accepted, Is.True);
            Assert.That(step2.State, Is.EqualTo(AutomationRunnerState.Paused));
            Assert.That(service.CurrentVirtualTicks, Is.EqualTo(TimeSpan.FromMilliseconds(100).Ticks));
            Assert.That(service.SnapshotCurrentTrace().RecordedEffects.Select(e => e.ActionName), Is.EqualTo(ExpectedTwoActions));
        }

        // Step 3: advances to t=250ms (input 2 + Third action) and finishes terminally.
        var step3 = await service.SingleStepAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(step3.Accepted, Is.True);
            Assert.That(step3.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
            Assert.That(step3.RunResult, Is.Not.Null);
            Assert.That(step3.RunResult!.Trace.IsSealed, Is.True);
            Assert.That(step3.RunResult.Trace.RecordedEffects.Select(e => e.ActionName), Is.EqualTo(ExpectedThreeActions));
        }
    }

    [Test]
    public static async Task Cancel_DuringValidatingAndRunning_RepeatedCancelJoinsOneDrain()
    {
        // Cancel during Validating via StateChanged handler.
        var (validProject, validScenario) = CreateTimedScenario(delayAfterMs: 0, secondInputDelayMs: 5000);
        var service = new AutomationTestbenchService();
        Task<AutomationControlResult>? cancelDuringValidating = null;
        var transitions = new List<AutomationRunnerState>();
        service.StateChanged += (_, e) =>
        {
            transitions.Add(e.CurrentState);
            if (e.CurrentState == AutomationRunnerState.Validating && cancelDuringValidating is null)
            {
                cancelDuringValidating = service.CancelAsync();
            }
        };

        var playOutcome = await service.PlayAsync(new AutomationRunRequest
        {
            Project = validProject,
            Scenario = validScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        }).ConfigureAwait(false);
        var cancelOutcome = await cancelDuringValidating!.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(playOutcome.State, Is.EqualTo(AutomationRunnerState.Cancelled));
            Assert.That(cancelOutcome.State, Is.EqualTo(AutomationRunnerState.Cancelled));
            Assert.That(playOutcome.RunResult!.Trace.Entries, Is.Empty);
            Assert.That(transitions, Is.EqualTo(new[]
            {
                AutomationRunnerState.Validating,
                AutomationRunnerState.Cancelling,
                AutomationRunnerState.Cancelled
            }));
        }

        // Repeated concurrent Cancel while Running holds drain open so both Cancel calls truly overlap.
        var waitEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pacer = new AutomationPlaybackPacer(async (delay, ct) =>
        {
            waitEntered.TrySetResult();
            await Task.Delay(delay, ct).ConfigureAwait(false);
        });
        var runningService = new AutomationTestbenchService(new AutomationScenarioValidator(), pacer);
        var drainEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drainReleaseGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var drainCount = 0;
        runningService.RuntimeCreatedHook = rt => rt.RegisterDrainParticipant(async () =>
        {
            Interlocked.Increment(ref drainCount);
            drainEntered.TrySetResult();
            await drainReleaseGate.Task.ConfigureAwait(false);
        });

        var runningPlayTask = runningService.PlayAsync(new AutomationRunRequest
        {
            Project = validProject,
            Scenario = validScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        });
        await waitEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        var cancel1 = runningService.CancelAsync();
        await drainEntered.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        var cancel2 = runningService.CancelAsync();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(runningService.State, Is.EqualTo(AutomationRunnerState.Cancelling));
            Assert.That(cancel1.IsCompleted, Is.False);
            Assert.That(cancel2.IsCompleted, Is.False);
        }

        drainReleaseGate.TrySetResult();
        var results = await Task.WhenAll(cancel1, cancel2, runningPlayTask).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(drainCount, Is.EqualTo(1));
            Assert.That(results.All(r => r.State == AutomationRunnerState.Cancelled), Is.True);
            Assert.That(results[0].RunResult!.Trace.IsSealed, Is.True);
        }
    }

    [Test]
    public static async Task SingleStep_ResumedDirectlyInsidePausedNotification_CompletesBothWaitersCleanly()
    {
        var (project, scenario) = CreateTimedScenario(delayAfterMs: 100, secondInputDelayMs: 250);
        var service = new AutomationTestbenchService();
        Task<AutomationControlResult>? resumedFromNotification = null;
        var stepNotifications = 0;
        service.StateChanged += (_, e) =>
        {
            if (e.CurrentState == AutomationRunnerState.Paused && Interlocked.Increment(ref stepNotifications) == 1)
            {
                resumedFromNotification = service.SingleStepAsync();
            }
        };

        var step1 = await service.SingleStepAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        }).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        Assert.That(resumedFromNotification, Is.Not.Null);
        var step2 = await resumedFromNotification!.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(step1.Accepted, Is.True);
            Assert.That(step1.State, Is.EqualTo(AutomationRunnerState.Paused));
            Assert.That(step2.Accepted, Is.True);
            Assert.That(step2.State, Is.EqualTo(AutomationRunnerState.Paused));
            Assert.That(service.CurrentVirtualTicks, Is.EqualTo(TimeSpan.FromMilliseconds(100).Ticks));
        }

        await service.CancelAsync().ConfigureAwait(false);
    }

    [Test]
    public static async Task PlaybackPacer_OversizedScaledDelay_ChunksWithoutOverflowAndInterruptsOnCancel()
    {
        var pacer = new AutomationPlaybackPacer();
        pacer.SetSpeed(0.001);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));

        await Assert.ThatAsync(
            async () => await pacer.WaitForVirtualDeltaAsync(TimeSpan.FromDays(60), cts.Token).ConfigureAwait(false),
            Throws.InstanceOf<OperationCanceledException>()).ConfigureAwait(false);
    }

    [Test]
    public static async Task TerminalCategoriesAndRestart_DistinguishFailuresAndResetState()
    {
        // ExecutionFailed (missing command bytes in shared action execution).
        var failingWorkflow = new Workflow
        {
            Name = "Failing",
            Actions = [new WorkflowAction { Name = "BadCmd", Type = ActionType.Command, Command = null }]
        };
        var journey = new Journey { Name = "Main" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = failingWorkflow.Id });
        var failProject = new Project { Workflows = [failingWorkflow], Journeys = [journey] };
        var failScenario = new AutomationScenario { Name = "FailRun" };
        failScenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        failScenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });

        var service = new AutomationTestbenchService();
        var failControl = await service.PlayAsync(new AutomationRunRequest
        {
            Project = failProject,
            Scenario = failScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failControl.State, Is.EqualTo(AutomationRunnerState.ExecutionFailed));
            Assert.That(failControl.RunResult!.Status, Is.EqualTo(AutomationRunStatus.ExecutionFailed));
            Assert.That(failControl.RunResult.FailedWorkflowId, Is.EqualTo(failingWorkflow.Id));
            Assert.That(failControl.RunResult.ErrorCode, Is.EqualTo("execution.workflow_validation_failed"));
        }

        // TestbenchError (trace capacity overflow).
        var (goodProject, goodScenario) = CreateTimedScenario(delayAfterMs: 0, secondInputDelayMs: 0);
        var overflowControl = await service.PlayAsync(new AutomationRunRequest
        {
            Project = goodProject,
            Scenario = goodScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings(),
            MaxTraceEntries = 1
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(overflowControl.State, Is.EqualTo(AutomationRunnerState.TestbenchError));
            Assert.That(overflowControl.RunResult!.Status, Is.EqualTo(AutomationRunStatus.TestbenchError));
            Assert.That(overflowControl.RunResult.Trace.Entries, Has.Count.EqualTo(1));
        }

        // Restart from terminal state with updated definitions and fresh seed.
        goodScenario.InitialState.CounterSeeds.Add(new AutomationCounterSeed { InPort = 1, Count = 5 });
        goodProject.Journeys[0].EventPlan.Events[0].Count = 6;

        var restarted = await service.RestartAsync(new AutomationRunRequest
        {
            Project = goodProject,
            Scenario = goodScenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(restarted.Accepted, Is.True);
            Assert.That(restarted.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
            Assert.That(restarted.RunResult!.InitialState.Counters.Single(c => c.InPort == 1).Count, Is.EqualTo(5UL));
            Assert.That(restarted.RunResult.FinalState.Counters.Single(c => c.InPort == 1).Count, Is.EqualTo(7UL));
            Assert.That(restarted.RunResult.Trace.RecordedEffects, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public static async Task PlayAsync_WhenRuntimeFactoryThrows_PublishesTestbenchErrorAndAllowsRecovery()
    {
        var (project, scenario) = CreateTimedScenario(delayAfterMs: 0, secondInputDelayMs: 0);
        var service = new AutomationTestbenchService
        {
            RuntimeFactoryHook = (_, _, _, _) => throw new InvalidOperationException("Simulated runtime factory failure")
        };

        var failed = await service.PlayAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failed.Accepted, Is.False);
            Assert.That(failed.State, Is.EqualTo(AutomationRunnerState.TestbenchError));
            Assert.That(failed.RunResult?.Status, Is.EqualTo(AutomationRunStatus.TestbenchError));
            Assert.That(failed.RunResult?.ErrorCode, Is.EqualTo("testbench.initialization_error"));
            Assert.That(service.State, Is.EqualTo(AutomationRunnerState.TestbenchError));
        }

        service.RuntimeFactoryHook = null;
        var recovered = await service.PlayAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(recovered.Accepted, Is.True);
            Assert.That(recovered.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
        }
    }

    [Test]
    public static async Task CancelAsync_WhenStateChangedSubscriberThrows_StillCompletesCancellationAndAllowsNextRun()
    {
        var pacerDelayStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowWaitToFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pacer = new AutomationPlaybackPacer(async (_, ct) =>
        {
            pacerDelayStarted.TrySetResult();
            await allowWaitToFinish.Task.WaitAsync(ct).ConfigureAwait(false);
        });
        var service = new AutomationTestbenchService(new AutomationScenarioValidator(), pacer);
        var (project, scenario) = CreateTimedScenario(delayAfterMs: 0, secondInputDelayMs: 500);

        var throwCount = 0;
        service.StateChanged += (_, args) =>
        {
            if (args.CurrentState == AutomationRunnerState.Cancelling && Interlocked.Increment(ref throwCount) == 1)
            {
                throw new InvalidOperationException("Subscriber failure during Cancelling notification");
            }
        };

        var playTask = service.PlayAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        });
        await pacerDelayStarted.Task.ConfigureAwait(false);

        Assert.Throws<InvalidOperationException>(() => service.CancelAsync());
        var playOutcome = await playTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(playOutcome.State, Is.EqualTo(AutomationRunnerState.Cancelled));
            Assert.That(service.State, Is.EqualTo(AutomationRunnerState.Cancelled));
        }

        allowWaitToFinish.TrySetResult();
        var nextRun = await service.PlayAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        }).ConfigureAwait(false);
        Assert.That(nextRun.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
    }

    [Test]
    public static async Task EnterPausedAndWaitAsync_PublishesPausedNotificationStrictlyBeforeResumedRunning()
    {
        var (project, scenario) = CreateTimedScenario(delayAfterMs: 100, secondInputDelayMs: 500);
        var service = new AutomationTestbenchService();
        var observedStates = new List<AutomationRunnerState>();
        service.StateChanged += (_, args) => observedStates.Add(args.CurrentState);

        var stepOutcome = await service.SingleStepAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        }).ConfigureAwait(false);

        Assert.That(stepOutcome.State, Is.EqualTo(AutomationRunnerState.Paused));

        var resumedOutcome = await service.PlayAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(resumedOutcome.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
            Assert.That(observedStates, Is.EqualTo(ExpectedStepResumeOrder));
        }
    }

    private static readonly AutomationRunnerState[] ExpectedStepResumeOrder =
    [
        AutomationRunnerState.Validating,
        AutomationRunnerState.Running,
        AutomationRunnerState.Paused,
        AutomationRunnerState.Running,
        AutomationRunnerState.CompletedWithoutExpectations
    ];

    [Test]
    public static async Task PlayAsync_CancelledTokenFromCompletedRun_DoesNotCancelReplacementRun()
    {
        var (project, scenario1) = CreateTimedScenario(delayAfterMs: 0, secondInputDelayMs: 0);
        var journeyId = project.Journeys[0].Id;
        var scenario2 = new AutomationScenario { Name = "ReplacementScenario" };
        scenario2.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journeyId, IsActive = true });
        scenario2.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario2.Inputs.Add(new FeedbackSyntheticInput
        {
            AtTicks = TimeSpan.FromMilliseconds(100).Ticks,
            Order = 0,
            InPort = 1,
            IsActive = true
        });
        var replacementStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReplacement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runCount = 0;

        var pacer = new AutomationPlaybackPacer(async (_, ct) =>
        {
            replacementStarted.TrySetResult();
            await releaseReplacement.Task.WaitAsync(ct).ConfigureAwait(false);
        });
        var service = new AutomationTestbenchService(new AutomationScenarioValidator(), pacer);
        using var cts1 = new CancellationTokenSource();
        Task<AutomationControlResult>? replacementTask = null;

        service.StateChanged += (_, args) =>
        {
            if (args.CurrentState == AutomationRunnerState.CompletedWithoutExpectations && Interlocked.Increment(ref runCount) == 1)
            {
                replacementTask = service.PlayAsync(new AutomationRunRequest
                {
                    Project = project,
                    Scenario = scenario2,
                    ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
                    BaseSettings = NoFilterSettings()
                });
                // Cancel Run 1's token before Run 1's AwaitWithCancellationAsync disposes its registration.
                cts1.Cancel();
            }
        };

        var firstResult = await service.PlayAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario1,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        }, cts1.Token).ConfigureAwait(false);

        Assert.That(firstResult.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
        await replacementStarted.Task.ConfigureAwait(false);

        releaseReplacement.TrySetResult();
        var secondResult = await replacementTask!.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(secondResult.Accepted, Is.True);
            Assert.That(secondResult.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
            Assert.That(secondResult.RunResult?.Status, Is.EqualTo(AutomationRunStatus.CompletedWithoutExpectations));
        }
    }

    [Test]
    public static async Task CancelAsync_AfterNonCancelledFinalizationCutoff_RejectsInsteadOfReturningAcceptedSuccess()
    {
        var (project, scenario) = CreateTimedScenario(delayAfterMs: 0, secondInputDelayMs: 0);
        var enteredFinalDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFinalDisposal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var service = new AutomationTestbenchService
        {
            RuntimeCreatedHook = runtime => runtime.RegisterDrainParticipant(async () =>
            {
                enteredFinalDisposal.TrySetResult();
                await releaseFinalDisposal.Task.ConfigureAwait(false);
            })
        };

        var playTask = service.PlayAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            BaseSettings = NoFilterSettings()
        });
        await enteredFinalDisposal.Task.ConfigureAwait(false);

        var lateCancel = await service.CancelAsync().ConfigureAwait(false);
        releaseFinalDisposal.TrySetResult();
        var playOutcome = await playTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(lateCancel.Accepted, Is.False);
            Assert.That(lateCancel.ControlErrorCode, Is.EqualTo("control.invalid_transition"));
            Assert.That(playOutcome.Accepted, Is.True);
            Assert.That(playOutcome.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
        }
    }

    private static AppSettings NoFilterSettings() =>
        new() { Counter = { UseTimerFilter = false } };

    private static (Project Project, AutomationScenario Scenario) CreateTimedScenario(int delayAfterMs, int secondInputDelayMs)
    {
        var wf1 = new Workflow
        {
            Name = "Wf1",
            Actions = [new WorkflowAction { Name = "Act1", Type = ActionType.Command, DelayAfterMs = delayAfterMs, Command = new() { BytesBase64 = "BAAQAA==" } }]
        };
        var wf2 = new Workflow
        {
            Name = "Wf2",
            Actions = [new WorkflowAction { Name = "Act2", Type = ActionType.Command, Command = new() { BytesBase64 = "BAAaAA==" } }]
        };

        var journey = new Journey { Name = "Loop" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = wf1.Id });
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 2, Enabled = true, WorkflowId = wf2.Id });

        var project = new Project
        {
            Name = "RunnerProject",
            Workflows = [wf1, wf2],
            Journeys = [journey]
        };

        var scenario = new AutomationScenario { Name = "RunnerScenario" };
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState { JourneyId = journey.Id, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput
        {
            AtTicks = TimeSpan.FromMilliseconds(secondInputDelayMs).Ticks,
            Order = secondInputDelayMs == 0 ? 1 : 0,
            InPort = 1,
            IsActive = true
        });
        return (project, scenario);
    }
}
