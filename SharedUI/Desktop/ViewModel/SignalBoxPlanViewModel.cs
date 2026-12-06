// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using Common.Extension;

using CommunityToolkit.Mvvm.ComponentModel;

using Domain;

using Interface;

using System.Collections.ObjectModel;

/// <summary>
/// ViewModel wrapper for SignalBoxPlan domain model.
/// Provides observable state for the signal-box presentation and records structural edits into shared history.
/// </summary>
public sealed partial class SignalBoxPlanViewModel : ObservableObject, IViewModelWrapper<SignalBoxPlan>, IDisposable
{
    private readonly SignalBoxPlan _model;
    private readonly ISolutionSession? _session;
    private readonly Project? _project;
    private bool _suppressSave;
    private bool _disposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SignalBoxPlanViewModel"/> class.
    /// </summary>
    /// <param name="model">The underlying signal box plan domain model.</param>
    /// <param name="session">Optional solution session for recording undoable edits.</param>
    /// <param name="project">Optional owning project for runtime refresh and target checks.</param>
    public SignalBoxPlanViewModel(SignalBoxPlan model, ISolutionSession? session = null, Project? project = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _session = session;
        _project = project;
        if (_session is not null)
        {
            _session.History.StepApplied += OnHistoryStepApplied;
        }

        Refresh();
    }

    /// <summary>
    /// Gets the underlying domain model (for IViewModelWrapper interface).
    /// </summary>
    public SignalBoxPlan Model => _model;

    /// <summary>
    /// Gets the unique identifier of the plan.
    /// </summary>
    public Guid Id => _model.Id;

    /// <summary>
    /// Gets or sets the name of the signal box plan.
    /// </summary>
    public string Name
    {
        get => _model.Name;
        set
        {
            var previous = _model.Name;
            if (!SetProperty(_model.Name, value, _model, (m, v) => m.Name = v))
            {
                return;
            }

            RecordPlanChange(
                $"Rename signal box {value}",
                undo: () => ApplyName(previous),
                redo: () => ApplyName(value),
                coalesceKey: $"SignalBoxPlan:{_model.Id}:Name");
        }
    }

    /// <summary>
    /// Gets or sets the grid width in cells.
    /// </summary>
    public int GridWidth
    {
        get => _model.Grid.Width;
        set
        {
            var previous = _model.Grid;
            if (previous.Width == value) return;
            var updated = previous with { Width = value };
            _model.Grid = updated;
            OnPropertyChanged();
            RecordGridChange("Resize signal box width", previous, updated);
        }
    }

    /// <summary>
    /// Gets or sets the grid height in cells.
    /// </summary>
    public int GridHeight
    {
        get => _model.Grid.Height;
        set
        {
            var previous = _model.Grid;
            if (previous.Height == value) return;
            var updated = previous with { Height = value };
            _model.Grid = updated;
            OnPropertyChanged();
            RecordGridChange("Resize signal box height", previous, updated);
        }
    }

    /// <summary>
    /// Gets or sets the cell size in pixels.
    /// </summary>
    public int CellSize
    {
        get => _model.Grid.CellSize;
        set
        {
            var previous = _model.Grid;
            if (previous.CellSize == value) return;
            var updated = previous with { CellSize = value };
            _model.Grid = updated;
            OnPropertyChanged();
            RecordGridChange("Resize signal box cell size", previous, updated);
        }
    }

    /// <summary>
    /// Observable collection of elements.
    /// </summary>
    public ObservableCollection<SbElement> Elements { get; } = [];

    /// <summary>
    /// Gets the count of elements.
    /// </summary>
    public int ElementCount => Elements.Count;

    /// <summary>
    /// Raised immediately before <see cref="Refresh"/> or a history replay mutates <see cref="Elements"/>.
    /// </summary>
    public event EventHandler? PlanRefreshing;

    /// <summary>
    /// Raised before a canvas action records a history step so the host can flush any pending text edits.
    /// </summary>
    public event EventHandler? CommitPendingEditsRequested;

