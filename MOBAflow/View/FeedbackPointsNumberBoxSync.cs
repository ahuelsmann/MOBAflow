// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.View;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

using Moba.SharedUI.Desktop.ViewModel;

using System.ComponentModel;
using System.Globalization;

using Windows.Globalization.NumberFormatting;
using Windows.System;

/// <summary>
/// Thin WinUI 3 NumberBox visual-tree adapter for <see cref="FeedbackPointsEditorViewModel"/>.
/// All draft, revision, coalescing, validation, and step-boundary state lives in <see cref="FeedbackPointsDraftSession"/>.
/// </summary>
internal sealed class FeedbackPointsNumberBoxSync
{
    private readonly NumberBox _numberBox;
    private readonly TextBlock _errorTextBlock;
    private readonly FeedbackPointsEditorViewModel _editor;
    private readonly FeedbackPointsDraftSession _session;
    private UIElement? _templateRoot;
    private TextBox? _inputBox;
    private RepeatButton? _upSpinButton;
    private RepeatButton? _downSpinButton;
    private KeyEventHandler? _numberBoxPreviewKeyDownHandler;
    private KeyEventHandler? _inputBoxKeyUpHandler;
    private bool _isAttached;
    private bool _isSyncing;

    public FeedbackPointsNumberBoxSync(
        NumberBox numberBox,
        TextBlock errorTextBlock,
        FeedbackPointsEditorViewModel editor)
    {
        _numberBox = numberBox;
        _errorTextBlock = errorTextBlock;
        _editor = editor;
        _session = editor.CreateDraftSession(FormatNumberBoxValue, ParseLocalizedNumberBoxInt);
    }

    public void Attach()
    {
        if (!_isAttached)
        {
            _isAttached = true;
            _numberBoxPreviewKeyDownHandler = OnNumberBoxPreviewKeyDown;
            // Tunnel on the outer NumberBox so invalid drafts are intercepted before WinUI's inner TextBox step handler runs.
            _numberBox.AddHandler(UIElement.PreviewKeyDownEvent, _numberBoxPreviewKeyDownHandler, handledEventsToo: true);
            _numberBox.LayoutUpdated += OnNumberBoxLayoutUpdated;
            _numberBox.GotFocus += OnNumberBoxGotFocus;
            _numberBox.LostFocus += OnNumberBoxLostFocus;
            _editor.PropertyChanged += OnEditorPropertyChanged;
            _editor.PendingCommitsCanceled += OnEditorPendingCommitsCanceled;
        }

        TryAttachTemplateElements();
        _session.Attach();
        SyncDisplayValue(_editor.Value);
    }

    public void Detach()
    {
        if (_isAttached)
        {
            _isAttached = false;
            if (_numberBoxPreviewKeyDownHandler is not null)
            {
                _numberBox.RemoveHandler(UIElement.PreviewKeyDownEvent, _numberBoxPreviewKeyDownHandler);
                _numberBoxPreviewKeyDownHandler = null;
            }
            _numberBox.LayoutUpdated -= OnNumberBoxLayoutUpdated;
            _numberBox.GotFocus -= OnNumberBoxGotFocus;
            _numberBox.LostFocus -= OnNumberBoxLostFocus;
            _editor.PropertyChanged -= OnEditorPropertyChanged;
            _editor.PendingCommitsCanceled -= OnEditorPendingCommitsCanceled;
        }

        if (_templateRoot is not null)
        {
            _templateRoot.PointerWheelChanged -= OnTemplateRootPointerWheelChanged;
            _templateRoot = null;
        }

        if (_inputBox is not null)
        {
            _inputBox.TextChanging -= OnInputBoxTextChanging;
            if (_inputBoxKeyUpHandler is not null)
            {
                _inputBox.RemoveHandler(UIElement.KeyUpEvent, _inputBoxKeyUpHandler);
                _inputBoxKeyUpHandler = null;
            }
            _inputBox = null;
        }

        _upSpinButton = null;
        _downSpinButton = null;
        _session.Detach();
    }

    public void HandleValueChanged(NumberBoxValueChangedEventArgs args)
    {
        if (_isSyncing || !_isAttached)
        {
            return;
        }

        _session.BeginValueChanged(args.NewValue, GetCurrentInputText(), out var generationToQueue, out var shouldSyncDisplay);
        if (shouldSyncDisplay)
        {
            SyncDisplayValue(_editor.Value);
            return;
        }

        if (generationToQueue is not { } generation)
        {
            return;
        }

        EnqueueOrFallbackCommit(generation, args.NewValue);
    }

