// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.ViewModel;

using Backend.Service.AutomationTestbench;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Domain;

using Interface;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using Service;

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;

/// <summary>
/// Singleton CommunityToolkit ViewModel for the isolated Automation Testbench feature.
/// Manages project-owned scenario definitions (saving through <see cref="ISolutionSession"/>)
/// separately from private run execution, virtual-time controls, and trace/comparison projections
/// (which never enter solution change tracking or trigger saves).
/// </summary>
public sealed partial class AutomationTestbenchViewModel : ObservableObject, IDisposable, IAsyncDisposable
{
    private static readonly Action<ILogger, Exception?> LogScenarioAutoSaveFailed =
        LoggerMessage.Define(
            LogLevel.Warning,
            new EventId(1, nameof(LogScenarioAutoSaveFailed)),
            "Automation scenario auto-save failed");

    private readonly ISolutionSession _session;
    private readonly IDialogService _dialogService;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly AutomationTestbenchService _testbenchService;
    private readonly AutomationScenarioValidator _validator;
    private readonly ILogger<AutomationTestbenchViewModel> _logger;

    private ProjectViewModel? _attachedProject;
    private ReadOnlyObservableCollection<AutomationScenarioViewModel>? _readonlyScenarios;
    private AutomationScenarioViewModel? _attachedScenario;
    private long _notificationGeneration;
    private long _runGeneration;
    private object? _activeOwner;
    private int _pendingRunStarts;
    private Task<AutomationControlResult>? _pendingDisposeDrainTask;
    private bool _isActivated;
    private bool _disposed;

