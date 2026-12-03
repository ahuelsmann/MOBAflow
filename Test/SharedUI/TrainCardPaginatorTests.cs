// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Moba.Domain;
using Moba.Domain.Enum;
using Moba.SharedUI.Service;

[TestFixture]
internal static class TrainCardPaginatorTests
{
    private static readonly DateTimeOffset FixedCreatedAt =
        new(2026, 10, 17, 21, 0, 0, TimeSpan.FromHours(2));

    private static readonly int?[] ExpectedPageTwoPositions = [2, 2];

    private static TrainCardSnapshot CreateSnapshot(int positionCount = 2)
    {
        var project = new Project { Name = "Rhine Valley" };
        var train = new Train { Name = "RE 14" };
        for (var i = 0; i < positionCount; i++)
        {
            var coach = new PassengerWagon { Name = $"Coach {i + 1}" };
            project.PassengerWagons.Add(coach);
            train.Vehicles.Add(new Vehicle { VehicleKind = TrainVehicleKind.PassengerWagon, VehicleId = coach.Id });
        }

        project.Trains.Add(train);
        var solution = new Solution { Projects = [project] };
        return new TrainCardBuilder().Build(solution, project, train, FixedCreatedAt);
    }

    [Test]
    public static void Paginate_ExactFitAndBoundaryOverflow_ConservesOrderedFragmentsAndKeepsFittingPositionsTogether()
    {
        var snapshot = CreateSnapshot(2);
        // Usable height = 300 - 40 - 20 = 240.
        var metrics = new TrainCardPageMetrics(
            PrintableWidth: 500,
            PrintableHeight: 300,
            HeaderHeight: 40,
            FooterHeight: 20,
            BodyFontSizePoints: 11.0);

        var exactFitFragments = new TrainCardMeasuredFragment[]
        {
            new(TrainCardFragmentScope.CardHeader, null, null, "Header", 0, 12, "RE 14 Header", 80),
            new(TrainCardFragmentScope.Position, 0, 1, "Summary", 0, 7, "1 Coach", 40),
            new(TrainCardFragmentScope.Position, 0, 1, "Identity", 0, 10, "ID Coach 1", 40),
            new(TrainCardFragmentScope.Position, 1, 2, "Summary", 0, 7, "2 Coach", 40),
            new(TrainCardFragmentScope.Position, 1, 2, "Identity", 0, 10, "ID Coach 2", 40)
        };

        var exactResult = TrainCardPaginator.Paginate(snapshot, metrics, exactFitFragments);

        // Increase Position 2's second line by 0.5 DIP so Position 2 (total 80.5) overflows Page 1 (remaining 80)
        // and moves as a whole unit onto Page 2 without splitting Position 2.
        var overflowFragments = exactFitFragments.ToArray();
        overflowFragments[4] = overflowFragments[4] with { Height = 40.5 };

        var overflowResult = TrainCardPaginator.Paginate(snapshot, metrics, overflowFragments);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exactResult.IsSuccess, Is.True);
            Assert.That(exactResult.Pages, Has.Count.EqualTo(1));
            Assert.That(exactResult.Pages[0].PageNumberText, Is.EqualTo("Page 1 of 1"));
            Assert.That(exactResult.Pages[0].HeaderReferenceText, Is.EqualTo(snapshot.SourceLabel));
            Assert.That(exactResult.Pages[0].ContinuationBannerText, Is.Null);
            Assert.That(exactResult.Pages[0].Fragments.Select(f => f.Fragment), Is.EqualTo(exactFitFragments));

