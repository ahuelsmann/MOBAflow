// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Service;

using System.Globalization;

/// <summary>
/// Section of the planned train consist card to which a measured text fragment belongs.
/// </summary>
public enum TrainCardFragmentScope
{
    /// <summary>Complete card header, identities, provenance, source diagnostics, or empty/unavailable notice.</summary>
    CardHeader,

    /// <summary>An ordered consist position row.</summary>
    Position
}

/// <summary>
/// One measured, pre-wrapped text fragment produced by the host print adapter in reading order.
/// </summary>
public sealed record TrainCardMeasuredFragment(
    TrainCardFragmentScope Scope,
    int? SourceIndex,
    int? Position,
    string Field,
    int TextStart,
    int TextLength,
    string Text,
    double Height);

/// <summary>
/// Page geometry and reserved header/footer extents in device-independent pixels, plus scaled body font size in points.
/// </summary>
/// <param name="PrintableWidth">Imageable page width in DIPs.</param>
/// <param name="PrintableHeight">Imageable page height in DIPs.</param>
/// <param name="HeaderHeight">Reserved height for the bounded repeated page header.</param>
/// <param name="FooterHeight">Reserved height for the page footer.</param>
/// <param name="BodyFontSizePoints">Scaled body font size in typographic points (must be at least 11 pt).</param>
/// <param name="ContinuationBannerHeight">Reserved height subtracted from body capacity on continuation pages that display a continuation banner.</param>
public sealed record TrainCardPageMetrics(
    double PrintableWidth,
    double PrintableHeight,
    double HeaderHeight,
    double FooterHeight,
    double BodyFontSizePoints,
    double ContinuationBannerHeight = 0.0)
{
    /// <summary>Minimum allowed body text size in typographic points for A5 readability.</summary>
    public const double MinBodyFontSizePoints = 11.0;

    /// <summary>Gets usable vertical body height after reserving the bounded repeated header and page footer.</summary>
    public double UsableBodyHeight => PrintableHeight - HeaderHeight - FooterHeight;

    /// <summary>Gets usable vertical body height on continuation pages after also reserving <see cref="ContinuationBannerHeight"/>.</summary>
    public double ContinuationUsableBodyHeight => UsableBodyHeight - ContinuationBannerHeight;
}

/// <summary>
/// A measured fragment placed onto a specific print page with continuation metadata.
/// </summary>
public sealed record TrainCardPlacedFragment(
    int OriginalFragmentIndex,
    TrainCardMeasuredFragment Fragment,
    bool IsContinuation,
    string? ContinuationLabel);

/// <summary>
/// One planned print page derived from an existing <see cref="TrainCardSnapshot"/>.
/// </summary>
public sealed record TrainCardPrintPage(
    int PageNumber,
    int PageCount,
    string RepeatedHeaderTitle,
    DateTimeOffset CreatedAt,
    string HeaderReferenceText,
    string? ContinuationBannerText,
    double UsedBodyHeight,
    double UsableBodyHeight,
    IReadOnlyList<TrainCardPlacedFragment> Fragments)
{
    /// <summary>Gets formatted <c>Page x of y</c> footer text.</summary>
    public string PageNumberText => string.Create(CultureInfo.InvariantCulture, $"Page {PageNumber} of {PageCount}");

    /// <summary>Gets unambiguous formatted creation timestamp matching the card snapshot.</summary>
    public string FormattedCreatedAt => CreatedAt.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);
}

/// <summary>
/// Result of pure measured-fragment pagination for a <see cref="TrainCardSnapshot"/>.
/// </summary>
public sealed record TrainCardPaginationResult(
    bool IsSuccess,
    TrainCardSnapshot Snapshot,
    TrainCardPageMetrics Metrics,
    IReadOnlyList<TrainCardPrintPage> Pages,
    string? FailureReason = null);

/// <summary>
/// Pure, UI-framework-free paginator for measured train consist card text fragments.
/// </summary>
public static class TrainCardPaginator
{
    /// <summary>Bounded title repeated on every page header.</summary>
    public const string RepeatedHeaderTitle = "Train card";

    /// <summary>Reference shown in the bounded header of page 2 and later.</summary>
    public const string ContinuedFromPageOneText = "Continued from page 1";

    /// <summary>Continuation banner when page-1 card header/identity text overflows onto additional pages.</summary>
    public const string CardIdentityContinuationText = "Card identity (continued)";

    /// <summary>
    /// Paginates ordered <paramref name="fragments"/> for <paramref name="snapshot"/> within <paramref name="metrics"/>.
    /// </summary>
    public static TrainCardPaginationResult Paginate(
        TrainCardSnapshot snapshot,
        TrainCardPageMetrics metrics,
        IReadOnlyList<TrainCardMeasuredFragment> fragments)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(fragments);

        if (ValidateInputs(metrics, fragments) is { } validationError)
        {
            return new TrainCardPaginationResult(
                IsSuccess: false,
                Snapshot: snapshot,
                Metrics: metrics,
                Pages: Array.Empty<TrainCardPrintPage>(),
                FailureReason: validationError);
        }

