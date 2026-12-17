// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using Backend.Events;
using Backend.Simulation;

using Common.Events;
using Common.Extension;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Interface;

using Microsoft.Extensions.Logging;

using Moba.SharedUI.Desktop.Service;

using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.CompilerServices;

/// <summary>
/// The "Simulated Z21" panel of the Monitor page: shows what the simulated Z21 of the selected project keeps and
/// understood, and occupies or frees its feedback inputs. It reads the simulated Z21 anew for every refresh and every
/// click, so it never shows or changes the one of another project, and it has no path to a real Z21.
/// </summary>
public sealed partial class SimulatedZ21PanelViewModel : ObservableObject, IDisposable
{
    /// <summary>The lowest feedback input.</summary>
    public const int MinInPort = 1;

    /// <summary>The highest feedback input.</summary>
    public const int MaxInPort = ISimulatedZ21Feedback.MaxInPort;

    /// <summary>The number of log rows the view keeps.</summary>
    public const int MaxLogRows = 200;

    /// <summary>How long changes are collected before the view follows them.</summary>
    public static readonly TimeSpan RefreshDelay = TimeSpan.FromMilliseconds(100);

    private const string NotConnectedText = "Not sent: no runtime is connected to the simulated Z21.";

    private readonly ISelectedSimulatedZ21 _selected;
    private readonly IEventBus _eventBus;
    private readonly LayoutPersistenceService _layout;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SimulatedZ21PanelViewModel> _logger;
    private readonly List<Guid> _eventBusSubscriptions = [];
    private readonly CancellationTokenSource _disposal = new();
    private readonly SimulatedZ21LogFileStatus _logFile;
    private ISimulatedZ21? _shown;
    private long _lastSequence;

    // The log position of the last Clear per simulated Z21, so a project switch does not bring cleared rows back.
    private readonly ConditionalWeakTable<ISimulatedZ21, StrongBox<long>> _cleared = [];
    private bool _isExpanded;
    private bool _isActive;
    private bool _isRefreshPending;
    private bool _isDisposed;

