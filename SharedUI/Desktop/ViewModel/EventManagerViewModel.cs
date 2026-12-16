// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Domain;
using Interface;
using Microsoft.Extensions.Logging;
using Service;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using Moba.SharedUI.ViewModel;

/// <summary>Edits the InPort count events of the selected journey.</summary>
public sealed partial class EventManagerViewModel : ObservableObject, IDisposable
{
    private readonly ISolutionSession _session;
    private readonly ILogger<EventManagerViewModel>? _logger;
    private bool _notifyingJourney;
    private bool _disposed;

    [ObservableProperty] private JourneyViewModel? _selectedJourney;
    [ObservableProperty] private JourneyEventViewModel? _selectedEvent;
    [ObservableProperty] private uint _defaultInPort = 1;

    [ObservableProperty]
    public partial string? HistoryStatusMessage { get; set; }

    public EventManagerViewModel(ISolutionSession session, WorkflowLibraryViewModel workflowLibrary,
        JourneysPageViewModel journeysPage, ICommand resetCountersCommand, ILogger<EventManagerViewModel>? logger = null)
        : this(session, workflowLibrary, logger)
    {
        ArgumentNullException.ThrowIfNull(journeysPage);
        ArgumentNullException.ThrowIfNull(resetCountersCommand);
        JourneysPage = journeysPage;
        ResetCountersCommand = resetCountersCommand;
        journeysPage.PropertyChanged += OnJourneysPagePropertyChanged;
        NotifyState();
    }

    public EventManagerViewModel(ISolutionSession session, WorkflowLibraryViewModel workflowLibrary,
        ILogger<EventManagerViewModel>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(workflowLibrary);
        _session = session;
        _logger = logger;
        WorkflowLibrary = workflowLibrary;
        if (_session is INotifyPropertyChanging changingContext) changingContext.PropertyChanging += OnContextPropertyChanging;
        _session.PropertyChanged += OnContextPropertyChanged;
        _session.History.HistoryChanged += OnHistoryChanged;
        _session.History.PropertyChanged += OnHistoryPropertyChanged;
        WorkflowLibrary.PropertyChanged += OnWorkflowLibraryPropertyChanged;
        var initialJourney = _session.SelectedJourney;
        SelectedJourney = initialJourney;
        if (initialJourney is null) Refresh();
    }

    public JourneysPageViewModel? JourneysPage { get; }
    public ICommand? ResetCountersCommand { get; }
    public WorkflowLibraryViewModel WorkflowLibrary { get; }
    public ObservableCollection<JourneyEventViewModel> Events { get; } = [];
    public IEnumerable<JourneyViewModel> Journeys => _session.SelectedProject?.Journeys ?? [];
    public string EventCountLabel => Events.Count == 1 ? "1 event" : $"{Events.Count} events";
    public bool IsEmptyPlan => SelectedJourney != null && Events.Count == 0;
    public bool HasCommandStatus => !string.IsNullOrWhiteSpace(JourneysPage?.JourneyCommandStatus);
    public bool CanEdit => this.SelectedJourney != null;
    public bool CanUndo => _session.History.CanUndo;
    public bool CanRedo => _session.History.CanRedo;
    public string UndoTooltip => _session.History.UndoDescription is { Length: > 0 } text ? $"Undo: {text}" : "Undo";
    public string RedoTooltip => _session.History.RedoDescription is { Length: > 0 } text ? $"Redo: {text}" : "Redo";
    public bool CanEditSelectedEvent => CanEdit && SelectedEvent != null;

    public string PlanStatus => this.SelectedJourney switch
    {
        null => "Select a journey to edit its events.",
        { IsActive: false } => "Journey inactive. Activate it to evaluate its events on incoming feedback.",
        _ => "Each event runs its workflow when its InPort counter reaches the count. Counters start at zero after a reset."
    };

    partial void OnSelectedJourneyChanging(JourneyViewModel? value) => SelectedEvent?.CommitCountCommand.Execute(null);

    partial void OnSelectedJourneyChanged(JourneyViewModel? oldValue, JourneyViewModel? newValue)
    {
        if (oldValue != null) oldValue.PropertyChanged -= OnJourneyPropertyChanged;
        if (_session.SelectedJourney != newValue) _session.SelectedJourney = newValue;
        if (newValue != null) newValue.PropertyChanged += OnJourneyPropertyChanged;
        Refresh();
    }

