// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using Common.Events;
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

/// <summary>Owns passenger and goods wagon editing shared by inventory pages and train libraries.</summary>
public sealed partial class WagonsPageViewModel : ObservableObject, IDisposable
{

    private readonly ISolutionSession _session;
    private readonly PhotoAssignmentService _photos;
    private readonly LayoutPersistenceService _layout;
    private readonly ILogger<WagonsPageViewModel> _logger;
    private readonly Action<string> _showPhotoInExplorer;
    private ProjectViewModel? _observedProject;
    private List<PassengerWagonViewModel> _filteredPassengerWagonLibrary = [];
    private List<GoodsWagonViewModel> _filteredGoodsWagonLibrary = [];
    private bool _isPassengerWagonListExpanded;
    private bool _isPassengerWagonPropertiesExpanded;
    private bool _isGoodsWagonListExpanded;
    private bool _isGoodsWagonPropertiesExpanded;
    private bool _disposed;

    public WagonsPageViewModel(
        ISolutionSession session,
        PhotoAssignmentService photos,
        LayoutPersistenceService layout,
        ILogger<WagonsPageViewModel> logger,
        Action<string> showPhotoInExplorer)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(photos);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(showPhotoInExplorer);
        _session = session;
        _photos = photos;
        _layout = layout;
        _logger = logger;
        _showPhotoInExplorer = showPhotoInExplorer;
        _isPassengerWagonListExpanded = layout.Layout.PassengerWagonPage.IsListExpanded;
        _isPassengerWagonPropertiesExpanded = layout.Layout.PassengerWagonPage.IsPropertiesExpanded;
        _isGoodsWagonListExpanded = layout.Layout.GoodsWagonPage.IsListExpanded;
        _isGoodsWagonPropertiesExpanded = layout.Layout.GoodsWagonPage.IsPropertiesExpanded;
        _session.PropertyChanged += OnSessionPropertyChanged;
        _session.SolutionReplacing += OnSolutionReplacing;
        ObserveProject(_session.SelectedProject);
    }

    /// <summary>Gets the observable column widths through which the goods wagon page remembers its pixel list width.</summary>
    public LayoutColumnWidthsViewModel LayoutColumnWidths => _layout.ColumnWidths;

    public ProjectViewModel? SelectedProject => _session.SelectedProject;

    [ObservableProperty]
    public partial PassengerWagonViewModel? SelectedPassengerWagon { get; set; }

    [ObservableProperty]
    public partial GoodsWagonViewModel? SelectedGoodsWagon { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilteredPassengerWagonLibrary))]
    public partial string PassengerWagonSearchText { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilteredGoodsWagonLibrary))]
    public partial string GoodsWagonSearchText { get; set; } = string.Empty;

    // Preserve ItemsSource identity on rename so WinUI keeps the two-way selection.
    public IReadOnlyList<PassengerWagonViewModel> FilteredPassengerWagonLibrary
    {
        get
        {
            var search = PassengerWagonSearchText.Trim();
            var matches = SelectedProject?.PassengerWagons
                .Where(wagon => wagon.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList() ?? [];
            if (!_filteredPassengerWagonLibrary.SequenceEqual(matches))
                _filteredPassengerWagonLibrary = matches;
            return _filteredPassengerWagonLibrary;
        }
    }

    public IReadOnlyList<GoodsWagonViewModel> FilteredGoodsWagonLibrary
    {
        get
        {
            var search = GoodsWagonSearchText.Trim();
            var matches = SelectedProject?.GoodsWagons
                .Where(wagon => wagon.Name.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList() ?? [];
            if (!_filteredGoodsWagonLibrary.SequenceEqual(matches))
                _filteredGoodsWagonLibrary = matches;
            return _filteredGoodsWagonLibrary;
        }
    }

    public bool IsPassengerWagonListExpanded
    {
        get => _isPassengerWagonListExpanded;
        set
        {
            if (SetProperty(ref _isPassengerWagonListExpanded, value))
                _layout.Persist(layout => layout.PassengerWagonPage.IsListExpanded = value);
        }
    }

    public bool IsPassengerWagonPropertiesExpanded
    {
        get => _isPassengerWagonPropertiesExpanded;
        set
        {
            if (SetProperty(ref _isPassengerWagonPropertiesExpanded, value))
                _layout.Persist(layout => layout.PassengerWagonPage.IsPropertiesExpanded = value);
        }
    }

    public bool IsGoodsWagonListExpanded
    {
        get => _isGoodsWagonListExpanded;
        set
        {
            if (SetProperty(ref _isGoodsWagonListExpanded, value))
                _layout.Persist(layout => layout.GoodsWagonPage.IsListExpanded = value);
        }
    }

    public bool IsGoodsWagonPropertiesExpanded
    {
        get => _isGoodsWagonPropertiesExpanded;
        set
        {
            if (SetProperty(ref _isGoodsWagonPropertiesExpanded, value))
                _layout.Persist(layout => layout.GoodsWagonPage.IsPropertiesExpanded = value);
        }
    }

    private void SaveChanges(string operation) => _session.SaveSolutionInternalAsync()
        .Observe(ex => LogSaveFailed(_logger, operation, ex));

    partial void OnSelectedPassengerWagonChanged(PassengerWagonViewModel? oldValue, PassengerWagonViewModel? newValue)
    {
        ObserveWagon(oldValue, newValue);
        DeletePassengerWagonCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedGoodsWagonChanged(GoodsWagonViewModel? oldValue, GoodsWagonViewModel? newValue)
    {
        ObserveWagon(oldValue, newValue);
        DeleteGoodsWagonCommand.NotifyCanExecuteChanged();
    }

    private void ObserveWagon(WagonViewModel? oldValue, WagonViewModel? newValue)
    {
        DetachWagon(oldValue);
        if (newValue is not null && !_disposed)
        {
            AttachWagonPhotoCommand(newValue);
            newValue.PropertyChanged += OnWagonPropertyChanged;
        }
    }

    private void DetachWagon(WagonViewModel? wagon)
    {
        if (wagon is null) return;
        wagon.PropertyChanged -= OnWagonPropertyChanged;
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ISolutionSession.SelectedProject))
        {
            ObserveProject(_session.SelectedProject);
            OnPropertyChanged(nameof(SelectedProject));
        }
    }

    private void OnSolutionReplacing(object? sender, EventArgs e)
    {
        SelectedPassengerWagon = null;
        SelectedGoodsWagon = null;
    }

    private void DetachProject()
    {
        if (_observedProject is null) return;
        _observedProject.PassengerWagons.CollectionChanged -= OnWagonsChanged;
        _observedProject.GoodsWagons.CollectionChanged -= OnWagonsChanged;
    }

    private void ObserveProject(ProjectViewModel? project)
    {
        DetachProject();
        SelectedPassengerWagon = null;
        SelectedGoodsWagon = null;
        _observedProject = project;
        if (project is not null)
        {
            project.PassengerWagons.CollectionChanged += OnWagonsChanged;
            project.GoodsWagons.CollectionChanged += OnWagonsChanged;
        }
        NotifyLibrariesChanged();
    }

    private void OnWagonsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (SelectedPassengerWagon is { } passenger && !(_observedProject?.PassengerWagons.Contains(passenger) ?? false))
            SelectedPassengerWagon = null;
        if (SelectedGoodsWagon is { } goods && !(_observedProject?.GoodsWagons.Contains(goods) ?? false))
            SelectedGoodsWagon = null;
        NotifyLibrariesChanged();
    }

    private void OnWagonPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(WagonViewModel.Name))
            NotifyLibrariesChanged();
    }

    private void NotifyLibrariesChanged()
    {
        OnPropertyChanged(nameof(FilteredPassengerWagonLibrary));
        OnPropertyChanged(nameof(FilteredGoodsWagonLibrary));
    }

    public PhotoAssignmentTarget AssignUploadedPassengerWagonPhoto(string photoPath)
    {
        if (_disposed || SelectedPassengerWagon is null) return PhotoAssignmentTarget.None;
        SelectedPassengerWagon.PhotoPath = photoPath;
        return PhotoAssignmentTarget.PassengerWagon;
    }

    public PhotoAssignmentTarget AssignUploadedGoodsWagonPhoto(string photoPath)
    {
        if (_disposed || SelectedGoodsWagon is null) return PhotoAssignmentTarget.None;
        SelectedGoodsWagon.PhotoPath = photoPath;
        return PhotoAssignmentTarget.GoodsWagon;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.PropertyChanged -= OnSessionPropertyChanged;
        _session.SolutionReplacing -= OnSolutionReplacing;
        // Shutdown may continue off the UI thread: detach without changing bound selection.
        DetachProject();
        _observedProject = null;
        DetachWagon(SelectedPassengerWagon);
        DetachWagon(SelectedGoodsWagon);
        GC.SuppressFinalize(this);
    }

    private void AttachWagonPhotoCommand(WagonViewModel? wagon)
    {
        if (wagon is null || wagon.BrowsePhotoCommand is not null) return;
        wagon.BrowsePhotoCommand = new AsyncRelayCommand(() => BrowseWagonPhotoAsync(wagon));
        wagon.DeletePhotoCommand = new RelayCommand(() => DeleteWagonPhoto(wagon));
        wagon.ShowInExplorerCommand = new RelayCommand(() => ShowWagonPhotoInExplorer(wagon));
    }

    private async Task BrowseWagonPhotoAsync(WagonViewModel wagon)
    {
        var solution = _session.Solution;
        var project = SelectedProject?.Model;
        var photoPath = await _photos.PickPhotoAsync().ConfigureAwait(true);
        if (string.IsNullOrEmpty(photoPath)) return;
        if (_disposed || project is null || !ReferenceEquals(_session.Solution, solution) || !solution.Projects.Contains(project)) return;

        var saved = await _photos.StorePhotoAsync(photoPath, "wagons", wagon.Model.Id).ConfigureAwait(true);
        if (_disposed || saved is null || !ReferenceEquals(_session.Solution, solution) || !solution.Projects.Contains(project)) return;

        if (wagon.PhotoPath == saved)
            wagon.InvalidatePhotoBinding();
        else
            wagon.PhotoPath = saved;
        SaveChanges("Save vehicle photo");
        LogPhotoSaved(_logger, wagon.Name);
    }

    private void DeleteWagonPhoto(WagonViewModel wagon)
    {
        wagon.PhotoPath = null;
        LogPhotoDeleted(_logger, wagon.Name);
    }

    private void ShowWagonPhotoInExplorer(WagonViewModel wagon)
    {
        if (string.IsNullOrWhiteSpace(wagon.PhotoPath)) return;
        var fullPath = _photos.GetPhotoFullPath(wagon.PhotoPath);
        if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
        {
            LogPhotoMissing(_logger, fullPath);
            return;
        }
        try
        {
            _showPhotoInExplorer(fullPath);
            LogExplorerOpened(_logger, fullPath);
        }
        catch (Exception ex)
        {
            LogExplorerFailed(_logger, fullPath, ex);
        }
    }
    #region Passenger Wagon Commands
    [RelayCommand]
    private void AddPassengerWagon()
    {
        if (SelectedProject?.Model == null)
        {
            LogNoProject(_logger, "passenger");
            return;
        }

        var wagon = new PassengerWagon
        {
            Name = $"Passenger Wagon {SelectedProject.Model.PassengerWagons.Count + 1}"
        };

        var wagonVm = new PassengerWagonViewModel(wagon);
        var owner = SelectedProject;
        SolutionHistoryEdits.Add(_session, $"Add passenger wagon {wagon.Name}", owner.Model,
            owner.Model.PassengerWagons, owner.PassengerWagons, wagon, wagonVm,
            SolutionHistoryEdits.RefreshConsists(owner, wagon.Id),
            onSaveFailed: ex => LogSaveFailed(_logger, "Save rolling stock", ex));
        SelectedPassengerWagon = wagonVm;
        AttachWagonPhotoCommand(SelectedPassengerWagon);

        LogWagonAdded(_logger, "passenger", wagon.Name);
    }

    [RelayCommand(CanExecute = nameof(CanDeletePassengerWagon))]
    private void DeletePassengerWagon()
    {
        if (SelectedPassengerWagon?.Model == null || SelectedProject?.Model == null)
            return;

        var selectedWagon = SelectedPassengerWagon;
        var project = SelectedProject;
        var wagonName = selectedWagon.Name;
        var model = (PassengerWagon)selectedWagon.Model;
        if (!SolutionHistoryEdits.Remove(_session, $"Delete passenger wagon {wagonName}", project.Model,
            project.Model.PassengerWagons, project.PassengerWagons, model, selectedWagon,
            SolutionHistoryEdits.RefreshConsists(project, model.Id),
            onSaveFailed: ex => LogSaveFailed(_logger, "Save rolling stock", ex)))
            return;

        if (ReferenceEquals(SelectedPassengerWagon, selectedWagon))
            SelectedPassengerWagon = null;

        LogWagonDeleted(_logger, "passenger", wagonName);
    }

    private bool CanDeletePassengerWagon() => SelectedPassengerWagon != null;
    #endregion

    #region Goods Wagon Commands
    [RelayCommand]
    private void AddGoodsWagon()
    {
        if (SelectedProject?.Model == null)
        {
            LogNoProject(_logger, "goods");
            return;
        }

        var wagon = new GoodsWagon
        {
            Name = $"Goods Wagon {SelectedProject.Model.GoodsWagons.Count + 1}"
        };

        var wagonVm = new GoodsWagonViewModel(wagon);
        var owner = SelectedProject;
        SolutionHistoryEdits.Add(_session, $"Add goods wagon {wagon.Name}", owner.Model,
            owner.Model.GoodsWagons, owner.GoodsWagons, wagon, wagonVm,
            SolutionHistoryEdits.RefreshConsists(owner, wagon.Id),
            onSaveFailed: ex => LogSaveFailed(_logger, "Save rolling stock", ex));
        SelectedGoodsWagon = wagonVm;
        AttachWagonPhotoCommand(SelectedGoodsWagon);

        LogWagonAdded(_logger, "goods", wagon.Name);
    }

    [RelayCommand(CanExecute = nameof(CanDeleteGoodsWagon))]
    private void DeleteGoodsWagon()
    {
        if (SelectedGoodsWagon?.Model == null || SelectedProject?.Model == null)
            return;

        var selectedWagon = SelectedGoodsWagon;
        var project = SelectedProject;
        var wagonName = selectedWagon.Name;
        var model = (GoodsWagon)selectedWagon.Model;
        if (!SolutionHistoryEdits.Remove(_session, $"Delete goods wagon {wagonName}", project.Model,
            project.Model.GoodsWagons, project.GoodsWagons, model, selectedWagon,
            SolutionHistoryEdits.RefreshConsists(project, model.Id),
            onSaveFailed: ex => LogSaveFailed(_logger, "Save rolling stock", ex)))
            return;

        if (ReferenceEquals(SelectedGoodsWagon, selectedWagon))
            SelectedGoodsWagon = null;

        LogWagonDeleted(_logger, "goods", wagonName);
    }

    private bool CanDeleteGoodsWagon() => SelectedGoodsWagon != null;
    #endregion
    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot add {Kind} wagon: No project selected")]
    private static partial void LogNoProject(ILogger logger, string kind);

    [LoggerMessage(Level = LogLevel.Information, Message = "Added new {Kind} wagon: {Name}")]
    private static partial void LogWagonAdded(ILogger logger, string kind, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted {Kind} wagon: {Name}")]
    private static partial void LogWagonDeleted(ILogger logger, string kind, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo saved for wagon: {Name}")]
    private static partial void LogPhotoSaved(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo deleted for wagon: {Name}")]
    private static partial void LogPhotoDeleted(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Photo file not found: {Path}")]
    private static partial void LogPhotoMissing(ILogger logger, string? path);

    [LoggerMessage(Level = LogLevel.Information, Message = "Opened Explorer at: {Path}")]
    private static partial void LogExplorerOpened(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "Failed to open Explorer for: {Path}")]
    private static partial void LogExplorerFailed(ILogger logger, string path, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{OperationName} failed")]
    private static partial void LogSaveFailed(ILogger logger, string operationName, Exception exception);
}
