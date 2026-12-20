// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using System.Diagnostics;
using Common.Events;
using Common.Extension;
using Contracts.Runtime;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Moba.SharedUI.Service;
using Moba.SharedUI.ViewModel;

/// <summary>
/// MainWindowViewModel - runtime-backed Z21 connection, status and telemetry projection.
/// </summary>
public partial class MainWindowViewModel
{
    #region Z21 Telemetry
    private static readonly TimeSpan DefaultPendingTrackPowerTimeout = TimeSpan.FromSeconds(5);
    private MobaRuntimeSnapshot _latestRuntimeSnapshot = MobaRuntimeSnapshot.Empty;
    private bool? _pendingTrackPowerTarget;
    private bool _pendingTrackPowerAwaitingNewPowerReport;
    private int _supersededTrackPowerOnCount;
    private int _supersededTrackPowerOffCount;
    private int _inFlightTrackPowerSends;
    private bool _hasSupersededTrackPowerSend;
    private bool? _failedTrackPowerExpectedState;
    private bool _failedTrackPowerRequiresPowerChange;
    private bool _hasCurrentTrackPowerRequestSpecificError;
    private bool _suppressRetainedTrackPowerErrorStatusText;
    private int _pendingTrackPowerGeneration;
    private long _pendingTrackPowerTimestamp;
    private readonly Lock _trackPowerCancellationLock = new();
    private readonly List<(int Generation, System.Action Cancel)> _inFlightTrackPowerCancellations = [];

    /// <summary>
    /// Gets the pending track-power target when a command is awaiting confirmation, or <see cref="IsTrackPowerOn"/> when settled.
    /// </summary>
    public bool PendingOrReportedTrackPowerOn => _pendingTrackPowerTarget ?? IsTrackPowerOn;

    internal TimeSpan PendingTrackPowerTimeout { get; set; } = DefaultPendingTrackPowerTimeout;
    internal Func<TimeSpan, Task> TrackPowerTimeoutDelayAsync { get; set; } = static timeout => Task.Delay(timeout);

    /// <summary>
    /// Main current in mA (from Z21 SystemState).
    /// </summary>
    [ObservableProperty]
    public partial int MainCurrent { get; private set; }

    /// <summary>
    /// Temperature in Celsius (from Z21 SystemState).
    /// </summary>
    [ObservableProperty]
    public partial int Temperature { get; private set; }

    /// <summary>
    /// Supply voltage in mV (from Z21 SystemState).
    /// </summary>
    [ObservableProperty]
    public partial int SupplyVoltage { get; private set; }

    /// <summary>
    /// True when the latest track-power command failed and telemetry has not yet confirmed a recovery.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Z21StatusDisplayText))]
    [NotifyPropertyChangedFor(nameof(Z21StatusTooltipText))]
    [NotifyPropertyChangedFor(nameof(Z21StatusAccessibleName))]
    public partial bool HasTrackPowerCommandError { get; private set; }

    /// <summary>
    /// Operator-facing detail for an unconfirmed or failed track-power command when <see cref="StatusText"/>
    /// still reflects connection state.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Z21StatusDisplayText))]
    [NotifyPropertyChangedFor(nameof(Z21StatusTooltipText))]
    [NotifyPropertyChangedFor(nameof(Z21StatusAccessibleName))]
    public partial string TrackPowerCommandErrorDetail { get; private set; } = string.Empty;

    private string EffectiveZ21StatusText =>
        _suppressRetainedTrackPowerErrorStatusText
        && StatusText.StartsWith("Track power error:", StringComparison.OrdinalIgnoreCase)
            ? (IsConnected ? "Connected" : "Disconnected")
            : StatusText;

    /// <summary>
    /// Compact Z21 status bar text, surfacing unconfirmed or failed track-power requests even when
    /// <see cref="StatusText"/> has not changed.
    /// </summary>
    public string Z21StatusDisplayText =>
        HasTrackPowerCommandError && !EffectiveZ21StatusText.StartsWith("Track power error:", StringComparison.OrdinalIgnoreCase)
            ? TrackPowerCommandErrorDetail
            : EffectiveZ21StatusText;

