// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

/// <summary>
/// Wall-time playback pacer running outside the isolated runtime graph.
/// Scales wall-clock waits between virtual instants without altering virtual timestamps,
/// ordering, or deterministic execution outcomes.
/// </summary>
/// <param name="delayAsync">Optional wall-time delay delegate used by deterministic tests.</param>
internal sealed class AutomationPlaybackPacer(Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
{
    private static readonly TimeSpan MaxDelayChunk = TimeSpan.FromDays(20);
    private readonly Lock _sync = new();
    private readonly Func<TimeSpan, CancellationToken, Task> _delayAsync = delayAsync ?? DefaultDelayAsync;
    private double _speed = 1.0;

    private static Task DefaultDelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        Task.Delay(delay, cancellationToken);

    /// <summary>Gets the active finite positive playback speed multiplier.</summary>
    public double Speed
    {
        get
        {
            lock (_sync)
            {
                return _speed;
            }
        }
    }

    /// <summary>Returns whether <paramref name="speed"/> is finite and strictly positive.</summary>
    public static bool IsValidSpeed(double speed) => double.IsFinite(speed) && speed > 0.0;

    /// <summary>Updates the active playback speed multiplier.</summary>
    public void SetSpeed(double speed)
    {
        if (!IsValidSpeed(speed))
        {
            throw new ArgumentOutOfRangeException(nameof(speed), speed, "Playback speed must be finite and greater than zero.");
        }

        lock (_sync)
        {
            _speed = speed;
        }
    }

    /// <summary>Computes the wall-time wait duration corresponding to <paramref name="virtualDelta"/> at <paramref name="speed"/>.</summary>
    public static TimeSpan ComputeWallDelay(TimeSpan virtualDelta, double speed)
    {
        if (!IsValidSpeed(speed))
        {
            throw new ArgumentOutOfRangeException(nameof(speed), speed, "Playback speed must be finite and greater than zero.");
        }

        if (virtualDelta <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var scaledTicks = virtualDelta.Ticks / speed;
        if (!double.IsFinite(scaledTicks) || scaledTicks >= TimeSpan.MaxValue.Ticks)
        {
            return TimeSpan.MaxValue;
        }

        return scaledTicks < 1.0
            ? TimeSpan.Zero
            : TimeSpan.FromTicks((long)scaledTicks);
    }

    /// <summary>
    /// Waits in wall time for <paramref name="virtualDelta"/> scaled by the active playback speed,
    /// chunking oversized intervals safely and interrupting immediately when <paramref name="cancellationToken"/> is signalled (Pause or Cancel).
    /// </summary>
    public async Task WaitForVirtualDeltaAsync(TimeSpan virtualDelta, CancellationToken cancellationToken)
    {
        var remaining = ComputeWallDelay(virtualDelta, Speed);
        while (remaining > TimeSpan.Zero)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chunk = remaining > MaxDelayChunk ? MaxDelayChunk : remaining;
            await _delayAsync(chunk, cancellationToken).ConfigureAwait(false);
            remaining -= chunk;
        }
    }
}
