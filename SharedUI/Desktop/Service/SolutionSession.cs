// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Desktop.Service;

using Backend.Interface;

using Common.Extension;

using CommunityToolkit.Mvvm.ComponentModel;

using Domain;

using Interface;

using Microsoft.Extensions.Logging;

using System.Collections.Concurrent;
using System.ComponentModel;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;

using Moba.SharedUI.ViewModel;
using Moba.SharedUI.ViewModel.Action;
using Moba.SharedUI.Service;

/// <summary>
/// Owns the loaded solution: its file path, dirty and save state, auto-save coordination, and the selected project
/// and journey. MOBAflow registers it as <see cref="ISolutionSession"/>, <see cref="IProjectContext"/> and
/// <see cref="IJourneySelectionContext"/>.
/// </summary>
public sealed partial class SolutionSession : ObservableObject, ISolutionSession
{
    private static readonly Action<ILogger, Exception?> LogAutoSaveFailed =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(2, nameof(LogAutoSaveFailed)),
            "Auto-save solution failed");

    /// <summary>View-model properties that are UI-only or runtime-backed and must not persist the solution.</summary>
    private static readonly HashSet<string> NonPersistentProperties = new(StringComparer.Ordinal)
    {
        "IsSelected", "IsExpanded", "IsHighlighted", "IsCurrentStation", "CurrentStation", "CurrentPos",
        "IsPickerSelected", "CanvasX", "CanvasY", "HasCustomPosition", "HasValidationIssue", "ValidationMessage",
        "BackgroundColor", "ForegroundColor", "Position",
    };

    private static readonly Action<ILogger, Exception?> LogRuntimeUpdateFailed =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(3, nameof(LogRuntimeUpdateFailed)),
            "Update project runtime failed");

    private static readonly Action<ILogger, Exception?> LogHistorySubscriberFailed =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(4, nameof(LogHistorySubscriberFailed)),
            "A solution history subscriber failed");

    private static readonly Action<ILogger, Exception?> LogProjectActivationFailed =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(1, nameof(LogProjectActivationFailed)),
            "Activate project runtime failed");

    private readonly ISolutionIoService _solutionIo;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly IProjectRuntimeHost _projectRuntimes;
    private readonly SolutionViewModelServices _viewModelServices;
    private readonly ILogger<SolutionSession> _logger;
    private readonly IAutomationTestbenchRunGuard? _runGuard;
    private ProjectViewModel? _selectedProject;

    /// <summary>Ensures at most one solution file write runs at a time (avoids races on temp/rename writes).</summary>
    private readonly SemaphoreSlim _saveSemaphore = new(1, 1);

    private int _autoSaveSuppressionCount;
    private int _drainStarted;

    /// <summary>Counts edits that requested a save; a save snapshot records the count it contains.</summary>
    private long _saveRequestedVersion;

    /// <summary>Changes on the UI thread whenever the solution is replaced; a save only applies to its own generation.</summary>
    private long _solutionGeneration;

    /// <summary>The project each tracked source belonged to when it was tracked, for runtime refreshes after a project switch.</summary>
    private readonly ConditionalWeakTable<object, ProjectViewModel> _trackedOwners = [];
    private static readonly ConcurrentDictionary<Type, Dictionary<string, PropertyInfo>> TrackedPropertyCache = new();

    /// <summary>Last observed value of every tracked property per source, so an edit knows its previous value.</summary>
    private readonly ConditionalWeakTable<object, Dictionary<string, object?>> _propertySnapshots = [];
    private readonly ConditionalWeakTable<object, string> _trackedObjectIds = [];
    private bool _isShuttingDown;

    /// <summary>
    /// Initializes a new instance of the <see cref="SolutionSession"/> class and selects the first project.
    /// </summary>
    /// <param name="solution">The application's solution instance; it is replaced in place on load.</param>
    /// <param name="solutionIo">Solution file access; <see cref="NullSolutionIoService"/> on hosts without files.</param>
    /// <param name="uiDispatcher">Dispatcher for state bound to the UI.</param>
    /// <param name="projectRuntimes">Creates and discards one runtime per project of the solution.</param>
    /// <param name="logger">Logger for background failures.</param>
    /// <param name="viewModelServices">Services passed to the solution, project and workflow view models.</param>
    /// <param name="history">Optional shared history service; a bounded default instance is created when omitted.</param>
    /// <param name="runGuard">Optional isolated automation testbench run guard awaited before solution/project transitions.</param>
    public SolutionSession(
        Solution solution,
        ISolutionIoService solutionIo,
        IUiDispatcher uiDispatcher,
        IProjectRuntimeHost projectRuntimes,
        ILogger<SolutionSession> logger,
        SolutionViewModelServices viewModelServices,
        ISolutionHistoryService? history = null,
        IAutomationTestbenchRunGuard? runGuard = null)
    {
        ArgumentNullException.ThrowIfNull(solution);
        ArgumentNullException.ThrowIfNull(solutionIo);
        ArgumentNullException.ThrowIfNull(uiDispatcher);
        ArgumentNullException.ThrowIfNull(projectRuntimes);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(viewModelServices);

        _solutionIo = solutionIo;
        _uiDispatcher = uiDispatcher;
        _projectRuntimes = projectRuntimes;
        _logger = logger;
        _viewModelServices = viewModelServices;
        _runGuard = runGuard;
        History = history ?? new SolutionHistoryService();
        History.StepApplied += OnHistoryStepApplied;
        History.SubscriberFailed += OnHistorySubscriberFailed;

        // Ensure the solution always has at least one project.
        if (solution.Projects.Count == 0)
        {
            solution.Projects.Add(new Project { Name = "(Untitled Project)" });
        }

        Solution = solution;
        SolutionViewModel = new SolutionViewModel(solution, _viewModelServices);
        HasSolution = solution.Projects.Count > 0;
        CommitSelectedProject(SolutionViewModel.Projects.FirstOrDefault());
        TrackSolutionTree();
    }

    /// <inheritdoc />
    public event EventHandler? SolutionSaving;

    /// <inheritdoc />
    public event EventHandler? SolutionLoaded;

    /// <inheritdoc />
    public event EventHandler? SolutionReplacing;

    /// <inheritdoc />
    public event PropertyChangedEventHandler? ModelChanged;

    /// <inheritdoc />
    public Solution Solution { get; }

    /// <inheritdoc />
    public ISolutionHistoryService History { get; }

    /// <inheritdoc />
    [ObservableProperty]
    public partial SolutionViewModel? SolutionViewModel { get; private set; }

    internal bool HasRunGuard => _runGuard is not null;

    /// <inheritdoc />
    public ProjectViewModel? SelectedProject
    {
        get => _selectedProject;
        set
        {
            if (ReferenceEquals(_selectedProject, value))
            {
                return;
            }

            if (_runGuard is { RequiresDrainBeforeTransition: true })
            {
                throw new InvalidOperationException(
                    "SelectedProject cannot be changed synchronously while an isolated automation testbench run requires drainage. Use SelectProjectAsync instead.");
            }

            CommitSelectedProject(value);
        }
    }

    /// <inheritdoc />
    public async Task<bool> SelectProjectAsync(ProjectViewModel? project, CancellationToken cancellationToken = default)
    {
        if (ReferenceEquals(_selectedProject, project))
        {
            return true;
        }

        using var transition = _runGuard is not null
            ? await _runGuard.BeginTransitionAsync(cancellationToken).ConfigureAwait(true)
            : null;
        if (transition is { ControlResult.Accepted: false })
        {
            return false;
        }

        // Revalidate membership after the drain await so an overlapping solution replacement or removal
        // cannot be overwritten by a stale project instance.
        if (project is not null && (SolutionViewModel is null || !SolutionViewModel.Projects.Contains(project)))
        {
            return false;
        }

        CommitSelectedProject(project);
        return true;
    }

    /// <inheritdoc />
    [ObservableProperty]
    public partial JourneyViewModel? SelectedJourney { get; set; }

    /// <inheritdoc />
    [ObservableProperty]
    public partial string? CurrentSolutionPath { get; set; }

    /// <inheritdoc />
    [ObservableProperty]
    public partial bool HasUnsavedChanges { get; private set; }

    /// <inheritdoc />
    [ObservableProperty]
    public partial bool HasSolution { get; private set; }

    /// <inheritdoc />
    [ObservableProperty]
    public partial SolutionSaveState SolutionSaveState { get; private set; } = SolutionSaveState.NotSaved;

    /// <inheritdoc />
    [ObservableProperty]
    public partial string SolutionSaveStatusText { get; private set; } = "Not saved";

    /// <inheritdoc />
    public bool CanSave => _solutionIo.CanPersist;

    /// <inheritdoc />
    public bool IsAutoSaveSuppressed => Volatile.Read(ref _autoSaveSuppressionCount) > 0;

    /// <inheritdoc />
    public async Task SaveSolutionInternalAsync()
    {
        MarkDirty();
        var requestVersion = BeginAutoSaveRequest();

        if (!_solutionIo.CanPersist)
        {
            SetSaveStatus(SolutionSaveState.NotSaved, "Not saved");
            return;
        }

        var currentPath = CurrentSolutionPath;
        var generation = Volatile.Read(ref _solutionGeneration);
        if (_isShuttingDown || string.IsNullOrWhiteSpace(currentPath))
        {
            SetSaveStatus(
                SolutionSaveState.NotSaved,
                string.IsNullOrWhiteSpace(currentPath)
                    ? "Not saved - choose Save As"
                    : "Not saved - application is shutting down");
            return;
        }

        try
        {
            await SaveCoreAsync(currentPath, allowPathSelection: false, generation, requestVersion).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or InvalidOperationException or NotSupportedException)
        {
            if (IsLatestAutoSaveRequest(requestVersion))
            {
                SetSaveStatus(SolutionSaveState.NotSaved, $"Not saved - {ex.Message}");
            }

            throw;
        }
    }

    /// <inheritdoc />
    public async Task<SolutionSaveResult> SaveSolutionWithStatusAsync()
    {
        await SaveSolutionInternalAsync().ConfigureAwait(false);
        return await _uiDispatcher.InvokeOnUiAsync(() => Task.FromResult(
            new SolutionSaveResult(SolutionSaveState, SolutionSaveStatusText))).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<bool> SaveAsync(bool allowPathSelection) =>
        SaveCoreAsync(CurrentSolutionPath, allowPathSelection, Volatile.Read(ref _solutionGeneration));

    /// <inheritdoc />
    public async Task NewSolutionAsync()
    {
        // Stay on the UI thread: the following steps change collections bound to the UI.
        if (HasUnsavedChanges && !await SaveCoreAsync(CurrentSolutionPath, allowPathSelection: true, Volatile.Read(ref _solutionGeneration)).ConfigureAwait(true))
        {
            return;
        }

        using var transition = _runGuard is not null
            ? await _runGuard.BeginTransitionAsync().ConfigureAwait(true)
            : null;
        if (transition is { ControlResult.Accepted: false })
        {
            throw new InvalidOperationException(
                transition.ControlResult.ControlErrorMessage ?? "New solution blocked because isolated testbench drain failed.");
        }

        using (SuppressAutoSave())
        {
            Interlocked.Increment(ref _solutionGeneration);
            Solution.Projects.Clear();
            Solution.Name = "New Solution";

            var newProject = new Project
            {
                Name = "New Project",
                Journeys = [],
                Workflows = [],
                Trains = []
            };
            Solution.Projects.Add(newProject);

            SolutionViewModel?.Refresh();

            CurrentSolutionPath = null;
            MarkDirty();
            SetSaveStatus(SolutionSaveState.NotSaved, "Not saved - choose Save As");

            ClearSelection();

            // Subscribers of SolutionLoaded change UI-bound collections; stay on the UI thread.
            await _projectRuntimes.LoadAsync([.. Solution.Projects]).ConfigureAwait(true);

            SolutionLoaded?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc />
    public async Task LoadSolutionAsync()
    {
        if (!_solutionIo.CanPersist)
            return;

        var (loadedSolution, path, error) = await _solutionIo.LoadAsync().ConfigureAwait(false);
        await ApplyLoadResultAsync(loadedSolution, path, error).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task LoadSolutionFromPathAsync(string filePath)
    {
        if (!_solutionIo.CanPersist)
            return;

        var (loadedSolution, path, error) = await _solutionIo.LoadFromPathAsync(filePath).ConfigureAwait(false);
        await ApplyLoadResultAsync(loadedSolution, path, error).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task StartRuntimesAsync() => _projectRuntimes.LoadAsync([.. Solution.Projects]);

    /// <inheritdoc />
    public IReadOnlyList<string> GetConnectedProjectNames(IReadOnlyCollection<Guid>? projectIds = null)
    {
        var connected = _projectRuntimes.ConnectedProjectIds;
        return
        [
            .. Solution.Projects
                .Where(project => connected.Contains(project.Id) && (projectIds is null || projectIds.Contains(project.Id)))
                .Select(project => project.Name)
        ];
    }

    /// <inheritdoc />
    public Task ReleaseRuntimesAsync(CancellationToken cancellationToken = default) =>
        _projectRuntimes.ReleaseAsync(cancellationToken);

    /// <inheritdoc />
    public ProjectViewModel AddProject(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (_runGuard is { RequiresDrainBeforeTransition: true })
        {
            throw new InvalidOperationException(
                "Cannot add a project synchronously while an isolated automation testbench run requires drainage.");
        }

        var projectViewModel = new ProjectViewModel(project, _viewModelServices);
        RecordProjectEdit($"Add project {project.Name}", project, projectViewModel, Solution.Projects.Count,
            SolutionViewModel!.Projects.Count, add: true);
        return projectViewModel;
    }

    /// <inheritdoc />
    public void RemoveProject(ProjectViewModel project)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (_runGuard is { RequiresDrainBeforeTransition: true })
        {
            throw new InvalidOperationException(
                "Cannot remove a project synchronously while an isolated automation testbench run requires drainage.");
        }

        var (modelIndex, viewIndex) = (Solution.Projects.IndexOf(project.Model), SolutionViewModel!.Projects.IndexOf(project));
        if (modelIndex < 0 && viewIndex < 0)
        {
            return;
        }

        RecordProjectEdit($"Delete project {project.Name}", project.Model, project, Math.Max(modelIndex, 0), Math.Max(viewIndex, 0), add: false);
    }

    /// <summary>
    /// Adds or removes a project as one history step. Undo of an add and redo of a delete remove the project, which a
    /// connected runtime vetoes (the normal delete asks first and sets every locomotive to speed 0; replay cannot ask),
    /// so the step stays in the history and a message says why.
    /// </summary>
    private void RecordProjectEdit(string description, Project model, ProjectViewModel view, int modelIndex, int viewIndex, bool add)
    {
        void Insert() => InsertProject(model, view, modelIndex, viewIndex);
        void Delete() => DeleteProject(model, view);
        string? RemovalBlocked()
        {
            if (_runGuard is { RequiresDrainBeforeTransition: true })
            {
                return "Cancel or finish the active isolated automation testbench run before Undo or Redo changes projects.";
            }

            return GetConnectedProjectNames([model.Id]).Count > 0
                ? $"Disconnect project {model.Name} from its Z21 before Undo or Redo removes it."
                : null;
        }

        string? HistoryTransitionBlocked(bool isUndo) =>
            _runGuard is { RequiresDrainBeforeTransition: true }
                ? "Cancel or finish the active isolated automation testbench run before Undo or Redo changes projects."
                : (add == isUndo ? RemovalBlocked() : null);

        // A failing change rolls back through the scope; both actions tolerate a half-applied state.
        using (var scope = History.BeginScope(description))
        {
            History.Record(description, add ? Delete : Insert, add ? Insert : Delete,
                blockedReason: HistoryTransitionBlocked);
            if (add)
            {
                Insert();
            }
            else
            {
                Delete();
            }

            scope.Complete();
        }

        if (!IsAutoSaveSuppressed)
        {
            SaveSolutionInternalAsync().Observe(ex => LogAutoSaveFailed(_logger, ex));
        }
    }

    private void InsertProject(Project model, ProjectViewModel view, int modelIndex, int viewIndex)
    {
        if (!Solution.Projects.Contains(model))
        {
            Solution.Projects.Insert(Math.Min(modelIndex, Solution.Projects.Count), model);
            _projectRuntimes.AddAsync(model).Observe(ex => LogProjectActivationFailed(_logger, ex));
        }

        if (!SolutionViewModel!.Projects.Contains(view))
        {
            SolutionViewModel.Projects.Insert(Math.Min(viewIndex, SolutionViewModel.Projects.Count), view);
        }

        SelectedProject = view;
        HasSolution = true;
    }

    private void DeleteProject(Project model, ProjectViewModel view)
    {
        if (Solution.Projects.Remove(model))
        {
            _projectRuntimes.RemoveAsync(model.Id).Observe(ex => LogProjectActivationFailed(_logger, ex));
        }

        SolutionViewModel!.Projects.Remove(view);
        SelectedProject = SolutionViewModel.Projects.FirstOrDefault();
        HasSolution = SelectedProject is not null;
    }

    /// <inheritdoc />
    public void TrackChanges(INotifyPropertyChanged source) => TrackChangesCore(source, SelectedProject);

    private void TrackChangesCore(INotifyPropertyChanged source, ProjectViewModel? owner)
    {
        ArgumentNullException.ThrowIfNull(source);
        source.PropertyChanged -= OnTrackedModelPropertyChanged;
        source.PropertyChanged += OnTrackedModelPropertyChanged;
        if (owner is not null)
        {
            _trackedOwners.AddOrUpdate(source, owner);
        }

        // Undo/redo may have changed an untracked source meanwhile, so the previous values are read again.
        RefreshTrackedSnapshot(source, null);
    }

    /// <inheritdoc />
    public void UntrackChanges(INotifyPropertyChanged source)
    {
        ArgumentNullException.ThrowIfNull(source);
        source.PropertyChanged -= OnTrackedModelPropertyChanged;
    }

    /// <inheritdoc />
    public void NotifyProjectEdited(Project project)
    {
        ArgumentNullException.ThrowIfNull(project);
        _projectRuntimes.UpdateAsync(project).Observe(ex => LogRuntimeUpdateFailed(_logger, ex));
        ModelChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    /// <inheritdoc />
    public IDisposable SuppressAutoSave()
    {
        Interlocked.Increment(ref _autoSaveSuppressionCount);
        return new AutoSaveSuppression(this);
    }

    /// <inheritdoc />
    public void BeginShutdown() => _isShuttingDown = true;

    /// <inheritdoc />
    public async Task DrainPendingSaveAsync()
    {
        if (Interlocked.CompareExchange(ref _drainStarted, 1, 0) != 0)
        {
            return;
        }

        try
        {
            await _saveSemaphore.WaitAsync().ConfigureAwait(false);
            _saveSemaphore.Release();
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        _saveSemaphore.Dispose();
    }

    private void CommitSelectedProject(ProjectViewModel? value)
    {
        var oldValue = _selectedProject;
        if (ReferenceEquals(oldValue, value))
        {
            return;
        }

        _selectedProject = value;
        OnPropertyChanged(nameof(SelectedProject));
        OnSelectedProjectChanged(oldValue, value);
    }

    private void OnSelectedProjectChanged(ProjectViewModel? oldValue, ProjectViewModel? newValue)
    {
        // Selecting a project only decides which runtime the UI shows; every project keeps running.
        // Change tracking does not depend on the selection (SolutionSession.Tracking.cs). A project that is not part of
        // the solution tree, such as one a host assigns directly, is attached while selected and released afterwards.
        _projectRuntimes.SelectProject(newValue?.Model.Id);
        if (oldValue is not null && SolutionViewModel?.Projects.Contains(oldValue) != true)
        {
            UntrackWrapper(oldValue);
        }

        if (newValue is not null)
        {
            TrackWrapper(newValue, newValue);
        }
    }

    partial void OnSelectedJourneyChanged(JourneyViewModel? oldValue, JourneyViewModel? newValue)
    {
        if (oldValue is not null && !IsJourneyInTree(oldValue))
        {
            UntrackWrapper(oldValue);
        }

        if (newValue is not null)
        {
            TrackWrapper(newValue, SelectedProject);
        }
    }

    // A journey of the selected project counts too: that project is attached while selected even outside the tree.
    private bool IsJourneyInTree(JourneyViewModel journey) =>
        SolutionViewModel?.Projects.Any(project => project.Journeys.Contains(journey)) == true
        || SelectedProject?.Journeys.Contains(journey) == true;

    private void OnTrackedModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (IsNonPersistentProperty(e.PropertyName) || IsDerivedMember(sender, e.PropertyName))
        {
            return;
        }

        // Suppressed saves and history replay still change the model, so the next edit must see the new value.
        if (IsAutoSaveSuppressed || History.IsApplyingHistory)
        {
            if (sender is not null)
            {
                RefreshTrackedSnapshot(sender, e.PropertyName);
            }

            return;
        }

        if (sender is not null && !string.IsNullOrEmpty(e.PropertyName))
        {
            TryRecordPropertyChange(sender, e.PropertyName);
        }

        // The runtime reads a snapshot of the project; refresh it so the change takes effect immediately. A change can
        // arrive after another project was selected, so the runtime of the project that owns the source is refreshed.
        // A new Z21 assignment needs a new runtime on the new connection.
        if (OwnerOf(sender) is { } project)
        {
            var update = sender is ProjectViewModel
                && e.PropertyName is nameof(ProjectViewModel.Z21IpAddress) or nameof(ProjectViewModel.Z21Port)
                ? _projectRuntimes.ReplaceAsync(project.Model)
                : _projectRuntimes.UpdateAsync(project.Model);
            update.Observe(ex => LogRuntimeUpdateFailed(_logger, ex));
        }

        ModelChanged?.Invoke(sender, e);
        SaveSolutionInternalAsync().Observe(ex => LogAutoSaveFailed(_logger, ex));
    }

    private async Task ApplyLoadResultAsync(Solution? loadedSolution, string? path, string? error)
    {
        if (!string.IsNullOrEmpty(error))
        {
            throw new InvalidOperationException($"Failed to load solution: {error}");
        }

        if (loadedSolution == null || path == null)
        {
            return;
        }

        var transition = _runGuard is not null
            ? await _runGuard.BeginTransitionAsync().ConfigureAwait(false)
            : null;
        if (transition is { ControlResult.Accepted: false })
        {
            var failureMessage = transition.ControlResult.ControlErrorMessage ?? "Loading solution blocked because isolated testbench drain failed.";
            transition.Dispose();
            throw new InvalidOperationException(failureMessage);
        }

        try
        {
            _uiDispatcher.InvokeOnUi(() =>
            {
                using (transition)
                {
                    ApplyLoadedSolution(loadedSolution, path);
                }
            });
        }
        catch
        {
            transition?.Dispose();
            throw;
        }
    }

    /// <summary>Single source of truth for applying a loaded solution.</summary>
    private void ApplyLoadedSolution(Solution loadedSolution, string path)
    {
        using (SuppressAutoSave())
        {
            Interlocked.Increment(ref _solutionGeneration);
            ClearSelection();

            Solution.Projects.Clear();
            foreach (var project in loadedSolution.Projects)
            {
                Solution.Projects.Add(project);
            }

            Solution.Name = loadedSolution.Name;
            SolutionViewModel?.Refresh();

            CurrentSolutionPath = path;
            HasUnsavedChanges = false;
            SolutionSaveState = SolutionSaveState.Saved;
            SolutionSaveStatusText = "Saved";
            HasSolution = Solution.Projects.Count > 0;

            // One runtime per project; the runtimes of the previous solution are discarded.
            _projectRuntimes.LoadAsync([.. Solution.Projects])
                .Observe(ex => LogProjectActivationFailed(_logger, ex));
            if (Solution.Projects.Count > 0)
            {
                CommitSelectedProject(SolutionViewModel?.Projects.FirstOrDefault());
            }

            OnPropertyChanged(nameof(Solution));
            SolutionLoaded?.Invoke(this, EventArgs.Empty);
        }
    }

    private void ClearSelection()
    {
        SolutionReplacing?.Invoke(this, EventArgs.Empty);
        History.Clear();
        CommitSelectedProject(null);
        SelectedJourney = null;
    }

    /// <summary>Runs after undo, redo or a scope rollback: refreshes the runtime of every affected project and saves once.</summary>
    private void OnHistoryStepApplied(object? sender, HistoryAppliedEventArgs e)
    {
        foreach (var project in e.Owners.OfType<RuntimeOwner>().GroupBy(static o => o.Project))
        {
            var update = project.Any(static o => o.ReplaceRuntime)
                ? _projectRuntimes.ReplaceAsync(project.Key.Model)
                : _projectRuntimes.UpdateAsync(project.Key.Model);
            update.Observe(ex => LogRuntimeUpdateFailed(_logger, ex));
        }

        // Collection steps (rolling stock, trains) name their project directly.
        var refreshed = e.Owners.OfType<RuntimeOwner>().Select(static o => o.Project.Model).ToHashSet();
        foreach (var project in e.Owners.OfType<Project>().Where(project => !refreshed.Contains(project)).Distinct())
        {
            _projectRuntimes.UpdateAsync(project).Observe(ex => LogRuntimeUpdateFailed(_logger, ex));
        }

        ModelChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        SaveSolutionInternalAsync().Observe(ex => LogAutoSaveFailed(_logger, ex));
    }

    private void OnHistorySubscriberFailed(object? sender, System.IO.ErrorEventArgs e) =>
        LogHistorySubscriberFailed(_logger, e.GetException());

    private sealed record RuntimeOwner(ProjectViewModel Project, bool ReplaceRuntime);

    // Workflow actions are renumbered whenever the list changes; the ordinal follows the order. A platform number is data.
    // The workflow raises Actions/ActionSummary for every list change and for every edit of one of its actions; the list
    // changes are steps of their own and an action edit is saved through the action, so neither is a change to record.
    private static bool IsDerivedMember(object? owner, string? name) =>
        (owner as Type ?? owner?.GetType()) is { } type
        && ((typeof(WorkflowActionViewModel).IsAssignableFrom(type) && WorkflowActionViewModel.IsDerivedOrPresentationOnly(name))
            || (typeof(WorkflowViewModel).IsAssignableFrom(type) && name is nameof(WorkflowViewModel.Actions) or nameof(WorkflowViewModel.ActionSummary))
            // The project statistics follow its collections; the collection steps announce themselves (NotifyProjectEdited).
            // The Z21 summary and the simulated flag follow the Z21 address, which is the edit.
            || (typeof(ProjectViewModel).IsAssignableFrom(type) && name is nameof(ProjectViewModel.JourneyCount) or nameof(ProjectViewModel.StationCount)
                or nameof(ProjectViewModel.WorkflowCount) or nameof(ProjectViewModel.TrainCount) or nameof(ProjectViewModel.LocomotiveCount)
                or nameof(ProjectViewModel.WagonCount) or nameof(ProjectViewModel.AutomationScenarioCount)
                or nameof(ProjectViewModel.Z21Summary) or nameof(ProjectViewModel.IsZ21Simulated)));

    private static bool IsNonPersistentProperty(string? name) =>
        name is not null
        && (NonPersistentProperties.Contains(name)
            || name.EndsWith("SearchText", StringComparison.Ordinal)
            || name.EndsWith("FilterText", StringComparison.Ordinal));

    private void RefreshTrackedSnapshot(object source, string? propertyName)
    {
        var tracked = GetTrackedProperties(source.GetType());
        var snapshots = _propertySnapshots.GetOrCreateValue(source);
        if (propertyName is { Length: > 0 })
        {
            if (tracked.TryGetValue(propertyName, out var property))
            {
                snapshots[propertyName] = property.GetValue(source);
            }

            return;
        }

        foreach (var (name, property) in tracked)
        {
            snapshots[name] = property.GetValue(source);
        }
    }

    private void TryRecordPropertyChange(object sender, string propertyName)
    {
        if (!GetTrackedProperties(sender.GetType()).TryGetValue(propertyName, out var property))
        {
            return;
        }

        var snapshots = _propertySnapshots.GetOrCreateValue(sender);
        var newValue = property.GetValue(sender);
        if (!snapshots.TryGetValue(propertyName, out var oldValue) || Equals(oldValue, newValue))
        {
            snapshots[propertyName] = newValue;
            return;
        }

        snapshots[propertyName] = newValue;
        var generation = Volatile.Read(ref _solutionGeneration);
        var objectId = _trackedObjectIds.GetValue(sender, static _ => Guid.NewGuid().ToString("N"));

        // The entry remembers its project (and whether the Z21 connection changed), so undo refreshes that runtime
        // even when another project is selected by then.
        var owner = OwnerOf(sender) is { } project
            ? new RuntimeOwner(project, sender is ProjectViewModel && propertyName is nameof(ProjectViewModel.Z21IpAddress) or nameof(ProjectViewModel.Z21Port))
            : null;
        History.Record(
            $"Edit {propertyName}",
            undo: () => property.SetValue(sender, oldValue),
            redo: () => property.SetValue(sender, newValue),
            canApply: () => generation == Volatile.Read(ref _solutionGeneration) && IsTargetInSolution(sender),
            coalesceKey: $"{objectId}:{propertyName}",
            owner: owner);
    }

    private bool IsTargetInSolution(object target) => target switch
    {
        SolutionViewModel vm => ReferenceEquals(vm.Model, Solution),
        ProjectViewModel vm => Solution.Projects.Contains(vm.Model),
        LocomotiveViewModel vm => Solution.Projects.Any(p => p.Locomotives.Contains(vm.Model)),
        TrainViewModel vm => Solution.Projects.Any(p => p.Trains.Contains(vm.Model)),
        WorkflowViewModel vm => Solution.Projects.Any(p => p.Workflows.Contains(vm.Model)),
        WorkflowActionViewModel vm => Solution.Projects.Any(p => p.Workflows.Any(w => w.Actions.Contains(vm.ToWorkflowAction()))),
        JourneyViewModel vm => Solution.Projects.Any(p => p.Journeys.Contains(vm.Model)),
        StationViewModel vm => Solution.Projects.Any(p => p.Stations.Contains(vm.Model) || p.Journeys.Any(j => j.Stations.Contains(vm.Model))),
        PlatformViewModel vm => Solution.Projects.Any(p => p.Stations.Concat(p.Journeys.SelectMany(j => j.Stations)).Any(s => s.Platforms.Contains(vm.Model))),
        WagonViewModel vm => Solution.Projects.Any(p => p.PassengerWagons.Contains(vm.Model) || p.GoodsWagons.Contains(vm.Model)),
        AutomationScenarioViewModel vm => Solution.Projects.Any(p => p.AutomationScenarios.Contains(vm.Model)),
        _ => true,
    };

    private static Dictionary<string, PropertyInfo> GetTrackedProperties(Type type) =>
        TrackedPropertyCache.GetOrAdd(type, static t =>
            t.GetProperties(BindingFlags.Instance | BindingFlags.Public)
                .Where(p => p is { CanRead: true, CanWrite: true }
                    && p.GetMethod is { IsPublic: true }
                    && p.SetMethod is { IsPublic: true }
                    && p.GetIndexParameters().Length == 0
                    && !typeof(System.Windows.Input.ICommand).IsAssignableFrom(p.PropertyType)
                    && !IsNonPersistentProperty(p.Name)
                    && !IsDerivedMember(t, p.Name))
                .ToDictionary(static p => p.Name, StringComparer.Ordinal));

    private ProjectViewModel? OwnerOf(object? sender) => sender switch
    {
        ProjectViewModel project => project,
        not null when _trackedOwners.TryGetValue(sender, out var owner) => owner,
        _ => SelectedProject
    };

    // Saves enter the write lock before they take their snapshot, so writes happen in snapshot order and a later write
    // never holds an older state. The snapshot is taken on the UI thread: SolutionSaving subscribers and the
    // serialization see one consistent state, and a snapshot is only written to the path of its own solution.
    private async Task<bool> SaveCoreAsync(
        string? currentPath, bool allowPathSelection, long generation, long? autoSaveRequestVersion = null)
    {
        if (!_solutionIo.CanPersist || _isShuttingDown)
            return false;

        if (!await TryEnterSaveAsync().ConfigureAwait(false))
            return false;

        try
        {
            var saved = false;
            var path = currentPath;
            while (await OnUiAsync(() => Task.FromResult(TakeSnapshot(generation))).ConfigureAwait(false) is { } snapshot)
            {
                var (success, writtenPath, error) =
                    await SaveAtPathAsync(snapshot.Solution, path, allowPathSelection).ConfigureAwait(false);
                if (!success || writtenPath is null)
                {
                    if (!string.IsNullOrEmpty(error))
                        throw new InvalidOperationException($"Failed to save solution: {error}");

                    return saved;
                }

                saved = true;
                path = writtenPath;
                var isLatest = await OnUiAsync(() => Task.FromResult(
                    ApplySuccessfulSave(writtenPath, generation, snapshot.EditVersion))).ConfigureAwait(false);

                // An auto-save that is not the latest is followed by the save of the newer edit. A manual save is not:
                // edits made while its picker was open could not be saved without a path, and a caller such as New
                // replaces the solution once the save returns. It writes them to its path before it completes.
                if (isLatest || autoSaveRequestVersion.HasValue)
                    break;
            }

            return saved;
        }
        finally
        {
            ReleaseSaveSemaphore();
        }
    }

    private async Task<bool> TryEnterSaveAsync()
    {
        try
        {
            await _saveSemaphore.WaitAsync().ConfigureAwait(false);
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    /// <summary>Runs <paramref name="work"/> on the UI thread (inline when already there) and returns its result.</summary>
    private Task<T> OnUiAsync<T>(Func<Task<T>> work)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _uiDispatcher.InvokeOnUi(() =>
        {
            try
            {
                _ = CompleteFromAsync(work(), completion);
            }
            catch (Exception ex) when (completion.TrySetException(ex))
            {
                // The awaiting save receives the failure, as it did when SolutionSaving ran inside the save.
            }
        });
        return completion.Task;
    }

    private static async Task CompleteFromAsync<T>(Task<T> work, TaskCompletionSource<T> completion)
    {
        try
        {
            completion.TrySetResult(await work.ConfigureAwait(false));
        }
        catch (Exception ex) when (completion.TrySetException(ex))
        {
            // Forwarded to the awaiting save.
        }
    }

    private SaveSnapshot? TakeSnapshot(long generation)
    {
        // A solution replaced since the request is not saved under its old path.
        if (generation != Volatile.Read(ref _solutionGeneration))
            return null;

        SolutionSaving?.Invoke(this, EventArgs.Empty);
        return new SaveSnapshot(CopyForSave(Solution), Volatile.Read(ref _saveRequestedVersion));
    }

    private static Solution CopyForSave(Solution solution) =>
        JsonSerializer.Deserialize<Solution>(JsonSerializer.Serialize(solution, JsonOptions.Default), JsonOptions.Default)
        ?? throw new InvalidOperationException("The solution could not be copied for saving.");

    private async Task<(bool success, string? path, string? error)> SaveAtPathAsync(
        Solution snapshot, string? currentPath, bool allowPathSelection)
    {
        if (!string.IsNullOrWhiteSpace(currentPath))
            return await _solutionIo.SaveAsync(snapshot, currentPath).ConfigureAwait(false);

        // The picker belongs to the UI thread; the save continues on the thread pool after the snapshot.
        if (allowPathSelection)
            return await OnUiAsync(() => _solutionIo.SaveAsAsync(snapshot)).ConfigureAwait(false);

        return (false, null, null);
    }

    /// <summary>
    /// Applies a written snapshot on the UI thread and returns <see langword="true"/> when no later edit needs saving.
    /// </summary>
    private bool ApplySuccessfulSave(string path, long generation, long editVersion)
    {
        // The file of an earlier solution was written; the loaded solution keeps its own path and state.
        if (generation != Volatile.Read(ref _solutionGeneration))
            return true;

        // Read on the UI thread, where edits happen: an earlier edit is in the snapshot or keeps the solution dirty,
        // and a later edit already sees the new path and saves itself.
        var isLatest = editVersion == Volatile.Read(ref _saveRequestedVersion);
        CurrentSolutionPath = path;
        HasUnsavedChanges = !isLatest;
        SolutionSaveState = isLatest ? SolutionSaveState.Saved : SolutionSaveState.Saving;
        SolutionSaveStatusText = isLatest ? "Saved" : "Saving";
        return isLatest;
    }

    private void ReleaseSaveSemaphore()
    {
        try
        {
            _saveSemaphore.Release();
        }
        catch (ObjectDisposedException)
        {
            // The semaphore was disposed during shutdown while this save was finishing.
        }
    }

    private void MarkDirty() => _uiDispatcher.InvokeOnUi(() => HasUnsavedChanges = true);

    private long BeginAutoSaveRequest()
    {
        var version = Interlocked.Increment(ref _saveRequestedVersion);
        SetSaveStatus(SolutionSaveState.Saving, "Saving");
        return version;
    }

    private bool IsLatestAutoSaveRequest(long version) => version == Volatile.Read(ref _saveRequestedVersion);

    /// <summary>A copy of the solution and the edit version it contains.</summary>
    private sealed record SaveSnapshot(Solution Solution, long EditVersion);

    private void SetSaveStatus(SolutionSaveState state, string text)
    {
        _uiDispatcher.InvokeOnUi(() =>
        {
            SolutionSaveState = state;
            SolutionSaveStatusText = text;
        });
    }

    private sealed class AutoSaveSuppression(SolutionSession session) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                Interlocked.Decrement(ref session._autoSaveSuppressionCount);
            }
        }
    }
}
