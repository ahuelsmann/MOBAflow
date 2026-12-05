// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.ViewModel;

using Backend.Service;

using Contracts.Runtime;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Domain;

using Interface;

using System.Collections.ObjectModel;
using System.ComponentModel.DataAnnotations;

/// <summary>
/// ViewModel wrapper for <see cref="Journey"/> that exposes configuration and runtime state
/// for a train journey and provides commands for managing its stations.
/// </summary>
public sealed partial class JourneyViewModel : ObservableObject, IViewModelWrapper<Journey>
{
    #region Fields
    // Model
    private readonly Journey _journey;
    private readonly Project _project;

    // Runtime State
    private readonly JourneySessionState _state;
    private ObservableCollection<StationViewModel>? _stations;
    #endregion

    /// <summary>
    /// Initializes a new instance of the <see cref="JourneyViewModel"/> class with a runtime session state.
    /// </summary>
    public JourneyViewModel(
        Journey journey,
        Project project,
        JourneySessionState state)
    {
        ArgumentNullException.ThrowIfNull(journey);
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(state);
        _journey = journey;
        _project = project;
        _state = state;

        // Initialize Stations collection
        RefreshStations();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="JourneyViewModel"/> class for UI-only scenarios.
    /// A dummy session state is created that does not receive runtime updates.
    /// </summary>
    public JourneyViewModel(Journey journey, Project project)
        : this(journey, project, new JourneySessionState { JourneyId = journey.Id })
    {
    }

    /// <summary>
    /// Gets the unique identifier of the journey.
    /// </summary>
    public Guid Id => _journey.Id;

    /// <summary>
    /// Gets or sets whether the runtime evaluates this journey's events on incoming feedback.
    /// </summary>
    public bool IsActive
    {
        get => _journey.IsActive;
        set => SetProperty(_journey.IsActive, value, _journey, (m, v) => m.IsActive = v);
    }

    /// <summary>Gets the journey's feedback events.</summary>
    public JourneyEventPlan EventPlan => _journey.EventPlan;

    /// <summary>Notifies bindings and auto-save after the event plan was edited in place.</summary>
    public void NotifyEventPlanChanged() => OnPropertyChanged(nameof(EventPlan));

    /// <summary>
    /// Gets or sets the display name of the journey.
    /// </summary>
    public string Name
    {
        get => _journey.Name;
        set => SetProperty(_journey.Name, value, _journey, (m, v) => m.Name = v);
    }

    /// <summary>
    /// Gets or sets the description of the journey.
    /// </summary>
    public string Description
    {
        get => _journey.Description;
        set => SetProperty(_journey.Description, value, _journey, (m, v) => m.Description = v);
    }

    /// <summary>
    /// Gets or sets the text-to-speech template used when generating announcements for this journey.
    /// </summary>
    [Display(Name = "Text-to-speech template")]
    public string Text
    {
        get => _journey.Text;
        set => SetProperty(_journey.Text, value, _journey, (m, v) => m.Text = v);
    }

    /// <summary>
    /// Gets or sets the search text used to filter stations by name.
    /// </summary>
    public string StationSearchText
    {
        get => field;
        set
        {
            if (SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(FilteredStations));
            }
        }
    } = string.Empty;

    /// <summary>
    /// Gets the stations matching the current search text.
    /// </summary>
    public List<StationViewModel> FilteredStations
    {
        get
        {
            return string.IsNullOrWhiteSpace(StationSearchText)
                ? [.. Stations]
                : [.. Stations.Where(s => s.Name.Contains(StationSearchText, StringComparison.OrdinalIgnoreCase))];
        }
    }

    /// <summary>
    /// Gets the collection of station ViewModels for this journey.
    /// Cached for UI binding performance.
    /// </summary>
    public ObservableCollection<StationViewModel> Stations
    {
        get
        {
            if (_stations == null)
            {
                RefreshStations();
            }
            return _stations!;
        }
    }

    /// <summary>
    /// Gets the current station name from the runtime session state.
    /// </summary>
    public string CurrentStation => _state.CurrentStationName;

