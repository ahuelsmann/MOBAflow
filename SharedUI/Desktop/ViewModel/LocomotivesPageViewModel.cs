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
using Moba.SharedUI.Service;
using System.Collections.Specialized;
using System.ComponentModel;
using Moba.SharedUI.ViewModel;

/// <summary>
/// The locomotive page's existing management and read-only usage projections and the runtime control state that
/// guards deletion, composed by its host.
/// </summary>
public sealed record LocomotivePageAnalysis(
    LocomotiveManagementViewModel Management,
    LocomotiveTrainUsageViewModel Usage,
    RuntimeLocomotiveControl Control);

/// <summary>Owns the locomotive editor shared by the locomotive page and train library.</summary>
public sealed partial class LocomotivesPageViewModel : ObservableObject, IDisposable
{
    private readonly ISolutionSession _session;
    private readonly PhotoAssignmentService _photos;
    private readonly LayoutPersistenceService _layout;
    private readonly ILogger<LocomotivesPageViewModel> _logger;
    private readonly Action<string> _showPhotoInExplorer;
    private readonly RuntimeLocomotiveControl _control;
    private ProjectViewModel? _observedProject;
    private List<LocomotiveViewModel> _filteredLocomotiveLibrary = [];
    private bool _isLocomotivesListExpanded;
    private bool _isLocomotivesPropertiesExpanded;
    private bool _disposed;

