// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Domain;
using Interface;
using Microsoft.Extensions.Logging;
using Common.Extension;
using Moba.SharedUI.Desktop.Service;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using Moba.SharedUI.ViewModel;

/// <summary>Owns journey/station editing, the city library and page layout using the shared solution session.</summary>
public sealed partial class JourneysPageViewModel : ObservableObject, IDisposable
{
    private readonly ISolutionSession _session;
    private readonly IRuntimeCommandGateway _runtimeCommandGateway;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly ICityService _cityLibraryService;
    private readonly LayoutPersistenceService _layout;
    private ProjectViewModel? _observedProject;
    private JourneyViewModel? _observedJourney;
    private readonly ILogger? _logger;
    private IReadOnlyList<Station> _stationOrderBaseline = [];
    private bool _disposed;
    private bool _isJourneyListExpanded;
    private bool _isStationListExpanded;
    private bool _isCityLibraryVisible;
    private bool _isJourneyPropertiesExpanded;

    public JourneysPageViewModel(ISolutionSession session,
        IRuntimeCommandGateway runtimeCommandGateway, IUiDispatcher uiDispatcher, ICityService cityLibraryService,
        LayoutPersistenceService layout,
        ILogger<JourneysPageViewModel>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(runtimeCommandGateway);
        ArgumentNullException.ThrowIfNull(uiDispatcher);
        ArgumentNullException.ThrowIfNull(cityLibraryService);
        ArgumentNullException.ThrowIfNull(layout);
        _session = session;
        _runtimeCommandGateway = runtimeCommandGateway;
        _uiDispatcher = uiDispatcher;
        _cityLibraryService = cityLibraryService;
        _layout = layout;
        _logger = logger;
        _isJourneyListExpanded = layout.Layout.JourneysPage.IsJourneyListExpanded;
        _isStationListExpanded = layout.Layout.JourneysPage.IsStationListExpanded;
        _isCityLibraryVisible = layout.Layout.JourneysPage.IsCityLibraryExpanded;
        _isJourneyPropertiesExpanded = layout.Layout.JourneysPage.IsJourneyPropertiesExpanded;
        _session.PropertyChanged += OnSessionPropertyChanged;
        _session.SolutionReplacing += OnSolutionReplacing;
        ObserveProject(SelectedProject);
        if (SelectedJourney is null || SelectedProject?.Journeys.Contains(SelectedJourney) != true)
            SelectedJourney = SelectedProject?.Journeys.FirstOrDefault();
        ObserveJourney(SelectedJourney);
    }

    public ProjectViewModel? SelectedProject => _session.SelectedProject;