    [ObservableProperty]
    public partial AutomationScenarioViewModel? SelectedScenario { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditingLocked))]
    [NotifyPropertyChangedFor(nameof(CanEditScenario))]
    [NotifyPropertyChangedFor(nameof(CanCreateScenario))]
    [NotifyPropertyChangedFor(nameof(StatusSummaryText))]
    [NotifyPropertyChangedFor(nameof(HasRetainedDrainFailure))]
    [NotifyCanExecuteChangedFor(nameof(CreateScenarioCommand))]
    [NotifyCanExecuteChangedFor(nameof(DuplicateSelectedScenarioCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedScenarioCommand))]
    [NotifyCanExecuteChangedFor(nameof(ReconcileInitialStateCommand))]
    [NotifyCanExecuteChangedFor(nameof(PlayCommand))]
    [NotifyCanExecuteChangedFor(nameof(PauseCommand))]
    [NotifyCanExecuteChangedFor(nameof(SingleStepCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestartCommand))]
    public partial AutomationRunnerState RunnerState { get; set; } = AutomationRunnerState.Idle;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasResult))]
    [NotifyPropertyChangedFor(nameof(TerminalStatus))]
    [NotifyPropertyChangedFor(nameof(FirstMismatch))]
    [NotifyPropertyChangedFor(nameof(HasMismatch))]
    [NotifyPropertyChangedFor(nameof(RunErrorCode))]
    [NotifyPropertyChangedFor(nameof(StatusSummaryText))]
    public partial AutomationRunResult? CurrentResult { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentVirtualTimeText))]
    public partial long CurrentVirtualTicks { get; set; }

    [ObservableProperty]
    public partial double PlaybackSpeed { get; set; } = 1.0;

    [ObservableProperty]
    public partial string? ControlErrorCode { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasControlError))]
    public partial string? ControlErrorMessage { get; set; }

    /// <summary>
    /// Initializes a new <see cref="AutomationTestbenchViewModel"/> using project/session/dialog services
    /// and isolated testbench execution control only.
    /// </summary>
    public AutomationTestbenchViewModel(
        ISolutionSession session,
        IDialogService dialogService,
        IUiDispatcher uiDispatcher,
        AutomationTestbenchService testbenchService,
        AutomationScenarioValidator? validator = null,
        ILogger<AutomationTestbenchViewModel>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(uiDispatcher);
        ArgumentNullException.ThrowIfNull(testbenchService);

        _session = session;
        _dialogService = dialogService;
        _uiDispatcher = uiDispatcher;
        _testbenchService = testbenchService;
        _validator = validator ?? new AutomationScenarioValidator();
        _logger = logger ?? NullLogger<AutomationTestbenchViewModel>.Instance;

        _session.PropertyChanged += OnSessionPropertyChanged;
        _session.SolutionLoaded += OnSolutionLoaded;
        _session.History.StepApplied += OnHistoryStepApplied;

        AttachProject(_session.SelectedProject);
        SyncEditorState();
    }

    /// <summary>Gets the persistent operator label identifying isolated test execution.</summary>
    public string IsolatedRunBannerText { get; } = "Isolated test run";

    /// <summary>Gets the persistent operator label identifying synthetic inputs.</summary>
    public string SyntheticInputBannerText { get; } = "Synthetic input";

    /// <summary>Gets whether runner state notifications are currently attached.</summary>
    public bool IsActivated => _isActivated;

    /// <summary>Gets the read-only projection of scenario wrappers owned by the currently selected project.</summary>
    public ReadOnlyObservableCollection<AutomationScenarioViewModel>? Scenarios => _readonlyScenarios;

    /// <summary>Gets whether a project is currently selected.</summary>
    public bool HasSelectedProject => _attachedProject is not null;

    /// <summary>Gets whether a scenario is currently selected.</summary>
    public bool HasSelectedScenario => SelectedScenario is not null;

    /// <summary>
    /// Gets whether scenario definition editing is locked during active execution or drainage,
    /// including while runner state notifications are queued for UI dispatch.
    /// </summary>
    public bool IsEditingLocked =>
        Volatile.Read(ref _pendingRunStarts) > 0
        || IsExecutionStateLocked(RunnerState)
        || IsExecutionStateLocked(_testbenchService.State);

    /// <summary>Gets whether scenario creation is currently permitted.</summary>
    public bool CanCreateScenario => HasSelectedProject && !IsEditingLocked;

    /// <summary>Gets whether definition edits on the selected scenario are currently permitted.</summary>
    public bool CanEditScenario => HasSelectedScenario && !IsEditingLocked;

    /// <summary>Gets whether a recoverable control error is currently displayed.</summary>
    public bool HasControlError => !string.IsNullOrWhiteSpace(ControlErrorMessage);

    /// <summary>Gets whether a prior drain failure retains ownership and blocks replacement runs.</summary>
    public bool HasRetainedDrainFailure => _testbenchService.HasRetainedDrainFailure;

    /// <summary>Gets whether a terminal run result is currently projected.</summary>
    public bool HasResult => CurrentResult is not null;

    /// <summary>Gets the terminal run status of <see cref="CurrentResult"/>, if completed.</summary>
    public AutomationRunStatus? TerminalStatus => CurrentResult?.Status;

    /// <summary>Gets the first failed expectation outcome in saved expectation order, if any.</summary>
    public AutomationComparisonOutcome? FirstMismatch => CurrentResult?.FirstMismatch;

    /// <summary>Gets whether <see cref="CurrentResult"/> includes a failed expectation.</summary>
    public bool HasMismatch => FirstMismatch is not null;

    /// <summary>Gets the safe non-sensitive run error code when present.</summary>
    public string? RunErrorCode => CurrentResult?.ErrorCode;

    /// <summary>Gets the readable formatted virtual elapsed time.</summary>
    public string CurrentVirtualTimeText =>
        TimeSpan.FromTicks(Math.Max(0L, CurrentVirtualTicks)).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);

    /// <summary>Gets the operator-readable status summary distinguishing all lifecycle and terminal states.</summary>
    public string StatusSummaryText => RunnerState switch
    {
        AutomationRunnerState.Idle => "Idle — ready for isolated test run",
        AutomationRunnerState.Validating => "Validating isolated scenario definition...",
        AutomationRunnerState.Running => "Running isolated testbench...",
        AutomationRunnerState.Paused => "Paused",
        AutomationRunnerState.Cancelling => "Cancelling isolated testbench run...",
        AutomationRunnerState.InvalidScenario => "Invalid scenario definition",
        AutomationRunnerState.CompletedWithoutExpectations => "Completed without expectations (no expected behavior verified)",
        AutomationRunnerState.Passed => "Passed — all expectations satisfied",
        AutomationRunnerState.Mismatch => "Mismatch — expectation failed",
        AutomationRunnerState.ExecutionFailed => "Execution failed",
        AutomationRunnerState.Cancelled => "Cancelled",
        AutomationRunnerState.TestbenchError => "Testbench error",
        _ => RunnerState.ToString()
    };

    /// <summary>Gets pre-run definition validation issues for <see cref="SelectedScenario"/>.</summary>
    public ObservableCollection<AutomationValidationIssue> ValidationIssues { get; } = [];

    /// <summary>Gets whether <see cref="ValidationIssues"/> currently contains any issues.</summary>
    public bool HasValidationIssues => ValidationIssues.Count > 0;

    /// <summary>Gets validation issues reported by the latest invalid run.</summary>
    public ObservableCollection<AutomationValidationIssue> RunValidationIssues { get; } = [];

    /// <summary>Gets all comparison outcomes in saved expectation order for the latest run.</summary>
    public ObservableCollection<AutomationComparisonOutcome> ComparisonOutcomes { get; } = [];

    /// <summary>Gets the complete safe chronological trace entries captured by the active or latest run.</summary>
    public ObservableCollection<AutomationTraceEntry> TraceEntries { get; } = [];

    /// <summary>Gets the counter snapshots captured at run start after seeding.</summary>
    public ObservableCollection<AutomationCounterSnapshot> InitialCounterSnapshots { get; } = [];

    /// <summary>Gets the journey snapshots captured at run start after seeding.</summary>
    public ObservableCollection<AutomationJourneySnapshot> InitialJourneySnapshots { get; } = [];

    /// <summary>Gets the counter snapshots captured at run completion.</summary>
    public ObservableCollection<AutomationCounterSnapshot> FinalCounterSnapshots { get; } = [];

    /// <summary>Gets the journey snapshots captured at run completion.</summary>
    public ObservableCollection<AutomationJourneySnapshot> FinalJourneySnapshots { get; } = [];

    /// <summary>Gets the latest counter snapshots (live/paused or final).</summary>
    public ObservableCollection<AutomationCounterSnapshot> CurrentCounterSnapshots { get; } = [];

    /// <summary>Gets the latest journey snapshots showing activation and current stop.</summary>
    public ObservableCollection<AutomationJourneySnapshot> CurrentJourneySnapshots { get; } = [];

    /// <summary>
    /// Attaches private runner notification subscriptions when the testbench surface becomes active.
    /// Safe to call repeatedly.
    /// </summary>
    public void Activate() => ActivateCore(owner: null);

    /// <summary>
    /// Attaches private runner notification subscriptions and transfers active page ownership
    /// to <paramref name="owner"/> so unloading an earlier transient page cannot deactivate a newer page.
    /// </summary>
    public void Activate(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ActivateCore(owner);
    }

    private void ActivateCore(object? owner)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        Volatile.Write(ref _activeOwner, owner);
        AttachProject(_session.SelectedProject);
        if (_isActivated)
        {
            return;
        }

        _isActivated = true;
        _testbenchService.StateChanged += OnRunnerStateChanged;
        OnPropertyChanged(nameof(IsActivated));

        SyncFromServiceSnapshot();
    }

    /// <summary>
    /// Awaits joined cancellation and disposal of any active run before departing the testbench surface.
    /// Does not detach subscriptions until drainage completes; callers should inspect
    /// <see cref="AutomationControlResult.Accepted"/> before committing departure.
    /// </summary>
    public Task<AutomationControlResult> DrainActiveRunAsync() => _testbenchService.CancelIfActiveAsync();

    /// <summary>
    /// Performs joined cancellation/drainage of any active run. Only when drainage succeeds does it
    /// detach private runner subscriptions and advance the notification generation; on a failed drain,
    /// ownership, subscriptions, and active state are retained.
    /// </summary>
    public Task<AutomationControlResult> DeactivateAsync() => DeactivateCoreAsync(owner: null);

    /// <summary>
    /// Performs owner-scoped deactivation: if a newer page instance already owns activation, leaves the
    /// singleton ViewModel active and avoids tearing down the active page's subscriptions.
    /// </summary>
    public Task<AutomationControlResult> DeactivateAsync(object owner)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return DeactivateCoreAsync(owner);
    }

    private async Task<AutomationControlResult> DeactivateCoreAsync(object? owner)
    {
        if (owner is not null && !ReferenceEquals(Volatile.Read(ref _activeOwner), owner))
        {
            return new AutomationControlResult
            {
                Accepted = true,
                State = _testbenchService.State,
                RunResult = _testbenchService.CurrentResult
            };
        }

        var result = await _testbenchService.CancelIfActiveAsync().ConfigureAwait(false);
        if (!result.Accepted || _testbenchService.HasRetainedDrainFailure)
        {
            _uiDispatcher.InvokeOnUi(() =>
            {
                SetControlError(
                    result.ControlErrorCode ?? "testbench.drain_failed",
                    result.ControlErrorMessage ?? "Isolated runtime drain failed; runtime ownership is retained.");
                OnPropertyChanged(nameof(HasRetainedDrainFailure));
                RefreshEditLockState();
            });
            return result;
        }

        if (owner is not null && !ReferenceEquals(Volatile.Read(ref _activeOwner), owner))
        {
            return result;
        }

        Volatile.Write(ref _activeOwner, null);
        _testbenchService.StateChanged -= OnRunnerStateChanged;
        Interlocked.Increment(ref _notificationGeneration);
        _isActivated = false;
        _uiDispatcher.InvokeOnUi(() =>
        {
            OnPropertyChanged(nameof(IsActivated));
            RefreshEditLockState();
        });
        return result;
    }

    /// <summary>Creates a new scenario with explicit initial states for every journey and selects it.</summary>
    [RelayCommand(CanExecute = nameof(CanCreateScenario))]
    public Task<AutomationScenarioViewModel?> CreateScenarioAsync()
    {
        if (_attachedProject is not { } project)
        {
            return Task.FromResult<AutomationScenarioViewModel?>(null);
        }

        if (IsEditingLocked)
        {
            SetControlError("control.editing_locked", "Scenario definitions are locked while a testbench run is active.");
            return Task.FromResult<AutomationScenarioViewModel?>(null);
        }

        ClearControlError();
        var scenario = AutomationScenarioEditingService.CreateDefaultScenario(project.Model);
        var created = AutomationScenarioEditingService.AddScenario(_session, project, scenario, "Add", ReportSaveFailed);
        SelectedScenario = created;
        return Task.FromResult<AutomationScenarioViewModel?>(created);
    }

    /// <summary>Deeply duplicates the selected scenario with renewed owned IDs and selects the copy.</summary>
    [RelayCommand(CanExecute = nameof(CanEditScenario))]
    public Task<AutomationScenarioViewModel?> DuplicateSelectedScenarioAsync()
    {
        if (_attachedProject is not { } project || SelectedScenario is not { } selected)
        {
            return Task.FromResult<AutomationScenarioViewModel?>(null);
        }

        if (IsEditingLocked)
        {
            SetControlError("control.editing_locked", "Scenario definitions are locked while a testbench run is active.");
            return Task.FromResult<AutomationScenarioViewModel?>(null);
        }

        ClearControlError();
        var duplicate = AutomationScenarioEditingService.DuplicateScenario(_session, project, selected.Model, ReportSaveFailed);
        SelectedScenario = duplicate;
        return Task.FromResult<AutomationScenarioViewModel?>(duplicate);
    }

    /// <summary>Deletes the selected scenario after user confirmation.</summary>
    [RelayCommand(CanExecute = nameof(CanEditScenario))]
    public async Task<bool> DeleteSelectedScenarioAsync()
    {
        if (_attachedProject is not { } project || SelectedScenario is not { } selected)
        {
            return false;
        }

        if (IsEditingLocked)
        {
            SetControlError("control.editing_locked", "Scenario definitions are locked while a testbench run is active.");
            return false;
        }

        var confirmed = await _dialogService.ShowConfirmationAsync(
            "Delete scenario",
            $"Delete automation scenario '{selected.Name}'?",
            "Delete",
            "Cancel").ConfigureAwait(true);

        if (!confirmed)
        {
            return false;
        }

        if (IsEditingLocked || !ReferenceEquals(_attachedProject, project) || !project.AutomationScenarios.Contains(selected))
        {
            if (IsEditingLocked)
            {
                SetControlError("control.editing_locked", "Scenario definitions are locked while a testbench run is active.");
            }

            return false;
        }

        ClearControlError();
        var index = project.AutomationScenarios.IndexOf(selected);
        var deleted = AutomationScenarioEditingService.DeleteScenario(_session, project, selected, ReportSaveFailed);
        if (deleted)
        {
            SelectedScenario = project.AutomationScenarios.Count == 0
                ? null
                : project.AutomationScenarios[Math.Min(index, project.AutomationScenarios.Count - 1)];
        }

        return deleted;
    }

    /// <summary>Explicitly reconciles the selected scenario's initial journey state against current project journeys.</summary>
    public bool TryReconcileInitialState()
    {
        return TryApplyDefinitionEdit(
            "Reconcile scenario initial state",
            model =>
            {
                if (_attachedProject is { } project)
                {
                    AutomationScenarioEditingService.ReconcileInitialState(model, project.Model);
                }
            });
    }

    [RelayCommand(CanExecute = nameof(CanEditScenario))]
    private void ReconcileInitialState() => TryReconcileInitialState();

    /// <summary>Renames the selected scenario after enforcing trimmed non-empty project uniqueness.</summary>
    public bool TryRenameSelectedScenario(string newName)
    {
        if (!TryGetEditableContext(out var project, out var selected))
        {
            return false;
        }

        var trimmed = newName?.Trim() ?? string.Empty;
        if (AutomationScenarioEditingService.IsNameInvalidOrDuplicate(project.Model, trimmed, selected.Id))
        {
            SetControlError(
                string.IsNullOrWhiteSpace(trimmed) ? "scenario.invalid_name" : "scenario.duplicate_name",
                string.IsNullOrWhiteSpace(trimmed)
                    ? "Scenario name must not be empty."
                    : $"Scenario name '{trimmed}' already exists in this project.");
            return false;
        }

        ClearControlError();
        selected.Name = trimmed;
        ValidateSelectedScenario();
        return true;
    }

    /// <summary>Updates journey selection for the selected scenario as an undoable, lock-guarded step.</summary>
    public bool TrySetJourneySelected(Guid journeyId, bool isSelected) =>
        TryExecuteEditingAction(
            (project, selected) => AutomationScenarioEditingService.SetJourneySelected(
                _session, project.Model, selected, journeyId, isSelected, ReportSaveFailed));

    /// <summary>Updates workflow selection for the selected scenario as an undoable, lock-guarded step.</summary>
    public bool TrySetWorkflowSelected(Guid workflowId, bool isSelected) =>
        TryExecuteEditingAction(
            (project, selected) => AutomationScenarioEditingService.SetWorkflowSelected(
                _session, project.Model, selected, workflowId, isSelected, ReportSaveFailed));

    /// <summary>Adds or updates a counter seed for the selected scenario as an undoable, lock-guarded step.</summary>
    public bool TrySetCounterSeed(uint inPort, ulong count) =>
        TryExecuteEditingAction(
            (project, selected) => AutomationScenarioEditingService.SetCounterSeed(
                _session, project.Model, selected, inPort, count, ReportSaveFailed));

    /// <summary>Removes a counter seed from the selected scenario as an undoable, lock-guarded step.</summary>
    public bool TryRemoveCounterSeed(uint inPort) =>
        TryExecuteEditingAction(
            (project, selected) => AutomationScenarioEditingService.RemoveCounterSeed(
                _session, project.Model, selected, inPort, ReportSaveFailed));

    /// <summary>Updates a journey initial state in the selected scenario as an undoable, lock-guarded step.</summary>
    public bool TrySetJourneyInitialState(Guid journeyId, bool isActive, Guid? currentStopId, int? currentStopIndex) =>
        TryExecuteEditingAction(
            (project, selected) => AutomationScenarioEditingService.SetJourneyInitialState(
                _session, project.Model, selected, journeyId, isActive, currentStopId, currentStopIndex, ReportSaveFailed));

    /// <summary>Adds or updates a feedback synthetic input in the selected scenario as an undoable, lock-guarded step.</summary>
    public bool TryAddOrUpdateFeedbackInput(FeedbackSyntheticInput input) =>
        TryExecuteEditingAction(
            (project, selected) => AutomationScenarioEditingService.AddOrUpdateFeedbackInput(
                _session, project.Model, selected, input, ReportSaveFailed));

    /// <summary>Removes a synthetic input from the selected scenario as an undoable, lock-guarded step.</summary>
    public bool TryRemoveInput(Guid inputId) =>
        TryExecuteEditingAction(
            (project, selected) => AutomationScenarioEditingService.RemoveInput(
                _session, project.Model, selected, inputId, ReportSaveFailed));

    /// <summary>Adds or updates an expectation in the selected scenario as an undoable, lock-guarded step.</summary>
    public bool TryAddOrUpdateExpectation(AutomationExpectation expectation) =>
        TryExecuteEditingAction(
            (project, selected) => AutomationScenarioEditingService.AddOrUpdateExpectation(
                _session, project.Model, selected, expectation, ReportSaveFailed));

    /// <summary>Removes an expectation from the selected scenario as an undoable, lock-guarded step.</summary>
    public bool TryRemoveExpectation(Guid expectationId) =>
        TryExecuteEditingAction(
            (project, selected) => AutomationScenarioEditingService.RemoveExpectation(
                _session, project.Model, selected, expectationId, ReportSaveFailed));

    /// <summary>Applies an undoable, persisted definition edit to the selected scenario unless editing is locked.</summary>
    public bool TryApplyDefinitionEdit(string description, Action<AutomationScenario> mutate, string? coalesceKey = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentNullException.ThrowIfNull(mutate);

        return TryExecuteEditingAction(
            (project, selected) => AutomationScenarioEditingService.ApplyScenarioMutation(
                _session,
                project.Model,
                selected,
                description,
                mutate,
                coalesceKey,
                ReportSaveFailed));
    }

    /// <summary>Re-evaluates pre-run structural and project-relative validation issues for <see cref="SelectedScenario"/>.</summary>
    [RelayCommand]
    public void ValidateSelectedScenario()
    {
        ValidationIssues.Clear();
        if (_attachedProject is not { } project || SelectedScenario is not { } selected)
        {
            OnPropertyChanged(nameof(HasValidationIssues));
            return;
        }

        var result = _validator.Validate(
            project.Model,
            selected.Model,
            AutomationExecutionTarget.IsolatedTestbench,
            project.Model.AutomationScenarios);

        foreach (var issue in result.Issues)
        {
            ValidationIssues.Add(issue);
        }

        OnPropertyChanged(nameof(HasValidationIssues));
    }

    /// <summary>Starts an isolated run from idle/terminal state, or resumes when currently paused.</summary>
    [RelayCommand(CanExecute = nameof(CanPlay))]
    public async Task<AutomationControlResult> PlayAsync(CancellationToken cancellationToken = default)
    {
        if (_testbenchService.HasRetainedDrainFailure)
        {
            return RejectLocally("testbench.drain_failed", "Previous isolated runtime drain failed; runtime ownership is retained and replacement is blocked.");
        }

        var activationGen = Volatile.Read(ref _notificationGeneration);

        if (_testbenchService.State == AutomationRunnerState.Paused)
        {
            ClearControlError();
            var resumed = await _testbenchService.PlayAsync(cancellationToken).ConfigureAwait(true);
            ApplyControlResult(resumed, activationGen);
            return resumed;
        }

        if (_attachedProject is not { } project || SelectedScenario is not { } selected)
        {
            return RejectLocally("control.no_scenario", "Select a scenario before starting an isolated run.");
        }

        var startedIdle = IsIdleOrTerminal(_testbenchService.State);
        if (startedIdle)
        {
            Interlocked.Increment(ref _runGeneration);
            Interlocked.Increment(ref _pendingRunStarts);
            ClearControlError();
            RefreshEditLockState();
        }

        try
        {
            var result = await _testbenchService.PlayAsync(BuildRunRequest(project.Model, selected.Model), cancellationToken).ConfigureAwait(true);
            ApplyControlResult(result, activationGen);
            return result;
        }
        finally
        {
            if (startedIdle)
            {
                Interlocked.Decrement(ref _pendingRunStarts);
                RefreshEditLockState();
            }
        }
    }

    /// <summary>Requests the active run to finish the current virtual instant and pause.</summary>
    [RelayCommand(CanExecute = nameof(CanPause))]
    public async Task<AutomationControlResult> PauseAsync()
    {
        var activationGen = Volatile.Read(ref _notificationGeneration);
        var result = await _testbenchService.PauseAsync().ConfigureAwait(true);
        ApplyControlResult(result, activationGen);
        return result;
    }

    /// <summary>Initializes (if idle/terminal) and advances exactly one virtual instant, then pauses or completes.</summary>
    [RelayCommand(CanExecute = nameof(CanSingleStep))]
    public async Task<AutomationControlResult> SingleStepAsync(CancellationToken cancellationToken = default)
    {
        if (_testbenchService.HasRetainedDrainFailure)
        {
            return RejectLocally("testbench.drain_failed", "Previous isolated runtime drain failed; runtime ownership is retained and replacement is blocked.");
        }

        var activationGen = Volatile.Read(ref _notificationGeneration);

        if (_testbenchService.State == AutomationRunnerState.Paused)
        {
            ClearControlError();
            var stepped = await _testbenchService.SingleStepAsync(cancellationToken).ConfigureAwait(true);
            ApplyControlResult(stepped, activationGen);
            return stepped;
        }

        if (_attachedProject is not { } project || SelectedScenario is not { } selected)
        {
            return RejectLocally("control.no_scenario", "Select a scenario before stepping.");
        }

        var startedIdle = IsIdleOrTerminal(_testbenchService.State);
        if (startedIdle)
        {
            Interlocked.Increment(ref _runGeneration);
            Interlocked.Increment(ref _pendingRunStarts);
            ClearControlError();
            RefreshEditLockState();
        }

        try
        {
            var result = await _testbenchService.SingleStepAsync(BuildRunRequest(project.Model, selected.Model), cancellationToken).ConfigureAwait(true);
            ApplyControlResult(result, activationGen);
            return result;
        }
        finally
        {
            if (startedIdle)
            {
                Interlocked.Decrement(ref _pendingRunStarts);
                RefreshEditLockState();
            }
        }
    }

    /// <summary>Cancels the active isolated run and awaits complete owned drainage while retaining the trace.</summary>
    [RelayCommand(CanExecute = nameof(CanCancel))]
    public async Task<AutomationControlResult> CancelAsync()
    {
        var activationGen = Volatile.Read(ref _notificationGeneration);
        var result = await _testbenchService.CancelAsync().ConfigureAwait(true);
        ApplyControlResult(result, activationGen);
        return result;
    }

    /// <summary>Disposes any active run cleanly, revalidates current definitions, and starts a fresh isolated run.</summary>
    [RelayCommand(CanExecute = nameof(CanRestart))]
    public async Task<AutomationControlResult> RestartAsync(CancellationToken cancellationToken = default)
    {
        if (_testbenchService.HasRetainedDrainFailure)
        {
            return RejectLocally("testbench.drain_failed", "Previous isolated runtime drain failed; runtime ownership is retained and replacement is blocked.");
        }

        if (_attachedProject is not { } project || SelectedScenario is not { } selected)
        {
            return RejectLocally("control.no_scenario", "Select a scenario before restarting.");
        }

        var activationGen = Volatile.Read(ref _notificationGeneration);
        var drained = await _testbenchService.CancelIfActiveAsync().ConfigureAwait(true);
        if (!drained.Accepted || _testbenchService.HasRetainedDrainFailure)
        {
            ApplyControlResult(drained, activationGen);
            return drained;
        }

        Interlocked.Increment(ref _runGeneration);
        Interlocked.Increment(ref _pendingRunStarts);
        ClearControlError();
        RefreshEditLockState();

        try
        {
            var result = await _testbenchService.RestartAsync(BuildRunRequest(project.Model, selected.Model), cancellationToken).ConfigureAwait(true);
            ApplyControlResult(result, activationGen);
            return result;
        }
        finally
        {
            Interlocked.Decrement(ref _pendingRunStarts);
            RefreshEditLockState();
        }
    }

    /// <summary>
    /// Updates the finite positive wall-time playback speed. Updates the saved scenario definition when editing
    /// is unlocked; during an active run updates only live pacing without saving definition changes.
    /// </summary>
    public AutomationControlResult SetPlaybackSpeed(double speed)
    {
        var activationGen = Volatile.Read(ref _notificationGeneration);
        var result = _testbenchService.SetPlaybackSpeed(speed);
        if (!result.Accepted)
        {
            ApplyControlResult(result, activationGen);
            return result;
        }

        ClearControlError();
        PlaybackSpeed = speed;

        if (!IsEditingLocked && SelectedScenario is { } selected)
        {
            selected.PlaybackSpeed = speed;
        }

        return result;
    }

    [RelayCommand]
    private void ApplyPlaybackSpeed(double speed) => SetPlaybackSpeed(speed);

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (IsExecutionStateLocked(_testbenchService.State))
        {
            _pendingDisposeDrainTask ??= _testbenchService.CancelIfActiveAsync();
        }

        CleanupSubscriptions();
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            if (_pendingDisposeDrainTask is { } pendingDrain)
            {
                await pendingDrain.ConfigureAwait(false);
            }
            else if (IsExecutionStateLocked(_testbenchService.State))
            {
                await _testbenchService.CancelIfActiveAsync().ConfigureAwait(false);
            }

            return;
        }

        await DeactivateAsync().ConfigureAwait(false);
        if (_testbenchService.HasRetainedDrainFailure)
        {
            return;
        }

        CleanupSubscriptions();
        GC.SuppressFinalize(this);
    }

    private void CleanupSubscriptions()
    {
        _disposed = true;
        _isActivated = false;
        Interlocked.Increment(ref _notificationGeneration);
        _testbenchService.StateChanged -= OnRunnerStateChanged;
        _session.PropertyChanged -= OnSessionPropertyChanged;
        _session.SolutionLoaded -= OnSolutionLoaded;
        _session.History.StepApplied -= OnHistoryStepApplied;
        DetachScenario();
        DetachProject();
    }

    private bool CanPlay() =>
        HasSelectedScenario
        && !HasRetainedDrainFailure
        && (IsIdleOrTerminal(RunnerState) || RunnerState == AutomationRunnerState.Paused);

    private bool CanPause() => RunnerState == AutomationRunnerState.Running && !HasRetainedDrainFailure;

    private bool CanSingleStep() =>
        HasSelectedScenario
        && !HasRetainedDrainFailure
        && (IsIdleOrTerminal(RunnerState) || RunnerState == AutomationRunnerState.Paused);

    private bool CanCancel() =>
        RunnerState is AutomationRunnerState.Validating
            or AutomationRunnerState.Running
            or AutomationRunnerState.Paused
            or AutomationRunnerState.Cancelling;

    private bool CanRestart() => HasSelectedScenario && !HasRetainedDrainFailure;

    private bool TryGetEditableContext(out ProjectViewModel project, out AutomationScenarioViewModel selected)
    {
        if (_attachedProject is not { } attachedProject || SelectedScenario is not { } selectedScenario)
        {
            SetControlError("control.no_scenario", "Select a scenario before editing.");
            project = null!;
            selected = null!;
            return false;
        }

        if (IsEditingLocked)
        {
            SetControlError("control.editing_locked", "Scenario definitions are locked while a testbench run is active.");
            project = null!;
            selected = null!;
            return false;
        }

        project = attachedProject;
        selected = selectedScenario;
        return true;
    }

    private bool TryExecuteEditingAction(Func<ProjectViewModel, AutomationScenarioViewModel, bool> action)
    {
        if (!TryGetEditableContext(out var project, out var selected))
        {
            return false;
        }

        ClearControlError();
        var changed = action(project, selected);
        ValidateSelectedScenario();
        if (changed)
        {
            SyncEditorState();
        }
        return changed;
    }

    partial void OnSelectedScenarioChanged(AutomationScenarioViewModel? oldValue, AutomationScenarioViewModel? newValue)
    {
        _ = oldValue;
        AttachScenario(newValue);

        if (newValue is not null && !IsEditingLocked)
        {
            PlaybackSpeed = newValue.PlaybackSpeed;
        }

        OnPropertyChanged(nameof(HasSelectedScenario));
        OnPropertyChanged(nameof(CanEditScenario));
        DuplicateSelectedScenarioCommand.NotifyCanExecuteChanged();
        DeleteSelectedScenarioCommand.NotifyCanExecuteChanged();
        ReconcileInitialStateCommand.NotifyCanExecuteChanged();
        PlayCommand.NotifyCanExecuteChanged();
        SingleStepCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();

        ValidateSelectedScenario();
        SyncEditorState();
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _ = sender;
        if (e.PropertyName == nameof(ISolutionSession.SelectedProject))
        {
            AttachProject(_session.SelectedProject);
        }
    }

    private void OnSolutionLoaded(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        AttachProject(_session.SelectedProject);
        SyncEditorState();
    }

    private void OnHistoryStepApplied(object? sender, HistoryAppliedEventArgs e)
    {
        _ = sender;
        _ = e;
        SelectedScenario?.Refresh();
        if (SelectedScenario is not null && Scenarios?.Contains(SelectedScenario) != true)
        {
            SelectedScenario = Scenarios?.FirstOrDefault();
        }

        ValidateSelectedScenario();
        SyncEditorState();
    }

    private void AttachProject(ProjectViewModel? project)
    {
        if (ReferenceEquals(_attachedProject, project))
        {
            return;
        }

        DetachProject();
        _attachedProject = project;

        if (_attachedProject is not null)
        {
            _readonlyScenarios = new ReadOnlyObservableCollection<AutomationScenarioViewModel>(_attachedProject.AutomationScenarios);
            _attachedProject.AutomationScenarios.CollectionChanged += OnScenariosCollectionChanged;
            foreach (var scenarioVm in _attachedProject.AutomationScenarios)
            {
                WireScenarioGuards(scenarioVm, _attachedProject.Model);
            }
        }
        else
        {
            _readonlyScenarios = null;
        }

        OnPropertyChanged(nameof(Scenarios));
        OnPropertyChanged(nameof(HasSelectedProject));
        OnPropertyChanged(nameof(CanCreateScenario));
        CreateScenarioCommand.NotifyCanExecuteChanged();

        SelectedScenario = _attachedProject?.AutomationScenarios.FirstOrDefault();
        SyncEditorState();
    }

    private void DetachProject()
    {
        if (_attachedProject is not null)
        {
            _attachedProject.AutomationScenarios.CollectionChanged -= OnScenariosCollectionChanged;
            foreach (var scenarioVm in _attachedProject.AutomationScenarios)
            {
                ClearScenarioGuards(scenarioVm);
            }

            _attachedProject = null;
            _readonlyScenarios = null;
        }
    }

    private void AttachScenario(AutomationScenarioViewModel? scenario)
    {
        if (ReferenceEquals(_attachedScenario, scenario))
        {
            return;
        }

        DetachScenario();
        _attachedScenario = scenario;

        if (_attachedScenario is not null)
        {
            if (_attachedProject is not null)
            {
                WireScenarioGuards(_attachedScenario, _attachedProject.Model);
            }

            _attachedScenario.PropertyChanged += OnScenarioDefinitionPropertyChanged;
        }
    }

    private void DetachScenario()
    {
        if (_attachedScenario is not null)
        {
            _attachedScenario.PropertyChanged -= OnScenarioDefinitionPropertyChanged;
            _attachedScenario = null;
        }
    }

    private void WireScenarioGuards(AutomationScenarioViewModel scenarioVm, Project project)
    {
        scenarioVm.EditLockPredicate = () => IsEditingLocked;
        scenarioVm.NameRejectionPredicate = candidate =>
            AutomationScenarioEditingService.IsNameInvalidOrDuplicate(project, candidate, scenarioVm.Id);
        scenarioVm.EditBlockedCallback = SetControlError;
        scenarioVm.SuppressTrackingScopeFactory = _session.SuppressAutoSave;
    }

    private static void ClearScenarioGuards(AutomationScenarioViewModel scenarioVm)
    {
        scenarioVm.EditLockPredicate = null;
        scenarioVm.NameRejectionPredicate = null;
        scenarioVm.EditBlockedCallback = null;
        scenarioVm.SuppressTrackingScopeFactory = null;
    }

    private void OnScenariosCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _ = sender;
        if (e.OldItems is not null)
        {
            foreach (var removed in e.OldItems.OfType<AutomationScenarioViewModel>())
            {
                ClearScenarioGuards(removed);
            }
        }

        if (e.NewItems is not null && _attachedProject is not null)
        {
            foreach (var added in e.NewItems.OfType<AutomationScenarioViewModel>())
            {
                WireScenarioGuards(added, _attachedProject.Model);
            }
        }

        if (SelectedScenario is not null && Scenarios?.Contains(SelectedScenario) != true)
        {
            SelectedScenario = Scenarios?.FirstOrDefault();
        }
        else
        {
            ValidateSelectedScenario();
        }
    }

    private void OnScenarioDefinitionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _ = sender;
        if (e.PropertyName == nameof(AutomationScenarioViewModel.PlaybackSpeed)
            && !IsEditingLocked
            && SelectedScenario is { } selected)
        {
            PlaybackSpeed = selected.PlaybackSpeed;
        }

        ValidateSelectedScenario();
        SyncEditorState();
    }

    private void OnRunnerStateChanged(object? sender, AutomationRunnerStateChangedEventArgs e)
    {
        _ = sender;
        var activationGen = Volatile.Read(ref _notificationGeneration);
        var runGen = Volatile.Read(ref _runGeneration);
        var trace = e.Result?.Trace ?? _testbenchService.SnapshotCurrentTrace();
        var stateSnapshot = e.Result?.FinalState ?? _testbenchService.SnapshotCurrentState();

        _uiDispatcher.InvokeOnUi(() => ApplyRunnerNotification(activationGen, runGen, e, trace, stateSnapshot));
    }

    private void ApplyRunnerNotification(
        long activationGeneration,
        long runGeneration,
        AutomationRunnerStateChangedEventArgs e,
        AutomationTrace trace,
        AutomationInitialStateSnapshot stateSnapshot)
    {
        if (_disposed
            || !_isActivated
            || activationGeneration != Volatile.Read(ref _notificationGeneration)
            || runGeneration != Volatile.Read(ref _runGeneration))
        {
            return;
        }

        RunnerState = e.CurrentState;
        CurrentVirtualTicks = e.VirtualTicks;

        if (e.CurrentState == AutomationRunnerState.Validating)
        {
            CurrentResult = null;
            RunValidationIssues.Clear();
            ComparisonOutcomes.Clear();
            TraceEntries.Clear();
            InitialCounterSnapshots.Clear();
            InitialJourneySnapshots.Clear();
            FinalCounterSnapshots.Clear();
            FinalJourneySnapshots.Clear();
            CurrentCounterSnapshots.Clear();
            CurrentJourneySnapshots.Clear();
            NotifyProjectionCollectionFlags();
            return;
        }

        if (e.Result is { } result)
        {
            ProjectTerminalResult(result);
        }
        else
        {
            ReplaceCollection(TraceEntries, trace.Entries);
            ReplaceCollection(CurrentCounterSnapshots, stateSnapshot.Counters);
            ReplaceCollection(CurrentJourneySnapshots, stateSnapshot.Journeys);
            NotifyProjectionCollectionFlags();
        }
    }

    private void ApplyControlResult(AutomationControlResult result, long activationGeneration)
    {
        if (_disposed || activationGeneration != Volatile.Read(ref _notificationGeneration))
        {
            return;
        }

        if (!result.Accepted)
        {
            SetControlError(
                result.ControlErrorCode ?? "control.rejected",
                result.ControlErrorMessage ?? "Automation control was rejected.");
            OnPropertyChanged(nameof(HasRetainedDrainFailure));
            return;
        }

        ClearControlError();
        if (!_isActivated)
        {
            RunnerState = result.State;
            CurrentVirtualTicks = _testbenchService.CurrentVirtualTicks;
            if (result.RunResult is { } runResult)
            {
                ProjectTerminalResult(runResult);
            }
        }
    }

    private void RefreshEditLockState()
    {
        OnPropertyChanged(nameof(IsEditingLocked));
        OnPropertyChanged(nameof(CanEditScenario));
        OnPropertyChanged(nameof(CanCreateScenario));
        CreateScenarioCommand.NotifyCanExecuteChanged();
        DuplicateSelectedScenarioCommand.NotifyCanExecuteChanged();
        DeleteSelectedScenarioCommand.NotifyCanExecuteChanged();
        ReconcileInitialStateCommand.NotifyCanExecuteChanged();
        NotifyEditorEditLockCommandsChanged();
    }

    private void SyncFromServiceSnapshot()
    {
        RunnerState = _testbenchService.State;
        CurrentVirtualTicks = _testbenchService.CurrentVirtualTicks;

        if (_testbenchService.CurrentResult is { } result)
        {
            ProjectTerminalResult(result);
        }
        else
        {
            var trace = _testbenchService.SnapshotCurrentTrace();
            var stateSnapshot = _testbenchService.SnapshotCurrentState();
            ReplaceCollection(TraceEntries, trace.Entries);
            ReplaceCollection(CurrentCounterSnapshots, stateSnapshot.Counters);
            ReplaceCollection(CurrentJourneySnapshots, stateSnapshot.Journeys);
        }
    }

    private void ProjectTerminalResult(AutomationRunResult result)
    {
        CurrentResult = result;
        ReplaceCollection(RunValidationIssues, result.ValidationIssues);
        ReplaceCollection(ComparisonOutcomes, result.ComparisonOutcomes);
        ReplaceCollection(TraceEntries, result.Trace.Entries);
        ReplaceCollection(InitialCounterSnapshots, result.InitialState.Counters);
        ReplaceCollection(InitialJourneySnapshots, result.InitialState.Journeys);
        ReplaceCollection(FinalCounterSnapshots, result.FinalState.Counters);
        ReplaceCollection(FinalJourneySnapshots, result.FinalState.Journeys);
        ReplaceCollection(CurrentCounterSnapshots, result.FinalState.Counters);
        ReplaceCollection(CurrentJourneySnapshots, result.FinalState.Journeys);
        NotifyProjectionCollectionFlags();
    }

    private AutomationControlResult RejectLocally(string code, string message)
    {
        SetControlError(code, message);
        return new AutomationControlResult
        {
            Accepted = false,
            State = RunnerState,
            ControlErrorCode = code,
            ControlErrorMessage = message,
            RunResult = CurrentResult
        };
    }

    private void SetControlError(string code, string message)
    {
        ControlErrorCode = code;
        ControlErrorMessage = message;
    }

    private void ClearControlError()
    {
        ControlErrorCode = null;
        ControlErrorMessage = null;
    }

    private void ReportSaveFailed(Exception exception) =>
        LogScenarioAutoSaveFailed(_logger, exception);

    private static AutomationRunRequest BuildRunRequest(Project project, AutomationScenario scenario) => new()
    {
        Project = project,
        Scenario = scenario,
        ExecutionTarget = AutomationExecutionTarget.IsolatedTestbench,
        SiblingScenarios = project.AutomationScenarios
    };

    private static bool IsExecutionStateLocked(AutomationRunnerState state) =>
        state is AutomationRunnerState.Validating
            or AutomationRunnerState.Running
            or AutomationRunnerState.Paused
            or AutomationRunnerState.Cancelling;

    private static bool IsIdleOrTerminal(AutomationRunnerState state) =>
        state is AutomationRunnerState.Idle
            or AutomationRunnerState.InvalidScenario
            or AutomationRunnerState.CompletedWithoutExpectations
            or AutomationRunnerState.Passed
            or AutomationRunnerState.Mismatch
            or AutomationRunnerState.ExecutionFailed
            or AutomationRunnerState.Cancelled
            or AutomationRunnerState.TestbenchError;

    private static void ReplaceCollection<T>(ObservableCollection<T> target, IReadOnlyList<T> items)
    {
        target.Clear();
        foreach (var item in items)
        {
            target.Add(item);
        }
    }
}
