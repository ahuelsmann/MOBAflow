// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using Backend.Interface;
using Common.Extension;
using Interface;
using Microsoft.Extensions.Logging;
using Moba.SharedUI.Desktop.Service;
using System.ComponentModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Domain;
using Domain.Enum;

using System.Collections.ObjectModel;
using Moba.SharedUI.ViewModel;

/// <summary>Owns train selection, composition and layout using the shared project session and stock editors.</summary>
public sealed partial class TrainsPageViewModel : ObservableObject, IDisposable
{

    private readonly ISolutionSession _session;
    private readonly IConnectionRuntime _runtimeConnection;
    private readonly LayoutPersistenceService _layout;
    private readonly ILogger<TrainsPageViewModel> _logger;
    private bool _disposed;
    private IReadOnlyList<ConsistEntry> _consistBaseline = [];
    private bool _isTrainsListExpanded;
    private bool _isTrainsLocomotiveLibraryExpanded;
    private bool _isTrainsPassengerLibraryExpanded;
    private bool _isTrainsGoodsLibraryExpanded;
    private bool _isTrainsPropertiesExpanded;

    public TrainsPageViewModel(ISolutionSession session, IConnectionRuntime runtimeConnection,
        LayoutPersistenceService layout,
        LocomotivesPageViewModel locomotivesPage, WagonsPageViewModel wagonsPage,
        ILogger<TrainsPageViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(runtimeConnection);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(locomotivesPage);
        ArgumentNullException.ThrowIfNull(wagonsPage);
        ArgumentNullException.ThrowIfNull(logger);
        _session = session;
        _runtimeConnection = runtimeConnection;
        _layout = layout;
        _logger = logger;
        LocomotivesPage = locomotivesPage;
        WagonsPage = wagonsPage;
        _isTrainsListExpanded = layout.Layout.TrainsPage.IsTrainListExpanded;
        _isTrainsLocomotiveLibraryExpanded = layout.Layout.TrainsPage.IsLocomotiveLibraryExpanded;
        _isTrainsPassengerLibraryExpanded = layout.Layout.TrainsPage.IsPassengerLibraryExpanded;
        _isTrainsGoodsLibraryExpanded = layout.Layout.TrainsPage.IsGoodsLibraryExpanded;
        _isTrainsPropertiesExpanded = layout.Layout.TrainsPage.IsPropertiesExpanded;
        _session.PropertyChanged += OnSessionPropertyChanged;
        _session.SolutionReplacing += OnSolutionReplacing;
        SelectedTrain = SelectedProject?.Trains.FirstOrDefault();
    }

