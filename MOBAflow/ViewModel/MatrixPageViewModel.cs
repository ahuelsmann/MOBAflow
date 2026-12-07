// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.ViewModel;

using Common.Extension;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Controls.Matrix;

using Domain;

using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;

using SharedUI.Interface;

using System.Collections.ObjectModel;
using System.ComponentModel;

using Windows.UI;

public sealed partial class MatrixPageViewModel : ObservableObject, IDisposable
{
    private readonly ISolutionSession solutionSession;
    private readonly IDialogService dialogService;
    private readonly ILogger<MatrixPageViewModel> logger;
    private readonly Dictionary<Guid, MatrixImage> modelsById = [];
    private readonly Dictionary<Guid, MatrixSnapshot> snapshotsById = [];
    private SolidColorBrush? selectedColorBrush;
    private uint selectedColorArgb = ToArgb(Colors.Red);
    private bool isLoading;
    private bool isDisposed;
    private int activeEditScopeCount;
    private Project? pendingModifiedProject;

    [ObservableProperty]
    private Color selectedColor = Colors.Red;

    public SolidColorBrush SelectedColorBrush
    {
        get => selectedColorBrush ??= new SolidColorBrush(SelectedColor);
        private set
        {
            if (SetProperty(ref selectedColorBrush, value))
            {
                selectedColorArgb = ToArgb(value.Color);
            }
        }
    }

    public ObservableCollection<ViewModel5x5> Matrices { get; } = [];

    public MatrixPageViewModel(ISolutionSession solutionSession, IDialogService dialogService, ILogger<MatrixPageViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(solutionSession);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(logger);
        this.solutionSession = solutionSession;
        this.dialogService = dialogService;
        this.logger = logger;
        this.solutionSession.SolutionLoaded += OnSolutionLoaded;
        this.solutionSession.PropertyChanged += OnSolutionSessionPropertyChanged;
        this.solutionSession.History.StepApplied += OnHistoryStepApplied;
        LoadFromSelectedProject();
    }

    partial void OnSelectedColorChanged(Color value)
    {
        selectedColorArgb = ToArgb(value);
        selectedColorBrush = null;
        OnPropertyChanged(nameof(SelectedColorBrush));
        foreach (var matrix in Matrices)
        {
            matrix.SelectedColorArgb = selectedColorArgb;
        }
    }

    [RelayCommand]
    private void AddMatrix()
    {
        var project = solutionSession.SelectedProject?.Model;
        if (project == null)
        {
            return;
        }

        project.Matrices ??= [];
        var model = new MatrixImage { Name = "New Matrix" };
        var index = project.Matrices.Count;
        var matrix = CreateMatrixViewModel(model);

        void InsertModel()
        {
            project.Matrices ??= [];
            if (!project.Matrices.Contains(model))
            {
                project.Matrices.Insert(Math.Min(index, project.Matrices.Count), model);
            }
        }

        void DeleteModel() => project.Matrices?.Remove(model);

        using (var scope = solutionSession.History.BeginScope($"Add matrix {model.Name}"))
        {
            solutionSession.History.Record(
                $"Add matrix {model.Name}",
                DeleteModel,
                InsertModel,
                canApply: () => solutionSession.Solution.Projects.Contains(project),
                owner: project);
            InsertModel();
            scope.Complete();
        }

        modelsById[model.Id] = model;
        snapshotsById[model.Id] = CaptureSnapshot(model);
        Matrices.Add(matrix);
        NotifyProjectModified(project);
    }

    [RelayCommand]
    private async Task DeleteMatrixAsync(ViewModel5x5? matrix)
    {
        if (matrix == null)
        {
            return;
        }

        var confirmed = await MatrixDeleteConfirmation.ConfirmAsync(
            dialogService, solutionSession, matrix.Name, () => Matrices.Contains(matrix)).ConfigureAwait(true);
        if (!confirmed)
        {
            return;
        }

        var project = solutionSession.SelectedProject?.Model;
        if (project == null)
        {
            return;
        }

        project.Matrices ??= [];
        if (!modelsById.TryGetValue(matrix.Id, out var model))
        {
            model = project.Matrices.FirstOrDefault(m => m.Id == matrix.Id);
        }

        var modelIndex = model is null ? -1 : project.Matrices.IndexOf(model);

        if (model is not null && modelIndex >= 0)
        {
            void InsertModel()
            {
                project.Matrices ??= [];
                if (!project.Matrices.Contains(model))
                {
                    project.Matrices.Insert(Math.Min(modelIndex, project.Matrices.Count), model);
                }
            }

            void DeleteModel() => project.Matrices?.Remove(model);

            using var scope = solutionSession.History.BeginScope($"Delete matrix {matrix.Name}");
            solutionSession.History.Record(
                $"Delete matrix {matrix.Name}",
                InsertModel,
                DeleteModel,
                canApply: () => solutionSession.Solution.Projects.Contains(project),
                owner: project);
            DeleteModel();
            scope.Complete();
        }

        DetachMatrix(matrix);
        Matrices.Remove(matrix);
        modelsById.Remove(matrix.Id);
        snapshotsById.Remove(matrix.Id);
        NotifyProjectModified(project);
    }

