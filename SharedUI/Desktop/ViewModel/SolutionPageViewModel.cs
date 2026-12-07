// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Domain;

using Interface;

using Microsoft.Extensions.Logging;

using Moba.SharedUI.Desktop.Service;

using System.ComponentModel;
using Moba.SharedUI.ViewModel;

/// <summary>
/// Owns the Solution page: adding and deleting projects and the persisted expansion of the project list and the
/// properties panel. The session stays the owner of the solution and of the project and journey selection.
/// </summary>
public sealed partial class SolutionPageViewModel : ObservableObject, IDisposable
{
    private readonly ISolutionSession _session;
    private readonly IDialogService _dialogService;
    private readonly LayoutPersistenceService _layout;
    private readonly ILogger<SolutionPageViewModel> _logger;
    private readonly IAutomationTestbenchRunGuard? _runGuard;
    private bool _isProjectListExpanded;
    private bool _isProjectPropertiesExpanded;
    private string? _transitionErrorMessage;
    private bool _disposed;

    /// <summary>Creates the Solution page state.</summary>
    /// <param name="session">Owns the solution, its persistence and the project and journey selection.</param>
    /// <param name="dialogService">Asks before a project is deleted.</param>
    /// <param name="layout">Persists the project list and properties panel expansion.</param>
    /// <param name="logger">Logs a backup that could not be written before a deletion.</param>
    /// <param name="runGuard">Optional isolated automation testbench run guard awaited before project transitions.</param>
    public SolutionPageViewModel(
        ISolutionSession session,
        IDialogService dialogService,
        LayoutPersistenceService layout,
        ILogger<SolutionPageViewModel> logger,
        IAutomationTestbenchRunGuard? runGuard = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(logger);
        _session = session;
        _dialogService = dialogService;
        _layout = layout;
        _logger = logger;
        _runGuard = runGuard;
        _isProjectListExpanded = layout.Layout.SolutionPage.IsProjectListExpanded;
        _isProjectPropertiesExpanded = layout.Layout.SolutionPage.IsPropertiesExpanded;
        _session.PropertyChanged += OnSessionPropertyChanged;
    }

    /// <summary>Gets the view model of the loaded solution whose projects the page lists.</summary>
    public SolutionViewModel? SolutionViewModel => _session.SolutionViewModel;

    /// <summary>Gets the recoverable error message when an isolated testbench drain blocks a project transition.</summary>
    public string? TransitionErrorMessage
    {
        get => _transitionErrorMessage;
        private set
        {
            if (SetProperty(ref _transitionErrorMessage, value))
            {
                OnPropertyChanged(nameof(HasTransitionError));
            }
        }
    }

    /// <summary>Gets whether a guarded project transition failed to drain the testbench.</summary>
    public bool HasTransitionError => !string.IsNullOrWhiteSpace(TransitionErrorMessage);

    /// <summary>Gets or sets the selected project synchronously when no testbench drain is required.</summary>
    public ProjectViewModel? SelectedProject
    {
        get => _session.SelectedProject;
        set
        {
            if (ReferenceEquals(_session.SelectedProject, value))
            {
                return;
            }

            if (_runGuard is { RequiresDrainBeforeTransition: true })
            {
                throw new InvalidOperationException(
                    "SelectedProject cannot be changed synchronously while an isolated automation testbench run requires drainage. Use SelectProjectCommand instead.");
            }

            _session.SelectedProject = value;
        }
    }

    /// <summary>Awaits any required isolated testbench drainage and commits <paramref name="project"/> as selected.</summary>
    [RelayCommand]
    public async Task<bool> SelectProjectAsync(ProjectViewModel? project, CancellationToken cancellationToken = default)
    {
        if (ReferenceEquals(_session.SelectedProject, project))
        {
            return true;
        }

        TransitionErrorMessage = null;
        using var transition = _runGuard is not null && _session is not Desktop.Service.SolutionSession { HasRunGuard: true }
            ? await _runGuard.BeginTransitionAsync(cancellationToken).ConfigureAwait(true)
            : null;
        if (transition is { ControlResult.Accepted: false })
        {
            TransitionErrorMessage = transition.ControlResult.ControlErrorMessage ?? "Isolated testbench drain failed.";
            return false;
        }

        var committed = await _session.SelectProjectAsync(project, cancellationToken).ConfigureAwait(true);
        if (!committed && _runGuard?.LastDrainFailure is { } failure)
        {
            TransitionErrorMessage = failure.ControlErrorMessage ?? "Isolated testbench drain failed.";
        }

        return committed;
    }

