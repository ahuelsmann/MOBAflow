// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using CommunityToolkit.Mvvm.Input;

using Microsoft.Extensions.Logging;

using Service;

/// <summary>Which solution history action a keyboard shortcut requests.</summary>
public enum HistoryShortcut
{
    /// <summary>Undo the latest step (<c>Ctrl+Z</c>).</summary>
    Undo,

    /// <summary>Redo the latest undone step (<c>Ctrl+Y</c> or <c>Ctrl+Shift+Z</c>).</summary>
    Redo,
}

/// <summary>Carries the sentence a screen reader announces after an Undo or Redo.</summary>
/// <param name="text">The announcement.</param>
public sealed class HistoryAnnouncementEventArgs(string text) : EventArgs
{
    /// <summary>Gets the announcement.</summary>
    public string Text { get; } = text;
}

/// <summary>Shared solution Undo/Redo in the main command bar.</summary>
public sealed partial class MainWindowViewModel
{
    private string? _historyFailureMessage;

    /// <summary>Raised after an Undo or Redo with a short sentence for screen readers (UI-thread owner announces it).</summary>
    public event EventHandler<HistoryAnnouncementEventArgs>? HistoryAnnouncementRaised;

    /// <summary>Gets whether a step can be undone.</summary>
    public bool CanUndo => _session.History.CanUndo;

    /// <summary>Gets whether a step can be redone.</summary>
    public bool CanRedo => _session.History.CanRedo;

    /// <summary>Gets the Undo tooltip and help text with the step description, for example "Undo: Edit Name".</summary>
    public string UndoTooltip => _session.History.UndoDescription is { Length: > 0 } text ? $"Undo: {text}" : "Undo";

    /// <summary>Gets the Redo tooltip and help text with the step description.</summary>
    public string RedoTooltip => _session.History.RedoDescription is { Length: > 0 } text ? $"Redo: {text}" : "Redo";

    /// <summary>Gets the closable status shown when a step was skipped or failed.</summary>
    public string? HistoryStatusMessage => _historyFailureMessage ?? _session.History.StatusMessage;

    /// <summary>Gets whether <see cref="HistoryStatusMessage"/> has text.</summary>
    public bool HasHistoryStatusMessage => !string.IsNullOrEmpty(HistoryStatusMessage);

    /// <summary>
    /// Handles <c>Ctrl+Z</c> / <c>Ctrl+Y</c> / <c>Ctrl+Shift+Z</c>. A focused text input keeps the key for its own text undo.
    /// </summary>
    /// <param name="shortcut">The requested action.</param>
    /// <param name="focusedElement">The focused element at the time of the key press.</param>
    /// <param name="modalDialogOpen">Whether a modal dialog is open; the key then belongs to the dialog and the solution history stays untouched.</param>
    /// <returns>
    /// <see langword="false"/> when a modal dialog is open or a focused text input keeps the key for its own text undo; otherwise
    /// <see langword="true"/>: the shell owns the key and runs the action when one is available (an empty history still
    /// swallows the key, so it never falls through to another control).
    /// </returns>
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

    /// <summary>
    /// Seals the open text edit when focus enters or leaves a text input, so each committed text edit is one step
    /// whatever the order of the binding update and the focus event.
    /// </summary>
    /// <param name="oldElement">The element that lost focus, or <see langword="null"/>.</param>
    /// <param name="newElement">The element that got focus, or <see langword="null"/>.</param>
    public void NotifyFocusChanged(object? oldElement, object? newElement)
    {
        if (SolutionShortcutGuard.IsTextInput(oldElement) || SolutionShortcutGuard.IsTextInput(newElement))
        {
            _session.History.CommitCoalescing();
        }
    }

    /// <summary>Seals the open text edit when Enter commits a value in a text input.</summary>
    /// <param name="focusedElement">The focused element.</param>
    public void NotifyTextInputCommitted(object? focusedElement)
    {
        if (SolutionShortcutGuard.IsTextInput(focusedElement))
        {
            _session.History.CommitCoalescing();
        }
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo() => RunHistory(undo: true);

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo() => RunHistory(undo: false);

    [RelayCommand]
    private void DismissHistoryStatus()
    {
        _historyFailureMessage = null;
        _session.History.DismissStatusMessage();
        NotifyHistoryStateChanged();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Solution {Action} failed")]
    private static partial void LogHistoryReplayFailed(ILogger logger, string action, Exception exception);

    private void RunHistory(bool undo)
    {
        _historyFailureMessage = null;
        var result = SolutionHistoryCommandRunner.Run(
            _session.History,
            undo,
            ex => LogHistoryReplayFailed(_logger, undo ? "undo" : "redo", ex));
        _historyFailureMessage = result.FailureMessage;
        NotifyHistoryStateChanged();

        // Only a successful step gets a Narrator sentence; a skipped or failed one is announced once, by the polite InfoBar.
        if (result.Applied && _session.History is not SharedUI.Service.SolutionHistoryService)
        {
            HistoryAnnouncementRaised?.Invoke(
                this, new HistoryAnnouncementEventArgs($"{(undo ? "Undid" : "Redid")}: {result.Description}"));
        }
    }

    private void AttachHistory()
    {
        _session.History.HistoryChanged += OnHistoryChanged;
        _session.History.PropertyChanged += OnHistoryPropertyChanged;
        if (_session.History is SharedUI.Service.SolutionHistoryService concreteHistory)
        {
            concreteHistory.CommandCompleted += OnHistoryCommandCompleted;
        }
    }

    private void DetachHistory()
    {
        _session.History.HistoryChanged -= OnHistoryChanged;
        _session.History.PropertyChanged -= OnHistoryPropertyChanged;
        if (_session.History is SharedUI.Service.SolutionHistoryService concreteHistory)
        {
            concreteHistory.CommandCompleted -= OnHistoryCommandCompleted;
        }
    }

    private void OnHistoryCommandCompleted(object? sender, Interface.HistoryAppliedEventArgs e) =>
        HistoryAnnouncementRaised?.Invoke(
            this, new HistoryAnnouncementEventArgs($"{(e.IsUndo ? "Undid" : "Redid")}: {e.Description}"));

    private void OnHistoryChanged(object? sender, EventArgs e) => NotifyHistoryStateChanged();

    private void OnHistoryPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(Interface.ISolutionHistoryService.StatusMessage))
        {
            NotifyHistoryStateChanged();
        }
    }

    private void NotifyHistoryStateChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoTooltip));
        OnPropertyChanged(nameof(RedoTooltip));
        OnPropertyChanged(nameof(HistoryStatusMessage));
        OnPropertyChanged(nameof(HasHistoryStatusMessage));
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }
}
