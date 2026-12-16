// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend;

using Common.Events;

using Microsoft.Extensions.Logging;

using Model;

using Network;

using Protocol;

using Service;

using System.Buffers.Binary;

public partial class Z21
{
    private static readonly Action<ILogger, int, Exception?> LogMalformedFeedback = LoggerMessage.Define<int>(
        LogLevel.Warning, new EventId(1, nameof(LogMalformedFeedback)), "Ignored a malformed R-Bus feedback packet of {Length} bytes");

    private static readonly Action<ILogger, int, int, int, Exception?> LogInvalidDatasetLength = LoggerMessage.Define<int, int, int>(
        LogLevel.Warning,
        new EventId(2, nameof(LogInvalidDatasetLength)),
        "Invalid or truncated Z21 dataset length {DatasetLength} at offset {Offset} in {TotalLength}-byte UDP packet");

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
        var sessionGeneration = Volatile.Read(ref _receiveSessionGeneration);
        var content = e.Buffer;
        if (content.Length < 4)
        {
            _logger.LogWarning("Short UDP packet received {Length} bytes: {Payload}", content.Length, Z21Protocol.ToHex(content));
            return;
        }

        // Z21 LAN Protocol §1.3: split single or concatenated datasets by DataLen.
        var offset = 0;
        while (offset + 4 <= content.Length)
        {
            if (Volatile.Read(ref _receiveSessionGeneration) != sessionGeneration)
            {
                return;
            }

            var datasetLength = (int)BinaryPrimitives.ReadUInt16LittleEndian(content.AsSpan(offset));
            if (datasetLength < 4 || offset + datasetLength > content.Length)
            {
                if (offset == 0)
                {
                    // Retain truncated/malformed single datagrams in the traffic monitor without decoding payloads.
                    _trafficMonitor.LogReceivedPacket(
                        content,
                        Z21Monitor.ParsePacketType(content),
                        $"Length: {content.Length} bytes");
                }

                LogInvalidDatasetLength(_logger, datasetLength, offset, content.Length, null);
                break;
            }

            var dataset = offset == 0 && datasetLength == content.Length
                ? content
                : content.AsSpan(offset, datasetLength).ToArray();
            ProcessUdpDataset(dataset, sessionGeneration);
            offset += datasetLength;
        }
    }

    private void ProcessUdpDataset(byte[] content, long sessionGeneration)
    {
        if (Volatile.Read(ref _receiveSessionGeneration) != sessionGeneration)
        {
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
                XBusStatus effectiveStatus;
                lock (_xBusStatusLock)
                {
                    if (Volatile.Read(ref _receiveSessionGeneration) != sessionGeneration)
                    {
                        return;
                    }

                    effectiveStatus = Z21MessageParser.MergeXBusStatus(content, xStatus, _lastKnownXBusStatus);
                    _lastKnownXBusStatus = effectiveStatus;
                }

                // Z21 is responding - mark as connected
                SetConnectedIfNotAlready(sessionGeneration);
                if (Volatile.Read(ref _receiveSessionGeneration) != sessionGeneration)
                {
                    return;
                }

                OnXBusStatusChanged?.Invoke(effectiveStatus);
                QueueEvent(new XBusStatusChangedEvent(
                    effectiveStatus.EmergencyStop,
                    effectiveStatus.TrackOff,
                    effectiveStatus.ShortCircuit,
                    effectiveStatus.Programming));
                _logger.LogDebug("XBus Status: EmergencyStop={EmergencyStop}, TrackOff={TrackOff}, ShortCircuit={ShortCircuit}, Programming={Programming}", effectiveStatus.EmergencyStop, effectiveStatus.TrackOff, effectiveStatus.ShortCircuit, effectiveStatus.Programming);
            }

            // Parse LocoInfo response
            if (Z21MessageParser.TryParseLocoInfo(content, out var locoInfo) && locoInfo != null)
            {
                // Z21 is responding - mark as connected
                SetConnectedIfNotAlready(sessionGeneration);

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
                SetConnectedIfNotAlready(sessionGeneration);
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
                SetConnectedIfNotAlready(sessionGeneration);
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
                lock (_xBusStatusLock)
                {
                    if (Volatile.Read(ref _receiveSessionGeneration) != sessionGeneration)
                    {
                        return;
                    }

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
                    _lastKnownXBusStatus = new XBusStatus(
                        CurrentSystemState.IsEmergencyStop,
                        !CurrentSystemState.IsTrackPowerOn,
                        CurrentSystemState.IsShortCircuit,
                        CurrentSystemState.IsProgrammingMode);
                }

                // Z21 is responding - mark as connected
                SetConnectedIfNotAlready(sessionGeneration);
                if (Volatile.Read(ref _receiveSessionGeneration) != sessionGeneration)
                {
                    return;
                }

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
            _feedbackStatesByGroup.TryGetValue(groupNumber, out var previousState);
            previousState ??= [];

            var changedInPorts = activeInPorts
                .Union(previousState)
                .Where(inPort => activeInPorts.Contains(inPort) != previousState.Contains(inPort))
                .Order();
            foreach (var inPort in changedInPorts)
            {
                var isActive = activeInPorts.Contains(inPort);
                var correlationId = Guid.NewGuid();
                if (isActive)
                {
                    var feedback = new FeedbackResult(content, inPort);
                    correlationId = feedback.CorrelationId;
                    Received?.Invoke(feedback);
                    QueueEvent(new FeedbackReceivedEvent(inPort, correlationId));
                }

                QueueEvent(new FeedbackStateChangedEvent(inPort, isActive, correlationId));
                _logger.LogDebug(
                    "R-Bus Feedback changed: InPort={InPort}, IsActive={IsActive}",
                    inPort,
                    isActive);
            }

            _feedbackStatesByGroup[groupNumber] = activeInPorts;
            return;
        }

        // Parse serial number response
        if (Z21MessageParser.IsSerialNumber(content))
        {
            if (Z21MessageParser.TryParseSerialNumber(content, out var serialNumber))
            {
                // Z21 is responding - mark as connected
                SetConnectedIfNotAlready(sessionGeneration);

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
    #endregion
}
