// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.View;

using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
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
    private readonly CancellationTokenSource _photoLoadCancellation = new();

    public TrainCardDialog(TrainCardViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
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

    private async void PhotoImage_Loaded(object sender, RoutedEventArgs e)
    {
        // async void is only the event-handler shell; everything inside is observed and never rethrows.
        if (sender is Image { DataContext: TrainCardPosition { HasPhoto: true } position } image)
        {
            await LoadPhotoAsync(image, position.PhotoPath).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// Reads and validates the photo once off the UI thread, then shows it. The image stays collapsed until a decoded
    /// photo is ready; a missing or damaged photo, a closed dialog or a recycled image leaves it collapsed.
    /// </summary>
    private async Task LoadPhotoAsync(Image image, string? photoPath)
    {
        var token = new object();
        image.Tag = token;
        image.Visibility = Visibility.Collapsed;
        image.Source = null;
        var cancellation = _photoLoadCancellation.Token;

        try
        {
            var bytes = await TrainCardPhotoLoader.ReadDecodablePhotoBytesAsync(photoPath, cancellation).ConfigureAwait(true);
            if (bytes is null || cancellation.IsCancellationRequested || !ReferenceEquals(image.Tag, token))
            {
                return;
            }

            var source = await TrainCardPhotoLoader.CreateImageAsync(bytes).ConfigureAwait(true);
            if (source is null || cancellation.IsCancellationRequested || !ReferenceEquals(image.Tag, token))
            {
                return;
            }

            image.Source = source;
            image.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException)
        {
            // The dialog closed during the load: nothing to show.
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            // Unreadable or undecodable photo: the card keeps its no-photo state.
        }
    }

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
        _photoLoadCancellation.Cancel();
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
