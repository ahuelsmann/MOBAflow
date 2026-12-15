// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.View;

using Common.Extension;

using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

using Windows.ApplicationModel.DataTransfer;
using Windows.System;

using SharedUI.ViewModel;
using SharedUI.Desktop.ViewModel;
using SharedUI.Desktop.Service;

/// <summary>
/// Solution page displaying projects list, the Z21 finder and the properties panel.
/// Project creation, deletion and the panel expansion live in <see cref="SolutionPageViewModel"/>.
/// </summary>
internal sealed partial class SolutionPage
{
    private const string Z21DragKey = "Z21";

    public SolutionPageViewModel ViewModel { get; }

    public Z21AssignmentViewModel Z21Assignment { get; }

    private readonly LayoutPersistenceService _layout;
    private readonly ILogger<SolutionPage> _logger;
    private bool _isSyncingProjectSelection;

    private GridLength _projectsExpandedWidth = new(1, GridUnitType.Star);
    private GridLength _z21FinderExpandedWidth = new(1, GridUnitType.Star);
    private GridLength _propertiesExpandedWidth = new(2.2, GridUnitType.Star);

    public SolutionPage(
        SolutionPageViewModel viewModel,
        Z21AssignmentViewModel z21Assignment,
        LayoutPersistenceService layout,
        ILogger<SolutionPage> logger)
    {
        ViewModel = viewModel;
        Z21Assignment = z21Assignment;
        _layout = layout;
        _logger = logger;
        InitializeComponent();

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        Z21Assignment.PropertyChanged -= Z21Assignment_PropertyChanged;
        Z21Assignment.PropertyChanged += Z21Assignment_PropertyChanged;
        RestoreLayout();
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        HandlePageUnloadedAsync().Observe(ex => _logger.LogWarning(ex, "Persist layout on unload failed"));
    }

    private async Task HandlePageUnloadedAsync()
    {
        try
        {
            ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            Z21Assignment.PropertyChanged -= Z21Assignment_PropertyChanged;
            SaveLayout();
            await _layout.SaveAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Persist layout on unload failed");
        }
    }

    private void ProjectsListView_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _ = sender;
        if (_isSyncingProjectSelection)
        {
            return;
        }

