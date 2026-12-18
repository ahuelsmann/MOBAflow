// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend;

using Common.Events;

using Microsoft.Extensions.Logging;

using Model;

using Network;

using Protocol;

using Service;

public partial class Z21
{
    private static readonly Action<ILogger, int, Exception?> LogMalformedFeedback = LoggerMessage.Define<int>(
        LogLevel.Warning, new EventId(1, nameof(LogMalformedFeedback)), "Ignored a malformed R-Bus feedback packet of {Length} bytes");

    private static readonly Action<ILogger, string, Exception?> LogFeedbackSubscriberFailed = LoggerMessage.Define<string>(
        LogLevel.Warning, new EventId(2, nameof(LogFeedbackSubscriberFailed)), "R-Bus feedback subscriber for {EventName} failed");

    #region Message Receiving & Parsing
    /// <summary>
    /// Queues an event without blocking the UDP receiver.
    /// </summary>
    /// <typeparam name="TEvent">The event type</typeparam>
    /// <param name="event">The event instance to publish</param>
    private void QueueEvent<TEvent>(TEvent @event) where TEvent : class, IEvent
    {
        _eventPipeline.TryEnqueue(@event);
    }

    private void UpdateAndPublishVersionInfo(Action<Z21VersionInfo> updateAction)
    {
        VersionInfo ??= new Z21VersionInfo();
        updateAction(VersionInfo);
        OnVersionInfoChanged?.Invoke(VersionInfo);
        QueueEvent(new VersionInfoChangedEvent(
            VersionInfo.SerialNumber,
            (int)VersionInfo.HardwareTypeCode,
            (int)VersionInfo.FirmwareVersionCode));
    }