        var usableBodyHeight = metrics.UsableBodyHeight;
        var continuationUsableHeight = metrics.ContinuationUsableBodyHeight;
        var blocks = GroupIntoBlocks(fragments);
        var rawPages = new List<RawPage>();
        var currentFragments = new List<TrainCardPlacedFragment>();
        var currentUsedHeight = 0.0;
        string? currentContinuationBanner = null;

        double CurrentPageCapacity() =>
            currentContinuationBanner is null ? usableBodyHeight : continuationUsableHeight;

        void FlushAndStartNewPage(string? nextBanner)
        {
            if (currentFragments.Count > 0)
            {
                rawPages.Add(new RawPage(currentContinuationBanner, currentUsedHeight, CurrentPageCapacity(), [.. currentFragments]));
                currentFragments.Clear();
                currentUsedHeight = 0.0;
            }

            currentContinuationBanner = nextBanner;
        }

        foreach (var block in blocks)
        {
            if (block.Scope == TrainCardFragmentScope.CardHeader)
            {
                var placedAnyInHeader = false;
                var onContinuationPage = false;
                foreach (var (originalIndex, fragment) in block.Items)
                {
                    if (currentFragments.Count > 0 && currentUsedHeight + fragment.Height > CurrentPageCapacity())
                    {
                        var banner = placedAnyInHeader ? CardIdentityContinuationText : null;
                        FlushAndStartNewPage(banner);
                        onContinuationPage = placedAnyInHeader;
                    }

                    if (fragment.Height > CurrentPageCapacity())
                    {
                        return new TrainCardPaginationResult(
                            IsSuccess: false,
                            Snapshot: snapshot,
                            Metrics: metrics,
                            Pages: Array.Empty<TrainCardPrintPage>(),
                            FailureReason: string.Create(
                                CultureInfo.InvariantCulture,
                                $"Measured fragment at index {originalIndex} ('{fragment.Field}', height {fragment.Height:0.##}) exceeds continuation usable page height ({CurrentPageCapacity():0.##})."));
                    }

                    var label = onContinuationPage ? CardIdentityContinuationText : null;
                    currentFragments.Add(new TrainCardPlacedFragment(originalIndex, fragment, onContinuationPage, label));
                    currentUsedHeight += fragment.Height;
                    placedAnyInHeader = true;
                }

                continue;
            }

            var positionNumber = block.Position!.Value;
            var continuationLabel = string.Create(CultureInfo.InvariantCulture, $"Position {positionNumber} (continued)");
            var blockHeight = 0.0;
            foreach (var (_, fragment) in block.Items)
            {
                blockHeight += fragment.Height;
            }

            if (blockHeight <= usableBodyHeight)
            {
                if (currentFragments.Count > 0 && currentUsedHeight + blockHeight > CurrentPageCapacity())
                {
                    FlushAndStartNewPage(nextBanner: null);
                }

                foreach (var (originalIndex, fragment) in block.Items)
                {
                    currentFragments.Add(new TrainCardPlacedFragment(originalIndex, fragment, IsContinuation: false, ContinuationLabel: null));
                    currentUsedHeight += fragment.Height;
                }

                continue;
            }

            // Overheight single position: start on a fresh page if even its first line cannot fit in remaining space,
            // then split across pages at fragment boundaries with explicit same-position continuation labels.
            if (currentFragments.Count > 0 && currentUsedHeight + block.Items[0].Fragment.Height > CurrentPageCapacity())
            {
                FlushAndStartNewPage(nextBanner: null);
            }

            var splitContinuation = false;
            foreach (var (originalIndex, fragment) in block.Items)
            {
                if (currentFragments.Count > 0 && currentUsedHeight + fragment.Height > CurrentPageCapacity())
                {
                    FlushAndStartNewPage(continuationLabel);
                    splitContinuation = true;
                }

                if (fragment.Height > CurrentPageCapacity())
                {
                    return new TrainCardPaginationResult(
                        IsSuccess: false,
                        Snapshot: snapshot,
                        Metrics: metrics,
                        Pages: Array.Empty<TrainCardPrintPage>(),
                        FailureReason: string.Create(
                            CultureInfo.InvariantCulture,
                            $"Measured fragment at index {originalIndex} ('{fragment.Field}', height {fragment.Height:0.##}) exceeds continuation usable page height ({CurrentPageCapacity():0.##})."));
                }

                var label = splitContinuation ? continuationLabel : null;
                currentFragments.Add(new TrainCardPlacedFragment(originalIndex, fragment, splitContinuation, label));
                currentUsedHeight += fragment.Height;
            }
        }

        if (currentFragments.Count > 0)
        {
            rawPages.Add(new RawPage(currentContinuationBanner, currentUsedHeight, CurrentPageCapacity(), [.. currentFragments]));
        }

