// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.View;

using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Moba.MOBAflow.Service;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.SharedUI.Service;

/// <summary>
/// Read-only reading and print-trigger dialog for a materialized <see cref="TrainCardSnapshot"/>.
/// Keeps code-behind restricted to visual lifecycle and keyboard focus management.
/// </summary>
internal sealed partial class TrainCardDialog : ContentDialog
{
    private bool _isOpened;
    private bool _wasPrinting;
    private bool _pendingPrintFocusReturn;
    private XamlRoot? _subscribedXamlRoot;
    private readonly ILogger _logger;
    private bool _isClosed;

    public TrainCardDialog(TrainCardViewModel viewModel, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger;
        ViewModel = viewModel;
        InitializeComponent();

        Opened += OnDialogOpened;
        Closing += OnDialogClosing;
        Closed += OnDialogClosed;
    }

    public TrainCardViewModel ViewModel { get; }

    public static string GetTrainName(TrainCardSnapshot? card) =>
        card?.TrainName ?? TrainCardBuilder.UnnamedTrainLabel;

    public static string GetTrainIdentityText(TrainCardSnapshot? card) =>
        card?.TrainIdentityText ?? string.Empty;

    public static string GetProjectIdentityText(TrainCardSnapshot? card) =>
        card?.ProjectIdentityText ?? string.Empty;

    public static string GetSourceLabel(TrainCardSnapshot? card) =>
        card?.SourceLabel ?? TrainCardBuilder.PlannedSourceLabel;

    public static string GetCreatedAtDisplay(string formattedCreatedAt) =>
        string.IsNullOrWhiteSpace(formattedCreatedAt)
            ? string.Empty
            : $"Captured: {formattedCreatedAt}";

    public static string GetNonCertificationNotice(TrainCardSnapshot? card) =>
        card?.NonCertificationNotice ?? TrainCardBuilder.NonCertificationText;

    public static IReadOnlyList<TrainCardDiagnostic> GetSourceDiagnostics(TrainCardSnapshot? card) =>
        card?.SourceDiagnostics ?? Array.Empty<TrainCardDiagnostic>();

    public static IReadOnlyList<TrainCardPosition> GetPositions(TrainCardSnapshot? card) =>
        card?.Positions ?? Array.Empty<TrainCardPosition>();

    public static bool IsNotPrinting(bool isPrinting) => !isPrinting;

    public static Visibility HasTextVisibility(string? value) =>
        string.IsNullOrWhiteSpace(value) ? Visibility.Collapsed : Visibility.Visible;

    private async void PhotoImage_Loaded(object sender, RoutedEventArgs e) => await RefreshPhotoAsync(sender).ConfigureAwait(true);

    private async void PhotoImage_DataContextChanged(FrameworkElement sender, DataContextChangedEventArgs args) =>
        await RefreshPhotoAsync(sender).ConfigureAwait(true);

    /// <summary>
    /// Top-level handler shell for an async void event: any non-fatal failure is logged and leaves the card in its
    /// no-photo state instead of reaching App.OnUnhandledException, which would end the process.
    /// </summary>
    private async Task RefreshPhotoAsync(object sender)
    {
        if (sender is Image image)
        {
            await LoadPhotoAsync(image).ConfigureAwait(true);
        }
    }

