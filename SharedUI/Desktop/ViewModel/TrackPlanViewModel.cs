// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Interface;

using Microsoft.Extensions.Logging;

using Moba.SharedUI.Desktop.Service;

using TrackPlan.Editor;

/// <summary>
/// ViewModel for the track-plan editor page.
/// </summary>
public sealed partial class TrackPlanViewModel : ObservableObject, IDisposable
{
    private readonly LayoutPersistenceService _layout;
    private readonly IDialogService _dialogService;
    private readonly TrackPlanEditorService _editorService;
    private readonly ILogger<TrackPlanViewModel>? _logger;
    private bool _isToolboxExpanded;
    private bool _isPropertiesExpanded;
    private bool _disposed;
    private string? _lastHistoryStatusMessage;

    /// <summary>
    /// Initializes a new instance of the <see cref="TrackPlanViewModel"/> class.
    /// </summary>
    /// <param name="layout">Persists the toolbox and properties panel expansion.</param>
    public TrackPlanViewModel(
        TrackPlanEditorService editorService,
        IDialogService dialogService,
        LayoutPersistenceService layout,
        ILogger<TrackPlanViewModel>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(editorService);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(layout);
        _editorService = editorService;
        _dialogService = dialogService;
        _layout = layout;
        _logger = logger;
        _isToolboxExpanded = layout.Layout.TrackPlanPage.IsToolboxExpanded;
        _isPropertiesExpanded = layout.Layout.TrackPlanPage.IsPropertiesExpanded;
        _editorService.StateChanged += OnEditorStateChanged;
        _editorService.History.PropertyChanged += OnHistoryPropertyChanged;
        if (_editorService.History is SharedUI.Service.SolutionHistoryService concreteHistory)
        {
            concreteHistory.CommandCompleted += OnHistoryCommandCompleted;
        }
    }

    /// <summary>Selected track identity, independent of a concrete UI control.</summary>
    public Guid? SelectedTrackId => _editorService.SelectedTrackId;

    public PlacedSegment? SelectedTrack => _editorService.SelectedTrack;

    public bool HasSelectedTrack => SelectedTrack != null;

    public bool HasTracks => _editorService.Segments.Count > 0;

    public bool CanDeleteSelectedTrack => _editorService.CanDeleteSelectedTrack;

    public bool CanDisconnectSelectedTrack => _editorService.CanDisconnectSelectedTrack;

    public bool CanRotateSelectedTrack => _editorService.CanRotateSelectedTrack;

    public bool CanUndo => _editorService.CanUndo;

    public bool CanRedo => _editorService.CanRedo;

    public string UndoTooltip => _editorService.History.UndoDescription is { Length: > 0 } text ? $"Undo: {text}" : "Undo";

    public string RedoTooltip => _editorService.History.RedoDescription is { Length: > 0 } text ? $"Redo: {text}" : "Redo";

    [ObservableProperty]
    public partial string? HistoryStatusMessage { get; set; }

    public bool HasHistoryStatusMessage => !string.IsNullOrEmpty(HistoryStatusMessage);

    public bool IsDirty => _editorService.IsDirty;

    public string SelectionSummary => CreateSelectionSummary();

    public IReadOnlySet<(double X, double Y)> SnapPreviewPorts { get; private set; } = new HashSet<(double X, double Y)>();

    public IReadOnlyList<string> ValidationMessages { get; private set; } = [];

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Ready.";

    [RelayCommand]
    public void SelectTrack(Guid? trackId) => _editorService.Select(trackId);

    [RelayCommand]
    private void OpenWorkbench() => IsPropertiesExpanded = true;

    [RelayCommand(CanExecute = nameof(CanDeleteSelectedTrack))]
    public void DeleteSelectedTrack()
    {
        if (!CanDeleteSelectedTrack)
            return;

        _editorService.DeleteSelectedTrack();
        StatusText = "Track deleted.";
    }

