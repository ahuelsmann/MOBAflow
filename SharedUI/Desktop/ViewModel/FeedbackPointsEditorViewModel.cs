// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.ViewModel;

using CommunityToolkit.Mvvm.ComponentModel;

using System.ComponentModel;
using System.Globalization;
using System.Text;

/// <summary>
/// Shared validation, draft, and synchronization state for desktop Feedback Points editors
/// (OverviewPage and SettingsPage), keeping WinUI view code-behind minimal.
/// </summary>
public sealed partial class FeedbackPointsEditorViewModel : ObservableObject
{
    private readonly SettingsPageViewModel _settingsPage;
    private int _resetDepth;

    /// <summary>Practical upper bound for new desktop UI feedback-point edits to prevent synchronous UI freezes.</summary>
    public const int MaxFeedbackPoints = 2048;

    /// <summary>Validation error shown when an entered feedback-point count is outside the supported range.</summary>
    public static readonly string ValidationMessage =
        $"Enter a whole number from 0 to {MaxFeedbackPoints}.";

    /// <summary>Accessible help text describing valid feedback-point input values.</summary>
    public static readonly string AccessibleHelpText =
        $"Supported range: whole number from 0 to {MaxFeedbackPoints}.";

    /// <summary>Initializes the editor against the shared <see cref="SettingsPageViewModel"/>.</summary>
    public FeedbackPointsEditorViewModel(SettingsPageViewModel settingsPage)
    {
        ArgumentNullException.ThrowIfNull(settingsPage);
        _settingsPage = settingsPage;
        _settingsPage.PropertyChanged += OnSettingsPagePropertyChanged;
        _settingsPage.SettingsResetToDefaults += OnSettingsResetToDefaults;
    }

    /// <summary>Raised when a settings reset begins so attached controls discard pre-reset queued commits.</summary>
    public event EventHandler? PendingCommitsCanceled;

    /// <summary>Current persisted feedback-point count reflected by bound editors.</summary>
    public double Value => _settingsPage.CountOfFeedbackPoints;

    /// <summary>Current inline validation error message, or empty when the editor state is valid.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    public partial string ErrorMessage { get; private set; } = string.Empty;

    /// <summary>True when an inline validation error message should be shown.</summary>
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    /// <summary>
    /// Validates and commits a numeric candidate value from the UI editor.
    /// Rejects non-finite, negative, fractional, or out-of-range values without modifying saved settings.
    /// </summary>
    public bool TryCommitValue(double candidateValue)
    {
        if (!IsValidCount(candidateValue))
        {
            ErrorMessage = ValidationMessage;
            OnPropertyChanged(nameof(Value));
            return false;
        }

        ErrorMessage = string.Empty;
        _settingsPage.CountOfFeedbackPoints = (int)candidateValue;
        return true;
    }

    /// <summary>
    /// Validates raw draft text from an input box using the supplied or current culture.
    /// Does not modify persisted settings.
    /// </summary>
    public bool ValidateDraftText(string? draftText, IFormatProvider? formatProvider = null)
    {
        if (TryParseCount(draftText, formatProvider, out _))
        {
            ErrorMessage = string.Empty;
            return true;
        }

        ErrorMessage = ValidationMessage;
        return false;
    }

    /// <summary>
    /// Clears any transient validation error and resynchronizes bound editors to the saved count.
    /// </summary>
    public void ResetDraft()
    {
        ErrorMessage = string.Empty;
        OnPropertyChanged(nameof(Value));
    }

    internal bool IsResetting => _resetDepth > 0;

    internal void BeginReset()
    {
        _resetDepth++;
        PendingCommitsCanceled?.Invoke(this, EventArgs.Empty);
    }

    internal void EndReset()
    {
        if (_resetDepth > 0)
        {
            _resetDepth--;
        }
    }