    partial void OnSelectedEventChanging(JourneyEventViewModel? oldValue, JourneyEventViewModel? newValue)
    {
        // Rebuilt/undone plans discard obsolete drafts; ordinary selection commits the existing row.
        if (oldValue != null && Events.Contains(oldValue) && SelectedJourney is { } journey
            && journey.Model.EventPlan.Events.Contains(oldValue.Model))
            oldValue.CommitCountCommand.Execute(null);
    }

    partial void OnSelectedEventChanged(JourneyEventViewModel? oldValue, JourneyEventViewModel? newValue)
    {
        if (oldValue != null) oldValue.IsSelected = false;
        if (newValue != null) newValue.IsSelected = true;
        NotifyCommands();
    }

    [RelayCommand(CanExecute = nameof(CanEdit))]
    private void AddEvent() => InsertEvent(null, Events.Count);

    public void InsertEvent(WorkflowViewModel? workflow, int index)
    {
        var journey = SelectedJourney;
        var project = _session.SelectedProject?.Model;
        if (journey == null || project == null || (workflow != null && !IsAvailableWorkflow(workflow))) return;
        SelectedEvent?.CommitCountCommand.Execute(null);
        var plan = journey.Model.EventPlan;
        var inPort = Math.Clamp(DefaultInPort, 1u, 512u);
        var previousCount = Events.Where(item => item.InPort == inPort).Select(item => item.Count).DefaultIfEmpty(0UL).Max();
        var item = new JourneyEvent
        {
            InPort = inPort,
            Count = previousCount == ulong.MaxValue ? previousCount : previousCount + 1,
            WorkflowId = workflow?.Model.Id
        };
        var insertIndex = Math.Clamp(index, 0, plan.Events.Count);
        var description = workflow is null ? $"Add event on InPort {inPort}" : $"Add event with {workflow.Name}";
        RecordCollectionEdit(project, journey, plan, item, insertIndex, add: true, description);
        CompleteEdit(item.Id);
    }

    public bool IsAvailableWorkflow(WorkflowViewModel workflow) =>
        _session.SelectedProject?.Model.Workflows.Any(item => item.Id == workflow.Model.Id) == true;

    public bool ContainsEvent(JourneyEventViewModel item) => Events.Contains(item);

    [RelayCommand(CanExecute = nameof(CanEditSelectedEvent))]
    private void DuplicateSelectedEvent()
    {
        if (SelectedEvent != null) MoveOrCopyEvent(SelectedEvent, Events.IndexOf(SelectedEvent) + 1, true);
    }

