// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Desktop.Service;

using Domain;

using Interface;

using System.Text.Json;

using TrackLibrary.Base;

using TrackPlan.Editor;

/// <summary>
/// Coordinates platform-neutral track-plan selection, mutations, validation, history, and dirty state.
/// </summary>
public sealed class TrackPlanEditorService : IDisposable
{
    private readonly EditableTrackPlan _plan;
    private readonly TrackPlanInteractionService _interactionService;
    private readonly SegmentPlacementGeometry _geometry;
    private readonly SelectionService _selectionService;
    private readonly ISolutionHistoryService _historyService;
    private readonly ISolutionSession? _solutionSession;
    private TrackPlanEditorDocument? _pendingGestureSnapshot;
    private bool _pendingGestureHadDomainTrackPlan;
    private bool _pendingGestureWasDirty;
    private readonly HashSet<Guid> _pendingGestureMovedIds = [];
    private long _pendingGestureStartVersion;
    private WeakReference<Project>? _syncedProjectRef;
    private string? _syncedDomainJson;
    private string? _pendingGestureDescription;
    private bool _isApplyingDocument;
    private bool _disposed;

    public TrackPlanEditorService(
        EditableTrackPlan plan,
        TrackPlanInteractionService interactionService,
        SegmentPlacementGeometry geometry,
        SelectionService selectionService,
        ISolutionHistoryService historyService,
        ISolutionSession? solutionSession = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(interactionService);
        ArgumentNullException.ThrowIfNull(geometry);
        ArgumentNullException.ThrowIfNull(selectionService);
        ArgumentNullException.ThrowIfNull(historyService);

        _plan = plan;
        _interactionService = interactionService;
        _geometry = geometry;
        _selectionService = selectionService;
        _historyService = historyService;
        _solutionSession = solutionSession;
        _plan.PlanChanged += OnPlanChanged;
        _selectionService.SelectionChanged += OnSelectionChanged;
        _historyService.HistoryChanged += OnHistoryChanged;
    }

    /// <summary>Raised when selection, history, dirty state, or editor content changes.</summary>
    public event EventHandler? StateChanged;

    /// <summary>Raised when an active drag or rotation gesture completes with a document change.</summary>
    public event EventHandler? GestureCompleted;

    /// <summary>Gets whether a drag or rotation gesture is currently in progress.</summary>
    public bool IsGestureActive => _pendingGestureSnapshot is not null;

    /// <summary>Catalogue that supplies track codes, names and geometry.</summary>
    public ITrackCatalog Catalog => _geometry.Catalog;

    public IReadOnlyList<PlacedSegment> Segments => _plan.Segments;

    public IReadOnlyList<PortConnection> Connections => _plan.Connections;

    public Guid? SelectedTrackId => _selectionService.SelectedTrackId;

    public PlacedSegment? SelectedTrack => SelectedTrackId is Guid trackId
        ? _plan.Segments.FirstOrDefault(segment => segment.Segment.No == trackId)
        : null;

    public bool IsDirty { get; private set; }

    public long ChangeVersion { get; private set; }

    public long CommittedVersion { get; private set; }

    public ISolutionHistoryService History => _historyService;

    public bool CanUndo => _historyService.CanUndo;

    public bool CanRedo => _historyService.CanRedo;

    public bool CanDeleteSelectedTrack => SelectedTrack != null;

    public bool CanDisconnectSelectedTrack => SelectedTrackId is Guid trackId
        && _plan.Connections.Any(connection =>
            connection.SourceSegment == trackId || connection.TargetSegment == trackId);

    public bool CanRotateSelectedTrack => SelectedTrack != null && !CanDisconnectSelectedTrack;

    public void Select(Guid? trackId)
    {
        if (trackId.HasValue && _plan.Segments.All(segment => segment.Segment.No != trackId.Value))
        {
            trackId = null;
        }

        _selectionService.Select(trackId);
    }

    /// <summary>Resolves and selects the nearest segment for a pointer-initiated drag.</summary>
    public TrackPlanInteractionService.DragSelection? SelectForDrag(
        double worldX,
        double worldY,
        double toleranceMm = 12)
    {
        var selection = _interactionService.SelectForDrag(worldX, worldY, toleranceMm);
        Select(selection?.SelectedSegmentId);
        return selection;
    }

