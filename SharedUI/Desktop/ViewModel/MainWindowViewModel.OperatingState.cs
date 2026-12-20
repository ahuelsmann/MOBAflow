// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Microsoft.Extensions.Logging;

using Moba.SharedUI.Desktop.Service;

using System.ComponentModel;
using System.Runtime.InteropServices;

/// <summary>
/// High-level operating states for the shell-wide status presentation.
/// This state is intentionally coarser than individual subsystem statuses.
/// </summary>
public enum OperatingStateKind
{
    Recovering,
    Normal,
    Degraded,
    FailSafe
}

/// <summary>
/// High-level track-power states for the desktop shell status bar pill.
/// </summary>
public enum TrackPowerStateKind
{
    Unknown,
    Off,
    On,
    ShortCircuit
}

/// <summary>
/// MainWindowViewModel - shell-wide operating state and fail-safe UI logic.
/// Aggregates subsystem status into a single operator-facing state for the status bar and InfoBar.
/// </summary>
public partial class MainWindowViewModel
{
    internal bool SuppressOperatingStateRecompute { get; set; }

    private bool _isZ21Connecting = true;
    private bool _hasSeenSuccessfulZ21Connection;
    private bool _isManualDisconnectRequested;
    private bool _isEmergencyStopActive;
    private bool _isShortCircuitActive;
    private bool _isProgrammingModeActive;
    private string _lastFailSafeReason = "Waiting for the Z21 connection.";
    private DateTimeOffset? _lastFailSafeAt;

    /// <summary>
    /// Current shell-wide operating state.
    /// </summary>
    [ObservableProperty]
    private OperatingStateKind _operatingState = OperatingStateKind.Recovering;

    /// <summary>
    /// Short operator-facing label shown in the status bar badge.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OperatingStateAccessibleName))]
    private string _operatingStateText = "Starting";

    /// <summary>
    /// Screen-reader accessible name for the shell operating-state badge.
    /// </summary>
    public string OperatingStateAccessibleName => $"Operating state: {OperatingStateText}";

    /// <summary>
    /// Short detail text shown next to the status badge.
    /// </summary>
    [ObservableProperty]
    private string _operatingStateDetailText = "Initializing services...";

    /// <summary>
    /// Glyph used in the operating state badge.
    /// </summary>
    [ObservableProperty]
    private string _operatingStateIconGlyph = "\uE895";

    /// <summary>
    /// Tooltip text for the status badge.
    /// </summary>
    [ObservableProperty]
    private string _operatingStateTooltipText = "Initializing services...";

    /// <summary>
    /// Indicates whether a non-empty detail text is available for inline display.
    /// </summary>
    [ObservableProperty]
    private bool _hasOperatingStateDetailText = true;

    /// <summary>
    /// Shows the contextual InfoBar in the shell when immediate operator attention is required.
    /// </summary>
    [ObservableProperty]
    private bool _showOperatingStateInfoBar;

    /// <summary>
    /// Title for the shell InfoBar.
    /// </summary>
    [ObservableProperty]
    private string _operatingStateInfoBarTitle = "Starting";

    /// <summary>
    /// Message for the shell InfoBar.
    /// </summary>
    [ObservableProperty]
    private string _operatingStateInfoBarMessage = "Initializing services...";

    /// <summary>
    /// True when the shell is in a latched fail-safe condition.
    /// </summary>
    [ObservableProperty]
    private bool _isFailSafeActive;

    /// <summary>
    /// True when the operator must explicitly re-arm the system after an unexpected interruption.
    /// </summary>
    [ObservableProperty]
    private bool _isOperatorAckRequired;

    /// <summary>
    /// True when critical control operations may be executed.
    /// </summary>
    [ObservableProperty]
    private bool _isOperationalControlEnabled;

    /// <summary>
    /// True when the user can toggle track power from the status bar switch or shortcuts.
    /// </summary>
    [ObservableProperty]
    public partial bool IsTrackPowerControlEnabled { get; private set; }

    /// <summary>
    /// Visual switch position for the status bar toggle: reflects connected track-power telemetry.
    /// </summary>
    public bool IsTrackPowerSwitchOn => IsConnected && IsTrackPowerOn;

    /// <summary>
    /// Current semantic state of the status bar Track Power pill.
    /// </summary>
    [ObservableProperty]
    public partial TrackPowerStateKind TrackPowerState { get; private set; } = TrackPowerStateKind.Unknown;

    /// <summary>
    /// Short operator-facing label shown in the status bar Track Power pill.
    /// </summary>
    [ObservableProperty]
    public partial string TrackPowerStatusText { get; private set; } = "Power: N/A";

    /// <summary>
    /// Fluent glyph shown in the status bar Track Power pill.
    /// </summary>
    [ObservableProperty]
    public partial string TrackPowerIconGlyph { get; private set; } = "\uE945";

    /// <summary>
    /// Screen-reader accessible name for the status bar Track Power pill.
    /// </summary>
    [ObservableProperty]
    public partial string TrackPowerAccessibleName { get; private set; } = "Track power: Unknown (Z21 disconnected)";

    /// <summary>
    /// Tooltip text for the status bar Track Power pill and switch.
    /// </summary>
    [ObservableProperty]
    public partial string TrackPowerTooltipText { get; private set; } = "Track power state is unknown while the Z21 is disconnected";

    /// <summary>
    /// Clears the latched fail-safe state after the connection has recovered.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAcknowledgeOperatingState))]
    private async Task AcknowledgeOperatingState()
    {
        if (!IsConnected)
            return;

        await _runtimeCommandGateway.AcknowledgeFailSafeAsync().ConfigureAwait(false);
    }

