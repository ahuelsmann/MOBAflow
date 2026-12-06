#if WINDOWS
// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.MOBAflow;

using Moba.Backend.Interface;
using Moba.Domain;
using Moba.MOBAflow.Service;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Interface;
using Moba.SharedUI.ViewModel;
using Moba.Test.Helpers;
using Moba.TrackLibrary.PikoA;
using Moba.TrackPlan.Editor;

using Moq;

[TestFixture]
internal static class TrackPlanSolutionBinderHistoryTests
{
    [Test]
    public static async Task UndoAndRedo_SyncProjectTrackPlan_AndTriggerExactlyOneSavePerReplayStep()
    {
        var io = TestFileServices.CreateMock();
        var saveCount = 0;
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "binder-history.json"))
            .Callback(() => Interlocked.Increment(ref saveCount))
            .ReturnsAsync((true, "binder-history.json", (string?)null));

        var project = new Project { Name = "Main" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [project] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "binder-history.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        var segment = new PlacedSegment(new G231(), 40, 50, 0);
        Assert.That(project.TrackPlan, Is.Null);
        editorService.PlaceSegment(segment, snapEnabled: false);
        await WaitUntilAsync(() => saveCount >= 1 && session.SolutionSaveState == SolutionSaveState.Saved).ConfigureAwait(false);
        var savesAfterPlace = saveCount;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.TrackPlan?.Segments, Has.Count.EqualTo(1));
            Assert.That(editorService.IsDirty, Is.False);
        }

        // Undo must restore EditableTrackPlan and reset Project.TrackPlan to null with a single save (no double save).
        Assert.That(session.History.Undo(), Is.True);
        await WaitUntilAsync(() => saveCount >= savesAfterPlace + 1 && !editorService.IsDirty).ConfigureAwait(false);
        await Task.Delay(50).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments, Is.Empty);
            Assert.That(project.TrackPlan, Is.Null);
            Assert.That(editorService.IsDirty, Is.False);
            Assert.That(saveCount, Is.EqualTo(savesAfterPlace + 1), "Replay must save exactly once.");
        }

        // Redo must restore both EditableTrackPlan and Project.TrackPlan with a single save.
        Assert.That(session.History.Redo(), Is.True);
        await WaitUntilAsync(() => saveCount >= savesAfterPlace + 2 && !editorService.IsDirty).ConfigureAwait(false);
        await Task.Delay(50).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments, Has.Count.EqualTo(1));
            Assert.That(project.TrackPlan?.Segments.Select(s => s.Id), Is.EqualTo(new[] { segment.Segment.No }));
            Assert.That(editorService.IsDirty, Is.False);
            Assert.That(saveCount, Is.EqualTo(savesAfterPlace + 2), "Redo must save exactly once.");
        }
    }

    [Test]
    public static void SwitchingProjects_HydratesPlanWithoutRecordingHistory_AndPreservesSharedHistory()
    {
        var segA = new PlacedSegment(new G231(), 10, 20, 0);
        var segB = new PlacedSegment(new G231(), 300, 400, 0);
        var projectA = new Project { Name = "A" };
        var projectB = new Project
        {
            Name = "B",
            TrackPlan = TrackPlanEditorDocument.FromData(TrackPlanTestGeometry.Catalog, (PlacedSegment[])[segB], (PortConnection[])[]).ToDomainDocument()
        };

        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA, projectB] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            TestFileServices.CreateMock().Object);

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        editorService.PlaceSegment(segA, snapEnabled: false);
        Assert.That(session.History.UndoCount, Is.EqualTo(1));

        // Switching to Project B hydrates segB without adding a history step
        session.SelectedProject = session.SolutionViewModel!.Projects[1];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments.Single().Segment.No, Is.EqualTo(segB.Segment.No));
            Assert.That(session.History.UndoCount, Is.EqualTo(1));
        }

        // Undoing Project A's edit while B is selected restores Project A.TrackPlan to null without overwriting B's canvas
        Assert.That(session.History.Undo(), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(projectA.TrackPlan, Is.Null);
            Assert.That(plan.Segments.Single().Segment.No, Is.EqualTo(segB.Segment.No));
        }

        // Switching back to Project A shows the undone (empty) plan
        session.SelectedProject = session.SolutionViewModel.Projects[0];
        Assert.That(plan.Segments, Is.Empty);
    }

    [Test]
    public static async Task OwnerlessHistoryStep_DoesNotClearEditorDirty_AndFailedReplayKeepsDirtyUntilSaved()
    {
        var io = TestFileServices.CreateMock();
        var shouldFailSave = true;
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "dirty-check.json"))
            .ReturnsAsync(() => shouldFailSave
                ? (false, "dirty-check.json", "Simulated disk full")
                : (true, "dirty-check.json", (string?)null));

        var project = new Project { Name = "Main" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [project] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "dirty-check.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        // Place segment while persistence fails -> editor remains dirty
        editorService.PlaceSegment(new PlacedSegment(new G231(), 10, 20, 0), snapEnabled: false);
        var initialSaveFailed = await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.NotSaved).ConfigureAwait(false);
        var dirtyAfterInitialFailure = editorService.IsDirty;

        // Perform an ownerless edit (solution rename) and undo it while persistence has not saved -> TrackPlan dirty flag must NOT clear.
        session.SolutionViewModel!.Name = "Renamed Solution";
        session.History.CommitCoalescing();
        await Task.Delay(30).ConfigureAwait(false);
        var ownerlessUndone = session.History.Undo();
        await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.NotSaved).ConfigureAwait(false);
        var dirtyAfterOwnerlessUndo = editorService.IsDirty;

        // Undo the TrackPlan edit while SaveAsync fails -> editor remains dirty; retrying Save without another edit clears IsDirty.
        var trackPlanUndone = session.History.Undo();
        var replayFailed = await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.NotSaved).ConfigureAwait(false);
        var dirtyAfterFailedReplay = editorService.IsDirty;

        shouldFailSave = false;
        await session.SaveSolutionInternalAsync().ConfigureAwait(false);
        var retrySaved = await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.Saved && !editorService.IsDirty)
            .ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(initialSaveFailed, Is.True);
            Assert.That(dirtyAfterInitialFailure, Is.True);
            Assert.That(ownerlessUndone, Is.True);
            Assert.That(dirtyAfterOwnerlessUndo, Is.True, "Undoing an ownerless edit must not clear editor IsDirty.");
            Assert.That(trackPlanUndone, Is.True);
            Assert.That(replayFailed, Is.True);
            Assert.That(dirtyAfterFailedReplay, Is.True, "Failed replay save must leave editor IsDirty true.");
            Assert.That(retrySaved, Is.True);
            Assert.That(editorService.IsDirty, Is.False);
        }
    }

    [Test]
    public static async Task Disconnect_AcrossProjectSwitchAndSave_DoesNotReconnectImplicitly()
    {
        var io = TestFileServices.CreateMock();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "disconnect-switch.json"))
            .ReturnsAsync((true, "disconnect-switch.json", (string?)null));

        var projectA = new Project { Name = "A" };
        var projectB = new Project { Name = "B" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA, projectB] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "disconnect-switch.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        var first = new PlacedSegment(new G231(), 0, 0, 0);
        var second = new PlacedSegment(new G231(), 230.93, 0, 0);
        editorService.PlaceSegment(first, snapEnabled: false);
        editorService.PlaceSegment(second, snapEnabled: true);
        editorService.Select(first.Segment.No);
        editorService.DisconnectSelectedTrack();
        Assert.That(plan.Connections, Is.Empty);

        // Switch away to B and back to A, then save: recorded empty connections must remain empty.
        session.SelectedProject = session.SolutionViewModel!.Projects[1];
        session.SelectedProject = session.SolutionViewModel.Projects[0];
        await session.SaveSolutionInternalAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Connections, Is.Empty);
            Assert.That(projectA.TrackPlan?.Connections, Is.Empty);
        }
    }

    [Test]
    public static void ClearingSelectedProject_ClearsActiveTrackPlan()
    {
        var project = new Project { Name = "Main" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [project] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            TestFileServices.CreateMock().Object);

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        editorService.PlaceSegment(new PlacedSegment(new G231(), 10, 20, 0), snapEnabled: false);
        Assert.That(plan.Segments, Has.Count.EqualTo(1));

        session.SelectedProject = null;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments, Is.Empty);
            Assert.That(editorService.IsDirty, Is.False);
        }
    }

    [Test]
    public static async Task DelayedPreReplaySave_FollowedByFailedReplaySave_KeepsDirtyUntilRetrySucceeds()
    {
        var firstSaveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstSave = new TaskCompletionSource<(bool, string?, string?)>();
        var saveCall = 0;
        var shouldFailNextSave = false;

        var io = TestFileServices.CreateMock();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "overlap.json"))
            .Returns(() =>
            {
                var call = Interlocked.Increment(ref saveCall);
                if (call == 1)
                {
                    firstSaveStarted.TrySetResult();
                    return releaseFirstSave.Task;
                }

                return Task.FromResult<(bool, string?, string?)>(shouldFailNextSave
                    ? (false, "overlap.json", "Simulated disk full")
                    : (true, "overlap.json", null));
            });

        var project = new Project { Name = "Main" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [project] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "overlap.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        // Start initial save #1 (snapshotting ChangeVersion 1), then hold it open inside SaveAsync.
        editorService.PlaceSegment(new PlacedSegment(new G231(), 10, 20, 0), snapEnabled: false);
        await firstSaveStarted.Task.ConfigureAwait(false);

        // Fail replay save #2, and release pre-replay save #1 right when Undo mutates _plan (before save #2 starts).
        shouldFailNextSave = true;
        plan.PlanChanged += OnReplayPlanChanged;
        void OnReplayPlanChanged(object? sender, EventArgs e)
        {
            plan.PlanChanged -= OnReplayPlanChanged;
            releaseFirstSave.TrySetResult((true, "overlap.json", null));
        }

        var undone = session.History.Undo();
        var replaySaveFailed = await WaitUntilAsync(() => saveCall >= 2 && session.SolutionSaveState == SolutionSaveState.NotSaved).ConfigureAwait(false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(undone, Is.True);
            Assert.That(
                replaySaveFailed,
                Is.True,
                "Replay save #2 should fail and transition to NotSaved before retry.");

            // Neither pre-replay save #1 completing with Saved nor failed replay save #2 may mark the undone plan clean.
            Assert.That(editorService.IsDirty, Is.True);
        }

        // Retry save succeeds -> clears IsDirty for the undone version.
        shouldFailNextSave = false;
        await session.SaveSolutionInternalAsync().ConfigureAwait(false);
        Assert.That(
            await WaitUntilAsync(() => saveCall >= 3 && session.SolutionSaveState == SolutionSaveState.Saved && !editorService.IsDirty)
                .ConfigureAwait(false),
            Is.True,
            "Retry save #3 should complete and clear editor IsDirty.");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(saveCall, Is.EqualTo(3));
            Assert.That(editorService.IsDirty, Is.False);
        }
    }

    [Test]
    public static async Task ProjectSwitchDuringActiveDrag_DoesNotPersistUncommittedMove_AndRestoresPreDragPlan()
    {
        var saveCount = 0;
        var io = TestFileServices.CreateMock();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "drag-switch.json"))
            .Callback(() => Interlocked.Increment(ref saveCount))
            .ReturnsAsync((true, "drag-switch.json", (string?)null));

        var segA = new PlacedSegment(new G231(), 10, 20, 0);
        var segB = new PlacedSegment(new G231(), 300, 400, 0);
        var projectA = new Project { Name = "A" };
        var projectB = new Project
        {
            Name = "B",
            TrackPlan = TrackPlanEditorDocument.FromData(TrackPlanTestGeometry.Catalog, (PlacedSegment[])[segB], (PortConnection[])[]).ToDomainDocument()
        };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA, projectB] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "drag-switch.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        editorService.PlaceSegment(segA, snapEnabled: false);
        Assert.That(await WaitUntilAsync(() => saveCount >= 1 && !editorService.IsDirty).ConfigureAwait(false), Is.True);
        var savesBeforeDrag = saveCount;

        // Start drag and move without completing the gesture: neither Project.TrackPlan nor disk save receives the intermediate frame.
        var group = new HashSet<Guid> { segA.Segment.No };
        editorService.BeginGesture();
        editorService.MoveGroup(group, 80, 90);
        await Task.Delay(30).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(projectA.TrackPlan?.Segments.Single().X, Is.EqualTo(10));
            Assert.That(saveCount, Is.EqualTo(savesBeforeDrag));
            Assert.That(session.History.UndoCount, Is.EqualTo(1));
        }

        // Switch away to Project B mid-drag, then emit trailing drag completion, then switch back to Project A.
        session.SelectedProject = session.SolutionViewModel!.Projects[1];
        editorService.MoveGroup(group, 50, 50);
        editorService.CompleteMove(segA.Segment.No, group, snapEnabled: false);
        session.SelectedProject = session.SolutionViewModel.Projects[0];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments.Single().X, Is.EqualTo(10));
            Assert.That(plan.Segments.Single().Y, Is.EqualTo(20));
            Assert.That(projectA.TrackPlan?.Segments.Single().X, Is.EqualTo(10));
            Assert.That(saveCount, Is.EqualTo(savesBeforeDrag));
            Assert.That(session.History.UndoCount, Is.EqualTo(1));
        }
    }

    [Test]
    public static async Task QueuedAutosaveDuringActiveDrag_DoesNotCommitOrPersistUncommittedMove()
    {
        var firstSaveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstSave = new TaskCompletionSource<(bool, string?, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saveCall = 0;
        double? secondSavePersistedX = null;

        var io = TestFileServices.CreateMock();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "queued-drag.json"))
            .Returns((Solution snapshot, string _) =>
            {
                var call = Interlocked.Increment(ref saveCall);
                if (call == 1)
                {
                    firstSaveStarted.TrySetResult();
                    return releaseFirstSave.Task;
                }

                secondSavePersistedX = snapshot.Projects[0].TrackPlan?.Segments.Single().X;
                return Task.FromResult<(bool, string?, string?)>((true, "queued-drag.json", null));
            });

        var segA = new PlacedSegment(new G231(), 10, 20, 0);
        var segB = new PlacedSegment(new G231(), 300, 400, 0);
        var projectA = new Project { Name = "A" };
        var projectB = new Project
        {
            Name = "B",
            TrackPlan = TrackPlanEditorDocument.FromData(TrackPlanTestGeometry.Catalog, (PlacedSegment[])[segB], (PortConnection[])[]).ToDomainDocument()
        };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA, projectB] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "queued-drag.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        // Start save #1 and hold it open.
        editorService.PlaceSegment(segA, snapEnabled: false);
        await firstSaveStarted.Task.ConfigureAwait(false);

        // Start drag and move segment mid-drag, then trigger a queued autosave #2 while dragging.
        var group = new HashSet<Guid> { segA.Segment.No };
        editorService.BeginGesture();
        editorService.MoveGroup(group, 80, 90);
        session.SolutionViewModel!.Projects[0].Name = "A-renamed"; // queues autosave #2 behind save #1
        session.History.CommitCoalescing();

        releaseFirstSave.TrySetResult((true, "queued-drag.json", null));
        Assert.That(
            await WaitUntilAsync(() => saveCall >= 2 && session.SolutionSaveState == SolutionSaveState.Saved).ConfigureAwait(false),
            Is.True,
            "Queued autosave #2 should finish while drag remains active.");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(secondSavePersistedX, Is.EqualTo(10), "Queued autosave mid-drag must persist pre-drag coordinates, never intermediate frames.");
            Assert.That(editorService.IsGestureActive, Is.True, "Queued autosave must not commit or abort the ongoing drag gesture.");
            Assert.That(projectA.TrackPlan?.Segments.Single().X, Is.EqualTo(10));
        }

        // Switching to Project B mid-drag and back to Project A restores the pre-drag plan cleanly.
        session.SelectedProject = session.SolutionViewModel.Projects[1];
        session.SelectedProject = session.SolutionViewModel.Projects[0];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments.Single().X, Is.EqualTo(10));
            Assert.That(projectA.TrackPlan?.Segments.Single().X, Is.EqualTo(10));
        }
    }

    [Test]
    public static async Task FailedAutosaveOnOrdinaryEdit_ThenManualSaveRetry_ClearsEditorIsDirty()
    {
        var saveCall = 0;
        var shouldFailNextSave = true;
        var io = TestFileServices.CreateMock();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "retry-ordinary.json"))
            .Returns(() =>
            {
                var call = Interlocked.Increment(ref saveCall);
                if (call == 1 && shouldFailNextSave)
                {
                    return Task.FromResult<(bool, string?, string?)>((false, null, "disk full"));
                }

                return Task.FromResult<(bool, string?, string?)>((true, "retry-ordinary.json", null));
            });

        var projectA = new Project { Name = "A" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "retry-ordinary.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        // Ordinary placement autosave #1 fails -> NotSaved & editor stays dirty.
        editorService.PlaceSegment(new PlacedSegment(new G231(), 25, 35, 0), snapEnabled: false);
        var firstSaveFailed = await WaitUntilAsync(() => saveCall >= 1 && session.SolutionSaveState == SolutionSaveState.NotSaved).ConfigureAwait(false);
        var dirtyAfterFailure = editorService.IsDirty;
        var versionBeforeRetry = editorService.ChangeVersion;

        // Later manual Save succeeds for the SAME editor ChangeVersion -> IsDirty must clear to false.
        shouldFailNextSave = false;
        await session.SaveSolutionInternalAsync().ConfigureAwait(false);
        var retrySaved = await WaitUntilAsync(() => saveCall >= 2 && session.SolutionSaveState == SolutionSaveState.Saved && !editorService.IsDirty)
            .ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(firstSaveFailed, Is.True);
            Assert.That(dirtyAfterFailure, Is.True);
            Assert.That(retrySaved, Is.True, "Manual Save retry of a failed ordinary edit must clear TrackPlanEditorService.IsDirty.");
            Assert.That(editorService.ChangeVersion, Is.EqualTo(versionBeforeRetry));
            Assert.That(editorService.IsDirty, Is.False);
            Assert.That(projectA.TrackPlan?.Segments, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public static async Task InterruptedMoveWithHeal_PublishesOnceViaBinder_AndUndoPlacementPreservesHealedConnection()
    {
        var savedDocuments = new List<(int Segments, int Connections)>();
        var io = TestFileServices.CreateMock();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "interrupted-heal.json"))
            .Returns((Solution snapshot, string _) =>
            {
                var doc = snapshot.Projects[0].TrackPlan;
                savedDocuments.Add((doc?.Segments.Count ?? 0, doc?.Connections.Count ?? 0));
                return Task.FromResult<(bool, string?, string?)>((true, "interrupted-heal.json", null));
            });

        var projectA = new Project { Name = "A" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "interrupted-heal.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        var first = new PlacedSegment(new G231(), 0, 0, 0);
        var second = new PlacedSegment(new G231(), 500, 0, 0);
        var third = new PlacedSegment(new G231(), 0, 300, 0);
        editorService.PlaceSegment(first, snapEnabled: false);
        editorService.PlaceSegment(second, snapEnabled: false);
        var savesBeforeInterruptedMove = savedDocuments.Count;

        // Drag second track so PortA touches first track's PortB (230.93, 0), then interrupt with PlaceSegment.
        var movingGroup = new HashSet<Guid> { second.Segment.No };
        editorService.Select(second.Segment.No);
        editorService.BeginGesture();
        editorService.MoveGroup(movingGroup, 230.93 - 500, 0);
        var savesDuringMovePreview = savedDocuments.Count;
        editorService.PlaceSegment(third, snapEnabled: false);

        var allSavesDone = await WaitUntilAsync(() => savedDocuments.Count >= savesBeforeInterruptedMove + 2 && session.SolutionSaveState == SolutionSaveState.Saved)
            .ConfigureAwait(false);
        var moveSnapshotSaved = savedDocuments[savesBeforeInterruptedMove];
        var placeSnapshotSaved = savedDocuments[^1];

        var undidPlace = session.History.Undo();
        await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.Saved).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(savesDuringMovePreview, Is.EqualTo(savesBeforeInterruptedMove));
            Assert.That(allSavesDone, Is.True);
            Assert.That(moveSnapshotSaved, Is.EqualTo((2, 1)), "Interrupted move+heal must publish once atomically with (2 segments, 1 healed connection).");
            Assert.That(placeSnapshotSaved, Is.EqualTo((3, 1)), "Subsequent placement persists (3 segments, 1 connection).");
            Assert.That(undidPlace, Is.True);
            Assert.That(plan.Segments, Has.Count.EqualTo(2));
            Assert.That(plan.Connections, Has.Count.EqualTo(1));
            Assert.That(projectA.TrackPlan?.Connections, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public static async Task InFlightSaveCompletingDuringZeroNetDrag_ClearsDirtyWhenReturnedToStart()
    {
        var firstSaveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstSave = new TaskCompletionSource<(bool, string?, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var io = TestFileServices.CreateMock();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "in-flight-zero-drag.json"))
            .Returns((Solution _, string _) =>
            {
                firstSaveStarted.TrySetResult();
                return releaseFirstSave.Task;
            });

        var projectA = new Project { Name = "A" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "in-flight-zero-drag.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        var seg = new PlacedSegment(new G231(), 100, 100, 0);
        editorService.PlaceSegment(seg, snapEnabled: false);
        await firstSaveStarted.Task.ConfigureAwait(false);
        var committedBeforeDrag = editorService.CommittedVersion;

        // Start drag while save #1 is still in flight (IsDirty is true), emit preview frame, then let save #1 complete mid-drag.
        var movingGroup = new HashSet<Guid> { seg.Segment.No };
        editorService.BeginGesture();
        editorService.MoveGroup(movingGroup, 45, 25);
        releaseFirstSave.TrySetResult((true, "in-flight-zero-drag.json", null));
        var saveCompletedMidDrag = await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.Saved).ConfigureAwait(false);
        var dirtyWhileStillDisplaced = editorService.IsDirty;

        // Drag back to exact start -> zero net delta must reconcile IsDirty to false!
        editorService.MoveGroup(movingGroup, -45, -25);
        editorService.CompleteMove(seg.Segment.No, movingGroup, snapEnabled: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(saveCompletedMidDrag, Is.True);
            Assert.That(dirtyWhileStillDisplaced, Is.True);
            Assert.That(editorService.CommittedVersion, Is.EqualTo(committedBeforeDrag));
            Assert.That(editorService.IsDirty, Is.False, "Zero-net drag after pre-drag save completed mid-drag must clear IsDirty.");
            Assert.That(session.History.UndoCount, Is.EqualTo(1));
        }
    }

    [Test]
    public static async Task ExternalTrackPlanReplacement_OnActiveProject_SkipsUndoAndDoesNotOverwriteOnSave()
    {
        TrackPlanDocument? lastSavedDocument = null;
        var io = TestFileServices.CreateMock();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "external-active.json"))
            .Returns((Solution snapshot, string _) =>
            {
                lastSavedDocument = snapshot.Projects[0].TrackPlan;
                return Task.FromResult<(bool, string?, string?)>((true, "external-active.json", null));
            });

        var projectA = new Project { Name = "A" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "external-active.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        // User places a segment while projectA stays selected, then autosave finishes.
        editorService.PlaceSegment(new PlacedSegment(new G231(), 10, 20, 0), snapEnabled: false);
        await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.Saved).ConfigureAwait(false);

        // External code replaces projectA.TrackPlan directly while projectA stays active.
        var externalPlan = new TrackPlanDocument
        {
            LibraryId = TrackPlanTestGeometry.Catalog.LibraryId,
            Segments =
            [
                new TrackPlanSegment
                {
                    Id = Guid.NewGuid(),
                    Code = "G231",
                    LibraryId = TrackPlanTestGeometry.Catalog.LibraryId,
                    X = 777,
                    Y = 888,
                    RotationDegrees = 0
                }
            ]
        };
        projectA.TrackPlan = externalPlan;

        // Undo skips stale entry cleanly, and subsequent Save + regular edits must NOT overwrite externalPlan with stale _plan.
        var staleUndone = session.History.Undo();
        var skipMessage = session.History.StatusMessage;
        await session.SaveSolutionInternalAsync().ConfigureAwait(false);
        var savedAfterSkipX = lastSavedDocument?.Segments.Single().X;

        // Regular placement, rotation, and drag completion while externalPlan differs must not clobber externalPlan.
        var historyCountBeforeEdits = session.History.UndoCount;
        var staleId = plan.Segments[0].Segment.No;
        var staleGroup = new HashSet<Guid> { staleId };
        editorService.PlaceSegment(new PlacedSegment(new G231(), 200, 300, 0), snapEnabled: false);
        editorService.Select(staleId);
        editorService.RotateSelectedTrack(90);
        editorService.BeginGesture();
        editorService.MoveGroup(staleGroup, 20, 20);
        editorService.CompleteMove(staleId, staleGroup, snapEnabled: false);
        await session.SaveSolutionInternalAsync().ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(staleUndone, Is.False);
            Assert.That(skipMessage, Is.Not.Null.And.Not.Empty);
            Assert.That(savedAfterSkipX, Is.EqualTo(777));
            Assert.That(session.History.UndoCount, Is.EqualTo(historyCountBeforeEdits));
            Assert.That(ReferenceEquals(projectA.TrackPlan, externalPlan), Is.True, "Regular edits and saves after external replacement must not overwrite projectA.TrackPlan.");
            Assert.That(lastSavedDocument?.Segments.Single().X, Is.EqualTo(777));
        }
    }

    [Test]
    public static async Task InactiveProjectUndo_PreservesActiveProjectSyncAndAutosavesActiveEdit()
    {
        var savedBSnapshots = new List<(double X, double Rotation)>();
        var io = TestFileServices.CreateMock();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "inactive-undo-sync.json"))
            .Returns((Solution snapshot, string _) =>
            {
                if (snapshot.Projects[1].TrackPlan?.Segments.FirstOrDefault() is { } bSeg)
                {
                    savedBSnapshots.Add((bSeg.X, bSeg.RotationDegrees));
                }

                return Task.FromResult<(bool, string?, string?)>((true, "inactive-undo-sync.json", null));
            });

        var projectA = new Project { Name = "A" };
        var projectB = new Project { Name = "B" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA, projectB] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "inactive-undo-sync.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        // Step 1 on projectA, then switch to projectB and place + save segB.
        var segA = new PlacedSegment(new G231(), 10, 20, 0);
        editorService.PlaceSegment(segA, snapEnabled: false);
        editorService.PlaceSegment(new PlacedSegment(new G231(), 250, 20, 0), snapEnabled: false);
        await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.Saved).ConfigureAwait(false);

        session.SelectedProject = session.SolutionViewModel!.Projects[1];
        var segB = new PlacedSegment(new G231(), 50, 60, 0);
        editorService.PlaceSegment(segB, snapEnabled: false);
        await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.Saved).ConfigureAwait(false);
        var bSavesBeforeInactiveUndo = savedBSnapshots.Count;

        // Record an edit on projectA AFTER segB so top of history belongs to projectA.
        session.SelectedProject = session.SolutionViewModel.Projects[0];
        var segAExtra = new PlacedSegment(new G231(), 90, 90, 0);
        editorService.PlaceSegment(segAExtra, snapEnabled: false);
        await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.Saved).ConfigureAwait(false);

        // Switch back to projectB so active canvas is B (`segB`) while top undo entry belongs to projectA (`segAExtra`).
        session.SelectedProject = session.SolutionViewModel.Projects[1];
        bSavesBeforeInactiveUndo = savedBSnapshots.Count;

        var undidAInBackground = session.History.Undo();
        await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.Saved).ConfigureAwait(false);
        var canSnapshotBAfterInactiveUndo = editorService.CanSnapshotCommittedProjectPlan(projectB);

        // Next ordinary edit on B (rotate segB to 90 deg) must immediately push B's updated state in its VERY FIRST autosave!
        var countBeforeBEdit = savedBSnapshots.Count;
        editorService.Select(segB.Segment.No);
        editorService.RotateSelectedTrack(90);
        var savedAfterBEdit = await WaitUntilAsync(() => savedBSnapshots.Count > countBeforeBEdit && session.SolutionSaveState == SolutionSaveState.Saved)
            .ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undidAInBackground, Is.True);
            Assert.That(projectA.TrackPlan?.Segments, Has.Count.EqualTo(2));
            Assert.That(canSnapshotBAfterInactiveUndo, Is.True, "Undoing inactive projectA must preserve active projectB sync marker.");
            Assert.That(savedAfterBEdit, Is.True);
            Assert.That(savedBSnapshots[countBeforeBEdit], Is.EqualTo((50.0, 90.0)), "Very first autosave of B after background undo of A must contain B's new rotation.");
            Assert.That(editorService.IsDirty, Is.False);
            Assert.That(bSavesBeforeInactiveUndo, Is.GreaterThan(0));
        }
    }

    [Test]
    public static async Task ExternalTrackPlanReplacement_AfterFailedSave_DoesNotClearDirtyOnSubsequentSave()
    {
        var shouldFailSave = true;
        var io = TestFileServices.CreateMock();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "external-failed-save.json"))
            .ReturnsAsync(() => shouldFailSave
                ? (false, "external-failed-save.json", "Simulated disk full")
                : (true, "external-failed-save.json", (string?)null));

        var projectA = new Project { Name = "A" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "external-failed-save.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        // Ordinary edit autosave fails (snapshotted version recorded, save NotSaved, editor IsDirty).
        editorService.PlaceSegment(new PlacedSegment(new G231(), 10, 20, 0), snapEnabled: false);
        var failedInitialSave = await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.NotSaved).ConfigureAwait(false);
        var dirtyAfterFailure = editorService.IsDirty;

        // Externally replace projectA.TrackPlan, then manually Save successfully -> persists externalPlan without marking stale canvas clean!
        var externalPlan = new TrackPlanDocument
        {
            LibraryId = TrackPlanTestGeometry.Catalog.LibraryId,
            Segments =
            [
                new TrackPlanSegment
                {
                    Id = Guid.NewGuid(),
                    Code = "G231",
                    LibraryId = TrackPlanTestGeometry.Catalog.LibraryId,
                    X = 650,
                    Y = 750,
                    RotationDegrees = 0
                }
            ]
        };
        projectA.TrackPlan = externalPlan;

        shouldFailSave = false;
        await session.SaveSolutionInternalAsync().ConfigureAwait(false);
        var manualSaveSucceeded = await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.Saved).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failedInitialSave, Is.True);
            Assert.That(dirtyAfterFailure, Is.True);
            Assert.That(manualSaveSucceeded, Is.True);
            Assert.That(ReferenceEquals(projectA.TrackPlan, externalPlan), Is.True);
            Assert.That(editorService.IsDirty, Is.True, "Saving an externally replaced TrackPlan must NOT clear IsDirty on the stale canvas.");
        }
    }

    [Test]
    public static async Task GestureCompleted_AfterExternalReplacementMidGesture_RejectsAndPreservesIsDirty()
    {
        var io = TestFileServices.CreateMock();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "external-mid-gesture.json"))
            .ReturnsAsync((true, "external-mid-gesture.json", (string?)null));

        var projectA = new Project { Name = "A" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "external-mid-gesture.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        var seg = new PlacedSegment(new G231(), 10, 20, 0);
        editorService.PlaceSegment(seg, snapEnabled: false);
        await WaitUntilAsync(() => session.SolutionSaveState == SolutionSaveState.Saved).ConfigureAwait(false);
        var historyBeforeGesture = session.History.UndoCount;

        // Start a rotation gesture from a clean plan and displace it, then externally replace projectA.TrackPlan mid-gesture.
        editorService.Select(seg.Segment.No);
        editorService.BeginGesture();
        editorService.SetSelectedTrackRotation(45);

        var externalPlan = new TrackPlanDocument
        {
            LibraryId = TrackPlanTestGeometry.Catalog.LibraryId,
            Segments =
            [
                new TrackPlanSegment
                {
                    Id = Guid.NewGuid(),
                    Code = "G231",
                    LibraryId = TrackPlanTestGeometry.Catalog.LibraryId,
                    X = 400,
                    Y = 500,
                    RotationDegrees = 0
                }
            ]
        };
        projectA.TrackPlan = externalPlan;

        editorService.CompleteGesture();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.UndoCount, Is.EqualTo(historyBeforeGesture));
            Assert.That(ReferenceEquals(projectA.TrackPlan, externalPlan), Is.True);
            Assert.That(plan.Segments[0].RotationDegrees, Is.EqualTo(45));
            Assert.That(editorService.IsDirty, Is.True, "Rejected gesture after external replacement must keep IsDirty true for the displaced canvas.");
        }
    }

    [Test]
    public static async Task QueuedAutosaveSnapshottedDuringZeroNetDrag_ClearsDirtyWhenReturnedToStart()
    {
        var firstSaveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstSave = new TaskCompletionSource<(bool, string?, string?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var saveCall = 0;
        double? secondSavePersistedX = null;

        var io = TestFileServices.CreateMock();
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "queued-v2-zero-drag.json"))
            .Returns((Solution snapshot, string _) =>
            {
                var call = Interlocked.Increment(ref saveCall);
                if (call == 1)
                {
                    firstSaveStarted.TrySetResult();
                    return releaseFirstSave.Task;
                }

                secondSavePersistedX = snapshot.Projects[0].TrackPlan?.Segments.Single().X;
                return Task.FromResult<(bool, string?, string?)>((true, "queued-v2-zero-drag.json", null));
            });

        var projectA = new Project { Name = "A" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "queued-v2-zero-drag.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        var binder = new TrackPlanSolutionBinder(plan, editorService, session);
        binder.Activate();

        // V1: place segment -> Save #1 starts and is held open.
        var seg = new PlacedSegment(new G231(), 10, 20, 0);
        editorService.PlaceSegment(seg, snapEnabled: false);
        await firstSaveStarted.Task.ConfigureAwait(false);

        // V2: edit while Save #1 is in flight -> pushes V2 to projectA.TrackPlan and queues Save #2 (not snapshotted yet).
        var movingGroup = new HashSet<Guid> { seg.Segment.No };
        editorService.Select(seg.Segment.No);
        editorService.RotateSelectedTrack(90);
        var versionV2 = editorService.CommittedVersion;

        // Start drag BEFORE Save #2 snapshots, displace preview frame, then let Save #1 & Save #2 run mid-drag.
        editorService.BeginGesture();
        editorService.MoveGroup(movingGroup, 60, 70);
        releaseFirstSave.TrySetResult((true, "queued-v2-zero-drag.json", null));
        var secondSaveCompleted = await WaitUntilAsync(() => saveCall >= 2 && session.SolutionSaveState == SolutionSaveState.Saved)
            .ConfigureAwait(false);
        var dirtyWhileDisplaced = editorService.IsDirty;

        // Return drag to exact start -> zero net delta must reconcile IsDirty to false!
        editorService.MoveGroup(movingGroup, -60, -70);
        editorService.CompleteMove(seg.Segment.No, movingGroup, snapEnabled: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(secondSaveCompleted, Is.True);
            Assert.That(secondSavePersistedX, Is.EqualTo(10), "Queued Save #2 during drag must persist committed V2 without displaced coordinates.");
            Assert.That(dirtyWhileDisplaced, Is.True);
            Assert.That(editorService.CommittedVersion, Is.EqualTo(versionV2));
            Assert.That(editorService.IsDirty, Is.False, "Returning drag to start after queued V2 save completed mid-drag must clear IsDirty.");
        }
    }

    private static IUiDispatcher CreateDispatcher()
    {
        var dispatcher = new Mock<IUiDispatcher>();
        dispatcher.Setup(value => value.InvokeOnUi(It.IsAny<Action>())).Callback<Action>(action => action());
        dispatcher.Setup(value => value.InvokeOnUiAsync(It.IsAny<Func<Task<SolutionSaveResult>>>()))
            .Returns<Func<Task<SolutionSaveResult>>>(func => func());
        return dispatcher.Object;
    }

    private static async Task<bool> WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10).ConfigureAwait(false);
        }

        return condition();
    }
}
#endif