    [RelayCommand(CanExecute = nameof(CanEditSelectedEvent))]
    private void DeleteSelectedEvent()
    {
        var journey = SelectedJourney;
        var project = _session.SelectedProject?.Model;
        var selectedEvent = SelectedEvent;
        if (!CanEdit || journey == null || project == null || selectedEvent == null) return;
        selectedEvent.CommitCountCommand.Execute(null);
        var plan = journey.Model.EventPlan;
        var model = selectedEvent.Model;
        var index = plan.Events.IndexOf(model);
        if (index < 0) return;
        RecordCollectionEdit(project, journey, plan, model, index, add: false, $"Delete event on InPort {model.InPort}");
        CompleteEdit();
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private void MoveSelectedEventUp()
    {
        if (SelectedEvent != null) MoveOrCopyEvent(SelectedEvent, Events.IndexOf(SelectedEvent) - 1, false);
    }

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private void MoveSelectedEventDown()
    {
        if (SelectedEvent != null) MoveOrCopyEvent(SelectedEvent, Events.IndexOf(SelectedEvent) + 2, false);
    }

    private bool CanMoveUp() => CanEdit && SelectedEvent is { } item && Events.IndexOf(item) > 0;
    private bool CanMoveDown() => CanEdit && SelectedEvent is { } item && Events.IndexOf(item) < Events.Count - 1;

    public void MoveOrCopyEvent(JourneyEventViewModel item, int targetIndex, bool copy)
    {
        var journey = SelectedJourney;
        var project = _session.SelectedProject?.Model;
        if (!CanEdit || journey == null || project == null || !ContainsEvent(item)) return;
        var plan = journey.Model.EventPlan;
        var events = plan.Events;
        var sourceIndex = events.IndexOf(item.Model);
        targetIndex = Math.Clamp(targetIndex, 0, events.Count);
        if (!copy && (sourceIndex == targetIndex || sourceIndex + 1 == targetIndex)) return;
        SelectedEvent?.CommitCountCommand.Execute(null);
        var model = item.Model;
        if (copy)
        {
            model = new JourneyEvent
            {
                InPort = model.InPort,
                Count = model.Count,
                WorkflowId = model.WorkflowId,
                Enabled = model.Enabled,
                RequiredSourceType = model.RequiredSourceType,
                RequiredLocomotiveId = model.RequiredLocomotiveId
            };
            RecordCollectionEdit(project, journey, plan, model, targetIndex, add: true, $"Duplicate event on InPort {model.InPort}");
        }
        else
        {
            if (targetIndex > sourceIndex) targetIndex--;
            RecordMoveEdit(project, journey, plan, model, sourceIndex, targetIndex);
        }

        CompleteEdit(model.Id);
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => RunHistory(undo: true);

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => RunHistory(undo: false);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Event manager {Action} failed")]
    private static partial void LogHistoryReplayFailed(ILogger logger, string action, Exception exception);

    private void RunHistory(bool undo)
    {
        HistoryStatusMessage = null;
        var result = SolutionHistoryCommandRunner.Run(
            _session.History,
            undo,
            ex =>
            {
                if (_logger is not null)
                {
                    LogHistoryReplayFailed(_logger, undo ? "undo" : "redo", ex);
                }
            });
        if (!string.IsNullOrEmpty(result.FailureMessage))
        {
            HistoryStatusMessage = result.FailureMessage;
        }

        NotifyCommands();
    }

    private void RecordCollectionEdit(Project project, JourneyViewModel journey, JourneyEventPlan plan,
        JourneyEvent item, int index, bool add, string description)
    {
        void Insert()
        {
            if (!plan.Events.Contains(item))
            {
                plan.Events.Insert(Math.Min(index, plan.Events.Count), item);
            }
            if (_session.History.IsApplyingHistory)
            {
                journey.NotifyEventPlanChanged();
            }
        }

        void Remove()
        {
            plan.Events.Remove(item);
            if (_session.History.IsApplyingHistory)
            {
                journey.NotifyEventPlanChanged();
            }
        }

        using var scope = _session.History.BeginScope(description);
        _session.History.Record(
            description,
            add ? Remove : Insert,
            add ? Insert : Remove,
            canApply: () => IsJourneyInSolution(project, journey.Model),
            owner: project);
        if (add) Insert();
        else Remove();
        scope.Complete();
    }

    private void RecordMoveEdit(Project project, JourneyViewModel journey, JourneyEventPlan plan,
        JourneyEvent item, int sourceIndex, int targetIndex)
    {
        const string description = "Move event";

        void MoveTo(int index)
        {
            if (plan.Events.Remove(item))
            {
                plan.Events.Insert(Math.Min(index, plan.Events.Count), item);
            }
            if (_session.History.IsApplyingHistory)
            {
                journey.NotifyEventPlanChanged();
            }
        }

        using var scope = _session.History.BeginScope(description);
        _session.History.Record(
            description,
            undo: () => MoveTo(sourceIndex),
            redo: () => MoveTo(targetIndex),
            canApply: () => IsJourneyInSolution(project, journey.Model) && plan.Events.Contains(item),
            owner: project);
        MoveTo(targetIndex);
        scope.Complete();
    }

    private void RecordPropertyStep(JourneyEvent model, string propertyName, Action undo, Action redo, string? coalesceKey)
    {
        var journey = SelectedJourney;
        var project = _session.SelectedProject?.Model;
        if (journey == null || project == null || _session.History.IsApplyingHistory) return;

        void Apply(Action mutate)
        {
            mutate();
            journey.NotifyEventPlanChanged();
        }

        _session.History.Record(
            $"Edit event {propertyName}",
            undo: () => Apply(undo),
            redo: () => Apply(redo),
            canApply: () => IsJourneyInSolution(project, journey.Model) && journey.Model.EventPlan.Events.Contains(model),
            coalesceKey: coalesceKey,
            owner: project);
    }

    private bool IsJourneyInSolution(Project project, Journey journey) =>
        _session.Solution.Projects.Contains(project) && project.Journeys.Contains(journey);

    private void CompleteEdit(Guid? selectId = null)
    {
        Refresh(selectId);
        NotifyJourneyChanged();
    }

    private void NotifyJourneyChanged()
    {
        _notifyingJourney = true;
        try { SelectedJourney?.NotifyEventPlanChanged(); }
        finally { _notifyingJourney = false; }
        NotifyState();
    }

    private void Refresh(Guid? selectId = null)
    {
        selectId ??= SelectedEvent?.Model.Id;
        Events.Clear();
        if (SelectedJourney != null && _session.SelectedProject != null)
        {
            foreach (var item in SelectedJourney.Model.EventPlan.Events)
                Events.Add(new JourneyEventViewModel(item, _session.SelectedProject.Model, () => CanEdit,
                    RecordPropertyStep, NotifyJourneyChanged));
        }
        SelectedEvent = Events.FirstOrDefault(item => item.Model.Id == selectId) ?? Events.FirstOrDefault();
        NotifyState();
    }

    private void NotifyState()
    {
        OnPropertyChanged(nameof(Journeys));
        OnPropertyChanged(nameof(EventCountLabel));
        OnPropertyChanged(nameof(IsEmptyPlan));
        OnPropertyChanged(nameof(HasCommandStatus));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(PlanStatus));
        foreach (var item in Events) item.RefreshEditState();
        NotifyCommands();
    }

    private void NotifyCommands()
    {
        OnPropertyChanged(nameof(CanEditSelectedEvent));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoTooltip));
        OnPropertyChanged(nameof(RedoTooltip));
        AddEventCommand.NotifyCanExecuteChanged();
        DeleteSelectedEventCommand.NotifyCanExecuteChanged();
        DuplicateSelectedEventCommand.NotifyCanExecuteChanged();
        MoveSelectedEventUpCommand.NotifyCanExecuteChanged();
        MoveSelectedEventDownCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    private void OnHistoryChanged(object? sender, EventArgs e) => NotifyCommands();