    private void OnSolutionLoaded(object? sender, EventArgs e)
    {
        LoadFromSelectedProject();
    }

    private void OnSolutionSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ISolutionSession.SelectedProject))
        {
            LoadFromSelectedProject();
        }
    }

    private void OnHistoryStepApplied(object? sender, HistoryAppliedEventArgs e)
    {
        if (isDisposed)
        {
            return;
        }

        var project = solutionSession.SelectedProject?.Model;
        if (project is null || e.Owners.Count == 0 || e.Owners.Contains(project))
        {
            SyncFromSelectedProject();
        }
    }

    private void LoadFromSelectedProject()
    {
        isLoading = true;
        try
        {
            foreach (var matrix in Matrices)
            {
                DetachMatrix(matrix);
            }

            Matrices.Clear();
            modelsById.Clear();
            snapshotsById.Clear();

            var project = solutionSession.SelectedProject?.Model;
            if (project != null)
            {
                project.Matrices ??= [];
                foreach (var model in project.Matrices)
                {
                    var matrix = CreateMatrixViewModel(model);
                    modelsById[model.Id] = model;
                    snapshotsById[model.Id] = CaptureSnapshot(model);
                    Matrices.Add(matrix);
                }
            }
        }
        finally
        {
            isLoading = false;
        }
    }

    private void SyncFromSelectedProject()
    {
        isLoading = true;
        try
        {
            var project = solutionSession.SelectedProject?.Model;
            if (project is null)
            {
                LoadFromSelectedProject();
                return;
            }

            project.Matrices ??= [];
            var modelIds = project.Matrices.Select(m => m.Id).ToHashSet();

            for (var i = Matrices.Count - 1; i >= 0; i--)
            {
                if (!modelIds.Contains(Matrices[i].Id))
                {
                    DetachMatrix(Matrices[i]);
                    modelsById.Remove(Matrices[i].Id);
                    snapshotsById.Remove(Matrices[i].Id);
                    Matrices.RemoveAt(i);
                }
            }

            for (var index = 0; index < project.Matrices.Count; index++)
            {
                var model = project.Matrices[index];
                model.NormalizeCells();
                var existingIndex = FindMatrixIndex(model.Id);
                ViewModel5x5 matrix;
                if (existingIndex < 0)
                {
                    matrix = CreateMatrixViewModel(model);
                    Matrices.Insert(index, matrix);
                }
                else
                {
                    matrix = Matrices[existingIndex];
                    if (existingIndex != index)
                    {
                        Matrices.Move(existingIndex, index);
                    }

                    matrix.Name = model.Name;
                    for (var cell = 0; cell < MatrixImage.CellCount; cell++)
                    {
                        matrix.SetCellColorArgb(cell, model.Cells[cell]);
                    }
                }

                modelsById[model.Id] = model;
                snapshotsById[model.Id] = CaptureSnapshot(model);
            }
        }
        finally
        {
            isLoading = false;
        }
    }

    private int FindMatrixIndex(Guid id)
    {
        for (var i = 0; i < Matrices.Count; i++)
        {
            if (Matrices[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

    private ViewModel5x5 CreateMatrixViewModel(MatrixImage model)
    {
        var matrix = ViewModel5x5.FromModel(model);
        matrix.SelectedColorArgb = selectedColorArgb;
        AttachMatrix(matrix);
        return matrix;
    }

    private void AttachMatrix(ViewModel5x5 matrix)
    {
        matrix.DeleteCommand = DeleteMatrixCommand;
        matrix.EditScopeFactory = description => new DeferredNotificationScope(
            this,
            solutionSession.History.BeginScope(description));
        matrix.PropertyChanged += OnMatrixPropertyChanged;
    }

    private void DetachMatrix(ViewModel5x5 matrix)
    {
        matrix.PropertyChanged -= OnMatrixPropertyChanged;
        matrix.EditScopeFactory = null;
        matrix.DeleteCommand = null;
    }

    private void OnMatrixPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (isDisposed || isLoading || solutionSession.History.IsApplyingHistory || sender is not ViewModel5x5 matrix)
        {
            return;
        }

        if (e.PropertyName is nameof(ViewModel5x5.SelectedColorBrush)
            or nameof(ViewModel5x5.SelectedColorArgb)
            or nameof(ViewModel5x5.DeleteCommand))
        {
            return;
        }

        var project = solutionSession.SelectedProject?.Model;
        if (project is null
            || !modelsById.TryGetValue(matrix.Id, out var model)
            || !snapshotsById.TryGetValue(matrix.Id, out var snapshot))
        {
            return;
        }

        if (e.PropertyName == nameof(ViewModel5x5.Name))
        {
            var oldName = snapshot.Name;
            var newName = matrix.Name;
            if (string.Equals(oldName, newName, StringComparison.Ordinal))
            {
                return;
            }

            snapshot.Name = newName;
            model.Name = newName;
            solutionSession.History.Record(
                $"Rename matrix {newName}",
                undo: () => model.Name = oldName,
                redo: () => model.Name = newName,
                canApply: () => IsMatrixInSolution(project, model),
                coalesceKey: $"Matrix:{model.Id}:Name",
                owner: project);
            NotifyProjectModified(project);
        }
        else if (ViewModel5x5.TryGetCellIndex(e.PropertyName, out var cellIndex))
        {
            var oldArgb = snapshot.Cells[cellIndex];
            var newArgb = matrix.GetCellColorArgb(cellIndex);
            if (oldArgb == newArgb)
            {
                return;
            }

            snapshot.Cells[cellIndex] = newArgb;
            model.NormalizeCells();
            model.Cells[cellIndex] = newArgb;
            solutionSession.History.Record(
                $"Edit matrix {model.Name}",
                undo: () =>
                {
                    model.NormalizeCells();
                    model.Cells[cellIndex] = oldArgb;
                },
                redo: () =>
                {
                    model.NormalizeCells();
                    model.Cells[cellIndex] = newArgb;
                },
                canApply: () => IsMatrixInSolution(project, model),
                owner: project);
            NotifyProjectModified(project);
        }
    }

    private bool IsMatrixInSolution(Project project, MatrixImage model) =>
        solutionSession.Solution.Projects.Contains(project) && project.Matrices?.Contains(model) == true;

    private void NotifyProjectModified(Project project)
    {
        if (solutionSession.IsAutoSaveSuppressed || solutionSession.History.IsApplyingHistory)
        {
            return;
        }

        if (activeEditScopeCount > 0)
        {
            pendingModifiedProject = project;
            return;
        }

        solutionSession.NotifyProjectEdited(project);
        QueueSaveSolution();
    }

    private void EndEditScope(bool completed)
    {
        if (activeEditScopeCount <= 0)
        {
            return;
        }

        activeEditScopeCount--;
        if (activeEditScopeCount == 0 && pendingModifiedProject is { } project)
        {
            pendingModifiedProject = null;
            if (completed)
            {
                NotifyProjectModified(project);
            }
        }
    }

    private sealed partial class DeferredNotificationScope : ISolutionHistoryScope
    {
        private readonly MatrixPageViewModel _owner;
        private readonly ISolutionHistoryScope _inner;
        private bool _completed;
        private bool _disposed;

        public DeferredNotificationScope(MatrixPageViewModel owner, ISolutionHistoryScope inner)
        {
            _owner = owner;
            _inner = inner;
            _owner.activeEditScopeCount++;
        }

        public void Complete()
        {
            _completed = true;
            _inner.Complete();
        }

        public void Rollback()
        {
            _completed = false;
            _inner.Rollback();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _inner.Dispose();
            }
            finally
            {
                _owner.EndEditScope(_completed);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Auto-save matrix changes failed")]
    private static partial void LogMatrixAutoSaveFailed(ILogger logger, Exception exception);

    private void QueueSaveSolution()
    {
        solutionSession.SaveSolutionInternalAsync().Observe(ex => LogMatrixAutoSaveFailed(logger, ex));
    }

    private static MatrixSnapshot CaptureSnapshot(MatrixImage model)
    {
        model.NormalizeCells();
        return new MatrixSnapshot(model.Name, [.. model.Cells]);
    }

    private static uint ToArgb(Color color) =>
        ((uint)color.A << 24) | ((uint)color.R << 16) | ((uint)color.G << 8) | color.B;

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        isDisposed = true;

        solutionSession.SolutionLoaded -= OnSolutionLoaded;
        solutionSession.PropertyChanged -= OnSolutionSessionPropertyChanged;
        solutionSession.History.StepApplied -= OnHistoryStepApplied;

        foreach (var matrix in Matrices)
        {
            DetachMatrix(matrix);
        }
    }

    private sealed class MatrixSnapshot(string name, uint[] cells)
    {
        public string Name { get; set; } = name;
        public uint[] Cells { get; } = cells;
    }
}