    /// <summary>
    /// Initializes a new instance of the <see cref="SimulatedZ21PanelViewModel"/> class.
    /// </summary>
    /// <param name="selected">Finds the simulated Z21 of the selected project.</param>
    /// <param name="logFile">Says whether this run writes a log file and why it ended.</param>
    /// <param name="policy">The startup transport policy; the panel exists only while the simulator is on.</param>
    /// <param name="eventBus">Delivers traffic, runtime selection and snapshot changes on the UI thread.</param>
    /// <param name="layout">Persists whether the panel is expanded.</param>
    /// <param name="uiDispatcher">Runs the delayed refresh on the UI thread.</param>
    /// <param name="timeProvider">The clock of the delayed refresh; log times use its local time zone.</param>
    /// <param name="logger">Logs a refresh that failed.</param>
    public SimulatedZ21PanelViewModel(
        ISelectedSimulatedZ21 selected,
        SimulatedZ21LogFileStatus logFile,
        Z21TransportPolicy policy,
        IEventBus eventBus,
        LayoutPersistenceService layout,
        IUiDispatcher uiDispatcher,
        TimeProvider timeProvider,
        ILogger<SimulatedZ21PanelViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(logFile);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(eventBus);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(uiDispatcher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _selected = selected;
        _logFile = logFile;
        _eventBus = eventBus;
        _layout = layout;
        _uiDispatcher = uiDispatcher;
        _timeProvider = timeProvider;
        _logger = logger;
        _isExpanded = layout.Layout.MonitorPage.IsSimulatedZ21Expanded;
        IsAvailable = policy.Mode != Z21TransportMode.Off;
        if (!IsAvailable)
        {
            return;
        }

        _eventBusSubscriptions.Add(_eventBus.Subscribe<Z21TrafficPacketLoggedEvent>(_ => ScheduleRefresh()));
        _eventBusSubscriptions.Add(_eventBus.Subscribe<RuntimeSnapshotChangedEvent>(_ => ScheduleRefresh()));
        _eventBusSubscriptions.Add(_eventBus.Subscribe<SelectedRuntimeChangedEvent>(_ => OnSelectedRuntimeChanged()));
        _logFile.Changed += OnLogFileChanged;
    }

    /// <summary>Raised after every click on Occupied or Free, also when the result text stays the same.</summary>
    public event EventHandler? InjectionReported;

    /// <summary>Raised when the log file ended while the page is visible.</summary>
    public event EventHandler? LogFileEnded;

    /// <summary>Gets a value indicating whether this run has the simulated Z21; the panel does not exist otherwise.</summary>
    public bool IsAvailable { get; }

    /// <summary>Gets the decoded log, newest first.</summary>
    public ObservableCollection<SimulatedZ21LogRow> LogRows { get; } = [];

    /// <summary>Gets or sets whether the panel is expanded; persisted with the Monitor layout.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (SetProperty(ref _isExpanded, value))
            {
                _layout.Persist(layout => layout.MonitorPage.IsSimulatedZ21Expanded = value);
            }
        }
    }

    /// <summary>Gets or sets the InPort to occupy or free; NaN while the field is empty.</summary>
    [ObservableProperty]
    public partial double InPort { get; set; } = MinInPort;

    /// <summary>Gets what the last click on Occupied or Free did; empty before the first one.</summary>
    [ObservableProperty]
    public partial string InjectionResult { get; private set; } = string.Empty;

    /// <summary>Gets the track power state.</summary>
    [ObservableProperty]
    public partial string TrackPowerText { get; private set; } = "Track power: Unknown";

    /// <summary>Gets the emergency stop state.</summary>
    [ObservableProperty]
    public partial string EmergencyStopText { get; private set; } = "Emergency stop: Unknown";

    /// <summary>Gets one line per locomotive, or the empty text.</summary>
    [ObservableProperty]
    public partial string LocomotivesText { get; private set; } = "No locomotives addressed yet.";

    /// <summary>Gets one line per switched turnout, or the empty text.</summary>
    [ObservableProperty]
    public partial string TurnoutsText { get; private set; } = "No turnouts switched yet.";

    /// <summary>Gets the occupied feedback inputs, or the empty text.</summary>
    [ObservableProperty]
    public partial string OccupiedInputsText { get; private set; } = "No feedback inputs occupied.";

    /// <summary>Gets a value indicating whether this run writes a log file; the line does not exist otherwise.</summary>
    public bool HasLogFile => _logFile.IsEnabled;

    /// <summary>Gets where the log file is, or why it ended.</summary>
    [ObservableProperty]
    public partial string LogFileText { get; private set; } = string.Empty;

    /// <summary>Gets a value indicating whether the log view is empty.</summary>
    [ObservableProperty]
    public partial bool IsLogEmpty { get; private set; } = true;

    /// <summary>Starts following the simulated Z21 while the page is visible.</summary>
    public void Activate()
    {
        if (!IsAvailable || _isDisposed)
        {
            return;
        }

        _isActive = true;
        Refresh();
    }

    /// <summary>Stops following the simulated Z21 while the page is hidden.</summary>
    public void Deactivate() => _isActive = false;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _isActive = false;
        foreach (var subscriptionId in _eventBusSubscriptions)
        {
            _eventBus.Unsubscribe(subscriptionId);
        }

        _eventBusSubscriptions.Clear();
        _logFile.Changed -= OnLogFileChanged;
        _disposal.Cancel();
        _disposal.Dispose();
    }

    [RelayCommand]
    private void ReportOccupied() => Inject(occupied: true);

    [RelayCommand]
    private void ReportFree() => Inject(occupied: false);

    /// <summary>Empties the log view; the simulated Z21 keeps its state and its log.</summary>
    [RelayCommand]
    private void ClearLog()
    {
        LogRows.Clear();
        IsLogEmpty = true;
        if (_shown is not null)
        {
            _cleared.AddOrUpdate(_shown, new StrongBox<long>(_lastSequence));
        }
    }

    private void Inject(bool occupied)
    {
        InjectionResult = InPort is >= MinInPort and <= MaxInPort && double.IsInteger(InPort)
            ? Send((int)InPort, occupied)
            : $"Not sent: enter a whole InPort number from {MinInPort} to {MaxInPort}.";
        InjectionReported?.Invoke(this, EventArgs.Empty);
        if (_isActive)
        {
            Refresh();
        }
    }

    private string Send(int inPort, bool occupied)
    {
        // The selection may have changed since the last refresh; only the current simulated Z21 gets the report.
        if (_selected.Current is not { } simulator)
        {
            return NotConnectedText;
        }

        var state = occupied ? "occupied" : "free";
        try
        {
            return simulator.SetFeedback(inPort, occupied) switch
            {
                SimulatedZ21FeedbackOutcome.Reported => $"InPort {inPort} reported as {state}.",
                SimulatedZ21FeedbackOutcome.Unchanged => $"InPort {inPort} is already {state}; nothing sent.",
                SimulatedZ21FeedbackOutcome.NotConnected => NotConnectedText,
                SimulatedZ21FeedbackOutcome.NotSubscribed =>
                    "Not sent: the connected client has not subscribed to feedback broadcasts.",
                _ => $"Dropped: InPort {inPort} update was not delivered."
            };
        }
        catch (ObjectDisposedException)
        {
            // The project's connection was closed between the lookup and the call.
            return NotConnectedText;
        }
    }

    private void OnSelectedRuntimeChanged()
    {
        // The result belongs to the project that was selected when the button was clicked.
        InjectionResult = string.Empty;
        if (_isActive)
        {
            Refresh();
        }
    }

    /// <summary>Follows a burst of changes with one refresh; changes after its start schedule the next one.</summary>
    private void ScheduleRefresh()
    {
        if (!_isActive || _isRefreshPending)
        {
            return;
        }

        _isRefreshPending = true;
        RefreshLaterAsync(_disposal.Token).Observe(LogRefreshFailed);
    }

    private async Task RefreshLaterAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(RefreshDelay, _timeProvider, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _uiDispatcher.InvokeOnUi(() =>
        {
            _isRefreshPending = false;
            if (_isActive)
            {
                Refresh();
            }
        });
    }

    private void Refresh()
    {
        var simulator = _selected.Current;
        if (!ReferenceEquals(simulator, _shown))
        {
            _shown = simulator;
            _lastSequence = simulator is not null && _cleared.TryGetValue(simulator, out var cleared) ? cleared.Value : 0;
            LogRows.Clear();
        }

        ShowState(simulator);
        ShowNewLogEntries(simulator?.GetLog() ?? []);
        IsLogEmpty = LogRows.Count == 0;
        ShowLogFile();
    }

    private void ShowLogFile() => LogFileText = _logFile switch
    {
        { IsEnabled: false } => string.Empty,
        { EndReason: { } reason } => $"Log file ended: {reason}",
        { FilePath: { } path } => $"Log file: {path}",
        _ => "Log file: starts with the first command."
    };

    // The log file covers every simulated Z21 of the run, so it may change without traffic of the selected project.
    private void OnLogFileChanged(object? sender, EventArgs e) => _uiDispatcher.InvokeOnUi(() =>
    {
        if (!_isActive)
        {
            return;
        }

        ShowLogFile();
        if (_logFile.EndReason is not null)
        {
            LogFileEnded?.Invoke(this, EventArgs.Empty);
        }
    });

    private void ShowState(ISimulatedZ21? simulator)
    {
        var state = simulator?.GetState();
        TrackPowerText = $"Track power: {(state is null ? "Unknown" : state.TrackPowerOn ? "On" : "Off")}";
        EmergencyStopText = $"Emergency stop: {(state is null ? "Unknown" : state.EmergencyStop ? "Active" : "Off")}";
        LocomotivesText = Lines(simulator?.GetLocos().Select(Describe), "No locomotives addressed yet.");
        TurnoutsText = Lines(simulator?.GetTurnouts().Select(Describe), "No turnouts switched yet.");
        var occupied = simulator?.GetOccupiedInPorts() ?? [];
        OccupiedInputsText = occupied.Count == 0
            ? "No feedback inputs occupied."
            : $"InPort {string.Join(", ", occupied.Select(inPort => inPort.ToString(CultureInfo.InvariantCulture)))}";
    }

    private void ShowNewLogEntries(IReadOnlyList<SimulatedZ21LogEntry> log)
    {
        foreach (var entry in log.Where(entry => entry.Sequence > _lastSequence).TakeLast(MaxLogRows))
        {
            var time = TimeZoneInfo.ConvertTime(entry.ReceivedAt, _timeProvider.LocalTimeZone);
            LogRows.Insert(0, new SimulatedZ21LogRow(
                time.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture), entry.Description, Describe(entry.Outcome)));
            _lastSequence = entry.Sequence;
        }

        while (LogRows.Count > MaxLogRows)
        {
            LogRows.RemoveAt(LogRows.Count - 1);
        }
    }

    private static string Lines(IEnumerable<string>? lines, string emptyText)
    {
        var text = string.Join('\n', lines ?? []);
        return text.Length == 0 ? emptyText : text;
    }

    private static string Describe(SimulatedZ21LocoState loco)
    {
        var speed = loco.RawSpeed switch
        {
            0 => "Step 0",
            1 => "Emergency stop",
            _ => $"Step {loco.RawSpeed - 1}"
        };
        return $"DCC {loco.Address} · {(loco.Forward ? "Forward" : "Reverse")} · {speed}";
    }

    private static string Describe(SimulatedZ21TurnoutState turnout) =>
        $"DCC {turnout.DecoderAddress} · Position {turnout.Position}";

    private static string Describe(SimulatedZ21FrameOutcome outcome) => outcome switch
    {
        SimulatedZ21FrameOutcome.Accepted => "Accepted",
        SimulatedZ21FrameOutcome.Rejected => "Rejected",
        SimulatedZ21FrameOutcome.NotModelled => "Not simulated",
        SimulatedZ21FrameOutcome.Unsupported => "Not supported",
        _ => "Unknown command"
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "Refreshing the simulated Z21 panel failed")]
    private partial void LogRefreshFailed(Exception exception);
}

/// <summary>One row of the decoded log: what the simulated Z21 received and how it reacted.</summary>
/// <param name="Time">The local time the simulated Z21 received the datagram.</param>
/// <param name="Description">What the simulated Z21 understood, or why it refused the datagram.</param>
/// <param name="Outcome">How the simulated Z21 handled the datagram.</param>
public sealed record SimulatedZ21LogRow(string Time, string Description, string Outcome)
{
    /// <summary>Returns the row as a screen reader reads it.</summary>
    public override string ToString() => $"{Time}, {Description}, {Outcome}";
}