        if (e.AddedItems.FirstOrDefault() is ProjectViewModel targetProject
            && !ReferenceEquals(targetProject, ViewModel.SelectedProject))
        {
            _isSyncingProjectSelection = true;
            try
            {
                ProjectsListView.SelectedItem = ViewModel.SelectedProject;
            }
            finally
            {
                _isSyncingProjectSelection = false;
            }

            SelectProjectAfterDrainAsync(targetProject).Observe(ex => LogGuardedProjectSelectionFailed(_logger, ex));
        }
    }

    private async Task SelectProjectAfterDrainAsync(ProjectViewModel targetProject)
    {
        await ViewModel.SelectProjectCommand.ExecuteAsync(targetProject).ConfigureAwait(true);
        _isSyncingProjectSelection = true;
        try
        {
            ProjectsListView.SelectedItem = ViewModel.SelectedProject;
        }
        finally
        {
            _isSyncingProjectSelection = false;
        }
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.IsProjectListExpanded))
        {
            ApplyColumnState(ViewModel.IsProjectListExpanded, ColProjects, ref _projectsExpandedWidth);
        }
        else if (e.PropertyName == nameof(ViewModel.IsProjectPropertiesExpanded))
        {
            ApplyColumnState(ViewModel.IsProjectPropertiesExpanded, ColProperties, ref _propertiesExpandedWidth);
        }
    }

    private void Z21Assignment_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Z21Assignment.IsFinderExpanded))
        {
            ApplyColumnState(Z21Assignment.IsFinderExpanded, ColZ21Finder, ref _z21FinderExpandedWidth);
        }
    }

    private void Z21ListView_DragItemsStarting(object sender, DragItemsStartingEventArgs e)
    {
        // A running search rebuilds the list; only current entries can be dragged.
        if (Z21Assignment.IsSearching || e.Items.FirstOrDefault() is not Z21AssignmentCandidate z21)
        {
            e.Cancel = true;
            return;
        }

        e.Data.Properties.Add(Z21DragKey, z21);
        e.Data.RequestedOperation = DataPackageOperation.Link;
        e.Data.SetText(z21.Title);
    }

    private void Z21ListView_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement { DataContext: Z21AssignmentCandidate z21 })
        {
            Z21Assignment.AssignToSelectedProjectCommand.Execute(z21);
        }
    }

    private void Z21ListView_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        // Enter assigns the focused Z21 like a double-click, so the finder works without a mouse. The focused row
        // counts, not the selection: arrow keys with Ctrl move the focus without selecting.
        if (e.Key == VirtualKey.Enter
            && sender is ListView listView
            && FindRow(e.OriginalSource as DependencyObject, listView) is { } row
            && listView.ItemFromContainer(row) is Z21AssignmentCandidate z21)
        {
            listView.SelectedItem = z21;
            Z21Assignment.AssignToSelectedProjectCommand.Execute(z21);
            e.Handled = true;
        }
    }

    private static ListViewItem? FindRow(DependencyObject? element, ListView listView)
    {
        while (element is not null && !ReferenceEquals(element, listView))
        {
            if (element is ListViewItem row)
            {
                return row;
            }

            element = VisualTreeHelper.GetParent(element);
        }

        return null;
    }

    private void ProjectCard_DragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.None;
        if (!e.DataView.Properties.TryGetValue(Z21DragKey, out var value) || value is not Z21AssignmentCandidate z21)
        {
            return;
        }

        // The card owns the project context; OriginalSource can be a ListView template visual.
        var project = ProjectAt(sender);
        var canAssign = project is not null && Z21Assignment.CanAssignToProject(z21, project);
        e.AcceptedOperation = canAssign ? DataPackageOperation.Link : DataPackageOperation.None;
        e.DragUIOverride.Caption = (project, canAssign) switch
        {
            (null, _) => "Drop on a project",
            (_, false) => "Another project uses this Z21",
            _ => $"Assign to {project.Name}"
        };
        e.DragUIOverride.IsCaptionVisible = true;
        e.DragUIOverride.IsContentVisible = true;
        e.DragUIOverride.IsGlyphVisible = true;
    }

    private void ProjectCard_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.AcceptedOperation = DataPackageOperation.None;
        if (e.DataView.Properties.TryGetValue(Z21DragKey, out var value)
            && value is Z21AssignmentCandidate z21
            && ProjectAt(sender) is { } project
            && Z21Assignment.AssignToProject(z21, project))
        {
            e.AcceptedOperation = DataPackageOperation.Link;
        }
    }

    private static ProjectViewModel? ProjectAt(object source) =>
        source is FrameworkElement { DataContext: ProjectViewModel project } ? project : null;

    private void RestoreLayout()
    {
        var layout = _layout.Layout.SolutionPage;

        _projectsExpandedWidth = ToStarGridLength(layout.ProjectListColumnStarValue, _projectsExpandedWidth);
        _z21FinderExpandedWidth = ToStarGridLength(layout.Z21FinderColumnStarValue, _z21FinderExpandedWidth);
        _propertiesExpandedWidth = ToStarGridLength(layout.PropertiesColumnStarValue, _propertiesExpandedWidth);

        RestoreColumnState(layout.IsProjectListExpanded, ColProjects, _projectsExpandedWidth);
        RestoreColumnState(layout.IsZ21FinderExpanded, ColZ21Finder, _z21FinderExpandedWidth);
        RestoreColumnState(layout.IsPropertiesExpanded, ColProperties, _propertiesExpandedWidth);

        if (ViewModel.IsProjectListExpanded != layout.IsProjectListExpanded)
        {
            ViewModel.IsProjectListExpanded = layout.IsProjectListExpanded;
        }
        if (ViewModel.IsProjectPropertiesExpanded != layout.IsPropertiesExpanded)
        {
            ViewModel.IsProjectPropertiesExpanded = layout.IsPropertiesExpanded;
        }
        if (Z21Assignment.IsFinderExpanded != layout.IsZ21FinderExpanded)
        {
            Z21Assignment.IsFinderExpanded = layout.IsZ21FinderExpanded;
        }
    }

    private void SaveLayout()
    {
        var layout = _layout.Layout.SolutionPage;

        layout.IsProjectListExpanded = ViewModel.IsProjectListExpanded;
        layout.IsPropertiesExpanded = ViewModel.IsProjectPropertiesExpanded;
        layout.IsZ21FinderExpanded = Z21Assignment.IsFinderExpanded;
        layout.Z21FinderColumnStarValue = GetCurrentStarValue(ColZ21Finder, _z21FinderExpandedWidth);
        layout.ProjectListColumnStarValue = GetCurrentStarValue(ColProjects, _projectsExpandedWidth);
        layout.PropertiesColumnStarValue = GetCurrentStarValue(ColProperties, _propertiesExpandedWidth);
    }

    private static void ApplyColumnState(bool isExpanded, ColumnDefinition column, ref GridLength rememberedWidth)
    {
        if (!isExpanded)
        {
            if (!column.Width.IsAuto)
            {
                rememberedWidth = column.Width;
            }

            column.Width = GridLength.Auto;
        }
        else
        {
            column.Width = rememberedWidth;
        }
    }

    private static GridLength ToStarGridLength(double starValue, GridLength fallback)
    {
        return starValue > 0
            ? new GridLength(starValue, GridUnitType.Star)
            : fallback;
    }

    private static void RestoreColumnState(bool isExpanded, ColumnDefinition column, GridLength rememberedWidth)
    {
        column.Width = isExpanded ? rememberedWidth : GridLength.Auto;
    }

    private static double GetCurrentStarValue(ColumnDefinition column, GridLength fallback)
    {
        if (column.Width.IsStar)
        {
            return column.Width.Value;
        }

        return fallback.IsStar ? fallback.Value : 1;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Guarded project selection failed")]
    private static partial void LogGuardedProjectSelectionFailed(ILogger logger, Exception exception);
}
