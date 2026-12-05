// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using Backend.Interface;
using Common.Extension;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Domain;
using Interface;
using Microsoft.Extensions.Logging;
using Moba.SharedUI.Desktop.Service;
using System.Collections.Specialized;
using System.ComponentModel;
using Moba.SharedUI.ViewModel;

/// <summary>Owns project station/platform editing and the station page layout using the shared session.</summary>
public sealed partial class StationsPageViewModel : ObservableObject, IDisposable
{
    private readonly ISolutionSession _session;
    private readonly IConnectionRuntime _runtimeConnection;
    private readonly LayoutPersistenceService _layout;
    private readonly ILogger<StationsPageViewModel> _logger;
    private ProjectViewModel? _observedProject;
    private bool _disposed;
    private bool _isStationsListExpanded;
    private bool _isPlatformsListExpanded;
    private bool _isStationsPropertiesExpanded;
    private bool _isWorkflowLibraryVisible;

    public StationsPageViewModel(ISolutionSession session, IConnectionRuntime runtimeConnection,
        LayoutPersistenceService layout,
        WorkflowLibraryViewModel workflowLibrary, ILogger<StationsPageViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(runtimeConnection);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(workflowLibrary);
        ArgumentNullException.ThrowIfNull(logger);
        _session = session;
        _runtimeConnection = runtimeConnection;
        _layout = layout;
        _logger = logger;
        WorkflowLibrary = workflowLibrary;
        _isStationsListExpanded = layout.Layout.StationsPage.IsStationsListExpanded;
        _isPlatformsListExpanded = layout.Layout.StationsPage.IsPlatformsListExpanded;
        _isStationsPropertiesExpanded = layout.Layout.StationsPage.IsPropertiesExpanded;
        _isWorkflowLibraryVisible = layout.Layout.StationsPage.IsWorkflowLibraryExpanded;
        _session.PropertyChanged += OnSessionPropertyChanged;
        _session.SolutionReplacing += OnSolutionReplacing;
        ObserveProject(SelectedProject);
    }

