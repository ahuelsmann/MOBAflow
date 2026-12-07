// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.MOBAflow.Service;

using Common.Extension;
using SharedUI.Interface;
using SharedUI.ViewModel;
using Domain;
using Moba.SharedUI.Desktop.Service;
using System.ComponentModel;
using TrackPlan.Editor;

/// <summary>
/// Singleton bridge between the shared <see cref="EditableTrackPlan"/> (singleton in DI)
/// and the currently selected <see cref="Project"/> inside the <see cref="Solution"/>.
///
/// Responsibilities (hybrid persistence):
/// - On every plan mutation, mirror the editor state into <see cref="Project.TrackPlan"/>
///   so <c>solution.json</c> always contains the latest plan without needing the
///   <c>TrackPlanPage</c> to be open.
/// - On solution load / project switch, hydrate the editor plan from
///   <see cref="Project.TrackPlan"/>.
/// </summary>
public sealed class TrackPlanSolutionBinder
{
    private readonly EditableTrackPlan _plan;
    private readonly TrackPlanEditorService _editorService;
    private readonly ISolutionSession _solutionSession;
    private bool _suppressPlanChanged;
    private long? _pendingCleanVersion;
    private long? _lastSnapshottedEditorVersion;

    public TrackPlanSolutionBinder(
        EditableTrackPlan plan,
        TrackPlanEditorService editorService,
        ISolutionSession solutionSession)
    {
        _plan = plan ?? throw new ArgumentNullException(nameof(plan));
        _editorService = editorService ?? throw new ArgumentNullException(nameof(editorService));
        _solutionSession = solutionSession ?? throw new ArgumentNullException(nameof(solutionSession));
    }

    /// <summary>
    /// Activates the two-way binding. Call once during application startup
    /// (after the solution session and EditableTrackPlan are available).
    /// </summary>
    public void Activate()
    {
        _plan.PlanChanged += OnPlanChanged;
        _editorService.GestureCompleted += OnGestureCompleted;
        _solutionSession.SolutionLoaded += OnSolutionLoaded;
        _solutionSession.SolutionSaving += OnSolutionSaving;
        _solutionSession.PropertyChanged += OnSolutionSessionPropertyChanged;

        // Initial pull from whatever project is already selected at startup.
        LoadFromSelectedProject();
    }

    private void OnPlanChanged(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        if (_suppressPlanChanged || _editorService.IsGestureActive)
            return;

        PersistPlanChange();
    }

    private void OnGestureCompleted(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        if (_suppressPlanChanged)
            return;

        PersistPlanChange();
    }

    private void PersistPlanChange()
    {
        PushPlanToSelectedProject();

        var changeVersion = _editorService.CommittedVersion;
        _pendingCleanVersion = changeVersion;

        if (_solutionSession.History.IsApplyingHistory)
        {
            return;
        }

        // Trigger the existing solution auto-save pipeline so additions/removals persist
        // before shutdown (EditableTrackPlan is not a ViewModel, so it does not feed
        // the PropertyChanged-based auto-save observer owned by the solution session).
        SaveAndMarkCleanAsync(changeVersion)
            .Observe(_ => { /* logging handled inside SaveSolutionInternalAsync */ });
    }

    private void OnSolutionSaving(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        _lastSnapshottedEditorVersion = null;
        if (_editorService.IsGestureActive)
        {
            if (_solutionSession.SelectedProject?.Model is { } activeProject
                && _editorService.CanSnapshotCommittedProjectPlan(activeProject))
            {
                _lastSnapshottedEditorVersion = _editorService.CommittedVersion;
            }

            return;
        }

        // Ensure the latest committed editor state is flushed into project.TrackPlan
        // right before the Solution is serialized (manual save, auto-save, and shutdown-save).
        if (PushPlanToSelectedProject())
        {
            _lastSnapshottedEditorVersion = _editorService.CommittedVersion;
        }
    }

    private bool PushPlanToSelectedProject()
    {
        var project = _solutionSession.SelectedProject?.Model;
        if (project == null || _editorService.IsGestureActive)
            return false;

        if (!_editorService.TryPrepareProjectSync(project))
            return false;

        if (project.TrackPlan == null && _plan.Segments.Count == 0 && _plan.Connections.Count == 0)
            return true;

        var domainDocument = TrackPlanEditorDocument
            .FromEditableTrackPlan(_editorService.Catalog, _plan)
            .ToDomainDocument();
        project.TrackPlan = domainDocument;
        _editorService.NotifyDomainPlanSynced(project, domainDocument);
        return true;
    }

    private async Task SaveAndMarkCleanAsync(long changeVersion)
    {
        await _solutionSession.SaveSolutionInternalAsync().ConfigureAwait(true);
        if (_solutionSession.SolutionSaveState == SolutionSaveState.Saved
            && _pendingCleanVersion == changeVersion
            && _lastSnapshottedEditorVersion == changeVersion)
        {
            _pendingCleanVersion = null;
            _editorService.MarkClean(changeVersion);
        }
    }

    private void OnSolutionLoaded(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        LoadFromSelectedProject();
    }

    private void OnSolutionSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _ = sender;
        if (e.PropertyName == nameof(ISolutionSession.SelectedProject))
        {
            LoadFromSelectedProject();
            return;
        }

        if (e.PropertyName == nameof(ISolutionSession.SolutionSaveState))
        {
            if (_solutionSession.SolutionSaveState == SolutionSaveState.Saved
                && _pendingCleanVersion is long version
                && _lastSnapshottedEditorVersion == version)
            {
                _pendingCleanVersion = null;
                _editorService.MarkClean(version);
            }
        }
    }

    private void LoadFromSelectedProject()
    {
        _pendingCleanVersion = null;
        _lastSnapshottedEditorVersion = null;
        var project = _solutionSession.SelectedProject?.Model;
        _editorService.NotifyDomainPlanLoaded(project);
        if (project == null)
        {
            if (_plan.Segments.Count > 0 || _plan.Connections.Count > 0)
            {
                _suppressPlanChanged = true;
                try
                {
                    _editorService.ApplyDocument(new TrackPlanEditorDocument(), clearHistory: false, markClean: true);
                }
                finally
                {
                    _suppressPlanChanged = false;
                    _editorService.MarkClean();
                }
            }
            return;
        }

        _suppressPlanChanged = true;
        try
        {
            if (project.TrackPlan == null)
            {
                if (_plan.Segments.Count > 0 || _plan.Connections.Count > 0)
                {
                    _editorService.ApplyDocument(new TrackPlanEditorDocument(), clearHistory: false, markClean: true);
                }
                return;
            }

            _editorService.ApplyDocument(
                TrackPlanEditorDocument.FromDomainDocument(project.TrackPlan),
                clearHistory: false,
                markClean: true);
        }
        finally
        {
            _suppressPlanChanged = false;
            _editorService.MarkClean();
        }
    }
}