    public ProjectViewModel? SelectedProject => _session.SelectedProject;
    public LocomotivesPageViewModel LocomotivesPage { get; }
    public WagonsPageViewModel WagonsPage { get; }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ISolutionSession.SelectedProject)) return;
        SelectedTrain = SelectedProject?.Trains.FirstOrDefault();
        OnPropertyChanged(nameof(SelectedProject));
        OnPropertyChanged(nameof(FilteredTrains));
    }

    private void OnSolutionReplacing(object? sender, EventArgs e)
    {
        SelectedTrain = null;
        SelectedVehicle = null;
    }

    private void SaveChanges() => _session.SaveSolutionInternalAsync()
        .Observe(ex => LogOperationFailed(_logger, "Auto-save solution", ex));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.PropertyChanged -= OnSessionPropertyChanged;
        _session.SolutionReplacing -= OnSolutionReplacing;
        if (SelectedTrain is { } train)
            train.VehiclesModified -= SelectedTrain_VehiclesModified;
        // The session owns train property tracking; detaching it here would stop other editors' auto-save.
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{OperationName} failed")]
    private static partial void LogOperationFailed(ILogger logger, string operationName, Exception exception);

    public bool IsTrainsListExpanded
    {
        get => _isTrainsListExpanded;
        set
        {
            if (SetProperty(ref _isTrainsListExpanded, value))
                _layout.Persist(layout => layout.TrainsPage.IsTrainListExpanded = value);
        }
    }

    public bool IsTrainsLocomotiveLibraryExpanded
    {
        get => _isTrainsLocomotiveLibraryExpanded;
        set
        {
            if (SetProperty(ref _isTrainsLocomotiveLibraryExpanded, value))
                _layout.Persist(layout => layout.TrainsPage.IsLocomotiveLibraryExpanded = value);
        }
    }

    public bool IsTrainsPassengerLibraryExpanded
    {
        get => _isTrainsPassengerLibraryExpanded;
        set
        {
            if (SetProperty(ref _isTrainsPassengerLibraryExpanded, value))
                _layout.Persist(layout => layout.TrainsPage.IsPassengerLibraryExpanded = value);
        }
    }

    public bool IsTrainsGoodsLibraryExpanded
    {
        get => _isTrainsGoodsLibraryExpanded;
        set
        {
            if (SetProperty(ref _isTrainsGoodsLibraryExpanded, value))
                _layout.Persist(layout => layout.TrainsPage.IsGoodsLibraryExpanded = value);
        }
    }

    public bool IsTrainsPropertiesExpanded
    {
        get => _isTrainsPropertiesExpanded;
        set
        {
            if (SetProperty(ref _isTrainsPropertiesExpanded, value))
                _layout.Persist(layout => layout.TrainsPage.IsPropertiesExpanded = value);
        }
    }

    private static readonly ObservableCollection<VehicleItemViewModel> EmptyVehicleItems = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteTrainCommand))]
    public partial TrainViewModel? SelectedTrain { get; set; }

    [ObservableProperty]
    public partial VehicleItemViewModel? SelectedVehicle { get; set; }

    [ObservableProperty]
    public partial string TrainSearchText { get; set; } = string.Empty;

    partial void OnSelectedTrainChanging(TrainViewModel? value)
    {
        _ = value;
        if (SelectedTrain != null)
        {
            SelectedTrain.VehiclesModified -= SelectedTrain_VehiclesModified;
        }
    }

    partial void OnSelectedTrainChanged(TrainViewModel? value)
    {
        SelectedVehicle = null;
        _consistBaseline = ConsistOf(value);

        if (value != null && !_disposed)
        {
            value.VehiclesModified += SelectedTrain_VehiclesModified;
            value.RefreshVehicleItems();
        }

        OnPropertyChanged(nameof(SelectedVehicles));
        OnPropertyChanged(nameof(TrainsCompositionTitle));
    }

    private void SelectedTrain_VehiclesModified(object? sender, EventArgs e)
    {
        if (_session.IsAutoSaveSuppressed)
        {
            _consistBaseline = ConsistOf(SelectedTrain);
            return;
        }

        RecordConsistChange();
        RefreshProjectRuntimeSnapshot();
    }

    private sealed record ConsistEntry(Guid VehicleId, TrainVehicleKind VehicleKind, bool IsReversed);

    private static IReadOnlyList<ConsistEntry> ConsistOf(TrainViewModel? train) =>
        [.. train?.Model.Vehicles.Select(vehicle => new ConsistEntry(vehicle.VehicleId, vehicle.VehicleKind, vehicle.IsReversed)) ?? []];

    /// <summary>
    /// Records what changed in the selected train's consist since the last change as one history step and saves once.
    /// An add, remove, reorder or direction change is one step; nothing is recorded while history replays.
    /// </summary>
    private void RecordConsistChange()
    {
        if (SelectedTrain is not { } train || SelectedProject is not { } project)
        {
            return;
        }

        var before = _consistBaseline;
        var after = ConsistOf(train);
        _consistBaseline = after;
        if (_session.History.IsApplyingHistory || before.SequenceEqual(after))
        {
            return;
        }

        var description = (after.Count - before.Count) switch
        {
            > 0 => $"Add vehicle to train {train.Name}",
            < 0 => $"Remove vehicle from train {train.Name}",
            _ when before.Select(entry => entry.VehicleId).SequenceEqual(after.Select(entry => entry.VehicleId)) => $"Reverse vehicle in train {train.Name}",
            _ => $"Reorder consist of train {train.Name}",
        };
        _session.History.Record(
            description,
            undo: () => RestoreConsist(train, before),
            redo: () => RestoreConsist(train, after),
            canApply: () => _session.Solution.Projects.Contains(project.Model) && project.Model.Trains.Contains(train.Model),
            owner: project.Model);
        SaveChanges();
    }

    private void RestoreConsist(TrainViewModel train, IReadOnlyList<ConsistEntry> consist)
    {
        train.ReplaceVehicles(consist.Select(entry => new Vehicle
        {
            VehicleId = entry.VehicleId,
            VehicleKind = entry.VehicleKind,
            IsReversed = entry.IsReversed
        }));
        if (ReferenceEquals(SelectedTrain, train))
        {
            _consistBaseline = consist;
            SelectedVehicle = null;
            OnPropertyChanged(nameof(SelectedVehicles));
        }
    }

    /// <summary>
    /// Refreshes the runtime's snapshot of the selected project after an editor change, without re-activation.
    /// </summary>
    private void RefreshProjectRuntimeSnapshot()
    {
        if (SelectedProject is { } project)
        {
            _runtimeConnection.UpdateProjectAsync(project.Model).Observe(ex => LogOperationFailed(_logger, "Update project runtime", ex));
        }
    }

    partial void OnTrainSearchTextChanged(string value)
    {
        _ = value;
        OnPropertyChanged(nameof(FilteredTrains));
    }

    public ObservableCollection<VehicleItemViewModel> SelectedVehicles => SelectedTrain?.VehicleItems ?? EmptyVehicleItems;

    public string TrainsCompositionTitle => SelectedTrain == null
        ? "Train Composition"
        : $"Train Composition: {SelectedTrain.Name}";

    public IReadOnlyList<TrainViewModel> FilteredTrains
    {
        get
        {
            if (SelectedProject == null)
            {
                return [];
            }

            return string.IsNullOrWhiteSpace(TrainSearchText)
                ? [.. SelectedProject.Trains]
                : [.. SelectedProject.Trains.Where(train => train.Name.Contains(TrainSearchText, StringComparison.OrdinalIgnoreCase))];
        }
    }

    [RelayCommand]
    private void AddTrain()
    {
        if (SelectedProject == null)
        {
            return;
        }

        var project = SelectedProject;
        var model = new Train { Name = $"Train {project.Model.Trains.Count + 1}" };
        var train = new TrainViewModel(model, project);
        SolutionHistoryEdits.Add(_session, $"Add train {model.Name}", project.Model,
            project.Model.Trains, project.Trains, model, train, SyncTrainSelection,
            onSaveFailed: ex => LogOperationFailed(_logger, "Auto-save solution", ex));

        SelectedTrain = train;
        OnPropertyChanged(nameof(FilteredTrains));
    }

    [RelayCommand(CanExecute = nameof(CanDeleteTrain))]
    private void DeleteTrain()
    {
        if (SelectedProject == null)
        {
            return;
        }

        if (SelectedTrain is not { } train)
        {
            return;
        }

        SolutionHistoryEdits.Remove(_session, $"Delete train {train.Name}", SelectedProject.Model,
            SelectedProject.Model.Trains, SelectedProject.Trains, train.Model, train, SyncTrainSelection,
            onSaveFailed: ex => LogOperationFailed(_logger, "Auto-save solution", ex));

        OnPropertyChanged(nameof(FilteredTrains));
        OnPropertyChanged(nameof(SelectedVehicles));
    }

    // A replayed step can remove or restore the selected train.
    private void SyncTrainSelection()
    {
        if (SelectedTrain is null || SelectedProject?.Trains.Contains(SelectedTrain) != true)
        {
            SelectedTrain = SelectedProject?.Trains.FirstOrDefault();
        }

        OnPropertyChanged(nameof(FilteredTrains));
        OnPropertyChanged(nameof(SelectedVehicles));
    }

    private bool CanDeleteTrain() => SelectedTrain != null;

    public void AddLocomotiveToSelectedTrain(LocomotiveViewModel? locomotive, int insertIndex = -1)
    {
        AddVehicleToSelectedTrain(locomotive, insertIndex, static (train, value, index) => train.InsertLocomotive(value, index));
    }

    public void AddPassengerWagonToSelectedTrain(PassengerWagonViewModel? wagon, int insertIndex = -1)
    {
        AddVehicleToSelectedTrain(wagon, insertIndex, static (train, value, index) => train.InsertPassengerWagon(value, index));
    }

    public void AddGoodsWagonToSelectedTrain(GoodsWagonViewModel? wagon, int insertIndex = -1)
    {
        AddVehicleToSelectedTrain(wagon, insertIndex, static (train, value, index) => train.InsertGoodsWagon(value, index));
    }

    public void RemoveSelectedVehicle(VehicleItemViewModel? item)
    {
        if (item?.RemoveCommand == null)
        {
            return;
        }

        // The consist change raises VehiclesModified, which records the step and saves.
        item.RemoveCommand.Execute(null);
        OnPropertyChanged(nameof(SelectedVehicles));
    }

    public void SynchronizeSelectedVehicles()
    {
        if (SelectedTrain == null)
        {
            return;
        }

        SelectedTrain.SynchronizeVehiclesFromItems();
        OnPropertyChanged(nameof(SelectedVehicles));
    }

    private void AddVehicleToSelectedTrain<TVehicle>(
        TVehicle? vehicle,
        int insertIndex,
        Action<TrainViewModel, TVehicle, int> insertAction)
        where TVehicle : class
    {
        if (SelectedTrain == null || vehicle == null)
        {
            return;
        }

        insertAction(SelectedTrain, vehicle, insertIndex);
        OnPropertyChanged(nameof(SelectedVehicles));
        RecordConsistChange();
    }
}
