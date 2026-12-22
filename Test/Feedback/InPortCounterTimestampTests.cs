// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Feedback;

using Moba.Backend.Interface;
using Moba.Common.Configuration;
using Moba.Test.Helpers;
using Moq;
using static FeedbackTimeTestData;

/// <summary>Edge cases of #142 slice 1B-2a: the counter stamps accepted feedback with one exact UTC instant.</summary>
[TestFixture]
internal sealed partial class InPortCounterTimestampTests
{
    [Test]
    public void E1_AcceptedFeedback_IsStampedInUtc()
    {
        var z21 = new Mock<IZ21>();
        using var counters = TestRuntimes.Counters(z21.Object, Settings(), new ZonedClock(FirstHalfPastTwo));

        Raise(z21, 1);

        AssertExact(counters.GetSnapshot()[0].LastFeedbackTime, FirstHalfPastTwo, TimeSpan.Zero);
    }

    [Test]
    public async Task E2_FeedbackBeforeLoading_KeepsItsArrivalInstant()
    {
        var z21 = new Mock<IZ21>();
        var clock = new ZonedClock(FirstHalfPastTwo);
        var store = new Mock<IInPortCounterStore>();
        store.Setup(item => item.LoadAsync(It.IsAny<CancellationToken>())).ReturnsAsync(new Dictionary<uint, ulong> { [1] = 4 });
        using var counters = TestRuntimes.Counters(z21.Object, Settings(), clock, store.Object);

        Raise(z21, 1);
        clock.Now = SecondHalfPastTwo;
        await counters.InitializeAsync().ConfigureAwait(false);

        var snapshot = counters.GetSnapshot()[0];
        Assert.That(snapshot.Count, Is.EqualTo(5UL));
        AssertExact(snapshot.LastFeedbackTime, FirstHalfPastTwo, TimeSpan.Zero);
    }

    [TestCase("2026-03-29T00:59:55Z", TestName = "{m}(DST starts)")]
    [TestCase("2026-10-25T00:59:55Z", TestName = "{m}(DST ends)")]
    public void E3_LapTimeAndTimerFilterUseElapsedTime(string start)
    {
        var z21 = new Mock<IZ21>();
        var clock = new ZonedClock(DateTimeOffset.Parse(start, System.Globalization.CultureInfo.InvariantCulture));
        var settings = new AppSettings { Counter = { CountOfFeedbackPoints = 1, UseTimerFilter = true, TimerIntervalSeconds = 10 } };
        using var counters = TestRuntimes.Counters(z21.Object, settings, clock);

        Raise(z21, 1);
        clock.Now += TimeSpan.FromSeconds(9);
        Raise(z21, 1);
        Assert.That(counters.GetSnapshot()[0].Count, Is.EqualTo(1UL), "Nine seconds are inside the filter.");
        clock.Now += TimeSpan.FromSeconds(3);
        Raise(z21, 1);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(counters.GetSnapshot()[0].Count, Is.EqualTo(2UL));
            Assert.That(counters.GetSnapshot()[0].LastLapTime, Is.EqualTo(TimeSpan.FromSeconds(12)));
        }
    }

    [Test]
    public void E7_AStampInOneRuntime_DoesNotTouchTheOther()
    {
        var first = new Mock<IZ21>();
        var second = new Mock<IZ21>();
        using var firstCounters = TestRuntimes.Counters(first.Object, Settings(), new ZonedClock(FirstHalfPastTwo));
        using var secondCounters = TestRuntimes.Counters(second.Object, Settings(), new ZonedClock(SecondHalfPastTwo));

        Raise(first, 1);

        AssertExact(firstCounters.GetSnapshot()[0].LastFeedbackTime, FirstHalfPastTwo, TimeSpan.Zero);
        Assert.That(secondCounters.GetSnapshot()[0].LastFeedbackTime, Is.Null);
    }
}
