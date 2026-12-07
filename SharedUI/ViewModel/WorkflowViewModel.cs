// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.ViewModel;

using Moba.SharedUI.ViewModel.Action;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Domain;
using Domain.Enum;
using Interface;
using Moba.SharedUI.Service;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

/// <summary>Edits a reusable workflow in the same order in which its actions execute.</summary>
public sealed partial class WorkflowViewModel : ObservableObject, IViewModelWrapper<Workflow>
{
    public const double TriggerNodeCanvasX = 60;
    public const double TriggerNodeCanvasY = 40;
    public const double TriggerNodeHeight = 84;
    public const double ActionNodeWidth = 240;
    public const double ActionNodeHeight = 132;
    public const double FirstActionCanvasX = 60;
    public const double FirstActionCanvasY = 180;
    public const double ColumnSpacingX = 320;
    public const double RowSpacingY = 180;
    public const int MaxRowsPerColumn = 4;
    public const double MinCanvasWidth = 1600;
    public const double MinCanvasHeight = 1200;
    /// <summary>Free space kept right of and below the outermost node so its ports and delay badge stay reachable.</summary>
    public const double CanvasMargin = 60;

    private readonly Workflow _model;
    private readonly HashSet<WorkflowActionViewModel> _subscribedActions = [];
    // Preserve original entries, including JSON nulls, while providing removable editor rows.
    private readonly Dictionary<WorkflowActionViewModel, WorkflowAction> _originalActions = [];
    private readonly WorkflowActionViewModelFactory _actionViewModelFactory;