    [RelayCommand]
    private void DismissTransitionError() => TransitionErrorMessage = null;

    public bool IsProjectListExpanded
    {
        get => _isProjectListExpanded;
        set
        {
            if (SetProperty(ref _isProjectListExpanded, value))
                _layout.Persist(layout => layout.SolutionPage.IsProjectListExpanded = value);
        }
    }

    public bool IsProjectPropertiesExpanded
    {
        get => _isProjectPropertiesExpanded;
        set
        {
            if (SetProperty(ref _isProjectPropertiesExpanded, value))
                _layout.Persist(layout => layout.SolutionPage.IsPropertiesExpanded = value);
        }
    }

    /// <summary>Creates a new empty project in the current solution after draining any active testbench run.</summary>
    [RelayCommand]
    private async Task AddProjectAsync()
    {
        TransitionErrorMessage = null;
        using var transition = _runGuard is not null
            ? await _runGuard.BeginTransitionAsync().ConfigureAwait(true)
            : null;
        if (transition is { ControlResult.Accepted: false })
        {
            TransitionErrorMessage = transition.ControlResult.ControlErrorMessage ?? "Isolated testbench drain failed.";
            return;
        }

        _session.AddProject(new Project { Name = "New Project" });
    }

    [RelayCommand(CanExecute = nameof(CanDeleteProject))]
    private async Task DeleteProjectAsync()
    {
        var deletedProject = SelectedProject;
        if (deletedProject is null) return;

        // Show confirmation dialog; a connected runtime stops its trains when the project goes away.
        var stopsTrains = _session.GetConnectedProjectNames([deletedProject.Model.Id]).Count > 0;
        var confirmed = await _dialogService.ShowConfirmationAsync(
            title: "Delete Project",
            message: stopsTrains
                ? "Do you really want to delete the project? Its runtime is connected to a Z21; "
                    + "all its locomotives are set to speed 0 first."
                : "Do you really want to delete the project?",
            confirmButtonText: "Yes",
            cancelButtonText: "No",
            isCancelDefault: true).ConfigureAwait(true);

        if (!confirmed) return;

        TransitionErrorMessage = null;
        using var transition = _runGuard is not null
            ? await _runGuard.BeginTransitionAsync().ConfigureAwait(true)
            : null;
        if (transition is { ControlResult.Accepted: false })
        {
            TransitionErrorMessage = transition.ControlResult.ControlErrorMessage ?? "Isolated testbench drain failed.";
            return;
        }

        // Clear the detail selections first so no page shows stale data from the deleted project.
        // If selection clearing itself rejects the transition, keep Backup/SelectedJourney/Projects intact.
        if (!await _session.SelectProjectAsync(null).ConfigureAwait(true))
        {
            TransitionErrorMessage = _runGuard?.LastDrainFailure?.ControlErrorMessage ?? "Project deletion blocked because isolated testbench drain failed.";
            return;
        }

        BackUpSolutionFile();
        _session.SelectedJourney = null;

        // Removes the project and selects the first remaining one.
        _session.RemoveProject(deletedProject);

        DeleteProjectCommand.NotifyCanExecuteChanged();
    }

    private bool CanDeleteProject() => SelectedProject != null;

    /// <summary>Copies the solution file next to itself before a deletion; a failed copy does not stop the deletion.</summary>
    private void BackUpSolutionFile()
    {
        var solutionPath = _session.CurrentSolutionPath;
        if (string.IsNullOrEmpty(solutionPath) || !File.Exists(solutionPath))
        {
            return;
        }

        try
        {
            var dir = Path.GetDirectoryName(solutionPath);
            var fileName = Path.GetFileNameWithoutExtension(solutionPath);
            var ext = Path.GetExtension(solutionPath);
            var backupPath = Path.Combine(dir ?? string.Empty, $"{fileName}.backup{ext}");
            File.Copy(solutionPath, backupPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException)
        {
            // The user confirmed the deletion; it proceeds without the backup.
            LogBackupFailed(_logger, ex);
        }
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ISolutionSession.SelectedProject):
                OnPropertyChanged(nameof(SelectedProject));
                DeleteProjectCommand.NotifyCanExecuteChanged();
                break;
            case nameof(ISolutionSession.SolutionViewModel):
                OnPropertyChanged(nameof(SolutionViewModel));
                break;
        }
    }

    /// <summary>Stops following the session once shutdown is confirmed.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _session.PropertyChanged -= OnSessionPropertyChanged;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Failed to create backup before project deletion")]
    private static partial void LogBackupFailed(ILogger logger, Exception exception);
}