            Assert.That(overflowResult.IsSuccess, Is.True);
            Assert.That(overflowResult.Pages, Has.Count.EqualTo(2));
            Assert.That(overflowResult.Pages[0].PageNumberText, Is.EqualTo("Page 1 of 2"));
            Assert.That(overflowResult.Pages[1].PageNumberText, Is.EqualTo("Page 2 of 2"));
            Assert.That(overflowResult.Pages[1].HeaderReferenceText, Is.EqualTo(TrainCardPaginator.ContinuedFromPageOneText));
            Assert.That(overflowResult.Pages[1].ContinuationBannerText, Is.Null);
            Assert.That(overflowResult.Pages[1].Fragments.Select(f => f.Fragment.Position), Is.EqualTo(ExpectedPageTwoPositions));
            Assert.That(overflowResult.Pages[1].Fragments.All(f => !f.IsContinuation), Is.True);
            Assert.That(overflowResult.Pages.SelectMany(p => p.Fragments.Select(f => f.Fragment)), Is.EqualTo(overflowFragments));
        }
    }

    [Test]
    public static void Paginate_SixtyPositions_PreservesUninterruptedPositionsTimestampAndRepeatedHeaders()
    {
        var snapshot = CreateSnapshot(60);
        // Usable height = 560 - 45 - 25 = 490; each 2-line position is 54 DIP -> 9 positions per full page.
        var metrics = new TrainCardPageMetrics(500, 560, 45, 25, 11.0);
        var fragments = new List<TrainCardMeasuredFragment>
        {
            new(TrainCardFragmentScope.CardHeader, null, null, "Title", 0, 10, "RE 14 Card", 60)
        };

        for (var i = 0; i < 60; i++)
        {
            fragments.Add(new(TrainCardFragmentScope.Position, i, i + 1, "Summary", 0, 10, $"Pos {i + 1}", 30));
            fragments.Add(new(TrainCardFragmentScope.Position, i, i + 1, "Identity", 0, 14, $"Guid {i + 1}", 24));
        }

        var result = TrainCardPaginator.Paginate(snapshot, metrics, fragments);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Pages, Has.Count.GreaterThan(6));
            Assert.That(result.Snapshot, Is.SameAs(snapshot));
            Assert.That(result.Pages.All(p => p.CreatedAt == FixedCreatedAt), Is.True);
            Assert.That(result.Pages.All(p => p.RepeatedHeaderTitle == TrainCardPaginator.RepeatedHeaderTitle), Is.True);
            Assert.That(result.Pages.Select(p => p.PageNumber), Is.EqualTo(Enumerable.Range(1, result.Pages.Count)));
            Assert.That(result.Pages.All(p => p.PageCount == result.Pages.Count), Is.True);

            var flattened = result.Pages.SelectMany(p => p.Fragments).ToArray();
            Assert.That(flattened.Select(f => f.OriginalFragmentIndex), Is.EqualTo(Enumerable.Range(0, fragments.Count)));
            Assert.That(flattened.Select(f => f.Fragment), Is.EqualTo(fragments));

            var distinctPositions = flattened
                .Where(f => f.Fragment.Position.HasValue)
                .Select(f => f.Fragment.Position!.Value)
                .Distinct()
                .ToArray();
            Assert.That(distinctPositions, Is.EqualTo(Enumerable.Range(1, 60)));
        }
    }

    [Test]
    public static void Paginate_OverheightSinglePosition_SplitsAtLineBoundariesWithSamePositionContinuationLabels()
    {
        var snapshot = CreateSnapshot(3);
        // Usable height = 260 - 40 - 20 = 200.
        var metrics = new TrainCardPageMetrics(420, 260, 40, 20, 11.0);
        var fragments = new List<TrainCardMeasuredFragment>
        {
            new(TrainCardFragmentScope.CardHeader, null, null, "Title", 0, 8, "Card Hdr", 50),
            new(TrainCardFragmentScope.Position, 0, 1, "Summary", 0, 5, "Pos 1", 60)
        };

        // Position 2 has 11 lines of 45 DIP each = 495 DIP (> 200 usable height), spanning 3 pages.
        for (var line = 0; line < 11; line++)
        {
            fragments.Add(new(TrainCardFragmentScope.Position, 1, 2, "Name", line * 20, 20, $"LongLine-{line}", 45));
        }

        fragments.Add(new(TrainCardFragmentScope.Position, 2, 3, "Summary", 0, 5, "Pos 3", 60));

        var result = TrainCardPaginator.Paginate(snapshot, metrics, fragments);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Pages.All(p => p.Fragments.Count > 0), Is.True);
            Assert.That(result.Pages.SelectMany(p => p.Fragments.Select(f => f.Fragment)), Is.EqualTo(fragments));

            var pos2Pages = result.Pages.Where(p => p.Fragments.Any(f => f.Fragment.Position == 2)).ToArray();
            Assert.That(pos2Pages, Has.Length.GreaterThanOrEqualTo(3));

            // First chunk of Position 2 is not a continuation; subsequent pages carrying Position 2 are labeled continuations.
            var firstPos2Fragment = pos2Pages[0].Fragments.First(f => f.Fragment.Position == 2);
            Assert.That(firstPos2Fragment.IsContinuation, Is.False);
            Assert.That(firstPos2Fragment.ContinuationLabel, Is.Null);

            foreach (var continuationPage in pos2Pages.Skip(1))
            {
                Assert.That(continuationPage.ContinuationBannerText, Is.EqualTo("Position 2 (continued)"));
                var continuedFragments = continuationPage.Fragments.Where(f => f.Fragment.Position == 2).ToArray();
                Assert.That(continuedFragments, Is.Not.Empty);
                Assert.That(continuedFragments.All(f => f.IsContinuation && f.ContinuationLabel == "Position 2 (continued)"), Is.True);
            }
        }
    }

    [Test]
    public static void Paginate_CardHeaderIdentitiesTallerThanOnePage_ContinueAsBodyFragmentsUnderBoundedRepeatedHeader()
    {
        var snapshot = CreateSnapshot(1);
        // Usable height = 220 - 40 - 20 = 160.
        var metrics = new TrainCardPageMetrics(400, 220, 40, 20, 11.0);
        var fragments = new List<TrainCardMeasuredFragment>();
        for (var i = 0; i < 9; i++)
        {
            fragments.Add(new(TrainCardFragmentScope.CardHeader, null, null, "TrainName", i * 30, 30, $"VeryLongTrainTitlePart-{i}", 45));
        }

        fragments.Add(new(TrainCardFragmentScope.Position, 0, 1, "Summary", 0, 5, "Pos 1", 50));

        var result = TrainCardPaginator.Paginate(snapshot, metrics, fragments);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.IsSuccess, Is.True);
            Assert.That(result.Pages, Has.Count.EqualTo(4));
            Assert.That(result.Pages[0].ContinuationBannerText, Is.Null);
            Assert.That(result.Pages[1].ContinuationBannerText, Is.EqualTo(TrainCardPaginator.CardIdentityContinuationText));
            Assert.That(result.Pages[2].ContinuationBannerText, Is.EqualTo(TrainCardPaginator.CardIdentityContinuationText));
            Assert.That(result.Pages[3].ContinuationBannerText, Is.Null);
            Assert.That(result.Pages.SelectMany(p => p.Fragments.Select(f => f.Fragment)), Is.EqualTo(fragments));
        }
    }

    [Test]
    public static void Paginate_EnlargedWindowsTextScaleFragments_FlowOntoMorePagesWithoutShrinkingBelowElevenPoints()
    {
        var snapshot = CreateSnapshot(4);
        var normalMetrics = new TrainCardPageMetrics(420, 300, 40, 20, 11.0);
        var scaledMetrics = new TrainCardPageMetrics(420, 300, 70, 35, 22.0);

        var normalFragments = Enumerable.Range(0, 4)
            .Select(i => new TrainCardMeasuredFragment(TrainCardFragmentScope.Position, i, i + 1, "Summary", 0, 6, $"Row {i + 1}", 45))
            .Prepend(new TrainCardMeasuredFragment(TrainCardFragmentScope.CardHeader, null, null, "Title", 0, 5, "Title", 40))
            .ToArray();
        var scaledFragments = normalFragments
            .Select(f => f with { Height = f.Height * 2.0 })
            .ToArray();

        var normalResult = TrainCardPaginator.Paginate(snapshot, normalMetrics, normalFragments);
        var scaledResult = TrainCardPaginator.Paginate(snapshot, scaledMetrics, scaledFragments);
        var shrunkBelowFloorResult = TrainCardPaginator.Paginate(
            snapshot,
            normalMetrics with { BodyFontSizePoints = 10.5 },
            normalFragments);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(normalResult.IsSuccess, Is.True);
            Assert.That(scaledResult.IsSuccess, Is.True);
            Assert.That(scaledResult.Pages, Has.Count.GreaterThan(normalResult.Pages.Count));
            Assert.That(scaledResult.Metrics.BodyFontSizePoints, Is.EqualTo(22.0));
            Assert.That(scaledResult.Pages.SelectMany(p => p.Fragments.Select(f => f.Fragment)), Is.EqualTo(scaledFragments));

            Assert.That(shrunkBelowFloorResult.IsSuccess, Is.False);
            Assert.That(shrunkBelowFloorResult.Pages, Is.Empty);
            Assert.That(shrunkBelowFloorResult.FailureReason, Does.Contain("11"));
        }
    }

    [Test]
    public static void Paginate_NonpositivePrintableAreaOrFragmentLargerThanEmptyPage_FailsExplicitlyWithoutBlankPages()
    {
        var snapshot = CreateSnapshot(1);
        var validFragment = new TrainCardMeasuredFragment(TrainCardFragmentScope.CardHeader, null, null, "Title", 0, 5, "Title", 50);

        TrainCardMeasuredFragment[] singleValid = [validFragment];
        TrainCardMeasuredFragment[] singleZeroHeight = [validFragment with { Height = 0 }];
        TrainCardMeasuredFragment[] singleOversized = [validFragment with { Height = 240.1 }];

        var zeroWidth = TrainCardPaginator.Paginate(snapshot, new(0, 300, 40, 20, 11.0), singleValid);
        var noUsableHeight = TrainCardPaginator.Paginate(snapshot, new(400, 100, 70, 30, 11.0), singleValid);
        var negativeHeader = TrainCardPaginator.Paginate(snapshot, new(400, 300, -5, 20, 11.0), singleValid);
        var emptyFragments = TrainCardPaginator.Paginate(
            snapshot,
            new(400, 300, 40, 20, 11.0),
            Array.Empty<TrainCardMeasuredFragment>());
        var zeroHeightFragment = TrainCardPaginator.Paginate(
            snapshot,
            new(400, 300, 40, 20, 11.0),
            singleZeroHeight);
        var oversizedSingleFragment = TrainCardPaginator.Paginate(
            snapshot,
            new(400, 300, 40, 20, 11.0),
            singleOversized);

        using (Assert.EnterMultipleScope())
        {
            foreach (var failure in new[]
            {
                zeroWidth,
                noUsableHeight,
                negativeHeader,
                emptyFragments,
                zeroHeightFragment,
                oversizedSingleFragment
            })
            {
                Assert.That(failure.IsSuccess, Is.False);
                Assert.That(failure.Pages, Is.Empty);
                Assert.That(failure.FailureReason, Is.Not.Null.And.Not.Empty);
            }
        }
    }

    [Test]
    public static void Paginate_WithContinuationBannerHeight_ReservesBannerSpaceAndFailsIfContinuationFragmentExceedsCapacity()
    {
        var snapshot = CreateSnapshot(2);
        // Usable height = 260 - 40 - 20 = 200; continuation usable height = 200 - 30 = 170.
        var metrics = new TrainCardPageMetrics(420, 260, 40, 20, 11.0, ContinuationBannerHeight: 30);

        var splitFragments = new List<TrainCardMeasuredFragment>
        {
            new(TrainCardFragmentScope.CardHeader, null, null, "Title", 0, 8, "Card Hdr", 60),
            new(TrainCardFragmentScope.Position, 0, 1, "Summary", 0, 5, "Pos 1", 80)
        };
        for (var i = 0; i < 6; i++)
        {
            splitFragments.Add(new(TrainCardFragmentScope.Position, 1, 2, "Name", i * 10, 10, $"Pos2-Line-{i}", 50));
        }

        var splitResult = TrainCardPaginator.Paginate(snapshot, metrics, splitFragments);

        // First fragment fits on normal page (180 <= 200), but second fragment needs a continuation page and is 180 > 170.
        var impossibleContinuationFragments = new TrainCardMeasuredFragment[]
        {
            new(TrainCardFragmentScope.Position, 0, 1, "Line1", 0, 5, "Line1", 180),
            new(TrainCardFragmentScope.Position, 0, 1, "Line2", 0, 5, "Line2", 180)
        };
        var failedResult = TrainCardPaginator.Paginate(snapshot, metrics, impossibleContinuationFragments);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(splitResult.IsSuccess, Is.True);
            Assert.That(splitResult.Pages, Has.Count.GreaterThanOrEqualTo(3));
            Assert.That(splitResult.Pages[1].ContinuationBannerText, Is.EqualTo("Position 2 (continued)"));
            Assert.That(splitResult.Pages[1].UsableBodyHeight, Is.EqualTo(170));
            Assert.That(splitResult.Pages[1].UsedBodyHeight, Is.LessThanOrEqualTo(170));
            Assert.That(splitResult.Pages[1].UsedBodyHeight + metrics.ContinuationBannerHeight, Is.LessThanOrEqualTo(metrics.UsableBodyHeight));
            Assert.That(splitResult.Pages.SelectMany(p => p.Fragments.Select(f => f.Fragment)), Is.EqualTo(splitFragments));

            Assert.That(failedResult.IsSuccess, Is.False);
            Assert.That(failedResult.Pages, Is.Empty);
            Assert.That(failedResult.FailureReason, Does.Contain("continuation"));
        }
    }
}
