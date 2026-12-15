// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using Backend.Simulation;

/// <summary>
/// The Developer section: the simulated Z21 is switched for the next start, because the Z21 transport of a run is
/// fixed when MOBAflow starts (#476).
/// </summary>
public sealed partial class SettingsPageViewModel
{
    /// <summary>Gets the note shown while the saved setting differs from the running Z21 transport.</summary>
    public const string Z21SimulatorRestartText = "Restart MOBAflow to apply this change.";

    /// <summary>
    /// Gets the Z21 transport policy of this run; null when the host does not report one, in which case the
    /// section only compares the setting with its value when the page was created.
    /// </summary>
    public Z21TransportPolicy? ActiveZ21TransportPolicy { get; init; }

    /// <summary>Gets or sets a value indicating whether the simulated Z21 is offered from the next start on.</summary>
    public bool Z21SimulatorEnabled
    {
        get => _settings.Z21.Simulator.Enabled;
        set => UpdateSetting(
            () => _settings.Z21.Simulator.Enabled,
            enabled => _settings.Z21.Simulator.Enabled = enabled,
            value,
            nameof(Z21SimulatorEnabled),
            nameof(IsZ21SimulatorRestartPending));
    }

    /// <summary>
    /// Gets a value indicating whether a restart is needed before the saved setting applies: the saved setting differs
    /// from its value when this run started. Simulator-only mode comes from a command-line switch, so the setting
    /// changes nothing there.
    /// </summary>
    public bool IsZ21SimulatorRestartPending => ActiveZ21TransportPolicy switch
    {
        { Mode: Z21TransportMode.SimulatorOnly } => false,
        { } policy => Z21SimulatorEnabled != policy.SettingEnabledAtStartup,
        null => Z21SimulatorEnabled != _z21SimulatorEnabledAtStart
    };

    /// <summary>Gets which Z21 transport this run uses; empty when the host does not report it.</summary>
    public string Z21SimulatorRunningText => ActiveZ21TransportPolicy switch
    {
        { Mode: Z21TransportMode.Off } => "This run: simulator off. MOBAflow uses only real Z21 command stations.",
        { Mode: Z21TransportMode.SimulatorEnabled, StartedWithSimulatorSwitch: true } =>
            $"This run: the simulated Z21 ({SimulatedZ21Address.SimulatorAddress}) is available next to real Z21 command stations, because MOBAflow started with {Z21TransportPolicy.SimulatorSwitch}. That switch turns the simulator on whatever this setting says.",
        { Mode: Z21TransportMode.SimulatorEnabled } =>
            $"This run: the simulated Z21 ({SimulatedZ21Address.SimulatorAddress}) is available next to real Z21 command stations.",
        { Mode: Z21TransportMode.SimulatorOnly } =>
            $"This run: simulator-only mode ({Z21TransportPolicy.SimulatorOnlySwitch}). Real Z21 command stations are blocked, and this setting has no effect while MOBAflow starts with that switch.",
        _ => string.Empty
    };

    private void NotifyZ21SimulatorSettingChanged()
    {
        OnPropertyChanged(nameof(Z21SimulatorEnabled));
        OnPropertyChanged(nameof(IsZ21SimulatorRestartPending));
    }
}
