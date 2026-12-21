// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service;

using Backend;
using Common.Events;
using Contracts.Runtime;
using Events;
using Microsoft.Extensions.Logging;
using Model;
using Protocol;

/// <summary>
/// Z21 callbacks, journey projection refresh, and fail-safe handling for <see cref="MobaRuntimeService"/>.
/// </summary>
public sealed partial class MobaRuntimeService
{
    /// <summary>
    /// Connection and track power as one value. <see cref="IsTrackPowerKnown"/> is only true while connected and
    /// after the Z21 has reported track power in this connection.
    /// </summary>
    private sealed record Z21LinkState(bool IsConnected, bool IsTrackPowerOn, bool IsTrackPowerKnown)
    {
        public static Z21LinkState Disconnected { get; } = new(false, false, false);
    }

    private void UpdateLink(Func<Z21LinkState, Z21LinkState> update)
    {
        lock (_linkSync)
        {
            _link = update(_link);
        }
    }

    private void OnZ21ConnectedChanged(bool connected)
    {
        // The Z21 confirms each new connection once, before its first report, so older reports end here.
        UpdateLink(link => connected
            ? link with { IsConnected = true, IsTrackPowerKnown = false }
            : Z21LinkState.Disconnected);
        _isZ21Connecting = false;
        if (connected)
        {
            _hasSeenSuccessfulZ21Connection = true;
            _isManualDisconnectRequested = false;
            _z21ConnectionFailureCount = 0;
        }
        else
        {
            _isEmergencyStopActive = false;
            _isShortCircuitActive = false;
            _isProgrammingModeActive = false;
            _mainCurrent = 0;
            _progCurrent = 0;
            _filteredMainCurrent = 0;
            _temperature = 0;
            _supplyVoltage = 0;
            _vccVoltage = 0;
        }

        _statusText = connected
            ? MobaRuntimeStatusFormatter.GetConnectedStatusText(_endpointSource.DisplayAddress)
            : MobaRuntimeStatusFormatter.GetDisconnectedStatusText(_isManualDisconnectRequested);

        PublishSnapshot();
    }

    private void OnZ21ConnectionLost()
    {
        _activeProjectContext?.JourneyManager.CancelPendingWork();
        UpdateLink(static _ => Z21LinkState.Disconnected);
        _isEmergencyStopActive = false;
        _isShortCircuitActive = false;
        _isProgrammingModeActive = false;
        _statusText = "Connection lost - reconnect required";
        TriggerFailSafe("Unexpected loss of the Z21 connection.");
        PublishSnapshot();
    }

    private void OnZ21SystemStateChanged(SystemState systemState)
    {
        UpdateLink(_ => new Z21LinkState(true, systemState.IsTrackPowerOn, true));
        _isZ21Connecting = false;
        _hasSeenSuccessfulZ21Connection = true;

        _isEmergencyStopActive = systemState.IsEmergencyStop;
        _isShortCircuitActive = systemState.IsShortCircuit;
        _isProgrammingModeActive = systemState.IsProgrammingMode;

        _mainCurrent = systemState.MainCurrent;
        _progCurrent = systemState.ProgCurrent;
        _filteredMainCurrent = systemState.FilteredMainCurrent;
        _temperature = systemState.Temperature;
        _supplyVoltage = systemState.SupplyVoltage;
        _vccVoltage = systemState.VccVoltage;
        _statusText = MobaRuntimeStatusFormatter.BuildSystemStateStatusText(systemState);

        PublishSnapshot();
    }

    private void OnZ21XBusStatusChanged(XBusStatus xBusStatus)
    {
        UpdateLink(link => link with
        {
            IsTrackPowerOn = !xBusStatus.TrackOff,
            IsTrackPowerKnown = link.IsConnected && (link.IsTrackPowerKnown || xBusStatus.ReportsTrackPower)
        });
        _isEmergencyStopActive = xBusStatus.EmergencyStop;
        _isShortCircuitActive = xBusStatus.ShortCircuit;
        _isProgrammingModeActive = xBusStatus.Programming;
        PublishSnapshot();
    }

    private void OnZ21VersionInfoChanged(Z21VersionInfo versionInfo)
    {
        _serialNumber = versionInfo.SerialNumber == 0 ? "-" : versionInfo.SerialNumber.ToString();
        _firmwareVersion = versionInfo.FirmwareVersionCode == 0 ? "-" : versionInfo.FirmwareVersion;
        _hardwareType = versionInfo.HardwareTypeCode == 0 ? "-" : versionInfo.HardwareType;
        PublishSnapshot();
    }

    private void OnJourneyRuntimeChanged(object? sender, EventArgs args)
    {
        _ = sender;
        if (args is Manager.JourneyFeedbackEventArgs { IsCounterFeedback: true }) return;
        PublishSnapshot();
    }

    private void OnJourneyStationChanged(object? sender, Moba.Backend.Manager.StationChangedEventArgs args)
    {
        _ = sender;
        PublishSnapshot();

        if (_activeProjectContext is null || args.SessionState.LastFeedbackTime is not DateTime occurredAt)
        {
            return;
        }

        _eventBus.Publish(new JourneyStationReachedEvent(
            _activeProjectContext.ActiveProject.Id,
            args.JourneyId,
            args.SessionState.RunId,
            args.Station.Id,
            new DateTimeOffset(occurredAt)));
    }

    private void OnZ21LocomotiveInfoChanged(LocoInfo locoInfo)
    {
        ArgumentNullException.ThrowIfNull(locoInfo);

        _locomotiveStates.TryGetValue(locoInfo.Address, out var existingState);
        var preserveFunctions = ShouldPreserveCommandedFunctions(locoInfo.Address)
            || ShouldPreserveFunctionsAfterDriveCommand(locoInfo.Address);

        _locomotiveStates[locoInfo.Address] = new LocomotiveRuntimeSnapshot
        {
            Address = locoInfo.Address,
            Speed = locoInfo.Speed,
            IsForward = locoInfo.IsForward,
            Functions = preserveFunctions
                ? existingState?.Functions ?? locoInfo.Functions
                : locoInfo.Functions
        };

        PublishSnapshot();
    }

    private bool ShouldPreserveCommandedFunctions(int address)
    {
        if (!_lastLocomotiveFunctionCommandAt.TryGetValue(address, out var commandedAt))
        {
            return false;
        }

        return DateTimeOffset.UtcNow - commandedAt.ToUniversalTime() <= LocomotiveFunctionCommandGracePeriod;
    }

    private bool ShouldPreserveFunctionsAfterDriveCommand(int address)
    {
        if (!_lastLocomotiveDriveCommandAt.TryGetValue(address, out var commandedAt))
        {
            return false;
        }

        if (DateTimeOffset.UtcNow - commandedAt.ToUniversalTime() > LocomotiveDriveCommandGracePeriod)
        {
            _lastLocomotiveDriveCommandAt.TryRemove(address, out _);
            return false;
        }

        return true;
    }

    private void OnTrafficPacketLogged(object? sender, Z21TrafficPacket packet)
    {
        _ = sender;
        _eventBus.Publish(new Z21TrafficPacketLoggedEvent(packet));
    }

    private void TriggerFailSafe(string reason)
    {
        _lastFailSafeReason = string.IsNullOrWhiteSpace(reason)
            ? "Unexpected loss of the Z21 connection."
            : reason.Trim();
        _lastFailSafeAt = DateTimeOffset.Now;
        _isManualDisconnectRequested = false;
        _isZ21Connecting = false;
        _isOperatorAckRequired = true;
        BackendTelemetry.RecordFailSafeTrigger();
    }
}