    [RelayCommand(CanExecute = nameof(CanDisconnectSelectedTrack))]
    public void DisconnectSelectedTrack()
    {
        if (!CanDisconnectSelectedTrack)
            return;

        _editorService.DisconnectSelectedTrack();
        StatusText = "Track disconnected.";
    }

    [RelayCommand(CanExecute = nameof(CanRotateSelectedTrack))]
    public void RotateSelectedTrack(double deltaDegrees)
    {
        if (!CanRotateSelectedTrack)
            return;

        _editorService.RotateSelectedTrack(deltaDegrees);
        StatusText = $"Rotation set to {SelectedTrack?.RotationDegrees:F0}°.";
    }

    [RelayCommand(CanExecute = nameof(CanRotateSelectedTrack))]
    private void RotateSelectedTrackLeft() => RotateSelectedTrack(-15);

    [RelayCommand(CanExecute = nameof(CanRotateSelectedTrack))]
    private void RotateSelectedTrackRight() => RotateSelectedTrack(15);

    [RelayCommand]
    public void AssignSelectedTrackFeedback(int? inPort)
    {
        if (SelectedTrack == null || SelectedTrack.InPort == inPort)
            return;

        _editorService.AssignSelectedTrackFeedback(inPort);
        StatusText = inPort.HasValue
            ? $"Feedback address set to {inPort.Value}."
            : "Feedback address cleared.";
    }

    /// <summary>Updates the renderer-neutral connector preview projected by the interaction layer.</summary>
    public void SetSnapPreview(IReadOnlySet<(double X, double Y)> ports)
    {
        ArgumentNullException.ThrowIfNull(ports);
        SnapPreviewPorts = ports;
        OnPropertyChanged(nameof(SnapPreviewPorts));
    }

    /// <summary>Selects the nearest track and returns the drag state for the WinUI pointer adapter.</summary>
    public TrackPlanInteractionService.DragSelection? SelectForDrag(double worldX, double worldY)
    {
        return _editorService.SelectForDrag(worldX, worldY);
    }

    public TrackPlanSnapHelper.SnapResult? FindBestSnap(
        PlacedSegment movingSegment,
        Guid? excludeSegmentId = null,
        IReadOnlySet<Guid>? movingGroup = null)
    {
        return _editorService.FindBestSnap(movingSegment, excludeSegmentId, movingGroup);
    }

    public TrackPlanInteractionService.SnapPreview GetSnapPreview(
        PlacedSegment movingSegment,
        IReadOnlySet<Guid>? movingGroup = null,
        double thresholdMm = 25)
    {
        return _editorService.GetSnapPreview(movingSegment, movingGroup, thresholdMm);
    }

    public void BeginGesture() => _editorService.BeginGesture();

    public void MoveGroup(IReadOnlySet<Guid> movingGroup, double deltaX, double deltaY)
    {
        _editorService.MoveGroup(movingGroup, deltaX, deltaY);
    }

    public void CompleteMove(Guid movedSegmentId, IReadOnlySet<Guid> movingGroup, bool snapEnabled)
    {
        _editorService.CompleteMove(movedSegmentId, movingGroup, snapEnabled);
    }

    public void CompleteGesture() => _editorService.CompleteGesture();

    public void PlaceSegment(PlacedSegment placed, bool snapEnabled)
    {
        _editorService.PlaceSegment(placed, snapEnabled);
        StatusText = "Track placed.";
    }