    /// <summary>
    /// Refreshes all collections from the underlying model.
    /// </summary>
    public void Refresh()
    {
        NotifyElementsUpdating();
        var selectedId = SelectedElement?.Id;
        Elements.Clear();
        foreach (var element in _model.Elements)
            Elements.Add(element);

        if (selectedId is Guid id)
        {
            SelectedElement = Elements.FirstOrDefault(e => e.Id == id);
        }

        OnPropertyChanged(nameof(ElementCount));
    }

    /// <summary>
    /// Currently selected element in the editor.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private SbElement? _selectedElement;

    /// <summary>
    /// Whether an element is currently selected.
    /// </summary>
    public bool HasSelection => SelectedElement is not null;

    /// <summary>
    /// Places a new element by toolbox tag at the specified grid coordinates, replacing any existing element on that cell
    /// as a single atomic history step.
    /// </summary>
    public SbElement? PlaceElement(string typeTag, int gridX, int gridY)
    {
        SbElement? CreateElement() => typeTag switch
        {
            "TrackStraight" => new SbTrackStraight { X = gridX, Y = gridY },
            "TrackCurve" => new SbTrackCurve { X = gridX, Y = gridY },
            "Switch" => new SbSwitch { X = gridX, Y = gridY, Address = GetNextSwitchAddress() },
            "Signal" => new SbSignal
            {
                X = gridX,
                Y = gridY,
                SignalSystem = SignalSystemType.Ks,
                MultiplexerArticleNumber = "5229",
                IsMultiplexed = true
            },
            "Detector" => new SbDetector { X = gridX, Y = gridY, FeedbackAddress = GetNextFeedbackAddress() },
            _ => null
        };

        var created = CreateElement();
        if (created is null)
        {
            return null;
        }

        // Flush pending edits on any previously selected element before starting the history scope.
        CommitPendingEditsRequested?.Invoke(this, EventArgs.Empty);
        if (SelectedElement is not null)
        {
            SelectedElement = null;
        }

        var existing = HitTest(gridX, gridY);
        var description = existing is null ? $"Add signal box {typeTag}" : $"Replace signal box element with {typeTag}";

        _suppressSave = true;
        try
        {
            using var scope = _session?.History.BeginScope(description);
            if (existing is not null)
            {
                RemoveElement(existing);
            }

            AddElementWithHistory(created, description);
            scope?.Complete();
        }
        finally
        {
            _suppressSave = false;
        }

        SelectedElement = created;
        NotifyEdited();
        return created;
    }

    /// <summary>
    /// Moves an existing element to a free grid cell and records the move as a single history step.
    /// </summary>
    public bool MoveElement(Guid elementId, int gridX, int gridY)
    {
        var element = FindById(elementId);
        var existing = HitTest(gridX, gridY);
        if (element is null || (existing is not null && existing.Id != elementId))
        {
            return false;
        }

        var oldX = element.X;
        var oldY = element.Y;
        if (oldX == gridX && oldY == gridY)
        {
            SelectedElement = element;
            return true;
        }

        void ApplyPosition(int x, int y)
        {
            element.X = x;
            element.Y = y;
            RefreshElementVisual(element);
            SelectedElement = element;
        }

        // Commit pending edits on the selected element (same or different) before recording the move step.
        CommitPendingEditsRequested?.Invoke(this, EventArgs.Empty);
        if (!ReferenceEquals(SelectedElement, element))
        {
            SelectedElement = element;
        }

        RecordHistory(
            "Move signal box element",
            undo: () => ApplyPosition(oldX, oldY),
            redo: () => ApplyPosition(gridX, gridY),
            canApply: () => IsPlanInSolution() && _model.Elements.Contains(element));

        ApplyPosition(gridX, gridY);
        NotifyEdited();
        return true;
    }

    /// <summary>
    /// Adds a straight track element.
    /// </summary>
    public SbTrackStraight AddTrackStraight(int x, int y, int rotation = 0)
    {
        var element = new SbTrackStraight { X = x, Y = y, Rotation = rotation };
        AddElementWithHistory(element, "Add signal box straight track");
        return element;
    }

    /// <summary>
    /// Adds a curved track element.
    /// </summary>
    public SbTrackCurve AddTrackCurve(int x, int y, int rotation = 0)
    {
        var element = new SbTrackCurve { X = x, Y = y, Rotation = rotation };
        AddElementWithHistory(element, "Add signal box curved track");
        return element;
    }

