// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.SharedUI.Desktop.ViewModel;

using Backend.Interface;

using Common.Extension;
using Common.Events;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Domain;

using Interface;

using Service;

using Microsoft.Extensions.Logging;

using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;

using Moba.SharedUI.ViewModel.Action;
using Domain.Enum;
using Moba.SharedUI.ViewModel;

/// <summary>Describes one project reference that prevents silent workflow deletion.</summary>
public sealed record WorkflowReference(string OwnerType, Guid OwnerId, string OwnerName, string Location);

/// <summary>
/// Owns the shared workflow catalog, editor selection, validation, reference safety, and save coordination.
/// </summary>
public sealed partial class WorkflowLibraryViewModel : ObservableObject, IDisposable
{
    private readonly ISolutionSession _session;
    private readonly IDialogService _dialogService;
    private readonly IWorkflowValidator _validator;
    private readonly ILogger<WorkflowLibraryViewModel> _logger;
    private readonly IWorkflowDryRunService _dryRunService;
    private readonly IWorkflowTraceStore _traceStore;
    private readonly IEventBus _eventBus;
    private readonly Guid _traceSubscriptionId;
    private CancellationTokenSource? _dryRunCancellation;
    private ProjectViewModel? _subscribedProject;
    private WorkflowViewModel? _orderWorkflow;
    private IReadOnlyList<WorkflowActionViewModel> _actionOrderBaseline = [];
    private bool _disposed;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private WorkflowViewModel? _selectedWorkflow;

    [ObservableProperty]
    private WorkflowActionViewModel? _selectedAction;

    [ObservableProperty]
    private string _lastDeletionBlockMessage = string.Empty;

    [ObservableProperty]
    private bool _isDryRunRunning;

    [ObservableProperty]
    private string _lastDryRunStatus = "Not run";

    private bool _isGraphViewActive = true;

    /// <summary>Gets or sets whether the graphical node canvas is active.</summary>
    public bool IsGraphViewActive
    {
        get => _isGraphViewActive;
        set
        {
            if (SetProperty(ref _isGraphViewActive, value))
            {
                OnPropertyChanged(nameof(IsListViewActive));
            }
        }
    }

    /// <summary>Gets or sets whether the tabular action list view is active (inverse of <see cref="IsGraphViewActive"/>).</summary>
    public bool IsListViewActive
    {
        get => !IsGraphViewActive;
        set => IsGraphViewActive = !value;
    }

    /// <summary>Creates a shared workflow-library coordinator.</summary>
    /// <param name="session">The session whose selected project is edited; every add, delete and reorder is one history step.</param>
    /// <param name="dialogService">Confirms deletions; hosts without dialogs register <see cref="Moba.SharedUI.Service.NullDialogService"/>.</param>
    /// <param name="validator">Validates the selected project's workflows.</param>
    /// <param name="dryRunService">Plans the selected workflow for the test run.</param>
    /// <param name="traceStore">Retained lifecycle entries shown for the selected workflow.</param>
    /// <param name="eventBus">Lifecycle events that refresh the trace.</param>
    /// <param name="logger">Logger for auto-save failures.</param>
    public WorkflowLibraryViewModel(
        ISolutionSession session,
        IDialogService dialogService,
        IWorkflowValidator validator,
        IWorkflowDryRunService dryRunService,
        IWorkflowTraceStore traceStore,
        IEventBus eventBus,
        ILogger<WorkflowLibraryViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(dryRunService);
        ArgumentNullException.ThrowIfNull(traceStore);
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(logger);
        _session = session;
        _dialogService = dialogService;
        _validator = validator;
        _logger = logger;
        _dryRunService = dryRunService;
        _traceStore = traceStore;
        _eventBus = eventBus;
        _traceSubscriptionId = _eventBus.Subscribe<WorkflowLifecycleEvent>(OnWorkflowLifecycleEvent);
        _session.PropertyChanged += OnProjectContextPropertyChanged;
        AttachProject(_session.SelectedProject);
        RefreshTrace();
    }