    /// <summary>
    /// Gets the current station index within the journey from the runtime session state.
    /// Read-only from the ViewModel perspective – updated via runtime snapshots.
    /// </summary>
    public int CurrentPos => _state.CurrentPos;

    /// <summary>
    /// Updates the local SessionState from a runtime projection and notifies UI.
    /// </summary>
    /// <param name="state">The updated session state from the runtime projection</param>
    public void UpdateFromSessionState(JourneySessionState state)
    {
        _state.CurrentPos = state.CurrentPos;
        _state.CurrentStationName = state.CurrentStationName;
        _state.CurrentStationId = state.CurrentStationId;
        _state.LastFeedbackTime = state.LastFeedbackTime;
        _state.IsActive = state.IsActive;

        UpdateStationHighlights();

        // Notify UI about property changes
        OnPropertyChanged(nameof(CurrentStation));
        OnPropertyChanged(nameof(CurrentPos));
    }

    /// <summary>
    /// Updates the local runtime state from an immutable runtime snapshot.
    /// </summary>
    public void UpdateFromRuntimeSnapshot(JourneyRuntimeSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        _state.CurrentPos = snapshot.CurrentPos;
        _state.CurrentStationName = snapshot.CurrentStationName;
        _state.CurrentStationId = snapshot.CurrentStationId;
        _state.LastFeedbackTime = snapshot.LastFeedbackTime;
        _state.IsActive = snapshot.IsActive;

        UpdateStationHighlights(snapshot.CurrentPos);

        OnPropertyChanged(nameof(CurrentStation));
        OnPropertyChanged(nameof(CurrentPos));
    }

    /// <summary>
    /// Resets the projected runtime state to the initial journey position.
    /// </summary>
    public void ResetRuntimeState()
    {
        _state.Reset();

        foreach (var stationVm in Stations)
        {
            stationVm.IsCurrentStation = false;
        }

        OnPropertyChanged(nameof(CurrentStation));
        OnPropertyChanged(nameof(CurrentPos));
    }

    /// <summary>
    /// Resets the journey to its initial state.
    /// Clears the projected position and station highlighting.
    /// </summary>
    [RelayCommand]
    private void Reset()
    {
        ResetRuntimeState();
    }

    /// <summary>
    /// Gets the underlying journey domain model (for serialization and other operations).
    /// </summary>
    public Journey Model => _journey;

    [RelayCommand]
    private void AddStation()
    {
        // Note: AddStation creates a generic station.
        // In practice, stations should be added from City Library (drag & drop).
        // This is mainly for testing or quick prototyping.
        var newStation = new Station { Name = "New Station", IsExitOnLeft = false };

        // Add Station to Journey
        _journey.Stations.Add(newStation);

        // Refresh collection
        RefreshStations();
        // PropertyChanged fires automatically via Stations property
    }

    [RelayCommand]
    private void DeleteStation(StationViewModel? stationVm)
    {
        if (stationVm is null) return;

        // Find and remove Station by Id
        var station = _journey.Stations.FirstOrDefault(s => s.Id == stationVm.Model.Id);
        if (station != null)
        {
            _journey.Stations.Remove(station);
        }

        // Refresh collection
        RefreshStations();
        // PropertyChanged fires automatically via Stations property
    }

    /// <summary>
    /// Refreshes the Stations collection after external changes.
    /// Call this after adding/removing stations programmatically.
    /// </summary>
    public void RefreshStations()
    {
        // Create or clear the collection
        if (_stations == null)
        {
            _stations = [];
        }
        else
        {
            _stations.Clear();
        }

        // Rebuild from Stations (direct list - no lookup needed!)
        var index = 0;
        foreach (var station in _journey.Stations)
        {
            var vm = new StationViewModel(station, _project)
            {
                Position = index + 1  // 1-based position
            };

            _stations.Add(vm);
            index++;
        }

        UpdateStationHighlights();

        // Notify UI
        OnPropertyChanged(nameof(Stations));
        OnPropertyChanged(nameof(FilteredStations));
    }

    private void UpdateStationHighlights() => UpdateStationHighlights(_state.CurrentPos);

    private void UpdateStationHighlights(int currentPos)
    {
        for (var i = 0; i < Stations.Count; i++)
        {
            Stations[i].IsCurrentStation = i == currentPos;
        }
    }