    private void ProcessSettledValue(int expectedGeneration)
    {
        if (_isSyncing || !_isAttached)
        {
            return;
        }

        _session.CompleteSettledValue(expectedGeneration, _numberBox.Value, out var generationToRequeue, out var shouldSyncDisplay);
        if (shouldSyncDisplay)
        {
            SyncDisplayValue(_editor.Value);
            return;
        }

        if (generationToRequeue is { } nextGeneration)
        {
            EnqueueOrFallbackCommit(nextGeneration, _numberBox.Value);
            return;
        }

        UpdateSpinButtonStates();
    }

    private void EnqueueOrFallbackCommit(int generation, double fallbackValue)
    {
        if (_numberBox.DispatcherQueue is { } dispatcher && dispatcher.TryEnqueue(() => ProcessSettledValue(generation)))
        {
            return;
        }

        _session.FallbackCommitUnqueued(fallbackValue, out var fallbackSync);
        if (fallbackSync)
        {
            SyncDisplayValue(_editor.Value);
        }
        UpdateSpinButtonStates();
    }

    private void OnNumberBoxLayoutUpdated(object? sender, object e)
    {
        _ = sender;
        _ = e;
        TryAttachTemplateElements();
    }

    private void TryAttachTemplateElements()
    {
        if (_templateRoot is null && VisualTreeHelper.GetChildrenCount(_numberBox) > 0)
        {
            _templateRoot = VisualTreeHelper.GetChild(_numberBox, 0) as UIElement;
            if (_templateRoot is not null)
            {
                // Intercept wheel events on the template root (covering both InputBox and SpinButtons) before NumberBox::OnNumberBoxScroll.
                _templateRoot.PointerWheelChanged += OnTemplateRootPointerWheelChanged;
            }
        }

        if (_inputBox is null)
        {
            _inputBox = FindDescendant<TextBox>(_numberBox);
            if (_inputBox is not null)
            {
                _inputBoxKeyUpHandler = OnInputBoxKeyUp;
                // WinUI NumberBox marks Enter KeyUp handled on the internal TextBox even when invalid text stays in ValidationMode=Disabled.
                _inputBox.AddHandler(UIElement.KeyUpEvent, _inputBoxKeyUpHandler, handledEventsToo: true);
                _inputBox.TextChanging += OnInputBoxTextChanging;
            }
        }

        _upSpinButton ??= FindDescendant<RepeatButton>(_numberBox, "UpSpinButton");
        _downSpinButton ??= FindDescendant<RepeatButton>(_numberBox, "DownSpinButton");

        if (_templateRoot is not null && _inputBox is not null)
        {
            UpdateSpinButtonStates();
            _numberBox.LayoutUpdated -= OnNumberBoxLayoutUpdated;
        }
    }

    private void OnNumberBoxGotFocus(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        _session.OnGotFocus();
    }

    private void OnInputBoxTextChanging(TextBox sender, TextBoxTextChangingEventArgs args)
    {
        _ = args;
        if (_isSyncing)
        {
            return;
        }

        if (_session.OnTextChanging(sender.Text, sender.FocusState != FocusState.Unfocused))
        {
            UpdateSpinButtonStates();
        }
    }

    private void OnTemplateRootPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        if (_isSyncing || !_isAttached || _inputBox?.FocusState == FocusState.Unfocused)
        {
            return;
        }