    /// <summary>
    /// Adds a switch element with auto-assigned address.
    /// </summary>
    public SbSwitch AddSwitch(int x, int y, int rotation = 0)
    {
        var element = new SbSwitch { X = x, Y = y, Rotation = rotation, Address = GetNextSwitchAddress() };
        AddElementWithHistory(element, "Add signal box switch");
        return element;
    }

    /// <summary>
    /// Adds a signal element with auto-assigned address.
    /// </summary>
    public SbSignal AddSignal(int x, int y, int rotation = 0, SignalSystemType system = SignalSystemType.Ks)
    {
        var element = new SbSignal { X = x, Y = y, Rotation = rotation, SignalSystem = system };
        AddElementWithHistory(element, "Add signal box signal");
        return element;
    }

    /// <summary>
    /// Adds a detector element with auto-assigned feedback address.
    /// </summary>
    public SbDetector AddDetector(int x, int y, int rotation = 0)
    {
        var element = new SbDetector { X = x, Y = y, Rotation = rotation, FeedbackAddress = GetNextFeedbackAddress() };
        AddElementWithHistory(element, "Add signal box detector");
        return element;
    }

    /// <summary>
    /// Gets the next available address for switches.
    /// </summary>
    public int GetNextSwitchAddress()
    {
        var switches = Elements.OfType<SbSwitch>().ToList();
        return switches.Count > 0 ? switches.Max(e => e.Address) + 1 : 1;
    }

    /// <summary>
    /// Gets the next available feedback address for detectors.
    /// </summary>
    public int GetNextFeedbackAddress()
    {
        var detectors = Elements.OfType<SbDetector>().ToList();
        return detectors.Count > 0 ? detectors.Max(e => e.FeedbackAddress) + 1 : 1;
    }

    /// <summary>
    /// Finds an element at the specified grid position.
    /// </summary>
    public SbElement? HitTest(int gridX, int gridY)
        => Elements.FirstOrDefault(e => e.X == gridX && e.Y == gridY);

    /// <summary>
    /// Finds an element by its ID.
    /// </summary>
    public SbElement? FindById(Guid id)
        => Elements.FirstOrDefault(e => e.Id == id);

    /// <summary>
    /// Selects an element.
    /// </summary>
    public void Select(SbElement? element)
    {
        SelectedElement = element;
    }

    /// <summary>
    /// Clears the current selection.
    /// </summary>
    public void ClearSelection()
    {
        SelectedElement = null;
    }

    /// <summary>
    /// Forces the canvas to recreate the visual for an element.
    /// Required because signal templates use one-time bindings on plain domain models.
    /// </summary>
    public void RefreshElementVisual(SbElement element)
    {
        var index = Elements.IndexOf(element);
        if (index < 0)
        {
            return;
        }

        NotifyElementsUpdating();
        Elements.RemoveAt(index);
        Elements.Insert(index, element);
    }

    /// <summary>
    /// Removes an element from the plan with cascading cleanup of connections.
    /// </summary>
    public void RemoveElement(SbElement element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (!_suppressSave && (_session is null || !_session.History.IsApplyingHistory))
        {
            CommitPendingEditsRequested?.Invoke(this, EventArgs.Empty);
        }

        var modelIndex = _model.Elements.IndexOf(element);
        var viewIndex = Elements.IndexOf(element);
        var removedConnections = _model.Connections
            .Where(c => c.FromElementId == element.Id || c.ToElementId == element.Id)
            .ToList();

        void Delete()
        {
            NotifyElementsUpdating();
            if (SelectedElement?.Id == element.Id)
                SelectedElement = null;

            _model.RemoveElement(element.Id);
            Elements.Remove(element);
            OnPropertyChanged(nameof(ElementCount));
        }

        void Restore()
        {
            NotifyElementsUpdating();
            if (!_model.Elements.Contains(element))
            {
                _model.Elements.Insert(Math.Clamp(modelIndex, 0, _model.Elements.Count), element);
            }

            foreach (var connection in removedConnections)
            {
                if (!_model.Connections.Contains(connection))
                {
                    _model.Connections.Add(connection);
                }
            }

            if (!Elements.Contains(element))
            {
                Elements.Insert(Math.Clamp(viewIndex, 0, Elements.Count), element);
            }

            OnPropertyChanged(nameof(ElementCount));
        }

        if (modelIndex >= 0)
        {
            if (SelectedElement?.Id == element.Id)
                SelectedElement = null;

            RecordHistory("Delete signal box element", Restore, Delete, IsPlanInSolution);
        }

        Delete();
        NotifyEdited();
    }

