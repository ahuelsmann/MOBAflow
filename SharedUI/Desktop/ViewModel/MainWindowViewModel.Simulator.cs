// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using Backend.Simulation;

using CommunityToolkit.Mvvm.ComponentModel;

using Moba.SharedUI.Interface;
using Moba.SharedUI.ViewModel;

using System.ComponentModel;

/// <summary>
/// MainWindowViewModel - status bar state that tells the simulated Z21 apart from a real command station (#476).
/// </summary>
public partial class MainWindowViewModel
{
    /// <summary>Gets the status bar tag shown while real Z21 command stations are blocked.</summary>
    public const string SimulatorOnlyTagText = "Simulator-only mode – real Z21 blocked";

    /// <summary>Gets the announcement made once when the simulated Z21 connects.</summary>
    public const string SimulatedZ21ConnectedAnnouncement = "Simulated Z21 connected. No hardware is used.";

    private readonly Z21TransportPolicy? _z21TransportPolicy;

    /// <summary>
    /// Gets a value indicating whether this run blocks every real Z21 (started with <c>--z21-simulator-only</c>).
    /// </summary>
    public bool IsSimulatorOnlyMode => _z21TransportPolicy?.Mode == Z21TransportMode.SimulatorOnly;

    /// <summary>
    /// Gets a value indicating whether the selected project uses the simulated Z21. Without the simulator its address
    /// is blocked, so nothing is simulated then.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Z21StatusAccessibleName))]
    [NotifyPropertyChangedFor(nameof(ShowSimulatedZ21Tag))]
    public partial bool IsSimulatedZ21Selected { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the status bar shows the "Simulated" tag; in simulator-only mode its own tag
    /// already says so, which keeps the status bar short.
    /// </summary>
    public bool ShowSimulatedZ21Tag => IsSimulatedZ21Selected && !IsSimulatorOnlyMode;

    /// <summary>
    /// Gets the text of the status bar's polite live region: set once when the simulated Z21 connects, empty otherwise.
    /// A real connection keeps the existing operating state announcement.
    /// </summary>
    [ObservableProperty]
    public partial string Z21SimulatorAnnouncement { get; private set; } = string.Empty;

    /// <summary>Gets the name screen readers announce for the Z21 status; the simulated Z21 is named first.</summary>
    public string Z21StatusAccessibleName => IsSimulatedZ21Selected
        ? $"Simulated Z21, no hardware: {StatusText}"
        : $"Z21: {StatusText}";

    private void AttachZ21SimulatorStatus()
    {
        _session.PropertyChanged += OnSessionChangedForZ21Simulator;
        _session.ModelChanged += OnSessionModelChangedForZ21Simulator;
        PropertyChanged += OnOwnPropertyChangedForZ21Simulator;
        IsSimulatedZ21Selected = ComputeIsSimulatedZ21Selected();
    }

    private bool ComputeIsSimulatedZ21Selected() =>
        _z21TransportPolicy is { Mode: not Z21TransportMode.Off }
        && _session.SelectedProject is { IsZ21Simulated: true };

    private void OnSessionChangedForZ21Simulator(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ISolutionSession.SelectedProject))
        {
            IsSimulatedZ21Selected = ComputeIsSimulatedZ21Selected();
        }
    }

    private void OnSessionModelChangedForZ21Simulator(object? sender, PropertyChangedEventArgs e)
    {
        // An empty name is the session's notice after undo/redo: any Z21 address may have changed.
        if (string.IsNullOrEmpty(e.PropertyName)
            || (sender is ProjectViewModel && e.PropertyName == nameof(ProjectViewModel.Z21IpAddress)))
        {
            IsSimulatedZ21Selected = ComputeIsSimulatedZ21Selected();
        }
    }

    private void OnOwnPropertyChangedForZ21Simulator(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(StatusText):
                OnPropertyChanged(nameof(Z21StatusAccessibleName));
                break;
            case nameof(IsConnected):
            case nameof(IsSimulatedZ21Selected):
                Z21SimulatorAnnouncement = IsConnected && IsSimulatedZ21Selected
                    ? SimulatedZ21ConnectedAnnouncement
                    : string.Empty;
                break;
        }
    }
}
