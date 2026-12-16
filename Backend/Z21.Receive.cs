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
    #region Message Receiving & Parsing
    /// <summary>
    /// Queues an event without blocking the UDP receiver.
    /// </summary>
    /// <typeparam name="TEvent">The event type</typeparam>
    /// <param name="event">The event instance to publish</param>
    private bool QueueEvent<TEvent>(TEvent @event) where TEvent : class, IEvent
    {
        return _eventPipeline.TryEnqueue(@event);
    }

    private bool QueueEventIfCurrent<TEvent>(TEvent @event, Func<bool> isStillCurrent, bool dropOnReconnect = true) where TEvent : class, IEvent
    {
        lock (_xBusStatusLock)
        {
            if (!isStillCurrent())
            {
                return false;
            }

            var expectedPublicationEpoch = dropOnReconnect ? Volatile.Read(ref _publicationEpoch) : (long?)null;
            if (_deferConnectionEstablishedEvent)
            {
                _deferredConnectPublications.Add(() => EnqueueWithOptionalEpoch(@event, expectedPublicationEpoch));
                return true;
            }

            return EnqueueWithOptionalEpoch(@event, expectedPublicationEpoch);
        }
    }

    private bool EnqueueWithOptionalEpoch<TEvent>(TEvent @event, long? expectedPublicationEpoch) where TEvent : class, IEvent =>
        expectedPublicationEpoch.HasValue
            ? _eventPipeline.TryEnqueue(@event, () => Volatile.Read(ref _publicationEpoch) == expectedPublicationEpoch.Value)
            : _eventPipeline.TryEnqueue(@event);

    private bool QueueCriticalEventIfCurrent<TEvent>(TEvent @event, Func<bool> isStillCurrent) where TEvent : class, IEvent
    {
        lock (_xBusStatusLock)
        {
            if (!isStillCurrent())
            {
                return false;
            }

            return _eventPipeline.TryEnqueueCritical(@event);
        }
    }

    private static void InvokeWhileCurrent<THandler>(
        THandler? multicast,
        Func<bool> isStillCurrent,
        Action<THandler> invoke) where THandler : Delegate
    {
        if (multicast == null)
        {
            return;
        }

        foreach (var single in multicast.GetInvocationList())
        {
            if (!isStillCurrent())
            {
                return;
            }

            invoke((THandler)single);
        }
    }

    private void UpdateAndPublishVersionInfo(Func<bool> isStillCurrent, Action<Z21VersionInfo> updateAction)
    {
        VersionInfo ??= new Z21VersionInfo();
        updateAction(VersionInfo);
        var versionInfo = VersionInfo;
        InvokeWhileCurrent(OnVersionInfoChanged, isStillCurrent, handler => handler(versionInfo));
        if (!isStillCurrent())
        {
            return;
        }

        QueueEventIfCurrent(new VersionInfoChangedEvent(
            versionInfo.SerialNumber,
            (int)versionInfo.HardwareTypeCode,
            (int)versionInfo.FirmwareVersionCode), isStillCurrent);
    }

    private void OnUdpReceived(object? sender, UdpReceivedEventArgs e)
    {
        if (!e.IsCurrentSession)
        {
            return;
        }

        var statusCacheEpoch = Volatile.Read(ref _statusCacheEpoch);
        var content = e.Buffer;
        if (content.Length < 4)
        {
            _logger.LogWarning("Short UDP packet received {Length} bytes: {Payload}", content.Length, Z21Protocol.ToHex(content));
            return;
        }

        // Z21 LAN Protocol §1.3: validate DataLen on every dataset (supports single and concatenated datasets).
        int offset = 0;
        while (offset + 4 <= content.Length)
        {
            if (!e.IsCurrentSession || Volatile.Read(ref _statusCacheEpoch) != statusCacheEpoch)
            {
                return;
            }

            int datasetLength = BinaryPrimitives.ReadUInt16LittleEndian(content.AsSpan(offset));
            if (datasetLength < 4 || offset + datasetLength > content.Length)
            {
                _logger.LogWarning("Invalid or truncated Z21 dataset length {DatasetLength} at offset {Offset} in {TotalLength}-byte UDP packet",
                    datasetLength, offset, content.Length);
                break;
            }

            var dataset = offset == 0 && datasetLength == content.Length
                ? content
                : content.AsSpan(offset, datasetLength).ToArray();
            ProcessUdpDataset(dataset, e, statusCacheEpoch);
            offset += datasetLength;
        }
    }

    private void ProcessUdpDataset(byte[] content, UdpReceivedEventArgs args, long statusCacheEpoch)
    {
        bool IsStillCurrent() => !_disposed && args.IsCurrentSession && Volatile.Read(ref _statusCacheEpoch) == statusCacheEpoch;

        // Log received packet to traffic monitor
        // Only call ParsePacketType when actually logging (deferred execution)
        _trafficMonitor.LogReceivedPacket(
                content,
                Z21Monitor.ParsePacketType(content),
                $"Length: {content.Length} bytes"
            );

        if (!IsStillCurrent())
        {
            return;
        }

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
                    if (!args.IsCurrentSession || Volatile.Read(ref _statusCacheEpoch) != statusCacheEpoch)
                    {
                        return;
                    }

                    effectiveStatus = Z21MessageParser.MergeXBusStatus(content, xStatus, _lastKnownXBusStatus);
                    _lastKnownXBusStatus = effectiveStatus;
                }

                // Z21 is responding - mark as connected
                SetConnectedIfNotAlready(IsStillCurrent);
                if (!IsStillCurrent())
                {
                    return;
                }

                InvokeWhileCurrent(OnXBusStatusChanged, IsStillCurrent, handler => handler(effectiveStatus));
                QueueEventIfCurrent(new XBusStatusChangedEvent(
                    effectiveStatus.EmergencyStop,
                    effectiveStatus.TrackOff,
                    effectiveStatus.ShortCircuit,
                    effectiveStatus.Programming), IsStillCurrent);
                _logger.LogDebug("XBus Status: EmergencyStop={EmergencyStop}, TrackOff={TrackOff}, ShortCircuit={ShortCircuit}, Programming={Programming}", effectiveStatus.EmergencyStop, effectiveStatus.TrackOff, effectiveStatus.ShortCircuit, effectiveStatus.Programming);
            }

            // Parse LocoInfo response
            if (Z21MessageParser.TryParseLocoInfo(content, out var locoInfo) && locoInfo != null)
            {
                // Z21 is responding - mark as connected
                SetConnectedIfNotAlready(IsStillCurrent);
                if (!IsStillCurrent())
                {
                    return;
                }

                InvokeWhileCurrent(OnLocoInfoChanged, IsStillCurrent, handler => handler(locoInfo));
                QueueEventIfCurrent(new LocomotiveInfoChangedEvent(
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
                    locoInfo.GetFunction(20)), IsStillCurrent);
                _logger.LogInformation("Loco Info: {LocoInfo}", locoInfo);
            }

            // Parse LAN_X_GET_VERSION response (0x63) - some Z21 firmware only send this instead of LAN_GET_SERIAL_NUMBER / LAN_GET_HWINFO
            if (Z21MessageParser.TryParseLanXGetVersionResponse(content, out var xbusVer, out var cmdstId))
            {
                SetConnectedIfNotAlready(IsStillCurrent);
                if (!IsStillCurrent())
                {
                    return;
                }

                UpdateAndPublishVersionInfo(IsStillCurrent, versionInfo =>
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
                SetConnectedIfNotAlready(IsStillCurrent);
                QueueEventIfCurrent(new TurnoutInfoChangedEvent(
                    turnoutInfo.FunctionAddress,
                    turnoutInfo.OutputPosition,
                    Guid.NewGuid(),
                    turnoutInfo.IsSwitched), IsStillCurrent);
            }

            return;
        }

        // Parse SystemState (0x84) - separate from RBusFeedback!
        if (Z21MessageParser.IsSystemState(content))
        {
            if (Z21MessageParser.TryParseSystemState(content, out var mainCurrent, out var progCurrent, out var filteredMainCurrent, out var temperature, out var supplyVoltage, out var vccVoltage, out var centralState, out var centralStateEx))
            {
                var nextState = new SystemState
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
                if (!IsStillCurrent())
                {
                    return;
                }

                // Z21 is responding - mark as connected
                SetConnectedIfNotAlready(IsStillCurrent);
                lock (_xBusStatusLock)
                {
                    if (!IsStillCurrent())
                    {
                        return;
                    }

                    CurrentSystemState = nextState;
                    _lastKnownXBusStatus = new XBusStatus(
                        nextState.IsEmergencyStop,
                        !nextState.IsTrackPowerOn,
                        nextState.IsShortCircuit,
                        nextState.IsProgrammingMode);
                }

                _logger.LogInformation("SystemState received: MainCurrent={MainCurrent}mA, Temp={Temp}C, Voltage={Voltage}mV",
                    mainCurrent, temperature, supplyVoltage);
                if (!IsStillCurrent())
                {
                    return;
                }

                InvokeWhileCurrent(OnSystemStateChanged, IsStillCurrent, handler => handler(nextState));
                QueueEventIfCurrent(new SystemStateChangedEvent(
                    nextState.MainCurrent,
                    nextState.ProgCurrent,
                    nextState.FilteredMainCurrent,
                    nextState.Temperature,
                    nextState.SupplyVoltage,
                    nextState.VccVoltage,
                    nextState.CentralState,
                    nextState.CentralStateEx), IsStillCurrent);
            }
            else
            {
                _logger.LogWarning("Failed to parse SystemState packet");
            }
            return;
        }

        // Parse RBusFeedback (0x80) - occupancy detection (Z21 LAN Protocol §7.1: always 15 bytes)
        if (Z21MessageParser.IsRBusFeedback(content))
        {
            if (content.Length != 15 || BinaryPrimitives.ReadUInt16LittleEndian(content) != 15)
            {
                _logger.LogWarning("Invalid R-Bus packet length {Length}: {Payload}", content.Length, Z21Protocol.ToHex(content));
                return;
            }

            var groupNumber = Z21FeedbackParser.GetGroupNumber(content);
            var activeInPorts = Z21FeedbackParser.ExtractAllInPorts(content).ToHashSet();
            (int InPort, bool IsActive, bool PublishRisingCounter, bool PublishState)[] feedbackUpdates;
            lock (_xBusStatusLock)
            {
                if (!IsStillCurrent())
                {
                    return;
                }

                ConfirmPhysicalEndpointTransitionLocked();
                _feedbackStatesByGroup.TryGetValue(groupNumber, out var previousPhysical);
                previousPhysical ??= [];
                _observedPhysicalPortsByGroup.TryGetValue(groupNumber, out var observedPhysical);
                observedPhysical ??= [];
                _publishedSessionFeedbackStatesByGroup.TryGetValue(groupNumber, out var sessionPublished);
                sessionPublished ??= [];

                // Emit physical rising edges AND retry/re-sync session state for all known ports in this group
                // (including steady-inactive ports across same-station reconnects and queue-saturated retries).
                feedbackUpdates = activeInPorts
                    .Union(previousPhysical)
                    .Union(observedPhysical)
                    .Order()
                    .Select(inPort =>
                    {
                        var isActive = activeInPorts.Contains(inPort);
                        var wasPhysical = previousPhysical.Contains(inPort);
                        var hasSessionState = sessionPublished.TryGetValue(inPort, out var publishedActive);
                        var publishRisingCounter = isActive && !wasPhysical;
                        var publishState = isActive != wasPhysical
                            || !hasSessionState
                            || publishedActive != isActive;
                        return (inPort, isActive, publishRisingCounter, publishState);
                    })
                    .Where(update => update.publishRisingCounter || update.publishState)
                    .ToArray();
            }

            foreach (var (inPort, isActive, publishRisingCounter, publishState) in feedbackUpdates)
            {
                if (!IsStillCurrent())
                {
                    return;
                }

                var correlationId = Guid.NewGuid();
                FeedbackResult? feedback = null;
                if (publishRisingCounter)
                {
                    feedback = new FeedbackResult(content, inPort);
                    correlationId = feedback.CorrelationId;
                }

                // Persist physical occupancy BEFORE invoking synchronous Received callbacks so a session
                // invalidation mid-callback never causes the same physical occupancy to double-count later.
                lock (_xBusStatusLock)
                {
                    if (!IsStillCurrent())
                    {
                        return;
                    }

                    if (!_feedbackStatesByGroup.TryGetValue(groupNumber, out var physicalState))
                    {
                        physicalState = [];
                        _feedbackStatesByGroup[groupNumber] = physicalState;
                    }

                    if (!_observedPhysicalPortsByGroup.TryGetValue(groupNumber, out var observedState))
                    {
                        observedState = [];
                        _observedPhysicalPortsByGroup[groupNumber] = observedState;
                    }

                    observedState.Add(inPort);
                    if (isActive)
                    {
                        physicalState.Add(inPort);
                    }
                    else
                    {
                        physicalState.Remove(inPort);
                    }
                }

                if (feedback != null)
                {
                    InvokeWhileCurrent(Received, IsStillCurrent, handler => handler(feedback));
                    QueueEventIfCurrent(new FeedbackReceivedEvent(inPort, correlationId), IsStillCurrent, dropOnReconnect: false);
                }

                if (publishState)
                {
                    lock (_xBusStatusLock)
                    {
                        if (!IsStillCurrent())
                        {
                            return;
                        }

                        if (_eventPipeline.TryEnqueue(new FeedbackStateChangedEvent(inPort, isActive, correlationId)))
                        {
                            if (!_publishedSessionFeedbackStatesByGroup.TryGetValue(groupNumber, out var sessionState))
                            {
                                sessionState = [];
                                _publishedSessionFeedbackStatesByGroup[groupNumber] = sessionState;
                            }

                            sessionState[inPort] = isActive;
                        }
                    }
                }

                _logger.LogDebug(
                    "R-Bus Feedback changed: InPort={InPort}, IsActive={IsActive}",
                    inPort,
                    isActive);
            }

            return;
        }

        // Parse serial number response
        if (Z21MessageParser.IsSerialNumber(content))
        {
            if (Z21MessageParser.TryParseSerialNumber(content, out var serialNumber))
            {
                // Z21 is responding - mark as connected
                SetConnectedIfNotAlready(IsStillCurrent);
                if (!IsStillCurrent())
                {
                    return;
                }

                UpdateAndPublishVersionInfo(IsStillCurrent, versionInfo => versionInfo.SerialNumber = serialNumber);
                _logger.LogInformation("Z21 Serial Number: {SerialNumber}", serialNumber);
            }
            return;
        }

        // Parse hardware info response
        if (Z21MessageParser.IsHwInfo(content))
        {
            if (Z21MessageParser.TryParseHwInfo(content, out var hwType, out var fwVersion))
            {
                if (!IsStillCurrent())
                {
                    return;
                }

                UpdateAndPublishVersionInfo(IsStillCurrent, versionInfo =>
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
