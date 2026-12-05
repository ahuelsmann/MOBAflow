// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Service;

using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Printing;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;
using Windows.Foundation;
using Windows.Graphics.Printing;
using Windows.UI;
using Windows.UI.Text;
using Windows.UI.ViewManagement;

/// <summary>
/// Window-bound WinUI print adapter for an already materialized <see cref="TrainCardSnapshot"/>.
/// Measures wrapped line fragments at least 11 pt scaled once by <see cref="UISettings.TextScaleFactor"/>,
/// plans multipage A5 portrait output through <see cref="TrainCardPaginator"/>, and submits identical finalized pages.
/// </summary>
internal sealed partial class TrainCardPrintService : ITrainCardPrintService
{
    private const double DipPerInch = 96.0;
    private const double PointsPerInch = 72.0;
    private const double MillimetersPerInch = 25.4;
    private const double SectionPaddingDip = 8.0;
    private const double FragmentSpacingDip = 2.0;
    private const string PhotoField = "Photo";

    private readonly WinUiWindowContext _windowContext;
    private readonly IUiDispatcher _uiDispatcher;
    private readonly ILogger<TrainCardPrintService> _logger;

    public TrainCardPrintService(
        WinUiWindowContext windowContext,
        IUiDispatcher uiDispatcher,
        ILogger<TrainCardPrintService> logger)
    {
        ArgumentNullException.ThrowIfNull(windowContext);
        ArgumentNullException.ThrowIfNull(uiDispatcher);
        ArgumentNullException.ThrowIfNull(logger);

        _windowContext = windowContext;
        _uiDispatcher = uiDispatcher;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<TrainCardPrintResult> PrintAsync(
        TrainCardSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        if (cancellationToken.IsCancellationRequested)
        {
            return new TrainCardPrintResult(
                TrainCardPrintStatus.Cancelled,
                "Print preparation was cancelled. The planned consist card remains open.");
        }

        return await _uiDispatcher.InvokeOnUiAsync(() => PrintOnUiThreadAsync(snapshot, cancellationToken))
            .ConfigureAwait(false);
    }

    private async Task<TrainCardPrintResult> PrintOnUiThreadAsync(
        TrainCardSnapshot snapshot,
        CancellationToken cancellationToken)
    {
        nint hwnd;
        try
        {
            var windowId = _windowContext.RequireWindowId();
            hwnd = Win32Interop.GetWindowFromWindowId(windowId);
        }
        catch (InvalidOperationException ex)
        {
            LogWindowContextUnavailable(_logger, ex);
            return new TrainCardPrintResult(
                TrainCardPrintStatus.Unsupported,
                "Printing is unavailable because the main window is not initialized.");
        }
        catch (COMException ex)
        {
            LogWindowHandleResolutionFailed(_logger, ex);
            return new TrainCardPrintResult(
                TrainCardPrintStatus.Unsupported,
                "Printing is unavailable for the active window.");
        }

        if (hwnd == 0 || !IsPrintManagerSupported())
        {
            return new TrainCardPrintResult(
                TrainCardPrintStatus.Unsupported,
                "Windows printing is unsupported on this device or window.");
        }

        using var session = new PrintSession(snapshot, hwnd, _uiDispatcher, _logger);
        return await session.RunAsync(cancellationToken).ConfigureAwait(true);
    }

    private static bool IsPrintManagerSupported()
    {
        try
        {
            return PrintManager.IsSupported();
        }
        catch (COMException)
        {
            return false;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    private static double ReadTextScaleFactor()
    {
        try
        {
            var factor = new UISettings().TextScaleFactor;
            return double.IsFinite(factor) && factor >= 1.0 ? factor : 1.0;
        }
        catch (COMException)
        {
            return 1.0;
        }
    }

    private static double PointsToDip(double points) => points * (DipPerInch / PointsPerInch);

    private static bool IsIsoA5Portrait(PrintPageDescription description) =>
        TrainCardPrintPolicy.IsIsoA5Portrait(description.PageSize.Width, description.PageSize.Height);

    private static string BuildMediaNote(PrintPageDescription description, bool usedRequestedA5Portrait)
    {
        if (usedRequestedA5Portrait)
        {
            return string.Empty;
        }

        var widthMm = (description.PageSize.Width / DipPerInch) * MillimetersPerInch;
        var heightMm = (description.PageSize.Height / DipPerInch) * MillimetersPerInch;
        var orientation = description.PageSize.Height >= description.PageSize.Width ? "portrait" : "landscape";
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Selected printer provided {widthMm:0.#} × {heightMm:0.#} mm ({orientation}) instead of ISO A5 portrait.");
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Print requested before main window context initialization")]
    private static partial void LogWindowContextUnavailable(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Failed to resolve Win32 window handle for printing")]
    private static partial void LogWindowHandleResolutionFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Unable to initialize PrintManager or PrintDocument")]
    private static partial void LogPrintInitializationFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "PrintManager is unsupported")]
    private static partial void LogPrintUnsupported(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ShowPrintUIForWindowAsync failed")]
    private static partial void LogShowPrintUiFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Print callback {Stage} failed; completing the print session as Failed")]
    private static partial void LogPrintCallbackFailed(ILogger logger, string stage, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "ShowPrintUIForWindowAsync invalid operation")]
    private static partial void LogShowPrintUiInvalidOperation(ILogger logger, Exception ex);

    private sealed partial class PrintSession(
        TrainCardSnapshot snapshot,
        nint hwnd,
        IUiDispatcher uiDispatcher,
        ILogger<TrainCardPrintService> logger) : IDisposable
    {
        private readonly TaskCompletionSource<TrainCardPrintResult> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private PrintManager? _printManager;
        private PrintDocument? _printDocument;
        private IPrintDocumentSource? _documentSource;
        private PrintTask? _activePrintTask;
        private readonly Lock _failureLock = new();
        private List<UIElement> _finalizedPages = [];
        private bool _lastUsedA5Portrait;
        private string? _lastMediaNote;
        private string? _lastPaginationFailure;
        private bool _disposed;
        private readonly Dictionary<int, TrainCardPhotoLoader.LoadedPhoto> _photos = [];
        private readonly Dictionary<int, (double Width, double Height)> _photoSizes = [];

        /// <summary>Decodes the stored locomotive photos once on the UI thread; missing or unreadable photos are skipped.</summary>
        private async Task LoadPhotosAsync(CancellationToken cancellationToken)
        {
            foreach (var pos in snapshot.Positions)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                if (!pos.HasPhoto)
                {
                    continue;
                }

                var photo = await TrainCardPhotoLoader.LoadAsync(pos.PhotoPath).ConfigureAwait(true);
                if (photo is not null)
                {
                    _photos[pos.SourceIndex] = photo;
                }
            }
        }

        public async Task<TrainCardPrintResult> RunAsync(CancellationToken cancellationToken)
        {
            await LoadPhotosAsync(cancellationToken).ConfigureAwait(true);

            try
            {
                _printManager = PrintManagerInterop.GetForWindow(hwnd);
                _printDocument = new PrintDocument();
                _documentSource = _printDocument.DocumentSource;

                _printManager.PrintTaskRequested += OnPrintTaskRequested;
                _printDocument.Paginate += OnPaginate;
                _printDocument.GetPreviewPage += OnGetPreviewPage;
                _printDocument.AddPages += OnAddPages;
            }
            catch (COMException ex)
            {
                LogPrintInitializationFailed(logger, ex);
                return new TrainCardPrintResult(
                    TrainCardPrintStatus.Unsupported,
                    $"Printing could not be initialized: {ex.Message}");
            }
            catch (NotSupportedException ex)
            {
                LogPrintUnsupported(logger, ex);
                return new TrainCardPrintResult(
                    TrainCardPrintStatus.Unsupported,
                    ex.Message);
            }

            using var cancellationRegistration = cancellationToken.Register(() =>
                _completion.TrySetResult(new TrainCardPrintResult(
                    TrainCardPrintStatus.Cancelled,
                    "Print preparation was cancelled. The planned consist card remains open.")));

            try
            {
                var shown = await PrintManagerInterop.ShowPrintUIForWindowAsync(hwnd).AsTask().ConfigureAwait(true);
                if (!shown)
                {
                    _completion.TrySetResult(new TrainCardPrintResult(
                        TrainCardPrintStatus.Failed,
                        "Windows could not open the print preparation dialog."));
                }
            }
            catch (OperationCanceledException)
            {
                _completion.TrySetResult(new TrainCardPrintResult(
                    TrainCardPrintStatus.Cancelled,
                    "Print preparation was cancelled. The planned consist card remains open."));
            }
            catch (COMException ex)
            {
                LogShowPrintUiFailed(logger, ex);
                _completion.TrySetResult(new TrainCardPrintResult(
                    TrainCardPrintStatus.Unsupported,
                    $"Windows print dialog could not be opened: {ex.Message}"));
            }
            catch (InvalidOperationException ex)
            {
                LogShowPrintUiInvalidOperation(logger, ex);
                _completion.TrySetResult(new TrainCardPrintResult(
                    TrainCardPrintStatus.Failed,
                    $"Print preparation failed: {ex.Message}"));
            }

            return await _completion.Task.ConfigureAwait(true);
        }

        private void OnPrintTaskRequested(PrintManager sender, PrintTaskRequestedEventArgs args) =>
            Guard("requesting the print task", () => RequestPrintTask(sender, args));

        private void RequestPrintTask(PrintManager sender, PrintTaskRequestedEventArgs args)
        {
            _ = sender;
            if (_disposed || _documentSource is null)
            {
                return;
            }

            var jobTitle = string.IsNullOrWhiteSpace(snapshot.TrainName)
                ? "Train consist card"
                : $"Train card - {snapshot.TrainName}";
            var printTask = args.Request.CreatePrintTask(jobTitle, sourceArgs =>
            {
                if (!_disposed && _documentSource is not null)
                {
                    Guard("attaching the document source", () => sourceArgs.SetSource(_documentSource));
                }
            });

            _activePrintTask = printTask;
            printTask.Completed += OnPrintTaskCompleted;

            TryConfigureA5PortraitOptions(printTask.Options);
        }

        private static void TryConfigureA5PortraitOptions(PrintTaskOptions options)
        {
            try
            {
                if (!options.DisplayedOptions.Contains(StandardPrintTaskOptions.MediaSize))
                {
                    options.DisplayedOptions.Add(StandardPrintTaskOptions.MediaSize);
                }

                if (!options.DisplayedOptions.Contains(StandardPrintTaskOptions.Orientation))
                {
                    options.DisplayedOptions.Add(StandardPrintTaskOptions.Orientation);
                }

                options.MediaSize = PrintMediaSize.IsoA5;
                options.Orientation = PrintOrientation.Portrait;
            }
            catch (COMException)
            {
                // Some virtual drivers restrict option mutations until Paginate; actual values come from GetPageDescription.
            }
            catch (NotSupportedException)
            {
                // Keep printer defaults when A5 or orientation customization is unsupported.
            }
        }

        private void OnPaginate(object sender, PaginateEventArgs e) =>
            Guard("preparing the pages", () => Paginate(sender, e), FinishPreviewAsEmpty);

        private void Paginate(object sender, PaginateEventArgs e)
        {
            _ = sender;
            if (_disposed || _printDocument is null)
            {
                return;
            }

            var description = e.PrintTaskOptions.GetPageDescription(1);
            var scaleFactor = ReadTextScaleFactor();
            var bodyFontPoints = Math.Max(
                TrainCardPageMetrics.MinBodyFontSizePoints,
                TrainCardPageMetrics.MinBodyFontSizePoints * scaleFactor);
            var bodyFontDip = PointsToDip(bodyFontPoints);
            var headerFontDip = PointsToDip(Math.Max(10.0, 10.0 * scaleFactor));
            var titleFontDip = PointsToDip(Math.Max(13.0, 13.0 * scaleFactor));

            var imageable = description.ImageableRect;
            var printableWidth = imageable.Width;
            var printableHeight = imageable.Height;

            _lastUsedA5Portrait = IsIsoA5Portrait(description);
            var mediaNote = BuildMediaNote(description, _lastUsedA5Portrait);
            _lastMediaNote = string.IsNullOrWhiteSpace(mediaNote) ? null : mediaNote;

            if (!double.IsFinite(printableWidth) || !double.IsFinite(printableHeight)
                || printableWidth <= 0 || printableHeight <= 0)
            {
                _finalizedPages = [];
                _lastPaginationFailure = "The selected printer reported a non-positive imageable area.";
                _printDocument.SetPreviewPageCount(0, PreviewPageCountType.Final);
                return;
            }

            var headerReserve = MeasureBoundedHeaderHeight(printableWidth, headerFontDip, titleFontDip);
            var footerReserve = MeasureFooterHeight(printableWidth, headerFontDip);
            var continuationReserve = MeasureContinuationBannerHeight(printableWidth, bodyFontDip);

            var preMetrics = new TrainCardPageMetrics(
                PrintableWidth: printableWidth,
                PrintableHeight: printableHeight,
                HeaderHeight: headerReserve,
                FooterHeight: footerReserve,
                BodyFontSizePoints: bodyFontPoints,
                ContinuationBannerHeight: continuationReserve);

            var minChunkBudget = bodyFontDip + FragmentSpacingDip;
            var maxChunkHeight = preMetrics.ContinuationUsableBodyHeight > minChunkBudget
                ? Math.Max(minChunkBudget, preMetrics.ContinuationUsableBodyHeight * 0.65)
                : minChunkBudget;
            var fragments = BuildMeasuredFragments(printableWidth, bodyFontDip, titleFontDip, maxChunkHeight);
            var pagination = TrainCardPaginator.Paginate(snapshot, preMetrics, fragments);

            if (!pagination.IsSuccess)
            {
                _finalizedPages = [];
                _lastPaginationFailure = pagination.FailureReason
                    ?? "The selected paper geometry cannot fit the bounded header and one readable body line.";
                _printDocument.SetPreviewPageCount(0, PreviewPageCountType.Final);
                return;
            }

            _lastPaginationFailure = null;
            _finalizedPages = BuildFinalizedPageVisuals(
                pagination.Pages,
                description,
                headerFontDip,
                titleFontDip,
                bodyFontDip);

            _printDocument.SetPreviewPageCount(_finalizedPages.Count, PreviewPageCountType.Final);
        }

        private void OnGetPreviewPage(object sender, GetPreviewPageEventArgs e) =>
            Guard("preparing the preview", () => ShowPreviewPage(sender, e));

        private void ShowPreviewPage(object sender, GetPreviewPageEventArgs e)
        {
            _ = sender;
            if (_disposed || _printDocument is null)
            {
                return;
            }

            var pageIndex = e.PageNumber - 1;
            if (pageIndex >= 0 && pageIndex < _finalizedPages.Count)
            {
                _printDocument.SetPreviewPage(e.PageNumber, _finalizedPages[pageIndex]);
            }
        }

        private void OnAddPages(object sender, AddPagesEventArgs e) =>
            Guard("adding the pages", () => AddPages(sender, e), FinishAddPages);

        private void AddPages(object sender, AddPagesEventArgs e)
        {
            _ = sender;
            _ = e;
            if (_disposed || _printDocument is null)
            {
                return;
            }

            if (_lastPaginationFailure is not null || _finalizedPages.Count == 0)
            {
                _printDocument.AddPagesComplete();
                _completion.TrySetResult(new TrainCardPrintResult(
                    TrainCardPrintStatus.Failed,
                    _lastPaginationFailure ?? "No printable pages could be generated for the selected paper geometry.",
                    UsedRequestedA5Portrait: _lastUsedA5Portrait,
                    MediaNote: _lastMediaNote));
                return;
            }

            foreach (var page in _finalizedPages)
            {
                _printDocument.AddPage(page);
            }

            _printDocument.AddPagesComplete();
        }

        private void Guard(string stage, Action body, Action? finish = null) =>
            TrainCardPrintPolicy.RunGuarded(body, finish, ex => FailSession(stage, ex));

        private void FailSession(string stage, Exception ex)
        {
            LogPrintCallbackFailed(logger, stage, ex);

            // SetSource callbacks can arrive off the UI thread, so the shared failure state is written under a lock.
            TrainCardPrintResult result;
            lock (_failureLock)
            {
                result = TrainCardPrintPolicy.CreateCallbackFailureResult(stage, _lastUsedA5Portrait, _lastMediaNote);
                _finalizedPages = [];
                _lastPaginationFailure = result.Message;
            }

            _completion.TrySetResult(result);
        }

        private void FinishPreviewAsEmpty() =>
            _printDocument?.SetPreviewPageCount(0, PreviewPageCountType.Final);

        private void FinishAddPages() => _printDocument?.AddPagesComplete();

        private void OnPrintTaskCompleted(PrintTask sender, PrintTaskCompletedEventArgs args)
        {
            _ = sender;
            var completionStatus = args.Completion;
            uiDispatcher.InvokeOnUi(() =>
            {
                if (_disposed || _completion.Task.IsCompleted)
                {
                    return;
                }

                if (_lastPaginationFailure is not null)
                {
                    _completion.TrySetResult(new TrainCardPrintResult(
                        TrainCardPrintStatus.Failed,
                        _lastPaginationFailure,
                        UsedRequestedA5Portrait: _lastUsedA5Portrait,
                        MediaNote: _lastMediaNote));
                    return;
                }

                var result = completionStatus switch
                {
                    PrintTaskCompletion.Submitted => new TrainCardPrintResult(
                        TrainCardPrintStatus.Completed,
                        BuildCompletedMessage(_lastUsedA5Portrait, _lastMediaNote),
                        UsedRequestedA5Portrait: _lastUsedA5Portrait,
                        MediaNote: _lastMediaNote),
                    PrintTaskCompletion.Canceled => new TrainCardPrintResult(
                        TrainCardPrintStatus.Cancelled,
                        "Print preparation was cancelled. The planned consist card remains open.",
                        UsedRequestedA5Portrait: _lastUsedA5Portrait,
                        MediaNote: _lastMediaNote),
                    _ => new TrainCardPrintResult(
                        TrainCardPrintStatus.Failed,
                        "Print job failed or was abandoned before spooler submission.",
                        UsedRequestedA5Portrait: _lastUsedA5Portrait,
                        MediaNote: _lastMediaNote)
                };

                _completion.TrySetResult(result);
            });
        }

        private static string BuildCompletedMessage(bool usedA5Portrait, string? mediaNote)
        {
            const string baseNote =
                "Print job submitted to Windows spooler (spooler submission does not certify physical paper output).";
            return usedA5Portrait || string.IsNullOrWhiteSpace(mediaNote)
                ? baseNote
                : $"{baseNote} {mediaNote}";
        }

        private double MeasureBoundedHeaderHeight(double width, double headerFontDip, double titleFontDip)
        {
            var title = MeasureTextHeight(TrainCardPaginator.RepeatedHeaderTitle, width, titleFontDip, FontWeights.SemiBold);
            var timestamp = MeasureTextHeight(snapshot.FormattedCreatedAt, width, headerFontDip, FontWeights.Normal);
            var reference = MeasureTextHeight(TrainCardPaginator.ContinuedFromPageOneText, width, headerFontDip, FontWeights.Normal);
            return title + timestamp + reference + SectionPaddingDip + 10.0;
        }

        private static double MeasureFooterHeight(double width, double headerFontDip) =>
            MeasureTextHeight("Page 888 of 888", width, headerFontDip, FontWeights.Normal) + SectionPaddingDip + 4.0;

        private static double MeasureContinuationBannerHeight(double width, double bodyFontDip)
        {
            var positionBanner = MeasureTextHeight("Position 888 (continued)", width, bodyFontDip, FontWeights.SemiBold);
            var headerBanner = MeasureTextHeight(TrainCardPaginator.CardIdentityContinuationText, width, bodyFontDip, FontWeights.SemiBold);
            return Math.Max(positionBanner, headerBanner) + FragmentSpacingDip + 2.0;
        }

        private List<TrainCardMeasuredFragment> BuildMeasuredFragments(
            double printableWidth,
            double bodyFontDip,
            double titleFontDip,
            double maxChunkHeight)
        {
            var fragments = new List<TrainCardMeasuredFragment>();

            void AddWrappedFragments(
                TrainCardFragmentScope scope,
                int? sourceIndex,
                int? position,
                string field,
                string text,
                double fontSizeDip,
                FontWeight weight)
            {
                if (string.IsNullOrEmpty(text))
                {
                    return;
                }

                var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
                var lines = normalized.Split('\n');
                var textOffset = 0;

                for (var lineIdx = 0; lineIdx < lines.Length; lineIdx++)
                {
                    var lineText = lines[lineIdx].Length == 0 ? " " : lines[lineIdx];
                    var lineChunks = SplitLineToMaxHeight(lineText, printableWidth, fontSizeDip, weight, maxChunkHeight);
                    var chunkOffset = 0;

                    for (var chunkIdx = 0; chunkIdx < lineChunks.Count; chunkIdx++)
                    {
                        var chunk = lineChunks[chunkIdx];
                        var height = MeasureTextHeight(chunk, printableWidth, fontSizeDip, weight) + FragmentSpacingDip;

                        fragments.Add(new TrainCardMeasuredFragment(
                            Scope: scope,
                            SourceIndex: sourceIndex,
                            Position: position,
                            Field: field,
                            TextStart: textOffset + chunkOffset,
                            TextLength: chunk.Length,
                            Text: chunk,
                            Height: height));

                        chunkOffset += chunk.Length;
                    }

                    textOffset += lines[lineIdx].Length + 1;
                }
            }

            AddWrappedFragments(TrainCardFragmentScope.CardHeader, null, null, "TrainName", snapshot.TrainName, titleFontDip, FontWeights.SemiBold);
            AddWrappedFragments(TrainCardFragmentScope.CardHeader, null, null, "TrainIdentity", snapshot.TrainIdentityText, bodyFontDip, FontWeights.Normal);
            AddWrappedFragments(TrainCardFragmentScope.CardHeader, null, null, "ProjectIdentity", snapshot.ProjectIdentityText, bodyFontDip, FontWeights.Normal);
            AddWrappedFragments(TrainCardFragmentScope.CardHeader, null, null, "SourceLabel", snapshot.SourceLabel, bodyFontDip, FontWeights.SemiBold);
            AddWrappedFragments(TrainCardFragmentScope.CardHeader, null, null, "CreatedAt", $"Captured: {snapshot.FormattedCreatedAt}", bodyFontDip, FontWeights.Normal);
            AddWrappedFragments(TrainCardFragmentScope.CardHeader, null, null, "NonCertificationNotice", snapshot.NonCertificationNotice, bodyFontDip, FontWeights.Normal);

            foreach (var sourceDiagnostic in snapshot.SourceDiagnostics)
            {
                AddWrappedFragments(
                    TrainCardFragmentScope.CardHeader,
                    null,
                    null,
                    "SourceDiagnostic",
                    $"Source diagnostic ({sourceDiagnostic.Location.FieldPath}): {sourceDiagnostic.Message}",
                    bodyFontDip,
                    FontWeights.SemiBold);
            }

            if (snapshot.SourceState == TrainCardSourceState.Unavailable)
            {
                AddWrappedFragments(
                    TrainCardFragmentScope.CardHeader,
                    null,
                    null,
                    "UnavailableState",
                    "The selected train consist source is unavailable. No substitute train was loaded.",
                    bodyFontDip,
                    FontWeights.SemiBold);
            }
            else if (snapshot.IsEmptyConsist)
            {
                AddWrappedFragments(
                    TrainCardFragmentScope.CardHeader,
                    null,
                    null,
                    "EmptyConsist",
                    "This planned consist is empty (0 vehicle positions).",
                    bodyFontDip,
                    FontWeights.Normal);
            }

            foreach (var pos in snapshot.Positions)
            {
                AddWrappedFragments(
                    TrainCardFragmentScope.Position,
                    pos.SourceIndex,
                    pos.Position,
                    "Summary",
                    string.Create(CultureInfo.InvariantCulture, $"{pos.Position}. {pos.Name}"),
                    bodyFontDip,
                    FontWeights.SemiBold);

                if (_photos.TryGetValue(pos.SourceIndex, out var photo)
                    && TrainCardPhotoLayout.Fit(photo.PixelWidth, photo.PixelHeight, printableWidth, TrainCardPhotoLayout.ResolvePrintMaxHeightDip(maxChunkHeight, FragmentSpacingDip)) is { } photoSize)
                {
                    _photoSizes[pos.SourceIndex] = photoSize;
                    fragments.Add(new TrainCardMeasuredFragment(
                        Scope: TrainCardFragmentScope.Position,
                        SourceIndex: pos.SourceIndex,
                        Position: pos.Position,
                        Field: PhotoField,
                        TextStart: 0,
                        TextLength: 0,
                        Text: string.Empty,
                        Height: photoSize.Height + FragmentSpacingDip));
                }

                AddWrappedFragments(
                    TrainCardFragmentScope.Position,
                    pos.SourceIndex,
                    pos.Position,
                    "Identity",
                    pos.IdentityText,
                    bodyFontDip,
                    FontWeights.Normal);

                if (!string.IsNullOrWhiteSpace(pos.OrientationText))
                {
                    AddWrappedFragments(
                        TrainCardFragmentScope.Position,
                        pos.SourceIndex,
                        pos.Position,
                        "Orientation",
                        $"Orientation: {pos.OrientationText}",
                        bodyFontDip,
                        FontWeights.SemiBold);
                }

                if (!string.IsNullOrWhiteSpace(pos.DccAddressText))
                {
                    AddWrappedFragments(
                        TrainCardFragmentScope.Position,
                        pos.SourceIndex,
                        pos.Position,
                        "DccAddress",
                        pos.DccAddressText,
                        bodyFontDip,
                        FontWeights.Normal);
                }

                foreach (var diag in pos.Diagnostics)
                {
                    var rulePrefix = string.IsNullOrWhiteSpace(diag.AssociatedRuleCode)
                        ? "Diagnostic"
                        : $"Diagnostic ({diag.AssociatedRuleCode})";
                    AddWrappedFragments(
                        TrainCardFragmentScope.Position,
                        pos.SourceIndex,
                        pos.Position,
                        "Diagnostic",
                        $"{rulePrefix} [{diag.Location.FieldPath}]: {diag.Message}",
                        bodyFontDip,
                        FontWeights.SemiBold);
                }
            }

            return fragments;
        }

        private static List<string> SplitLineToMaxHeight(
            string line,
            double width,
            double fontSizeDip,
            FontWeight weight,
            double maxHeight)
        {
            if (MeasureTextHeight(line, width, fontSizeDip, weight) <= maxHeight || line.Length <= 1)
            {
                return [line];
            }

            var chunks = new List<string>();
            var start = 0;
            while (start < line.Length)
            {
                var low = 1;
                var high = line.Length - start;
                var best = 1;

                while (low <= high)
                {
                    var mid = low + ((high - low) / 2);
                    var candidate = line.Substring(start, mid);
                    if (MeasureTextHeight(candidate, width, fontSizeDip, weight) <= maxHeight)
                    {
                        best = mid;
                        low = mid + 1;
                    }
                    else
                    {
                        high = mid - 1;
                    }
                }

                // Prefer breaking at whitespace inside the fitting prefix when possible.
                if (start + best < line.Length)
                {
                    var lastSpace = line.LastIndexOf(' ', start + best - 1, best);
                    if (lastSpace > start)
                    {
                        best = (lastSpace - start) + 1;
                    }
                }

                chunks.Add(line.Substring(start, best));
                start += best;
            }

            return chunks;
        }

        private static double MeasureTextHeight(string text, double width, double fontSizeDip, FontWeight weight)
        {
            var probe = new TextBlock
            {
                Width = width,
                Text = text,
                TextWrapping = TextWrapping.Wrap,
                IsTextScaleFactorEnabled = false,
                FontSize = fontSizeDip,
                FontWeight = weight
            };
            probe.Measure(new Size(width, double.PositiveInfinity));
            return Math.Ceiling(probe.DesiredSize.Height);
        }

        private List<UIElement> BuildFinalizedPageVisuals(
            IReadOnlyList<TrainCardPrintPage> pages,
            PrintPageDescription description,
            double headerFontDip,
            double titleFontDip,
            double bodyFontDip)
        {
            var paperBackgroundBrush = new SolidColorBrush(Color.FromArgb(255, 255, 255, 255));
            var paperTextBrush = new SolidColorBrush(Color.FromArgb(255, 0, 0, 0));
            var paperSecondaryBrush = new SolidColorBrush(Color.FromArgb(255, 51, 51, 51));
            var paperRuleBrush = new SolidColorBrush(Color.FromArgb(255, 160, 160, 160));

            var visuals = new List<UIElement>(pages.Count);
            var pageSize = description.PageSize;
            var imageable = description.ImageableRect;
            var rightMargin = Math.Max(0.0, pageSize.Width - (imageable.X + imageable.Width));
            var bottomMargin = Math.Max(0.0, pageSize.Height - (imageable.Y + imageable.Height));

            foreach (var page in pages)
            {
                var root = new Grid
                {
                    Width = pageSize.Width,
                    Height = pageSize.Height,
                    Background = paperBackgroundBrush,
                    Padding = new Thickness(imageable.X, imageable.Y, rightMargin, bottomMargin)
                };
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                // Bounded repeated header.
                var headerPanel = new StackPanel
                {
                    Spacing = 2,
                    Padding = new Thickness(0, 0, 0, 6),
                    BorderBrush = paperRuleBrush,
                    BorderThickness = new Thickness(0, 0, 0, 1)
                };
                headerPanel.Children.Add(CreatePrintTextBlock(page.RepeatedHeaderTitle, titleFontDip, FontWeights.SemiBold, paperTextBrush));
                headerPanel.Children.Add(CreatePrintTextBlock(page.FormattedCreatedAt, headerFontDip, FontWeights.Normal, paperSecondaryBrush));
                headerPanel.Children.Add(CreatePrintTextBlock(page.HeaderReferenceText, headerFontDip, FontWeights.Normal, paperSecondaryBrush));
                Grid.SetRow(headerPanel, 0);
                root.Children.Add(headerPanel);

                // Page body fragments in exact conserved order.
                var bodyPanel = new StackPanel
                {
                    Spacing = FragmentSpacingDip,
                    Margin = new Thickness(0, 4, 0, 4)
                };

                string? activeContinuationLabel = null;
                foreach (var placed in page.Fragments)
                {
                    if (placed.IsContinuation && !string.IsNullOrWhiteSpace(placed.ContinuationLabel)
                        && !string.Equals(activeContinuationLabel, placed.ContinuationLabel, StringComparison.Ordinal))
                    {
                        activeContinuationLabel = placed.ContinuationLabel;
                        bodyPanel.Children.Add(CreatePrintTextBlock(
                            placed.ContinuationLabel,
                            bodyFontDip,
                            FontWeights.SemiBold,
                            paperSecondaryBrush));
                    }
                    else if (!placed.IsContinuation)
                    {
                        activeContinuationLabel = null;
                    }

                    var frag = placed.Fragment;
                    if (frag.Field == PhotoField
                        && frag.SourceIndex is { } photoIndex
                        && _photos.TryGetValue(photoIndex, out var photoToShow)
                        && _photoSizes.TryGetValue(photoIndex, out var photoBox))
                    {
                        bodyPanel.Children.Add(new Image
                        {
                            Source = photoToShow.Image,
                            Width = photoBox.Width,
                            Height = photoBox.Height,
                            Stretch = Stretch.Uniform,
                            HorizontalAlignment = HorizontalAlignment.Left
                        });
                        continue;
                    }

                    var isTitle = frag.Scope == TrainCardFragmentScope.CardHeader && frag.Field == "TrainName";
                    var isBold = isTitle || frag.Field is "Summary" or "SourceLabel" or "Orientation" or "Diagnostic" or "SourceDiagnostic" or "UnavailableState";
                    var fontDip = isTitle ? titleFontDip : bodyFontDip;
                    var brush = frag.Field is "Identity" or "TrainIdentity" or "ProjectIdentity" or "CreatedAt" or "NonCertificationNotice" or "DccAddress"
                        ? paperSecondaryBrush
                        : paperTextBrush;

                    bodyPanel.Children.Add(CreatePrintTextBlock(frag.Text, fontDip, isBold ? FontWeights.SemiBold : FontWeights.Normal, brush));
                }

                Grid.SetRow(bodyPanel, 1);
                root.Children.Add(bodyPanel);

                // Page x of y footer.
                var footerPanel = new Border
                {
                    Padding = new Thickness(0, 6, 0, 0),
                    BorderBrush = paperRuleBrush,
                    BorderThickness = new Thickness(0, 1, 0, 0),
                    Child = CreatePrintTextBlock(page.PageNumberText, headerFontDip, FontWeights.Normal, paperSecondaryBrush)
                };
                Grid.SetRow(footerPanel, 2);
                root.Children.Add(footerPanel);

                visuals.Add(root);
            }

            return visuals;
        }

        private static TextBlock CreatePrintTextBlock(
            string text,
            double fontSizeDip,
            FontWeight fontWeight,
            Brush foreground) => new()
            {
                Text = text,
                FontSize = fontSizeDip,
                FontWeight = fontWeight,
                Foreground = foreground,
                TextWrapping = TextWrapping.Wrap,
                IsTextScaleFactorEnabled = false
            };

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_activePrintTask is not null)
            {
                _activePrintTask.Completed -= OnPrintTaskCompleted;
                _activePrintTask = null;
            }

            if (_printManager is not null)
            {
                _printManager.PrintTaskRequested -= OnPrintTaskRequested;
                _printManager = null;
            }

            if (_printDocument is not null)
            {
                _printDocument.Paginate -= OnPaginate;
                _printDocument.GetPreviewPage -= OnGetPreviewPage;
                _printDocument.AddPages -= OnAddPages;
                _printDocument = null;
            }

            _documentSource = null;
            _finalizedPages = [];
        }
    }
}