    private void OnUdpReceived(object? sender, UdpReceivedEventArgs e)
    {
        var content = e.Buffer;
        if (content.Length < 4)
        {
            _logger.LogWarning("Short UDP packet received {Length} bytes: {Payload}", content.Length, Z21Protocol.ToHex(content));
            return;
        }

        // Log received packet to traffic monitor
        // Only call ParsePacketType when actually logging (deferred execution)
        _trafficMonitor.LogReceivedPacket(
                content,
                Z21Monitor.ParsePacketType(content),
                $"Length: {content.Length} bytes"
            );

        // Log all received packets for debugging
        _logger.LogDebug("UDP received {Length} bytes: {Payload}", content.Length, Z21Protocol.ToHex(content));

        if (Z21MessageParser.IsLanXHeader(content))
        {
            var xStatus = Z21MessageParser.TryParseXBusStatus(content);
            if (xStatus != null)
            {
                // Z21 is responding - mark as connected
                SetConnectedIfNotAlready();

                OnXBusStatusChanged?.Invoke(xStatus);
                QueueEvent(new XBusStatusChangedEvent(
                    xStatus.EmergencyStop,
                    xStatus.TrackOff,
                    xStatus.ShortCircuit,
                    xStatus.Programming));
                _logger.LogDebug("XBus Status: EmergencyStop={EmergencyStop}, TrackOff={TrackOff}, ShortCircuit={ShortCircuit}, Programming={Programming}", xStatus.EmergencyStop, xStatus.TrackOff, xStatus.ShortCircuit, xStatus.Programming);
            }

            // Parse LocoInfo response
            if (Z21MessageParser.TryParseLocoInfo(content, out var locoInfo) && locoInfo != null)
            {
                // Z21 is responding - mark as connected
                SetConnectedIfNotAlready();

                OnLocoInfoChanged?.Invoke(locoInfo);
                QueueEvent(new LocomotiveInfoChangedEvent(
                    locoInfo.Address,
                    locoInfo.Speed,
                    locoInfo.IsForward,
                    locoInfo.IsF0On,
                    locoInfo.GetFunction(1),
                    locoInfo.GetFunction(2),
                    locoInfo.GetFunction(3),
                    locoInfo.GetFunction(4),
                    locoInfo.GetFunction(5),
                    locoInfo.GetFunction(6),
                    locoInfo.GetFunction(7),
                    locoInfo.GetFunction(8),
                    locoInfo.GetFunction(9),
                    locoInfo.GetFunction(10),
                    locoInfo.GetFunction(11),
                    locoInfo.GetFunction(12),
                    locoInfo.GetFunction(13),
                    locoInfo.GetFunction(14),
                    locoInfo.GetFunction(15),
                    locoInfo.GetFunction(16),
                    locoInfo.GetFunction(17),
                    locoInfo.GetFunction(18),
                    locoInfo.GetFunction(19),
                    locoInfo.GetFunction(20)));
                _logger.LogInformation("Loco Info: {LocoInfo}", locoInfo);
            }

            // Parse LAN_X_GET_VERSION response (0x63) - some Z21 firmware only send this instead of LAN_GET_SERIAL_NUMBER / LAN_GET_HWINFO
            if (Z21MessageParser.TryParseLanXGetVersionResponse(content, out var xbusVer, out var cmdstId))
            {
                SetConnectedIfNotAlready();
                UpdateAndPublishVersionInfo(versionInfo =>
                {
                    // Preserve existing SerialNumber/HardwareTypeCode if already set; otherwise encode X-Bus version in FirmwareVersionCode for display.
                    if (versionInfo.SerialNumber == 0 && versionInfo.HardwareTypeCode == 0)
                    {
                        versionInfo.FirmwareVersionCode = xbusVer; // Display as V0.xx (e.g. V0.40 for xbusVer=0x40)
                        _logger.LogInformation("Z21 LAN_X_GET_VERSION: X-Bus 0x{XBusVer:X2}, CMDST_ID 0x{CmdstId:X4}", xbusVer, cmdstId);
                    }
                });
            }

            if (Z21MessageParser.TryParseTurnoutInfo(content, out var turnoutInfo) && turnoutInfo != null)
            {
                SetConnectedIfNotAlready();
                QueueEvent(new TurnoutInfoChangedEvent(
                    turnoutInfo.FunctionAddress,
                    turnoutInfo.OutputPosition,
                    Guid.NewGuid(),
                    turnoutInfo.IsSwitched));
            }

            return;
        }

        // Parse SystemState (0x84) - separate from RBusFeedback!
        if (Z21MessageParser.IsSystemState(content))
        {
            if (Z21MessageParser.TryParseSystemState(content, out var mainCurrent, out var progCurrent, out var filteredMainCurrent, out var temperature, out var supplyVoltage, out var vccVoltage, out var centralState, out var centralStateEx))
            {
                // Z21 is responding - mark as connected
                SetConnectedIfNotAlready();

                CurrentSystemState = new SystemState
                {
                    MainCurrent = mainCurrent,
                    ProgCurrent = progCurrent,
                    FilteredMainCurrent = filteredMainCurrent,
                    Temperature = temperature,
                    SupplyVoltage = supplyVoltage,
                    VccVoltage = vccVoltage,
                    CentralState = centralState,
                    CentralStateEx = centralStateEx
                };

                _logger.LogInformation("SystemState received: MainCurrent={MainCurrent}mA, Temp={Temp}C, Voltage={Voltage}mV",
                    mainCurrent, temperature, supplyVoltage);
                OnSystemStateChanged?.Invoke(CurrentSystemState);
                QueueEvent(new SystemStateChangedEvent(
                    CurrentSystemState.MainCurrent,
                    CurrentSystemState.ProgCurrent,
                    CurrentSystemState.FilteredMainCurrent,
                    CurrentSystemState.Temperature,
                    CurrentSystemState.SupplyVoltage,
                    CurrentSystemState.VccVoltage,
                    CurrentSystemState.CentralState,
                    CurrentSystemState.CentralStateEx));
            }
            else
            {
                _logger.LogWarning("Failed to parse SystemState packet");
            }
            return;
        }

        // Parse RBusFeedback (0x80) - occupancy detection
        if (Z21MessageParser.IsRBusFeedback(content))
        {
            if (!Z21FeedbackParser.IsValidDataChanged(content))
            {
                LogMalformedFeedback(_logger, content.Length, null);
                return;
            }

            var groupNumber = Z21FeedbackParser.GetGroupNumber(content);
            var activeInPorts = Z21FeedbackParser.ExtractAllInPorts(content).ToHashSet();
            int[] changedInPorts;
            (int InPort, Guid CorrelationId)[] stationaryReconnectPorts = [];
            bool isFirstReportForGroup;
            bool isReconnectSync;
            long reportEpoch;
            long groupUpdateSeq;
            lock (_feedbackStateSync)
            {
                if (!_acceptingRBusReports)
                {
                    return;
                }

                reportEpoch = _feedbackConnectionEpoch;
                _feedbackStatesByGroup.TryGetValue(groupNumber, out var existingState);
                var previousState = existingState is null ? [] : existingState.ToHashSet();

                if (isReconnectSync = _reconnectSyncPendingGroups.Remove(groupNumber))
                {
                    stationaryReconnectPorts = activeInPorts
                        .Where(previousState.Contains)
                        .Order()
                        .Select(inPort => (
                            inPort,
                            _activeRisingCorrelationIds.TryGetValue(inPort, out var existingCorr)
                                ? existingCorr
                                : Guid.NewGuid()))
                        .ToArray();
                }

                // Dispatch rising edges before falling edges within one report so shared logical
                // InPorts never dip transiently to Clear when occupancy moves between two channels.
                changedInPorts = activeInPorts
                    .Union(previousState)
                    .Where(inPort => activeInPorts.Contains(inPort) != previousState.Contains(inPort))
                    .OrderByDescending(activeInPorts.Contains)
                    .ThenBy(inPort => inPort)
                    .ToArray();

                // Publish the current group bitmask immediately so concurrent source remapping /
                // SeedInitialOccupancy reads live hardware state rather than a stale clear snapshot.
                groupUpdateSeq = ++_feedbackStateSequence;
                _hasAcceptedFeedbackOnAttempt = true;
                _feedbackStatesByGroup[groupNumber] = activeInPorts;
                _feedbackGroupUpdateSeq[groupNumber] = groupUpdateSeq;
                _freshFeedbackGroupsOnConnection.Add(groupNumber);
                isFirstReportForGroup = _reportedFeedbackGroups.Add(groupNumber);
            }

            foreach (var (inPort, stationaryCorrelationId) in stationaryReconnectPorts)
            {
                if (!IsFeedbackReportEpochCurrent(reportEpoch))
                {
                    RollbackUndeliveredFeedbackEdges(groupNumber, groupUpdateSeq, changedInPorts, activeInPorts, deliveredCount: 0);
                    return;
                }

                InvokeFeedbackSubscribers(
                    RBusStationaryOccupied,
                    nameof(RBusStationaryOccupied),
                    handler => handler(inPort, stationaryCorrelationId, reportEpoch));
            }

            var deliveredCount = 0;
            var loopExitedNormally = false;
            var previousReportEpoch = t_activeRBusReportEpoch;
            t_activeRBusReportEpoch = reportEpoch;
            try
            {
                for (var i = 0; i < changedInPorts.Length; i++)
                {
                    if (!IsFeedbackReportEpochCurrent(reportEpoch))
                    {
                        RollbackUndeliveredFeedbackEdges(groupNumber, groupUpdateSeq, changedInPorts, activeInPorts, deliveredCount);
                        loopExitedNormally = true;
                        return;
                    }

                    var inPort = changedInPorts[i];
                    var isActive = activeInPorts.Contains(inPort);
                    if (isActive)
                    {
                        var feedback = new FeedbackResult(content, inPort);
                        lock (_feedbackStateSync)
                        {
                            _activeRisingCorrelationIds[inPort] = feedback.CorrelationId;
                        }

                        InvokeFeedbackSubscribers(
                            Received,
                            nameof(Received),
                            handler => handler(feedback));
                    }
                    else
                    {
                        lock (_feedbackStateSync)
                        {
                            _activeRisingCorrelationIds.Remove(inPort);
                        }

                        var releaseCorrelation = Guid.NewGuid();
                        InvokeFeedbackSubscribers(
                            FeedbackReleased,
                            nameof(FeedbackReleased),
                            handler => handler(inPort, releaseCorrelation));
                    }

                    deliveredCount = i + 1;

                    _logger.LogDebug(
                        "R-Bus Feedback changed: InPort={InPort}, IsActive={IsActive}",
                        inPort,
                        isActive);
                }

                loopExitedNormally = true;
            }
            finally
            {
                t_activeRBusReportEpoch = previousReportEpoch;
                if (!loopExitedNormally)
                {
                    RollbackUndeliveredFeedbackEdges(groupNumber, groupUpdateSeq, changedInPorts, activeInPorts, deliveredCount);
                }
            }

            if ((isFirstReportForGroup || isReconnectSync) && IsFeedbackReportEpochCurrent(reportEpoch))
            {
                InvokeFeedbackSubscribers(
                    RBusGroupSnapshotReceived,
                    nameof(RBusGroupSnapshotReceived),
                    handler => handler(groupNumber, activeInPorts, reportEpoch));
            }

            return;
        }

        // Parse serial number response
        if (Z21MessageParser.IsSerialNumber(content))
        {
            if (Z21MessageParser.TryParseSerialNumber(content, out var serialNumber))
            {
                // Z21 is responding - mark as connected
                SetConnectedIfNotAlready();

                UpdateAndPublishVersionInfo(versionInfo => versionInfo.SerialNumber = serialNumber);
                _logger.LogInformation("Z21 Serial Number: {SerialNumber}", serialNumber);
            }
            return;
        }

        // Parse hardware info response
        if (Z21MessageParser.IsHwInfo(content))
        {
            if (Z21MessageParser.TryParseHwInfo(content, out var hwType, out var fwVersion))
            {
                UpdateAndPublishVersionInfo(versionInfo =>
                {
                    versionInfo.HardwareTypeCode = hwType;
                    versionInfo.FirmwareVersionCode = fwVersion;
                });
                var versionInfo = VersionInfo;
                if (versionInfo != null)
                {
                    _logger.LogInformation("Z21 Hardware: {HwType}, Firmware: {FwVersion}", versionInfo.HardwareType, versionInfo.FirmwareVersion);
                }
            }
            return;
        }

        _logger.LogWarning("Unknown message: {Payload}", Z21Protocol.ToHex(content));
    }

