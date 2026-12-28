// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
#if WINDOWS
namespace Moba.Test.WinUI;

using System.Globalization;
using System.Xml.Linq;
using Moba.MOBAflow.Service;

/// <summary>
/// The navigation item name is what Narrator speaks; WinUI items cannot be created without a XAML runtime,
/// so these tests cover the name composition, badge style resolution, XAML ThemeResource bindings,
/// and WCAG AA contrast ratios used by <see cref="NavigationItemFactory"/>.
/// </summary>
[TestFixture]
internal sealed partial class NavigationItemFactoryTests
{
    private static readonly XNamespace XamlNamespace = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const double WcagAaNormalTextContrastRatio = 4.5;

    [Test]
    public void ComposeAccessibleName_WithBadge_AppendsBadgeAfterTitle()
    {
        Assert.That(NavigationItemFactory.ComposeAccessibleName("Timetable", "Preview"), Is.EqualTo("Timetable, Preview"));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  ")]
    public void ComposeAccessibleName_WithoutBadge_IsTitle(string? badgeLabel)
    {
        Assert.That(NavigationItemFactory.ComposeAccessibleName("Train Control", badgeLabel), Is.EqualTo("Train Control"));
    }

    [TestCase("Preview")]
    [TestCase("preview")]
    [TestCase("PREVIEW")]
    public void ResolveBadgeStyleKeys_PreviewLabel_ReturnsPreviewStyles(string label)
    {
        var (borderStyleKey, textStyleKey) = NavigationItemFactory.ResolveBadgeStyleKeys(label);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(borderStyleKey, Is.EqualTo(NavigationItemFactory.PreviewBadgeBorderStyleKey));
            Assert.That(textStyleKey, Is.EqualTo(NavigationItemFactory.PreviewBadgeTextStyleKey));
        }
    }

    [TestCase("Beta")]
    [TestCase("Alpha")]
    [TestCase("Experimental")]
    public void ResolveBadgeStyleKeys_NonPreviewLabel_ReturnsCautionStyles(string label)
    {
        var (borderStyleKey, textStyleKey) = NavigationItemFactory.ResolveBadgeStyleKeys(label);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(borderStyleKey, Is.EqualTo(NavigationItemFactory.CautionBadgeBorderStyleKey));
            Assert.That(textStyleKey, Is.EqualTo(NavigationItemFactory.CautionBadgeTextStyleKey));
        }
    }

    [Test]
    public void NavigationBadgeStyles_BindBackgroundAndForegroundViaThemeResource()
    {
        var styles = LoadControlStyles();

        var previewBorder = FindStyle(styles, NavigationItemFactory.PreviewBadgeBorderStyleKey);
        var previewText = FindStyle(styles, NavigationItemFactory.PreviewBadgeTextStyleKey);
        var cautionBorder = FindStyle(styles, NavigationItemFactory.CautionBadgeBorderStyleKey);
        var cautionText = FindStyle(styles, NavigationItemFactory.CautionBadgeTextStyleKey);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(GetSetterValue(previewBorder, "Background"), Is.EqualTo("{ThemeResource AccentFillColorDefaultBrush}"));
            Assert.That(GetSetterValue(previewText, "Foreground"), Is.EqualTo("{ThemeResource TextOnAccentFillColorPrimaryBrush}"));
            Assert.That(GetSetterValue(previewText, "Opacity"), Is.Null);

            Assert.That(GetSetterValue(cautionBorder, "Background"), Is.EqualTo("{ThemeResource SystemFillColorCautionBackgroundBrush}"));
            Assert.That(GetSetterValue(cautionText, "Foreground"), Is.EqualTo("{ThemeResource SystemFillColorCautionBrush}"));
            Assert.That(GetSetterValue(cautionText, "Opacity"), Is.Null);
        }
    }

    [Test]
    public void NavigationItemFactory_DoesNotResolveBadgeBrushesStaticallyInCode()
    {
        var factoryPath = Path.Combine(FindRepositoryRoot(), "MOBAflow", "Service", "NavigationItemFactory.cs");
        var source = File.ReadAllText(factoryPath);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(source, Does.Not.Contain("ThemeResourceResolver"));
            Assert.That(source, Does.Not.Contain("TextFillColorInverseBrush"));
        }
    }

    // Official WinUI 3 Fluent Design 2 Light & Dark brush values:
    // - Preview badge: AccentFillColorDefaultBrush (SystemAccentColorDark1 #005FB8 in Light, SystemAccentColorLight2 #60CDFF in Dark)
    //                  + TextOnAccentFillColorPrimaryBrush (#FFFFFF in Light, #000000 in Dark)
    // - Caution badge: SystemFillColorCautionBackgroundBrush (#FFF4CE in Light, #433519 in Dark)
    //                  + SystemFillColorCautionBrush (#9D5D00 in Light, #FCE100 in Dark) at full opacity (1.0)
    [TestCase("Preview-Light", "#FFFFFF", "#005FB8")]
    [TestCase("Preview-Dark", "#000000", "#60CDFF")]
    [TestCase("Caution-Light", "#9D5D00", "#FFF4CE")]
    [TestCase("Caution-Dark", "#FCE100", "#433519")]
    public void NavigationBadgePalettes_MeetWcagAaContrastInLightAndDarkThemes(
        string paletteName,
        string foregroundHex,
        string backgroundHex)
    {
        var contrastRatio = ComputeContrastRatio(foregroundHex, backgroundHex);

        Assert.That(
            contrastRatio,
            Is.GreaterThanOrEqualTo(WcagAaNormalTextContrastRatio),
            $"{paletteName} ({foregroundHex} on {backgroundHex}) must meet WCAG AA 4.5:1 contrast.");
    }

    private static XDocument LoadControlStyles() =>
        XDocument.Load(Path.Combine(FindRepositoryRoot(), "MOBAflow", "Resources", "ControlStyles.xaml"));

    private static XElement FindStyle(XDocument document, string key) =>
        document.Descendants()
            .Single(element => element.Name.LocalName == "Style"
                && string.Equals((string?)element.Attribute(XamlNamespace + "Key"), key, StringComparison.Ordinal));

    private static string? GetSetterValue(XElement style, string propertyName) =>
        style.Elements()
            .FirstOrDefault(element => element.Name.LocalName == "Setter"
                && string.Equals((string?)element.Attribute("Property"), propertyName, StringComparison.Ordinal))
            ?.Attribute("Value")
            ?.Value;

    private static double ComputeContrastRatio(string foregroundHex, string backgroundHex)
    {
        var l1 = RelativeLuminance(foregroundHex);
        var l2 = RelativeLuminance(backgroundHex);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static double RelativeLuminance(string hex)
    {
        var trimmed = hex.TrimStart('#');
        var r = LinearizeChannel(int.Parse(trimmed.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0);
        var g = LinearizeChannel(int.Parse(trimmed.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0);
        var b = LinearizeChannel(int.Parse(trimmed.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    }

    private static double LinearizeChannel(double channel) =>
        channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Moba.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Moba.slnx was not found above the test directory.");
    }
}
#endif
