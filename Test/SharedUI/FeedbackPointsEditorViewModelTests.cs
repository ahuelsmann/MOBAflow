// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Microsoft.Extensions.Logging.Abstractions;

using Moba.SharedUI.Configuration;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.Speech.Base;
using Moba.Test.Helpers;

using Moq;

using System.Globalization;

[TestFixture]
internal static class FeedbackPointsEditorViewModelTests
{
    [Test]
    public static void TryCommitValue_WithValidCount_UpdatesSettingsAndClearsError()
    {
        var (settingsPage, settings, persistence) = CreateSettingsPage(initialCount: 4);
        var editor = settingsPage.FeedbackPointsEditor;

        Assert.That(editor.TryCommitValue(9), Is.True);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(editor.Value, Is.EqualTo(9));
            Assert.That(editor.ErrorMessage, Is.Empty);
            Assert.That(editor.HasError, Is.False);
            Assert.That(settings.Counter.CountOfFeedbackPoints, Is.EqualTo(9));
            Assert.That(settingsPage.CountOfFeedbackPoints, Is.EqualTo(9));
        }
        persistence.Verify(service => service.SaveSettingsAsync(settings), Times.Once);
    }

    [TestCase(double.NaN, TestName = "{m}(NaN)")]
    [TestCase(double.PositiveInfinity, TestName = "{m}(infinity)")]
    [TestCase(-1d, TestName = "{m}(negative)")]
    [TestCase(12.5d, TestName = "{m}(fractional)")]
    [TestCase(FeedbackPointsEditorViewModel.MaxFeedbackPoints + 1d, TestName = "{m}(above max feedback points)")]
    [TestCase((double)int.MaxValue, TestName = "{m}(int max)")]
    public static void TryCommitValue_WithInvalidCount_PreservesSavedValueAndSetsError(double invalidValue)
    {
        var (settingsPage, settings, persistence) = CreateSettingsPage(initialCount: 7);
        var editor = settingsPage.FeedbackPointsEditor;
        var valueNotifications = 0;
        editor.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(FeedbackPointsEditorViewModel.Value))
            {
                valueNotifications++;
            }
        };

        var committed = editor.TryCommitValue(invalidValue);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(committed, Is.False);
            Assert.That(editor.Value, Is.EqualTo(7));
            Assert.That(editor.ErrorMessage, Is.EqualTo(FeedbackPointsEditorViewModel.ValidationMessage));
            Assert.That(editor.HasError, Is.True);
            Assert.That(settings.Counter.CountOfFeedbackPoints, Is.EqualTo(7));
            Assert.That(valueNotifications, Is.EqualTo(1));
        }
        persistence.Verify(service => service.SaveSettingsAsync(It.IsAny<UiSettings>()), Times.Never);
    }

    [TestCase("0", true, TestName = "{m}(zero)")]
    [TestCase("2048", true, TestName = "{m}(max boundary)")]
    [TestCase(" 12 ", true, TestName = "{m}(trimmed integer)")]
    [TestCase("", false, TestName = "{m}(empty)")]
    [TestCase("abc", false, TestName = "{m}(non-numeric)")]
    [TestCase("-3", false, TestName = "{m}(negative)")]
    [TestCase("-0", false, TestName = "{m}(negative zero)")]
    [TestCase("+6", false, TestName = "{m}(leading plus)")]
    [TestCase("4.5", false, TestName = "{m}(fractional)")]
    [TestCase("6.0000000000000001", false, TestName = "{m}(near-integer fractional)")]
    [TestCase("2049", false, TestName = "{m}(above max boundary)")]
    public static void ValidateDraftText_ParsesValidOrRejectsInvalidText(string draftText, bool expectedValid)
    {
        var (settingsPage, settings, _) = CreateSettingsPage(initialCount: 5);
        var editor = settingsPage.FeedbackPointsEditor;

        var isValid = editor.ValidateDraftText(draftText, CultureInfo.InvariantCulture);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(isValid, Is.EqualTo(expectedValid));
            Assert.That(editor.HasError, Is.EqualTo(!expectedValid));
            Assert.That(editor.ErrorMessage, Is.EqualTo(expectedValid ? string.Empty : FeedbackPointsEditorViewModel.ValidationMessage));
            Assert.That(settings.Counter.CountOfFeedbackPoints, Is.EqualTo(5));
        }
    }

    [Test]
    public static void ExternalSettingsChange_ClearsErrorAndNotifiesValue()
    {
        var (settingsPage, _, _) = CreateSettingsPage(initialCount: 5);
        var editor = settingsPage.FeedbackPointsEditor;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(editor.TryCommitValue(-2), Is.False);
            Assert.That(editor.HasError, Is.True);
        }

        var notified = new List<string?>();
        editor.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        settingsPage.CountOfFeedbackPoints = 11;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(editor.Value, Is.EqualTo(11));
            Assert.That(editor.HasError, Is.False);
            Assert.That(editor.ErrorMessage, Is.Empty);
            Assert.That(notified, Does.Contain(nameof(FeedbackPointsEditorViewModel.Value)));
        }
    }

    [Test]
    public static void ResetDraft_ClearsErrorAndNotifiesValue()
    {
        var (settingsPage, _, _) = CreateSettingsPage(initialCount: 6);
        var editor = settingsPage.FeedbackPointsEditor;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(editor.TryCommitValue(double.NaN), Is.False);
            Assert.That(editor.HasError, Is.True);
        }

        editor.ResetDraft();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(editor.Value, Is.EqualTo(6));
            Assert.That(editor.HasError, Is.False);
            Assert.That(editor.ErrorMessage, Is.Empty);
        }
    }

    private static readonly string[] ExpectedResetStartEvents = ["PendingCanceled", "ResetStarted"];
    private static readonly string[] ExpectedResetCompleteEvents = ["PendingCanceled", "ResetStarted", "ResetCompleted"];
    private static readonly int[] ExpectedCoalescedCounts = [7];

    [Test]
    public static async Task ResetToDefaultsAsync_CancelsPendingCommitsBeforePersistenceStarts()
    {
        var (settingsPage, settings, persistence) = CreateSettingsPage(initialCount: 8);
        var events = new List<string>();
        settingsPage.FeedbackPointsEditor.PendingCommitsCanceled += (_, _) => events.Add("PendingCanceled");
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        persistence.Setup(service => service.ResetToDefaultsAsync()).Returns(async () =>
        {
            events.Add("ResetStarted");
            await gate.Task.ConfigureAwait(false);
            settings.Counter.CountOfFeedbackPoints = 0;
        });
        settingsPage.SettingsResetToDefaults += (_, _) => events.Add("ResetCompleted");

        var resetTask = settingsPage.ResetToDefaultsCommand.ExecuteAsync(null);
        Assert.That(events, Is.EqualTo(ExpectedResetStartEvents));

        gate.SetResult();
        await resetTask.ConfigureAwait(false);

        Assert.That(events, Is.EqualTo(ExpectedResetCompleteEvents));
    }

    [Test]
    public static async Task Session_ResetToDefaultsAsync_InvalidatesActuallyQueuedCommitDuringAwait()
    {
        var (settingsPage, settings, persistence) = CreateSettingsPage(initialCount: 8);
        var session = settingsPage.FeedbackPointsEditor.CreateDraftSession();
        session.Attach();

        var acceptedDraft = session.OnTextChanging("12", isFocused: true);
        session.BeginValueChanged(12, "12", out var queuedGeneration, out _);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(acceptedDraft, Is.True);
            Assert.That(queuedGeneration, Is.Not.Null);
        }

        persistence.Invocations.Clear();
        var resetGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        persistence.Setup(service => service.ResetToDefaultsAsync()).Returns(async () =>
        {
            settings.Counter.CountOfFeedbackPoints = 0;
            await resetGate.Task.ConfigureAwait(false);
        });

        var resetTask = settingsPage.ResetToDefaultsCommand.ExecuteAsync(null);
        // Simulate pre-reset queued callback, late native ValueChanged(12), and focus-loss confirmation during await.
        session.CompleteSettledValue(queuedGeneration!.Value, 12, out var requeueGeneration, out var shouldSyncDisplay);
        session.BeginValueChanged(12, "12", out var lateValueChangedGen, out var shouldSyncOnLateValueChanged);
        session.ConfirmUserInput("12", out var shouldSyncAfterConfirmDuringReset);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(requeueGeneration, Is.Null);
            Assert.That(shouldSyncDisplay, Is.False);
            Assert.That(lateValueChangedGen, Is.Null);
            Assert.That(shouldSyncOnLateValueChanged, Is.True);
            Assert.That(shouldSyncAfterConfirmDuringReset, Is.True);
            Assert.That(settings.Counter.CountOfFeedbackPoints, Is.Zero);
        }

        resetGate.SetResult();
        await resetTask.ConfigureAwait(false);
        var countImmediatelyAfterReset = settingsPage.CountOfFeedbackPoints;
        persistence.Verify(service => service.SaveSettingsAsync(It.IsAny<UiSettings>()), Times.Never);

        // Now start a new post-reset edit & queue it; a stray already-canceled pre-reset callback arriving late must NOT cancel the new post-reset commit.
        var postResetTyping = session.OnTextChanging("9", isFocused: true);
        session.BeginValueChanged(9, "9", out var postResetGeneration, out _);
        session.CompleteSettledValue(queuedGeneration.Value, 12, out _, out _);
        session.CompleteSettledValue(postResetGeneration!.Value, 9, out var postResetRequeue, out _);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(countImmediatelyAfterReset, Is.Zero);
            Assert.That(postResetTyping, Is.True);
            Assert.That(postResetGeneration, Is.Not.Null);
            Assert.That(postResetRequeue, Is.Null);
            Assert.That(settingsPage.CountOfFeedbackPoints, Is.EqualTo(9));
        }
        session.Detach();
    }

    [Test]
    public static void Session_TypingThenStepUp_CoalescesIntermediateValueChanged()
    {
        var (settingsPage, settings, _) = CreateSettingsPage(initialCount: 10);
        var committedCounts = new List<int>();
        settingsPage.FeedbackPointCountChanged += (_, _) => committedCounts.Add(settings.Counter.CountOfFeedbackPoints);
        var session = settingsPage.FeedbackPointsEditor.CreateDraftSession();
        session.Attach();

        var initialDraftChanged = session.OnTextChanging("6", isFocused: true);
        session.BeginValueChanged(6, "6", out var firstGeneration, out _);
        session.BeginValueChanged(7, "6", out var secondGeneration, out _);
        // Synchronous NumberBox text update right after RaiseValueChanged(7) must be absorbed without breaking coalescing.
        var winUiSyncChanged = session.OnTextChanging("7", isFocused: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(initialDraftChanged, Is.True);
            Assert.That(winUiSyncChanged, Is.False);
            Assert.That(firstGeneration, Is.Not.Null);
            Assert.That(secondGeneration, Is.Null);
        }

        session.CompleteSettledValue(firstGeneration!.Value, 7, out var requeueGeneration, out _);
        Assert.That(requeueGeneration, Is.Not.Null);
        session.CompleteSettledValue(requeueGeneration!.Value, 7, out var finalRequeue, out var shouldSyncDisplay);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(finalRequeue, Is.Null);
            Assert.That(shouldSyncDisplay, Is.False);
            Assert.That(settings.Counter.CountOfFeedbackPoints, Is.EqualTo(7));
            Assert.That(committedCounts, Is.EqualTo(ExpectedCoalescedCounts));
        }
        session.Detach();
    }

    [Test]
    public static void Session_NewerRawTypingAfterValueChanged_AbortsStaleCommitAndCommitsNewerInputOnConfirm()
    {
        var (settingsPage, settings, _) = CreateSettingsPage(initialCount: 10);
        var session = settingsPage.FeedbackPointsEditor.CreateDraftSession();
        session.Attach();

        session.BeginValueChanged(11, "10", out var queuedGeneration, out _);
        var winUiSyncChanged = session.OnTextChanging("11", isFocused: true);

        // User types "25" before the queued callback runs.
        var newerDraftChanged = session.OnTextChanging("25", isFocused: true);

        session.CompleteSettledValue(queuedGeneration!.Value, 11, out var requeueGeneration, out var shouldSyncAfterStale);
        var countAfterStaleCallback = settings.Counter.CountOfFeedbackPoints;
        session.ConfirmUserInput("25", out var shouldSyncAfterConfirm);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(queuedGeneration, Is.Not.Null);
            Assert.That(winUiSyncChanged, Is.False);
            Assert.That(newerDraftChanged, Is.True);
            Assert.That(requeueGeneration, Is.Null);
            Assert.That(shouldSyncAfterStale, Is.False);
            Assert.That(countAfterStaleCallback, Is.EqualTo(10));
            Assert.That(shouldSyncAfterConfirm, Is.False);
            Assert.That(settings.Counter.CountOfFeedbackPoints, Is.EqualTo(25));
        }
        session.Detach();
    }

    [Test]
    public static void Session_LocalizedDigits_SupportsStepAndAstralDigitsWithoutHardcodedTables()
    {
        var (settingsPage, settings, _) = CreateSettingsPage(initialCount: 10);
        var session = settingsPage.FeedbackPointsEditor.CreateDraftSession(
            formatValue: value => ((int)value).ToString(CultureInfo.InvariantCulture).Replace('0', '\u0660').Replace('1', '\u0661'),
            parseLocalizedCount: text => FeedbackPointsEditorViewModel.TryParseUnicodeDecimalDigits(text, out var parsed)
                ? parsed
                : null);
        session.Attach();

        session.BeginValueChanged(11, "\u0661\u0660", out var queuedGeneration, out _);
        var winUiSyncChanged = session.OnTextChanging("\u0661\u0661", isFocused: true);
        session.CompleteSettledValue(queuedGeneration!.Value, 11, out _, out _);
        var afterStepCount = settings.Counter.CountOfFeedbackPoints;

        settingsPage.CountOfFeedbackPoints = 3;
        var arabicUserDraftChanged = session.OnTextChanging("\u0661\u0661", isFocused: true);
        session.ConfirmUserInput("\u0661\u0661", out _);
        var afterArabicUserInputCount = settings.Counter.CountOfFeedbackPoints;

        var astralDraftChanged = session.OnTextChanging("\U000104A6", isFocused: true);
        session.ConfirmUserInput("\U000104A6", out _);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(queuedGeneration, Is.Not.Null);
            Assert.That(winUiSyncChanged, Is.False);
            Assert.That(afterStepCount, Is.EqualTo(11));
            Assert.That(arabicUserDraftChanged, Is.True);
            Assert.That(afterArabicUserInputCount, Is.EqualTo(11));
            Assert.That(astralDraftChanged, Is.True);
            Assert.That(settings.Counter.CountOfFeedbackPoints, Is.EqualTo(6));
        }
        session.Detach();
    }

    [TestCase("-0", TestName = "{m}(negative zero)")]
    [TestCase("+6", TestName = "{m}(leading plus)")]
    [TestCase("6.0000000000000001", TestName = "{m}(near-integer fractional)")]
    public static void Session_SignedAndFractionalDrafts_AreRejectedThroughSessionSubmitAndConfirm(string invalidText)
    {
        var (settingsPage, settings, persistence) = CreateSettingsPage(initialCount: 5);
        var session = settingsPage.FeedbackPointsEditor.CreateDraftSession(
            parseLocalizedCount: text => FeedbackPointsEditorViewModel.TryParseUnicodeDecimalDigits(text, out var parsed)
                ? parsed
                : null);
        session.Attach();
        persistence.Invocations.Clear();

        var draftChanged = session.OnTextChanging(invalidText, isFocused: true);
        var intercepted = session.TryInterceptInvalidSubmit(invalidText, out var syncOnIntercept);
        var errorAfterIntercept = settingsPage.FeedbackPointsEditor.HasError;
        session.OnDisplaySynced();
        session.ConfirmUserInput("5", out var syncAfterDisplaySync);

        // Also test direct LostFocus/ConfirmUserInput without prior PreviewKeyDown interception.
        var directDraftChanged = session.OnTextChanging(invalidText, isFocused: true);
        session.ConfirmUserInput(invalidText, out var syncOnDirectConfirm);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(draftChanged, Is.True);
            Assert.That(intercepted, Is.True);
            Assert.That(syncOnIntercept, Is.True);
            Assert.That(errorAfterIntercept, Is.True);
            Assert.That(syncAfterDisplaySync, Is.False);
            Assert.That(directDraftChanged, Is.True);
            Assert.That(syncOnDirectConfirm, Is.True);
            Assert.That(settingsPage.FeedbackPointsEditor.HasError, Is.True);
            Assert.That(settings.Counter.CountOfFeedbackPoints, Is.EqualTo(5));
        }
        persistence.Verify(service => service.SaveSettingsAsync(It.IsAny<UiSettings>()), Times.Never);
        session.Detach();
    }

    [TestCase("2048", false, true, 1, 2048, true, TestName = "{m}(typed max step up commits max)")]
    [TestCase("0", true, false, 1, 0, true, TestName = "{m}(typed zero step down commits zero)")]
    public static void Session_BoundaryStep_CommitsTypedBoundaryDraftBeforeConsumingStep(
        string typedText,
        bool stepDown,
        bool stepUp,
        double stepSize,
        int expectedSaved,
        bool expectedSync)
    {
        var (settingsPage, settings, _) = CreateSettingsPage(initialCount: 12);
        var session = settingsPage.FeedbackPointsEditor.CreateDraftSession();
        session.Attach();

        Assert.That(session.OnTextChanging(typedText, isFocused: true), Is.True);
        var handled = session.TryHandleStepBoundary(stepDown, stepUp, stepSize, typedText, out var shouldSyncDisplay);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(handled, Is.True);
            Assert.That(shouldSyncDisplay, Is.EqualTo(expectedSync));
            Assert.That(settings.Counter.CountOfFeedbackPoints, Is.EqualTo(expectedSaved));
        }
        session.Detach();
    }

    [Test]
    public static void Session_UntouchedLegacyCountAboveMax_IsNotOverwrittenOnStepUpOrConfirm()
    {
        var (settingsPage, settings, _) = CreateSettingsPage(initialCount: 5000);
        var session = settingsPage.FeedbackPointsEditor.CreateDraftSession();
        session.Attach();

        var handled = session.TryHandleStepBoundary(stepDown: false, stepUp: true, stepSize: 1, "5000", out var shouldSyncStep);
        session.ConfirmUserInput("5000", out var shouldSyncConfirm);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(handled, Is.True);
            Assert.That(shouldSyncStep, Is.False);
            Assert.That(shouldSyncConfirm, Is.False);
            Assert.That(settings.Counter.CountOfFeedbackPoints, Is.EqualTo(5000));
            Assert.That(settingsPage.FeedbackPointsEditor.HasError, Is.False);
        }
        session.Detach();
    }

    [Test]
    public static void Session_InvalidSubmitPreview_RejectsNearIntegerFractionalDraft()
    {
        var (settingsPage, settings, _) = CreateSettingsPage(initialCount: 5);
        var session = settingsPage.FeedbackPointsEditor.CreateDraftSession();
        session.Attach();

        Assert.That(session.OnTextChanging("6.0000000000000001", isFocused: true), Is.True);
        var intercepted = session.TryInterceptInvalidSubmit("6.0000000000000001", out var shouldSyncDisplay);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(intercepted, Is.True);
            Assert.That(shouldSyncDisplay, Is.True);
            Assert.That(settingsPage.FeedbackPointsEditor.HasError, Is.True);
            Assert.That(settings.Counter.CountOfFeedbackPoints, Is.EqualTo(5));
        }
        session.Detach();
    }

    private static (SettingsPageViewModel SettingsPage, UiSettings Settings, Mock<ISettingsService> Persistence) CreateSettingsPage(int initialCount)
    {
        var settings = new UiSettings();
        settings.Counter.CountOfFeedbackPoints = initialCount;
        var persistence = new Mock<ISettingsService>();
        persistence.Setup(service => service.GetSettings()).Returns(settings);
        persistence.Setup(service => service.SaveSettingsAsync(settings)).Returns(Task.CompletedTask);
        var settingsPage = new SettingsPageViewModel(
            settings,
            persistence.Object,
            TestLayouts.Create(persistence.Object),
            ImmediateUiDispatcher.Instance,
            NullLogger<SettingsPageViewModel>.Instance,
            TestSettingsPages.NoFeatureToggles(),
            new NullSpeechOutput());
        return (settingsPage, settings, persistence);
    }
}
