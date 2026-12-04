// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Backend.Service.AutomationTestbench;

using Domain;

/// <summary>
/// Deterministic virtual <see cref="TimeProvider"/> fixed to UTC epoch 2000-01-01T00:00:00Z
/// with checked tick arithmetic and UTC local timezone.
/// </summary>
internal sealed class VirtualAutomationClock : TimeProvider
{
    /// <summary>Fixed UTC epoch for all isolated testbench runs.</summary>
    public static readonly DateTimeOffset EpochUtc = AutomationVirtualClockBounds.EpochUtc;

    private long _utcTicks = EpochUtc.UtcTicks;

    /// <inheritdoc />
    public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

    /// <inheritdoc />
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => new(Volatile.Read(ref _utcTicks), TimeSpan.Zero);

    /// <inheritdoc />
    public override long GetTimestamp() => Volatile.Read(ref _utcTicks) - EpochUtc.UtcTicks;

    /// <summary>
    /// Always throws: wall-clock-backed timers would break virtual-time determinism.
    /// Use the deterministic scheduler's delay instead.
    /// </summary>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        throw new InvalidOperationException(
            "VirtualAutomationClock does not support CreateTimer; use the deterministic automation work scheduler for delays.");

    /// <summary>Computes a checked future deadline from the current virtual instant.</summary>
    public DateTimeOffset AddChecked(TimeSpan delta)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delta, TimeSpan.Zero);
        var current = Volatile.Read(ref _utcTicks);
        var targetTicks = checked(current + delta.Ticks);
        if (targetTicks > DateTimeOffset.MaxValue.UtcTicks)
        {
            throw new OverflowException("Virtual clock deadline exceeds DateTimeOffset.MaxValue.");
        }

        return new DateTimeOffset(targetTicks, TimeSpan.Zero);
    }

    /// <summary>Advances virtual time by <paramref name="delta"/> using checked arithmetic.</summary>
    public void AdvanceBy(TimeSpan delta)
    {
        var target = AddChecked(delta);
        Volatile.Write(ref _utcTicks, target.UtcTicks);
    }

    /// <summary>Advances virtual time monotonically to <paramref name="targetUtc"/>.</summary>
    public void AdvanceTo(DateTimeOffset targetUtc)
    {
        var utc = targetUtc.ToUniversalTime();
        var current = Volatile.Read(ref _utcTicks);
        if (utc.UtcTicks < current)
        {
            throw new ArgumentOutOfRangeException(nameof(targetUtc), "Virtual clock cannot move backwards.");
        }

        Volatile.Write(ref _utcTicks, utc.UtcTicks);
    }
}
