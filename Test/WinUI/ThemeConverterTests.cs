// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

#if WINDOWS

namespace Moba.Test.WinUI;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.UI.Xaml.Controls;
using Moba.SharedUI.Appearance;
using Moba.SharedUI.Configuration;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.SharedUI.Interface;
using Moba.Speech.Base;
using Moba.MOBAflow.Converter;
using Moba.MOBAflow.View;
using Moba.Test.Helpers;
using Moq;
using Windows.Globalization.NumberFormatting;

[TestFixture]
internal sealed class ThemeConverterTests
{
    [TestCase("Background", true, "AccentFillColorDefaultBrush")]
    [TestCase("Background", false, "CardBackgroundFillColorDefaultBrush")]
    [TestCase("Border", true, "AccentFillColorDefaultBrush")]
    [TestCase("Border", false, "CardStrokeColorDefaultBrush")]
    [TestCase("Foreground", true, "TextOnAccentFillColorPrimaryBrush")]
    [TestCase("Foreground", false, "TextFillColorPrimaryBrush")]
    public void ResolveResourceKey_MapsRoleAndSelection(string role, bool isSelected, string expectedKey)
    {
        Assert.That(BoolToPickerStateBrushConverter.ResolveResourceKey(role, isSelected), Is.EqualTo(expectedKey));
    }

    [TestCase(true, "AccentFillColorDefaultBrush")]
    [TestCase(false, "TextFillColorSecondaryBrush")]
    public void BoolToAccentBrushConverter_ResolveResourceKey_MapsBoolean(
        bool isTrue,
        string expectedKey)
    {
        Assert.That(BoolToAccentBrushConverter.ResolveResourceKey(isTrue), Is.EqualTo(expectedKey));
    }

    [TestCase("Background", OperatingStateKind.Recovering, "MobaOperatingStateRecoveringBadgeBackgroundBrush")]
    [TestCase("Border", OperatingStateKind.Recovering, "MobaOperatingStateRecoveringBadgeBorderBrush")]
    [TestCase("Foreground", OperatingStateKind.Recovering, "MobaOperatingStateRecoveringBadgeForegroundBrush")]
    [TestCase("Background", OperatingStateKind.Normal, "MobaOperatingStateNormalBadgeBackgroundBrush")]
    [TestCase("Border", OperatingStateKind.Normal, "MobaOperatingStateNormalBadgeBorderBrush")]
    [TestCase("Foreground", OperatingStateKind.Normal, "MobaOperatingStateNormalBadgeForegroundBrush")]
    [TestCase("Background", OperatingStateKind.Degraded, "MobaOperatingStateDegradedBadgeBackgroundBrush")]
    [TestCase("Border", OperatingStateKind.Degraded, "MobaOperatingStateDegradedBadgeBorderBrush")]
    [TestCase("Foreground", OperatingStateKind.Degraded, "MobaOperatingStateDegradedBadgeForegroundBrush")]
    [TestCase("Background", OperatingStateKind.FailSafe, "MobaOperatingStateFailSafeBadgeBackgroundBrush")]
    [TestCase("Border", OperatingStateKind.FailSafe, "MobaOperatingStateFailSafeBadgeBorderBrush")]
    [TestCase("Foreground", OperatingStateKind.FailSafe, "MobaOperatingStateFailSafeBadgeForegroundBrush")]
    public void OperatingStateToBrushConverter_ResolveResourceKey_MapsRoleAndState(
        string role,
        OperatingStateKind state,
        string expectedKey)
    {
        Assert.That(OperatingStateToBrushConverter.ResolveResourceKey(role, state), Is.EqualTo(expectedKey));
    }