    public void SetSelectedTrackRotation(double rotationDegrees)
    {
        _editorService.SetSelectedTrackRotation(rotationDegrees);
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    public void Undo() => RunHistory(undo: true);

    [RelayCommand(CanExecute = nameof(CanRedo))]
    public void Redo() => RunHistory(undo: false);

    /// <summary>
    /// Resolves a key press (<c>Ctrl+Z</c>, <c>Ctrl+Shift+Z</c>, or <c>Ctrl+Y</c>) and runs the page history
    /// command once when <paramref name="handled"/> is <see langword="false"/> and focus is outside a text input.
    /// </summary>
    public bool TryHandleHistoryKeyDown(
        bool isCtrlPressed,
        bool isShiftPressed,
        bool isZKey,
        bool isYKey,
        object? focusedElement,
        ref bool handled,
        bool modalDialogOpen = false)
    {
        if (handled || !isCtrlPressed)
        {
            return false;
        }

        HistoryShortcut? shortcut = (isZKey, isYKey, isShiftPressed) switch
        {
            (true, false, true) => HistoryShortcut.Redo,
            (true, false, false) => HistoryShortcut.Undo,
            (false, true, false) => HistoryShortcut.Redo,
            _ => null
        };

        if (shortcut is null)
        {
            return false;
        }

        handled = TryHandleHistoryShortcut(shortcut.Value, focusedElement, modalDialogOpen);
        return true;
    }

    /// <summary>
    /// Handles <c>Ctrl+Z</c> / <c>Ctrl+Y</c> / <c>Ctrl+Shift+Z</c> on the track plan page. A focused text input keeps
    /// the key for its own text undo; otherwise this page owns the keystroke so the shell does not run a second step.
    /// While a modal dialog is open the key belongs to the dialog, so nothing runs and the key is not swallowed.
    /// </summary>
    public bool TryHandleHistoryShortcut(HistoryShortcut shortcut, object? focusedElement, bool modalDialogOpen = false)
    {
        if (modalDialogOpen || SolutionShortcutGuard.ShouldYield(focusedElement))
        {
            return false;
        }

        var command = shortcut == HistoryShortcut.Undo ? UndoCommand : RedoCommand;
        if (command.CanExecute(null))
        {
            command.Execute(null);
        }

        return true;
    }

    [RelayCommand]
    private void DismissHistoryStatus()
    {
        ClearHistoryErrorStatus();
        _editorService.History.DismissStatusMessage();
        OnPropertyChanged(nameof(HasHistoryStatusMessage));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Track plan {Action} failed")]
    private static partial void LogHistoryReplayFailed(ILogger logger, string action, Exception exception);

    private void RunHistory(bool undo)
    {
        ClearHistoryErrorStatus();
        var result = SolutionHistoryCommandRunner.Run(
            _editorService.History,
            undo,
            ex =>
            {
                if (_logger is not null)
                {
                    LogHistoryReplayFailed(_logger, undo ? "undo" : "redo", ex);
                }
            });

        if (result.Applied)
        {
            StatusText = $"{(undo ? "Undid" : "Redid")}: {result.Description}";
            OnPropertyChanged(nameof(HasHistoryStatusMessage));
            return;
        }

        var message = result.FailureMessage ?? _editorService.History.StatusMessage;
        if (!string.IsNullOrEmpty(message))
        {
            HistoryStatusMessage = message;
            StatusText = message;
            _lastHistoryStatusMessage = message;
        }

        OnPropertyChanged(nameof(HasHistoryStatusMessage));
    }

    private void ClearHistoryErrorStatus()
    {
        if (_lastHistoryStatusMessage is { Length: > 0 } prev && string.Equals(StatusText, prev, StringComparison.Ordinal))
        {
            StatusText = "Ready.";
        }

        _lastHistoryStatusMessage = null;
        HistoryStatusMessage = null;
    }

    [RelayCommand(CanExecute = nameof(HasTracks))]
    public async Task ValidateAsync()
    {
        var result = _editorService.Validate();
        ValidationMessages = result.Messages;
        OnPropertyChanged(nameof(ValidationMessages));

        var title = result.IsValid ? "Track Plan Valid" : "Validation Completed";
        var message = result.IsValid
            ? "No issues found."
            : string.Join(
                Environment.NewLine,
                result.Messages.Select((validationMessage, index) => $"{index + 1}. {validationMessage}"));
        await _dialogService.ShowConfirmationAsync(
            title,
            message,
            "OK",
            "Cancel",
            isCancelDefault: false).ConfigureAwait(true);

        StatusText = result.IsValid
            ? "Validation successful."
            : $"Validation completed: {result.Messages.Count} hint(s).";
    }

    public bool IsToolboxExpanded
    {
        get => _isToolboxExpanded;
        set
        {
            if (!SetProperty(ref _isToolboxExpanded, value))
                return;

            _layout.Persist(layout => layout.TrackPlanPage.IsToolboxExpanded = value);
        }
    }

    public bool IsPropertiesExpanded
    {
        get => _isPropertiesExpanded;
        set
        {
            if (!SetProperty(ref _isPropertiesExpanded, value))
                return;

            _layout.Persist(layout => layout.TrackPlanPage.IsPropertiesExpanded = value);
        }
    }

    private void OnEditorStateChanged(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        RefreshEditorState();
    }

    private void OnHistoryPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        if (e.PropertyName == nameof(ISolutionHistoryService.StatusMessage))
        {
            var next = _editorService.History.StatusMessage;
            HistoryStatusMessage = next;
            if (next is { Length: > 0 })
            {
                StatusText = next;
            }
            else if (_lastHistoryStatusMessage is { Length: > 0 } prev && string.Equals(StatusText, prev, StringComparison.Ordinal))
            {
                StatusText = "Ready.";
            }

            _lastHistoryStatusMessage = next;
            OnPropertyChanged(nameof(HasHistoryStatusMessage));
        }
    }

    private void OnHistoryCommandCompleted(object? sender, HistoryAppliedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        _ = sender;
        _lastHistoryStatusMessage = null;
        HistoryStatusMessage = null;
        StatusText = $"{(e.IsUndo ? "Undid" : "Redid")}: {e.Description}";
        OnPropertyChanged(nameof(HasHistoryStatusMessage));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _editorService.StateChanged -= OnEditorStateChanged;
        _editorService.History.PropertyChanged -= OnHistoryPropertyChanged;
        if (_editorService.History is SharedUI.Service.SolutionHistoryService concreteHistory)
        {
            concreteHistory.CommandCompleted -= OnHistoryCommandCompleted;
        }
    }

    /// <summary>Refreshes command availability after a layout mutation.</summary>
    public void RefreshEditorState()
    {
        OnPropertyChanged(nameof(SelectedTrackId));
        OnPropertyChanged(nameof(SelectedTrack));
        OnPropertyChanged(nameof(HasSelectedTrack));
        OnPropertyChanged(nameof(HasTracks));
        OnPropertyChanged(nameof(CanDeleteSelectedTrack));
        OnPropertyChanged(nameof(CanDisconnectSelectedTrack));
        OnPropertyChanged(nameof(CanRotateSelectedTrack));
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoTooltip));
        OnPropertyChanged(nameof(RedoTooltip));
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(SelectionSummary));
        DeleteSelectedTrackCommand.NotifyCanExecuteChanged();
        DisconnectSelectedTrackCommand.NotifyCanExecuteChanged();
        RotateSelectedTrackCommand.NotifyCanExecuteChanged();
        RotateSelectedTrackLeftCommand.NotifyCanExecuteChanged();
        RotateSelectedTrackRightCommand.NotifyCanExecuteChanged();
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
        ValidateCommand.NotifyCanExecuteChanged();
    }

    private string CreateSelectionSummary()
    {
        var selected = SelectedTrack;
        if (selected == null)
        {
            return "No selection";
        }

        var code = _editorService.Catalog.GetCode(selected.Segment);
        var displayName = _editorService.Catalog.GetDisplayName(selected.Segment);
        var connectionCount = _editorService.Connections.Count(connection =>
            connection.SourceSegment == selected.Segment.No || connection.TargetSegment == selected.Segment.No);
        return $"{code}{Environment.NewLine}{displayName}{Environment.NewLine}{Environment.NewLine}"
            + $"Position: X={selected.X:F0} mm, Y={selected.Y:F0} mm{Environment.NewLine}"
            + $"Rotation: {selected.RotationDegrees:F0}°{Environment.NewLine}"
            + $"Connections: {connectionCount}";
    }
}