    private bool CanAcknowledgeOperatingState() => IsOperatorAckRequired && IsConnected;

    private void SafeNotifyCanExecuteChanged(System.Action notifyCanExecuteChanged)
    {
        if (_isShuttingDown)
        {
            return;
        }

        try
        {
            notifyCanExecuteChanged();
        }
        catch (COMException) when (_isShuttingDown)
        {
        }
        catch (COMException ex)
        {
            _logger.LogDebug(ex, "Ignored WinRT command notification failure during UI teardown.");
        }
    }

    partial void OnStatusTextChanged(string value)
    {
        _ = value;
        if (SuppressOperatingStateRecompute) return;
        RecomputeOperatingState();
    }

    partial void OnIsConnectedChanged(bool value)
    {
        _ = value;

        if (_isShuttingDown)
        {
            return;
        }

        SafeNotifyCanExecuteChanged(() => AcknowledgeOperatingStateCommand.NotifyCanExecuteChanged());
        if (SuppressOperatingStateRecompute) return;
        RecomputeOperatingState();
    }

    /// <summary>
    /// The REST, speech and post-startup inputs of the operating state live in <see cref="SystemStatus"/>;
    /// their changes recompute the state like the shell's own Z21 status properties do.
    /// </summary>
    private void OnSystemStatusPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(SystemStatusViewModel.RestApiStatusText)
            or nameof(SystemStatusViewModel.RestApiIsReachable)
            or nameof(SystemStatusViewModel.SpeechHealthStatus)
            or nameof(SystemStatusViewModel.IsPostStartupInitializationRunning)
            or nameof(SystemStatusViewModel.PostStartupStatusText)))
        {
            return;
        }

        if (SuppressOperatingStateRecompute) return;
        RecomputeOperatingState();
    }

    partial void OnIsTrackPowerOnChanged(bool value)
    {
        _ = value;
        if (SuppressOperatingStateRecompute) return;
        RecomputeOperatingState();
    }

    partial void OnIsOperatorAckRequiredChanged(bool value)
    {
        _ = value;

        if (_isShuttingDown)
        {
            return;
        }

        SafeNotifyCanExecuteChanged(() => AcknowledgeOperatingStateCommand.NotifyCanExecuteChanged());
    }

    partial void OnIsTrackPowerControlEnabledChanged(bool value)
    {
        _ = value;

        if (_isShuttingDown)
        {
            return;
        }

        SafeNotifyCanExecuteChanged(() => SetTrackPowerCommand.NotifyCanExecuteChanged());
    }

    /// <summary>
    /// Recomputes the shell-wide operating state from subsystem status.
    /// </summary>
    private void RecomputeOperatingState()
    {
        if (_isShuttingDown)
        {
            return;
        }

        var presentation = OperatingStateEvaluator.Evaluate(new OperatingStateInput
        {
            IsConnected = IsConnected,
            IsTrackPowerOn = IsTrackPowerOn,
            StatusText = StatusText,
            IsManualDisconnectRequested = _isManualDisconnectRequested,
            IsZ21Connecting = _isZ21Connecting,
            HasSeenSuccessfulZ21Connection = _hasSeenSuccessfulZ21Connection,
            IsPostStartupInitializationRunning = SystemStatus.IsPostStartupInitializationRunning,
            IsOperatorAckRequired = IsOperatorAckRequired,
            IsEmergencyStopActive = _isEmergencyStopActive,
            IsShortCircuitActive = _isShortCircuitActive,
            IsProgrammingModeActive = _isProgrammingModeActive,
            LastFailSafeReason = _lastFailSafeReason,
            LastFailSafeAt = _lastFailSafeAt,
            AutoStartWebApp = _settings.Application.AutoStartWebApp,
            RestApiIsReachable = SystemStatus.RestApiIsReachable,
            SpeechHealthStatus = SystemStatus.SpeechHealthStatus
        });

        OperatingState = presentation.State;
        OperatingStateText = presentation.Text;
        OperatingStateDetailText = presentation.DetailText;
        OperatingStateIconGlyph = presentation.IconGlyph;
        HasOperatingStateDetailText = presentation.HasDetailText;
        ShowOperatingStateInfoBar = presentation.ShowInfoBar;
        OperatingStateInfoBarTitle = presentation.InfoBarTitle;
        OperatingStateInfoBarMessage = presentation.InfoBarMessage;
        IsFailSafeActive = presentation.IsFailSafeActive;
        IsOperationalControlEnabled = presentation.IsOperationalControlEnabled;
        IsTrackPowerControlEnabled = presentation.IsOperationalControlEnabled;
        OperatingStateTooltipText = presentation.TooltipText;

        var trackPowerPresentation = OperatingStateEvaluator.EvaluateTrackPower(
            IsConnected,
            IsTrackPowerOn,
            _isShortCircuitActive);
        TrackPowerState = trackPowerPresentation.State;
        TrackPowerIconGlyph = trackPowerPresentation.IconGlyph;
        TrackPowerTooltipText = trackPowerPresentation.TooltipText;
        TrackPowerStatusText = trackPowerPresentation.StatusText;
        // Raise TrackPowerAccessibleName after StatusText/TooltipText so live-region announcements read current values.
        TrackPowerAccessibleName = trackPowerPresentation.AccessibleName;
    }

    /// <summary>
    /// Updates <see cref="SettingsPageViewModel.CountOfFeedbackPoints"/>, asking for confirmation before
    /// lowering the global limit because active project counter stores immediately prune and save removed InPorts.
    /// </summary>
    public Task<bool> TryUpdateFeedbackPointCountAsync(int newCount) =>
        SettingsPage.TryUpdateFeedbackPointCountAsync(newCount, _dialogService);
}
