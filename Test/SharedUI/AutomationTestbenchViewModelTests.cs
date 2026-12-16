// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Interface;
using Moba.Backend.Service.AutomationTestbench;
using Moba.Domain;
using Moba.Domain.Enum;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Moba.SharedUI.ViewModel;
using Moba.Test.Helpers;

using Moq;

using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;

[TestFixture]
internal static class AutomationTestbenchViewModelTests
{
    [Test]
    public static void PersistentEnglishLabels_AreExposedForIsolatedRunAndSyntheticInput()
    {
        var (vm, _, _, _) = CreateViewModel(CreateValidScenarioProject(out _));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.IsolatedRunBannerText, Is.EqualTo("Isolated test run"));
            Assert.That(vm.SyntheticInputBannerText, Is.EqualTo("Synthetic input"));
            Assert.That(vm.IsActivated, Is.False);
        }
    }

    [Test]
    public static async Task EditLocking_LocksDuringValidatingRunningPausedAndCancelling_AndUnlocksOnTerminal()
    {
        var project = CreateLongScenarioProject(out var scenario);
        var (vm, _, _, session) = CreateViewModel(project, out var io);
        session.CurrentSolutionPath = "testbench-lock.json";
        vm.Activate();

        var seenLockedStates = new HashSet<AutomationRunnerState>();
        var pausedTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var validatingSeen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AutomationTestbenchViewModel.RunnerState))
            {
                if (vm.IsEditingLocked)
                {
                    seenLockedStates.Add(vm.RunnerState);
                }

                if (vm.RunnerState == AutomationRunnerState.Validating)
                {
                    using (Assert.EnterMultipleScope())
                    {
                        Assert.That(vm.IsEditingLocked, Is.True);
                        Assert.That(vm.CanEditScenario, Is.False);
                    }

                    validatingSeen.TrySetResult(true);
                }
                else if (vm.RunnerState == AutomationRunnerState.Paused)
                {
                    pausedTcs.TrySetResult(true);
                }
            }
        };

        var stepTask = vm.SingleStepCommand.ExecuteAsync(null);
        await pausedTcs.Task.ConfigureAwait(false);
        await stepTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Paused));
            Assert.That(vm.IsEditingLocked, Is.True);
            Assert.That(vm.CanEditScenario, Is.False);
            Assert.That(vm.CreateScenarioCommand.CanExecute(null), Is.False);
            Assert.That(vm.DuplicateSelectedScenarioCommand.CanExecute(null), Is.False);
            Assert.That(vm.DeleteSelectedScenarioCommand.CanExecute(null), Is.False);
            Assert.That(vm.TryApplyDefinitionEdit("Blocked edit", m => m.Name = "Mutated"), Is.False);
            Assert.That(vm.ControlErrorCode, Is.EqualTo("control.editing_locked"));
            Assert.That(scenario.Name, Is.EqualTo("Test Scenario"));
        }

        // Cancelling also keeps edits locked until terminal Cancelled unlocks them.
        await vm.CancelCommand.ExecuteAsync(null).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Cancelled));
            Assert.That(vm.IsEditingLocked, Is.False);
            Assert.That(vm.CanEditScenario, Is.True);
            Assert.That(seenLockedStates, Contains.Item(AutomationRunnerState.Validating));
            Assert.That(seenLockedStates, Contains.Item(AutomationRunnerState.Running));
            Assert.That(seenLockedStates, Contains.Item(AutomationRunnerState.Paused));
            Assert.That(seenLockedStates, Contains.Item(AutomationRunnerState.Cancelling));
            io.Verify(x => x.SaveAsync(It.IsAny<Solution>(), It.IsAny<string>()), Times.Never);
        }

        // Terminal state permits definition edits and saves normally.
        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.TryApplyDefinitionEdit("Rename after cancel", m => m.Name = "Corrected"), Is.True);
            Assert.That(scenario.Name, Is.EqualTo("Corrected"));
        }

        io.Verify(x => x.SaveAsync(It.IsAny<Solution>(), "testbench-lock.json"), Times.AtLeastOnce);

        await vm.DisposeAsync().ConfigureAwait(false);
    }

    [Test]
    public static async Task ControlsAndResults_DistinguishAllSevenTerminalCategories_AndPreserveStateOnInvalidControls()
    {
        var project = CreateValidScenarioProject(out var scenario);
        var (vm, testbenchService, _, session) = CreateViewModel(project, out var io);
        session.CurrentSolutionPath = "results.json";
        vm.Activate();

        // Invalid controls in Idle preserve state and report recoverable errors.
        var invalidPause = await vm.PauseAsync().ConfigureAwait(false);
        var invalidCancel = await vm.CancelAsync().ConfigureAwait(false);
        var invalidSpeed = vm.SetPlaybackSpeed(0.0);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(invalidPause.Accepted, Is.False);
            Assert.That(invalidPause.ControlErrorCode, Is.EqualTo("control.invalid_transition"));
            Assert.That(invalidCancel.Accepted, Is.False);
            Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Idle));
            Assert.That(invalidSpeed.Accepted, Is.False);
            Assert.That(invalidSpeed.ControlErrorCode, Is.EqualTo("control.invalid_speed"));
            Assert.That(vm.PlaybackSpeed, Is.EqualTo(1.0));
            Assert.That(vm.HasControlError, Is.True);
        }

        // 1. CompletedWithoutExpectations (must never say Passed)
        var noExpectationResult = await vm.PlayAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(noExpectationResult.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));
            Assert.That(vm.TerminalStatus, Is.EqualTo(AutomationRunStatus.CompletedWithoutExpectations));
            Assert.That(vm.StatusSummaryText, Does.Not.Contain("Passed"));
            Assert.That(vm.TraceEntries, Is.Not.Empty);
        }

        // 2. Passed
        var workflowId = project.Workflows.Single().Id;
        scenario.Expectations.Add(new InvocationExpectation { WorkflowId = workflowId });
        vm.SelectedScenario!.Refresh();
        var passedResult = await vm.RestartAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(passedResult.State, Is.EqualTo(AutomationRunnerState.Passed));
            Assert.That(vm.TerminalStatus, Is.EqualTo(AutomationRunStatus.Passed));
            Assert.That(vm.HasMismatch, Is.False);
            Assert.That(vm.ComparisonOutcomes, Has.Count.EqualTo(1));
        }

        // 3. Mismatch (retains FirstMismatch + all outcomes + trace)
        scenario.Expectations.Add(new StateExpectation
        {
            Scope = AutomationStateScope.Final,
            TargetKind = AutomationStateTargetKind.Counter,
            InPort = 1,
            ExpectedCount = 999
        });
        vm.SelectedScenario.Refresh();
        var mismatchResult = await vm.RestartAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(mismatchResult.State, Is.EqualTo(AutomationRunnerState.Mismatch));
            Assert.That(vm.TerminalStatus, Is.EqualTo(AutomationRunStatus.Mismatch));
            Assert.That(vm.HasMismatch, Is.True);
            Assert.That(vm.FirstMismatch!.ExpectationId, Is.EqualTo(scenario.Expectations[1].Id));
            Assert.That(vm.ComparisonOutcomes, Has.Count.EqualTo(2));
        }

        // 4. ExecutionFailed (unselected active journey triggers failing workflow at execution time)
        var originalActions = project.Workflows[0].Actions.ToList();
        var originalSelectedWorkflows = scenario.SelectedWorkflowIds.ToList();
        scenario.SelectedWorkflowIds.Clear();
        project.Workflows[0].Actions.Clear();
        project.Workflows[0].Actions.Add(new WorkflowAction { Name = "Broken", Type = ActionType.Command, Command = null });
        var execFailedResult = await vm.RestartAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(execFailedResult.State, Is.EqualTo(AutomationRunnerState.ExecutionFailed));
            Assert.That(vm.TerminalStatus, Is.EqualTo(AutomationRunStatus.ExecutionFailed));
        }

        // Restore valid action and selected workflow for remaining checks.
        project.Workflows[0].Actions.Clear();
        foreach (var a in originalActions)
        {
            project.Workflows[0].Actions.Add(a);
        }

        foreach (var wfId in originalSelectedWorkflows)
        {
            scenario.SelectedWorkflowIds.Add(wfId);
        }

        // 5. InvalidScenario (test setup mutates scenario directly without calling Refresh on Name)
        var originalName = scenario.Name;
        scenario.Name = string.Empty;
        var invalidResult = await vm.RestartAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(invalidResult.State, Is.EqualTo(AutomationRunnerState.InvalidScenario));
            Assert.That(vm.TerminalStatus, Is.EqualTo(AutomationRunStatus.InvalidScenario));
            Assert.That(vm.RunValidationIssues, Is.Not.Empty);
        }

        // 6. Cancelled (via SingleStep -> Cancel)
        scenario.Name = originalName;
        var longInput = new FeedbackSyntheticInput
        {
            AtTicks = TimeSpan.FromSeconds(10).Ticks,
            Order = 0,
            InPort = 1,
            IsActive = false
        };
        scenario.Inputs.Add(longInput);
        vm.SelectedScenario.Refresh();
        await vm.SingleStepAsync().ConfigureAwait(false);
        Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Paused));
        var cancelledResult = await vm.CancelAsync().ConfigureAwait(false);
        Assert.That(cancelledResult.State, Is.EqualTo(AutomationRunnerState.Cancelled));

        // 7. TestbenchError (via runtime factory fault hook)
        scenario.Inputs.Remove(longInput);
        vm.SelectedScenario.Refresh();
        var hookProperty = typeof(AutomationTestbenchService).GetProperty(
            "RuntimeFactoryHook",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var delegateType = hookProperty.PropertyType;
        var invokeMethod = delegateType.GetMethod("Invoke")!;
        var parameters = invokeMethod.GetParameters()
            .Select(p => System.Linq.Expressions.Expression.Parameter(p.ParameterType, p.Name))
            .ToArray();
        var throwBody = System.Linq.Expressions.Expression.Throw(
            System.Linq.Expressions.Expression.New(
                typeof(InvalidOperationException).GetConstructor([typeof(string)])!,
                System.Linq.Expressions.Expression.Constant("Simulated runtime init fault")),
            invokeMethod.ReturnType);
        hookProperty.SetValue(
            testbenchService,
            System.Linq.Expressions.Expression.Lambda(delegateType, throwBody, parameters).Compile());
        var errorResult = await vm.RestartAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(errorResult.State, Is.EqualTo(AutomationRunnerState.TestbenchError));
            Assert.That(vm.TerminalStatus, Is.EqualTo(AutomationRunStatus.TestbenchError));
            Assert.That(vm.RunErrorCode, Is.EqualTo("testbench.initialization_error"));
        }

        // Zero definition saves or history entries were ever triggered by any of those runs!
        using (Assert.EnterMultipleScope())
        {
            io.Verify(x => x.SaveAsync(It.IsAny<Solution>(), It.IsAny<string>()), Times.Never);
            Assert.That(session.History.UndoCount, Is.Zero);
            Assert.That(session.HasUnsavedChanges, Is.False);
        }

        await vm.DisposeAsync().ConfigureAwait(false);
    }

    [Test]
    public static async Task PrivateRunnerNotifications_DispatchThroughUiDispatcher_AndRejectLateCallbacksAfterJoinedDisposal()
    {
        var project = CreateLongScenarioProject(out _);
        var dispatcher = new ControllableUiDispatcher();
        var (vm, _, _, _) = CreateViewModel(project, out _, dispatcher: dispatcher);

        // Before Activate(), runner notifications are not attached.
        Assert.That(vm.IsActivated, Is.False);

        vm.Activate();
        Assert.That(vm.IsActivated, Is.True);

        // Start single step: runner publishes Validating -> Running -> Paused via dispatcher.
        var stepTask = vm.SingleStepAsync();
        await WaitUntilAsync(() => dispatcher.QueuedCount >= 3).ConfigureAwait(false);
        await stepTask.ConfigureAwait(false);

        // Before flushing dispatcher, queued notifications have not mutated UI-bound VM state.
        Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Idle));

        dispatcher.FlushAll();
        Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Paused));

        // Queue another step notification (Paused -> Running -> CompletedWithoutExpectations),
        // then perform joined DeactivateAsync() BEFORE flushing!
        var resumeTask = vm.PlayAsync();
        await resumeTask.ConfigureAwait(false);

        var queuedBeforeDeactivate = dispatcher.QueuedCount;
        Assert.That(queuedBeforeDeactivate, Is.GreaterThan(0));

        // Joined disposal completes, detaches subscription, and bumps notification generation.
        var deactivateResult = await vm.DeactivateAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(deactivateResult.Accepted, Is.True);
            Assert.That(vm.IsActivated, Is.False);
        }

        // Flushing stale callbacks queued before joined disposal must NOT mutate VM state.
        dispatcher.FlushAll();
        Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Paused), "Late callbacks from prior generation must be suppressed after joined disposal.");

        await vm.DisposeAsync().ConfigureAwait(false);
    }

    [Test]
    public static async Task DefinitionEdits_SaveNormally_WhileRunningAndTraceUpdatesTriggerZeroSaves()
    {
        var project = CreateValidScenarioProject(out var scenario);
        var (vm, _, dialog, session) = CreateViewModel(project, out var io);
        session.CurrentSolutionPath = "vm-saves.json";
        vm.Activate();

        // 1. Definition edits save normally.
        await vm.CreateScenarioCommand.ExecuteAsync(null).ConfigureAwait(false);
        await vm.DuplicateSelectedScenarioCommand.ExecuteAsync(null).ConfigureAwait(false);
        vm.SelectedScenario!.Name = "Edited Name";
        dialog.Setup(d => d.ShowConfirmationAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool>()))
            .ReturnsAsync(true);
        await vm.DeleteSelectedScenarioCommand.ExecuteAsync(null).ConfigureAwait(false);

        await WaitUntilAsync(() => io.Invocations.Count(i => i.Method.Name == nameof(ISolutionIoService.SaveAsync)) >= 4).ConfigureAwait(false);
        var savesAfterEdits = io.Invocations.Count(i => i.Method.Name == nameof(ISolutionIoService.SaveAsync));
        var historyCountAfterEdits = session.History.UndoCount;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(savesAfterEdits, Is.GreaterThanOrEqualTo(4));
            Assert.That(historyCountAfterEdits, Is.GreaterThanOrEqualTo(4));
        }

        // 2. Running the scenario (including frequent notifications, speed changes while paused, and trace projection) causes ZERO saves.
        io.Invocations.Clear();
        vm.SelectedScenario = session.SelectedProject!.AutomationScenarios.First(s => s.Model == scenario);
        var runResult = await vm.PlayAsync().ConfigureAwait(false);
        Assert.That(runResult.State, Is.EqualTo(AutomationRunnerState.CompletedWithoutExpectations));

        var savesDuringRun = io.Invocations.Count(i => i.Method.Name == nameof(ISolutionIoService.SaveAsync));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(savesDuringRun, Is.Zero);
            Assert.That(session.History.UndoCount, Is.EqualTo(historyCountAfterEdits));
        }

        await vm.DisposeAsync().ConfigureAwait(false);
    }

    [Test]
    public static async Task DirectWrapperSettersAndEditingMethods_RespectRunLockBeforeDispatcherFlush_AndEnforceUniqueNames()
    {
        var project = CreateLongScenarioProject(out var scenario);
        var sibling = new AutomationScenario { Name = "Scenario B" };
        project.AutomationScenarios.Add(sibling);

        var dispatcher = new ControllableUiDispatcher();
        var (vm, _, _, session) = CreateViewModel(project, out var io, dispatcher);
        session.CurrentSolutionPath = "lock-before-flush.json";
        vm.Activate();

        // Start single step without flushing dispatcher: VM RunnerState is still Idle,
        // while service has already transitioned through Validating/Running/Paused.
        var stepTask = vm.SingleStepAsync();
        await stepTask.ConfigureAwait(false);
        await WaitUntilAsync(() => dispatcher.QueuedCount > 0).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Idle), "Dispatcher has not flushed yet.");
            Assert.That(vm.IsEditingLocked, Is.True, "Service run state must still lock editing before UI dispatch catches up.");
            Assert.That(vm.CreateScenarioCommand.CanExecute(null), Is.False);
            Assert.That(vm.TryRenameSelectedScenario("Bypass"), Is.False);
            Assert.That(vm.ControlErrorCode, Is.EqualTo("control.editing_locked"));
            Assert.That(vm.TrySetCounterSeed(2, 5), Is.False);
            Assert.That(vm.TrySetJourneySelected(project.Journeys[0].Id, false), Is.False);
            Assert.That(vm.TryApplyDefinitionEdit("Blocked", m => m.Name = "Bypass"), Is.False);
        }

        // Direct wrapper setters must also honor the run lock and cause zero saves.
        vm.SelectedScenario!.Name = "Direct Bypass";
        Assert.That(vm.ControlErrorCode, Is.EqualTo("control.editing_locked"));
        vm.SelectedScenario.PlaybackSpeed = 4.0;
        Assert.That(vm.ControlErrorCode, Is.EqualTo("control.editing_locked"));
        vm.SelectedScenario.InitialState = new AutomationInitialState();
        await Task.Delay(30).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.ControlErrorCode, Is.EqualTo("control.editing_locked"));
            Assert.That(scenario.Name, Is.EqualTo("Test Scenario"));
            Assert.That(scenario.PlaybackSpeed, Is.EqualTo(1.0));
            io.Verify(x => x.SaveAsync(It.IsAny<Solution>(), It.IsAny<string>()), Times.Never);
        }

        // Flush dispatcher and cancel cleanly to unlock editing.
        dispatcher.FlushAll();
        Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Paused));
        var cancelled = await vm.CancelAsync().ConfigureAwait(false);
        dispatcher.FlushAll();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(cancelled.State, Is.EqualTo(AutomationRunnerState.Cancelled));
            Assert.That(vm.IsEditingLocked, Is.False);
        }

        // Unique trimmed name enforcement on direct setter (no model mutation, no save).
        vm.SelectedScenario.Name = "  scenario b ";
        Assert.That(vm.ControlErrorCode, Is.EqualTo("scenario.duplicate_name"));
        vm.SelectedScenario.Name = "   ";
        Assert.That(vm.ControlErrorCode, Is.EqualTo("scenario.invalid_name"));
        await Task.Delay(30).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(scenario.Name, Is.EqualTo("Test Scenario"));
            io.Verify(x => x.SaveAsync(It.IsAny<Solution>(), It.IsAny<string>()), Times.Never);
        }

        // Unlocked unique rename succeeds and saves normally.
        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm.TryRenameSelectedScenario("  Scenario A Renamed "), Is.True);
            Assert.That(scenario.Name, Is.EqualTo("Scenario A Renamed"));
        }
        await WaitUntilAsync(() => io.Invocations.Any(i => i.Method.Name == nameof(ISolutionIoService.SaveAsync))).ConfigureAwait(false);
        io.Verify(x => x.SaveAsync(It.IsAny<Solution>(), "lock-before-flush.json"), Times.Once);

        await vm.DisposeAsync().ConfigureAwait(false);
    }

    [Test]
    public static async Task DeactivateAsync_WaitsForBlockedDrainBeforeDetaching_AndRetainsOwnershipOnDrainFailure()
    {
        // Part 1: Delayed drain blocks DeactivateAsync and keeps subscriptions active until drain finishes.
        var drainGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatcher = new ControllableUiDispatcher();
        var (vm, service, _, _) = CreateViewModel(CreateLongScenarioProject(out _), dispatcher);
        AttachDrainParticipantHook(service, () => drainGate.Task);
        vm.Activate();

        await vm.SingleStepAsync().ConfigureAwait(false);
        dispatcher.FlushAll();
        Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Paused));

        var deactivateTask = vm.DeactivateAsync();
        await Task.Delay(50).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(deactivateTask.IsCompleted, Is.False, "DeactivateAsync must await runtime drainage.");
            Assert.That(vm.IsActivated, Is.True, "Subscriptions remain active while drain is in flight.");
        }

        drainGate.SetResult();
        var deactivateResult = await deactivateTask.ConfigureAwait(false);
        dispatcher.FlushAll();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(deactivateResult.Accepted, Is.True);
            Assert.That(vm.IsActivated, Is.False);
            Assert.That(vm.HasRetainedDrainFailure, Is.False);
        }

        await vm.DisposeAsync().ConfigureAwait(false);

        // Part 2: Failed drain rejects DeactivateAsync, retains ownership and subscriptions, and blocks replacement runs.
        var (failingVm, failingService, _, _) = CreateViewModel(CreateLongScenarioProject(out _));
        AttachDrainParticipantHook(failingService, () => Task.FromException(new InvalidOperationException("Simulated drain fault")));
        failingVm.Activate();

        await failingVm.SingleStepAsync().ConfigureAwait(false);
        Assert.That(failingVm.RunnerState, Is.EqualTo(AutomationRunnerState.Paused));

        var failedResult = await failingVm.DeactivateAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(failedResult.Accepted, Is.False);
            Assert.That(failedResult.ControlErrorCode, Is.EqualTo("testbench.drain_failed"));
            Assert.That(failingVm.IsActivated, Is.True, "Failed drain must keep subscriptions attached.");
            Assert.That(failingVm.HasRetainedDrainFailure, Is.True);
            Assert.That(failingVm.ControlErrorCode, Is.EqualTo("testbench.drain_failed"));
        }

        var blockedRestart = await failingVm.PlayAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(blockedRestart.Accepted, Is.False);
            Assert.That(blockedRestart.ControlErrorCode, Is.EqualTo("testbench.drain_failed"));
        }

        await failingVm.DisposeAsync().ConfigureAwait(false);
        Assert.That(failingVm.IsActivated, Is.True, "DisposeAsync must not detach when drain failed and ownership is retained.");
    }

    [Test]
    public static async Task ReadOnlyScenariosAndServiceLock_BlockDirectServiceEdits_PreventMidFlightControlOverwrite_AndSupportSyncThenAsyncDispose()
    {
        // 1. Scenarios collection is read-only and direct EditingService calls obey the active run lock.
        var project = CreateLongScenarioProject(out var scenario);
        var (vm, _, _, session) = CreateViewModel(project, out var io);
        session.CurrentSolutionPath = "service-lock-and-dispose.json";
        vm.Activate();

        Assert.That(((ICollection<AutomationScenarioViewModel>)vm.Scenarios!).IsReadOnly, Is.True);

        await vm.SingleStepAsync().ConfigureAwait(false);
        Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Paused));

        var seedBlocked = AutomationScenarioEditingService.SetCounterSeed(session, project, vm.SelectedScenario!, 3, 77);
        var deleteBlocked = AutomationScenarioEditingService.DeleteScenario(session, session.SelectedProject!, vm.SelectedScenario!);
        await Task.Delay(30).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(seedBlocked, Is.False);
            Assert.That(deleteBlocked, Is.False);
            Assert.That(scenario.InitialState.CounterSeeds, Is.Empty);
            Assert.That(project.AutomationScenarios, Has.Count.EqualTo(1));
            io.Verify(x => x.SaveAsync(It.IsAny<Solution>(), It.IsAny<string>()), Times.Never);
        }

        // 2. Synchronous Dispose() starts cancellation on active run, and subsequent DisposeAsync() awaits drain completion.
        var drainGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (syncVm, syncService, _, _) = CreateViewModel(CreateLongScenarioProject(out _));
        AttachDrainParticipantHook(syncService, () => drainGate.Task);
        syncVm.Activate();
        await syncVm.SingleStepAsync().ConfigureAwait(false);
        Assert.That(syncVm.RunnerState, Is.EqualTo(AutomationRunnerState.Paused));

        InvokeSyncDispose(syncVm);
        var asyncDrainAfterSyncDispose = syncVm.DisposeAsync().AsTask();
        await Task.Delay(40).ConfigureAwait(false);
        Assert.That(asyncDrainAfterSyncDispose.IsCompleted, Is.False, "DisposeAsync after sync Dispose must await pending drain.");

        drainGate.SetResult();
        await asyncDrainAfterSyncDispose.ConfigureAwait(false);
        Assert.That(syncService.State, Is.EqualTo(AutomationRunnerState.Cancelled));

        // 3. In-flight control continuation returning after DeactivateAsync() must not overwrite UI state or errors.
        var midDispatcher = new ControllableUiDispatcher();
        var (midVm, _, _, _) = CreateViewModel(CreateLongScenarioProject(out var midScenario), midDispatcher);
        midScenario.Inputs[1].AtTicks = TimeSpan.FromMilliseconds(300).Ticks;
        midVm.Activate();

        // Step through tick 0 so the VM sits in Paused state before resuming across the 300 ms virtual gap.
        await midVm.SingleStepAsync().ConfigureAwait(false);
        midDispatcher.FlushAll();
        Assert.That(midVm.RunnerState, Is.EqualTo(AutomationRunnerState.Paused));

        var previousSyncContext = SynchronizationContext.Current;
        var manualSyncContext = new QueuedSynchronizationContext();
        Task<AutomationControlResult> inFlightPlayTask;
        SynchronizationContext.SetSynchronizationContext(manualSyncContext);
        try
        {
            inFlightPlayTask = midVm.PlayAsync();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousSyncContext);
        }

        Assert.That(inFlightPlayTask.IsCompleted, Is.False, "PlayAsync should be waiting across the 300 ms virtual gap.");

        // DeactivateAsync cancels the running play, finishes drainage, sets _isActivated = false,
        // and advances notification generation BEFORE we pump PlayAsync's ConfigureAwait(true) continuation.
        var deactivated = await midVm.DeactivateAsync().ConfigureAwait(false);
        midDispatcher.FlushAll();
        await WaitUntilAsync(() => manualSyncContext.Count > 0).ConfigureAwait(false);

        // Now pump PlayAsync's continuation; ApplyControlResult must recognize stale generation and NOT overwrite state.
        manualSyncContext.DrainAll();
        var playResult = await inFlightPlayTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(deactivated.Accepted, Is.True);
            Assert.That(playResult.State, Is.EqualTo(AutomationRunnerState.Cancelled));
            Assert.That(midVm.IsActivated, Is.False);
            Assert.That(midVm.RunnerState, Is.EqualTo(AutomationRunnerState.Paused), "Stale control continuation must not overwrite UI state after DeactivateAsync.");
            Assert.That(midVm.ControlErrorCode, Is.Null);
        }

        await vm.DisposeAsync().ConfigureAwait(false);
        await midVm.DisposeAsync().ConfigureAwait(false);
    }

    private static (AutomationTestbenchViewModel Vm, AutomationTestbenchService Service, Mock<IDialogService> Dialog, SolutionSession Session)
        CreateViewModel(
            Project project,
            IUiDispatcher? dispatcher = null) =>
        CreateViewModel(project, out _, dispatcher);

    private static (AutomationTestbenchViewModel Vm, AutomationTestbenchService Service, Mock<IDialogService> Dialog, SolutionSession Session)
        CreateViewModel(
            Project project,
            out Mock<ISolutionIoService> io,
            IUiDispatcher? dispatcher = null)
    {
        io = TestFileServices.CreateMock();
        io.SetupGet(x => x.CanPersist).Returns(true);
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), It.IsAny<string>()))
            .Returns<Solution, string>((_, path) => Task.FromResult<(bool, string?, string?)>((true, path, null)));

        var sessionDispatcher = new Mock<IUiDispatcher>();
        sessionDispatcher.Setup(d => d.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(a => a());
        sessionDispatcher.Setup(d => d.InvokeOnUiAsync(It.IsAny<Func<Task<SolutionSaveResult>>>()))
            .Returns<Func<Task<SolutionSaveResult>>>(f => f());

        var runtimeHost = new Mock<IProjectRuntimeHost>();
        runtimeHost.SetupGet(r => r.ConnectedProjectIds).Returns(Array.Empty<Guid>());

        var session = new SolutionSession(
            new Solution { Name = "VM Solution", Projects = [project] },
            io.Object,
            sessionDispatcher.Object,
            runtimeHost.Object,
            NullLogger<SolutionSession>.Instance,
            TestViewModelServices.Default);

        var dialog = new Mock<IDialogService>();
        var testbenchService = new AutomationTestbenchService();
        var vm = new AutomationTestbenchViewModel(
            session,
            dialog.Object,
            dispatcher ?? sessionDispatcher.Object,
            testbenchService);

        return (vm, testbenchService, dialog, session);
    }

    private static Project CreateValidScenarioProject(out AutomationScenario scenario)
    {
        var workflow = new Workflow
        {
            Name = "Arrival",
            Actions = [new WorkflowAction { Name = "Cmd", Type = ActionType.Command, Command = new() { BytesBase64 = "BAAQAA==" } }]
        };
        var journey = new Journey { Name = "Line 1" };
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, Enabled = true, WorkflowId = workflow.Id });

        scenario = new AutomationScenario
        {
            Name = "Test Scenario",
            SelectedJourneyIds = { journey.Id },
            SelectedWorkflowIds = { workflow.Id },
            InitialState = new AutomationInitialState
            {
                JourneyStates =
                {
                    new JourneyInitialState { JourneyId = journey.Id, IsActive = true }
                }
            },
            Inputs =
            {
                new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true }
            }
        };

        return new Project
        {
            Name = "Layout",
            Workflows = [workflow],
            Journeys = [journey],
            AutomationScenarios = [scenario]
        };
    }

    private static Project CreateLongScenarioProject(out AutomationScenario scenario)
    {
        var project = CreateValidScenarioProject(out scenario);
        scenario.Inputs.Add(new FeedbackSyntheticInput
        {
            AtTicks = TimeSpan.FromMilliseconds(50).Ticks,
            Order = 0,
            InPort = 1,
            IsActive = false
        });
        return project;
    }

    private static void AttachDrainParticipantHook(AutomationTestbenchService service, Func<Task> drainParticipant)
    {
        var hookProperty = typeof(AutomationTestbenchService).GetProperty(
            "RuntimeCreatedHook",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var hookDelegateType = hookProperty.PropertyType;
        var runtimeParam = Expression.Parameter(
            hookDelegateType.GetMethod("Invoke")!.GetParameters()[0].ParameterType,
            "runtime");
        var registerMethod = runtimeParam.Type.GetMethod(
            "RegisterDrainParticipant",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        var call = Expression.Call(runtimeParam, registerMethod, Expression.Constant(drainParticipant));
        hookProperty.SetValue(
            service,
            Expression.Lambda(hookDelegateType, call, runtimeParam).Compile());
    }

    private static void InvokeSyncDispose(AutomationTestbenchViewModel viewModel) => viewModel.Dispose();

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    private sealed class ControllableUiDispatcher : IUiDispatcher
    {
        private readonly ConcurrentQueue<Action> _queue = new();

        public int QueuedCount => _queue.Count;

        public void InvokeOnUi(Action action) => _queue.Enqueue(action);

        public Task InvokeOnUiAsync(Func<Task> asyncAction) => asyncAction();

        public Task<T> InvokeOnUiAsync<T>(Func<Task<T>> asyncFunc) => asyncFunc();

        public void InvokeOnUiHighPriority(Action action) => _queue.Enqueue(action);

        public void InvokeOnUiLowPriority(Action action) => _queue.Enqueue(action);

        public Task InvokeOnUiAsync(Func<Task> asyncAction, UiPriority priority) => asyncAction();

        public void FlushAll()
        {
            while (_queue.TryDequeue(out var action))
            {
                action();
            }
        }
    }

    private sealed class QueuedSynchronizationContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _posts = new();

        public int Count => _posts.Count;

        public override void Post(SendOrPostCallback d, object? state) => _posts.Enqueue((d, state));

        public void DrainAll()
        {
            while (_posts.TryDequeue(out var item))
            {
                item.Callback(item.State);
            }
        }
    }
}