        var pageCount = rawPages.Count;
        var finalizedPages = new TrainCardPrintPage[pageCount];
        for (var i = 0; i < pageCount; i++)
        {
            var raw = rawPages[i];
            var pageNumber = i + 1;
            var headerReference = pageNumber == 1 ? snapshot.SourceLabel : ContinuedFromPageOneText;
            finalizedPages[i] = new TrainCardPrintPage(
                PageNumber: pageNumber,
                PageCount: pageCount,
                RepeatedHeaderTitle: RepeatedHeaderTitle,
                CreatedAt: snapshot.CreatedAt,
                HeaderReferenceText: headerReference,
                ContinuationBannerText: raw.ContinuationBanner,
                UsedBodyHeight: raw.UsedBodyHeight,
                UsableBodyHeight: raw.UsableBodyHeight,
                Fragments: Array.AsReadOnly(raw.Fragments));
        }

        return new TrainCardPaginationResult(
            IsSuccess: true,
            Snapshot: snapshot,
            Metrics: metrics,
            Pages: Array.AsReadOnly(finalizedPages));
    }

    private static string? ValidateInputs(
        TrainCardPageMetrics metrics,
        IReadOnlyList<TrainCardMeasuredFragment> fragments)
    {
        if (!double.IsFinite(metrics.PrintableWidth) || metrics.PrintableWidth <= 0)
        {
            return "Printable page width must be positive and finite.";
        }

        if (!double.IsFinite(metrics.PrintableHeight) || metrics.PrintableHeight <= 0)
        {
            return "Printable page height must be positive and finite.";
        }

        if (!double.IsFinite(metrics.HeaderHeight) || metrics.HeaderHeight < 0
            || !double.IsFinite(metrics.FooterHeight) || metrics.FooterHeight < 0
            || !double.IsFinite(metrics.ContinuationBannerHeight) || metrics.ContinuationBannerHeight < 0)
        {
            return "Reserved page header, continuation banner, and footer heights must be non-negative and finite.";
        }

        if (!double.IsFinite(metrics.BodyFontSizePoints)
            || metrics.BodyFontSizePoints < TrainCardPageMetrics.MinBodyFontSizePoints)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Body font size ({metrics.BodyFontSizePoints:0.##} pt) must be at least {TrainCardPageMetrics.MinBodyFontSizePoints:0.##} pt.");
        }

        var usableBodyHeight = metrics.UsableBodyHeight;
        if (!double.IsFinite(usableBodyHeight) || usableBodyHeight <= 0)
        {
            return "Imageable page area is too small after reserving the bounded header and footer.";
        }

        var continuationUsableHeight = metrics.ContinuationUsableBodyHeight;
        if (!double.IsFinite(continuationUsableHeight) || continuationUsableHeight <= 0)
        {
            return "Imageable page area is too small after reserving the bounded header, continuation banner, and footer.";
        }

        if (fragments.Count == 0)
        {
            return "No measured train card fragments were provided for pagination.";
        }

        for (var i = 0; i < fragments.Count; i++)
        {
            var fragment = fragments[i];
            if (fragment is null)
            {
                return string.Create(CultureInfo.InvariantCulture, $"Measured fragment at index {i} is null.");
            }

            if (!double.IsFinite(fragment.Height) || fragment.Height <= 0)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"Measured fragment at index {i} ('{fragment.Field}') must have a positive finite height.");
            }

            if (fragment.Height > usableBodyHeight)
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"Measured fragment at index {i} ('{fragment.Field}', height {fragment.Height:0.##}) exceeds an empty usable page ({usableBodyHeight:0.##}).");
            }

            if (fragment.TextStart < 0 || fragment.TextLength < 0)
            {
                return string.Create(CultureInfo.InvariantCulture, $"Measured fragment at index {i} has an invalid text range.");
            }

            if (fragment.Scope == TrainCardFragmentScope.Position
                && (!fragment.SourceIndex.HasValue
                    || fragment.SourceIndex.Value < 0
                    || !fragment.Position.HasValue
                    || fragment.Position.Value != fragment.SourceIndex.Value + 1))
            {
                return string.Create(
                    CultureInfo.InvariantCulture,
                    $"Position fragment at index {i} must carry consistent zero-based SourceIndex and one-based Position.");
            }
        }

        return null;
    }

    private static List<FragmentBlock> GroupIntoBlocks(IReadOnlyList<TrainCardMeasuredFragment> fragments)
    {
        var blocks = new List<FragmentBlock>();
        for (var i = 0; i < fragments.Count; i++)
        {
            var fragment = fragments[i];
            if (blocks.Count > 0
                && blocks[^1].Scope == fragment.Scope
                && blocks[^1].SourceIndex == fragment.SourceIndex)
            {
                blocks[^1].Items.Add((i, fragment));
            }
            else
            {
                var block = new FragmentBlock(fragment.Scope, fragment.SourceIndex, fragment.Position);
                block.Items.Add((i, fragment));
                blocks.Add(block);
            }
        }

        return blocks;
    }

    private sealed record FragmentBlock(
        TrainCardFragmentScope Scope,
        int? SourceIndex,
        int? Position)
    {
        public List<(int OriginalIndex, TrainCardMeasuredFragment Fragment)> Items { get; } = [];
    }

    private sealed record RawPage(
        string? ContinuationBanner,
        double UsedBodyHeight,
        double UsableBodyHeight,
        TrainCardPlacedFragment[] Fragments);
}
