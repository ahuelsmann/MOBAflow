// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Interface;

using Moba.SharedUI.Service;

/// <summary>
/// Outcome of a user-initiated train consist card print session.
/// Spooler submission (<see cref="Completed"/>) never certifies physical paper output.
/// </summary>
public enum TrainCardPrintStatus
{
    /// <summary>The Windows print job was submitted to the print subsystem.</summary>
    Completed,

    /// <summary>Print preparation was cancelled or dismissed without submitting a job.</summary>
    Cancelled,

    /// <summary>Native printing is unavailable for the current device or window.</summary>
    Unsupported,

    /// <summary>Print preparation, pagination, or submission failed.</summary>
    Failed
}

/// <summary>
/// Structured outcome returned by <see cref="ITrainCardPrintService"/> for an already generated card snapshot.
/// </summary>
/// <param name="Status">Terminal status of the print operation.</param>
/// <param name="Message">User-facing English explanation of the outcome and any media limitation.</param>
/// <param name="UsedRequestedA5Portrait">Whether the active printer description matched portrait ISO A5.</param>
/// <param name="MediaNote">Optional disclosure when the selected printer substituted non-A5 media or orientation.</param>
public sealed record TrainCardPrintResult(
    TrainCardPrintStatus Status,
    string Message,
    bool UsedRequestedA5Portrait = false,
    string? MediaNote = null);

/// <summary>
/// Prints an already materialized immutable <see cref="TrainCardSnapshot"/> without re-reading or mutating edited data.
/// Implementations return terminal <see cref="TrainCardPrintStatus"/> results rather than throwing unexpected exceptions.
/// </summary>
public interface ITrainCardPrintService
{
    /// <summary>
    /// Opens native print preparation for <paramref name="snapshot"/> and returns the terminal print status.
    /// </summary>
    Task<TrainCardPrintResult> PrintAsync(
        TrainCardSnapshot snapshot,
        CancellationToken cancellationToken = default);
}