    /// <summary>Gets the authoritative wrappers owned by the selected project.</summary>
    public ObservableCollection<WorkflowViewModel>? Workflows => _session.SelectedProject?.Workflows;

    /// <summary>Gets workflows filtered without creating replacement wrappers.</summary>
    public IEnumerable<WorkflowViewModel> FilteredWorkflows => (Workflows ?? [])
        .Where(workflow => string.IsNullOrWhiteSpace(SearchText)
            || workflow.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase));

    /// <summary>Gets validation issues for the selected project in deterministic validator order.</summary>
    public ObservableCollection<WorkflowValidationIssue> ValidationIssues { get; } = [];

    /// <summary>Gets references that prevented the last deletion attempt.</summary>
    public ObservableCollection<WorkflowReference> DeletionReferences { get; } = [];

    /// <summary>Gets the selected workflow's retained lifecycle entries in newest-first order.</summary>
    public ObservableCollection<WorkflowLifecycleEvent> TraceEntries { get; } = [];

    /// <summary>Gets the last dry run's planned external effects in deterministic order.</summary>
    public ObservableCollection<WorkflowPlannedEffect> PlannedEffects { get; } = [];

    /// <summary>Gets whether a dry run is available for the current selection.</summary>
    public bool CanDryRun => this.SelectedWorkflow != null;

    /// <summary>Gets the selected action editor, or general workflow settings.</summary>
    public object? SelectedEditorObject => (object?)this.SelectedAction ?? this.SelectedWorkflow;

    /// <summary>Gets whether the selected workflow is referenced by at least one journey event trigger.</summary>
    public bool HasAssignedTriggers =>
        _session.SelectedProject?.Model is { } project &&
        SelectedWorkflow is { } workflow &&
        FindReferences(project, workflow.Id).Count > 0;

    /// <summary>Gets a concise trigger summary displayed on the read-only start node in the workflow graph.</summary>
    public string TriggerSummaryText
    {
        get
        {
            if (_session.SelectedProject?.Model is not { } project || SelectedWorkflow is not { } workflow)
                return "No workflow selected";

            var refs = FindReferences(project, workflow.Id);
            if (refs.Count == 0)
                return "Manual / Unassigned";

            if (refs.Count == 1)
                return $"{refs[0].OwnerName} · {refs[0].Location.Replace("Event: ", string.Empty, StringComparison.Ordinal)}";

            var owners = string.Join(", ", refs.Select(r => r.OwnerName).Distinct().Take(2));
            return $"{refs.Count} triggers ({owners})";
        }
    }

    partial void OnSearchTextChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(FilteredWorkflows));
    }

    partial void OnSelectedWorkflowChanged(WorkflowViewModel? oldValue, WorkflowViewModel? newValue)
    {
        if (oldValue != null) oldValue.ActionOrderChanged -= OnActionOrderChanged;
        _orderWorkflow = newValue;
        _actionOrderBaseline = newValue is null ? [] : [.. newValue.Actions];
        if (newValue != null) newValue.ActionOrderChanged += OnActionOrderChanged;
        SelectedAction = newValue?.Actions.FirstOrDefault();
        Validate();
        RefreshTrace();
        OnPropertyChanged(nameof(CanDryRun));
        OnPropertyChanged(nameof(HasAssignedTriggers));
        OnPropertyChanged(nameof(TriggerSummaryText));
        DryRunSelectedWorkflowCommand.NotifyCanExecuteChanged();
        CancelDryRunCommand.NotifyCanExecuteChanged();
        DuplicateSelectedWorkflowCommand.NotifyCanExecuteChanged();
        DeleteSelectedWorkflowCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(SelectedEditorObject));
        OnPropertyChanged(nameof(ActionListHint));
        NotifyActionCommands();
    }

    /// <summary>Gets whether action editing has a selected workflow.</summary>
    public bool HasWorkflowSelection => this.SelectedWorkflow != null;

    /// <summary>Gets guidance for the current action-list state.</summary>
    public string ActionListHint
    {
        get
        {
            if (_session.SelectedProject == null) return "Select a project to manage workflows.";
            if (SelectedWorkflow == null) return "Create or select a workflow.";
            if (SelectedWorkflow.Actions.Count == 0) return "Add your first action. Earlier graph workflows must be recreated as action lists.";
            return "Actions run from top to bottom. Each action receives the triggering event and its related context.";
        }
    }

    /// <summary>Shows general settings independently of action selection.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedWorkflow))]
    private void ShowWorkflowSettings() => SelectedAction = null;

    /// <summary>Resets all action node positions in the selected workflow to the automatic grid layout.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedWorkflow))]
    private void AutoLayoutSelectedWorkflow() => SelectedWorkflow?.ResetActionLayout();

    /// <summary>Adds an action without losing its owning workflow during selection notifications.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedWorkflow))]
    private void AddAction(ActionType type)
    {
        var workflow = SelectedWorkflow;
        if (workflow == null || _session.SelectedProject is not { } project) return;
        var action = workflow.CreateAction(type);
        SolutionHistoryEdits.AddWrapper(_session, $"Add {action.TypeDisplayName} action to workflow {workflow.Name}", project.Model,
            workflow.Actions, action, ActionsEdited(workflow), onSaveFailed: ReportSaveFailed);
        if (ReferenceEquals(SelectedWorkflow, workflow))
            SelectedAction = action;
    }

    [RelayCommand(CanExecute = nameof(HasSelectedAction))]
    private void DeleteSelectedAction()
    {
        var workflow = SelectedWorkflow;
        var action = SelectedAction;
        if (workflow == null || action == null || _session.SelectedProject is not { } project) return;
        var index = workflow.Actions.IndexOf(action);
        if (!SolutionHistoryEdits.RemoveWrapper(_session, $"Delete {action.TypeDisplayName} action {action.Name} of workflow {workflow.Name}",
                project.Model, workflow.Actions, action, ActionsEdited(workflow), onSaveFailed: ReportSaveFailed))
        {
            return;
        }

        if (ReferenceEquals(SelectedWorkflow, workflow))
            SelectedAction = workflow.Actions.ElementAtOrDefault(Math.Min(index, workflow.Actions.Count - 1));
    }

    [RelayCommand(CanExecute = nameof(CanMoveActionUp))]
    private void MoveSelectedActionUp() => MoveSelectedAction(-1);

    [RelayCommand(CanExecute = nameof(CanMoveActionDown))]
    private void MoveSelectedActionDown() => MoveSelectedAction(1);

    private void MoveSelectedAction(int offset)
    {
        var workflow = SelectedWorkflow;
        var action = SelectedAction;
        if (workflow == null || action == null) return;
        workflow.MoveAction(action, workflow.Actions.IndexOf(action) + offset);
        if (ReferenceEquals(SelectedWorkflow, workflow)) SelectedAction = action;
        NotifyActionCommands();
    }

    // The baseline of the action order follows every add, delete and replay; a reorder is the difference to it.
    private Action ActionsEdited(WorkflowViewModel workflow) => () =>
    {
        if (ReferenceEquals(_orderWorkflow, workflow)) _actionOrderBaseline = [.. workflow.Actions];
    };

    private void OnActionOrderChanged(object? sender, EventArgs e)
    {
        if (sender is not WorkflowViewModel workflow || _session.SelectedProject is not { } project) return;
        var (before, after) = (_actionOrderBaseline, (IReadOnlyList<WorkflowActionViewModel>)[.. workflow.Actions]);
        _actionOrderBaseline = after;
        if (_session.History.IsApplyingHistory || before.Count != after.Count
            || before.SequenceEqual(after, ReferenceEqualityComparer.Instance)
            || before.Any(action => !after.Contains(action))) return;

        void Apply(IReadOnlyList<WorkflowActionViewModel> order)
        {
            if (workflow.ApplyActionOrder(order) && ReferenceEquals(_orderWorkflow, workflow)) _actionOrderBaseline = order;
        }

        // The step only applies while the workflow still holds exactly these actions (else it is skipped).
        bool SameActions() => workflow.Actions.Count == before.Count && before.All(workflow.Actions.Contains);

        _session.History.Record($"Reorder actions of workflow {workflow.Name}",
            undo: () => Apply(before), redo: () => Apply(after),
            canApply: () => _session.Solution.Projects.Contains(project.Model) && project.Model.Workflows.Contains(workflow.Model) && SameActions(),
            owner: project.Model);
        if (!_session.IsAutoSaveSuppressed)
        {
            _session.NotifyProjectEdited(project.Model);
            _session.SaveSolutionInternalAsync().Observe(ReportSaveFailed);
        }
    }

    private void ReportSaveFailed(Exception exception) => _logger.LogWarning(exception, "Workflow auto-save failed");

    private bool HasSelectedAction() => this.SelectedAction is { } action && this.SelectedWorkflow is { } workflow && workflow.Actions.Contains(action);
    private bool CanMoveActionUp() => this.SelectedAction is { } action && this.SelectedWorkflow is { } workflow && workflow.Actions.IndexOf(action) > 0;
    private bool CanMoveActionDown()
    {
        if (this.SelectedAction is not { } action || this.SelectedWorkflow is not { } workflow) return false;
        var index = workflow.Actions.IndexOf(action);
        return index >= 0 && index < workflow.Actions.Count - 1;
    }

    private void NotifyActionCommands()
    {
        OnPropertyChanged(nameof(HasWorkflowSelection));
        ShowWorkflowSettingsCommand.NotifyCanExecuteChanged();
        AutoLayoutSelectedWorkflowCommand.NotifyCanExecuteChanged();
        AddActionCommand.NotifyCanExecuteChanged();
        DeleteSelectedActionCommand.NotifyCanExecuteChanged();
        MoveSelectedActionUpCommand.NotifyCanExecuteChanged();
        MoveSelectedActionDownCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Creates an empty workflow and selects its authoritative wrapper.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedProject))]
    private Task CreateWorkflowAsync()
    {
        if (_session.SelectedProject is { } project)
        {
            AddWorkflowStep(project, new Workflow { Name = CreateUniqueName(project, "New Workflow") }, "Add");
        }

        return Task.CompletedTask;
    }

    private void AddWorkflowStep(ProjectViewModel project, Workflow workflow, string verb)
    {
        var view = project.CreateWorkflowViewModel(workflow);
        // Undo of an add and redo of a delete remove the workflow: an event that references it by then keeps it.
        SolutionHistoryEdits.Add(_session, $"{verb} workflow {workflow.Name}", project.Model, project.Model.Workflows, project.Workflows,
            workflow, view, removeGuard: () => ReferenceBlock(project, view), onSaveFailed: ReportSaveFailed);
        SelectedWorkflow = view;
    }

    private static string? ReferenceBlock(ProjectViewModel project, WorkflowViewModel workflow) =>
        FindReferences(project.Model, workflow.Id) is { Count: > 0 } references ? BuildReferenceMessage(workflow.Name, references) : null;

    /// <summary>Selects one authoritative project workflow wrapper.</summary>
    [RelayCommand]
    private void SelectWorkflow(WorkflowViewModel? workflow)
    {
        if (workflow == null || Workflows?.Contains(workflow) is true)
        {
            SelectedWorkflow = workflow;
        }
    }

    /// <summary>Selects an action from the current workflow.</summary>
    [RelayCommand]
    private void SelectAction(WorkflowActionViewModel? action)
    {
        if (action == null || (SelectedWorkflow != null && SelectedWorkflow.Actions.Contains(action)))
        {
            SelectedAction = action;
        }
    }

    /// <summary>Duplicates the selected workflow with independent action payloads and new identifiers.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedWorkflow))]
    private Task DuplicateSelectedWorkflowAsync()
    {
        if (_session.SelectedProject is { } project && SelectedWorkflow is { } source)
        {
            var duplicate = Duplicate(source.Model);
            duplicate.Name = CreateUniqueName(project, $"{source.Name} Copy");
            AddWorkflowStep(project, duplicate, "Duplicate");
        }

        return Task.CompletedTask;
    }

    /// <summary>Deletes an unreferenced workflow after confirmation; referenced workflows remain intact.</summary>
    [RelayCommand(CanExecute = nameof(HasSelectedWorkflow))]
    private async Task DeleteSelectedWorkflowAsync()
    {
        var project = _session.SelectedProject;
        var selected = SelectedWorkflow;
        if (project == null || selected == null)
        {
            return;
        }

        var references = FindReferences(project.Model, selected.Id);
        DeletionReferences.Clear();
        foreach (var reference in references)
        {
            DeletionReferences.Add(reference);
        }

        if (references.Count > 0)
        {
            LastDeletionBlockMessage = BuildReferenceMessage(selected.Name, references);
            await _dialogService.ShowConfirmationAsync(
                "Workflow is in use",
                LastDeletionBlockMessage,
                "OK",
                "Cancel",
                false);
            return;
        }

        LastDeletionBlockMessage = string.Empty;
        var confirmed = await _dialogService.ShowConfirmationAsync(
            "Delete workflow",
            $"Delete workflow '{selected.Name}'?",
            "Delete",
            "Cancel");
        if (!confirmed)
        {
            return;
        }

        var nextIndex = project.Workflows.IndexOf(selected);
        if (!SolutionHistoryEdits.Remove(_session, $"Delete workflow {selected.Name}", project.Model, project.Model.Workflows, project.Workflows,
                selected.Model, selected, removeGuard: () => ReferenceBlock(project, selected), onSaveFailed: ReportSaveFailed))
        {
            LastDeletionBlockMessage = $"Workflow '{selected.Name}' could not be deleted.";
            return;
        }

        SelectedWorkflow = project.Workflows.Count == 0
            ? null
            : project.Workflows[Math.Min(nextIndex, project.Workflows.Count - 1)];
    }

    /// <summary>Plans the selected workflow without invoking live action handlers or waiting.</summary>
    [RelayCommand(CanExecute = nameof(CanStartDryRun))]
    private async Task DryRunSelectedWorkflowAsync()
    {
        var project = _session.SelectedProject?.Model;
        var workflow = SelectedWorkflow?.Model;
        if (project == null || workflow == null)
        {
            return;
        }

        _dryRunCancellation?.Dispose();
        _dryRunCancellation = new CancellationTokenSource();
        IsDryRunRunning = true;
        LastDryRunStatus = "Planning...";
        PlannedEffects.Clear();
        DryRunSelectedWorkflowCommand.NotifyCanExecuteChanged();
        CancelDryRunCommand.NotifyCanExecuteChanged();
        try
        {
            var result = await _dryRunService.DryRunAsync(project, workflow, _dryRunCancellation.Token);

            foreach (var effect in result.PlannedEffects)
            {
                PlannedEffects.Add(effect);
            }

            LastDryRunStatus = result.Status.ToString();
        }
        catch (OperationCanceledException)
        {
            LastDryRunStatus = "Cancelled";
        }
        finally
        {
            IsDryRunRunning = false;
            RefreshTrace();
            DryRunSelectedWorkflowCommand.NotifyCanExecuteChanged();
            CancelDryRunCommand.NotifyCanExecuteChanged();
        }
    }

    partial void OnSelectedActionChanged(WorkflowActionViewModel? value)
    {
        _ = value;
        OnPropertyChanged(nameof(SelectedEditorObject));
        OnPropertyChanged(nameof(ActionListHint));
        NotifyActionCommands();
    }

    /// <summary>Cancels the active dry run.</summary>
    [RelayCommand(CanExecute = nameof(IsDryRunRunning))]
    private void CancelDryRun()
    {
        _dryRunCancellation?.Cancel();
    }

    /// <summary>Refreshes the bounded read-only trace projection for the selected workflow.</summary>
    [RelayCommand]
    private void RefreshTrace()
    {
        TraceEntries.Clear();
        var workflowId = SelectedWorkflow?.Id;
        foreach (var entry in _traceStore.GetEntries()
                     .Where(entry => !workflowId.HasValue || entry.WorkflowId == workflowId.Value)
                     .TakeLast(200)
                     .Reverse())
        {
            TraceEntries.Add(entry);
        }
    }

    /// <summary>Refreshes project validation and returns the selected workflow's issues.</summary>
    [RelayCommand]
    private void Validate()
    {
        ValidationIssues.Clear();
        var project = _session.SelectedProject?.Model;
        if (project == null)
        {
            return;
        }

        foreach (var issue in _validator.Validate(project).Issues)
        {
            if (SelectedWorkflow == null || issue.WorkflowId == SelectedWorkflow.Id)
            {
                ValidationIssues.Add(issue);
            }
        }

        if (SelectedWorkflow != null)
        {
            foreach (var action in SelectedWorkflow.Actions)
            {
                var stepIssues = ValidationIssues.Where(issue => issue.StepId == action.Id).ToList();
                action.HasValidationIssue = stepIssues.Count > 0;
                action.ValidationMessage = stepIssues.Count > 0
                    ? string.Join(Environment.NewLine, stepIssues.Select(issue => issue.Message))
                    : string.Empty;
            }
        }
    }

    /// <summary>Selects the workflow and action identified by one validation issue.</summary>
    [RelayCommand]
    private void NavigateToValidationIssue(WorkflowValidationIssue? issue)
    {
        if (issue == null)
        {
            return;
        }

        var workflow = Workflows?.FirstOrDefault(candidate => candidate.Id == issue.WorkflowId);
        if (workflow == null)
        {
            return;
        }

        SelectedWorkflow = workflow;
        SelectedAction = issue.StepId.HasValue
            ? workflow.Actions.FirstOrDefault(action => action.Id == issue.StepId.Value)
            : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _dryRunCancellation?.Cancel();
        _dryRunCancellation?.Dispose();
        _eventBus.Unsubscribe(_traceSubscriptionId);
        _session.PropertyChanged -= OnProjectContextPropertyChanged;
        AttachProject(null);
        GC.SuppressFinalize(this);
    }

    private bool HasSelectedProject() => _session.SelectedProject != null;

    private bool HasSelectedWorkflow() => this.SelectedWorkflow != null;

    private bool CanStartDryRun() => CanDryRun && !IsDryRunRunning;

    private void AttachProject(ProjectViewModel? project)
    {
        if (_subscribedProject != null)
        {
            _subscribedProject.Workflows.CollectionChanged -= OnWorkflowsCollectionChanged;
            foreach (var workflow in _subscribedProject.Workflows)
            {
                DetachWorkflow(workflow);
            }
        }

        _subscribedProject = project;
        if (project != null)
        {
            project.Workflows.CollectionChanged += OnWorkflowsCollectionChanged;
            foreach (var workflow in project.Workflows)
            {
                AttachWorkflow(workflow);
            }
        }

        SelectedWorkflow = project?.Workflows.FirstOrDefault();
        NotifyCatalogChanged();
    }

    private void AttachWorkflow(WorkflowViewModel? workflow)
    {
        if (workflow != null)
        {
            workflow.PropertyChanged -= OnWorkflowPropertyChanged;
            workflow.PropertyChanged += OnWorkflowPropertyChanged;
        }
    }

    private void DetachWorkflow(WorkflowViewModel workflow)
    {
        workflow.PropertyChanged -= OnWorkflowPropertyChanged;
    }

    private void OnProjectContextPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _ = sender;
        if (e.PropertyName == nameof(ISolutionSession.SelectedProject))
        {
            AttachProject(_session.SelectedProject);
        }
    }

    private void OnWorkflowsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems != null)
        {
            foreach (var workflow in e.OldItems.OfType<WorkflowViewModel>())
            {
                DetachWorkflow(workflow);
            }
        }

        if (e.NewItems != null)
        {
            foreach (var workflow in e.NewItems.OfType<WorkflowViewModel>())
            {
                AttachWorkflow(workflow);
            }
        }

        if (SelectedWorkflow != null && (Workflows == null || !Workflows.Contains(SelectedWorkflow)))
        {
            SelectedWorkflow = Workflows?.FirstOrDefault();
        }

        NotifyCatalogChanged();
    }

    private void OnWorkflowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WorkflowViewModel.ActionSummary)) return;
        if (e.PropertyName == nameof(WorkflowViewModel.Name)) OnPropertyChanged(nameof(Workflows));
        Validate();
        if (e.PropertyName == nameof(WorkflowViewModel.Name))
            OnPropertyChanged(nameof(FilteredWorkflows));
        if (SelectedWorkflow is { } selectedWorkflow && ReferenceEquals(sender, selectedWorkflow))
        {
            if (SelectedAction != null && !selectedWorkflow.Actions.Contains(SelectedAction))
                SelectedAction = null;
            OnPropertyChanged(nameof(ActionListHint));
            OnPropertyChanged(nameof(HasAssignedTriggers));
            OnPropertyChanged(nameof(TriggerSummaryText));
            NotifyActionCommands();
        }
    }

    private void OnWorkflowLifecycleEvent(WorkflowLifecycleEvent lifecycleEvent)
    {
        if (SelectedWorkflow == null || lifecycleEvent.WorkflowId == SelectedWorkflow.Id)
        {
            RefreshTrace();
        }
    }

    private void NotifyCatalogChanged()
    {
        OnPropertyChanged(nameof(ActionListHint));
        OnPropertyChanged(nameof(HasAssignedTriggers));
        OnPropertyChanged(nameof(TriggerSummaryText));
        CreateWorkflowCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(Workflows));
        OnPropertyChanged(nameof(FilteredWorkflows));
        Validate();
        DuplicateSelectedWorkflowCommand.NotifyCanExecuteChanged();
        DeleteSelectedWorkflowCommand.NotifyCanExecuteChanged();
    }

    private static Workflow Duplicate(Workflow source)
    {
        var json = JsonSerializer.Serialize(source, JsonOptions.Compact);
        var duplicate = JsonSerializer.Deserialize<Workflow>(json, JsonOptions.Compact)
            ?? throw new InvalidOperationException("Workflow duplication could not deserialize the cloned action list.");
        duplicate.Id = Guid.NewGuid();
        foreach (var action in duplicate.Actions.Where(action => action != null))
            action.Id = Guid.NewGuid();
        return duplicate;
    }

    private static IReadOnlyList<WorkflowReference> FindReferences(Project project, Guid workflowId)
    {
        var references = new List<WorkflowReference>();
        foreach (var journey in project.Journeys)
        {
            AddJourneyReferences(journey, workflowId, references);
        }

        return references;
    }

    private static void AddJourneyReferences(Journey journey, Guid workflowId, List<WorkflowReference> references)
    {
        foreach (var journeyEvent in journey.EventPlan.Events)
        {
            if (journeyEvent.WorkflowId == workflowId)
                references.Add(new WorkflowReference("Journey", journey.Id, journey.Name,
                    $"Event: InPort {journeyEvent.InPort}, count {journeyEvent.Count}"));
        }
    }

    private static string BuildReferenceMessage(string workflowName, IReadOnlyList<WorkflowReference> references)
    {
        var locations = string.Join(Environment.NewLine, references.Select(reference =>
            $"- {reference.OwnerType} '{reference.OwnerName}': {reference.Location}"));
        return $"Workflow '{workflowName}' cannot be deleted because it is referenced by:{Environment.NewLine}{locations}";
    }

    private static string CreateUniqueName(ProjectViewModel project, string baseName)
    {
        var name = baseName;
        var suffix = 2;
        while (project.Workflows.Any(workflow => string.Equals(workflow.Name, name, StringComparison.OrdinalIgnoreCase)))
        {
            name = $"{baseName} {suffix++}";
        }

        return name;
    }
}
