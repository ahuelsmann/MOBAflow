// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service;

using Contracts.Runtime;

using Domain;

/// <summary>
/// Builds immutable <see cref="MobaRuntimeSnapshot"/> instances from runtime state.
/// </summary>
internal static class MobaRuntimeSnapshotBuilder
{
    public static MobaRuntimeSnapshot Create(
        MobaRuntimeTelemetryState telemetry,
        ActiveProjectContext? activeProjectContext,
        IReadOnlyList<InPortCounterSnapshot>? inPortCounters = null,
        string? inPortCounterPersistenceError = null,
        IReadOnlyList<FeedbackSourceStatusSnapshot>? feedbackSources = null)
    {
        var journeyStates = CreateJourneySnapshots(activeProjectContext);
        var signalBoxElements = new List<SignalBoxElementRuntimeSnapshot>();
        var locomotiveFleet = new List<LocomotiveFleetSnapshot>();

        if (activeProjectContext != null)
        {
            foreach (var element in activeProjectContext.ActiveProject.SignalBoxPlan?.Elements ?? [])
            {
                switch (element)
                {
                    case SbSignal signal:
                        signalBoxElements.Add(new SignalBoxElementRuntimeSnapshot
                        {
                            ElementId = signal.Id,
                            Name = signal.Name,
                            Kind = SignalBoxElementKind.Signal,
                            X = signal.X,
                            Y = signal.Y,
                            SignalSystem = signal.SignalSystem,
                            SignalAspect = signal.SignalAspect,
                            MainSignalArticleNumber = signal.MainSignalArticleNumber,
                            MultiplexerArticleNumber = signal.MultiplexerArticleNumber,
                            TopSpeedIndicator = signal.TopSpeedIndicator,
                            BottomSpeedIndicator = signal.BottomSpeedIndicator
                        });
                        break;

                    case SbSwitch sw:
                        signalBoxElements.Add(new SignalBoxElementRuntimeSnapshot
                        {
                            ElementId = sw.Id,
                            Name = sw.Name,
                            Kind = SignalBoxElementKind.Switch,
                            X = sw.X,
                            Y = sw.Y,
                            Address = sw.Address,
                            SwitchPosition = sw.SwitchPosition
                        });
                        break;
                }
            }

            foreach (var locomotive in activeProjectContext.ActiveProject.Locomotives
                         .OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                locomotiveFleet.Add(new LocomotiveFleetSnapshot
                {
                    LocomotiveId = locomotive.Id,
                    Name = locomotive.Name,
                    DigitalAddress = locomotive.DigitalAddress,
                    PhotoPath = locomotive.PhotoPath,
                    FunctionSymbols = locomotive.FunctionSymbols,
                    FunctionColors = locomotive.FunctionColors,
                    FunctionLabels = locomotive.FunctionLabels
                });
            }
        }

        return new MobaRuntimeSnapshot
        {
            ProjectId = activeProjectContext?.ActiveProject.Id ?? Guid.Empty,
            IsConnected = telemetry.IsConnected,
            IsTrackPowerOn = telemetry.IsTrackPowerOn,
            StatusText = telemetry.StatusText,
            SerialNumber = telemetry.SerialNumber,
            FirmwareVersion = telemetry.FirmwareVersion,
            HardwareType = telemetry.HardwareType,
            MainCurrent = telemetry.MainCurrent,
            ProgCurrent = telemetry.ProgCurrent,
            FilteredMainCurrent = telemetry.FilteredMainCurrent,
            Temperature = telemetry.Temperature,
            SupplyVoltage = telemetry.SupplyVoltage,
            VccVoltage = telemetry.VccVoltage,
            IsZ21Connecting = telemetry.IsZ21Connecting,
            HasSeenSuccessfulConnection = telemetry.HasSeenSuccessfulConnection,
            IsManualDisconnectRequested = telemetry.IsManualDisconnectRequested,
            IsEmergencyStopActive = telemetry.IsEmergencyStopActive,
            IsShortCircuitActive = telemetry.IsShortCircuitActive,
            IsProgrammingModeActive = telemetry.IsProgrammingModeActive,
            LastFailSafeReason = telemetry.LastFailSafeReason,
            LastFailSafeAt = telemetry.LastFailSafeAt,
            IsOperatorAckRequired = telemetry.IsOperatorAckRequired,
            JourneyStates = journeyStates,
            InPortCounters = inPortCounters ?? [],
            InPortCounterPersistenceError = inPortCounterPersistenceError,
            FeedbackSources = feedbackSources ?? [],
            LocomotiveStates = new Dictionary<int, LocomotiveRuntimeSnapshot>(telemetry.LocomotiveStates),
            LocomotiveFleet = locomotiveFleet,
            SignalBoxElements = signalBoxElements,
            CreatedAt = DateTimeOffset.Now
        };
    }

    private static Dictionary<Guid, JourneyRuntimeSnapshot> CreateJourneySnapshots(ActiveProjectContext? activeProjectContext)
    {
        var snapshots = new Dictionary<Guid, JourneyRuntimeSnapshot>();
        if (activeProjectContext == null)
        {
            return snapshots;
        }

        foreach (var journeyId in activeProjectContext.ActiveProject.Journeys.Select(journey => journey.Id))
        {
            var state = activeProjectContext.JourneyManager.GetState(journeyId);
            if (state == null)
            {
                continue;
            }

            snapshots[journeyId] = new JourneyRuntimeSnapshot
            {
                JourneyId = journeyId,
                JourneyRunId = state.RunId,
                CurrentPos = state.CurrentPos,
                CurrentStationName = state.CurrentStationName,
                CurrentStationId = state.CurrentStationId,
                LastFeedbackTime = state.LastFeedbackTime,
                IsActive = state.IsActive
            };
        }

        return snapshots;
    }
}

/// <summary>
/// Mutable Z21 telemetry and connection flags owned by <see cref="MobaRuntimeService"/>.
/// </summary>
internal sealed class MobaRuntimeTelemetryState
{
    public bool IsConnected { get; set; }
    public bool IsTrackPowerOn { get; set; }
    public string StatusText { get; set; } = "Disconnected";
    public string SerialNumber { get; set; } = "-";
    public string FirmwareVersion { get; set; } = "-";
    public string HardwareType { get; set; } = "-";
    public int MainCurrent { get; set; }
    public int ProgCurrent { get; set; }
    public int FilteredMainCurrent { get; set; }
    public int Temperature { get; set; }
    public int SupplyVoltage { get; set; }
    public int VccVoltage { get; set; }
    public bool IsZ21Connecting { get; set; } = true;
    public bool HasSeenSuccessfulConnection { get; set; }
    public bool IsManualDisconnectRequested { get; set; }
    public bool IsEmergencyStopActive { get; set; }
    public bool IsShortCircuitActive { get; set; }
    public bool IsProgrammingModeActive { get; set; }
    public string LastFailSafeReason { get; set; } = "Waiting for the Z21 connection.";
    public DateTimeOffset? LastFailSafeAt { get; set; }
    public bool IsOperatorAckRequired { get; set; }
    public Dictionary<int, LocomotiveRuntimeSnapshot> LocomotiveStates { get; } = [];
}