    private void InvokeFeedbackSubscribers<TDelegate>(
        TDelegate? multicast,
        string eventName,
        Action<TDelegate> invoke)
        where TDelegate : Delegate
    {
        foreach (var subscriber in Delegate.EnumerateInvocationList(multicast))
        {
            try
            {
                invoke(subscriber);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogFeedbackSubscriberFailed(_logger, eventName, ex);
            }
        }
    }

    private void RollbackUndeliveredFeedbackEdges(
        int groupNumber,
        long groupUpdateSeq,
        int[] changedInPorts,
        HashSet<int> activeInPorts,
        int deliveredCount)
    {
        lock (_feedbackStateSync)
        {
            if (_feedbackGroupUpdateSeq.GetValueOrDefault(groupNumber) != groupUpdateSeq
                || !_feedbackStatesByGroup.TryGetValue(groupNumber, out var groupState))
            {
                return;
            }

            for (var i = deliveredCount; i < changedInPorts.Length; i++)
            {
                var port = changedInPorts[i];
                if (activeInPorts.Contains(port))
                {
                    // Revert undelivered rising edges so reconnect treats them as fresh rising edges.
                    groupState.Remove(port);
                    _activeRisingCorrelationIds.Remove(port);
                }
                else
                {
                    // Keep undelivered falling edges occupied so reconnect does not emit false counts.
                    groupState.Add(port);
                }
            }
        }
    }
    #endregion
}