        var delta = e.GetCurrentPoint(_numberBox).Properties.MouseWheelDelta;
        var step = double.IsFinite(_numberBox.SmallChange) && _numberBox.SmallChange > 0 ? _numberBox.SmallChange : 1;
        if (_session.TryHandleStepBoundary(stepDown: delta < 0, stepUp: delta > 0, step, GetCurrentInputText(), out var shouldSyncDisplay))
        {
            if (shouldSyncDisplay)
            {
                SyncDisplayValue(_editor.Value);
            }
            e.Handled = true;
        }
    }

    private void OnNumberBoxPreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        _ = sender;
        if (_isSyncing || !_isAttached)
        {
            return;
        }

        if ((e.Key == VirtualKey.Enter || e.OriginalKey is VirtualKey.Enter or VirtualKey.GamepadA)
            && _session.TryInterceptInvalidSubmit(GetCurrentInputText(), out var shouldSyncOnInvalid))
        {
            if (shouldSyncOnInvalid)
            {
                SyncDisplayValue(_editor.Value);
            }
            e.Handled = true;
            return;
        }

        if (e.Key is VirtualKey.Up or VirtualKey.Down or VirtualKey.PageUp or VirtualKey.PageDown)
        {
            var rawStep = e.Key is VirtualKey.PageUp or VirtualKey.PageDown
                ? _numberBox.LargeChange
                : _numberBox.SmallChange;
            var step = double.IsFinite(rawStep) && rawStep > 0
                ? rawStep
                : (e.Key is VirtualKey.PageUp or VirtualKey.PageDown ? 10 : 1);
            if (_session.TryHandleStepBoundary(
                stepDown: e.Key is VirtualKey.Down or VirtualKey.PageDown,
                stepUp: e.Key is VirtualKey.Up or VirtualKey.PageUp,
                step,
                GetCurrentInputText(),
                out var shouldSyncOnStep))
            {
                if (shouldSyncOnStep)
                {
                    SyncDisplayValue(_editor.Value);
                }
                e.Handled = true;
            }
        }
    }

    private void OnInputBoxKeyUp(object sender, KeyRoutedEventArgs e)
    {
        _ = sender;
        if (_isSyncing
            || !_isAttached
            || (e.Key != VirtualKey.Enter && e.OriginalKey is not (VirtualKey.Enter or VirtualKey.GamepadA)))
        {
            return;
        }

        ConfirmCurrentUserInput();
    }

    private void OnNumberBoxLostFocus(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (_isSyncing || !_isAttached)
        {
            return;
        }

        ConfirmCurrentUserInput();
    }

    private void ConfirmCurrentUserInput()
    {
        _session.ConfirmUserInput(GetCurrentInputText(), out var shouldSyncDisplay);
        if (shouldSyncDisplay)
        {
            SyncDisplayValue(_editor.Value);
        }
        else
        {
            UpdateSpinButtonStates();
        }
    }

    private void OnEditorPendingCommitsCanceled(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        if (_isAttached)
        {
            SyncDisplayValue(_editor.Value);
        }
    }

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        _ = sender;
        if (e.PropertyName is nameof(FeedbackPointsEditorViewModel.Value) or null)
        {
            _session.CancelPendingCommit();
            SyncDisplayValue(_editor.Value);
        }
        else if (e.PropertyName == nameof(FeedbackPointsEditorViewModel.HasError) && _editor.HasError)
        {
            // Wait until x:Bind applies both ErrorMessage and Visibility=Visible before notifying Narrator.
            if (_errorTextBlock.DispatcherQueue is { } dispatcher)
            {
                dispatcher.TryEnqueue(RaiseErrorLiveRegionChanged);
            }
            else
            {
                RaiseErrorLiveRegionChanged();
            }
        }
    }

    private void RaiseErrorLiveRegionChanged()
    {
        if (_editor.HasError && _errorTextBlock.Visibility == Visibility.Visible)
        {
            FrameworkElementAutomationPeer.FromElement(_errorTextBlock)
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private void SyncDisplayValue(double value)
    {
        if (_isSyncing)
        {
            return;
        }

        _isSyncing = true;
        try
        {
            var formatted = FormatNumberBoxValue(value);
            _numberBox.Value = value;
            _numberBox.Text = formatted;
            if (_inputBox is not null)
            {
                _inputBox.Text = formatted;
            }
            _session.OnDisplaySynced();
            UpdateSpinButtonStates();
        }
        finally
        {
            _isSyncing = false;
        }
    }

    private void UpdateSpinButtonStates()
    {
        _session.GetSpinButtonStates(GetCurrentInputText(), out var canStepDown, out var canStepUp);
        if (_downSpinButton is not null)
        {
            _downSpinButton.IsEnabled = canStepDown;
        }
        if (_upSpinButton is not null)
        {
            _upSpinButton.IsEnabled = canStepUp;
        }
    }

    private string? GetCurrentInputText() => _inputBox?.Text ?? _numberBox.Text;

    private string FormatNumberBoxValue(double value) =>
        FormatNumberBoxValue(value, _numberBox.NumberFormatter);

    private int? ParseLocalizedNumberBoxInt(string? rawText) =>
        ParseLocalizedNumberBoxInt(rawText, _numberBox.NumberFormatter as INumberParser);

    internal static string FormatNumberBoxValue(double value, INumberFormatter2? formatter)
    {
        if (double.IsFinite(value) && formatter is not null)
        {
            return formatter.FormatDouble(value);
        }

        return value.ToString(CultureInfo.CurrentCulture);
    }

    internal static int? ParseLocalizedNumberBoxInt(string? rawText, INumberParser? parser)
    {
        var trimmed = rawText?.Trim();
        if (!string.IsNullOrEmpty(trimmed)
            && FeedbackPointsEditorViewModel.IsAllDecimalDigits(trimmed)
            && parser is not null
            && parser.ParseInt(trimmed) is { } parsed
            && parsed is >= 0 and <= FeedbackPointsEditorViewModel.MaxFeedbackPoints)
        {
            return (int)parsed;
        }

        return null;
    }

    private static T? FindDescendant<T>(DependencyObject root, string? name = null) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match
                && (name is null || (child is FrameworkElement element && string.Equals(element.Name, name, StringComparison.Ordinal))))
            {
                return match;
            }

            if (FindDescendant<T>(child, name) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }
}
