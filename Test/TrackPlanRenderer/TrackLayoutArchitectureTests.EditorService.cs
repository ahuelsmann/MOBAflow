// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.TrackPlanRenderer;

using global::Moba.SharedUI.Desktop.Service;
using global::Moba.SharedUI.Interface;
using global::Moba.SharedUI.Service;
using global::Moba.TrackLibrary.PikoA;
using global::Moba.TrackPlan.Editor;
using global::Moba.Test.Helpers;
using System.Reflection;

internal sealed partial class TrackLayoutArchitectureTests
{
    [Test]
    public void SelectForDrag_Should_SelectNearestTrackAndConnectedGroup()
    {
        using var service = CreateService(out var plan);
        var first = new PlacedSegment(new G231(), 0, 0, 0);
        var second = new PlacedSegment(new G231(), 230.93, 0, 0);
        plan.AddSegment(first);
        plan.AddSegment(second);
        plan.AddConnection(first.Segment.No, "PortB", second.Segment.No, "PortA");

        var selection = service.SelectForDrag(115, 0);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(selection, Is.Not.Null);
            Assert.That(service.SelectedTrackId, Is.EqualTo(first.Segment.No));
            Assert.That(selection!.MovingGroup, Is.EquivalentTo((Guid[])[first.Segment.No, second.Segment.No]));
        }
    }

    [Test]
    public void PlaceSegment_Should_SnapConnectAndRecordHistory()
    {
        var history = new SolutionHistoryService();
        using var service = CreateService(out var plan, history);
        var target = new PlacedSegment(new G231(), 0, 0, 0);
        plan.AddSegment(target);
        service.MarkClean();
        var moving = new PlacedSegment(new G231(), 230.93, 0, 0);

        service.PlaceSegment(moving, snapEnabled: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments, Has.Count.EqualTo(2));
            Assert.That(plan.Connections, Has.Count.EqualTo(1));
            Assert.That(service.CanUndo, Is.True);
            Assert.That(history.UndoCount, Is.EqualTo(1));
            Assert.That(history.UndoDescription, Does.Contain("G231"));
            Assert.That(service.IsDirty, Is.True);
        }

        Assert.That(history.Undo(), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments, Has.Count.EqualTo(1));
            Assert.That(plan.Connections, Is.Empty);
        }

        Assert.That(history.Redo(), Is.True);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments, Has.Count.EqualTo(2));
            Assert.That(plan.Connections, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public void CompleteMove_Should_RecordOneGestureAndUndoRigidGroupMove()
    {
        var history = new SolutionHistoryService();
        using var service = CreateService(out var plan, history);
        var first = new PlacedSegment(new G231(), 0, 0, 0);
        var second = new PlacedSegment(new G231(), 230.93, 0, 0);
        plan.AddSegment(first);
        plan.AddSegment(second);
        plan.AddConnection(first.Segment.No, "PortB", second.Segment.No, "PortA");
        var group = new HashSet<Guid> { first.Segment.No, second.Segment.No };
        service.MarkClean();

        service.BeginGesture();
        service.MoveGroup(group, 50, 10);
        service.MoveGroup(group, 25, 5);
        service.CompleteMove(first.Segment.No, group, snapEnabled: false);
        var recordedSteps = history.UndoCount;
        var undoSucceeded = service.Undo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(recordedSteps, Is.EqualTo(1));
            Assert.That(undoSucceeded, Is.True);
            Assert.That(plan.Segments.Single(segment => segment.Segment.No == first.Segment.No).X, Is.Zero);
            Assert.That(plan.Segments.Single(segment => segment.Segment.No == second.Segment.No).X, Is.EqualTo(230.93));
        }
    }

    [Test]
    public void CompleteMove_WithZeroMovement_Should_NotRecordHistoryStep()
    {
        var history = new SolutionHistoryService();
        using var service = CreateService(out var plan, history);
        var first = new PlacedSegment(new G231(), 0, 0, 0);
        plan.AddSegment(first);

        service.BeginGesture();
        service.CompleteMove(first.Segment.No, new HashSet<Guid> { first.Segment.No }, snapEnabled: false);

        Assert.That(history.UndoCount, Is.Zero);
    }

    [Test]
    public void DeleteDisconnectRotateAndFeedback_Should_UseSelectedTrack_AndRecordSharedHistory()
    {
        var history = new SolutionHistoryService();
        using var service = CreateService(out var plan, history);
        var first = new PlacedSegment(new G231(), 0, 0, 0);
        var second = new PlacedSegment(new G231(), 230.93, 0, 0);
        plan.AddSegment(first);
        plan.AddSegment(second);
        plan.AddConnection(first.Segment.No, "PortB", second.Segment.No, "PortA");
        service.Select(first.Segment.No);

        service.DisconnectSelectedTrack();
        service.RotateSelectedTrack(15);
        service.AssignSelectedTrackFeedback(7);
        var updated = service.SelectedTrack;
        service.DeleteSelectedTrack();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(updated?.RotationDegrees, Is.EqualTo(15));
            Assert.That(updated?.InPort, Is.EqualTo(7));
            Assert.That(plan.Segments.Select(segment => segment.Segment.No), Does.Not.Contain(first.Segment.No));
            Assert.That(service.SelectedTrackId, Is.Null);
            Assert.That(history.UndoCount, Is.EqualTo(4));
        }

        using (Assert.EnterMultipleScope())
        {
            // Undo delete -> restore first
            Assert.That(history.Undo(), Is.True);
            Assert.That(plan.Segments.Single(s => s.Segment.No == first.Segment.No).InPort, Is.EqualTo(7));

            // Undo feedback -> InPort null
            Assert.That(history.Undo(), Is.True);
            Assert.That(plan.Segments.Single(s => s.Segment.No == first.Segment.No).InPort, Is.Null);

            // Undo rotate -> 0 degrees
            Assert.That(history.Undo(), Is.True);
            Assert.That(plan.Segments.Single(s => s.Segment.No == first.Segment.No).RotationDegrees, Is.Zero);

            // Undo disconnect -> connection restored
            Assert.That(history.Undo(), Is.True);
            Assert.That(plan.Connections, Has.Count.EqualTo(1));
        }
    }

    [Test]
    public void TrackPlanEditorService_DoesNotHoldPrivateUndoRedoStacks()
    {
        var privateHistoryFields = typeof(TrackPlanEditorService)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(field =>
                (field.FieldType.IsGenericType && field.FieldType.GetGenericTypeDefinition() == typeof(Stack<>))
                || field.FieldType.Name.Contains("UndoRedo", StringComparison.Ordinal))
            .Select(field => field.Name)
            .ToList();

        Assert.That(privateHistoryFields, Is.Empty);
    }

    [Test]
    public void ContinuousRotation_Should_CreateOneUndoEntry()
    {
        using var service = CreateService(out var plan);
        var segment = new PlacedSegment(new G231(), 0, 0, 0);
        plan.AddSegment(segment);
        service.Select(segment.Segment.No);
        service.MarkClean();

        service.BeginGesture();
        service.SetSelectedTrackRotation(20);
        service.SetSelectedTrackRotation(35);
        service.CompleteGesture();
        service.Undo();

        Assert.That(plan.Segments.Single().RotationDegrees, Is.Zero);
    }

    [Test]
    public void UndoAndRedo_Should_RestoreDeletedTrack()
    {
        using var service = CreateService(out var plan);
        var segment = new PlacedSegment(new G231(), 0, 0, 0);
        plan.AddSegment(segment);
        service.Select(segment.Segment.No);
        service.MarkClean();

        service.DeleteSelectedTrack();
        var undoSucceeded = service.Undo();
        var redoSucceeded = service.Redo();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undoSucceeded, Is.True);
            Assert.That(redoSucceeded, Is.True);
            Assert.That(plan.Segments, Is.Empty);
            Assert.That(service.CanUndo, Is.True);
        }
    }

    [Test]
    public void ApplyDocument_Should_ClearSelectionHistoryAndDirtyState_When_MarkedClean()
    {
        using var service = CreateService(out var plan);
        var original = new PlacedSegment(new G231(), 0, 0, 0);
        plan.AddSegment(original);
        service.Select(original.Segment.No);
        service.PlaceSegment(new PlacedSegment(new G231(), 500, 0, 0), snapEnabled: false);
        var replacement = TrackPlanEditorDocument.FromData(
            TrackPlanTestGeometry.Catalog,
            (PlacedSegment[])[new PlacedSegment(new G231(), 900, 0, 0)],
            []);

        service.ApplyDocument(replacement, clearHistory: true, markClean: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.Segments.Single().X, Is.EqualTo(900));
            Assert.That(service.SelectedTrackId, Is.Null);
            Assert.That(service.CanUndo, Is.False);
            Assert.That(service.CanRedo, Is.False);
            Assert.That(service.IsDirty, Is.False);
        }
    }

    [Test]
    public void Validate_Should_ReportDisconnectedGroupsAndOpenEnds()
    {
        using var service = CreateService(out var plan);
        plan.AddSegment(new PlacedSegment(new G231(), 0, 0, 0));
        plan.AddSegment(new PlacedSegment(new G231(), 500, 0, 0));

        var result = service.Validate();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsValid, Is.False);
            Assert.That(result.Messages, Has.Some.Contains("disconnected groups"));
            Assert.That(result.Messages, Has.Some.Contains("open track ends"));
        }
    }

    [Test]
    public void DirtyState_Should_TransitionAfterMutationAndMarkClean()
    {
        using var service = CreateService(out var plan);
        service.MarkClean();

        plan.AddSegment(new PlacedSegment(new G231(), 0, 0, 0));
        var dirtyAfterMutation = service.IsDirty;
        service.MarkClean();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(dirtyAfterMutation, Is.True);
            Assert.That(service.IsDirty, Is.False);
        }
    }

    [Test]
    public void MarkClean_Should_NotClearNewerMutation()
    {
        using var service = CreateService(out var plan);
        plan.AddSegment(new PlacedSegment(new G231(), 0, 0, 0));
        var saveVersion = service.ChangeVersion;
        plan.AddSegment(new PlacedSegment(new G231(), 500, 0, 0));

        service.MarkClean(saveVersion);

        Assert.That(service.IsDirty, Is.True);
    }

    [Test]
    public void Redo_ShouldNot_ReconnectDeliberatelyDisconnectedSegments()
    {
        using var service = CreateService(out var plan);
        var first = new PlacedSegment(new G231(), 0, 0, 0);
        var second = new PlacedSegment(new G231(), 230.93, 0, 0);
        service.PlaceSegment(first, snapEnabled: false);
        service.PlaceSegment(second, snapEnabled: true);
        Assert.That(plan.Connections, Has.Count.EqualTo(1));

        service.Select(first.Segment.No);
        service.DisconnectSelectedTrack();
        var connectionsAfterDisconnect = plan.Connections.Count;

        var undone = service.Undo();
        var connectionsAfterUndo = plan.Connections.Count;

        var redone = service.Redo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(connectionsAfterDisconnect, Is.Zero);
            Assert.That(undone, Is.True);
            Assert.That(connectionsAfterUndo, Is.EqualTo(1));
            Assert.That(redone, Is.True);
            Assert.That(plan.Connections, Is.Empty, "Redo must preserve explicit Disconnect without implicitly re-healing overlapping ports.");
        }
    }

    [Test]
    public void MoveGroup_ReturnedToStart_OnCleanAndDirtyPlan_ReconcilesIsDirtyAndDoesNotRecordHistory()
    {
        var history = new SolutionHistoryService();
        using var service = CreateService(out var plan, history);
        var segment = new PlacedSegment(new G231(), 100, 100, 0);
        service.PlaceSegment(segment, snapEnabled: false);
        service.MarkClean();
        history.Clear();

        var gestureCompletedRaised = 0;
        service.GestureCompleted += (_, _) => gestureCompletedRaised++;
        var movingGroup = new HashSet<Guid> { segment.Segment.No };

        // Drag away (preview frame marks dirty) and back to exact start on a CLEAN plan -> reverts IsDirty to false.
        service.BeginGesture();
        service.MoveGroup(movingGroup, 40, 20);
        var dirtyMidDrag = service.IsDirty;
        service.MoveGroup(movingGroup, -40, -20);
        service.CompleteMove(segment.Segment.No, movingGroup, snapEnabled: false);

        var dirtyAfterCleanCompleteMove = service.IsDirty;
        var undoCountAfterCleanCompleteMove = history.UndoCount;

        // Repeat via CompleteGesture() (simulating lost capture / pointer cancel / flush).
        service.BeginGesture();
        service.MoveGroup(movingGroup, 15, -10);
        service.MoveGroup(movingGroup, -15, 10);
        service.CompleteGesture();

        var dirtyAfterCleanCompleteGesture = service.IsDirty;

        // Now start from an ALREADY-DIRTY plan and drag away and back -> must STAY dirty.
        service.ApplyDocument(service.CaptureDocument(), clearHistory: true, markClean: false);
        var dirtyBeforeSecondDrag = service.IsDirty;
        service.BeginGesture();
        service.MoveGroup(movingGroup, 30, 0);
        service.MoveGroup(movingGroup, -30, 0);
        service.CompleteMove(segment.Segment.No, movingGroup, snapEnabled: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(dirtyMidDrag, Is.True);
            Assert.That(dirtyAfterCleanCompleteMove, Is.False);
            Assert.That(undoCountAfterCleanCompleteMove, Is.Zero);
            Assert.That(dirtyAfterCleanCompleteGesture, Is.False);
            Assert.That(dirtyBeforeSecondDrag, Is.True);
            Assert.That(service.IsDirty, Is.True, "Zero-net-delta drag on an already-dirty plan must preserve IsDirty.");
            Assert.That(history.UndoCount, Is.Zero);
            Assert.That(gestureCompletedRaised, Is.Zero);
        }
    }

    [Test]
    public void PlaceSegment_InterruptingActiveMove_HealsMoveConnectionsBeforeRecordingPlacement()
    {
        var history = new SolutionHistoryService();
        using var service = CreateService(out var plan, history);
        var first = new PlacedSegment(new G231(), 0, 0, 0);
        var second = new PlacedSegment(new G231(), 500, 0, 0);
        var third = new PlacedSegment(new G231(), 0, 300, 0);
        service.PlaceSegment(first, snapEnabled: false);
        service.PlaceSegment(second, snapEnabled: false);
        var connectionsBeforeMove = plan.Connections.Count;

        // Drag second track until its PortA aligns with first track's PortB (230.93, 0), then interrupt with PlaceSegment.
        var movingGroup = new HashSet<Guid> { second.Segment.No };
        service.Select(second.Segment.No);
        service.BeginGesture();
        service.MoveGroup(movingGroup, 230.93 - 500, 0);
        service.PlaceSegment(third, snapEnabled: false);

        var undoCountAfterInterruptingPlace = history.UndoCount;
        var connectionsAfterInterruptingPlace = plan.Connections.Count;
        var topDescription = history.UndoDescription;

        // Undoing the placement must remove ONLY third track and KEEP the healed connection from the move step.
        var undidPlace = history.Undo();
        var segmentsAfterUndoPlace = plan.Segments.Count;
        var connectionsAfterUndoPlace = plan.Connections.Count;
        var secondDescription = history.UndoDescription;

        // Undoing the move restores second track's original position and clears the healed connection.
        var undidMove = history.Undo();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(connectionsBeforeMove, Is.Zero);
            Assert.That(undoCountAfterInterruptingPlace, Is.EqualTo(4));
            Assert.That(connectionsAfterInterruptingPlace, Is.EqualTo(1));
            Assert.That(topDescription, Is.EqualTo("Place track G231"));
            Assert.That(undidPlace, Is.True);
            Assert.That(segmentsAfterUndoPlace, Is.EqualTo(2));
            Assert.That(connectionsAfterUndoPlace, Is.EqualTo(1), "Undoing unrelated placement must preserve connection healed by the interrupted move.");
            Assert.That(secondDescription, Is.EqualTo("Move track G231"));
            Assert.That(undidMove, Is.True);
            Assert.That(plan.Connections, Is.Empty);
            Assert.That(plan.Segments.Single(s => s.Segment.No == second.Segment.No).X, Is.EqualTo(500));
        }
    }

    [Test]
    public void ZeroNetDrag_OnDisconnectedAlignedTracks_DoesNotReconnectOnCompleteGestureOrCompleteMove()
    {
        var history = new SolutionHistoryService();
        using var service = CreateService(out var plan, history);
        var first = new PlacedSegment(new G231(), 0.1, 0.2, 0);
        var second = new PlacedSegment(new G231(), 231.03, 0.2, 0);
        service.PlaceSegment(first, snapEnabled: false);
        service.PlaceSegment(second, snapEnabled: true);
        var connectionsAfterSnap = plan.Connections.Count;
        service.Select(first.Segment.No);
        service.DisconnectSelectedTrack();
        service.MarkClean();
        history.Clear();

        var startX = plan.Segments[1].X;
        var startY = plan.Segments[1].Y;
        var movingGroup = new HashSet<Guid> { second.Segment.No };

        // Incremental double additions (+40, +20 then -40, -20) introduce rounding drift;
        // capture-loss (CompleteGesture) must restore exact baseline without healing or pushing history.
        service.BeginGesture();
        service.MoveGroup(movingGroup, 40, 20);
        service.MoveGroup(movingGroup, -40, -20);
        service.CompleteGesture();
        var connectionsAfterCompleteGesture = plan.Connections.Count;
        var undoCountAfterCompleteGesture = history.UndoCount;
        var dirtyAfterCompleteGesture = service.IsDirty;
        var xAfterCompleteGesture = plan.Segments[1].X;

        // Same check for CompleteMove(snapEnabled: true) with fractional drift (0.1 / 0.2 + 40 - 40).
        service.BeginGesture();
        service.MoveGroup(movingGroup, 40, -15);
        service.MoveGroup(movingGroup, -40, 15);
        service.CompleteMove(second.Segment.No, movingGroup, snapEnabled: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(connectionsAfterSnap, Is.EqualTo(1));
            Assert.That(connectionsAfterCompleteGesture, Is.Zero);
            Assert.That(undoCountAfterCompleteGesture, Is.Zero);
            Assert.That(dirtyAfterCompleteGesture, Is.False);
            Assert.That(xAfterCompleteGesture, Is.EqualTo(startX));
            Assert.That(plan.Connections, Is.Empty, "Zero-net drag back to intentionally disconnected coordinates must stay disconnected.");
            Assert.That(plan.Segments[1].X, Is.EqualTo(startX));
            Assert.That(plan.Segments[1].Y, Is.EqualTo(startY));
            Assert.That(history.UndoCount, Is.Zero);
            Assert.That(service.IsDirty, Is.False);
        }
    }

    [Test]
    public void CompleteGesture_AndCompleteMove_DoNotReconnectUntouchedDisconnectedTracks()
    {
        var history = new SolutionHistoryService();
        using var service = CreateService(out var plan, history);
        var first = new PlacedSegment(new G231(), 0, 0, 0);
        var second = new PlacedSegment(new G231(), 230.93, 0, 0);
        var third = new PlacedSegment(new G231(), 0, 300, 0);
        service.PlaceSegment(first, snapEnabled: false);
        service.PlaceSegment(second, snapEnabled: true);
        service.Select(first.Segment.No);
        service.DisconnectSelectedTrack();
        service.PlaceSegment(third, snapEnabled: false);
        var connectionsBeforeMovingThird = plan.Connections.Count;

        // Move unrelated third track and end via CompleteGesture() (e.g. pointer capture loss):
        // deliberately disconnected first<->second must stay disconnected!
        var thirdGroup = new HashSet<Guid> { third.Segment.No };
        service.BeginGesture();
        service.MoveGroup(thirdGroup, 45, 30);
        service.CompleteGesture();
        var connectionsAfterGesture = plan.Connections.Count;

        // Move third track again and end via CompleteMove(): first<->second must still stay disconnected!
        service.BeginGesture();
        service.MoveGroup(thirdGroup, 20, 10);
        service.CompleteMove(third.Segment.No, thirdGroup, snapEnabled: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(connectionsBeforeMovingThird, Is.Zero);
            Assert.That(connectionsAfterGesture, Is.Zero, "Moving an unrelated track and ending via CompleteGesture must not reconnect untouched tracks.");
            Assert.That(plan.Connections, Is.Empty, "Moving an unrelated track and ending via CompleteMove must not reconnect untouched tracks.");
            Assert.That(history.UndoCount, Is.EqualTo(6));
        }
    }

    private static TrackPlanEditorService CreateService(
        out EditableTrackPlan plan,
        ISolutionHistoryService? historyService = null,
        ISolutionSession? solutionSession = null)
    {
        plan = new EditableTrackPlan();
        return new TrackPlanEditorService(
            plan,
            new TrackPlanInteractionService(plan, TrackPlanTestGeometry.PikoA),
            TrackPlanTestGeometry.PikoA,
            new SelectionService(),
            historyService ?? new SolutionHistoryService(),
            solutionSession);
    }
}