    private void OnHistoryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ISolutionHistoryService.StatusMessage))
        {
            HistoryStatusMessage = _session.History.StatusMessage;
            NotifyCommands();
        }
    }

    private void OnContextPropertyChanging(object? sender, PropertyChangingEventArgs e)
    {
        // Commit while the session still observes the old journey for runtime updates and auto-save.
        if (e.PropertyName is nameof(IProjectContext.SelectedJourney) or nameof(IProjectContext.SelectedProject))
            this.SelectedEvent?.CommitCountCommand.Execute(null);
    }

    private void OnContextPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(IProjectContext.SelectedJourney)) SelectedJourney = _session.SelectedJourney;
        if (e.PropertyName == nameof(IProjectContext.SelectedProject))
        {
            var previousJourney = SelectedJourney;
            SelectedJourney = _session.SelectedJourney;
            if (ReferenceEquals(previousJourney, SelectedJourney)) Refresh();
        }
    }

    private void OnJourneysPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(JourneysPageViewModel.JourneyCommandStatus)) OnPropertyChanged(nameof(HasCommandStatus));
    }

    private void OnJourneyPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(JourneyViewModel.EventPlan) && !_notifyingJourney)
        {
            Refresh();
        }
        else if (e.PropertyName == nameof(JourneyViewModel.IsActive)) OnPropertyChanged(nameof(PlanStatus));
    }

    private void OnWorkflowLibraryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!string.IsNullOrEmpty(e.PropertyName) && e.PropertyName != nameof(WorkflowLibraryViewModel.Workflows)) return;
        foreach (var item in Events) item.RefreshWorkflows();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_session is INotifyPropertyChanging changingContext) changingContext.PropertyChanging -= OnContextPropertyChanging;
        _session.PropertyChanged -= OnContextPropertyChanged;
        _session.History.HistoryChanged -= OnHistoryChanged;
        _session.History.PropertyChanged -= OnHistoryPropertyChanged;
        if (JourneysPage != null) JourneysPage.PropertyChanged -= OnJourneysPagePropertyChanged;
        WorkflowLibrary.PropertyChanged -= OnWorkflowLibraryPropertyChanged;
        if (SelectedJourney != null) SelectedJourney.PropertyChanged -= OnJourneyPropertyChanged;
        GC.SuppressFinalize(this);
    }
}