    public LocomotivesPageViewModel(
        ISolutionSession session,
        PhotoAssignmentService photos,
        LayoutPersistenceService layout,
        LocomotivePageAnalysis analysis,
        ILogger<LocomotivesPageViewModel> logger,
        Action<string> showPhotoInExplorer)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(photos);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(analysis);
        ArgumentNullException.ThrowIfNull(analysis.Management);
        ArgumentNullException.ThrowIfNull(analysis.Usage);
        ArgumentNullException.ThrowIfNull(analysis.Control);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(showPhotoInExplorer);
        _session = session;
        _photos = photos;
        _layout = layout;
        _logger = logger;
        _showPhotoInExplorer = showPhotoInExplorer;
        Management = analysis.Management;
        Usage = analysis.Usage;
        _control = analysis.Control;
        _isLocomotivesListExpanded = layout.Layout.LocomotivesPage.IsListExpanded;
        _isLocomotivesPropertiesExpanded = layout.Layout.LocomotivesPage.IsPropertiesExpanded;
        _session.PropertyChanged += OnSessionPropertyChanged;
        _session.SolutionReplacing += OnSolutionReplacing;
        _control.Changed += OnLocomotiveControlChanged;
        ObserveProject(_session.SelectedProject);
    }

    /// <summary>Gets the observable column widths through which the page remembers its pixel list width.</summary>
    public LayoutColumnWidthsViewModel LayoutColumnWidths => _layout.ColumnWidths;

    public LocomotiveManagementViewModel Management { get; }

    /// <summary>Read-only usage projection shared with the existing Messages area.</summary>
    public LocomotiveTrainUsageViewModel Usage { get; }

    /// <summary>Shows the current selection's uses without altering Delete or model commands.</summary>
    public IAsyncRelayCommand ShowUsageCommand => Usage.ShowUsageCommand;

    public ProjectViewModel? SelectedProject => _session.SelectedProject;

    [ObservableProperty]
    public partial LocomotiveViewModel? SelectedLocomotive { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FilteredLocomotiveLibrary))]
    public partial string LocomotiveSearchText { get; set; } = string.Empty;

    // Keep ItemsSource identity on a rename so WinUI does not clear the two-way selection.
    public IReadOnlyList<LocomotiveViewModel> FilteredLocomotiveLibrary
    {
        get
        {
            var search = LocomotiveSearchText.Trim();
            var matches = SelectedProject?.Locomotives
                .Where(locomotive => locomotive.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                    || VehicleShortId.Matches(locomotive.Model.Id, search)).ToList() ?? [];
            if (!_filteredLocomotiveLibrary.SequenceEqual(matches))
                _filteredLocomotiveLibrary = matches;
            return _filteredLocomotiveLibrary;
        }
    }

    public bool IsLocomotivesListExpanded
    {
        get => _isLocomotivesListExpanded;
        set
        {
            if (SetProperty(ref _isLocomotivesListExpanded, value))
                _layout.Persist(layout => layout.LocomotivesPage.IsListExpanded = value);
        }
    }

    public bool IsLocomotivesPropertiesExpanded
    {
        get => _isLocomotivesPropertiesExpanded;
        set
        {
            if (SetProperty(ref _isLocomotivesPropertiesExpanded, value))
                _layout.Persist(layout => layout.LocomotivesPage.IsPropertiesExpanded = value);
        }
    }

    private void SaveChanges(string operation) => _session.SaveSolutionInternalAsync()
        .Observe(ex => LogSaveFailed(_logger, operation, ex));

    partial void OnSelectedLocomotiveChanged(LocomotiveViewModel? oldValue, LocomotiveViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnLocomotivePropertyChanged;
        }
        if (newValue is not null && !_disposed)
        {
            AttachLocomotivePhotoCommand(newValue);
            newValue.PropertyChanged += OnLocomotivePropertyChanged;
        }
        NotifyDeleteStateChanged();
        Usage.SetTarget(SelectedProject?.Model, newValue?.Model.Id);
        RefreshManagement();
    }

    partial void OnLocomotiveSearchTextChanged(string value)
    {
        _ = value;
        RefreshManagement();
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ISolutionSession.SelectedProject))
        {
            ObserveProject(_session.SelectedProject);
            OnPropertyChanged(nameof(SelectedProject));
        }
    }

    private void OnSolutionReplacing(object? sender, EventArgs e) => SelectedLocomotive = null;

    private void ObserveProject(ProjectViewModel? project)
    {
        if (_observedProject is not null)
            _observedProject.Locomotives.CollectionChanged -= OnLocomotivesChanged;
        SelectedLocomotive = null;
        _observedProject = project;
        if (project is not null)
            project.Locomotives.CollectionChanged += OnLocomotivesChanged;
        OnPropertyChanged(nameof(FilteredLocomotiveLibrary));
        RefreshManagement();
    }

    private void OnLocomotivesChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (SelectedLocomotive is { } locomotive && !(_observedProject?.Locomotives.Contains(locomotive) ?? false))
            SelectedLocomotive = null;
        OnPropertyChanged(nameof(FilteredLocomotiveLibrary));
    }

    private void OnLocomotivePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LocomotiveViewModel.Name))
            OnPropertyChanged(nameof(FilteredLocomotiveLibrary));
        if (e.PropertyName is nameof(LocomotiveViewModel.Name) or nameof(LocomotiveViewModel.DigitalAddress))
            RefreshManagement();

        // Whether the runtime controls the locomotive depends on its address.
        if (e.PropertyName == nameof(LocomotiveViewModel.DigitalAddress))
            NotifyDeleteStateChanged();
    }

    private void RefreshManagement() => Management.SetContext(_disposed ? null : SelectedProject?.Model, SelectedLocomotive?.Model);

    public PhotoAssignmentTarget AssignUploadedPhoto(string photoPath)
    {
        if (_disposed || string.IsNullOrWhiteSpace(photoPath) || SelectedLocomotive is null)
            return PhotoAssignmentTarget.None;
        SelectedLocomotive.PhotoPath = photoPath;
        return PhotoAssignmentTarget.Locomotive;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Usage.Dispose();
        _session.PropertyChanged -= OnSessionPropertyChanged;
        _session.SolutionReplacing -= OnSolutionReplacing;
        _control.Changed -= OnLocomotiveControlChanged;
        // Shutdown may continue off the UI thread: release subscriptions without changing bound state.
        if (_observedProject is not null)
            _observedProject.Locomotives.CollectionChanged -= OnLocomotivesChanged;
        _observedProject = null;
        if (SelectedLocomotive is { } locomotive)
        {
            locomotive.PropertyChanged -= OnLocomotivePropertyChanged;
        }
        GC.SuppressFinalize(this);
    }

    private void AttachLocomotivePhotoCommand(LocomotiveViewModel? locomotive)
    {
        if (locomotive is null || locomotive.BrowsePhotoCommand is not null) return;
        locomotive.BrowsePhotoCommand = new AsyncRelayCommand(() => BrowseLocomotivePhotoAsync(locomotive));
        locomotive.DeletePhotoCommand = new RelayCommand(() => DeleteLocomotivePhoto(locomotive));
        locomotive.ShowInExplorerCommand = new RelayCommand(() => ShowLocomotivePhotoInExplorer(locomotive));
    }

    private async Task BrowseLocomotivePhotoAsync(LocomotiveViewModel locomotive)
    {
        var solution = _session.Solution;
        var project = SelectedProject?.Model;
        var photoPath = await _photos.PickPhotoAsync().ConfigureAwait(true);
        if (string.IsNullOrEmpty(photoPath)) return;
        if (_disposed || project is null || !ReferenceEquals(_session.Solution, solution) || !solution.Projects.Contains(project)) return;

        var saved = await _photos.StorePhotoAsync(photoPath, "locomotives", locomotive.Model.Id).ConfigureAwait(true);
        if (_disposed || saved is null || !ReferenceEquals(_session.Solution, solution) || !solution.Projects.Contains(project)) return;

        if (locomotive.PhotoPath == saved)
            locomotive.InvalidatePhotoBinding();
        else
            locomotive.PhotoPath = saved;

        SaveChanges("Save vehicle photo");
        LogPhotoSaved(_logger, locomotive.Name);
    }

    private void DeleteLocomotivePhoto(LocomotiveViewModel locomotive)
    {
        locomotive.PhotoPath = null;
        LogPhotoDeleted(_logger, locomotive.Name);
    }

    private void ShowLocomotivePhotoInExplorer(LocomotiveViewModel locomotive)
    {
        if (string.IsNullOrWhiteSpace(locomotive.PhotoPath)) return;
        var fullPath = _photos.GetPhotoFullPath(locomotive.PhotoPath);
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

    #region Locomotive Commands
    [RelayCommand]
    private void AddLocomotive()
    {
        if (SelectedProject?.Model == null)
        {
            LogNoProject(_logger);
            return;
        }

        var project = SelectedProject;
        var locomotive = new Locomotive
        {
            Name = $"Locomotive {project.Model.Locomotives.Count + 1}"
        };
        var locoVm = new LocomotiveViewModel(locomotive);

        // One history step adds model and wrapper and saves once.
        SolutionHistoryEdits.Add(_session, $"Add locomotive {locomotive.Name}", project.Model,
            project.Model.Locomotives, project.Locomotives, locomotive, locoVm,
            SolutionHistoryEdits.RefreshConsists(project, locomotive.Id),
            RemovalGuard(project.Model, locomotive), ex => LogSaveFailed(_logger, "Save rolling stock", ex));
        SelectedLocomotive = locoVm;
        AttachLocomotivePhotoCommand(SelectedLocomotive);

        LogLocomotiveAdded(_logger, locomotive.Name);
    }

    [RelayCommand(CanExecute = nameof(CanDeleteLocomotive))]
    private void DeleteLocomotive()
    {
        // Snapshot: Copy references before collection changes trigger PropertyChanged
        var selectedLoco = SelectedLocomotive;
        var selectedProject = SelectedProject;

        if (selectedLoco?.Model == null || selectedProject?.Model == null)
        {
            return;
        }

        // A controlled locomotive must stay, also at speed 0 and when the command is invoked without CanExecute.
        if (_control.IsControlled(selectedProject.Model.Id, selectedLoco.Model))
        {
            LogLocomotiveDeleteBlocked(_logger, selectedLoco.Name);
            return;
        }

        var locomotiveName = selectedLoco.Name;
        var locoModel = selectedLoco.Model;

        // One history step removes wrapper and model and saves once. Trains keep their reference by Id, so undo
        // restores the consist rows together with the locomotive.
        // Nothing was removed (guard veto, locomotive or wrapper no longer in its list): keep the selection, report no deletion.
        if (!SolutionHistoryEdits.Remove(_session, $"Delete locomotive {locomotiveName}", selectedProject.Model,
            selectedProject.Model.Locomotives, selectedProject.Locomotives, locoModel, selectedLoco,
            SolutionHistoryEdits.RefreshConsists(selectedProject, locoModel.Id),
            RemovalGuard(selectedProject.Model, locoModel), ex => LogSaveFailed(_logger, "Save rolling stock", ex)))
        {
            LogLocomotiveDeleteBlocked(_logger, locomotiveName);
            return;
        }

        // Clear selection only if it's still the same object
        if (ReferenceEquals(SelectedLocomotive, selectedLoco))
        {
            SelectedLocomotive = null;
        }

        LogLocomotiveDeleted(_logger, locomotiveName);
    }

    // Undo of an add and redo of a delete remove the locomotive too: a controlled locomotive stays also then, and the
    // step stays in the history until the runtime lets go of it.
    private Func<string?> RemovalGuard(Project project, Locomotive locomotive) => () =>
        _control.IsControlled(project.Id, locomotive)
            ? $"Stop controlling locomotive {locomotive.Name} before Undo or Redo removes it."
            : null;

    /// <summary>
    /// Gets why the selected locomotive cannot be deleted, or <see langword="null"/> when it can: a locomotive that
    /// its project's runtime controls stays, at any speed.
    /// </summary>
    public string? DeleteLocomotiveBlockedReason =>
        IsDeleteLocomotiveBlocked ? "Stop controlling this locomotive before you delete it." : null;

    /// <summary>Gets whether the selected locomotive is controlled by its runtime and therefore cannot be deleted.</summary>
    public bool IsDeleteLocomotiveBlocked => IsSelectedLocomotiveControlled();

    private bool CanDeleteLocomotive() => SelectedLocomotive != null && !IsSelectedLocomotiveControlled();

    private bool IsSelectedLocomotiveControlled() =>
        SelectedLocomotive?.Model is { } locomotive && SelectedProject?.Model is { } project
        && _control.IsControlled(project.Id, locomotive);

    private void OnLocomotiveControlChanged(object? sender, EventArgs e) => NotifyDeleteStateChanged();

    private void NotifyDeleteStateChanged()
    {
        DeleteLocomotiveCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsDeleteLocomotiveBlocked));
        OnPropertyChanged(nameof(DeleteLocomotiveBlockedReason));
    }
    #endregion

    [LoggerMessage(Level = LogLevel.Warning, Message = "Cannot add locomotive: No project selected")]
    private static partial void LogNoProject(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Added new locomotive: {Name}")]
    private static partial void LogLocomotiveAdded(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Locomotive {Name} was not deleted because its runtime controls it")]
    private static partial void LogLocomotiveDeleteBlocked(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Deleted locomotive: {Name}")]
    private static partial void LogLocomotiveDeleted(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo saved for locomotive: {Name}")]
    private static partial void LogPhotoSaved(ILogger logger, string name);

    [LoggerMessage(Level = LogLevel.Information, Message = "Photo deleted for locomotive: {Name}")]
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
