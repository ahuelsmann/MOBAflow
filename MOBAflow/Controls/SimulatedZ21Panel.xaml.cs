// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Controls;

using Behavior;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

using Moba.SharedUI.Desktop.ViewModel;

/// <summary>The content of the "Simulated Z21" column on the Monitor page (#476).</summary>
internal sealed partial class SimulatedZ21Panel : UserControl
{
    private const double LogMinHeight = 160;

    public SimulatedZ21Panel(SimulatedZ21PanelViewModel viewModel)
    {
        ViewModel = viewModel;
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public SimulatedZ21PanelViewModel ViewModel { get; }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.InjectionReported -= OnInjectionReported;
        ViewModel.InjectionReported += OnInjectionReported;
        ViewModel.LogFileEnded -= OnLogFileEnded;
        ViewModel.LogFileEnded += OnLogFileEnded;
        ViewModel.Activate();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.InjectionReported -= OnInjectionReported;
        ViewModel.LogFileEnded -= OnLogFileEnded;
        ViewModel.Deactivate();
    }

    // Every click is announced, also when it has the same result as the one before.
    private void OnInjectionReported(object? sender, EventArgs e) => LiveRegionAnnouncer.Announce(InjectionResultText);

    private void OnLogFileEnded(object? sender, EventArgs e) => LiveRegionAnnouncer.Announce(LogFileTextBlock);

    // A fixed height keeps the log list bounded, so it scrolls and virtualizes inside the scrolling panel.
    private void OnSizeChanged(object sender, SizeChangedEventArgs e) =>
        RootGrid.Height = Math.Max(ActualHeight, TopPanel.ActualHeight + RootGrid.RowSpacing + LogMinHeight);
}