    /// <summary>
    /// Creates an isolated draft/commit session for a bound view control (for example WinUI NumberBox),
    /// keeping draft, revision, coalescing, and step-boundary state testable in SharedUI.
    /// </summary>
    public FeedbackPointsDraftSession CreateDraftSession(
        Func<double, string>? formatValue = null,
        Func<string?, int?>? parseLocalizedCount = null) =>
        new(this, formatValue, parseLocalizedCount);

    /// <summary>Returns true when <paramref name="value"/> is a finite whole number in [0, <see cref="MaxFeedbackPoints"/>].</summary>
    public static bool IsValidCount(double value) =>
        double.IsFinite(value)
        && value >= 0
        && value <= MaxFeedbackPoints
        && value == Math.Truncate(value);

    /// <summary>
    /// Parses an exact whole feedback-point count in [0, <see cref="MaxFeedbackPoints"/>] from <paramref name="draftText"/>
    /// without floating-point rounding of fractional strings.
    /// </summary>
    public static bool TryParseCount(string? draftText, IFormatProvider? formatProvider, out int count)
    {
        var trimmed = draftText?.Trim();
        if (!string.IsNullOrEmpty(trimmed)
            && int.TryParse(trimmed, NumberStyles.None, formatProvider ?? CultureInfo.CurrentCulture, out var parsed)
            && parsed is >= 0 and <= MaxFeedbackPoints)
        {
            count = parsed;
            return true;
        }

        count = 0;
        return false;
    }

    /// <summary>
    /// Returns true when <paramref name="text"/> is non-empty and consists solely of Unicode decimal digits.
    /// </summary>
    public static bool IsAllDecimalDigits(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        foreach (var rune in text.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.DecimalDigitNumber)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Parses a whole feedback-point count in [0, <see cref="MaxFeedbackPoints"/>] from localized Unicode
    /// decimal digits (including astral digits such as Osmanya) while rejecting signs and fractions.
    /// </summary>
    public static bool TryParseUnicodeDecimalDigits(string? draftText, out int count)
    {
        var trimmed = draftText?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            count = 0;
            return false;
        }

        var value = 0;
        foreach (var rune in trimmed.EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) != UnicodeCategory.DecimalDigitNumber)
            {
                count = 0;
                return false;
            }

            var numeric = Rune.GetNumericValue(rune);
            if (numeric is < 0 or > 9)
            {
                count = 0;
                return false;
            }

            value = (value * 10) + (int)numeric;
            if (value > MaxFeedbackPoints)
            {
                count = 0;
                return false;
            }
        }

        count = value;
        return true;
    }

    private void OnSettingsPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsPageViewModel.CountOfFeedbackPoints) or null)
        {
            ResetDraft();
        }
    }

    private void OnSettingsResetToDefaults(object? sender, EventArgs e) => ResetDraft();
}

/// <summary>
/// Per-control draft, revision, coalesced-commit, and step-boundary state machine for
/// <see cref="FeedbackPointsEditorViewModel"/>, independent of WinUI controls.
/// </summary>
public sealed class FeedbackPointsDraftSession
{
    private readonly FeedbackPointsEditorViewModel _editor;
    private readonly Func<double, string>? _formatValue;
    private readonly Func<string?, int?>? _parseLocalizedCount;
    private bool _isAttached;
    private bool _hasUserEditedText;
    private bool _hasInvalidDraftText;
    private string? _lastInvalidDraftText;
    private bool _justRestoredInvalidValue;
    private bool _isCommitQueued;
    private int _commitGeneration;
    private int _canceledGeneration;
    private int _draftRevision;
    private int _queuedDraftRevision;
    private bool _awaitingExternalTextSync;
    private string? _expectedExternalSyncText;

    /// <summary>Initializes a draft session bound to <paramref name="editor"/>.</summary>
    public FeedbackPointsDraftSession(
        FeedbackPointsEditorViewModel editor,
        Func<double, string>? formatValue = null,
        Func<string?, int?>? parseLocalizedCount = null)
    {
        ArgumentNullException.ThrowIfNull(editor);
        _editor = editor;
        _formatValue = formatValue;
        _parseLocalizedCount = parseLocalizedCount;
    }

