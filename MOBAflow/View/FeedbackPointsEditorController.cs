// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.View;

using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Moba.SharedUI.Desktop.ViewModel;
using System.Globalization;
using Windows.Globalization.NumberFormatting;
using Windows.System;

/// <summary>
/// Coordinates validation, WinUI NumberBox stepping settlement, Narrator announcements,
/// and confirmed setting updates for shared feedback-point count editors.
/// </summary>
internal sealed partial class FeedbackPointsEditorController(
    NumberBox numberBox,
    TextBlock errorTextBlock,
    SettingsPageViewModel settingsPage,
    Func<int, Task<bool>> tryApplyCountAsync,
    ILogger logger)
{
    private static readonly string FeedbackPointsValidationMessage =
        $"Enter a whole number from 0 to {SettingsPageViewModel.MaxFeedbackPoints}.";

    private TextBox? _inputBox;
    private RepeatButton? _upSpinButton;
    private RepeatButton? _downSpinButton;
    private PointerEventHandler? _pointerPressedHandler;
    private bool _isAttached;
    private bool _isApplying;
    private bool _hasUserInput;
    private int _commitGeneration;
    private bool _isCommitQueued;
    private bool _invalidDraftPending;
    private int _invalidDraftGeneration;
    private string? _lastInvalidDraftText;

    [LoggerMessage(Level = LogLevel.Warning, Message = "Updating feedback point count to {FeedbackPointCount} failed")]
    private static partial void LogFeedbackPointUpdateFailed(ILogger logger, int feedbackPointCount, Exception exception);

    public void Attach()
    {
        if (!_isAttached)
        {
            _isAttached = true;
            settingsPage.SettingsResetting += OnSettingsResetting;
            settingsPage.SettingsResetToDefaults += OnSettingsResetToDefaults;
            numberBox.Loaded += NumberBox_Loaded;
            numberBox.LayoutUpdated += NumberBox_LayoutUpdated;
            _pointerPressedHandler = NumberBox_PointerPressed;
            numberBox.AddHandler(UIElement.PointerPressedEvent, _pointerPressedHandler, true);
        }

        TryAttachInputBox();

        if (!_isCommitQueued && !_isApplying)
        {
            Reset();
        }
    }

    public void Detach()
    {
        if (_isAttached)
        {
            _isAttached = false;
            settingsPage.SettingsResetting -= OnSettingsResetting;
            settingsPage.SettingsResetToDefaults -= OnSettingsResetToDefaults;
            numberBox.Loaded -= NumberBox_Loaded;
            numberBox.LayoutUpdated -= NumberBox_LayoutUpdated;
            if (_pointerPressedHandler is not null)
            {
                numberBox.RemoveHandler(UIElement.PointerPressedEvent, _pointerPressedHandler);
                _pointerPressedHandler = null;
            }
        }

        if (_inputBox is not null)
        {
            _inputBox.PreviewKeyDown -= InputBox_PreviewKeyDown;
            _inputBox.KeyUp -= InputBox_KeyUp;
            _inputBox.PointerWheelChanged -= InputBox_PointerWheelChanged;
            _inputBox.LostFocus -= InputBox_LostFocus;
            _inputBox.TextChanged -= InputBox_TextChanged;
            _inputBox = null;
        }
        _upSpinButton = null;
        _downSpinButton = null;

        // Discard uncommitted raw draft text when leaving the page; committed NumberBox updates stay queued.
        if (!_isCommitQueued && !_isApplying)
        {
            Reset();
        }
    }

    public void HandleValueChanged()
    {
        if (_isApplying || !_isAttached)
        {
            return;
        }

        TryAttachInputBox();

        // Validate raw values before comparing with savedCount so fractional or out-of-range automation
        // edits (such as 7.5 vs 7, -1, or 3000) are rejected before conversion.
        var savedCount = settingsPage.CountOfFeedbackPoints;
        var isUnfocusedAutomationEdit = !_hasUserInput
            && (_inputBox is null || _inputBox.FocusState == FocusState.Unfocused)
            && (_upSpinButton is null || _upSpinButton.FocusState == FocusState.Unfocused)
            && (_downSpinButton is null || _downSpinButton.FocusState == FocusState.Unfocused);
        if (!IsValidCount(numberBox.Value))
        {
            _invalidDraftPending = true;
            _lastInvalidDraftText = isUnfocusedAutomationEdit
                ? numberBox.Value.ToString(CultureInfo.CurrentCulture)
                : _lastInvalidDraftText ?? numberBox.Value.ToString(CultureInfo.CurrentCulture);
        }
        else if (isUnfocusedAutomationEdit)
        {
            if (!_hasUserInput && !numberBox.IsLoaded)
            {
                return;
            }

            if (numberBox.Value == savedCount)
            {
                if (_invalidDraftPending)
                {
                    RestoreBoxValue(savedCount);
                    SetError(string.Empty);
                }

                return;
            }

            // Valid automation edits while the text box is unfocused supersede any previously rejected draft.
            _invalidDraftPending = false;
            _invalidDraftGeneration++;
            _lastInvalidDraftText = null;
        }
        else if (!_hasUserInput
            && (!numberBox.IsLoaded || numberBox.Value == savedCount))
        {
            return;
        }

        var generation = ++_commitGeneration;
        if (_isCommitQueued)
        {
            return;
        }

        if (numberBox.DispatcherQueue is { } dispatcher)
        {
            _isCommitQueued = true;
            if (!dispatcher.TryEnqueue(() => ProcessSettledValueAsync(generation)))
            {
                _isCommitQueued = false;
            }
        }
        else
        {
            ProcessSettledValueAsync(generation);
        }
    }

    private void NumberBox_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        if (!_isApplying)
        {
            _hasUserInput = true;
        }
    }

    private void NumberBox_Loaded(object sender, RoutedEventArgs e)
    {
        _ = sender;
        _ = e;
        TryAttachInputBox();
    }

    private void NumberBox_LayoutUpdated(object? sender, object e)
    {
        _ = sender;
        _ = e;
        TryAttachInputBox();
    }

    private void TryAttachInputBox()
    {
        if (_inputBox is not null)
        {
            numberBox.LayoutUpdated -= NumberBox_LayoutUpdated;
            return;
        }

        _inputBox = FindDescendant<TextBox>(numberBox);
        if (_inputBox is null)
        {
            return;
        }

        _inputBox.PreviewKeyDown += InputBox_PreviewKeyDown;
        _inputBox.KeyUp += InputBox_KeyUp;
        _inputBox.PointerWheelChanged += InputBox_PointerWheelChanged;
        _inputBox.LostFocus += InputBox_LostFocus;
        _inputBox.TextChanged += InputBox_TextChanged;
        _upSpinButton = FindDescendant<RepeatButton>(numberBox, "UpSpinButton");
        _downSpinButton = FindDescendant<RepeatButton>(numberBox, "DownSpinButton");
        UpdateStepperBounds();
        numberBox.LayoutUpdated -= NumberBox_LayoutUpdated;
    }

    private void InputBox_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (_isApplying || sender is not TextBox inputBox || inputBox.FocusState == FocusState.Unfocused)
        {
            return;
        }

        _hasUserInput = true;
        if (!ValidateDraft(inputBox.Text))
        {
            e.Handled = true;
            return;
        }

        var delta = e.GetCurrentPoint(inputBox).Properties.MouseWheelDelta;
        if (TryParseDraft(inputBox.Text, out var parsed)
            && ((delta < 0 && parsed <= 0) || (delta > 0 && parsed >= SettingsPageViewModel.MaxFeedbackPoints)))
        {
            e.Handled = true;
        }
    }

    private void OnSettingsResetting(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        if (numberBox.DispatcherQueue is { } dispatcher && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(CancelPendingEdit);
            return;
        }

        CancelPendingEdit();
    }

    private void OnSettingsResetToDefaults(object? sender, EventArgs e)
    {
        _ = sender;
        _ = e;
        if (_isApplying)
        {
            return;
        }

        if (numberBox.DispatcherQueue is { } dispatcher && !dispatcher.HasThreadAccess)
        {
            dispatcher.TryEnqueue(Reset);
            return;
        }

        Reset();
    }

    private void CancelPendingEdit()
    {
        _commitGeneration++;
        _invalidDraftGeneration++;
        _isCommitQueued = false;
        _invalidDraftPending = false;
        _lastInvalidDraftText = null;
        _hasUserInput = false;
    }

    private void Reset()
    {
        _lastInvalidDraftText = null;
        RestoreBoxValue(settingsPage.CountOfFeedbackPoints);
        SetError(string.Empty);
    }

    private void InputBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        _ = e;
        if (_isApplying || sender is not TextBox inputBox)
        {
            return;
        }

        if (inputBox.FocusState == FocusState.Unfocused)
        {
            // Ignore synchronous text rewrites performed by WinUI NumberBox during focus loss.
            return;
        }

        _hasUserInput = true;
        UpdateStepperBounds();

        if (!TryParseDraft(inputBox.Text, out var parsed) || !IsValidCount(parsed))
        {
            _invalidDraftGeneration++;
            _invalidDraftPending = true;
            _lastInvalidDraftText = inputBox.Text;
            return;
        }

        if (!_invalidDraftPending)
        {
            _lastInvalidDraftText = null;
            return;
        }

        // Defer clearing so a synchronous NumberBox invalid-text reset (e.g. "abc" -> "7" -> step 8)
        // still latches as invalid and keeps the original invalid draft for ProcessSettledValueAsync;
        // once settled cleanly (for example after editing back to a valid count), clear the inline error too.
        var parsedInt = (int)parsed;
        var clearGeneration = ++_invalidDraftGeneration;
        var commitGenerationAtEdit = _commitGeneration;
        if (numberBox.DispatcherQueue is { } dispatcher)
        {
            dispatcher.TryEnqueue(() =>
            {
                if (!_isCommitQueued
                    && _invalidDraftGeneration == clearGeneration
                    && _commitGeneration == commitGenerationAtEdit)
                {
                    _invalidDraftPending = false;
                    _lastInvalidDraftText = null;
                    if (parsedInt == (int)settingsPage.CountOfFeedbackPoints)
                    {
                        SetError(string.Empty);
                    }
                }
            });
        }
        else
        {
            _invalidDraftPending = false;
            _lastInvalidDraftText = null;
            if (parsedInt == (int)settingsPage.CountOfFeedbackPoints)
            {
                SetError(string.Empty);
            }
        }
    }

    private void InputBox_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape
            && sender is TextBox escapeInputBox
            && (_invalidDraftPending
                || !string.IsNullOrEmpty(errorTextBlock.Text)
                || !string.Equals(escapeInputBox.Text, settingsPage.CountOfFeedbackPoints.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal)))
        {
            Reset();
            e.Handled = true;
            return;
        }

        if (!_isApplying && e.Key is not VirtualKey.Tab and not VirtualKey.Shift and not VirtualKey.Control and not VirtualKey.Menu)
        {
            _hasUserInput = true;
        }

        if (e.Key is VirtualKey.Enter or VirtualKey.Up or VirtualKey.Down
            && sender is TextBox inputBox)
        {
            if (!ValidateDraft(inputBox.Text))
            {
                e.Handled = true;
                return;
            }

            if (TryParseDraft(inputBox.Text, out var parsed)
                && ((e.Key == VirtualKey.Down && parsed <= 0)
                    || (e.Key == VirtualKey.Up && parsed >= SettingsPageViewModel.MaxFeedbackPoints)))
            {
                e.Handled = true;
            }
        }
    }

    private void InputBox_KeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (_isApplying || sender is not TextBox inputBox)
        {
            return;
        }

        // Preserve rejected drafts if WinUI validates on KeyUp(Enter/Up/Down).
        if (e.Key is VirtualKey.Enter or VirtualKey.Up or VirtualKey.Down
            && ((_invalidDraftPending && _lastInvalidDraftText is not null) || !ValidateDraft(inputBox.Text)))
        {
            if (_lastInvalidDraftText is { } preservedDraft
                && !string.Equals(inputBox.Text, preservedDraft, StringComparison.Ordinal))
            {
                RestoreDraftText(preservedDraft);
            }

            SetError(FeedbackPointsValidationMessage);
            e.Handled = true;
        }
    }

    private void InputBox_LostFocus(object sender, RoutedEventArgs e)
    {
        _ = e;
        if (_isApplying || sender is not TextBox inputBox)
        {
            return;
        }

        // Preserve rejected draft text even if WinUI overwrote unparseable input during LostFocus.
        if (_invalidDraftPending && _lastInvalidDraftText is { } preservedDraft)
        {
            SetError(FeedbackPointsValidationMessage);
            if (!string.Equals(inputBox.Text, preservedDraft, StringComparison.Ordinal))
            {
                RestoreDraftText(preservedDraft);
            }

            return;
        }

        ValidateDraft(inputBox.Text);
    }

    private bool ValidateDraft(string draftText)
    {
        if (_isApplying)
        {
            return true;
        }

        if (!TryParseDraft(draftText, out var parsed) || !IsValidCount(parsed))
        {
            _invalidDraftPending = true;
            _lastInvalidDraftText = draftText;
            SetError(FeedbackPointsValidationMessage);
            return false;
        }

        _lastInvalidDraftText = null;
        if (!_isCommitQueued)
        {
            _invalidDraftPending = false;
            if ((int)parsed == (int)settingsPage.CountOfFeedbackPoints)
            {
                SetError(string.Empty);
            }
        }

        return true;
    }

    private bool TryParseDraft(string draftText, out double parsed)
    {
        var trimmed = draftText.Trim();
        if (numberBox.NumberFormatter is INumberParser parser)
        {
            if (parser.ParseDouble(trimmed) is { } parsedValue)
            {
                parsed = parsedValue;
                return true;
            }

            parsed = double.NaN;
            return false;
        }

        return double.TryParse(trimmed, NumberStyles.Number, CultureInfo.CurrentCulture, out parsed);
    }

    private async void ProcessSettledValueAsync(int expectedGeneration)
    {
        _isCommitQueued = false;
        if (_isApplying || settingsPage.IsResettingToDefaults)
        {
            return;
        }

        // Wait until the latest synchronous NumberBox update (such as typing a draft before StepValue) settles.
        if (expectedGeneration != _commitGeneration)
        {
            var latestGeneration = _commitGeneration;
            if (numberBox.DispatcherQueue is { } dispatcher)
            {
                _isCommitQueued = true;
                if (!dispatcher.TryEnqueue(() => ProcessSettledValueAsync(latestGeneration)))
                {
                    _isCommitQueued = false;
                }
                return;
            }
        }

        var currentCount = settingsPage.CountOfFeedbackPoints;
        var settledValue = numberBox.Value;
        var hadInvalidDraft = _invalidDraftPending;
        _invalidDraftPending = false;
        if (hadInvalidDraft || !IsValidCount(settledValue))
        {
            SetError(FeedbackPointsValidationMessage);
            RestoreBoxValue(currentCount, preserveInvalidDraft: true);
            return;
        }

        _lastInvalidDraftText = null;
        SetError(string.Empty);
        var newCount = (int)settledValue;
        if (newCount == (int)currentCount)
        {
            return;
        }

        await CommitValueAsync(newCount).ConfigureAwait(true);
    }

    private async Task CommitValueAsync(int newCount)
    {
        _commitGeneration++;
        _isCommitQueued = false;
        _invalidDraftPending = false;
        _isApplying = true;
        try
        {
            var applied = await tryApplyCountAsync(newCount).ConfigureAwait(true);
            if (!applied)
            {
                RestoreBoxValue(settingsPage.CountOfFeedbackPoints);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not AccessViolationException)
        {
            LogFeedbackPointUpdateFailed(logger, newCount, ex);
            SetError("Could not update feedback points right now. Please close any open dialog and try again.");
            RestoreBoxValue(settingsPage.CountOfFeedbackPoints);
        }
        finally
        {
            _isApplying = false;
            _hasUserInput = false;
        }
    }

    private static bool IsValidCount(double value) =>
        double.IsFinite(value)
        && value >= 0
        && value <= SettingsPageViewModel.MaxFeedbackPoints
        && value == Math.Truncate(value);

    private void SetError(string errorMessage)
    {
        errorTextBlock.Text = errorMessage;
        if (string.IsNullOrEmpty(errorMessage))
        {
            errorTextBlock.Visibility = Visibility.Collapsed;
            return;
        }

        errorTextBlock.Visibility = Visibility.Visible;
        TryGetAutomationPeer(errorTextBlock)
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void RestoreBoxValue(double value, bool preserveInvalidDraft = false)
    {
        _commitGeneration++;
        _invalidDraftGeneration++;
        _hasUserInput = false;
        var preservedDraft = preserveInvalidDraft ? _lastInvalidDraftText : null;
        _invalidDraftPending = preservedDraft is not null;
        if (preservedDraft is null)
        {
            _lastInvalidDraftText = null;
        }

        _isApplying = true;
        try
        {
            var formatted = value.ToString(CultureInfo.CurrentCulture);
            numberBox.Value = value;
            if (preservedDraft is not null)
            {
                if (_inputBox is not null)
                {
                    _inputBox.Text = preservedDraft;
                }
                else
                {
                    numberBox.Text = preservedDraft;
                }
            }
            else
            {
                numberBox.Text = formatted;
                if (_inputBox is not null)
                {
                    _inputBox.Text = formatted;
                }
            }
        }
        finally
        {
            _isApplying = false;
            UpdateStepperBounds();
        }
    }

    private void UpdateStepperBounds()
    {
        var currentValue = _inputBox is not null && TryParseDraft(_inputBox.Text, out var parsed)
            ? parsed
            : numberBox.Value;
        if (_downSpinButton is not null)
        {
            _downSpinButton.IsEnabled = !double.IsFinite(currentValue) || currentValue > 0;
        }

        if (_upSpinButton is not null)
        {
            _upSpinButton.IsEnabled = !double.IsFinite(currentValue) || currentValue < SettingsPageViewModel.MaxFeedbackPoints;
        }
    }

    private void RestoreDraftText(string draftText)
    {
        if (_inputBox is null)
        {
            return;
        }

        _invalidDraftGeneration++;
        _invalidDraftPending = true;
        _isApplying = true;
        try
        {
            _inputBox.Text = draftText;
        }
        finally
        {
            _isApplying = false;
            UpdateStepperBounds();
        }
    }

    private static AutomationPeer? TryGetAutomationPeer(UIElement element)
    {
        if (FrameworkElementAutomationPeer.FromElement(element) is { } existing)
        {
            return existing;
        }

        // WinUI 3 CsWinRT metadata marks CreatePeerForElement non-nullable even though it can return null at runtime.
        object? created = FrameworkElementAutomationPeer.CreatePeerForElement(element);
        return created as AutomationPeer;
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

            var nested = FindDescendant<T>(child, name);
            if (nested is not null)
            {
                return nested;
            }
        }

        return null;
    }
}