    public TrackPlanSnapHelper.SnapResult? FindBestSnap(
        PlacedSegment movingSegment,
        Guid? excludeSegmentId = null,
        IReadOnlySet<Guid>? movingGroup = null)
    {
        return _interactionService.FindBestSnap(movingSegment, excludeSegmentId, movingGroup);
    }

    public TrackPlanInteractionService.SnapPreview GetSnapPreview(
        PlacedSegment movingSegment,
        IReadOnlySet<Guid>? movingGroup = null,
        double thresholdMm = 25)
    {
        return _interactionService.GetSnapPreview(movingSegment, movingGroup, thresholdMm);
    }

    /// <summary>Captures one history boundary before a multi-event pointer gesture.</summary>
    public void BeginGesture()
    {
        if (!HasActiveEditablePlan() || _pendingGestureSnapshot is not null)
        {
            return;
        }

        _pendingGestureSnapshot = CaptureDocument();
        _pendingGestureHadDomainTrackPlan = _solutionSession?.SelectedProject?.Model.TrackPlan is not null;
        _pendingGestureWasDirty = IsDirty;
        _pendingGestureMovedIds.Clear();
        _pendingGestureStartVersion = CommittedVersion;
        _pendingGestureDescription = null;
    }

    /// <summary>Moves a connected group during a pointer gesture.</summary>
    public void MoveGroup(IReadOnlySet<Guid> movingGroup, double deltaX, double deltaY)
    {
        ArgumentNullException.ThrowIfNull(movingGroup);
        if (!HasActiveEditablePlan() || _pendingGestureSnapshot is null)
        {
            return;
        }

        _pendingGestureMovedIds.UnionWith(movingGroup);
        _pendingGestureDescription ??= FormatMoveDescription(SelectedTrackId, movingGroup);
        _interactionService.MoveGroup(movingGroup, deltaX, deltaY);
    }

    /// <summary>Completes a drag, optionally snapping it, healing topology, and recording one history entry.</summary>
    public void CompleteMove(Guid movedSegmentId, IReadOnlySet<Guid> movingGroup, bool snapEnabled)
    {
        ArgumentNullException.ThrowIfNull(movingGroup);
        if (!HasActiveEditablePlan() || _pendingGestureSnapshot is null)
        {
            _pendingGestureSnapshot = null;
            _pendingGestureHadDomainTrackPlan = false;
            _pendingGestureWasDirty = false;
            _pendingGestureMovedIds.Clear();
            _pendingGestureStartVersion = 0;
            _pendingGestureDescription = null;
            return;
        }

        if (!TryReconcileZeroNetGesture(_pendingGestureSnapshot))
        {
            var placed = _plan.Segments.FirstOrDefault(segment => segment.Segment.No == movedSegmentId);
            if (placed != null && snapEnabled)
            {
                var snap = _interactionService.FindBestSnap(placed, movedSegmentId, movingGroup);
                if (snap != null)
                {
                    _interactionService.MoveWithSnap(movedSegmentId, placed, snap, movingGroup);
                }
            }

            var movedIds = _pendingGestureMovedIds.Count > 0
                ? (IReadOnlySet<Guid>)_pendingGestureMovedIds
                : movingGroup;
            HealImplicitConnectionsForSegments(movedIds);
        }

        _pendingGestureMovedIds.Clear();
        CompleteGesture(FormatMoveDescription(movedSegmentId, movingGroup));
    }

    /// <summary>Records the final state of the active pointer gesture when it changed the document.</summary>
    public void CompleteGesture() => CompleteGesture(null);