    /// <summary>Attaches reset-cancellation tracking and resets transient session state.</summary>
    public void Attach()
    {
        if (!_isAttached)
        {
            _isAttached = true;
            _editor.PendingCommitsCanceled += OnPendingCommitsCanceled;
        }

        CancelPendingCommit();
        ClearDraftFlags();
        _editor.ResetDraft();
    }

    /// <summary>Detaches reset-cancellation tracking and clears local draft state without wiping sibling pages' errors.</summary>
    public void Detach()
    {
        if (_isAttached)
        {
            _isAttached = false;
            _editor.PendingCommitsCanceled -= OnPendingCommitsCanceled;
        }

        CancelPendingCommit();
        ClearDraftFlags();
    }

    /// <summary>Clears transient focus/sync state when the bound input receives focus.</summary>
    public void OnGotFocus()
    {
        _justRestoredInvalidValue = false;
        ClearExpectedExternalTextSync();
    }

    /// <summary>Updates revision and clears draft flags after the view displays a committed value.</summary>
    public void OnDisplaySynced()
    {
        _draftRevision++;
        ClearExpectedExternalTextSync();
        ClearDraftFlags();
    }

    /// <summary>Invalidates any pending coalesced commit.</summary>
    public void CancelPendingCommit()
    {
        _canceledGeneration = ++_commitGeneration;
        _isCommitQueued = false;
        ClearExpectedExternalTextSync();
    }

    /// <summary>
    /// Tracks raw text changes from user typing while ignoring synchronous text rewrites
    /// performed by a native NumberBox right after <c>ValueChanged</c>.
    /// </summary>
    /// <returns>True when the draft state changed and spin-button enablement should be refreshed.</returns>
    public bool OnTextChanging(string? text, bool isFocused)
    {
        if (!isFocused)
        {
            return false;
        }

        if (_awaitingExternalTextSync)
        {
            var expectedText = _expectedExternalSyncText;
            ClearExpectedExternalTextSync();
            if (string.Equals(text, expectedText, StringComparison.Ordinal))
            {
                return false;
            }
        }

        _justRestoredInvalidValue = false;
        _hasUserEditedText = true;
        _draftRevision++;
        if (!TryParseText(text, out _))
        {
            _hasInvalidDraftText = true;
            _lastInvalidDraftText = text;
        }
        else
        {
            _hasInvalidDraftText = false;
            _lastInvalidDraftText = null;
        }

        return true;
    }

    /// <summary>
    /// Registers a <c>ValueChanged</c> candidate for coalesced commit and optionally returns a generation token
    /// for deferred completion on the UI dispatcher.
    /// </summary>
    public void BeginValueChanged(
        double newValue,
        string? currentInputText,
        out int? generationToQueue,
        out bool shouldSyncDisplay)
    {
        generationToQueue = null;
        shouldSyncDisplay = false;

        if (_editor.IsResetting)
        {
            CancelPendingCommit();
            ClearDraftFlags();
            shouldSyncDisplay = true;
            return;
        }

        if (_hasInvalidDraftText && !ValidateAndApplyConfirmation(currentInputText, out shouldSyncDisplay))
        {
            _justRestoredInvalidValue = true;
            return;
        }

        var generation = ++_commitGeneration;
        _queuedDraftRevision = _draftRevision;
        SetExpectedExternalTextSync(newValue, currentInputText);
        if (_isCommitQueued)
        {
            return;
        }

        _isCommitQueued = true;
        generationToQueue = generation;
    }

