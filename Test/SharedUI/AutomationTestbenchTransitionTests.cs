// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.Backend.Interface;
using Moba.Backend.Service.AutomationTestbench;
using Moba.Common.Events;
using Moba.Contracts.Runtime;
using Moba.Domain;
using Moba.Domain.Enum;
using Moba.SharedUI.Configuration;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Moba.SharedUI.ViewModel;
using Moba.Test.Helpers;

using Moq;

using System.Linq.Expressions;
using System.Reflection;

[TestFixture]
internal static class AutomationTestbenchTransitionTests
{
    [Test]
    public static async Task RunGuard_WithPausedRun_DrainsAndClearsRequirement()
    {
        var service = new AutomationTestbenchService();
        var project = CreateTwoProjectSolution(out _, out _).Projects[0];
        var scenario = CreateLongRunningScenario(project);
        var paused = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.StateChanged += (_, args) =>
        {
            if (args.CurrentState == AutomationRunnerState.Paused)
            {
                paused.TrySetResult(true);
            }
        };

        var stepTask = service.SingleStepAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            SiblingScenarios = (AutomationScenario[])[scenario]
        });
        await paused.Task.ConfigureAwait(false);
        await stepTask.ConfigureAwait(false);

        var guard = new AutomationTestbenchRunGuard(service);
        Assert.That(guard.RequiresDrainBeforeTransition, Is.True);

        var drainResult = await guard.EnsureDrainedAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(drainResult.Accepted, Is.True);
            Assert.That(guard.RequiresDrainBeforeTransition, Is.False);
            Assert.That(guard.LastDrainFailure, Is.Null);
            Assert.That(service.State, Is.EqualTo(AutomationRunnerState.Cancelled));
        }
    }

    [Test]
    public static async Task RunGuard_WhenDrainFails_RetainsFailureAndRaisesDrainFailed()
    {
        var project = CreateTwoProjectSolution(out _, out _).Projects[0];
        var scenario = CreateLongRunningScenario(project);
        var service = new AutomationTestbenchService();
        AttachDrainParticipantHook(
            service,
            () => Task.FromException(new InvalidOperationException("Simulated drain failure")));

        var stepResult = await service.SingleStepAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            SiblingScenarios = (AutomationScenario[])[scenario]
        }).ConfigureAwait(false);
        Assert.That(stepResult.State, Is.EqualTo(AutomationRunnerState.Paused));

        var guard = new AutomationTestbenchRunGuard(service);
        AutomationControlResult? raisedFailure = null;
        guard.DrainFailed += (_, args) => raisedFailure = args.Failure;

        var drainResult = await guard.EnsureDrainedAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(drainResult.Accepted, Is.False);
            Assert.That(guard.RequiresDrainBeforeTransition, Is.True);
            Assert.That(guard.LastDrainFailure, Is.SameAs(drainResult));
            Assert.That(raisedFailure, Is.SameAs(drainResult));
            Assert.That(service.HasRetainedDrainFailure, Is.True);
        }
    }

    [Test]
    public static async Task SolutionSession_DirectSetterCannotBypassGuard_AndSelectProjectCommitsOnlyAfterDrain()
    {
        var solution = CreateTwoProjectSolution(out var projectA, out var projectB);
        var io = new Mock<ISolutionIoService>();
        io.SetupGet(value => value.CanPersist).Returns(true);
        var runtime = CreateRuntimeHostMock();
        var guard = new ControllableRunGuard { RequiresDrainBeforeTransition = true };
        var session = new SolutionSession(
            solution,
            io.Object,
            CreateImmediateDispatcher(),
            runtime.Object,
            NullLogger<SolutionSession>.Instance,
            TestViewModelServices.Default,
            runGuard: guard);

        var vmA = session.SolutionViewModel!.Projects[0];
        var vmB = session.SolutionViewModel.Projects[1];
        Assert.That(session.SelectedProject, Is.SameAs(vmA));
        runtime.Invocations.Clear();

        Assert.Throws<InvalidOperationException>(() => session.SelectedProject = vmB);
        Assert.That(session.SelectedProject, Is.SameAs(vmA));
        runtime.Verify(value => value.SelectProject(It.IsAny<Guid?>()), Times.Never);

        var gate = guard.PrepareDelayedSuccess();
        var selectTask = session.SelectProjectAsync(vmB);
        await guard.WaitUntilInvokedAsync().ConfigureAwait(false);

        // Selection and runtime selection must remain unchanged while drain is pending.
        using (Assert.EnterMultipleScope())
        {
            Assert.That(selectTask.IsCompleted, Is.False);
            Assert.That(session.SelectedProject, Is.SameAs(vmA));
        }
        runtime.Verify(value => value.SelectProject(It.IsAny<Guid?>()), Times.Never);

        gate.SetResult(true);
        var committed = await selectTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(committed, Is.True);
            Assert.That(session.SelectedProject, Is.SameAs(vmB));
        }
        runtime.Verify(value => value.SelectProject(projectB.Id), Times.Once);

        // Failed drain preserves current selection.
        guard.RequiresDrainBeforeTransition = true;
        guard.NextResult = BuildDrainFailure();
        var rejected = await session.SelectProjectAsync(vmA).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rejected, Is.False);
            Assert.That(session.SelectedProject, Is.SameAs(vmB));
        }
    }

    [Test]
    public static async Task SolutionSession_NewAndLoad_AwaitGuardBeforeMutation_AndFailedReadDoesNotDisturbRun()
    {
        var solution = CreateTwoProjectSolution(out _, out _);
        var io = new Mock<ISolutionIoService>();
        io.SetupGet(value => value.CanPersist).Returns(true);
        io.Setup(value => value.LoadFromPathAsync("broken.json"))
            .ReturnsAsync(((Solution?)null, (string?)null, "disk failure"));
        io.Setup(value => value.LoadAsync())
            .ReturnsAsync(((Solution?)null, (string?)null, (string?)null));

        var loaded = new Solution
        {
            Name = "Loaded Solution",
            Projects = [new Project { Name = "Loaded Project" }]
        };
        io.Setup(value => value.LoadFromPathAsync("valid.json"))
            .ReturnsAsync((loaded, "valid.json", (string?)null));

        var runtime = CreateRuntimeHostMock();
        var guard = new ControllableRunGuard { RequiresDrainBeforeTransition = true };
        var session = new SolutionSession(
            solution,
            io.Object,
            CreateImmediateDispatcher(),
            runtime.Object,
            NullLogger<SolutionSession>.Instance,
            TestViewModelServices.Default,
            runGuard: guard);
        session.CurrentSolutionPath = "initial.json";
        var originalProject = session.SelectedProject!;
        var replacingCount = 0;
        var loadedCount = 0;
        session.SolutionReplacing += (_, _) => replacingCount++;
        session.SolutionLoaded += (_, _) => loadedCount++;

        // Failed read or cancelled picker must not disturb an active run.
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.LoadSolutionFromPathAsync("broken.json")).ConfigureAwait(false);
        await session.LoadSolutionAsync().ConfigureAwait(false);
        Assert.That(guard.InvocationCount, Is.Zero);

        // Successful read awaits drain before applying loaded state.
        var loadGate = guard.PrepareDelayedSuccess();
        var loadTask = session.LoadSolutionFromPathAsync("valid.json");
        await guard.WaitUntilInvokedAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(loadTask.IsCompleted, Is.False);
            Assert.That(session.Solution.Name, Is.Not.EqualTo("Loaded Solution"));
            Assert.That(session.SelectedProject, Is.SameAs(originalProject));
            Assert.That(session.CurrentSolutionPath, Is.EqualTo("initial.json"));
            Assert.That(replacingCount, Is.Zero);
            Assert.That(loadedCount, Is.Zero);
        }

        loadGate.SetResult(true);
        await loadTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.Solution.Name, Is.EqualTo("Loaded Solution"));
            Assert.That(session.SelectedProject?.Name, Is.EqualTo("Loaded Project"));
            Assert.That(session.CurrentSolutionPath, Is.EqualTo("valid.json"));
            Assert.That(replacingCount, Is.EqualTo(1));
            Assert.That(loadedCount, Is.EqualTo(1));
        }

        // NewSolutionAsync with failed drain preserves current solution.
        guard.RequiresDrainBeforeTransition = true;
        guard.NextResult = BuildDrainFailure();
        await Assert.ThrowsAsync<InvalidOperationException>(() => session.NewSolutionAsync()).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.Solution.Name, Is.EqualTo("Loaded Solution"));
            Assert.That(session.Solution.Projects.Single().Name, Is.EqualTo("Loaded Project"));
            Assert.That(session.CurrentSolutionPath, Is.EqualTo("valid.json"));
        }

        // NewSolutionAsync with delayed drain does not clear projects before drain completes.
        var newGate = guard.PrepareDelayedSuccess();
        var newTask = session.NewSolutionAsync();
        await guard.WaitUntilInvokedAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(newTask.IsCompleted, Is.False);
            Assert.That(session.Solution.Projects.Single().Name, Is.EqualTo("Loaded Project"));
        }

        newGate.SetResult(true);
        await newTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.Solution.Name, Is.EqualTo("New Solution"));
            Assert.That(session.Solution.Projects.Single().Name, Is.EqualTo("New Project"));
        }
    }

    [Test]
    public static async Task SolutionPageViewModel_AddDeleteAndSelection_AwaitGuardAndPreserveStateOnFailure()
    {
        var solution = CreateTwoProjectSolution(out _, out _);
        var io = new Mock<ISolutionIoService>();
        io.SetupGet(value => value.CanPersist).Returns(true);
        var runtime = CreateRuntimeHostMock();
        var guard = new ControllableRunGuard { RequiresDrainBeforeTransition = true };
        var session = new SolutionSession(
            solution,
            io.Object,
            CreateImmediateDispatcher(),
            runtime.Object,
            NullLogger<SolutionSession>.Instance,
            TestViewModelServices.Default,
            runGuard: guard);

        var dialog = new Mock<IDialogService>();
        dialog.Setup(value => value.ShowConfirmationAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>()))
            .ReturnsAsync(true);
        var settingsService = new Mock<ISettingsService>();
        settingsService.Setup(value => value.GetSettings()).Returns(new UiSettings());
        var persistence = TestLayouts.Create(settingsService.Object);
        using var pageVm = new SolutionPageViewModel(
            session,
            dialog.Object,
            persistence,
            NullLogger<SolutionPageViewModel>.Instance,
            guard);

        var projectA = session.SolutionViewModel!.Projects[0];
        var projectB = session.SolutionViewModel.Projects[1];

        // Synchronous setter bypass on SolutionPageViewModel is rejected.
        Assert.Throws<InvalidOperationException>(() => pageVm.SelectedProject = projectB);
        Assert.That(pageVm.SelectedProject, Is.SameAs(projectA));

        // AddProject awaits guard before mutating Projects.
        var addGate = guard.PrepareDelayedSuccess();
        var addTask = pageVm.AddProjectCommand.ExecuteAsync(null);
        await guard.WaitUntilInvokedAsync().ConfigureAwait(false);
        Assert.That(solution.Projects, Has.Count.EqualTo(2));
        addGate.SetResult(true);
        await addTask.ConfigureAwait(false);
        Assert.That(solution.Projects, Has.Count.EqualTo(3));

        // DeleteProject awaits guard before ClearAllSelections / RemoveProject.
        guard.RequiresDrainBeforeTransition = true;
        guard.NextResult = BuildDrainFailure();
        var selectedBeforeDelete = pageVm.SelectedProject!;
        await pageVm.DeleteProjectCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(pageVm.SelectedProject, Is.SameAs(selectedBeforeDelete));
            Assert.That(solution.Projects, Has.Count.EqualTo(3));
            Assert.That(pageVm.HasTransitionError, Is.True);
        }

        // Successful DeleteProject awaits delayed guard before clearing selection.
        guard.NextResult = new AutomationControlResult { Accepted = true, State = AutomationRunnerState.Cancelled };
        var deleteGate = guard.PrepareDelayedSuccess();
        var deleteTask = pageVm.DeleteProjectCommand.ExecuteAsync(null);
        await guard.WaitUntilInvokedAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(pageVm.SelectedProject, Is.SameAs(selectedBeforeDelete));
            Assert.That(solution.Projects, Has.Count.EqualTo(3));
        }

        deleteGate.SetResult(true);
        await deleteTask.ConfigureAwait(false);
        Assert.That(solution.Projects, Has.Count.EqualTo(2));
    }

    [Test]
    public static async Task MainWindowViewModel_SelectionNewAndShutdown_AwaitGuardAndPreserveContextOnFailure()
    {
        var solution = CreateTwoProjectSolution(out _, out _);
        var io = new Mock<ISolutionIoService>();
        io.SetupGet(value => value.CanPersist).Returns(true);
        var runtime = CreateRuntimeHostMock();
        var guard = new ControllableRunGuard { RequiresDrainBeforeTransition = true };
        var dispatcher = CreateImmediateDispatcher();
        var session = new SolutionSession(
            solution,
            io.Object,
            dispatcher,
            runtime.Object,
            NullLogger<SolutionSession>.Instance,
            TestViewModelServices.Default,
            runGuard: guard);

        using var rollingStock = new TestRollingStockPages();
        var eventBus = new EventBus(NullLogger<EventBus>.Instance);
        var mobaRuntime = new Mock<IMobaRuntime>();
        mobaRuntime.SetupGet(value => value.Current).Returns(MobaRuntimeSnapshot.Empty);
        var settingsVm = TestSettingsPages.Create(new UiSettings(), dispatcher);
        var trainsVm = rollingStock.GetTrainsPage(session, mobaRuntime.Object, null);
        var stationsVm = rollingStock.GetStationsPage(session, mobaRuntime.Object, eventBus, null);
        var gateway = new LocalRuntimeCommandGateway(mobaRuntime.Object);
        var journeysVm = rollingStock.GetJourneysPage(session, gateway, dispatcher);
        var diagnostics = rollingStock.GetProjectDiagnostics(session, trainsVm);
        var systemStatus = rollingStock.GetSystemStatus(eventBus, session, settingsVm);

        var mainVm = new MainWindowViewModel(
            mobaRuntime.Object,
            mobaRuntime.Object,
            gateway,
            eventBus,
            settingsVm,
            trainsVm,
            stationsVm,
            journeysVm,
            diagnostics,
            systemStatus,
            session,
            NullLogger<MainWindowViewModel>.Instance,
            new NullDialogService(),
            guard);

        var projectA = session.SolutionViewModel!.Projects[0];
        var projectB = session.SolutionViewModel.Projects[1];

        Assert.Throws<InvalidOperationException>(() => mainVm.SelectedProject = projectB);
        Assert.That(mainVm.SelectedProject, Is.SameAs(projectA));

        // Failed drain during shutdown blocks TryBeginShutdown and runtime release, and remains recoverable.
        guard.NextResult = BuildDrainFailure();
        var observersReleased = false;
        var closedWhileBlocked = await mainVm.PrepareForShutdownAsync(() => observersReleased = true).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(closedWhileBlocked, Is.False);
            Assert.That(observersReleased, Is.False);
            Assert.That(mainVm.HasTransitionError, Is.True);
        }
        runtime.Verify(value => value.ReleaseAsync(It.IsAny<CancellationToken>()), Times.Never);

        // Delayed drain blocks shutdown until drain completes, then proceeds cleanly.
        var shutdownGate = guard.PrepareDelayedSuccess();
        var shutdownTask = mainVm.PrepareForShutdownAsync(() => observersReleased = true);
        await guard.WaitUntilInvokedAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(shutdownTask.IsCompleted, Is.False);
            Assert.That(observersReleased, Is.False);
        }
        runtime.Verify(value => value.ReleaseAsync(It.IsAny<CancellationToken>()), Times.Never);

        shutdownGate.SetResult(true);
        var closedAfterDrain = await shutdownTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(closedAfterDrain, Is.True);
            Assert.That(observersReleased, Is.True);
        }
        runtime.Verify(value => value.ReleaseAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Test]
    public static async Task AutomationTestbenchViewModel_CreateEditRunInspectAndRestart_WorksEndToEndWithZeroRunSaves()
    {
        var workflow = new Workflow { Name = "Arrival Announcement" };
        workflow.Actions.Add(new WorkflowAction
        {
            Name = "Announce",
            Type = ActionType.Announcement,
            Announcement = new AnnouncementActionPayload { Message = "Welcome to Central" }
        });
        var journey = new Journey { Name = "Express" };
        journey.Stations.Add(new Station { Name = "Central" });
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 12, WorkflowId = workflow.Id, Enabled = true });
        var project = new Project
        {
            Name = "Test Project",
            Workflows = [workflow],
            Journeys = [journey]
        };
        var solution = new Solution { Name = "E2E", Projects = [project] };

        var saveCount = 0;
        var saveCompleted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var io = new Mock<ISolutionIoService>();
        io.SetupGet(value => value.CanPersist).Returns(true);
        io.Setup(value => value.SaveAsync(It.IsAny<Solution>(), It.IsAny<string>()))
            .Callback(() =>
            {
                saveCount++;
                saveCompleted.TrySetResult(true);
            })
            .ReturnsAsync((true, "e2e.json", (string?)null));

        var session = new SolutionSession(
            solution,
            io.Object,
            CreateImmediateDispatcher(),
            CreateRuntimeHostMock().Object,
            NullLogger<SolutionSession>.Instance,
            TestViewModelServices.Default);
        session.CurrentSolutionPath = "e2e.json";

        var service = new AutomationTestbenchService();
        using var vm = new AutomationTestbenchViewModel(
            session,
            new NullDialogService(),
            CreateImmediateDispatcher(),
            service);
        vm.Activate();

        await vm.CreateScenarioCommand.ExecuteAsync(null).ConfigureAwait(false);
        vm.DraftScenarioName = "Count 10 to 12";
        vm.ApplyScenarioNameCommand.Execute(null);
        // Keep the 15 s virtual timeline while pacing wall time in milliseconds so test & Stryker runs stay fast.
        vm.SetPlaybackSpeed(1_000.0);
        vm.TargetJourneyOptions.Single().IsSelected = true;
        vm.TargetWorkflowOptions.Single().IsSelected = true;
        vm.JourneyInitialStateEditors.Single().IsActive = true;

        vm.DraftCounterSeedPort = 1;
        vm.DraftCounterSeedCount = "10";
        vm.AddOrUpdateCounterSeedCommand.Execute(null);

        vm.DraftInputTimeMs = 0;
        vm.DraftInputOrder = 0;
        vm.DraftInputInPort = 1;
        vm.DraftInputIsActive = true;
        vm.AddOrUpdateFeedbackInputCommand.Execute(null);

        vm.DraftInputTimeMs = 15_000;
        vm.DraftInputOrder = 0;
        vm.DraftInputInPort = 1;
        vm.DraftInputIsActive = true;
        vm.AddOrUpdateFeedbackInputCommand.Execute(null);

        // Add an Effect expectation (Announcement containing "Central").
        vm.DraftExpectationKindIndex = 0;
        vm.DraftExpectationLabel = "Announcement sent";
        vm.DraftEffectKindIndex = Array.IndexOf(Enum.GetValues<AutomationEffectKind>(), AutomationEffectKind.Announcement);
        vm.DraftExpectationTextContains = "Central";
        vm.AddExpectationCommand.Execute(null);

        await saveCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await Task.Delay(50).ConfigureAwait(false);
        var savesAfterEditing = saveCount;
        Assert.That(savesAfterEditing, Is.GreaterThan(0));

        var runResult = await vm.PlayAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(runResult.Accepted, Is.True);
            Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Passed));
            Assert.That(vm.HasComparisonOutcomes, Is.True);
            Assert.That(vm.HasTraceEntries, Is.True);
            Assert.That(vm.HasMismatch, Is.False);
            Assert.That(saveCount, Is.EqualTo(savesAfterEditing), "Running the testbench must never trigger solution saves.");
        }

        var restarted = await vm.RestartAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(restarted.Accepted, Is.True);
            Assert.That(vm.RunnerState, Is.EqualTo(AutomationRunnerState.Passed));
            Assert.That(saveCount, Is.EqualTo(savesAfterEditing));
        }

        await vm.DeactivateAsync().ConfigureAwait(false);
    }

    [Test]
    public static async Task RunGuard_BlocksNewRunsBetweenDrainCompletionAndUiCommit()
    {
        var initialSolution = CreateTwoProjectSolution(out var projectA, out _);
        var scenario = CreateLongRunningScenario(projectA);
        var loadedSolution = new Solution { Name = "Next Solution", Projects = [new Project { Name = "Loaded" }] };

        var service = new AutomationTestbenchService();
        var guard = new AutomationTestbenchRunGuard(service);
        var paused = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.StateChanged += (_, args) =>
        {
            if (args.CurrentState == AutomationRunnerState.Paused)
            {
                paused.TrySetResult(true);
            }
        };

        await service.SingleStepAsync(new AutomationRunRequest
        {
            Project = projectA,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            SiblingScenarios = (AutomationScenario[])[scenario]
        }).ConfigureAwait(false);
        await paused.Task.ConfigureAwait(false);

        var uiCallbacks = new Queue<Action>();
        var commitQueued = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(value => value.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action =>
        {
            uiCallbacks.Enqueue(action);
            commitQueued.TrySetResult(true);
        });

        var io = new Mock<ISolutionIoService>();
        io.SetupGet(value => value.CanPersist).Returns(true);
        io.Setup(value => value.LoadFromPathAsync(It.IsAny<string>()))
            .ReturnsAsync((loadedSolution, "C:\\temp\\next.moba", (string?)null));

        var session = new SolutionSession(
            initialSolution,
            io.Object,
            dispatcher.Object,
            CreateRuntimeHostMock().Object,
            NullLogger<SolutionSession>.Instance,
            TestViewModelServices.Default,
            new SolutionHistoryService(),
            guard);

        var loadTask = session.LoadSolutionFromPathAsync("C:\\temp\\next.moba");
        await commitQueued.Task.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);

        var blockedPlay = await service.PlayAsync(new AutomationRunRequest
        {
            Project = projectA,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            SiblingScenarios = (AutomationScenario[])[scenario]
        }).ConfigureAwait(false);
        var blockedStep = await service.SingleStepAsync(new AutomationRunRequest
        {
            Project = projectA,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            SiblingScenarios = (AutomationScenario[])[scenario]
        }).ConfigureAwait(false);
        var blockedRestart = await service.RestartAsync(new AutomationRunRequest
        {
            Project = projectA,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            SiblingScenarios = (AutomationScenario[])[scenario]
        }).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(blockedPlay.Accepted, Is.False);
            Assert.That(blockedPlay.ControlErrorCode, Is.EqualTo("testbench.transition_in_progress"));
            Assert.That(blockedStep.Accepted, Is.False);
            Assert.That(blockedStep.ControlErrorCode, Is.EqualTo("testbench.transition_in_progress"));
            Assert.That(blockedRestart.Accepted, Is.False);
            Assert.That(blockedRestart.ControlErrorCode, Is.EqualTo("testbench.transition_in_progress"));
        }

        while (uiCallbacks.TryDequeue(out var callback))
        {
            callback();
        }

        await loadTask.ConfigureAwait(false);
        Assert.That(session.Solution.Name, Is.EqualTo("Next Solution"));

        var resumedAfterCommit = await service.PlayAsync(new AutomationRunRequest
        {
            Project = projectA,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            SiblingScenarios = (AutomationScenario[])[scenario]
        }).ConfigureAwait(false);
        Assert.That(resumedAfterCommit.Accepted, Is.True);
    }

    [Test]
    public static async Task RunGuard_WithDispatcher_MarshalsDrainFailedThroughUiDispatcher()
    {
        var project = CreateTwoProjectSolution(out _, out _).Projects[0];
        var scenario = CreateLongRunningScenario(project);
        var service = new AutomationTestbenchService();
        AttachDrainParticipantHook(
            service,
            () => Task.FromException(new InvalidOperationException("Simulated drain fault")));

        await service.SingleStepAsync(new AutomationRunRequest
        {
            Project = project,
            Scenario = scenario,
            ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
            SiblingScenarios = (AutomationScenario[])[scenario]
        }).ConfigureAwait(false);

        var dispatched = false;
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(value => value.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action =>
        {
            dispatched = true;
            action();
        });

        var guard = new AutomationTestbenchRunGuard(service, dispatcher.Object);
        AutomationControlResult? received = null;
        guard.DrainFailed += (_, args) => received = args.Failure;

        var drainResult = await guard.EnsureDrainedAsync().ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(drainResult.Accepted, Is.False);
            Assert.That(dispatched, Is.True);
            Assert.That(received, Is.SameAs(drainResult));
        }
    }

    [Test]
    public static async Task SolutionPageViewModel_WhenDeleteSelectionClearRejects_PreservesSelectedJourneyAndProjects()
    {
        var solution = CreateTwoProjectSolution(out var projectA, out _);
        var journey = new Journey { Name = "Active Journey" };
        projectA.Journeys.Add(journey);

        var dialogService = new Mock<IDialogService>();
        dialogService.Setup(value => value.ShowConfirmationAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<bool>()))
            .ReturnsAsync(true);

        var solutionVm = new SolutionViewModel(solution, TestViewModelServices.Default);
        var selectedProjectVm = solutionVm.Projects[0];
        var selectedJourneyVm = selectedProjectVm.Journeys[0];

        var sessionMock = new Mock<ISolutionSession>();
        sessionMock.SetupGet(value => value.SolutionViewModel).Returns(solutionVm);
        sessionMock.SetupGet(value => value.SelectedProject).Returns(selectedProjectVm);
        sessionMock.SetupProperty(value => value.SelectedJourney, selectedJourneyVm);
        sessionMock.Setup(value => value.GetConnectedProjectNames(It.IsAny<IReadOnlyCollection<Guid>?>())).Returns([]);
        sessionMock.Setup(value => value.SelectProjectAsync(null, It.IsAny<CancellationToken>())).ReturnsAsync(false);

        var settingsService = new Mock<ISettingsService>();
        settingsService.Setup(value => value.GetSettings()).Returns(new UiSettings());
        var guard = new ControllableRunGuard { RequiresDrainBeforeTransition = true };
        using var pageVm = new SolutionPageViewModel(
            sessionMock.Object,
            dialogService.Object,
            TestLayouts.Create(settingsService.Object),
            NullLogger<SolutionPageViewModel>.Instance,
            guard);

        await pageVm.DeleteProjectCommand.ExecuteAsync(null).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(sessionMock.Object.SelectedJourney, Is.SameAs(selectedJourneyVm));
            Assert.That(pageVm.TransitionErrorMessage, Is.Not.Null.And.Not.Empty);
        }

        sessionMock.Verify(value => value.RemoveProject(It.IsAny<ProjectViewModel>()), Times.Never);
    }

    [Test]
    public static void AutomationTestbenchViewModel_EditorDrafts_IgnoreHiddenTimeWindowAndSupportCustomOrderedSlotSequence()
    {
        var workflow = new Workflow { Name = "Bell" };
        workflow.Actions.Add(new WorkflowAction
        {
            Name = "Announce",
            Type = ActionType.Announcement,
            Announcement = new AnnouncementActionPayload { Message = "Ready" }
        });
        var project = new Project { Name = "Editor", Workflows = [workflow] };
        var solution = new Solution { Name = "EditorSol", Projects = [project] };

        var io = new Mock<ISolutionIoService>();
        io.SetupGet(value => value.CanPersist).Returns(true);
        io.Setup(value => value.SaveAsync(It.IsAny<Solution>(), It.IsAny<string>()))
            .ReturnsAsync((true, "C:\\temp\\editor.moba", (string?)null));
        var dispatcher = CreateImmediateDispatcher();
        var session = new SolutionSession(
            solution,
            io.Object,
            dispatcher,
            CreateRuntimeHostMock().Object,
            NullLogger<SolutionSession>.Instance,
            TestViewModelServices.Default,
            new SolutionHistoryService());
        session.CurrentSolutionPath = "C:\\temp\\editor.moba";

        using var vm = new AutomationTestbenchViewModel(
            session,
            Mock.Of<IDialogService>(),
            dispatcher,
            new AutomationTestbenchService(),
            new AutomationScenarioValidator(),
            NullLogger<AutomationTestbenchViewModel>.Instance);
        vm.Activate();
        vm.CreateScenarioCommand.Execute(null);

        // Add two invocation expectations so we can customize their ordered sequence.
        vm.DraftExpectationKindIndex = 1;
        vm.DraftExpectationLabel = "FirstAdded";
        vm.AddExpectationCommand.Execute(null);
        vm.DraftExpectationLabel = "SecondAdded";
        vm.AddExpectationCommand.Execute(null);

        // Leave an invalid time-window string from an earlier Effect/Invocation edit; hidden time windows must not block State(Final) or OrderedGroup.
        vm.DraftExpectationFromMsText = "not-a-number";
        vm.DraftExpectationKindIndex = 2; // State
        vm.DraftStateScopeIndex = 1; // Final (time window hidden)
        vm.DraftStateTargetKindIndex = 0; // Counter
        vm.DraftExpectationInPortText = "1";
        vm.DraftStateExpectedCountText = "0";
        vm.DraftExpectationLabel = "FinalCounter";
        vm.AddExpectationCommand.Execute(null);
        Assert.That(vm.SelectedScenario!.Expectations.Select(e => e.Model).OfType<StateExpectation>().Count(), Is.EqualTo(1));

        // Absence forbidden count override is parsed into AbsenceExpectation.ForbiddenCount.
        vm.DraftExpectationFromMsText = string.Empty;
        vm.DraftExpectationKindIndex = 3; // Absence
        vm.DraftAbsenceTargetKindIndex = 1; // Invocation
        vm.DraftAbsenceForbiddenCountText = "2";
        vm.DraftExpectationLabel = "NoTwoInvocations";
        vm.AddExpectationCommand.Execute(null);
        var absence = vm.SelectedScenario.Expectations.Select(e => e.Model).OfType<AbsenceExpectation>().Single();
        Assert.That(absence.ForbiddenCount?.MinCount, Is.EqualTo(2));

        // Invalid time window must not block OrderedGroup either, and slot reordering changes saved order.
        vm.DraftExpectationFromMsText = "invalid";
        vm.DraftExpectationKindIndex = 4; // OrderedGroup
        vm.OrderedGroupSlotOptions[0].IsIncluded = true;
        vm.OrderedGroupSlotOptions[1].IsIncluded = true;
        var secondSlotId = vm.OrderedGroupSlotOptions[1].ExpectationId;
        var firstSlotId = vm.OrderedGroupSlotOptions[0].ExpectationId;
        vm.MoveOrderedSlotUpCommand.Execute(vm.OrderedGroupSlotOptions[1]);
        vm.DraftExpectationLabel = "ReversedOrder";
        vm.AddExpectationCommand.Execute(null);

        var group = vm.SelectedScenario.Expectations.Select(e => e.Model).OfType<OrderedGroupExpectation>().Single();
        Assert.That(group.SlotExpectationIds, Is.EqualTo((Guid[])[secondSlotId, firstSlotId]));
    }

    [Test]
    public static async Task SolutionSession_SelectProjectAsync_AfterSolutionReplacedWhileDraining_DoesNotCommitStaleProject()
    {
        var initialSolution = CreateTwoProjectSolution(out _, out _);
        var nextSolution = new Solution
        {
            Name = "Replacement",
            Projects = [new Project { Name = "Only Replacement Project" }]
        };

        var io = new Mock<ISolutionIoService>();
        io.SetupGet(value => value.CanPersist).Returns(true);
        io.Setup(value => value.LoadFromPathAsync("next.moba"))
            .ReturnsAsync((nextSolution, "next.moba", (string?)null));

        var guard = new ControllableRunGuard { RequiresDrainBeforeTransition = true };
        var session = new SolutionSession(
            initialSolution,
            io.Object,
            CreateImmediateDispatcher(),
            CreateRuntimeHostMock().Object,
            NullLogger<SolutionSession>.Instance,
            TestViewModelServices.Default,
            new SolutionHistoryService(),
            guard);

        var staleProjectB = session.SolutionViewModel!.Projects[1];
        var gate = guard.PrepareDelayedSuccess();
        var selectTask = session.SelectProjectAsync(staleProjectB);
        await guard.WaitUntilInvokedAsync().ConfigureAwait(false);

        // An overlapping solution load replaces the session while SelectProjectAsync awaits drain.
        guard.RequiresDrainBeforeTransition = false;
        await session.LoadSolutionFromPathAsync("next.moba").ConfigureAwait(false);
        var replacementProject = session.SelectedProject!;
        Assert.That(replacementProject.Name, Is.EqualTo("Only Replacement Project"));

        gate.SetResult(true);
        var committed = await selectTask.ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(committed, Is.False);
            Assert.That(session.SelectedProject, Is.SameAs(replacementProject));
        }
    }

    [Test]
    public static async Task AutomationTestbenchViewModel_OwnerScopedDeactivate_IgnoresOldPageWhenNewPageActivated()
    {
        var solution = CreateTwoProjectSolution(out _, out _);
        var session = new SolutionSession(
            solution,
            Mock.Of<ISolutionIoService>(),
            CreateImmediateDispatcher(),
            CreateRuntimeHostMock().Object,
            NullLogger<SolutionSession>.Instance,
            TestViewModelServices.Default,
            new SolutionHistoryService());

        using var vm = new AutomationTestbenchViewModel(
            session,
            new NullDialogService(),
            CreateImmediateDispatcher(),
            new AutomationTestbenchService(),
            new AutomationScenarioValidator(),
            NullLogger<AutomationTestbenchViewModel>.Instance);

        var firstPage = new object();
        var secondPage = new object();
        vm.Activate(firstPage);
        Assert.That(vm.IsActivated, Is.True);

        // Rapid navigation creates and loads the next transient page before the previous page's Unloaded runs.
        vm.Activate(secondPage);
        await vm.DeactivateAsync(firstPage).ConfigureAwait(false);
        Assert.That(vm.IsActivated, Is.True, "Unloading an older page must not deactivate a newer active page.");

        await vm.DeactivateAsync(secondPage).ConfigureAwait(false);
        Assert.That(vm.IsActivated, Is.False);
    }

    private static Solution CreateTwoProjectSolution(out Project projectA, out Project projectB)
    {
        projectA = new Project { Name = "Project A" };
        projectB = new Project { Name = "Project B" };
        return new Solution
        {
            Name = "Transition Solution",
            Projects = [projectA, projectB]
        };
    }

    private static AutomationScenario CreateLongRunningScenario(Project project)
    {
        var workflow = new Workflow { Name = "Delayed" };
        workflow.Actions.Add(new WorkflowAction
        {
            Name = "Announcement",
            Type = ActionType.Announcement,
            DelayAfterMs = 1000,
            Announcement = new AnnouncementActionPayload { Message = "Hold" }
        });
        project.Workflows.Add(workflow);
        var journey = new Journey { Name = "Loop" };
        journey.Stations.Add(new Station { Name = "Alpha" });
        journey.EventPlan.Events.Add(new JourneyEvent { InPort = 1, Count = 1, WorkflowId = workflow.Id, Enabled = true });
        project.Journeys.Add(journey);

        var scenario = new AutomationScenario { Name = "Long Run", PlaybackSpeed = 100.0 };
        scenario.SelectedJourneyIds.Add(journey.Id);
        scenario.SelectedWorkflowIds.Add(workflow.Id);
        scenario.InitialState.JourneyStates.Add(new JourneyInitialState
        {
            JourneyId = journey.Id,
            IsActive = true,
            CurrentStopId = journey.Stations[0].Id,
            CurrentStopIndex = 0
        });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = 0, Order = 0, InPort = 1, IsActive = true });
        scenario.Inputs.Add(new FeedbackSyntheticInput { AtTicks = TimeSpan.FromSeconds(5).Ticks, Order = 0, InPort = 1, IsActive = true });
        return scenario;
    }

    private static AutomationControlResult BuildDrainFailure() => new()
    {
        Accepted = false,
        State = AutomationRunnerState.TestbenchError,
        ControlErrorCode = "testbench.drain_failed",
        ControlErrorMessage = "Drain failed in test."
    };

    private static IUiDispatcher CreateImmediateDispatcher()
    {
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(value => value.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action => action());
        return dispatcher.Object;
    }

    private static Mock<IProjectRuntimeHost> CreateRuntimeHostMock()
    {
        var host = new Mock<IProjectRuntimeHost>();
        host.SetupGet(value => value.ConnectedProjectIds).Returns([]);
        host.Setup(value => value.LoadAsync(It.IsAny<IReadOnlyList<Project>>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        host.Setup(value => value.AddAsync(It.IsAny<Project>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        host.Setup(value => value.RemoveAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        host.Setup(value => value.ReleaseAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        return host;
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

    private sealed class ControllableRunGuard : IAutomationTestbenchRunGuard
    {
        private TaskCompletionSource<bool>? _gate;
        private TaskCompletionSource<bool>? _invokedSignal;

        public bool RequiresDrainBeforeTransition { get; set; }

        public AutomationControlResult? LastDrainFailure { get; private set; }

        public AutomationControlResult NextResult { get; set; } = new()
        {
            Accepted = true,
            State = AutomationRunnerState.Cancelled
        };

        public int InvocationCount { get; private set; }

        public event EventHandler<AutomationTestbenchDrainFailedEventArgs>? DrainFailed;

        public TaskCompletionSource<bool> PrepareDelayedSuccess()
        {
            _invokedSignal = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            return _gate;
        }

        public Task WaitUntilInvokedAsync() =>
            _invokedSignal?.Task ?? Task.CompletedTask;

        public async Task<AutomationControlResult> EnsureDrainedAsync(CancellationToken cancellationToken = default)
        {
            using var transition = await BeginTransitionAsync(cancellationToken).ConfigureAwait(false);
            return transition.ControlResult;
        }

        public async Task<AutomationTransitionDrainResult> BeginTransitionAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            InvocationCount++;
            _invokedSignal?.TrySetResult(true);

            if (_gate is { } gate)
            {
                _gate = null;
                var accepted = await gate.Task.ConfigureAwait(false);
                if (!accepted)
                {
                    var failed = BuildDrainFailure();
                    LastDrainFailure = failed;
                    DrainFailed?.Invoke(this, new AutomationTestbenchDrainFailedEventArgs(failed));
                    return new AutomationTransitionDrainResult(failed);
                }

                RequiresDrainBeforeTransition = false;
                LastDrainFailure = null;
                return new AutomationTransitionDrainResult(
                    new AutomationControlResult { Accepted = true, State = AutomationRunnerState.Cancelled });
            }

            if (!NextResult.Accepted)
            {
                LastDrainFailure = NextResult;
                DrainFailed?.Invoke(this, new AutomationTestbenchDrainFailedEventArgs(NextResult));
                return new AutomationTransitionDrainResult(NextResult);
            }

            RequiresDrainBeforeTransition = false;
            LastDrainFailure = null;
            return new AutomationTransitionDrainResult(NextResult);
        }
    }
}
