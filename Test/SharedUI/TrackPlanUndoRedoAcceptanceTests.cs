// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging;

using Moba.Backend.Interface;
using Moba.Backend.Model;
using Moba.Backend.Service;
using Moba.Common.Configuration;
using Moba.Common.Events;
using Moba.Contracts.Runtime;
using Moba.Domain;
using Moba.SharedUI.Configuration;
using Moba.SharedUI.Desktop.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Moba.Test.Helpers;
using Moba.TrackLibrary.PikoA;
using Moba.TrackPlan.Editor;

using Moq;

/// <summary>
/// Cross-page acceptance tests (<c>FR-014</c>, <c>FR-015</c>, <c>SC-001</c>):
/// verifies <see cref="TrackPlanEditorService"/> and <see cref="TrackPlanViewModel"/> participate
/// in the shared <see cref="ISolutionHistoryService"/> alongside Locomotive, Journey, and EventManager edits,
/// with zero Z21 hardware sends, intact <c>InPort</c> counters, and clean project/solution isolation.
/// </summary>
[TestFixture]
internal static class TrackPlanUndoRedoAcceptanceTests
{
    [Test]
    public static async Task CrossPageEdits_LocomotiveJourneyEventManagerAndTrackPlan_UndoAndRedoInExactOrder()
    {
        var locomotive = new Locomotive { Name = "BR 110" };
        var journey = new Journey
        {
            Name = "Main Line",
            EventPlan = new JourneyEventPlan { Events = [new() { InPort = 1, Count = 2 }] }
        };
        var workflow = new Workflow { Name = "Arrival" };
        var project = new Project
        {
            Name = "Layout",
            Locomotives = [locomotive],
            Journeys = [journey],
            Workflows = [workflow]
        };

        var z21 = new Mock<IZ21>();
        z21.SetupGet(x => x.TrafficMonitor).Returns((Z21Monitor?)null);
        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 1, UseTimerFilter = false } };
        using var counters = TestRuntimes.Counters(z21.Object, settings);
        counters.Set(1, 14);
        using var runtime = TestRuntimes.Create(z21.Object, counters, new TestRuntimeOptions { Settings = settings });

        var io = TestFileServices.CreateMock();
        var saveCount = 0;
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "trackplan-multi-page.json"))
            .Callback(() => Interlocked.Increment(ref saveCount))
            .ReturnsAsync((true, "trackplan-multi-page.json", (string?)null));

        var session = TestSolutionSessions.Create(new Solution { Projects = [project] }, CreateDispatcher(), runtime, io.Object);
        session.CurrentSolutionPath = "trackplan-multi-page.json";
        var projectVm = session.SelectedProject!;
        session.SelectedJourney = projectVm.Journeys[0];

        using var library = TestWorkflowLibraries.Create(session, Mock.Of<IDialogService>());
        using var eventManager = new EventManagerViewModel(session, library);

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        using var trackPlanVm = new TrackPlanViewModel(
            editorService,
            Mock.Of<IDialogService>(),
            TestLayouts.Create(new UiSettings()));

        var z21CommandsBefore = z21.Invocations.Count(i => !i.Method.IsSpecialName);
        Assert.That(project.TrackPlan, Is.Null);

        // 1. Locomotive rename
        projectVm.Locomotives[0].Name = "BR 140";
        session.History.CommitCoalescing();

        // 2. Journey rename
        projectVm.Journeys[0].Name = "Express Line";
        session.History.CommitCoalescing();

        // 3. EventManager add
        eventManager.AddEventCommand.Execute(null);

        // 4. TrackPlan: Place first segment
        var first = new PlacedSegment(new G231(), 0, 0, 0);
        trackPlanVm.PlaceSegment(first, snapEnabled: false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments.Select(s => s.Segment.No), Is.EqualTo(new[] { first.Segment.No }));
            Assert.That(project.TrackPlan?.Segments.Select(s => s.Id), Is.EqualTo(new[] { first.Segment.No }));
            Assert.That(project.TrackPlan?.Connections, Is.Empty);
        }

        // 5. TrackPlan: Place second segment snapped to first (second.PortA -> first.PortB)
        var second = new PlacedSegment(new G231(), 230.93, 0, 0);
        trackPlanVm.PlaceSegment(second, snapEnabled: true);
        var snappedConnection = project.TrackPlan!.Connections.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments.Select(s => s.Segment.No), Is.EqualTo(new[] { first.Segment.No, second.Segment.No }));
            Assert.That(project.TrackPlan.Segments.Select(s => s.Id), Is.EqualTo(new[] { first.Segment.No, second.Segment.No }));
            Assert.That(plan.Connections, Has.Count.EqualTo(1));
            Assert.That(snappedConnection.SourceSegment, Is.EqualTo(second.Segment.No));
            Assert.That(snappedConnection.SourcePort, Is.EqualTo("PortA"));
            Assert.That(snappedConnection.TargetSegment, Is.EqualTo(first.Segment.No));
            Assert.That(snappedConnection.TargetPort, Is.EqualTo("PortB"));
        }

        // 6. TrackPlan: Grouped drag-move gesture -> single history step (total delta = (50, 20))
        var group = new HashSet<Guid> { first.Segment.No, second.Segment.No };
        trackPlanVm.BeginGesture();
        trackPlanVm.MoveGroup(group, 10, 5);
        trackPlanVm.MoveGroup(group, 20, 10);
        trackPlanVm.MoveGroup(group, 20, 5);
        trackPlanVm.CompleteMove(first.Segment.No, group, snapEnabled: false);
        var movedFirst = project.TrackPlan.Segments.Single(s => s.Id == first.Segment.No);
        var movedSecond = project.TrackPlan.Segments.Single(s => s.Id == second.Segment.No);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(movedFirst.X, Is.EqualTo(50).Within(0.01));
            Assert.That(movedFirst.Y, Is.EqualTo(20).Within(0.01));
            Assert.That(movedSecond.X, Is.EqualTo(280.93).Within(0.01));
            Assert.That(movedSecond.Y, Is.EqualTo(20).Within(0.01));
        }

        // 7. TrackPlan: Assign feedback InPort
        trackPlanVm.SelectTrack(first.Segment.No);
        trackPlanVm.AssignSelectedTrackFeedback(7);
        Assert.That(project.TrackPlan.Segments.Single(s => s.Id == first.Segment.No).InPort, Is.EqualTo(7));

        // 8. TrackPlan: Disconnect first from second
        trackPlanVm.DisconnectSelectedTrack();
        Assert.That(project.TrackPlan.Connections, Is.Empty);

        // 9. TrackPlan: Rotate first
        trackPlanVm.RotateSelectedTrack(15);
        Assert.That(project.TrackPlan.Segments.Single(s => s.Id == first.Segment.No).RotationDegrees, Is.EqualTo(15));

        // 10. TrackPlan: Delete first
        trackPlanVm.DeleteSelectedTrack();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.TrackPlan.Segments.Select(s => s.Id), Is.EqualTo(new[] { second.Segment.No }));
            Assert.That(session.History.UndoCount, Is.EqualTo(10));
        }

        var savesBeforeReplay = saveCount;

        // Undo in exact reverse order using TrackPlanViewModel, EventManagerViewModel, and session.History:
        // 10 -> Undo Delete first
        trackPlanVm.UndoCommand.Execute(null);
        var restoredFirstAfterDeleteUndo = project.TrackPlan.Segments.Single(s => s.Id == first.Segment.No);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments, Has.Count.EqualTo(2));
            Assert.That(plan.Segments.Single(s => s.Segment.No == first.Segment.No).RotationDegrees, Is.EqualTo(15));
            Assert.That(restoredFirstAfterDeleteUndo.RotationDegrees, Is.EqualTo(15));
            Assert.That(restoredFirstAfterDeleteUndo.Code, Is.EqualTo("G231"));
            Assert.That(restoredFirstAfterDeleteUndo.LibraryId, Is.EqualTo(TrackPlanTestGeometry.Catalog.LibraryId));
            Assert.That(restoredFirstAfterDeleteUndo.InPort, Is.EqualTo(7));
        }

        // 9 -> Undo Rotate first
        trackPlanVm.UndoCommand.Execute(null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments.Single(s => s.Segment.No == first.Segment.No).RotationDegrees, Is.Zero);
            Assert.That(project.TrackPlan.Segments.Single(s => s.Id == first.Segment.No).RotationDegrees, Is.Zero);
        }

        // 8 -> Undo Disconnect first
        trackPlanVm.UndoCommand.Execute(null);
        var restoredConnection = project.TrackPlan.Connections.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Connections, Has.Count.EqualTo(1));
            Assert.That(restoredConnection.SourceSegment, Is.EqualTo(second.Segment.No));
            Assert.That(restoredConnection.SourcePort, Is.EqualTo("PortA"));
            Assert.That(restoredConnection.TargetSegment, Is.EqualTo(first.Segment.No));
            Assert.That(restoredConnection.TargetPort, Is.EqualTo("PortB"));
        }

        // 7 -> Undo Assign feedback InPort
        trackPlanVm.UndoCommand.Execute(null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments.Single(s => s.Segment.No == first.Segment.No).InPort, Is.Null);
            Assert.That(project.TrackPlan.Segments.Single(s => s.Id == first.Segment.No).InPort, Is.Null);
        }

        // 6 -> Undo Grouped drag-move as ONE single step
        trackPlanVm.UndoCommand.Execute(null);
        var undoneMoveFirst = project.TrackPlan.Segments.Single(s => s.Id == first.Segment.No);
        var undoneMoveSecond = project.TrackPlan.Segments.Single(s => s.Id == second.Segment.No);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments.Single(s => s.Segment.No == first.Segment.No).X, Is.Zero);
            Assert.That(plan.Segments.Single(s => s.Segment.No == first.Segment.No).Y, Is.Zero);
            Assert.That(plan.Segments.Single(s => s.Segment.No == second.Segment.No).X, Is.EqualTo(230.93));
            Assert.That(undoneMoveFirst.X, Is.Zero);
            Assert.That(undoneMoveFirst.Y, Is.Zero);
            Assert.That(undoneMoveSecond.X, Is.EqualTo(230.93));
            Assert.That(undoneMoveSecond.Y, Is.Zero);
        }

        using (Assert.EnterMultipleScope())
        {
            // 5 -> Undo Place second
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(plan.Segments, Has.Count.EqualTo(1));
            Assert.That(plan.Connections, Is.Empty);
            Assert.That(project.TrackPlan.Segments.Select(s => s.Id), Is.EqualTo(new[] { first.Segment.No }));
            Assert.That(project.TrackPlan.Connections, Is.Empty);

            // 4 -> Undo Place first
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(plan.Segments, Is.Empty);
            Assert.That(project.TrackPlan, Is.Null);

            // 3 -> Undo EventManager add
            eventManager.UndoCommand.Execute(null);
            Assert.That(journey.EventPlan.Events, Has.Count.EqualTo(1));

            // 2 -> Undo Journey rename
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(journey.Name, Is.EqualTo("Main Line"));

            // 1 -> Undo Locomotive rename
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(locomotive.Name, Is.EqualTo("BR 110"));
            Assert.That(session.History.CanUndo, Is.False);
            Assert.That(session.History.RedoCount, Is.EqualTo(10));
        }

        // Redo steps 1..5 individually to prove exact cross-page forward order and intermediate persisted state:
        using (Assert.EnterMultipleScope())
        {
            // 1 -> Redo Locomotive rename
            Assert.That(session.History.Redo(), Is.True, "Redo step 1 should succeed.");
            Assert.That(locomotive.Name, Is.EqualTo("BR 140"));
            Assert.That(journey.Name, Is.EqualTo("Main Line"));

            // 2 -> Redo Journey rename
            Assert.That(session.History.Redo(), Is.True, "Redo step 2 should succeed.");
            Assert.That(journey.Name, Is.EqualTo("Express Line"));
            Assert.That(journey.EventPlan.Events, Has.Count.EqualTo(1));

            // 3 -> Redo EventManager add
            Assert.That(session.History.Redo(), Is.True, "Redo step 3 should succeed.");
            Assert.That(journey.EventPlan.Events, Has.Count.EqualTo(2));
            Assert.That(project.TrackPlan, Is.Null);

            // 4 -> Redo Place first
            Assert.That(session.History.Redo(), Is.True, "Redo step 4 should succeed.");
            Assert.That(plan.Segments.Select(s => s.Segment.No), Is.EqualTo(new[] { first.Segment.No }));
            Assert.That(project.TrackPlan?.Segments.Select(s => s.Id), Is.EqualTo(new[] { first.Segment.No }));
            Assert.That(project.TrackPlan?.Connections, Is.Empty);

            // 5 -> Redo Place second snapped to first
            Assert.That(session.History.Redo(), Is.True, "Redo step 5 should succeed.");
            Assert.That(plan.Segments.Select(s => s.Segment.No), Is.EqualTo(new[] { first.Segment.No, second.Segment.No }));
            Assert.That(project.TrackPlan?.Segments.Select(s => s.Id), Is.EqualTo(new[] { first.Segment.No, second.Segment.No }));
        }

        var redoneConnection = project.TrackPlan!.Connections.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(redoneConnection.SourceSegment, Is.EqualTo(second.Segment.No));
            Assert.That(redoneConnection.SourcePort, Is.EqualTo("PortA"));
            Assert.That(redoneConnection.TargetSegment, Is.EqualTo(first.Segment.No));
            Assert.That(redoneConnection.TargetPort, Is.EqualTo("PortB"));
        }

        // Redo step 6 (Grouped move) -> verify persisted domain geometry before later edits:
        var redoMove = session.History.Redo();
        var redoneMovedFirst = project.TrackPlan.Segments.Single(s => s.Id == first.Segment.No);
        var redoneMovedSecond = project.TrackPlan.Segments.Single(s => s.Id == second.Segment.No);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(redoMove, Is.True);
            Assert.That(redoneMovedFirst.X, Is.EqualTo(50).Within(0.01));
            Assert.That(redoneMovedFirst.Y, Is.EqualTo(20).Within(0.01));
            Assert.That(redoneMovedSecond.X, Is.EqualTo(280.93).Within(0.01));
            Assert.That(redoneMovedSecond.Y, Is.EqualTo(20).Within(0.01));
        }

        // Redo step 7 (Assign feedback InPort) -> verify persisted InPort before disconnect/delete:
        var redoFeedback = session.History.Redo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(redoFeedback, Is.True);
            Assert.That(project.TrackPlan.Segments.Single(s => s.Id == first.Segment.No).InPort, Is.EqualTo(7));
        }

        // Redo step 8 (Disconnect) -> verify persisted Connections cleared before rotate/delete:
        var redoDisconnect = session.History.Redo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(redoDisconnect, Is.True);
            Assert.That(project.TrackPlan.Connections, Is.Empty);
        }

        // Redo step 9 (Rotate) -> verify persisted RotationDegrees == 15 before delete:
        var redoRotate = session.History.Redo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(redoRotate, Is.True);
            Assert.That(project.TrackPlan.Segments.Single(s => s.Id == first.Segment.No).RotationDegrees, Is.EqualTo(15));
        }

        // Redo step 10 (Delete first):
        Assert.That(session.History.Redo(), Is.True, "Redo step 10 should succeed.");

        await WaitUntilAsync(() => saveCount >= savesBeforeReplay + 20).ConfigureAwait(false);

        var remainingDomainSegment = project.TrackPlan?.Segments.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(locomotive.Name, Is.EqualTo("BR 140"));
            Assert.That(journey.Name, Is.EqualTo("Express Line"));
            Assert.That(journey.EventPlan.Events, Has.Count.EqualTo(2));
            Assert.That(plan.Segments.Select(s => s.Segment.No), Is.EqualTo(new[] { second.Segment.No }));
            Assert.That(plan.Segments.Single().X, Is.EqualTo(280.93).Within(0.01));
            Assert.That(plan.Segments.Single().Y, Is.EqualTo(20).Within(0.01));
            Assert.That(remainingDomainSegment?.Id, Is.EqualTo(second.Segment.No));
            Assert.That(remainingDomainSegment?.Code, Is.EqualTo("G231"));
            Assert.That(remainingDomainSegment?.LibraryId, Is.EqualTo(TrackPlanTestGeometry.Catalog.LibraryId));
            Assert.That(remainingDomainSegment?.X, Is.EqualTo(280.93).Within(0.01));
            Assert.That(remainingDomainSegment?.Y, Is.EqualTo(20).Within(0.01));
            Assert.That(project.TrackPlan?.Connections, Is.Empty);
            Assert.That(z21.Invocations.Count(i => !i.Method.IsSpecialName), Is.EqualTo(z21CommandsBefore),
                "Replay must never emit Z21 hardware commands.");
            Assert.That(counters.GetSnapshot()[0].Count, Is.EqualTo(14UL),
                "InPort counters must remain untouched across Undo/Redo.");
            Assert.That(saveCount, Is.GreaterThanOrEqualTo(savesBeforeReplay + 20));
        }
    }

    [Test]
    public static void TrackPlanEdits_ArePreservedAcrossProjectSwitches_AndUndoRestoresOriginalProjectWithoutOverwritingActivePlan()
    {
        var projectA = new Project { Name = "Project A" };
        var projectB = new Project { Name = "Project B" };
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

        var segA = new PlacedSegment(new G231(), 10, 20, 0);
        Assert.That(projectA.TrackPlan, Is.Null);
        editorService.PlaceSegment(segA, snapEnabled: false);
        Assert.That(projectA.TrackPlan?.Segments, Has.Count.EqualTo(1));

        // Switch active project to B and load B's segment into the shared editor
        session.SelectedProject = session.SolutionViewModel!.Projects[1];
        var segB = new PlacedSegment(new G231(), 500, 600, 0);
        editorService.ApplyDocument(
            TrackPlanEditorDocument.FromData(TrackPlanTestGeometry.Catalog, (PlacedSegment[])[segB], (PortConnection[])[]),
            clearHistory: false,
            markClean: true);

        // Undo Project A's placement while Project B is selected:
        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.CanUndo, Is.True);
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(projectA.TrackPlan, Is.Null,
                "Undoing the initial placement must restore Project.TrackPlan to null.");
            Assert.That(plan.Segments.Single().Segment.No, Is.EqualTo(segB.Segment.No),
                "Undoing another project's TrackPlan edit must not overwrite the currently displayed plan.");
        }

        // Redo restores Project A's placement without clobbering Project B's active plan
        Assert.That(session.History.Redo(), Is.True);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(projectA.TrackPlan?.Segments.Select(s => s.Id), Is.EqualTo(new[] { segA.Segment.No }));
            Assert.That(plan.Segments.Single().Segment.No, Is.EqualTo(segB.Segment.No));
        }
    }

    [Test]
    public static async Task TrackPlanUndo_WhenOwningProjectWasRemovedOutsideHistory_SkipsStepWithStatusMessage()
    {
        var io = TestFileServices.CreateMock();
        var saveCount = 0;
        io.Setup(x => x.SaveAsync(It.IsAny<Solution>(), "removed-project.json"))
            .Callback(() => Interlocked.Increment(ref saveCount))
            .ReturnsAsync((true, "removed-project.json", (string?)null));

        var projectA = new Project { Name = "Project A" };
        var projectB = new Project { Name = "Project B" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA, projectB] },
            CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(),
            io.Object);
        session.CurrentSolutionPath = "removed-project.json";

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);

        editorService.PlaceSegment(new PlacedSegment(new G231(), 0, 0, 0), snapEnabled: false);
        session.SelectedProject = session.SolutionViewModel!.Projects[1];
        var activeSegment = new PlacedSegment(new G231(), 250, 0, 0);
        editorService.ApplyDocument(
            TrackPlanEditorDocument.FromData(TrackPlanTestGeometry.Catalog, (PlacedSegment[])[activeSegment], (PortConnection[])[]),
            clearHistory: false,
            markClean: true);
        session.Solution.Projects.Remove(projectA);

        await Task.Delay(50).ConfigureAwait(false);
        var savesBeforeUndo = saveCount;
        var undone = session.History.Undo();
        await Task.Delay(50).ConfigureAwait(false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undone, Is.False);
            Assert.That(session.History.CanUndo, Is.False);
            Assert.That(session.History.StatusMessage, Does.Contain("no longer exists"));
            Assert.That(plan.Segments.Select(s => s.Segment.No), Is.EqualTo(new[] { activeSegment.Segment.No }),
                "Skipped undo step must leave the active canvas untouched.");
            Assert.That(saveCount, Is.EqualTo(savesBeforeUndo),
                "Skipped undo step must trigger zero persistence saves.");
        }
    }

    [Test]
    public static void Mutations_WhenNoProjectIsSelected_AreIgnoredAndRecordNoOwnerlessHistoryStep()
    {
        var segB = new PlacedSegment(new G231(), 300, 400, 0);
        var projectA = new Project { Name = "Project A" };
        var projectB = new Project
        {
            Name = "Project B",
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

        session.SelectedProject = null;
        var orphanSegment = new PlacedSegment(new G231(), 0, 0, 0);
        editorService.PlaceSegment(orphanSegment, snapEnabled: false);
        editorService.BeginGesture();
        editorService.MoveGroup(new HashSet<Guid> { orphanSegment.Segment.No }, 20, 30);
        editorService.CompleteMove(orphanSegment.Segment.No, new HashSet<Guid> { orphanSegment.Segment.No }, snapEnabled: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments, Is.Empty);
            Assert.That(session.History.UndoCount, Is.Zero);
            Assert.That(session.History.CanUndo, Is.False);
        }

        // Selecting Project B and loading its plan leaves it completely intact with nothing to undo onto it.
        session.SelectedProject = session.SolutionViewModel!.Projects[1];
        editorService.ApplyDocument(
            TrackPlanEditorDocument.FromDomainDocument(projectB.TrackPlan!),
            clearHistory: false,
            markClean: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments.Select(s => s.Segment.No), Is.EqualTo(new[] { segB.Segment.No }));
            Assert.That(projectB.TrackPlan?.Segments.Select(s => s.Id), Is.EqualTo(new[] { segB.Segment.No }));
            Assert.That(session.History.CanUndo, Is.False);
        }
    }

    [Test]
    public static void UndoDuringActiveDrag_CancelsInProgressGesture_AndRejectsTrailingMovesUntilNextGesture()
    {
        var project = new Project { Name = "Layout" };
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
        using var trackPlanVm = new TrackPlanViewModel(
            editorService,
            Mock.Of<IDialogService>(),
            TestLayouts.Create(new UiSettings()));

        var segment = new PlacedSegment(new G231(), 0, 0, 0);
        trackPlanVm.PlaceSegment(segment, snapEnabled: false);
        trackPlanVm.SelectTrack(segment.Segment.No);
        trackPlanVm.RotateSelectedTrack(15);
        Assert.That(session.History.UndoCount, Is.EqualTo(2));

        // Begin pointer drag, move mid-gesture, then execute Undo mid-drag before releasing pointer.
        var group = new HashSet<Guid> { segment.Segment.No };
        trackPlanVm.BeginGesture();
        trackPlanVm.MoveGroup(group, 40, 20);
        trackPlanVm.UndoCommand.Execute(null);

        // Trailing MoveGroup/SetSelectedTrackRotation/CompleteMove without a new BeginGesture must be ignored.
        trackPlanVm.MoveGroup(group, 100, 50);
        trackPlanVm.SetSelectedTrackRotation(90);
        trackPlanVm.CompleteMove(segment.Segment.No, group, snapEnabled: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments.Single().X, Is.Zero);
            Assert.That(plan.Segments.Single().Y, Is.Zero);
            Assert.That(plan.Segments.Single().RotationDegrees, Is.Zero);
            Assert.That(project.TrackPlan?.Segments.Single().X, Is.Zero);
            Assert.That(project.TrackPlan?.Segments.Single().Y, Is.Zero);
            Assert.That(session.History.UndoCount, Is.EqualTo(1));
        }

        // Starting a fresh gesture works normally and is undoable.
        trackPlanVm.BeginGesture();
        trackPlanVm.MoveGroup(group, 25, 10);
        trackPlanVm.CompleteMove(segment.Segment.No, group, snapEnabled: false);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments.Single().X, Is.EqualTo(25));
            Assert.That(plan.Segments.Single().Y, Is.EqualTo(10));
            Assert.That(session.History.UndoCount, Is.EqualTo(2));
        }

        trackPlanVm.UndoCommand.Execute(null);
        Assert.That(plan.Segments.Single().X, Is.Zero);
    }

    [Test]
    public static void DeleteDuringActiveDrag_CommitsMoveThenDelete_WithNonOverlappingUndoSteps()
    {
        var project = new Project { Name = "Layout" };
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

        var segment = new PlacedSegment(new G231(), 0, 0, 0);
        editorService.PlaceSegment(segment, snapEnabled: false);
        editorService.Select(segment.Segment.No);

        var group = new HashSet<Guid> { segment.Segment.No };
        editorService.BeginGesture();
        editorService.MoveGroup(group, 40, 20);

        // Deleting mid-drag must seal/commit the in-progress move first, then delete from the dragged position.
        editorService.DeleteSelectedTrack();

        // Trailing MoveGroup/CompleteMove from pointer release must not create a second overlapping history entry.
        editorService.MoveGroup(group, 100, 50);
        editorService.CompleteMove(segment.Segment.No, group, snapEnabled: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments, Is.Empty);
            Assert.That(session.History.UndoCount, Is.EqualTo(3));
            Assert.That(session.History.UndoDescription, Is.EqualTo("Delete track G231"));
        }

        // Undo 1 restores the segment at (40, 20) with its exact move description; Undo 2 returns it cleanly to (0, 0).
        Assert.That(session.History.Undo(), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments, Has.Count.EqualTo(1));
            Assert.That(plan.Segments.Single().X, Is.EqualTo(40));
            Assert.That(plan.Segments.Single().Y, Is.EqualTo(20));
            Assert.That(session.History.UndoDescription, Is.EqualTo("Move track G231"));
        }

        Assert.That(session.History.Undo(), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments, Has.Count.EqualTo(1));
            Assert.That(plan.Segments.Single().X, Is.Zero);
            Assert.That(plan.Segments.Single().Y, Is.Zero);
        }

        var redoneMove = session.History.Redo();
        var movedX = plan.Segments.Single().X;
        var redoneDelete = session.History.Redo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(redoneMove, Is.True);
            Assert.That(movedX, Is.EqualTo(40));
            Assert.That(redoneDelete, Is.True);
            Assert.That(plan.Segments, Is.Empty);
        }
    }

    [Test]
    public static void HistoryShortcuts_WhileAContentDialogIsOpen_RunNothingOnThePage()
    {
        var runtime = new Mock<IMobaRuntime>();
        runtime.SetupGet(value => value.Current).Returns(MobaRuntimeSnapshot.Empty);
        runtime.Setup(value => value.GetTrafficPackets()).Returns(Array.Empty<Z21TrafficPacket>());
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [new Project { Name = "Original" }] },
            CreateDispatcher(),
            runtime.Object,
            TestFileServices.CreateMock().Object);
        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        using var trackPlanVm = new TrackPlanViewModel(
            editorService,
            Mock.Of<IDialogService>(),
            TestLayouts.Create(new UiSettings()));
        trackPlanVm.PlaceSegment(new PlacedSegment(new G231(), 0, 0, 0), snapEnabled: false);
        trackPlanVm.PlaceSegment(new PlacedSegment(new G231(), 300, 0, 0), snapEnabled: false);
        trackPlanVm.UndoCommand.Execute(null);
        var (undoCount, redoCount) = (session.History.UndoCount, session.History.RedoCount);

        var undo = trackPlanVm.TryHandleHistoryShortcut(HistoryShortcut.Undo, new Button(), modalDialogOpen: true);
        var redo = trackPlanVm.TryHandleHistoryShortcut(HistoryShortcut.Redo, null, modalDialogOpen: true);
        var keyDownHandled = false;
        var keyDownReported = trackPlanVm.TryHandleHistoryKeyDown(true, false, true, false, null, ref keyDownHandled, modalDialogOpen: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That((undoCount, redoCount), Is.EqualTo((1, 1)), "Fixture: one undo step and one redo step must be available.");
            Assert.That((undo, redo), Is.EqualTo((false, false)));
            Assert.That((keyDownReported, keyDownHandled), Is.EqualTo((true, false)), "The KeyDown path must also leave the key to the dialog.");
            Assert.That(plan.Segments, Has.Count.EqualTo(1));
            Assert.That((session.History.UndoCount, session.History.RedoCount), Is.EqualTo((undoCount, redoCount)));
            Assert.That((session.History.CanUndo, session.History.CanRedo), Is.EqualTo((true, true)));
        }
    }

    [Test]
    public static void HistoryShortcuts_RouteWithSingleExecution_YieldInsideTextInputs_AndTriggerShellFeedback()
    {
        using var pages = new TestRollingStockPages();
        var runtime = new Mock<IMobaRuntime>();
        runtime.SetupGet(value => value.Current).Returns(MobaRuntimeSnapshot.Empty);
        runtime.Setup(value => value.GetTrafficPackets()).Returns(Array.Empty<Z21TrafficPacket>());
        runtime.Setup(value => value.DisconnectAsync(It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        runtime.Setup(value => value.ActivateProjectAsync(It.IsAny<Project>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [new Project { Name = "Original" }] },
            CreateDispatcher(),
            runtime.Object,
            TestFileServices.CreateMock().Object);
        var eventBus = new Mock<IEventBus>().Object;
        var settings = TestSettingsPages.Create(new UiSettings(), CreateDispatcher());
        var trains = pages.GetTrainsPage(session, runtime.Object, null);
        var mainWindowVm = new MainWindowViewModel(
            runtime.Object,
            runtime.Object,
            new LocalRuntimeCommandGateway(runtime.Object),
            eventBus,
            settings,
            trains,
            pages.GetStationsPage(session, runtime.Object, eventBus, null),
            pages.GetJourneysPage(session, new LocalRuntimeCommandGateway(runtime.Object), CreateDispatcher()),
            pages.GetProjectDiagnostics(session, trains),
            pages.GetSystemStatus(eventBus, session, settings),
            session,
            Mock.Of<ILogger<MainWindowViewModel>>(),
            new NullDialogService());

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);
        using var trackPlanVm = new TrackPlanViewModel(
            editorService,
            Mock.Of<IDialogService>(),
            TestLayouts.Create(new UiSettings()));

        // Edit 1 (shell project rename) + Edits 2..4 (three TrackPlan placements -> >= 2 steps available in Undo/Redo)
        session.SelectedProject!.Name = "Renamed";
        session.History.CommitCoalescing();
        trackPlanVm.PlaceSegment(new PlacedSegment(new G231(), 0, 0, 0), snapEnabled: false);
        trackPlanVm.PlaceSegment(new PlacedSegment(new G231(), 300, 0, 0), snapEnabled: false);
        trackPlanVm.PlaceSegment(new PlacedSegment(new G231(), 600, 0, 0), snapEnabled: false);

        // Non-short-circuiting simulation of WinUI's Page Accelerator -> Page KeyDown -> RootGrid Accelerator pipeline.
        static bool DispatchFullWinUiPipeline(
            TrackPlanViewModel page,
            MainWindowViewModel shell,
            bool isShiftPressed,
            bool isZKey,
            bool isYKey,
            object? focusedElement)
        {
            var handled = false;

            // 1. Page.KeyboardAccelerators (invoked when not yet handled)
            if (!handled)
            {
                if (isZKey && !isShiftPressed)
                    handled = page.TryHandleHistoryShortcut(HistoryShortcut.Undo, focusedElement);
                else if ((isZKey && isShiftPressed) || (isYKey && !isShiftPressed))
                    handled = page.TryHandleHistoryShortcut(HistoryShortcut.Redo, focusedElement);
            }

            // 2. TrackPlanPage.HandlePageKeyDownAsync (always called when testing KeyDown fallback; checks handled)
            page.TryHandleHistoryKeyDown(isCtrlPressed: true, isShiftPressed, isZKey, isYKey, focusedElement, ref handled);

            // 3. MainWindow.RootGrid.KeyboardAccelerators (WinUI skips when child set Handled = true)
            if (!handled)
            {
                if (isZKey && !isShiftPressed)
                    handled = shell.TryHandleHistoryShortcut(HistoryShortcut.Undo, focusedElement);
                else if ((isZKey && isShiftPressed) || (isYKey && !isShiftPressed))
                    handled = shell.TryHandleHistoryShortcut(HistoryShortcut.Redo, focusedElement);
            }

            return handled;
        }

        // Direct KeyDown-only path also enforces handled & Ctrl+Shift+Z -> Redo.
        var textInputs = new object[]
        {
            new TextBox(),
            new NumberBox(),
            new PasswordBox(),
            new RichEditBox(),
            new AutoSuggestBox()
        };
        foreach (var textInput in textInputs)
        {
            var keyDownHandled = false;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(DispatchFullWinUiPipeline(trackPlanVm, mainWindowVm, isShiftPressed: false, isZKey: true, isYKey: false, textInput), Is.False);
                Assert.That(DispatchFullWinUiPipeline(trackPlanVm, mainWindowVm, isShiftPressed: false, isZKey: false, isYKey: true, textInput), Is.False);
                Assert.That(DispatchFullWinUiPipeline(trackPlanVm, mainWindowVm, isShiftPressed: true, isZKey: true, isYKey: false, textInput), Is.False);
                Assert.That(trackPlanVm.TryHandleHistoryKeyDown(true, true, true, false, textInput, ref keyDownHandled), Is.True);
                Assert.That(keyDownHandled, Is.False);
            }
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.UndoCount, Is.EqualTo(4));
            Assert.That(plan.Segments, Has.Count.EqualTo(3));
        }

        var announcements = new List<string>();
        mainWindowVm.HistoryAnnouncementRaised += (_, e) => announcements.Add(e.Text);

        // Two consecutive Ctrl+Z presses: each must undo strictly 1 step (even with 4 steps available) and raise distinct shell announcements.
        var undo1 = DispatchFullWinUiPipeline(trackPlanVm, mainWindowVm, isShiftPressed: false, isZKey: true, isYKey: false, new Button());
        var undo2 = DispatchFullWinUiPipeline(trackPlanVm, mainWindowVm, isShiftPressed: false, isZKey: true, isYKey: false, null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That((undo1, undo2), Is.EqualTo((true, true)));
            Assert.That(plan.Segments, Has.Count.EqualTo(1));
            Assert.That(session.History.UndoCount, Is.EqualTo(2));
            Assert.That(session.History.RedoCount, Is.EqualTo(2));
            Assert.That(announcements, Is.EqualTo((string[])["Undid: Place track G231", "Undid: Place track G231"]));
            Assert.That(trackPlanVm.StatusText, Is.EqualTo("Undid: Place track G231"));
        }

        // Ctrl+Y with 2 redo steps available must redo strictly 1 step (leaving RedoCount == 1).
        var redoY = DispatchFullWinUiPipeline(trackPlanVm, mainWindowVm, isShiftPressed: false, isZKey: false, isYKey: true, new Button());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(redoY, Is.True);
            Assert.That(plan.Segments, Has.Count.EqualTo(2));
            Assert.That(session.History.RedoCount, Is.EqualTo(1));
        }

        // Undo once more (back to RedoCount == 2), then test Ctrl+Shift+Z via both full pipeline and direct KeyDown fallback.
        var undidOnce = DispatchFullWinUiPipeline(trackPlanVm, mainWindowVm, isShiftPressed: false, isZKey: true, isYKey: false, null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(undidOnce, Is.True);
            Assert.That(session.History.RedoCount, Is.EqualTo(2));
        }

        var redoShiftZ = DispatchFullWinUiPipeline(trackPlanVm, mainWindowVm, isShiftPressed: true, isZKey: true, isYKey: false, null);
        var keyDownFallbackHandled = false;
        trackPlanVm.TryHandleHistoryKeyDown(isCtrlPressed: true, isShiftPressed: true, isZKey: true, isYKey: false, null, ref keyDownFallbackHandled);
        using (Assert.EnterMultipleScope())
        {
            Assert.That((redoShiftZ, keyDownFallbackHandled), Is.EqualTo((true, true)));
            Assert.That(plan.Segments, Has.Count.EqualTo(3), "Ctrl+Shift+Z must Redo cleanly in both accelerator and KeyDown paths.");
            Assert.That(session.History.CanRedo, Is.False);
            Assert.That(announcements[^2], Is.EqualTo("Redid: Place track G231"));
            Assert.That(announcements[^1], Is.EqualTo("Redid: Place track G231"));
        }

        // Still on text inputs even with steps in Undo AND Redo stacks (after 1 undo -> UndoCount == 3, RedoCount == 1):
        Assert.That(DispatchFullWinUiPipeline(trackPlanVm, mainWindowVm, isShiftPressed: false, isZKey: true, isYKey: false, null), Is.True);
        foreach (var textInput in textInputs)
        {
            using (Assert.EnterMultipleScope())
            {
                Assert.That(DispatchFullWinUiPipeline(trackPlanVm, mainWindowVm, isShiftPressed: false, isZKey: true, isYKey: false, textInput), Is.False);
                Assert.That(DispatchFullWinUiPipeline(trackPlanVm, mainWindowVm, isShiftPressed: true, isZKey: true, isYKey: false, textInput), Is.False);
                Assert.That(DispatchFullWinUiPipeline(trackPlanVm, mainWindowVm, isShiftPressed: false, isZKey: false, isYKey: true, textInput), Is.False);
            }
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.UndoCount, Is.EqualTo(3));
            Assert.That(session.History.RedoCount, Is.EqualTo(1));
        }

        // Failing subscriber during page-triggered Redo must surface in shell's Polite InfoBar (MainWindowViewModel.HistoryStatusMessage) without an announcement.
        var announcementCountBeforeFailure = announcements.Count;
        session.History.StepApplied += (_, _) => throw new InvalidOperationException("subscriber boom");
        Assert.That(() => trackPlanVm.RedoCommand.Execute(null), Throws.Nothing);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(mainWindowVm.HasHistoryStatusMessage, Is.True);
            Assert.That(mainWindowVm.HistoryStatusMessage, Does.Contain("Redo"));
            Assert.That(trackPlanVm.StatusText, Does.Contain("Redo"));
            Assert.That(announcements, Has.Count.EqualTo(announcementCountBeforeFailure));
        }

        // Dismissing the shell InfoBar clears both shell HistoryStatusMessage and TrackPlan's StatusText error;
        // a shell-triggered Undo updates TrackPlan's StatusText cleanly as well.
        mainWindowVm.DismissHistoryStatusCommand.Execute(null);
        Assert.That(trackPlanVm.StatusText, Is.EqualTo("Ready."));

        // Remove failing subscriber before verifying shell-triggered Undo clears/updates page status.
        var session2 = TestSolutionSessions.Create(
            new Solution { Projects = [new Project { Name = "Clean" }] },
            CreateDispatcher(),
            runtime.Object,
            TestFileServices.CreateMock().Object);
        var plan2 = new EditableTrackPlan();
        using var editor2 = new TrackPlanEditorService(
            plan2,
            new TrackPlanInteractionService(plan2, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session2.History,
            session2);
        using var vm2 = new TrackPlanViewModel(editor2, Mock.Of<IDialogService>(), TestLayouts.Create(new UiSettings()));
        var main2 = new MainWindowViewModel(
            runtime.Object,
            runtime.Object,
            new LocalRuntimeCommandGateway(runtime.Object),
            eventBus,
            settings,
            trains,
            pages.GetStationsPage(session2, runtime.Object, eventBus, null),
            pages.GetJourneysPage(session2, new LocalRuntimeCommandGateway(runtime.Object), CreateDispatcher()),
            pages.GetProjectDiagnostics(session2, trains),
            pages.GetSystemStatus(eventBus, session2, settings),
            session2,
            Mock.Of<ILogger<MainWindowViewModel>>(),
            new NullDialogService());

        vm2.PlaceSegment(new PlacedSegment(new G231(), 0, 0, 0), snapEnabled: false);
        vm2.HistoryStatusMessage = "Stale";
        vm2.StatusText = "Redo could not be completed.";
        main2.UndoCommand.Execute(null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(vm2.HistoryStatusMessage, Is.Null);
            Assert.That(vm2.StatusText, Is.EqualTo("Undid: Place track G231"));
        }
    }

    [Test]
    public static async Task SolutionReplacement_ClearsTrackPlanHistory_AndFailedLoadPreservesIt()
    {
        var session = TestSolutionSessions.Create(
            new Solution(),
            new StubDispatcher(),
            new StubConnectionRuntime(),
            new FailingLoadSolutionIo());

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);

        var evictedRef = RecordTrackPlanPlacementInNoInliningScope(session, editorService);
        Assert.That(session.History.UndoCount, Is.EqualTo(1));

        // Failed load throws and preserves TrackPlan history
        await Assert.ThatAsync(
            async () => await session.LoadSolutionFromPathAsync("broken.json").ConfigureAwait(false),
            Throws.InvalidOperationException).ConfigureAwait(false);
        Assert.That(session.History.UndoCount, Is.EqualTo(1));

        // Successful NewSolutionAsync clears history and allows GC of TrackPlan history closures/owners
        await session.NewSolutionAsync().ConfigureAwait(false);
        ForceGc();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.UndoCount, Is.Zero);
            Assert.That(session.History.CanUndo, Is.False);
            Assert.That(evictedRef.IsAlive, Is.False, "Clearing TrackPlan history must release closures and project owners for GC.");
        }
    }

    [Test]
    public static void ExternalTrackPlanReplacement_SkipsStaleUndoAndRedoWithStatusMessage()
    {
        var projectA = new Project { Name = "Project A" };
        var projectB = new Project { Name = "Project B" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [projectA, projectB] },
            CreateDispatcher(),
            Mock.Of<IMobaRuntime>(),
            TestFileServices.CreateMock().Object);

        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            session.History,
            session);

        // Place seg1 in Project A (step 1: null -> seg1), then move it (step 2: seg1 -> moved seg1).
        var seg = new PlacedSegment(new G231(), 10, 20, 0);
        editorService.PlaceSegment(seg, snapEnabled: false);
        var movingGroup = new HashSet<Guid> { seg.Segment.No };
        editorService.BeginGesture();
        editorService.MoveGroup(movingGroup, 50, 0);
        editorService.CompleteMove(seg.Segment.No, movingGroup, snapEnabled: false);

        // Switch to Project B, then externally replace Project A's TrackPlan outside history.
        session.SelectedProject = session.SolutionViewModel!.Projects[1];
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
                    X = 999,
                    Y = 888,
                    RotationDegrees = 0
                }
            ]
        };
        projectA.TrackPlan = externalPlan;

        var staleMoveUndone = session.History.Undo();
        var statusAfterSkippedMoveUndo = session.History.StatusMessage;
        var remainingAfterSkippedMove = session.History.UndoCount;
        var stalePlaceUndone = session.History.Undo();
        var statusAfterSkippedPlaceUndo = session.History.StatusMessage;

        // Also verify stale Redo when expected before-state was null before first placement.
        session.SelectedProject = session.SolutionViewModel.Projects[0];
        projectA.TrackPlan = null;
        editorService.ApplyDocument(new TrackPlanEditorDocument(), clearHistory: true, markClean: true);
        editorService.PlaceSegment(new PlacedSegment(new G231(), 15, 25, 0), snapEnabled: false);
        var undidFirstPlace = session.History.Undo();
        session.SelectedProject = session.SolutionViewModel.Projects[1];
        var externalAfterNull = new TrackPlanDocument { LibraryId = TrackPlanTestGeometry.Catalog.LibraryId };
        projectA.TrackPlan = externalAfterNull;

        var staleRedoApplied = session.History.Redo();
        var statusAfterSkippedRedo = session.History.StatusMessage;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(staleMoveUndone, Is.False);
            Assert.That(statusAfterSkippedMoveUndo, Is.Not.Null.And.Not.Empty);
            Assert.That(remainingAfterSkippedMove, Is.EqualTo(1));
            Assert.That(stalePlaceUndone, Is.False);
            Assert.That(statusAfterSkippedPlaceUndo, Is.Not.Null.And.Not.Empty);
            Assert.That(undidFirstPlace, Is.True);
            Assert.That(staleRedoApplied, Is.False);
            Assert.That(statusAfterSkippedRedo, Is.Not.Null.And.Not.Empty);
            Assert.That(ReferenceEquals(projectA.TrackPlan, externalAfterNull), Is.True, "Skipped Redo must leave externally created TrackPlanDocument untouched.");
        }
    }

    private sealed class StubDispatcher : IUiDispatcher
    {
        public void InvokeOnUi(Action action) => action();
        public Task InvokeOnUiAsync(Func<Task> asyncAction) => asyncAction();
        public Task<T> InvokeOnUiAsync<T>(Func<Task<T>> asyncFunc) => asyncFunc();
        public void InvokeOnUiHighPriority(Action action) => action();
        public void InvokeOnUiLowPriority(Action action) => action();
        public Task InvokeOnUiAsync(Func<Task> asyncAction, UiPriority priority) => asyncAction();
    }

    private sealed class StubConnectionRuntime : IConnectionRuntime
    {
        public Task StartAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ActivateProjectAsync(Project editableProject, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UpdateProjectAsync(Project editableProject, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectForProjectSwitchAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task RequestSystemStateAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FailingLoadSolutionIo : ISolutionIoService
    {
        public bool CanPersist => true;
        public Task<(bool success, bool userCancelled, string? error)> NewSolutionAsync(bool hasUnsavedChanges) =>
            Task.FromResult<(bool, bool, string?)>((true, false, null));
        public Task<(Solution? solution, string? path, string? error)> LoadAsync() =>
            Task.FromResult<(Solution?, string?, string?)>((null, null, "Cancelled"));
        public Task<(Solution? solution, string? path, string? error)> LoadFromPathAsync(string filePath) =>
            Task.FromResult<(Solution?, string?, string?)>((null, filePath, "Simulated read error"));
        public Task<(bool success, string? path, string? error)> SaveAsync(Solution solution, string currentPath) =>
            Task.FromResult<(bool, string?, string?)>((true, currentPath, null));
        public Task<(bool success, string? path, string? error)> SaveAsAsync(Solution solution) =>
            Task.FromResult<(bool, string?, string?)>((false, null, "Cancelled"));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference RecordTrackPlanPlacementInNoInliningScope(
        SolutionSession session,
        TrackPlanEditorService editorService)
    {
        editorService.PlaceSegment(new PlacedSegment(new G231(), 0, 0, 0), snapEnabled: false);
        return new WeakReference(session.SelectedProject!.Model.TrackPlan!);
    }

    private static void ForceGc()
    {
        for (var i = 0; i < 3; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    [Test]
    public static void TrackPlanEdit_WhileAutoSaveSuppressed_StillRecordsUndoStepAndUpdatesProject()
    {
        var project = new Project { Name = "P" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [project] }, CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(), TestFileServices.CreateMock().Object);
        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan, new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA), TrackPlanTestGeometry.PikoA,
            new SelectionService(), session.History, session);
        var segment = new PlacedSegment(new G231(), 0, 0, 0);

        using (session.SuppressAutoSave())
        {
            editorService.PlaceSegment(segment, snapEnabled: false);
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(project.TrackPlan?.Segments.Select(s => s.Id), Is.EqualTo(new[] { segment.Segment.No }));
            Assert.That(session.History.CanUndo, Is.True);
            Assert.That(session.History.Undo(), Is.True);
            Assert.That(plan.Segments, Is.Empty);
        }
    }

    [Test]
    public static void TrackPlanEdit_WhenPlanWasReplacedOutsideTheEditor_IsRefusedWithStatusMessage()
    {
        var project = new Project { Name = "P" };
        var session = TestSolutionSessions.Create(
            new Solution { Projects = [project] }, CreateDispatcher(),
            Mock.Of<IConnectionRuntime>(), TestFileServices.CreateMock().Object);
        var plan = new EditableTrackPlan();
        using var editorService = new TrackPlanEditorService(
            plan, new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA), TrackPlanTestGeometry.PikoA,
            new SelectionService(), session.History, session);
        editorService.PlaceSegment(new PlacedSegment(new G231(), 0, 0, 0), snapEnabled: false);
        var undoCount = session.History.UndoCount;
        project.TrackPlan = new TrackPlanDocument();

        editorService.PlaceSegment(new PlacedSegment(new G231(), 500, 0, 0), snapEnabled: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(session.History.UndoCount, Is.EqualTo(undoCount));
            Assert.That(session.History.StatusMessage, Is.Not.Null.And.Not.Empty);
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

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
        {
            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    private sealed class TextBox;

    private sealed class NumberBox;

    private sealed class PasswordBox;

    private sealed class RichEditBox;

    private sealed class AutoSuggestBox;

    private sealed class Button;
}
