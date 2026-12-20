// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using Backend.Simulation;

using CommunityToolkit.Mvvm.ComponentModel;

using Moba.SharedUI.Interface;
using Moba.SharedUI.ViewModel;

using Moba.Common.Events;
using Moba.Contracts.Runtime;

using System.ComponentModel;
using System.Globalization;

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
    /// Gets a value indicating whether the active connection is the simulated Z21: the latest runtime snapshot belongs
    /// to the selected project, reports a connection, the project is assigned to the simulator address (the transport
    /// selector routes only that address to the simulator) and the snapshot carries the simulated device's serial
    /// number, or no serial number yet ("-") right after connecting. Neither the address nor the serial number alone is
    /// enough: the selection changes before the new project's runtime publishes its first snapshot, and a real Z21
    /// could report the same serial number.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Z21StatusAccessibleName))]
    [NotifyPropertyChangedFor(nameof(ShowSimulatedZ21Tag))]
    public partial bool IsSimulatedZ21Connected { get; private set; }

    /// <summary>
    /// Gets a value indicating whether the status bar shows the "Simulated" tag. While the status says connected the
    /// tag follows the active connection, otherwise the selected project's assignment. In simulator-only mode its own
    /// tag already says so, which keeps the status bar short.
    /// </summary>
    public bool ShowSimulatedZ21Tag => !IsSimulatorOnlyMode && NamesTheZ21Simulated;

    /// <summary>
    /// Gets the text announced politely once when the simulated Z21 connects, empty otherwise. A real connection keeps
    /// the existing operating state announcement.
    /// </summary>
    [ObservableProperty]
    public partial string Z21SimulatorAnnouncement { get; private set; } = string.Empty;

    /// <summary>Gets the name screen readers announce for the Z21 status; the simulated Z21 is named first.</summary>
    public string Z21StatusAccessibleName
    {
        get
        {
            var status = EffectiveZ21StatusText;
            var baseName = NamesTheZ21Simulated
                ? $"Simulated Z21, no hardware: {status}"
                : $"Z21: {status}";
            return HasTrackPowerCommandError && !status.StartsWith("Track power error:", StringComparison.OrdinalIgnoreCase)
                ? $"{baseName}, {TrackPowerCommandErrorDetail}"
                : baseName;
        }
    }

    /// <summary>The runtime reports "-" until the Z21 has answered the serial number request.</summary>
    private const string SerialNumberNotYetKnown = "-";

    private static readonly string SimulatedSerialNumber =
        SimulatedZ21Device.SerialNumber.ToString(CultureInfo.InvariantCulture);

    /// <summary>A "connected" claim comes only from the active connection; otherwise the assignment is named.</summary>
    private bool NamesTheZ21Simulated => IsConnected ? IsSimulatedZ21Connected : IsSimulatedZ21Selected;

    private void AttachZ21SimulatorStatus()
    {
        _session.PropertyChanged += OnSessionChangedForZ21Simulator;
        _session.ModelChanged += OnSessionModelChangedForZ21Simulator;
        PropertyChanged += OnOwnPropertyChangedForZ21Simulator;
        _eventBusSubscriptions.Add(_eventBus.Subscribe<RuntimeSnapshotChangedEvent>(OnRuntimeSnapshotChangedForZ21Simulator));
        IsSimulatedZ21Selected = ComputeIsSimulatedZ21Selected();
        ApplySimulatorConnection(_runtimeSnapshots.Current);
    }

    private bool ComputeIsSimulatedZ21Selected() =>
        _z21TransportPolicy is { Mode: not Z21TransportMode.Off }
        && _session.SelectedProject is { IsZ21Simulated: true };

    private void OnRuntimeSnapshotChangedForZ21Simulator(RuntimeSnapshotChangedEvent e)
    {
        if (!_isShuttingDown)
        {
            ApplySimulatorConnection(e.Snapshot);
        }
    }

    private void ApplySimulatorConnection(MobaRuntimeSnapshot snapshot)
    {
        IsSimulatedZ21Connected = ComputeIsSimulatedZ21Selected()
            && snapshot.ProjectId == _session.SelectedProject!.Model.Id
            && snapshot.IsConnected
            && snapshot.SerialNumber is var serialNumber
            && (string.Equals(serialNumber, SimulatedSerialNumber, StringComparison.Ordinal)
                || string.Equals(serialNumber, SerialNumberNotYetKnown, StringComparison.Ordinal));
    }

    private void OnSessionChangedForZ21Simulator(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ISolutionSession.SelectedProject))
        {
            // The assignment of the new project is known at once; the connection state waits for its own snapshot.
            IsSimulatedZ21Connected = false;
            IsSimulatedZ21Selected = ComputeIsSimulatedZ21Selected();
        }
    }

    private void OnSessionModelChangedForZ21Simulator(object? sender, PropertyChangedEventArgs e)
    {
        // An empty name is the session's notice after undo/redo: any Z21 address may have changed.
        if (string.IsNullOrEmpty(e.PropertyName)
            || (sender is ProjectViewModel && e.PropertyName == nameof(ProjectViewModel.Z21IpAddress)))
        {
            // A new address gets a new runtime; the cached snapshot still describes the old connection, so a
            // simulated claim waits for the new runtime's own snapshot.
            var isSimulatedZ21Selected = ComputeIsSimulatedZ21Selected();
            if (!string.IsNullOrEmpty(e.PropertyName) || isSimulatedZ21Selected != IsSimulatedZ21Selected)
            {
                IsSimulatedZ21Connected = false;
            }

            IsSimulatedZ21Selected = isSimulatedZ21Selected;
        }
    }

    private void OnOwnPropertyChangedForZ21Simulator(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(StatusText):
            case nameof(IsConnected):
                OnPropertyChanged(nameof(Z21StatusAccessibleName));
                OnPropertyChanged(nameof(ShowSimulatedZ21Tag));
                break;
            case nameof(IsSimulatedZ21Connected):
                Z21SimulatorAnnouncement = IsSimulatedZ21Connected ? SimulatedZ21ConnectedAnnouncement : string.Empty;
                break;
        }
    }
}