    /// <summary>The session remains the canonical selection shared with the map and event editor.</summary>
    public JourneyViewModel? SelectedJourney
    {
        get => _session.SelectedJourney;
        set => _session.SelectedJourney = value;
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteStationCommand))]
    public partial StationViewModel? SelectedStation { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JourneysPagePropertiesTitle))]
    public partial object? JourneysPageSelectedObject { get; set; }

    public string JourneysPagePropertiesTitle => JourneysPageSelectedObject switch
    {
        JourneyViewModel => "Journey Properties",
        StationViewModel => "Station Properties",
        _ => "Properties"
    };

    [RelayCommand]
    private void JourneysPageItemClicked(object? item) => JourneysPageSelectedObject = item;

    partial void OnSelectedStationChanged(StationViewModel? oldValue, StationViewModel? newValue)
    {
        if (JourneysPageSelectedObject is StationViewModel propertiesStation
            && ((newValue is not null && !ReferenceEquals(propertiesStation, newValue))
                || _observedJourney?.Stations.Contains(propertiesStation) != true))
            JourneysPageSelectedObject = null;
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ISolutionSession.SelectedProject))
        {
            ObserveProject(SelectedProject);
            OnPropertyChanged(nameof(SelectedProject));
            OnPropertyChanged(nameof(FilteredJourneys));
            SelectedJourney = SelectedProject?.Journeys.FirstOrDefault();
        }
        else if (e.PropertyName == nameof(ISolutionSession.SelectedJourney))
        {
            ObserveJourney(SelectedJourney);
            OnPropertyChanged(nameof(SelectedJourney));
            DeleteJourneyCommand.NotifyCanExecuteChanged();
            AddStationCommand.NotifyCanExecuteChanged();
            AddStationFromCityCommand.NotifyCanExecuteChanged();
            ResetJourneyCommand.NotifyCanExecuteChanged();
        }
    }

    private void ObserveProject(ProjectViewModel? project)
    {
        if (_observedProject is not null) _observedProject.Journeys.CollectionChanged -= OnJourneysChanged;
        _observedProject = project;
        if (project is not null) project.Journeys.CollectionChanged += OnJourneysChanged;
    }

    private void ObserveJourney(JourneyViewModel? journey)
    {
        if (_observedJourney is not null)
        {
            _observedJourney.Stations.CollectionChanged -= OnStationsChanged;
            _observedJourney.StationOrderChanged -= OnStationOrderChanged;
        }

        SelectedStation = null;
        if (!ReferenceEquals(JourneysPageSelectedObject, journey)) JourneysPageSelectedObject = null;
        _observedJourney = journey;
        _stationOrderBaseline = journey is null ? [] : [.. journey.Model.Stations];
        if (journey is not null)
        {
            journey.Stations.CollectionChanged += OnStationsChanged;
            journey.StationOrderChanged += OnStationOrderChanged;
        }

        // The session owns journey property tracking, including auto-save and runtime refresh.
    }

    private void OnJourneysChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (SelectedJourney is { } journey && _observedProject?.Journeys.Contains(journey) != true)
            SelectedJourney = null;
        OnPropertyChanged(nameof(FilteredJourneys));
    }

    private void OnStationsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Move && _observedJourney is { } observed)
            _stationOrderBaseline = [.. observed.Model.Stations];
        if (JourneysPageSelectedObject is StationViewModel propertiesStation
            && _observedJourney?.Stations.Contains(propertiesStation) != true)
            JourneysPageSelectedObject = null;
        if (SelectedStation is { } station && _observedJourney?.Stations.Contains(station) != true)
            SelectedStation = null;
    }

    private void OnSolutionReplacing(object? sender, EventArgs e)
    {
        SelectedStation = null;
        JourneysPageSelectedObject = null;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilteredJourneys))]
    public partial string JourneySearchText { get; set; } = string.Empty;

    public IReadOnlyList<JourneyViewModel> FilteredJourneys => SelectedProject is { } project
        ? [.. project.Journeys.Where(journey => string.IsNullOrWhiteSpace(JourneySearchText)
            || journey.Name.Contains(JourneySearchText, StringComparison.OrdinalIgnoreCase))]
        : [];

    [RelayCommand]
    private void AddJourney()
    {
        var project = SelectedProject;
        if (project is null) return;
        var journey = new Journey { Name = "New Journey" };
        var view = new JourneyViewModel(journey, project.Model);
        SolutionHistoryEdits.Add(_session, $"Add journey {journey.Name}", project.Model, project.Model.Journeys, project.Journeys,
            journey, view, onSaveFailed: ReportSaveFailed);
        SelectedJourney = view;
    }

    [RelayCommand(CanExecute = nameof(CanDeleteJourney))]
    private void DeleteJourney()
    {
        var project = SelectedProject;
        var journey = SelectedJourney;
        if (project is null || journey is null) return;

        // The stops stay with the journey, so Undo restores the same journey with all its stops.
        if (SolutionHistoryEdits.Remove(_session, $"Delete journey {journey.Name}", project.Model, project.Model.Journeys, project.Journeys,
            journey.Model, journey, onSaveFailed: ReportSaveFailed))
        {
            SelectedJourney = null;
        }
    }

    private bool CanDeleteJourney() => SelectedJourney != null;

    [RelayCommand(CanExecute = nameof(CanAddStation))]
    private void AddStation()
    {
        if (SelectedJourney is null || SelectedProject is null) return;
        AddStationToSelectedJourney("New Station");
    }

    [RelayCommand(CanExecute = nameof(CanDeleteStation))]
    private void DeleteStation()
    {
        var journey = SelectedJourney;
        var station = SelectedStation;
        if (journey is null || station is null) return;

        if (SelectedProject is not { } project) return;
        if (SolutionHistoryEdits.Remove(_session, $"Delete stop {station.Name} of journey {journey.Name}", project.Model,
            journey.Model.Stations, journey.Stations, station.Model, station, StationsEdited(journey), onSaveFailed: ReportSaveFailed))
        {
            SelectedStation = null;
        }
    }

    // The positions are derived from the list order; the baseline follows every add, delete and replay.
    private Action StationsEdited(JourneyViewModel journey) => () =>
    {
        journey.RefreshStationPositions();
        if (ReferenceEquals(_observedJourney, journey)) _stationOrderBaseline = [.. journey.Model.Stations];
    };

    // The save runs off the UI thread; the visible status tells the user the step is in memory but not on disk yet.
    private void ReportSaveFailed(Exception exception)
    {
        if (_logger is { } logger) LogSaveFailed(logger, exception);
        _uiDispatcher.InvokeOnUi(() => JourneyCommandStatus = "The change was applied but could not be saved. It stays in Undo; saving is retried with the next change.");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Save after a journey edit failed")]
    private static partial void LogSaveFailed(ILogger logger, Exception exception);

    /// <summary>Records a drag or move of stops as one step; a reorder is detected by comparing the stop order with the last known one.</summary>
    private void OnStationOrderChanged(object? sender, EventArgs e)
    {
        if (sender is not JourneyViewModel journey || SelectedProject is not { } project) return;
        var (before, after) = (_stationOrderBaseline, (IReadOnlyList<Station>)[.. journey.Model.Stations]);
        _stationOrderBaseline = after;
        if (_session.History.IsApplyingHistory || before.Count != after.Count
            || before.SequenceEqual(after, ReferenceEqualityComparer.Instance)) return;

        void Apply(IReadOnlyList<Station> order)
        {
            journey.ApplyStationOrder(order);
            if (ReferenceEquals(_observedJourney, journey)) _stationOrderBaseline = order;
        }

        _session.History.Record($"Reorder stops of journey {journey.Name}",
            undo: () => Apply(before), redo: () => Apply(after),
            canApply: () => _session.Solution.Projects.Contains(project.Model) && project.Model.Journeys.Contains(journey.Model),
            owner: project.Model);
        if (!_session.IsAutoSaveSuppressed) _session.SaveSolutionInternalAsync().Observe(ReportSaveFailed);
    }

    private bool CanAddStation() => SelectedJourney != null;
    private bool CanDeleteStation() => SelectedStation != null;

    [RelayCommand(CanExecute = nameof(CanResetJourney))]
    private async Task ResetJourney()
    {
        var journey = SelectedJourney;
        if (journey is null) return;
        await _runtimeCommandGateway.ResetJourneyAsync(journey.Id).ConfigureAwait(true);
    }

    private bool CanResetJourney() => SelectedJourney != null;

    [ObservableProperty]
    public partial string JourneyCommandStatus { get; set; } = string.Empty;

    [ObservableProperty]
    public partial ObservableCollection<City> CityLibrary { get; set; } = [];

    [ObservableProperty]
    public partial string CitySearchText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial City? SelectedCity { get; set; }

    partial void OnCitySearchTextChanged(string value) =>
        CityLibrary = new ObservableCollection<City>(_cityLibraryService.FilterCities(value));

    /// <summary>Loads read-only master data; the host calls this after the master data store is ready.</summary>
    public async Task LoadCityLibraryAsync()
    {
        var cities = await _cityLibraryService.LoadCitiesAsync().ConfigureAwait(false);
        _uiDispatcher.InvokeOnUi(() =>
        {
            if (!_disposed) CityLibrary = new ObservableCollection<City>(cities);
        });
    }

    [RelayCommand(CanExecute = nameof(CanAddStationFromCity))]
    private void AddStationFromCity(City? city)
    {
        if (city?.Stations.FirstOrDefault() is { } station)
            AddStationToSelectedJourney(station.Name);
    }

    private bool CanAddStationFromCity() => SelectedJourney != null;

    [RelayCommand]
    private void AddStationToJourney() => AddStationFromCity(SelectedCity);

    private void AddStationToSelectedJourney(string name)
    {
        var journey = SelectedJourney;
        if (journey is null) return;
        if (SelectedProject is not { } project) return;
        var station = new Station { Name = name, IsExitOnLeft = false };
        var view = new StationViewModel(station, project.Model);
        SolutionHistoryEdits.Add(_session, $"Add stop {name} to journey {journey.Name}", project.Model,
            journey.Model.Stations, journey.Stations, station, view, StationsEdited(journey), onSaveFailed: ReportSaveFailed);
        SelectedStation = view;
    }

    public bool IsJourneyListExpanded
    {
        get => _isJourneyListExpanded;
        set
        {
            if (SetProperty(ref _isJourneyListExpanded, value))
                _layout.Persist(layout => layout.JourneysPage.IsJourneyListExpanded = value);
        }
    }

    public bool IsStationListExpanded
    {
        get => _isStationListExpanded;
        set
        {
            if (SetProperty(ref _isStationListExpanded, value))
                _layout.Persist(layout => layout.JourneysPage.IsStationListExpanded = value);
        }
    }

    public bool IsCityLibraryVisible
    {
        get => _isCityLibraryVisible;
        set
        {
            if (SetProperty(ref _isCityLibraryVisible, value))
                _layout.Persist(layout => layout.JourneysPage.IsCityLibraryExpanded = value);
        }
    }

    public bool IsJourneyPropertiesExpanded
    {
        get => _isJourneyPropertiesExpanded;
        set
        {
            if (SetProperty(ref _isJourneyPropertiesExpanded, value))
                _layout.Persist(layout => layout.JourneysPage.IsJourneyPropertiesExpanded = value);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.PropertyChanged -= OnSessionPropertyChanged;
        _session.SolutionReplacing -= OnSolutionReplacing;
        if (_observedProject is not null) _observedProject.Journeys.CollectionChanged -= OnJourneysChanged;
        if (_observedJourney is not null) _observedJourney.Stations.CollectionChanged -= OnStationsChanged;
    }
}