    /// <summary>
    /// Completes a previously queued <c>ValueChanged</c> generation once the UI message turn settles,
    /// or aborts if canceled or superseded by newer raw typing.
    /// </summary>
    public void CompleteSettledValue(
        int expectedGeneration,
        double currentValue,
        out int? generationToRequeue,
        out bool shouldSyncDisplay)
    {
        generationToRequeue = null;
        shouldSyncDisplay = false;

        if (_editor.IsResetting)
        {
            CancelPendingCommit();
            ClearDraftFlags();
            return;
        }

        if (expectedGeneration <= _canceledGeneration)
        {
            return;
        }

        _isCommitQueued = false;
        ClearExpectedExternalTextSync();

        if (_draftRevision != _queuedDraftRevision)
        {
            return;
        }

        if (expectedGeneration != _commitGeneration)
        {
            _isCommitQueued = true;
            generationToRequeue = _commitGeneration;
            return;
        }

        CommitCandidateValue(currentValue, out shouldSyncDisplay);
    }

    /// <summary>Commits immediately when dispatcher enqueueing is unavailable.</summary>
    public void FallbackCommitUnqueued(double candidateValue, out bool shouldSyncDisplay)
    {
        shouldSyncDisplay = false;
        if (_editor.IsResetting)
        {
            CancelPendingCommit();
            ClearDraftFlags();
            shouldSyncDisplay = true;
            return;
        }

        _isCommitQueued = false;
        ClearExpectedExternalTextSync();
        if (_draftRevision == _queuedDraftRevision)
        {
            CommitCandidateValue(candidateValue, out shouldSyncDisplay);
        }
    }

    /// <summary>
    /// Handles step-up/step-down boundary clamping and commits valid typed boundary drafts (`0` or `2048`)
    /// before consuming out-of-range steps while leaving untouched legacy `&gt;2048` counts intact.
    /// </summary>
    public bool TryHandleStepBoundary(
        bool stepDown,
        bool stepUp,
        double stepSize,
        string? currentInputText,
        out bool shouldSyncDisplay)
    {
        shouldSyncDisplay = false;

        if (_editor.IsResetting)
        {
            CancelPendingCommit();
            ClearDraftFlags();
            shouldSyncDisplay = true;
            return true;
        }

        if (HasInvalidDraftInput(currentInputText))
        {
            ValidateAndApplyConfirmation(currentInputText, out shouldSyncDisplay);
            return true;
        }

        var current = TryParseText(currentInputText, out var parsed)
            ? parsed
            : _editor.Value;
        if (stepDown && current - stepSize < 0)
        {
            if (current > 0 || _hasUserEditedText || _isCommitQueued)
            {
                CancelPendingCommit();
                CommitCandidateValue(0, out _);
                shouldSyncDisplay = true;
            }
            return true;
        }

        if (stepUp && current + stepSize > FeedbackPointsEditorViewModel.MaxFeedbackPoints)
        {
            if (current < FeedbackPointsEditorViewModel.MaxFeedbackPoints
                || ((_hasUserEditedText || _isCommitQueued) && current == FeedbackPointsEditorViewModel.MaxFeedbackPoints))
            {
                CancelPendingCommit();
                CommitCandidateValue(FeedbackPointsEditorViewModel.MaxFeedbackPoints, out _);
                shouldSyncDisplay = true;
            }
            return true;
        }

        return false;
    }

    /// <summary>
    /// Validates and restores invalid draft text on submit preview (for example Enter or Gamepad A)
    /// before the control reformats fractional text.
    /// </summary>
    public bool TryInterceptInvalidSubmit(string? currentInputText, out bool shouldSyncDisplay)
    {
        shouldSyncDisplay = false;
        if (_editor.IsResetting)
        {
            CancelPendingCommit();
            ClearDraftFlags();
            shouldSyncDisplay = true;
            return true;
        }

        if (!HasInvalidDraftInput(currentInputText))
        {
            return false;
        }

        ValidateAndApplyConfirmation(currentInputText, out shouldSyncDisplay);
        return true;
    }