    [TestCase("Background", TrackPowerStateKind.Unknown, "SystemFillColorNeutralBackgroundBrush", TestName = "{m}(Background, Unknown)")]
    [TestCase("Border", TrackPowerStateKind.Unknown, "ControlStrokeColorDefaultBrush", TestName = "{m}(Border, Unknown)")]
    [TestCase("Foreground", TrackPowerStateKind.Unknown, "TextFillColorSecondaryBrush", TestName = "{m}(Foreground, Unknown)")]
    [TestCase("Background", TrackPowerStateKind.Off, "SystemFillColorNeutralBackgroundBrush", TestName = "{m}(Background, Off)")]
    [TestCase("Border", TrackPowerStateKind.Off, "ControlStrokeColorDefaultBrush", TestName = "{m}(Border, Off)")]
    [TestCase("Foreground", TrackPowerStateKind.Off, "TextFillColorSecondaryBrush", TestName = "{m}(Foreground, Off)")]
    [TestCase("Background", TrackPowerStateKind.On, "SystemFillColorSuccessBackgroundBrush", TestName = "{m}(Background, On)")]
    [TestCase("Border", TrackPowerStateKind.On, "ControlStrokeColorDefaultBrush", TestName = "{m}(Border, On)")]
    [TestCase("Foreground", TrackPowerStateKind.On, "SystemFillColorSuccessBrush", TestName = "{m}(Foreground, On)")]
    [TestCase("Background", TrackPowerStateKind.ShortCircuit, "SystemFillColorCriticalBackgroundBrush", TestName = "{m}(Background, ShortCircuit)")]
    [TestCase("Border", TrackPowerStateKind.ShortCircuit, "SystemFillColorCriticalBrush", TestName = "{m}(Border, ShortCircuit)")]
    [TestCase("Foreground", TrackPowerStateKind.ShortCircuit, "SystemFillColorCriticalBrush", TestName = "{m}(Foreground, ShortCircuit)")]
    public void TrackPowerToBrushConverter_ResolveResourceKey_MapsRoleAndState(
        string role,
        TrackPowerStateKind state,
        string expectedKey)
    {
        Assert.That(TrackPowerToBrushConverter.ResolveResourceKey(role, state), Is.EqualTo(expectedKey));
    }

    [TestCase(OperatingStateKind.FailSafe, InfoBarSeverity.Error)]
    [TestCase(OperatingStateKind.Degraded, InfoBarSeverity.Warning)]
    [TestCase(OperatingStateKind.Normal, InfoBarSeverity.Success)]
    [TestCase(OperatingStateKind.Recovering, InfoBarSeverity.Informational)]
    public void OperatingStateToInfoBarSeverityConverter_Convert_MapsOperatingState(
        OperatingStateKind state,
        InfoBarSeverity expectedSeverity)
    {
        var converter = new OperatingStateToInfoBarSeverityConverter();
        Assert.That(converter.Convert(state, typeof(InfoBarSeverity), string.Empty, string.Empty), Is.EqualTo(expectedSeverity));
    }

    [Test]
    public void OperatingStateToInfoBarSeverityConverter_Convert_WithUnknownInput_FallsBackToInformational()
    {
        var converter = new OperatingStateToInfoBarSeverityConverter();
        Assert.That(converter.Convert("unknown", typeof(InfoBarSeverity), string.Empty, string.Empty),
            Is.EqualTo(InfoBarSeverity.Informational));
    }

    [Test]
    public void GetAppearanceTheme_WithNullElement_UsesApplicationThemeFallback()
    {
        var theme = BoolToBacklightBrushConverter.GetAppearanceTheme(null);

        Assert.That(theme, Is.AnyOf(
            FunctionBacklightColor.AppearanceTheme.Light,
            FunctionBacklightColor.AppearanceTheme.Dark));
    }

    [Test]
    public void FunctionBacklightColor_OffState_LightTheme_UsesDarkText()
    {
        var appearance = FunctionBacklightColor.Resolve(false, "#808080", FunctionBacklightColor.AppearanceTheme.Light);

        Assert.That(appearance.PrimaryTextArgb, Is.EqualTo(0xFF212121u));
    }

    [Test]
    public void FunctionBacklightColor_OffState_DarkTheme_UsesLightText()
    {
        var appearance = FunctionBacklightColor.Resolve(false, "#808080", FunctionBacklightColor.AppearanceTheme.Dark);

        Assert.That(appearance.PrimaryTextArgb, Is.EqualTo(0xFFFFFFFFu));
    }

    private static readonly string[] ArabicSaudiLanguages = ["ar-SA"];

