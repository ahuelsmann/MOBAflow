#if WINDOWS
// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.MOBAflow;

using global::Moba.MOBAflow.Controls;

/// <summary>The Monitor columns share the window without cutting off the last one (#476 S4b).</summary>
[TestFixture]
internal static class StarColumnWidthsTests
{
    private static readonly StarColumn[] MonitorColumns = [new(1, 280), new(1, 350), new(2, 400)];
    private static readonly double[] EveryShareFits = [400, 400, 800];
    private static readonly double[] OneMinimum = [283, 350, 566];
    private static readonly double[] TwoMinimums = [280, 350, 500];
    private static readonly double[] OnlyMinimums = [280, 350, 400];
    private static readonly double[] DraggedWidths = [600, 900];
    private static readonly double[] SharesBeforeTheDrag = [1, 2];
    private static readonly double[] SharesAfterTheDrag = [1.2, 1.8];
    private static readonly double[] ReopenedWidths = [400, 480, 720];

    [Test]
    public static void WideEnough_FollowsTheStarValues() =>
        Assert.That(StarColumnWidths.Resolve(1600, MonitorColumns), Is.EqualTo(EveryShareFits).Within(0.001));

    [Test]
    public static void AColumnAtItsMinimum_TakesTheSpaceFromTheOthers() =>
        Assert.That(StarColumnWidths.Resolve(1199, MonitorColumns), Is.EqualTo(OneMinimum).Within(0.001));

    [Test]
    public static void ASecondColumnThatThenFallsBelowItsMinimum_GetsItToo() =>
        Assert.That(StarColumnWidths.Resolve(1130, MonitorColumns), Is.EqualTo(TwoMinimums).Within(0.001));

    [TestCase(900)]
    [TestCase(0)]
    [TestCase(-8)]
    public static void TooNarrow_KeepsEveryMinimum(double availableWidth) =>
        Assert.That(StarColumnWidths.Resolve(availableWidth, MonitorColumns), Is.EqualTo(OnlyMinimums).Within(0.001));

    [Test]
    public static void AColumnCollapsedDuringASplitterDrag_KeepsItsShare()
    {
        var shares = StarColumnWidths.ToStarValues(DraggedWidths, SharesBeforeTheDrag);

        var reopened = StarColumnWidths.Resolve(1600, (StarColumn[])[new(1, 280), new(shares[0], 350), new(shares[1], 400)]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(shares, Is.EqualTo(SharesAfterTheDrag).Within(0.001));
            Assert.That(reopened, Is.EqualTo(ReopenedWidths).Within(0.001));
        }
    }

    [Test]
    public static void WithoutExpandedColumns_ThereIsNothingToShare() =>
        Assert.That(StarColumnWidths.Resolve(800, []), Is.Empty);
}
#endif