    public ProjectViewModel? SelectedProject => _session.SelectedProject;
    public WorkflowLibraryViewModel WorkflowLibrary { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteProjectStationCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddPlatformToProjectStationCommand))]
    public partial StationViewModel? SelectedProjectStation { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteProjectStationPlatformCommand))]
    public partial PlatformViewModel? SelectedProjectStationPlatform { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StationsPagePropertiesTitle))]
    public partial object? StationsPageSelectedObject { get; set; }

    public string StationsPagePropertiesTitle => StationsPageSelectedObject switch
    {
        StationViewModel => "Station Properties",
        PlatformViewModel => "Platform Properties",
        _ => "Properties"
    };

    partial void OnSelectedProjectStationChanged(StationViewModel? oldValue, StationViewModel? newValue)
    {
        SelectedProjectStationPlatform = null;
        DetachStation(oldValue);
        StationsPageSelectedObject = newValue;
        if (newValue is not null && !_disposed)
        {
            newValue.Platforms.CollectionChanged += OnPlatformsChanged;
        }
    }

    partial void OnSelectedProjectStationPlatformChanged(PlatformViewModel? oldValue, PlatformViewModel? newValue)
    {
        StationsPageSelectedObject = (object?)newValue ?? SelectedProjectStation;
    }

    private void DetachStation(StationViewModel? station)
    {
        if (station is null) return;
        station.Platforms.CollectionChanged -= OnPlatformsChanged;
    }

    private void OnPlatformsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (SelectedProjectStationPlatform is { } platform
            && SelectedProjectStation?.Platforms.Contains(platform) != true)
            SelectedProjectStationPlatform = null;
    }

    private void OnStationsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_observedProject?.Stations.Count == 0
            || (SelectedProjectStation is { } station && _observedProject?.Stations.Contains(station) != true))
        {
            SelectedProjectStation = null;
            SelectedProjectStationPlatform = null;
            StationsPageSelectedObject = null;
            DeleteProjectStationCommand.NotifyCanExecuteChanged();
            AddPlatformToProjectStationCommand.NotifyCanExecuteChanged();
            DeleteProjectStationPlatformCommand.NotifyCanExecuteChanged();
        }
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ISolutionSession.SelectedProject)) return;
        ObserveProject(SelectedProject);
        OnPropertyChanged(nameof(SelectedProject));
        AddProjectStationCommand.NotifyCanExecuteChanged();
    }

    private void OnSolutionReplacing(object? sender, EventArgs e)
    {
        SelectedProjectStation = null;
        SelectedProjectStationPlatform = null;
        StationsPageSelectedObject = null;
    }

    private void ObserveProject(ProjectViewModel? project)
    {
        if (_observedProject is not null) _observedProject.Stations.CollectionChanged -= OnStationsChanged;
        SelectedProjectStation = null;
        SelectedProjectStationPlatform = null;
        StationsPageSelectedObject = null;
        _observedProject = project;
        if (project is not null) project.Stations.CollectionChanged += OnStationsChanged;
    }

    private void RefreshProjectRuntimeSnapshot()
    {
        if (SelectedProject is { } project)
            _runtimeConnection.UpdateProjectAsync(project.Model)
                .Observe(ex => LogOperationFailed(_logger, "Update project runtime", ex));
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.PropertyChanged -= OnSessionPropertyChanged;
        _session.SolutionReplacing -= OnSolutionReplacing;
        if (_observedProject is not null) _observedProject.Stations.CollectionChanged -= OnStationsChanged;
        DetachStation(SelectedProjectStation);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{OperationName} failed")]
    private static partial void LogOperationFailed(ILogger logger, string operationName, Exception exception);

    public bool IsStationsListExpanded
    {
        get => _isStationsListExpanded;
        set
        {
            if (SetProperty(ref _isStationsListExpanded, value))
                _layout.Persist(layout => layout.StationsPage.IsStationsListExpanded = value);
        }
    }

    public bool IsPlatformsListExpanded
    {
        get => _isPlatformsListExpanded;
        set
        {
            if (SetProperty(ref _isPlatformsListExpanded, value))
                _layout.Persist(layout => layout.StationsPage.IsPlatformsListExpanded = value);
        }
    }

    public bool IsStationsPropertiesExpanded
    {
        get => _isStationsPropertiesExpanded;
        set
        {
            if (SetProperty(ref _isStationsPropertiesExpanded, value))
                _layout.Persist(layout => layout.StationsPage.IsPropertiesExpanded = value);
        }
    }

    public bool IsWorkflowLibraryVisible
    {
        get => _isWorkflowLibraryVisible;
        set
        {
            if (SetProperty(ref _isWorkflowLibraryVisible, value))
                _layout.Persist(layout => layout.StationsPage.IsWorkflowLibraryExpanded = value);
        }
    }

    [RelayCommand(CanExecute = nameof(CanAddProjectStation))]
    private void AddProjectStation()
    {
        if (SelectedProject is not { } project) return;

        var station = new Station { Name = "New Station" };
        station.Platforms.Add(new Platform { Name = "Platform 1", Number = 1 });
        var stationVm = new StationViewModel(station, project.Model);
        SolutionHistoryEdits.Add(_session, $"Add station {station.Name}", project.Model, project.Model.Stations, project.Stations,
            station, stationVm, RefreshProjectRuntimeSnapshot, onSaveFailed: ReportSaveFailed);
        SelectedProjectStation = stationVm;
    }

    [RelayCommand(CanExecute = nameof(CanDeleteProjectStation))]
    private void DeleteProjectStation()
    {
        if (SelectedProject is not { } project || SelectedProjectStation is not { } station) return;

        // The platforms stay with the station, so Undo restores the same station with all of them.
        if (SolutionHistoryEdits.Remove(_session, $"Delete station {station.Name}", project.Model, project.Model.Stations, project.Stations,
            station.Model, station, RefreshProjectRuntimeSnapshot, onSaveFailed: ReportSaveFailed))
        {
            SelectedProjectStation = null;
            SelectedProjectStationPlatform = null;
            StationsPageSelectedObject = null;
        }
    }

    [RelayCommand(CanExecute = nameof(CanAddPlatformToProjectStation))]
    private void AddPlatformToProjectStation()
    {
        if (SelectedProject is not { } project || SelectedProjectStation is not { } station) return;

        var platform = new Platform
        {
            Name = $"Platform {station.Model.Platforms.Count + 1}",
            Number = (uint)(station.Model.Platforms.Count + 1)
        };
        var platformVm = new PlatformViewModel(platform, project.Model);
        SolutionHistoryEdits.Add(_session, $"Add platform {platform.Name} to station {station.Name}", project.Model,
            station.Model.Platforms, station.Platforms, platform, platformVm, RefreshProjectRuntimeSnapshot, onSaveFailed: ReportSaveFailed);
        SelectedProjectStationPlatform = platformVm;
    }

    [RelayCommand(CanExecute = nameof(CanDeleteProjectStationPlatform))]
    private void DeleteProjectStationPlatform()
    {
        if (SelectedProject is not { } project || SelectedProjectStation is not { } station
            || SelectedProjectStationPlatform is not { } platform) return;

        // Clearing the station's platform reference and removing the platform are one step.
        using var scope = _session.History.BeginScope($"Delete platform {platform.Name} of station {station.Name}");
        if (!SolutionHistoryEdits.Remove(_session, $"Delete platform {platform.Name}", project.Model, station.Model.Platforms, station.Platforms,
            platform.Model, platform, RefreshProjectRuntimeSnapshot, onSaveFailed: ReportSaveFailed))
        {
            return;
        }

        if (station.Model.PlatformId == platform.Model.Id)
        {
            station.PlatformId = null;
        }

        scope.Complete();
        SelectedProjectStationPlatform = null;
    }

    private void ReportSaveFailed(Exception exception) => LogOperationFailed(_logger, "Save after a station edit", exception);

    private bool CanAddProjectStation() => SelectedProject != null;

    private bool CanDeleteProjectStation() => SelectedProjectStation != null;

    private bool CanAddPlatformToProjectStation() => SelectedProjectStation != null;

    private bool CanDeleteProjectStationPlatform() => SelectedProjectStationPlatform != null;
}
