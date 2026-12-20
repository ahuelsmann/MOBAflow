// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.View;

using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Moba.SharedUI.Desktop.ViewModel;

/// <summary>
/// Overview page showing the Lap Counter Dashboard with Z21 connection and track statistics.
/// Binds the Z21 status and telemetry to the shell, the counters to the host-owned counter state and the
/// REST API and synchronization rows to the host-owned system status.
/// </summary>
internal sealed partial class OverviewPage
{
    private readonly FeedbackPointsEditorController _feedbackPointsController;

    public MainWindowViewModel ViewModel { get; }

    /// <summary>Gets the host-owned feedback-point counter state shared with the Event Manager.</summary>
    public InPortCounterViewModel Counters { get; }

    /// <summary>Gets the host-owned REST API, synchronization and solution-loaded status shared with the status bar.</summary>
    public SystemStatusViewModel SystemStatus { get; }

    public OverviewPage(
        MainWindowViewModel viewModel,
        InPortCounterViewModel counters,
        SystemStatusViewModel systemStatus,
        ILogger<OverviewPage> logger)
    {
        ViewModel = viewModel;
        Counters = counters;
        SystemStatus = systemStatus;
        InitializeComponent();
        _feedbackPointsController = new FeedbackPointsEditorController(
            FeedbackPointsNumberBox,
            FeedbackPointsErrorText,
            ViewModel.SettingsPage,
            count => ViewModel.TryUpdateFeedbackPointCountAsync(count),
            logger);
        Loaded += OverviewPage_Loaded;
        Unloaded += OverviewPage_Unloaded;
    }

    private void OverviewPage_Loaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _feedbackPointsController.Attach();
    }

    private void OverviewPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _feedbackPointsController.Detach();
    }

    private void FeedbackPointsNumberBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        _feedbackPointsController.HandleValueChanged();
    }
}
