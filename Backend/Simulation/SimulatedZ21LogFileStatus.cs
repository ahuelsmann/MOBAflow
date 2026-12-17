// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Backend.Simulation;

/// <summary>
/// What the log file of the simulated Z21 is doing, for the UI. It is an object of its own and holds nothing to
/// dispose: resolving it late must not make the container close the log file before the connections.
/// </summary>
public sealed class SimulatedZ21LogFileStatus
{
    private volatile string? _filePath;
    private volatile string? _endReason;

    /// <summary>Initializes a new instance of the <see cref="SimulatedZ21LogFileStatus"/> class.</summary>
    /// <param name="policy">Says whether this run writes a log file.</param>
    public SimulatedZ21LogFileStatus(Z21TransportPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        IsEnabled = policy.WritesSimulatorLog;
    }

    /// <summary>
    /// Raised on a background thread after the file was opened or the log ended; never inside the serialized section
    /// of a simulated Z21.
    /// </summary>
    public event EventHandler? Changed;

    /// <summary>Gets a value indicating whether this run writes a log file.</summary>
    public bool IsEnabled { get; }

    /// <summary>Gets the path of the file, or null before the first command.</summary>
    public string? FilePath => _filePath;

    /// <summary>Gets why the log ended early, or null while it works.</summary>
    public string? EndReason => _endReason;

    internal void SetFilePath(string path)
    {
        _filePath = path;
        RaiseChanged();
    }

    /// <summary>Keeps the first reason. The caller raises <see cref="Changed"/> when it is safe to call back.</summary>
    internal void SetEndReason(string reason) => Interlocked.CompareExchange(ref _endReason, reason, null);

    internal void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
