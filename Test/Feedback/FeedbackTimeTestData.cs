// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Feedback;

using Moba.Backend;
using Moba.Backend.Interface;
using Moba.Backend.Protocol;
using Moba.Common.Configuration;
using Moba.Test.Helpers;
using Moq;

/// <summary>Fixed instants, a test clock and exact checks for the feedback time tests of #142.</summary>
internal static class FeedbackTimeTestData
{
    // Central European rules built by hand, so the tests do not depend on the zone data of the machine.
    public static readonly TimeZoneInfo Berlin = TimeZoneInfo.CreateCustomTimeZone(
        "Test/Berlin", TimeSpan.FromHours(1), "Test Berlin", "Standard", "Daylight",
        [
            TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(
                new DateTime(2020, 1, 1), new DateTime(2030, 12, 31), TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 2, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 10, 5, DayOfWeek.Sunday))
        ]);

    // 2026-10-25: 02:30 local time happens twice, at 00:30 UTC (+02:00) and at 01:30 UTC (+01:00).
    public static readonly DateTimeOffset FirstHalfPastTwo = new(2026, 10, 25, 0, 30, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset SecondHalfPastTwo = new(2026, 10, 25, 1, 30, 0, TimeSpan.Zero);

    public static AppSettings Settings() => new() { Counter = { CountOfFeedbackPoints = 1, UseTimerFilter = false } };

    public static void Raise(Mock<IZ21> z21, int inPort) =>
        z21.Raise(z => z.Received += null, new FeedbackResult(Z21FeedbackParser.BuildDataChanged(inPort)));

    // DateTimeOffset equality ignores the offset, but the timetable shows the time of day with its stored offset.
    public static void AssertExact(DateTimeOffset? actual, DateTimeOffset instant, TimeSpan offset)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(actual, Is.EqualTo(instant));
            Assert.That(actual?.Offset, Is.EqualTo(offset));
        }
    }
}

/// <summary>A settable clock with its own local zone.</summary>
internal sealed partial class ZonedClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public TimeZoneInfo Zone { get; set; } = FeedbackTimeTestData.Berlin;

    public override TimeZoneInfo LocalTimeZone => Zone;

    public override DateTimeOffset GetUtcNow() => Now;
}