    /// <summary>
    /// Handles station reordering after drag and drop.
    /// Call this method when stations are reordered in the UI.
    /// </summary>
    [RelayCommand]
    public void StationsReordered()
    {
        // Get current UI order
        var currentStations = Stations.ToList();

        // Rebuild Stations list to match ViewModel order
        var reorderedStations = new List<Station>();
        foreach (var stationVm in currentStations)
        {
            var station = _journey.Stations.FirstOrDefault(s => s.Id == stationVm.Model.Id);
            if (station != null)
            {
                reorderedStations.Add(station);
            }
        }

        // Replace Stations with reordered list
        _journey.Stations.Clear();
        foreach (var s in reorderedStations)
        {
            _journey.Stations.Add(s);
        }

        RefreshStationPositions();
        StationOrderChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised after the stop order was written back to the model by <see cref="StationsReordered"/>.</summary>
    public event EventHandler? StationOrderChanged;

    /// <summary>Renumbers the stops (1-based) and the current-stop highlight after the list changed without a rebuild.</summary>
    public void RefreshStationPositions()
    {
        for (var i = 0; i < Stations.Count; i++)
        {
            Stations[i].Position = i + 1;
        }

        UpdateStationHighlights();
    }

    /// <summary>
    /// Puts the stops of the model and their wrappers into <paramref name="order"/>, keeping the wrapper instances.
    /// Fails closed: an order that is not a permutation of the current stops changes nothing.
    /// </summary>
    /// <returns><see langword="true"/> when the order was applied.</returns>
    public bool ApplyStationOrder(IReadOnlyList<Station> order)
    {
        ArgumentNullException.ThrowIfNull(order);
        if (order.Count != _journey.Stations.Count
            || order.Distinct().Count() != order.Count
            || order.Any(station => !_journey.Stations.Contains(station)))
        {
            return false;
        }

        for (var target = 0; target < order.Count; target++)
        {
            var current = Stations.ToList().FindIndex(wrapper => ReferenceEquals(wrapper.Model, order[target]));
            if (current >= 0 && current != target)
            {
                Stations.Move(current, target);
            }
        }

        _journey.Stations.Clear();
        _journey.Stations.AddRange(order);
        RefreshStationPositions();
        OnPropertyChanged(nameof(FilteredStations));
        return true;
    }

    public void MoveStationTo(StationViewModel station, int insertIndex)
    {
        var currentIndex = Stations.IndexOf(station);
        if (currentIndex < 0)
        {
            return;
        }

        var targetIndex = Math.Clamp(insertIndex, 0, Stations.Count);
        if (currentIndex < targetIndex)
        {
            targetIndex--;
        }

        targetIndex = Math.Clamp(targetIndex, 0, Stations.Count - 1);
        if (currentIndex == targetIndex)
        {
            return;
        }

        Stations.Move(currentIndex, targetIndex);
        StationsReorderedCommand.Execute(null);
        OnPropertyChanged(nameof(FilteredStations));
    }

    /// <summary>
    /// Moves a station up in the journey (decreases its position by 1).
    /// </summary>
    /// <param name="station">The station to move up</param>
    [RelayCommand]
    private void MoveStationUp(StationViewModel? station)
    {
        if (station is null) return;

        var currentIndex = Stations.IndexOf(station);
        if (currentIndex > 0)
        {
            // Move in ViewModel collection
            Stations.Move(currentIndex, currentIndex - 1);

            // Trigger reorder logic (updates Model + renumbers)
            StationsReorderedCommand.Execute(null);
        }
    }

    /// <summary>
    /// Moves a station down in the journey (increases its position by 1).
    /// </summary>
    /// <param name="station">The station to move down</param>
    [RelayCommand]
    private void MoveStationDown(StationViewModel? station)
    {
        if (station is null) return;

        var currentIndex = Stations.IndexOf(station);
        if (currentIndex < Stations.Count - 1)
        {
            // Move in ViewModel collection
            Stations.Move(currentIndex, currentIndex + 1);

            // Trigger reorder logic (updates Model + renumbers)
            StationsReorderedCommand.Execute(null);
        }
    }
}
