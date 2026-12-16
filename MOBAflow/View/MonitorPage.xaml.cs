// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.View;

using Common.Extension;

using Controls;

using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

using Moba.SharedUI.Desktop.ViewModel;

using SharedUI.Desktop.Service;

using System.Collections.Specialized;
using System.Runtime.InteropServices;

// ReSharper disable once PartialTypeWithSinglePart
internal sealed partial class MonitorPage
{
    private readonly LayoutPersistenceService _layout;
    private readonly ILogger<MonitorPage> _logger;

    // The column minimums of the page; a collapsed column needs only its tab.
    private const double SimulatorMinWidth = 280;
    private const double TrafficMinWidth = 350;
    private const double LogMinWidth = 400;
    private const double CollapsedWidth = 40;
    private const double SplitterWidth = 4;

    public MonitorPageViewModel ViewModel { get; }

    public SimulatedZ21PanelViewModel Simulator { get; }

    // The star values the page gave the expanded columns; other values come from the splitter.
    private readonly Dictionary<ColumnDefinition, double> _appliedWidths = [];
    private double _simulatorExpandedStarValue = 1;
    private double _trafficExpandedStarValue = 1;
    private double _activityLogExpandedStarValue = 2;

    public MonitorPage(
        MonitorPageViewModel viewModel,
        SimulatedZ21PanelViewModel simulator,
        LayoutPersistenceService layout,
        ILogger<MonitorPage> logger)
    {
        ViewModel = viewModel;
        Simulator = simulator;
        _layout = layout;
        _logger = logger;
        InitializeComponent();
        if (simulator.IsAvailable)
        {
            SimulatorColumn.PanelContent = new SimulatedZ21Panel(simulator);
        }

        Loaded += OnPageLoaded;
        Unloaded += OnPageUnloaded;
    }