    /// <summary>Creates authoritative action wrappers in persisted list order.</summary>
    /// <param name="model">The reusable workflow definition.</param>
    /// <param name="services">File picker, preview player and logging for the action editors.</param>
    public WorkflowViewModel(Workflow model, SolutionViewModelServices services)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(services);
        _model = model;
        _model.Actions ??= [];
        _actionViewModelFactory = new WorkflowActionViewModelFactory(
            services.FilePicker, services.SoundPlayer, services.LoggerFactory);
        Actions = [];
        foreach (var action in model.Actions)
        {
            var editor = _actionViewModelFactory.CreateViewModel(action);
            _originalActions.Add(editor, action);
            Actions.Add(editor);
        }
        RefreshActionSubscriptions();
        Actions.CollectionChanged += OnActionsChanged;
        UpdateActionNumbers();
    }

    /// <summary>Gets the reusable definition.</summary>
    public Workflow Model => _model;

    /// <summary>Gets the identifier referenced by events.</summary>
    public Guid Id => _model.Id;

    /// <summary>Gets or sets the workflow name.</summary>
    public string Name
    {
        get => _model.Name;
        set => SetProperty(_model.Name, value, _model, static (model, name) => model.Name = name);
    }

    /// <summary>Gets or sets the workflow description.</summary>
    public string Description
    {
        get => _model.Description;
        set => SetProperty(_model.Description, value, _model, static (model, description) => model.Description = description);
    }

    /// <summary>Gets actions in authoritative execution order.</summary>
    public ObservableCollection<WorkflowActionViewModel> Actions { get; }

    /// <summary>Gets a readable action count for library rows.</summary>
    public string ActionSummary => Actions.Count == 1 ? "1 action" : $"{Actions.Count} actions";

    /// <summary>Raised after the actions were reordered (a move or a finished drag), so the host can record one step.</summary>
    public event EventHandler? ActionOrderChanged;

    /// <summary>Creates a typed action editor with its default model without adding it to the list.</summary>
    public WorkflowActionViewModel CreateAction(ActionType type) =>
        _actionViewModelFactory.CreateViewModel(_actionViewModelFactory.CreateDefaultAction(type, (uint)Actions.Count + 1));

    // The two commands change the list directly and record no history step; the workflow library records its own steps.
    [RelayCommand]
    private void AddAction(ActionType type) => Actions.Add(CreateAction(type));

    [RelayCommand]
    private void DeleteAction(WorkflowActionViewModel? action)
    {
        if (action != null)
            Actions.Remove(action);
    }

    /// <summary>Moves an action and updates persisted execution order.</summary>
    public void MoveAction(WorkflowActionViewModel action, int targetIndex)
    {
        var sourceIndex = Actions.IndexOf(action);
        if (sourceIndex < 0) return;
        targetIndex = Math.Clamp(targetIndex, 0, Actions.Count - 1);
        if (sourceIndex == targetIndex) return;
        Actions.Move(sourceIndex, targetIndex);
        ActionOrderChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Synchronizes numbers and the persisted order after a drag in the list ended, then reports the order.</summary>
    public void CommitActionOrder()
    {
        UpdateActionNumbers();
        ActionOrderChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Moves the existing action wrappers into <paramref name="order"/> (undo and redo of a reorder keep every instance).
    /// Fails closed: an order that is not a permutation of the current actions changes nothing.
    /// </summary>
    /// <returns><see langword="true"/> when the order was applied.</returns>
    public bool ApplyActionOrder(IReadOnlyList<WorkflowActionViewModel> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.Count != Actions.Count || order.Distinct().Count() != order.Count || order.Any(action => !Actions.Contains(action)))
            return false;

        for (var target = 0; target < order.Count; target++)
        {
            var current = Actions.IndexOf(order[target]);
            if (current != target)
                Actions.Move(current, target);
        }

        ActionOrderChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    /// <summary>Positions actions on the 2D dot-grid canvas in a deterministic multi-column flow.</summary>
    public void AutoLayoutActions(bool forceResetCustomPositions = false)
    {
        for (var index = 0; index < Actions.Count; index++)
        {
            var action = Actions[index];
            if (!forceResetCustomPositions && action.HasCustomPosition)
                continue;

            var column = index / MaxRowsPerColumn;
            var row = index % MaxRowsPerColumn;
            var x = FirstActionCanvasX + (column * ColumnSpacingX);
            var y = FirstActionCanvasY + (row * RowSpacingY);
            action.SetCanvasPosition(x, y, isCustomPosition: false);
        }
    }

    /// <summary>Resets all action node cards to their clean grid positions.</summary>
    [RelayCommand]
    public void ResetActionLayout() => AutoLayoutActions(forceResetCustomPositions: true);

    /// <summary>
    /// Computes the canvas size that contains the trigger node and every action card plus <see cref="CanvasMargin"/>,
    /// never smaller than <see cref="MinCanvasWidth"/> x <see cref="MinCanvasHeight"/>.
    /// </summary>
    public (double Width, double Height) GetCanvasExtent()
    {
        var right = TriggerNodeCanvasX + ActionNodeWidth;
        var bottom = TriggerNodeCanvasY + TriggerNodeHeight;
        foreach (var action in Actions)
        {
            right = Math.Max(right, action.CanvasX + ActionNodeWidth);
            bottom = Math.Max(bottom, action.CanvasY + ActionNodeHeight);
        }

        return (Math.Max(MinCanvasWidth, right + CanvasMargin), Math.Max(MinCanvasHeight, bottom + CanvasMargin));
    }

    /// <summary>Synchronizes display ordinals and persisted order after list changes.</summary>
    public void UpdateActionNumbers()
    {
        for (var index = 0; index < Actions.Count; index++)
            Actions[index].Number = (uint)index + 1;
        AutoLayoutActions(forceResetCustomPositions: false);
        _model.Actions = Actions.Select(action => _originalActions.GetValueOrDefault(action, action.ToWorkflowAction())).ToList();
        foreach (var removed in _originalActions.Keys.Where(action => !Actions.Contains(action)).ToArray())
            _originalActions.Remove(removed);
        OnPropertyChanged(nameof(Actions));
        OnPropertyChanged(nameof(ActionSummary));
    }

    private void OnActionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        RefreshActionSubscriptions();
        UpdateActionNumbers();
    }

    private void RefreshActionSubscriptions()
    {
        foreach (var action in _subscribedActions)
            action.PropertyChanged -= OnActionPropertyChanged;
        _subscribedActions.Clear();
        foreach (var action in Actions)
        {
            action.PropertyChanged += OnActionPropertyChanged;
            _subscribedActions.Add(action);
        }
    }

    private void OnActionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (!IsPresentationOnlyProperty(e.PropertyName))
            OnPropertyChanged(nameof(Actions));
    }

    private static bool IsPresentationOnlyProperty(string? propertyName) =>
        WorkflowActionViewModel.IsDerivedOrPresentationOnly(propertyName);
}
