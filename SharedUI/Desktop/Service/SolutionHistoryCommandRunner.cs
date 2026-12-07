// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.Service;

using Interface;
using Moba.SharedUI.Service;

/// <summary>Outcome of a user-triggered Undo or Redo.</summary>
/// <param name="Applied">Whether a step was reverted or reapplied.</param>
/// <param name="Description">Description of the applied step, or <see langword="null"/>.</param>
/// <param name="FailureMessage">A message when the replay failed beyond the history's own status message.</param>
public sealed record SolutionHistoryCommandResult(bool Applied, string? Description, string? FailureMessage);

/// <summary>
/// Runs Undo or Redo for a command. The history reports a failing step as <see cref="AggregateException"/> after it
/// restored the model, and a subscriber may throw too; neither may escape a command handler and end the app.
/// </summary>
public static class SolutionHistoryCommandRunner
{
    /// <summary>Runs one Undo or Redo and converts failures into a result.</summary>
    /// <param name="history">The shared history.</param>
    /// <param name="undo"><see langword="true"/> for Undo, <see langword="false"/> for Redo.</param>
    /// <param name="onFailure">Observes the swallowed exception (for logging).</param>
    public static SolutionHistoryCommandResult Run(ISolutionHistoryService history, bool undo, Action<Exception>? onFailure = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        var description = undo ? history.UndoDescription : history.RedoDescription;
        var action = undo ? "Undo" : "Redo";
        try
        {
            var applied = undo ? history.Undo() : history.Redo();
            if (applied && !string.IsNullOrEmpty(description) && history is SolutionHistoryService concreteHistory)
            {
                concreteHistory.ReportCommandCompleted(undo, description);
            }

            return new SolutionHistoryCommandResult(applied, applied ? description : null, null);
        }
        catch (AggregateException ex)
        {
            // The history already set its status message (reverted or reset); the exception only needs a log entry.
            onFailure?.Invoke(ex);
            var fallback = history.StatusMessage is null ? $"{action} failed." : null;
            if (fallback is not null && history is SolutionHistoryService concreteHistory)
            {
                concreteHistory.ReportFailureStatus(fallback);
            }

            return new SolutionHistoryCommandResult(false, null, fallback);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            onFailure?.Invoke(ex);
            var fallback = $"{action} could not be completed.";
            if (history is SolutionHistoryService concreteHistory)
            {
                concreteHistory.ReportFailureStatus(fallback);
            }

            return new SolutionHistoryCommandResult(false, null, fallback);
        }
    }
}