    private void CompleteGesture(string? description)
    {
        if (_pendingGestureSnapshot == null)
        {
            return;
        }

        var before = _pendingGestureSnapshot;
        var hadDomainTrackPlan = _pendingGestureHadDomainTrackPlan;
        var resolvedDescription = description ?? _pendingGestureDescription ?? "Edit track plan";
        var documentUnchangedBeforeHeal = TryReconcileZeroNetGesture(before);
        try
        {
            if (_pendingGestureMovedIds.Count > 0 && !documentUnchangedBeforeHeal)
            {
                HealImplicitConnectionsForSegments(_pendingGestureMovedIds);
            }
        }
        finally
        {
            _pendingGestureSnapshot = null;
            _pendingGestureHadDomainTrackPlan = false;
            _pendingGestureMovedIds.Clear();
            _pendingGestureStartVersion = 0;
            _pendingGestureDescription = null;
        }

        var wasDirty = _pendingGestureWasDirty;
        _pendingGestureWasDirty = false;

        var outcome = RecordSnapshotIfChanged(before, hadDomainTrackPlan, resolvedDescription);
        if (outcome == SnapshotRecordOutcome.Recorded)
        {
            CommittedVersion++;
            GestureCompleted?.Invoke(this, EventArgs.Empty);
        }
        else if (outcome == SnapshotRecordOutcome.Unchanged && !wasDirty && IsDirty)
        {
            IsDirty = false;
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void PlaceSegment(PlacedSegment placed, bool snapEnabled)
    {
        ArgumentNullException.ThrowIfNull(placed);
        if (!HasActiveEditablePlan())
        {
            return;
        }

        CompleteGesture();
        var (before, hadDomainTrackPlan) = CaptureBeforeState();
        var snap = snapEnabled ? _interactionService.FindBestSnap(placed) : null;
        if (snap == null)
        {
            _plan.AddSegment(placed);
        }
        else
        {
            _interactionService.AddWithSnap(snap);
        }

        HealImplicitConnectionsForSegments(new HashSet<Guid> { placed.Segment.No });
        RecordSnapshotIfChanged(before, hadDomainTrackPlan, $"Place track {_geometry.Catalog.GetCode(placed.Segment)}");
    }

    public void DeleteSelectedTrack()
    {
        if (!HasActiveEditablePlan() || SelectedTrackId is null)
        {
            return;
        }

        CompleteGesture();
        if (SelectedTrackId is not Guid trackId)
        {
            return;
        }

        var selectedCode = SelectedTrack is { } selected ? _geometry.Catalog.GetCode(selected.Segment) : null;
        var (before, hadDomainTrackPlan) = CaptureBeforeState();
        _plan.RemoveSegment(trackId);
        _selectionService.Select(null);
        RecordSnapshotIfChanged(before, hadDomainTrackPlan, selectedCode is null ? "Delete track" : $"Delete track {selectedCode}");
    }

    public void DisconnectSelectedTrack()
    {
        if (!HasActiveEditablePlan() || SelectedTrackId is null || !CanDisconnectSelectedTrack)
        {
            return;
        }

        CompleteGesture();
        if (SelectedTrackId is not Guid trackId || !CanDisconnectSelectedTrack)
        {
            return;
        }

        var selectedCode = SelectedTrack is { } selected ? _geometry.Catalog.GetCode(selected.Segment) : null;
        var (before, hadDomainTrackPlan) = CaptureBeforeState();
        _plan.DisconnectSegmentFromGroup(trackId);
        RecordSnapshotIfChanged(before, hadDomainTrackPlan, selectedCode is null ? "Disconnect track" : $"Disconnect track {selectedCode}");
    }

    public void RotateSelectedTrack(double deltaDegrees)
    {
        if (!HasActiveEditablePlan())
        {
            return;
        }

        CompleteGesture();
        var selected = SelectedTrack;
        if (selected == null || !CanRotateSelectedTrack)
        {
            return;
        }

        var (before, hadDomainTrackPlan) = CaptureBeforeState();
        _plan.UpdateSegmentPosition(
            selected.Segment.No,
            selected.X,
            selected.Y,
            NormalizeAngle(selected.RotationDegrees + deltaDegrees));
        RecordSnapshotIfChanged(before, hadDomainTrackPlan, $"Rotate track {_geometry.Catalog.GetCode(selected.Segment)}");
    }

    /// <summary>Updates rotation during a pointer gesture; call <see cref="BeginGesture"/> first.</summary>
    public void SetSelectedTrackRotation(double rotationDegrees)
    {
        if (!HasActiveEditablePlan() || _pendingGestureSnapshot is null)
        {
            return;
        }

        var selected = SelectedTrack;
        if (selected == null || !CanRotateSelectedTrack)
        {
            return;
        }

        _pendingGestureDescription = $"Rotate track {_geometry.Catalog.GetCode(selected.Segment)}";
        _plan.UpdateSegmentPosition(
            selected.Segment.No,
            selected.X,
            selected.Y,
            NormalizeAngle(rotationDegrees));
    }

    public void AssignSelectedTrackFeedback(int? inPort)
    {
        if (!HasActiveEditablePlan())
        {
            return;
        }

        CompleteGesture();
        var selected = SelectedTrack;
        if (selected == null || selected.InPort == inPort)
        {
            return;
        }

        var (before, hadDomainTrackPlan) = CaptureBeforeState();
        _plan.UpdateSegmentInPort(selected.Segment.No, inPort);
        var description = inPort.HasValue
            ? $"Assign track feedback InPort {inPort.Value}"
            : "Clear track feedback InPort";
        RecordSnapshotIfChanged(before, hadDomainTrackPlan, description);
    }

    public bool Undo() => _historyService.Undo();

    public bool Redo() => _historyService.Redo();

    public TrackPlanEditorDocument CaptureDocument()
    {
        return TrackPlanEditorDocument.FromEditableTrackPlan(_geometry.Catalog, _plan);
    }

    public void ApplyDocument(TrackPlanEditorDocument document, bool clearHistory, bool markClean)
    {
        ArgumentNullException.ThrowIfNull(document);
        var (placements, connections) = document.ToEditableTrackPlanData(_geometry.Catalog);

        _isApplyingDocument = true;
        try
        {
            _pendingGestureSnapshot = null;
            _pendingGestureHadDomainTrackPlan = false;
            _pendingGestureWasDirty = false;
            _pendingGestureMovedIds.Clear();
            _pendingGestureStartVersion = 0;
            _pendingGestureDescription = null;
            _selectionService.Select(null);
            ChangeVersion++;
            CommittedVersion++;
            IsDirty = !markClean;
            _plan.LoadFromPlacements(placements, connections);
            if (clearHistory)
            {
                _syncedProjectRef = null;
                _syncedDomainJson = null;
                _historyService.Clear();
            }
        }
        finally
        {
            _isApplyingDocument = false;
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public TrackPlanEditorValidationResult Validate()
    {
        var messages = new List<string>();
        if (_plan.Segments.Count == 0)
        {
            messages.Add("The track plan contains no tracks.");
            return new TrackPlanEditorValidationResult(messages);
        }

        var knownSegments = _plan.Segments.Select(segment => segment.Segment.No).ToHashSet();
        var portUsage = new Dictionary<(Guid SegmentId, string PortName), int>();

        foreach (var connection in _plan.Connections)
        {
            if (!knownSegments.Contains(connection.SourceSegment))
            {
                messages.Add($"Connection references unknown source segment {connection.SourceSegment}.");
            }

            if (!knownSegments.Contains(connection.TargetSegment))
            {
                messages.Add($"Connection references unknown target segment {connection.TargetSegment}.");
            }

            if (connection.SourceSegment == connection.TargetSegment)
            {
                messages.Add($"Segment {connection.SourceSegment} is connected to itself.");
            }

            IncrementPortUsage(portUsage, (connection.SourceSegment, connection.SourcePort));
            IncrementPortUsage(portUsage, (connection.TargetSegment, connection.TargetPort));
        }

        foreach (var usage in portUsage.Where(entry => entry.Value > 1).Select(entry => entry.Key))
        {
            messages.Add($"Port {usage.PortName} of segment {usage.SegmentId} is used multiple times.");
        }

        var analysis = TrackPlanValidationHelper.Analyze(_geometry, _plan.Segments, _plan.Connections);
        if (analysis.ConnectedGroups.Count > 1)
        {
            messages.Add($"The track plan consists of {analysis.ConnectedGroups.Count} disconnected groups.");
        }

        foreach (var overlappingPort in analysis.OverlappingPorts)
        {
            messages.Add(
                $"Disconnected ports {overlappingPort.LeftPortName}/{overlappingPort.RightPortName} overlap geometrically.");
        }

        if (analysis.OpenPorts.Count > 0)
        {
            messages.Add($"There are {analysis.OpenPorts.Count} open track ends.");
        }

        return new TrackPlanEditorValidationResult(messages);
    }

    public void NotifyDomainPlanLoaded(Project? project)
    {
        var canonicalJson = project?.TrackPlan is { } document && TryCaptureCanonicalJson(document, out var json)
            ? json
            : null;
        SetSyncedProject(project, canonicalJson);
    }

    public bool CanSnapshotCommittedProjectPlan(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);
        return _syncedProjectRef is not null
            && _syncedProjectRef.TryGetTarget(out var synced)
            && ReferenceEquals(synced, project)
            && MatchesExpectedTrackPlan(project.TrackPlan, _syncedDomainJson is null, _syncedDomainJson ?? string.Empty);
    }

    public bool TryPrepareProjectSync(Project project) => CanSnapshotCommittedProjectPlan(project);

    public void NotifyDomainPlanSynced(Project project, TrackPlanDocument? document)
    {
        ArgumentNullException.ThrowIfNull(project);
        var canonicalJson = document is not null && TryCaptureCanonicalJson(document, out var json)
            ? json
            : null;
        SetSyncedProject(project, canonicalJson);
    }

    private void SetSyncedProject(Project? project, string? canonicalJson)
    {
        _syncedProjectRef = project is null ? null : new WeakReference<Project>(project);
        _syncedDomainJson = canonicalJson;
    }

    public void MarkClean() => MarkClean(CommittedVersion);

    public void MarkClean(long expectedVersion)
    {
        if (!IsDirty)
        {
            return;
        }

        if (IsGestureActive)
        {
            if (expectedVersion == _pendingGestureStartVersion)
            {
                _pendingGestureWasDirty = false;
            }

            return;
        }

        if (expectedVersion != CommittedVersion)
        {
            return;
        }

        IsDirty = false;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _plan.PlanChanged -= OnPlanChanged;
        _selectionService.SelectionChanged -= OnSelectionChanged;
        _historyService.HistoryChanged -= OnHistoryChanged;
    }

    private string FormatMoveDescription(Guid? segmentId, IReadOnlySet<Guid> movingGroup)
    {
        if (movingGroup.Count > 1)
        {
            return "Move track group";
        }

        var targetId = segmentId ?? (movingGroup.Count == 1 ? movingGroup.First() : null);
        var target = targetId is Guid id
            ? _plan.Segments.FirstOrDefault(segment => segment.Segment.No == id)
            : null;
        return target is not null
            ? $"Move track {_geometry.Catalog.GetCode(target.Segment)}"
            : "Move track";
    }

    private bool HasActiveEditablePlan()
    {
        if (_solutionSession is null)
        {
            return true;
        }

        if (_solutionSession.SelectedProject?.Model is not { } project)
        {
            return false;
        }

        if (IsExternallyReplaced(project))
        {
            ReportEditRefused();
            return false;
        }

        return true;
    }

    private void ReportEditRefused() =>
        _solutionSession?.History.ReportStatus(
            "Track plan edit not applied: the plan was replaced outside the editor. Reopen the track plan to continue editing.");

    private bool IsExternallyReplaced(Project project) =>
        _syncedProjectRef is not null
        && _syncedProjectRef.TryGetTarget(out var synced)
        && ReferenceEquals(synced, project)
        && !MatchesExpectedTrackPlan(project.TrackPlan, _syncedDomainJson is null, _syncedDomainJson ?? string.Empty);

    private (TrackPlanEditorDocument Document, bool HadDomainTrackPlan) CaptureBeforeState() =>
        (CaptureDocument(), _solutionSession?.SelectedProject?.Model.TrackPlan is not null);

    private enum SnapshotRecordOutcome
    {
        Recorded,
        Unchanged,
        Rejected
    }

    private SnapshotRecordOutcome RecordSnapshotIfChanged(TrackPlanEditorDocument before, bool hadDomainTrackPlan, string description)
    {
        if (_isApplyingDocument
            || _historyService.IsApplyingHistory
            || (_solutionSession is not null && _solutionSession.SelectedProject is null))
        {
            return SnapshotRecordOutcome.Rejected;
        }

        var project = _solutionSession?.SelectedProject?.Model;
        if (project is not null && IsExternallyReplaced(project))
        {
            ReportEditRefused();
            return SnapshotRecordOutcome.Rejected;
        }

        var after = CaptureDocument();
        var beforeJson = JsonSerializer.Serialize(before, JsonOptions.Default);
        var afterJson = JsonSerializer.Serialize(after, JsonOptions.Default);
        if (string.Equals(beforeJson, afterJson, StringComparison.Ordinal))
        {
            return SnapshotRecordOutcome.Unchanged;
        }

        if (project is not null)
        {
            project.TrackPlan = after.ToDomainDocument();
            SetSyncedProject(project, afterJson);
        }

        var restoreNullOnUndo = !hadDomainTrackPlan && before.Segments.Count == 0 && before.Connections.Count == 0;
        var expectRedoState = false;
        Func<bool>? canApply = project is null
            ? null
            : () => _solutionSession!.Solution.Projects.Contains(project)
                && (!expectRedoState
                    ? MatchesExpectedTrackPlan(project.TrackPlan, expectNull: false, expectedJson: afterJson)
                    : MatchesExpectedTrackPlan(project.TrackPlan, expectNull: restoreNullOnUndo, expectedJson: beforeJson));

        void ApplyHistoryDocument(TrackPlanEditorDocument snapshot, bool restoreNullDomainDocument, bool nextExpectRedoState)
        {
            var expectedJson = ReferenceEquals(snapshot, before) ? beforeJson : afterJson;
            expectRedoState = nextExpectRedoState;
            if (project is not null && !ReferenceEquals(_solutionSession!.SelectedProject?.Model, project))
            {
                // Preserve the active project's canvas and sync marker when undoing/redoing an edit owned by another project.
                project.TrackPlan = restoreNullDomainDocument ? null : snapshot.ToDomainDocument();
                return;
            }

            if (project is not null)
            {
                project.TrackPlan = restoreNullDomainDocument ? null : snapshot.ToDomainDocument();
                SetSyncedProject(project, restoreNullDomainDocument ? null : expectedJson);
            }

            ApplyDocument(snapshot, clearHistory: false, markClean: false);
            if (project is not null)
            {
                project.TrackPlan = restoreNullDomainDocument ? null : CaptureDocument().ToDomainDocument();
                SetSyncedProject(project, restoreNullDomainDocument ? null : expectedJson);
            }
        }

        _historyService.Record(
            description,
            undo: () => ApplyHistoryDocument(before, restoreNullOnUndo, nextExpectRedoState: true),
            redo: () => ApplyHistoryDocument(after, restoreNullDomainDocument: false, nextExpectRedoState: false),
            canApply: canApply,
            owner: project);

        // Suppressed auto-save (loading, batch edits) keeps the undo step and Project.TrackPlan but stays unsaved,
        // like every other history-recorded edit; the batch owner saves afterwards.
        if (project is not null && _solutionSession!.IsAutoSaveSuppressed == false)
        {
            _solutionSession.NotifyProjectEdited(project);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        return SnapshotRecordOutcome.Recorded;
    }

    private void OnHistoryChanged(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_disposed && !_isApplyingDocument)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnPlanChanged(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_isApplyingDocument)
        {
            ChangeVersion++;
            if (!IsGestureActive)
            {
                CommittedVersion++;
            }

            IsDirty = true;
        }

        if (SelectedTrackId.HasValue && SelectedTrack == null)
        {
            _selectionService.Select(null);
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool MatchesExpectedTrackPlan(TrackPlanDocument? current, bool expectNull, string expectedJson)
    {
        if (expectNull)
        {
            return current is null;
        }

        return current is not null
            && TryCaptureCanonicalJson(current, out var currentJson)
            && string.Equals(currentJson, expectedJson, StringComparison.Ordinal);
    }

    private bool TryCaptureCanonicalJson(TrackPlanDocument current, out string canonicalJson)
    {
        try
        {
            var editorDoc = TrackPlanEditorDocument.FromDomainDocument(current);
            var (placements, connections) = editorDoc.ToEditableTrackPlanData(_geometry.Catalog);
            var canonical = TrackPlanEditorDocument.FromData(
                _geometry.Catalog,
                placements,
                connections,
                editorDoc.OffsetX,
                editorDoc.OffsetY,
                editorDoc.ZoomFactor);
            canonicalJson = JsonSerializer.Serialize(canonical, JsonOptions.Default);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            canonicalJson = string.Empty;
            return false;
        }
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private bool TryReconcileZeroNetGesture(TrackPlanEditorDocument before)
    {
        var current = CaptureDocument();
        if (DocumentsEqual(before, current))
        {
            return true;
        }

        if (!AreEquivalentWithinFloatingTolerance(before, current))
        {
            return false;
        }

        var (placements, connections) = before.ToEditableTrackPlanData(_geometry.Catalog);
        _isApplyingDocument = true;
        try
        {
            _plan.LoadFromPlacements(placements, connections);
        }
        finally
        {
            _isApplyingDocument = false;
        }

        return true;
    }

    private static bool AreEquivalentWithinFloatingTolerance(TrackPlanEditorDocument before, TrackPlanEditorDocument current)
    {
        const double tolerance = 1e-6;
        if (before.Version != current.Version
            || !string.Equals(before.LibraryId, current.LibraryId, StringComparison.Ordinal)
            || before.OffsetX != current.OffsetX
            || before.OffsetY != current.OffsetY
            || before.ZoomFactor != current.ZoomFactor
            || before.Segments.Count != current.Segments.Count
            || before.Connections.Count != current.Connections.Count)
        {
            return false;
        }

        for (var i = 0; i < before.Connections.Count; i++)
        {
            if (!EqualityComparer<PortConnection>.Default.Equals(before.Connections[i], current.Connections[i]))
            {
                return false;
            }
        }

        for (var i = 0; i < before.Segments.Count; i++)
        {
            var left = before.Segments[i];
            var right = current.Segments[i];
            if (left.Id != right.Id
                || !string.Equals(left.Code, right.Code, StringComparison.Ordinal)
                || !string.Equals(left.LibraryId, right.LibraryId, StringComparison.Ordinal)
                || left.InPort != right.InPort
                || Math.Abs(left.X - right.X) > tolerance
                || Math.Abs(left.Y - right.Y) > tolerance
                || Math.Abs(left.RotationDegrees - right.RotationDegrees) > tolerance)
            {
                return false;
            }
        }

        return true;
    }

    private void HealImplicitConnectionsForSegments(IReadOnlySet<Guid> movedIds)
    {
        var implicitConnections = TrackPlanValidationHelper.FindImplicitConnections(
            _geometry,
            _plan.Segments,
            _plan.Connections);
        foreach (var connection in implicitConnections)
        {
            if (movedIds.Contains(connection.SourceSegment) != movedIds.Contains(connection.TargetSegment))
            {
                _plan.AddConnection(
                    connection.SourceSegment,
                    connection.SourcePort,
                    connection.TargetSegment,
                    connection.TargetPort);
            }
        }
    }

    private static bool DocumentsEqual(TrackPlanEditorDocument left, TrackPlanEditorDocument right) =>
        string.Equals(
            JsonSerializer.Serialize(left, JsonOptions.Default),
            JsonSerializer.Serialize(right, JsonOptions.Default),
            StringComparison.Ordinal);

    private static void IncrementPortUsage(
        Dictionary<(Guid SegmentId, string PortName), int> usage,
        (Guid SegmentId, string PortName) key)
    {
        usage[key] = usage.TryGetValue(key, out var count) ? count + 1 : 1;
    }

    private static double NormalizeAngle(double degrees)
    {
        while (degrees >= 360)
        {
            degrees -= 360;
        }

        while (degrees < 0)
        {
            degrees += 360;
        }

        return degrees;
    }
}

/// <summary>Platform-neutral validation result for the current editor document.</summary>
public sealed record TrackPlanEditorValidationResult(IReadOnlyList<string> Messages)
{
    public bool IsValid => Messages.Count == 0;
}