    [Test]
    public void FeedbackPointsNumberBoxSync_WithRealWinRtDecimalFormatter_HandlesLocalizedStepAndRejectsSignedOrFractional()
    {
        var settings = new UiSettings();
        settings.Counter.CountOfFeedbackPoints = 10;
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

        var formatter = new DecimalFormatter(ArabicSaudiLanguages, "ZZ") { FractionDigits = 0 };
        var session = settingsPage.FeedbackPointsEditor.CreateDraftSession(
            value => FeedbackPointsNumberBoxSync.FormatNumberBoxValue(value, formatter),
            text => FeedbackPointsNumberBoxSync.ParseLocalizedNumberBoxInt(text, formatter));
        session.Attach();

        var initialFormatted = FeedbackPointsNumberBoxSync.FormatNumberBoxValue(10, formatter);
        var steppedFormatted = FeedbackPointsNumberBoxSync.FormatNumberBoxValue(11, formatter);
        session.BeginValueChanged(11, initialFormatted, out var queuedGeneration, out _);
        var syncIgnored = session.OnTextChanging(steppedFormatted, isFocused: true);
        session.CompleteSettledValue(queuedGeneration!.Value, 11, out _, out _);
        var countAfterStep = settings.Counter.CountOfFeedbackPoints;

        // Also confirm explicit Arabic-Indic digits typed directly by user via WinRT DecimalFormatter.ParseInt.
        settingsPage.CountOfFeedbackPoints = 3;
        var arabicUserDraftChanged = session.OnTextChanging("\u0661\u0661", isFocused: true);
        session.ConfirmUserInput("\u0661\u0661", out _);
        var countAfterArabicUserInput = settings.Counter.CountOfFeedbackPoints;

        var osmanyaChanged = session.OnTextChanging("\U000104A6", isFocused: true);
        session.ConfirmUserInput("\U000104A6", out _);
        var countAfterOsmanya = settings.Counter.CountOfFeedbackPoints;

        var minusZeroChanged = session.OnTextChanging("-0", isFocused: true);
        var minusZeroIntercepted = session.TryInterceptInvalidSubmit("-0", out var minusZeroSync);
        var minusZeroError = settingsPage.FeedbackPointsEditor.HasError;
        var minusZeroSaved = settings.Counter.CountOfFeedbackPoints;
        settingsPage.FeedbackPointsEditor.ResetDraft();
        session.OnDisplaySynced();
        var errorClearedBeforePlusSix = !settingsPage.FeedbackPointsEditor.HasError;

        var plusSixChanged = session.OnTextChanging("+6", isFocused: true);
        session.ConfirmUserInput("+6", out var plusSixSync);
        var plusSixError = settingsPage.FeedbackPointsEditor.HasError;
        var plusSixSaved = settings.Counter.CountOfFeedbackPoints;
        settingsPage.FeedbackPointsEditor.ResetDraft();
        session.OnDisplaySynced();
        var errorClearedBeforeFractional = !settingsPage.FeedbackPointsEditor.HasError;

        var fractionalChanged = session.OnTextChanging("6.0000000000000001", isFocused: true);
        session.ConfirmUserInput("6.0000000000000001", out var fractionalSync);
        var fractionalError = settingsPage.FeedbackPointsEditor.HasError;
        var fractionalSaved = settings.Counter.CountOfFeedbackPoints;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(initialFormatted, Is.EqualTo("\u0661\u0660"));
            Assert.That(steppedFormatted, Is.EqualTo("\u0661\u0661"));
            Assert.That(queuedGeneration, Is.Not.Null);
            Assert.That(syncIgnored, Is.False);
            Assert.That(countAfterStep, Is.EqualTo(11));
            Assert.That(arabicUserDraftChanged, Is.True);
            Assert.That(countAfterArabicUserInput, Is.EqualTo(11));
            Assert.That(osmanyaChanged, Is.True);
            Assert.That(countAfterOsmanya, Is.EqualTo(6));
            Assert.That(minusZeroChanged, Is.True);
            Assert.That(minusZeroIntercepted, Is.True);
            Assert.That(minusZeroSync, Is.True);
            Assert.That(minusZeroError, Is.True);
            Assert.That(minusZeroSaved, Is.EqualTo(6));
            Assert.That(errorClearedBeforePlusSix, Is.True);
            Assert.That(plusSixChanged, Is.True);
            Assert.That(plusSixSync, Is.True);
            Assert.That(plusSixError, Is.True);
            Assert.That(plusSixSaved, Is.EqualTo(6));
            Assert.That(errorClearedBeforeFractional, Is.True);
            Assert.That(fractionalChanged, Is.True);
            Assert.That(fractionalSync, Is.True);
            Assert.That(fractionalError, Is.True);
            Assert.That(fractionalSaved, Is.EqualTo(6));
        }
        session.Detach();
    }
}

#endif