    /// <summary>
    /// Removes the currently selected element.
    /// </summary>
    public void RemoveSelectedElement()
    {
        if (SelectedElement is not null)
            RemoveElement(SelectedElement);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_session is not null)
        {
            _session.History.StepApplied -= OnHistoryStepApplied;
        }
    }

    private void AddElementWithHistory(SbElement element, string description)
    {
        var modelIndex = _model.Elements.Count;
        var viewIndex = Elements.Count;

        void Insert()
        {
            NotifyElementsUpdating();
            if (!_model.Elements.Contains(element))
            {
                if (modelIndex >= 0 && modelIndex <= _model.Elements.Count)
                {
                    _model.Elements.Insert(modelIndex, element);
                }
                else
                {
                    _model.AddElement(element);
                }
            }

            if (!Elements.Contains(element))
            {
                Elements.Insert(Math.Min(viewIndex, Elements.Count), element);
            }

            OnPropertyChanged(nameof(ElementCount));
        }

        void Delete()
        {
            NotifyElementsUpdating();
            if (SelectedElement?.Id == element.Id)
                SelectedElement = null;

            _model.RemoveElement(element.Id);
            Elements.Remove(element);
            OnPropertyChanged(nameof(ElementCount));
        }

        using var scope = _session?.History.BeginScope(description);
        _model.AddElement(element);
        Elements.Add(element);
        OnPropertyChanged(nameof(ElementCount));
        _session?.History.Record(description, Delete, Insert, IsPlanInSolution, owner: _project);
        scope?.Complete();
        NotifyEdited();
    }

    private void RecordGridChange(string description, GridConfig previous, GridConfig updated)
    {
        void ApplyGrid(GridConfig grid)
        {
            _model.Grid = grid;
            OnPropertyChanged(nameof(GridWidth));
            OnPropertyChanged(nameof(GridHeight));
            OnPropertyChanged(nameof(CellSize));
        }

        RecordPlanChange(description, () => ApplyGrid(previous), () => ApplyGrid(updated), coalesceKey: null);
    }

    private void ApplyName(string value)
    {
        _model.Name = value;
        OnPropertyChanged(nameof(Name));
    }

    private void RecordPlanChange(string description, Action undo, Action redo, string? coalesceKey)
    {
        RecordHistory(description, undo, redo, IsPlanInSolution, coalesceKey);
        NotifyEdited();
    }

    private void RecordHistory(string description, Action undo, Action redo, Func<bool> canApply, string? coalesceKey = null)
    {
        if (_session is null || _session.History.IsApplyingHistory)
        {
            return;
        }

        _session.History.Record(description, undo, redo, canApply, coalesceKey, owner: _project);
    }

    private void NotifyEdited()
    {
        if (_suppressSave || _session is null || _project is null || _session.IsAutoSaveSuppressed || _session.History.IsApplyingHistory)
        {
            return;
        }

        _session.NotifyProjectEdited(_project);
        _session.SaveSolutionInternalAsync().Observe();
    }

    private void NotifyElementsUpdating() =>
        PlanRefreshing?.Invoke(this, EventArgs.Empty);

    private bool IsPlanInSolution() =>
        _session is null || _project is null
        || (_session.Solution.Projects.Contains(_project) && ReferenceEquals(_project.SignalBoxPlan, _model));

    private void OnHistoryStepApplied(object? sender, HistoryAppliedEventArgs e)
    {
        _ = sender;
        if (_disposed) return;
        if (_project is null || e.Owners.Count == 0 || e.Owners.Contains(_project))
        {
            Refresh();
            OnPropertyChanged(nameof(Name));
            OnPropertyChanged(nameof(GridWidth));
            OnPropertyChanged(nameof(GridHeight));
            OnPropertyChanged(nameof(CellSize));
        }
    }
}