    /// <summary>
    /// Tooltip for the Z21 status indicator, combining connection status and any unconfirmed track-power failure.
    /// </summary>
    public string Z21StatusTooltipText =>
        HasTrackPowerCommandError && !EffectiveZ21StatusText.StartsWith("Track power error:", StringComparison.OrdinalIgnoreCase)
            ? $"{EffectiveZ21StatusText} - {TrackPowerCommandErrorDetail}"
            : EffectiveZ21StatusText;

    /// <summary>
    /// VCC voltage in mV (from Z21 SystemState).
    /// </summary>
    [ObservableProperty]
    public partial int VccVoltage { get; private set; }
    #endregion

    #region Z21 Connection Commands
    [RelayCommand(CanExecute = nameof(CanConnect))]
    private async Task ConnectAsync()
    {
        await _runtimeConnection.ConnectAsync().ConfigureAwait(false);
    }

    [RelayCommand(CanExecute = nameof(CanDisconnect))]
    private async Task DisconnectAsync()
    {
        await _runtimeConnection.DisconnectAsync().ConfigureAwait(false);
    }

    [RelayCommand]
    private async Task SimulateFeedback()
    {
        if (!int.TryParse(SimulateInPort, out var inPort))
        {
            StatusText = "Invalid InPort number";
            return;
        }

        await _runtimeCommandGateway.SimulateFeedbackAsync(inPort).ConfigureAwait(false);
    }

