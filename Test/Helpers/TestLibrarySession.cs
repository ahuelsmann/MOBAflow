// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Helpers;

using Moba.Domain;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Moba.SharedUI.ViewModel;

using System.ComponentModel;

/// <summary>
/// A minimal session over one prepared project wrapper for the workflow library and Event Manager tests: it counts
/// saves, owns a real history and does not track changes (tests that need tracking use the real session).
/// </summary>
internal sealed partial class TestLibrarySession : ISolutionSession
{
    private ProjectViewModel? _selectedProject;
    private JourneyViewModel? _selectedJourney;

    public TestLibrarySession(ProjectViewModel selectedProject, JourneyViewModel? selectedJourney = null)
    {
        _selectedProject = selectedProject;
        _selectedJourney = selectedJourney;
        Solution = new Solution { Projects = [selectedProject.Model] };
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? SolutionSaving
    {
        add { /* never raised by this fake */ }
        remove { /* never raised by this fake */ }
    }

    public event EventHandler? SolutionLoaded
    {
        add { /* never raised by this fake */ }
        remove { /* never raised by this fake */ }
    }

    public event EventHandler? SolutionReplacing
    {
        add { /* never raised by this fake */ }
        remove { /* never raised by this fake */ }
    }

    public event PropertyChangedEventHandler? ModelChanged
    {
        add { /* never raised by this fake */ }
        remove { /* never raised by this fake */ }
    }

    public ProjectViewModel? SelectedProject
    {
        get => _selectedProject;
        set
        {
            _selectedProject = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedProject)));
        }
    }

    public JourneyViewModel? SelectedJourney
    {
        get => _selectedJourney;
        set
        {
            _selectedJourney = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SelectedJourney)));
        }
    }

    public SolutionViewModel? SolutionViewModel => null;
    public SolutionSaveState SolutionSaveState => SolutionSaveState.Saved;
    public string SolutionSaveStatusText => "Saved";
    public Solution Solution { get; }
    public ISolutionHistoryService History { get; } = new SolutionHistoryService();
    public string? CurrentSolutionPath { get; set; }
    public bool HasUnsavedChanges => false;
    public bool HasSolution => true;
    public bool CanSave => true;
    public bool IsAutoSaveSuppressed => false;
    public int SaveCount { get; private set; }
    public TaskCompletionSource Saved { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int ProjectEditedCount { get; private set; }

    public void NotifyProjectEdited(Project project) => ProjectEditedCount++;

    public Task SaveSolutionInternalAsync()
    {
        SaveCount++;
        Saved.TrySetResult();
        return Task.CompletedTask;
    }

    public Task<bool> SaveAsync(bool allowPathSelection) => Task.FromResult(true);
    public Task<bool> SelectProjectAsync(ProjectViewModel? project, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        SelectedProject = project;
        return Task.FromResult(true);
    }
    public Task NewSolutionAsync() => Task.CompletedTask;
    public Task LoadSolutionAsync() => Task.CompletedTask;
    public Task LoadSolutionFromPathAsync(string filePath) => Task.CompletedTask;
    public ProjectViewModel AddProject(Project project) => throw new NotSupportedException();
    public Task StartRuntimesAsync() => Task.CompletedTask;
    public IReadOnlyList<string> GetConnectedProjectNames(IReadOnlyCollection<Guid>? projectIds = null) => [];
    public Task ReleaseRuntimesAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public void RemoveProject(ProjectViewModel project) => throw new NotSupportedException();
    public void TrackChanges(INotifyPropertyChanged source) { /* not tracked in this fake */ }
    public void UntrackChanges(INotifyPropertyChanged source) { /* not tracked in this fake */ }
    public IDisposable SuppressAutoSave() => throw new NotSupportedException();
    public void BeginShutdown() { /* nothing to stop */ }
    public Task DrainPendingSaveAsync() => Task.CompletedTask;
}
