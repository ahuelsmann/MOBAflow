// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

using System.Net;

/// <summary>
/// Which Z21 transports a process may use. Fixed at startup; a changed setting takes effect after a restart.
/// </summary>
public enum Z21TransportMode
{
    /// <summary>Real Z21 only; the simulated Z21 is unavailable.</summary>
    Off,

    /// <summary>The simulated Z21 is available next to real Z21 command stations.</summary>
    SimulatorEnabled,

    /// <summary>Only the simulated Z21; every real Z21 connection and physical discovery is blocked.</summary>
    SimulatorOnly
}

/// <summary>
/// The startup Z21 transport policy and the reasons why an address must not be connected under it.
/// </summary>
/// <param name="Mode">The transport mode.</param>
public sealed record Z21TransportPolicy(Z21TransportMode Mode)
{
    /// <summary>Reason shown when a host without simulator support loads a simulated assignment.</summary>
    public const string SimulatorNotSupportedReason = "Simulated Z21 is not available in this app";

    /// <summary>Reason shown when the simulated Z21 is assigned but the simulator is turned off.</summary>
    public const string SimulatorTurnedOffReason = "Simulated Z21 – simulator is turned off";

    /// <summary>Reason shown for an address in the reserved range that is not the simulated Z21.</summary>
    public const string ReservedAddressReason = "Z21 address is reserved for simulation and not available";

    /// <summary>Reason shown for a real Z21 while only the simulator may be used.</summary>
    public const string RealZ21BlockedReason = "Real Z21 blocked – simulator-only mode";

    /// <summary>The command-line switch that enables the simulated Z21 next to real Z21 command stations.</summary>
    public const string SimulatorSwitch = "--z21-simulator";

    /// <summary>The command-line switch that allows only the simulated Z21 and blocks every real Z21.</summary>
    public const string SimulatorOnlySwitch = "--z21-simulator-only";

    /// <summary>The command-line switch that writes what the app sends to the simulated Z21 into a log file.</summary>
    public const string SimulatorLogSwitch = "--z21-simulator-log";

    /// <summary>Gets the default policy: real Z21 only.</summary>
    public static Z21TransportPolicy Off { get; } = new(Z21TransportMode.Off);

    /// <summary>
    /// Gets a value indicating whether the persisted developer setting was on when the policy was built. The settings
    /// page compares the saved setting with it to tell whether a restart is needed.
    /// </summary>
    public bool SettingEnabledAtStartup { get; init; }

    /// <summary>
    /// Gets a value indicating whether <c>--z21-simulator</c> turned the simulator on for this run, whatever the
    /// setting says. Not set in simulator-only mode, which has its own switch.
    /// </summary>
    public bool StartedWithSimulatorSwitch { get; init; }

    /// <summary>
    /// Gets a value indicating whether this run writes the log file of the simulated Z21. The switch alone does not
    /// turn the simulator on.
    /// </summary>
    public bool WritesSimulatorLog { get; init; }

    /// <summary>
    /// Builds the startup policy. The setting OR <c>--z21-simulator</c> enables the simulator;
    /// <c>--z21-simulator-only</c> implies it and takes precedence over everything.
    /// </summary>
    /// <param name="settingEnabled">The persisted developer setting.</param>
    /// <param name="simulatorSwitch">The <c>--z21-simulator</c> command-line switch.</param>
    /// <param name="simulatorOnlySwitch">The <c>--z21-simulator-only</c> command-line switch.</param>
    public static Z21TransportPolicy FromStartup(bool settingEnabled, bool simulatorSwitch, bool simulatorOnlySwitch)
    {
        if (simulatorOnlySwitch)
        {
            return new Z21TransportPolicy(Z21TransportMode.SimulatorOnly) { SettingEnabledAtStartup = settingEnabled };
        }

        var mode = settingEnabled || simulatorSwitch ? Z21TransportMode.SimulatorEnabled : Z21TransportMode.Off;
        return new Z21TransportPolicy(mode)
        {
            SettingEnabledAtStartup = settingEnabled,
            StartedWithSimulatorSwitch = simulatorSwitch
        };
    }

    /// <summary>
    /// Builds the startup policy from the persisted setting and the process command line. A switch counts only as an
    /// exact argument, compared without culture and ignoring case; anything else, for example
    /// <c>--z21-simulator=true</c>, is ignored.
    /// </summary>
    /// <param name="settingEnabled">The persisted developer setting.</param>
    /// <param name="commandLineArguments">The process arguments; null entries are ignored.</param>
    public static Z21TransportPolicy FromStartup(bool settingEnabled, IReadOnlyList<string> commandLineArguments)
    {
        ArgumentNullException.ThrowIfNull(commandLineArguments);
        var policy = FromStartup(
            settingEnabled,
            HasSwitch(commandLineArguments, SimulatorSwitch),
            HasSwitch(commandLineArguments, SimulatorOnlySwitch));
        return policy with
        {
            WritesSimulatorLog = policy.Mode != Z21TransportMode.Off && HasSwitch(commandLineArguments, SimulatorLogSwitch)
        };
    }

    /// <summary>
    /// Returns why the address must not be connected under this policy, or null when it may be.
    /// </summary>
    /// <param name="address">The address to connect.</param>
    public string? GetUnavailableReason(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (SimulatedZ21Address.IsSimulator(address))
        {
            return Mode == Z21TransportMode.Off ? SimulatorTurnedOffReason : null;
        }

        if (SimulatedZ21Address.IsReserved(address))
        {
            return ReservedAddressReason;
        }

        return Mode == Z21TransportMode.SimulatorOnly ? RealZ21BlockedReason : null;
    }

    private static bool HasSwitch(IReadOnlyList<string> arguments, string name) =>
        arguments.Any(argument => string.Equals(argument, name, StringComparison.OrdinalIgnoreCase));
}