    /// <summary>
    /// Validates or commits an edited draft upon Enter/LostFocus confirmation while leaving
    /// untouched controls (including persisted `&gt;2048` values) unchanged.
    /// </summary>
    public void ConfirmUserInput(string? currentInputText, out bool shouldSyncDisplay)
    {
        shouldSyncDisplay = false;
        if (_editor.IsResetting)
        {
            CancelPendingCommit();
            ClearDraftFlags();
            shouldSyncDisplay = true;
            return;
        }

        if (_justRestoredInvalidValue)
        {
            _justRestoredInvalidValue = false;
            return;
        }

        if (!_hasUserEditedText && !_hasInvalidDraftText)
        {
            return;
        }

        ValidateAndApplyConfirmation(currentInputText, out shouldSyncDisplay);
    }

    /// <summary>Computes SpinButton enablement from the current draft text or committed value.</summary>
    public void GetSpinButtonStates(string? currentInputText, out bool canStepDown, out bool canStepUp)
    {
        if (_hasInvalidDraftText)
        {
            canStepDown = false;
            canStepUp = false;
            return;
        }

        var current = TryParseText(currentInputText, out var parsed)
            ? parsed
            : _editor.Value;
        canStepDown = current > 0;
        canStepUp = current < FeedbackPointsEditorViewModel.MaxFeedbackPoints;
    }

    private bool HasInvalidDraftInput(string? currentInputText) =>
        _hasInvalidDraftText
        || (_hasUserEditedText && !TryParseText(currentInputText, out _));

    private bool ValidateAndApplyConfirmation(string? currentInputText, out bool shouldSyncDisplay)
    {
        shouldSyncDisplay = false;
        var rawText = _hasInvalidDraftText && _lastInvalidDraftText is not null
            ? _lastInvalidDraftText
            : currentInputText;
        if (!TryParseText(rawText, out var parsedCount))
        {
            _editor.ValidateDraftText(rawText, CultureInfo.CurrentCulture);
            CancelPendingCommit();
            shouldSyncDisplay = true;
            return false;
        }

        if (_isCommitQueued || Math.Abs(_editor.Value - parsedCount) > double.Epsilon || _editor.HasError)
        {
            CancelPendingCommit();
            CommitCandidateValue(parsedCount, out shouldSyncDisplay);
            return true;
        }

        ClearDraftFlags();
        return true;
    }

    private void CommitCandidateValue(double candidateValue, out bool shouldSyncDisplay)
    {
        shouldSyncDisplay = false;
        if (!_editor.TryCommitValue(candidateValue))
        {
            _justRestoredInvalidValue = true;
            shouldSyncDisplay = true;
            return;
        }

        ClearDraftFlags();
    }

    private void ClearDraftFlags()
    {
        _justRestoredInvalidValue = false;
        _hasUserEditedText = false;
        _hasInvalidDraftText = false;
        _lastInvalidDraftText = null;
    }

    private void SetExpectedExternalTextSync(double newValue, string? currentInputText)
    {
        if (FeedbackPointsEditorViewModel.IsValidCount(newValue))
        {
            var expectedText = _formatValue is not null
                ? _formatValue(newValue)
                : ((int)newValue).ToString(CultureInfo.CurrentCulture);
            if (!string.Equals(currentInputText, expectedText, StringComparison.Ordinal))
            {
                _awaitingExternalTextSync = true;
                _expectedExternalSyncText = expectedText;
                return;
            }
        }

        ClearExpectedExternalTextSync();
    }

    private void ClearExpectedExternalTextSync()
    {
        _awaitingExternalTextSync = false;
        _expectedExternalSyncText = null;
    }

    private bool TryParseText(string? rawText, out int count)
    {
        if (FeedbackPointsEditorViewModel.TryParseCount(rawText, CultureInfo.CurrentCulture, out count))
        {
            return true;
        }

        if (_parseLocalizedCount?.Invoke(rawText) is { } parsed
            && parsed is >= 0 and <= FeedbackPointsEditorViewModel.MaxFeedbackPoints)
        {
            count = parsed;
            return true;
        }

        count = 0;
        return false;
    }

    private void OnPendingCommitsCanceled(object? sender, EventArgs e)
    {
        CancelPendingCommit();
        ClearDraftFlags();
    }
}