    /// <summary>Logs a photo failure; a failing logger must never turn into a second exception in an async void handler.</summary>
    private void LogPhotoFailure(Exception exception)
    {
        try
        {
            LogPhotoLoadFailed(_logger, exception);
        }
        catch (Exception loggingFailure) when (loggingFailure is not AccessViolationException)
        {
            // Logging is best effort here: the card must stay usable even if the logger itself is broken.
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Train card photo could not be loaded; the card is shown without it")]
    private static partial void LogPhotoLoadFailed(ILogger logger, Exception exception);

    /// <summary>Puts the image into the no-photo state and invalidates any load still in flight for it.</summary>
    private static PhotoLoadState ResetPhoto(Image image, TrainCardPosition? position)
    {
        var state = new PhotoLoadState(position);
        image.Tag = state;
        image.Source = null;
        image.Visibility = Visibility.Collapsed;
        return state;
    }

    /// <summary>
    /// Reads and validates the photo once off the UI thread, then shows it. The image stays collapsed until a decoded
    /// photo is ready. A recycled image or a changed data context is reset first, so an item without a photo never
    /// keeps a previous item's image; a closed dialog or a newer load leaves the image untouched.
    /// </summary>
    private async Task LoadPhotoAsync(Image image)
    {
        PhotoLoadState? state = null;
        try
        {
            var position = image.DataContext as TrainCardPosition;
            if (image.Tag is PhotoLoadState current && ReferenceEquals(current.Position, position))
            {
                return;
            }

            state = ResetPhoto(image, position);
            if (position is not { HasPhoto: true })
            {
                return;
            }

            var photo = await TrainCardPhotoLoader.ReadDecodablePhotoBytesAsync(position.PhotoPath, CancellationToken.None).ConfigureAwait(true);
            if (photo is null || _isClosed || !ReferenceEquals(image.Tag, state))
            {
                return;
            }

            var source = await TrainCardPhotoLoader.CreateImageAsync(photo).ConfigureAwait(true);
            if (source is null || _isClosed || !ReferenceEquals(image.Tag, state))
            {
                return;
            }

            image.Source = source;
            image.Visibility = Visibility.Visible;
        }
        catch (Exception ex) when (ex is not AccessViolationException)
        {
            // Top level of an async void event: never let a non-fatal failure end the process.
            LogPhotoFailure(ex);

            // Only the load that still owns the image may clear it; a stale one must not wipe a newer photo.
            if (state is not null && !_isClosed && ReferenceEquals(image.Tag, state))
            {
                ResetPhoto(image, state.Position);
            }
        }
    }

    /// <summary>Marks which card position an image was last loaded for; a new instance invalidates pending loads.</summary>
    private sealed record PhotoLoadState(TrainCardPosition? Position);

    private void PhotoImage_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        if (sender is Image image)
        {
            image.Visibility = Visibility.Collapsed;
        }
    }

    public static string FormatOrientationText(string? orientationText) =>
        string.IsNullOrWhiteSpace(orientationText)
            ? string.Empty
            : $"Orientation: {orientationText}";

    public static string FormatDiagnosticHeadline(string message, string? ruleCode) =>
        string.IsNullOrWhiteSpace(ruleCode)
            ? $"Diagnostic: {message}"
            : $"Diagnostic ({ruleCode}): {message}";

    public static string FormatDiagnosticLocation(TrainCardDiagnosticLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        return location.VehiclePosition.HasValue
            ? string.Create(CultureInfo.InvariantCulture, $"Location: {location.FieldPath} (Position {location.VehiclePosition.Value})")
            : $"Location: {location.FieldPath}";
    }

    public static InfoBarSeverity ResolvePrintStatusSeverity(TrainCardPrintStatus? status) => status switch
    {
        TrainCardPrintStatus.Completed => InfoBarSeverity.Success,
        TrainCardPrintStatus.Cancelled => InfoBarSeverity.Informational,
        TrainCardPrintStatus.Unsupported => InfoBarSeverity.Warning,
        TrainCardPrintStatus.Failed => InfoBarSeverity.Error,
        _ => InfoBarSeverity.Informational
    };

    private void OnDialogOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
    {
        _ = sender;
        _ = args;
        _isOpened = true;
        _isClosed = false;
        _wasPrinting = ViewModel.IsPrinting;
        _pendingPrintFocusReturn = false;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        PrintButton.IsEnabledChanged -= OnPrintButtonIsEnabledChanged;
        PrintButton.IsEnabledChanged += OnPrintButtonIsEnabledChanged;

        if (XamlRoot is { } root)
        {
            _subscribedXamlRoot = root;
            root.Changed -= OnXamlRootChanged;
            root.Changed += OnXamlRootChanged;
        }

        UpdateDialogBounds();
        CardReadingScrollViewer.Focus(FocusState.Programmatic);
    }

    private void OnDialogClosing(ContentDialog sender, ContentDialogClosingEventArgs args)
    {
        _ = sender;
        if (ViewModel.IsPrinting)
        {
            args.Cancel = true;
        }
    }

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        _ = sender;
        _ = args;
        _isClosed = true;
        _isOpened = false;
        _wasPrinting = false;
        _pendingPrintFocusReturn = false;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        PrintButton.IsEnabledChanged -= OnPrintButtonIsEnabledChanged;
        if (_subscribedXamlRoot is not null)
        {
            _subscribedXamlRoot.Changed -= OnXamlRootChanged;
            _subscribedXamlRoot = null;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _ = sender;
        if (e.PropertyName != nameof(TrainCardViewModel.IsPrinting))
        {
            return;
        }

        var isPrinting = ViewModel.IsPrinting;
        if (isPrinting)
        {
            _pendingPrintFocusReturn = false;
        }
        else if (_wasPrinting && _isOpened)
        {
            _pendingPrintFocusReturn = true;
            SchedulePrintButtonFocusReturn();
        }

        _wasPrinting = isPrinting;
    }

    private void OnPrintButtonIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_pendingPrintFocusReturn)
        {
            TryFocusPrintButton();
        }
    }

    private void SchedulePrintButtonFocusReturn()
    {
        if (DispatcherQueue is { } queue)
        {
            _ = queue.TryEnqueue(TryFocusPrintButton);
        }
        else
        {
            TryFocusPrintButton();
        }
    }

    private void TryFocusPrintButton()
    {
        if (!_isOpened || !_pendingPrintFocusReturn || ViewModel.IsPrinting || !PrintButton.IsEnabled)
        {
            return;
        }

        _pendingPrintFocusReturn = false;
        PrintButton.Focus(FocusState.Programmatic);
    }

    private void OnXamlRootChanged(XamlRoot sender, XamlRootChangedEventArgs args)
    {
        _ = sender;
        _ = args;
        UpdateDialogBounds();
    }

    private void UpdateDialogBounds()
    {
        var availableHeight = XamlRoot?.Size.Height > 0
            ? Math.Max(260.0, XamlRoot.Size.Height - 120.0)
            : 680.0;
        DialogRootGrid.MaxHeight = Math.Min(680.0, availableHeight);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!ViewModel.IsPrinting)
        {
            Hide();
        }
    }
}
