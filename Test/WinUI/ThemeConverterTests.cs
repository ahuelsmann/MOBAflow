// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

#if WINDOWS

namespace Moba.Test.WinUI;

using Microsoft.UI.Xaml.Controls;
using Moba.SharedUI.Appearance;
using Moba.SharedUI.Desktop.ViewModel;
using Moba.MOBAflow.Converter;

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
}

#endif