    /// <summary>
    /// Raised after a runtime snapshot or failed track-power switch request so the status bar switch
    /// resynchronizes with <see cref="IsTrackPowerOn"/> even when that boolean stayed unchanged.
    /// </summary>
    public event EventHandler? TrackPowerSwitchSyncRequested;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Setting track power to {TurnOn} failed")]
    private static partial void LogSetTrackPowerFailed(ILogger logger, bool turnOn, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Pending track power expiry watcher failed")]
    private static partial void LogPendingTrackPowerExpiryFailed(ILogger logger, Exception exception);

    [RelayCommand(CanExecute = nameof(CanToggleTrackPower), AllowConcurrentExecutions = true)]
    private async Task SetTrackPowerAsync(bool turnOn)
    {
        if (_pendingTrackPowerTarget == turnOn)
        {
            return;
        }

        var replacedPending = false;
        if (_pendingTrackPowerTarget is { } previousPending)
        {
            replacedPending = true;
            if (previousPending)
            {
                _supersededTrackPowerOnCount++;
            }
            else
            {
                _supersededTrackPowerOffCount++;
            }
        }

        _hasCurrentTrackPowerRequestSpecificError = false;
        _hasSupersededTrackPowerSend = replacedPending || _inFlightTrackPowerSends > 0;
        var generation = ++_pendingTrackPowerGeneration;
        if (replacedPending)
        {
            CancelInFlightTrackPowerCommands(generation - 1);
        }
        _pendingTrackPowerTarget = turnOn;
        _pendingTrackPowerAwaitingNewPowerReport = replacedPending && IsConnected && IsTrackPowerOn == turnOn;
        _pendingTrackPowerTimestamp = Stopwatch.GetTimestamp();
        OnPropertyChanged(nameof(PendingOrReportedTrackPowerOn));
        _inFlightTrackPowerSends++;
        ExpirePendingTrackPowerAsync(generation, PendingTrackPowerTimeout)
            .Observe(ex => LogPendingTrackPowerExpiryFailed(_logger, ex));

        using var cancellationTokenSource = new CancellationTokenSource();
        var ctsDisposed = false;
        void CancelCommand()
        {
            if (Volatile.Read(ref ctsDisposed))
            {
                return;
            }

            try
            {
                cancellationTokenSource.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        var cancellationEntry = (Generation: generation, Cancel: (System.Action)CancelCommand);
        lock (_trackPowerCancellationLock)
        {
            _inFlightTrackPowerCancellations.Add(cancellationEntry);
        }

        try
        {
            await _runtimeCommandGateway.SetTrackPowerAsync(turnOn, cancellationTokenSource.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            if (_pendingTrackPowerGeneration == generation)
            {
                SetTrackPowerCommandError(turnOn, isTimeout: false);
                ClearPendingTrackPowerState();
                RaiseTrackPowerSwitchSyncRequested();
            }
            throw;
        }
        catch (Exception ex)
        {
            LogSetTrackPowerFailed(_logger, turnOn, ex);
            if (_pendingTrackPowerGeneration == generation)
            {
                SetTrackPowerCommandError(turnOn, isTimeout: false);
                ClearPendingTrackPowerState();
                RaiseTrackPowerSwitchSyncRequested();
            }
            throw;
        }
        finally
        {
            Volatile.Write(ref ctsDisposed, true);
            lock (_trackPowerCancellationLock)
            {
                _inFlightTrackPowerCancellations.Remove(cancellationEntry);
            }
            _inFlightTrackPowerSends = Math.Max(0, _inFlightTrackPowerSends - 1);
        }
    }

    private void CancelInFlightTrackPowerCommands(int? maxGeneration = null)
    {
        List<System.Action> toCancel;
        lock (_trackPowerCancellationLock)
        {
            toCancel = [];
            foreach (var (generation, cancel) in _inFlightTrackPowerCancellations)
            {
                if (maxGeneration is null || generation <= maxGeneration.Value)
                {
                    toCancel.Add(cancel);
                }
            }
        }

        foreach (var cancel in toCancel)
        {
            cancel();
        }
    }

    private void SetTrackPowerCommandError(bool requestedPowerOn, bool isTimeout, bool requiresPowerChange = false)
    {
        _failedTrackPowerExpectedState = requestedPowerOn;
        _failedTrackPowerRequiresPowerChange = requiresPowerChange;
        _hasCurrentTrackPowerRequestSpecificError = !isTimeout;
        TrackPowerCommandErrorDetail = (requestedPowerOn, isTimeout) switch
        {
            (true, true) => "Power on not confirmed",
            (false, true) => "Power off not confirmed",
            (true, false) => "Power on failed",
            (false, false) => "Power off failed"
        };
        HasTrackPowerCommandError = true;
    }

    private void ClearTrackPowerCommandError()
    {
        _failedTrackPowerExpectedState = null;
        _failedTrackPowerRequiresPowerChange = false;
        _hasCurrentTrackPowerRequestSpecificError = false;
        SetSuppressRetainedTrackPowerErrorStatusText(StatusText.StartsWith("Track power error:", StringComparison.OrdinalIgnoreCase));
        HasTrackPowerCommandError = false;
        TrackPowerCommandErrorDetail = string.Empty;
    }

    private void SetSuppressRetainedTrackPowerErrorStatusText(bool suppress)
    {
        if (_suppressRetainedTrackPowerErrorStatusText == suppress)
        {
            return;
        }

        _suppressRetainedTrackPowerErrorStatusText = suppress;
        OnPropertyChanged(nameof(Z21StatusDisplayText));
        OnPropertyChanged(nameof(Z21StatusTooltipText));
        OnPropertyChanged(nameof(Z21StatusAccessibleName));
    }

    private void ClearPendingTrackPowerState()
    {
        var previousTarget = _pendingTrackPowerTarget;
        _pendingTrackPowerTarget = null;
        _pendingTrackPowerAwaitingNewPowerReport = false;
        _supersededTrackPowerOnCount = 0;
        _supersededTrackPowerOffCount = 0;
        _hasSupersededTrackPowerSend = false;
        _hasCurrentTrackPowerRequestSpecificError = false;
        _pendingTrackPowerGeneration++;
        if (previousTarget is not null)
        {
            OnPropertyChanged(nameof(PendingOrReportedTrackPowerOn));
        }
    }

    private void ExpirePendingTrackPower(bool pendingTarget)
    {
        CancelInFlightTrackPowerCommands();
        if (!IsConnected || IsTrackPowerOn != pendingTarget || _pendingTrackPowerAwaitingNewPowerReport)
        {
            if (!_hasCurrentTrackPowerRequestSpecificError)
            {
                SetTrackPowerCommandError(
                    pendingTarget,
                    isTimeout: true,
                    requiresPowerChange: _pendingTrackPowerAwaitingNewPowerReport);
            }
        }
        else if (!HasTrackPowerCommandError)
        {
            ClearTrackPowerCommandError();
        }

        ClearPendingTrackPowerState();
    }

    private async Task ExpirePendingTrackPowerAsync(int generation, TimeSpan timeout)
    {
        await TrackPowerTimeoutDelayAsync(timeout).ConfigureAwait(false);
        void ExpireOnUi()
        {
            if (_isShuttingDown
                || _pendingTrackPowerGeneration != generation
                || _pendingTrackPowerTarget is not { } expiredTarget)
            {
                return;
            }

            ExpirePendingTrackPower(expiredTarget);
            RaiseTrackPowerSwitchSyncRequested();
        }

        if (_uiDispatcher is not null)
        {
            _uiDispatcher.InvokeOnUi(ExpireOnUi);
        }
        else
        {
            ExpireOnUi();
        }
    }

    /// <summary>
    /// Applies the position of the status bar's track power switch. The switch also follows the runtime
    /// snapshots, so a position that already matches <see cref="IsTrackPowerSwitchOn"/> is that synchronization
    /// and sends no command.
    /// </summary>
    [RelayCommand]
    private void ApplyTrackPowerSwitch(bool isOn)
    {
        if (isOn == IsTrackPowerSwitchOn)
        {
            if (_pendingTrackPowerTarget is { } pending && isOn != pending)
            {
                if (SetTrackPowerCommand.CanExecute(isOn))
                {
                    SetTrackPowerCommand.Execute(isOn);
                }
                else
                {
                    RaiseTrackPowerSwitchSyncRequested();
                }
            }
            return;
        }

        if (SetTrackPowerCommand.CanExecute(isOn))
        {
            SetTrackPowerCommand.Execute(isOn);
        }
        else if (_pendingTrackPowerTarget is null)
        {
            RaiseTrackPowerSwitchSyncRequested();
        }
    }

    private bool CanConnect() => !IsConnected;
    private bool CanDisconnect() => IsConnected;
    private bool CanToggleTrackPower() => IsTrackPowerControlEnabled;

    /// <summary>
    /// Refreshes Z21 status explicitly (called when window is activated).
    /// </summary>
    [RelayCommand]
    private void RefreshZ21Status()
    {
        // Trigger a status update request to the Z21
        if (IsConnected)
        {
            _runtimeConnection.RequestSystemStateAsync()
                .Observe(ex => _logger.LogWarning(ex, "Requesting Z21 system state failed"));
        }
    }
    #endregion

    #region Runtime Snapshot Projection
    private void OnRuntimeSnapshotChanged(RuntimeSnapshotChangedEvent e)
    {
        if (_isShuttingDown)
        {
            return;
        }

        ApplyRuntimeSnapshot(e.Snapshot);
    }

    private void ApplyRuntimeSnapshot(MobaRuntimeSnapshot snapshot)
    {
        if (_isShuttingDown)
        {
            return;
        }

        var previousProjectId = _latestRuntimeSnapshot.ProjectId;
        var previousConnected = IsConnected;
        var previousTrackPowerOn = IsTrackPowerOn;
        var previousSwitchOn = IsTrackPowerSwitchOn;
        var previousPendingOrReportedOn = PendingOrReportedTrackPowerOn;
        var previousShortCircuit = _isShortCircuitActive;
        var previousControlEnabled = IsTrackPowerControlEnabled;
        var previousStatusText = StatusText;

        SuppressOperatingStateRecompute = true;
        try
        {
            _latestRuntimeSnapshot = snapshot;
            var status = RuntimeSnapshotProjector.ProjectStatus(snapshot);
            if (status.StatusText.StartsWith("Track power error:", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(status.StatusText, previousStatusText, StringComparison.Ordinal)
                && _pendingTrackPowerTarget is not null
                && _hasSupersededTrackPowerSend)
            {
                // Suppress before assigning StatusText so UI bindings never see a transient stale error.
                _suppressRetainedTrackPowerErrorStatusText = true;
            }
            IsConnected = status.IsConnected;
            IsTrackPowerOn = status.IsTrackPowerOn;
            StatusText = status.StatusText;
            SerialNumber = status.SerialNumber;
            FirmwareVersion = status.FirmwareVersion;
            HardwareType = status.HardwareType;
            MainCurrent = status.MainCurrent;
            Temperature = status.Temperature;
            SupplyVoltage = status.SupplyVoltage;
            VccVoltage = status.VccVoltage;

            _isZ21Connecting = status.IsZ21Connecting;
            _hasSeenSuccessfulZ21Connection = status.HasSeenSuccessfulConnection;
            _isManualDisconnectRequested = status.IsManualDisconnectRequested;
            _isEmergencyStopActive = status.IsEmergencyStopActive;
            _isShortCircuitActive = status.IsShortCircuitActive;
            _isProgrammingModeActive = status.IsProgrammingModeActive;
            _lastFailSafeReason = status.LastFailSafeReason;
            _lastFailSafeAt = status.LastFailSafeAt;
            IsOperatorAckRequired = status.IsOperatorAckRequired;

            ApplyJourneyRuntimeSnapshots(snapshot.JourneyStates);
        }
        finally
        {
            SuppressOperatingStateRecompute = false;
        }

        NotifyRuntimeCommandStatesChanged();
        RecomputeOperatingState();
        if (IsTrackPowerSwitchOn != previousSwitchOn)
        {
            OnPropertyChanged(nameof(IsTrackPowerSwitchOn));
        }
        if (PendingOrReportedTrackPowerOn != previousPendingOrReportedOn)
        {
            OnPropertyChanged(nameof(PendingOrReportedTrackPowerOn));
        }

        var isTrackPowerErrorStatus = StatusText.StartsWith("Track power error:", StringComparison.OrdinalIgnoreCase);
        var hasNewErrorStatus = isTrackPowerErrorStatus
            && !string.Equals(StatusText, previousStatusText, StringComparison.Ordinal);
        var treatNewErrorStatusAsCurrent = hasNewErrorStatus
            && (_pendingTrackPowerTarget is null || !_hasSupersededTrackPowerSend);
        var powerStateChanged = IsTrackPowerOn != previousTrackPowerOn;
        var projectChanged = snapshot.ProjectId != previousProjectId;
        if (projectChanged)
        {
            CancelInFlightTrackPowerCommands();
        }

        var connectionOrProjectChanged = !IsConnected
            || IsConnected != previousConnected
            || projectChanged;

        var consumedSupersededReport = false;
        if (powerStateChanged && _pendingTrackPowerTarget is not null)
        {
            if (IsTrackPowerOn && _supersededTrackPowerOnCount > 0)
            {
                _supersededTrackPowerOnCount--;
                consumedSupersededReport = true;
            }
            else if (!IsTrackPowerOn && _supersededTrackPowerOffCount > 0)
            {
                _supersededTrackPowerOffCount--;
                consumedSupersededReport = true;
            }
        }

        var pendingSupersededSameTarget = _pendingTrackPowerTarget switch
        {
            true => _supersededTrackPowerOnCount > 0,
            false => _supersededTrackPowerOffCount > 0,
            null => false
        };
        var confirmedPendingTarget = _pendingTrackPowerTarget is { } activeTarget
            && IsConnected
            && IsTrackPowerOn == activeTarget
            && (!_pendingTrackPowerAwaitingNewPowerReport || powerStateChanged)
            && !consumedSupersededReport
            && !pendingSupersededSameTarget;
        var failedTargetConfirmed = _failedTrackPowerExpectedState is { } expectedState
            && IsConnected
            && IsTrackPowerOn == expectedState
            && (!_failedTrackPowerRequiresPowerChange || powerStateChanged);

        if (treatNewErrorStatusAsCurrent)
        {
            SetSuppressRetainedTrackPowerErrorStatusText(false);
            if (_pendingTrackPowerTarget is { } activeErrorTarget)
            {
                _failedTrackPowerExpectedState = activeErrorTarget;
                TrackPowerCommandErrorDetail = StatusText;
            }
            else if (string.IsNullOrEmpty(TrackPowerCommandErrorDetail) || _failedTrackPowerExpectedState is null)
            {
                TrackPowerCommandErrorDetail = StatusText;
            }
            _failedTrackPowerRequiresPowerChange = false;
            _hasCurrentTrackPowerRequestSpecificError = true;
            HasTrackPowerCommandError = true;
        }
        else if (hasNewErrorStatus)
        {
            // Ignore uncorrelated error snapshots while a superseded concurrent send was overlapping the active target.
            SetSuppressRetainedTrackPowerErrorStatusText(true);
        }
        else if (connectionOrProjectChanged
            || (powerStateChanged && _failedTrackPowerExpectedState is null)
            || confirmedPendingTarget
            || failedTargetConfirmed
            || (!isTrackPowerErrorStatus && _failedTrackPowerExpectedState is null))
        {
            ClearTrackPowerCommandError();
        }
        else if (!isTrackPowerErrorStatus)
        {
            SetSuppressRetainedTrackPowerErrorStatusText(false);
        }

        if (_pendingTrackPowerTarget is { } pendingTarget)
        {
            if (powerStateChanged && IsTrackPowerOn != pendingTarget)
            {
                // A delayed opposite broadcast arrived (e.g., On while Off is pending); keep waiting for Off.
                _pendingTrackPowerAwaitingNewPowerReport = false;
            }

            var controlChanged = IsConnected != previousConnected
                || IsTrackPowerControlEnabled != previousControlEnabled;
            var blocked = !IsTrackPowerControlEnabled
                || (IsConnected && !previousShortCircuit && _isShortCircuitActive && pendingTarget)
                || treatNewErrorStatusAsCurrent;
            var expired = Stopwatch.GetElapsedTime(_pendingTrackPowerTimestamp) >= PendingTrackPowerTimeout;

            if (!confirmedPendingTarget && !projectChanged && !controlChanged && !blocked && !expired)
            {
                return;
            }

            if (expired && !confirmedPendingTarget)
            {
                ExpirePendingTrackPower(pendingTarget);
            }
            else
            {
                if (!confirmedPendingTarget)
                {
                    CancelInFlightTrackPowerCommands();
                }

                ClearPendingTrackPowerState();
            }
        }

        // Resynchronize after snapshots even when IsTrackPowerOn stayed unchanged (e.g., short circuit or gateway error).
        RaiseTrackPowerSwitchSyncRequested();
    }

    private void RaiseTrackPowerSwitchSyncRequested()
    {
        if (_isShuttingDown)
        {
            return;
        }

        TrackPowerSwitchSyncRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyJourneyRuntimeSnapshots(IReadOnlyDictionary<Guid, JourneyRuntimeSnapshot> journeyStates)
    {
        var journeyViewModels = SolutionViewModel?.Projects.SelectMany(project => project.Journeys)
            ?? Enumerable.Empty<JourneyViewModel>();

        foreach (var journeyVm in journeyViewModels)
        {
            if (journeyStates.TryGetValue(journeyVm.Id, out var snapshot))
            {
                journeyVm.UpdateFromRuntimeSnapshot(snapshot);
            }
            else
            {
                journeyVm.ResetRuntimeState();
            }
        }
    }

    private void NotifyRuntimeCommandStatesChanged()
    {
        ConnectCommand.NotifyCanExecuteChanged();
        DisconnectCommand.NotifyCanExecuteChanged();
        SetTrackPowerCommand.NotifyCanExecuteChanged();
        AcknowledgeOperatingStateCommand.NotifyCanExecuteChanged();
    }
    #endregion
}