    private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MonitorPageViewModel.IsMonitorTrafficExpanded)
            or nameof(MonitorPageViewModel.IsMonitorActivityLogExpanded))
        {
            UpdateColumns();
        }
    }

    private void Simulator_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SimulatedZ21PanelViewModel.IsExpanded))
        {
            UpdateColumns();
        }
    }

    private void OnColumnsScrollSizeChanged(object sender, SizeChangedEventArgs e) => UpdateColumns();

    private void UpdateColumns()
    {
        RememberSplitterPosition();
        ApplyColumns();
    }

    /// <summary>The splitter writes new star values; values the page set itself are no user choice.</summary>
    private void RememberSplitterPosition()
    {
        var columns = _appliedWidths.Keys.ToList();
        if (columns.TrueForAll(column => Math.Abs(column.Width.Value - _appliedWidths[column]) < 0.5))
        {
            return;
        }

        foreach (var column in columns.Where(column => column.Width is { IsStar: true, Value: > 0 }))
        {
            if (column == ColSimulator)
            {
                _simulatorExpandedStarValue = column.Width.Value;
            }
            else if (column == ColTraffic)
            {
                _trafficExpandedStarValue = column.Width.Value;
            }
            else
            {
                _activityLogExpandedStarValue = column.Width.Value;
            }
        }
    }

    /// <summary>
    /// Expanded columns share the window by their saved values, collapsed ones need only their tab. A window narrower
    /// than the minimum widths scrolls sideways.
    /// </summary>
    private void ApplyColumns()
    {
        var expanded = new List<(ColumnDefinition Column, StarColumn Share)>();
        var fixedWidth = SplitterWidth;
        Add(ColTraffic, ViewModel.IsMonitorTrafficExpanded, _trafficExpandedStarValue, TrafficMinWidth);
        Add(ColLog, ViewModel.IsMonitorActivityLogExpanded, _activityLogExpandedStarValue, LogMinWidth);
        if (Simulator.IsAvailable)
        {
            fixedWidth += SplitterWidth;
            Add(ColSimulator, Simulator.IsExpanded, _simulatorExpandedStarValue, SimulatorMinWidth);
        }

        _appliedWidths.Clear();
        var widths = StarColumnWidths.Resolve(
            ColumnsScroll.ActualWidth - fixedWidth, expanded.ConvertAll(entry => entry.Share));
        for (var index = 0; index < expanded.Count; index++)
        {
            var column = expanded[index].Column;
            column.MinWidth = expanded[index].Share.MinWidth;
            column.Width = new GridLength(widths[index], GridUnitType.Star);
            _appliedWidths[column] = widths[index];
        }

        ColumnsGrid.Width = Math.Max(fixedWidth + widths.Sum(), ColumnsScroll.ActualWidth);

        void Add(ColumnDefinition column, bool isExpanded, double starValue, double minWidth)
        {
            if (isExpanded)
            {
                expanded.Add((column, new StarColumn(starValue, minWidth)));
                return;
            }

            fixedWidth += CollapsedWidth;
            column.MinWidth = 0;
            column.Width = GridLength.Auto;
        }
    }

    private void OnPageLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        Simulator.PropertyChanged -= Simulator_PropertyChanged;
        Simulator.PropertyChanged += Simulator_PropertyChanged;
        RestoreLayout();

        ViewModel.TrafficPackets.CollectionChanged += OnTrafficPacketsChanged;
        ViewModel.ActivityLogs.CollectionChanged += OnActivityLogsChanged;
    }

    private void OnPageUnloaded(object sender, RoutedEventArgs e)
    {
        HandlePageUnloadedAsync().Observe(ex => _logger.LogWarning(ex, "Persist layout on unload failed"));
        ViewModel.TrafficPackets.CollectionChanged -= OnTrafficPacketsChanged;
        ViewModel.ActivityLogs.CollectionChanged -= OnActivityLogsChanged;
    }

    private async Task HandlePageUnloadedAsync()
    {
        try
        {
            ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
            Simulator.PropertyChanged -= Simulator_PropertyChanged;
            SaveLayout();
            await _layout.SaveAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Persist layout on unload failed");
        }
    }

    private void RestoreLayout()
    {
        var layout = _layout.Layout.MonitorPage;

        if (layout.TrafficColumnStarValue > 0)
        {
            _trafficExpandedStarValue = layout.TrafficColumnStarValue;
        }
        if (layout.ActivityLogColumnStarValue > 0)
        {
            _activityLogExpandedStarValue = layout.ActivityLogColumnStarValue;
        }

        if (layout.SimulatedZ21ColumnStarValue > 0)
        {
            _simulatorExpandedStarValue = layout.SimulatedZ21ColumnStarValue;
        }

        if (ViewModel.IsMonitorTrafficExpanded != layout.IsTrafficExpanded)
        {
            ViewModel.IsMonitorTrafficExpanded = layout.IsTrafficExpanded;
        }
        if (ViewModel.IsMonitorActivityLogExpanded != layout.IsActivityLogExpanded)
        {
            ViewModel.IsMonitorActivityLogExpanded = layout.IsActivityLogExpanded;
        }

        ApplyColumns();
    }

    private void SaveLayout()
    {
        var layout = _layout.Layout.MonitorPage;

        layout.IsTrafficExpanded = ViewModel.IsMonitorTrafficExpanded;
        layout.IsActivityLogExpanded = ViewModel.IsMonitorActivityLogExpanded;

        RememberSplitterPosition();
        layout.TrafficColumnStarValue = _trafficExpandedStarValue;
        layout.ActivityLogColumnStarValue = _activityLogExpandedStarValue;
        layout.SimulatedZ21ColumnStarValue = _simulatorExpandedStarValue;
    }

    private void OnTrafficPacketsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _ = sender;

        // Only auto-scroll if not paused
        if (ViewModel.IsTrafficScrollPaused) return;

        // When new items are added at the top (index 0), scroll to show them
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewStartingIndex == 0)
        {
            // Defer ScrollIntoView to next UI cycle to avoid COMException during collection update
            DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                // Guard against uninitialized ListView during page construction
                if (TrafficListView?.Items is null) return;

                var firstItem = TrafficListView.Items.FirstOrDefault();
                if (firstItem != null)
                {
                    try
                    {
                        TrafficListView.ScrollIntoView(firstItem);
                    }
                    catch (COMException)
                    {
                        // Ignore scroll failures during rapid updates
                    }
                }
            });
        }
    }

    private void OnActivityLogsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        _ = sender;

        // Only auto-scroll if not paused
        if (ViewModel.IsActivityLogScrollPaused) return;

        // When new items are added at the top (index 0), scroll to show them
        if (e.Action == NotifyCollectionChangedAction.Add && e.NewStartingIndex == 0)
        {
            // Defer ScrollIntoView to next UI cycle to avoid COMException during collection update
            DispatcherQueue?.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                // Guard against uninitialized ListView during page construction
                if (ActivityLogListView?.Items is null) return;

                var firstItem = ActivityLogListView.Items.FirstOrDefault();
                if (firstItem != null)
                {
                    try
                    {
                        ActivityLogListView.ScrollIntoView(firstItem);
                    }
                    catch (COMException)
                    {
                        // Ignore scroll failures during rapid updates
                    }
                }
            });
        }
    }
}
