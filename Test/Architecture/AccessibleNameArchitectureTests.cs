// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Architecture;

using System.Xml;
using System.Xml.Linq;

/// <summary>
/// Narrator reads a button by its accessible name; a tooltip is not one. Every desktop button needs visible text,
/// a <c>Label</c> or an explicit <c>AutomationProperties.Name</c>. A <c>ToggleSwitch</c> needs a <c>Header</c>, on/off
/// text or an explicit name; a text block placed next to it is not its name.
/// </summary>
[TestFixture]
internal sealed class AccessibleNameArchitectureTests
{
    private static readonly HashSet<string> ButtonElements =
    [
        "Button", "AppBarButton", "AppBarToggleButton", "DropDownButton", "HyperlinkButton", "RepeatButton",
        "SplitButton", "ToggleButton", "ToggleSplitButton",
        // The app's own button types.
        "SelectionToggleButton"
    ];

    private static readonly HashSet<string> IconElements =
        ["SymbolIcon", "FontIcon", "PathIcon", "BitmapIcon", "ImageIcon", "AnimatedIcon", "Image"];

    [Test]
    public void DesktopButtons_HaveAnAccessibleName()
    {
        var unnamed = ScanDesktopXaml(FindUnnamedButtons, CountButtonCandidates, "button or ToggleSwitch");

        Assert.That(unnamed, Is.Empty,
            "Add AutomationProperties.Name (the tooltip text is a good start) to these icon-only buttons.");
    }

    [TestCase("""<Button><FontIcon Glyph="&#xE710;" /></Button>""", true)]
    [TestCase("""<Button ToolTipService.ToolTip="Add"><FontIcon Glyph="&#xE710;" /></Button>""", true)]
    [TestCase("""<Button AutomationProperties.Name="Add"><FontIcon Glyph="&#xE710;" /></Button>""", false)]
    [TestCase("""<Button Content="Add" />""", false)]
    [TestCase("""<AppBarButton Label="Add" />""", false)]
    [TestCase("""<Button><StackPanel><FontIcon Glyph="&#xE710;" /><TextBlock Text="Add" /></StackPanel></Button>""", false)]
    [TestCase("""<DropDownButton><DropDownButton.Content><TextBlock Text="Export" /></DropDownButton.Content></DropDownButton>""", false)]
    [TestCase("""<Button><Button.Flyout><Flyout><TextBlock Text="Details" /></Flyout></Button.Flyout><FontIcon Glyph="&#xE710;" /></Button>""", true)]
    [TestCase("""<Button><Grid><SymbolIcon Symbol="Add" /><ToolTipService.ToolTip><TextBlock Text="Add" /></ToolTipService.ToolTip></Grid></Button>""", true)]
    [TestCase("""<ToggleSwitch />""", true)]
    [TestCase("""<ToggleSwitch xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" OnContent="{x:Null}" OffContent="{x:Null}" />""", true)]
    [TestCase("""<ToggleSwitch ToolTipService.ToolTip="Track power" />""", true)]
    [TestCase("""<ToggleSwitch Header="Track power" />""", false)]
    [TestCase("""<ToggleSwitch OnContent="Forward" OffContent="Backward" />""", false)]
    [TestCase("""<ToggleSwitch AutomationProperties.Name="Track power" />""", false)]
    public void FindUnnamedButtons_ReportsOnlyButtonsWithoutAName(string button, bool reported)
    {
        var xaml = $"""
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            {button}
            </UserControl>
            """;

        Assert.That(FindUnnamedButtons(xaml), reported ? Has.Count.EqualTo(1) : Is.Empty);
    }

    [Test]
    public void TrackPlanPageButtons_HaveWinUiCompatibleAccessibleNames()
    {
        var root = FindRepositoryRoot();
        var trackPlanPath = Path.Combine(root, "MOBAflow", "View", "TrackPlanPage.xaml");
        var xaml = File.ReadAllText(trackPlanPath);
        var unnamed = FindUnnamedButtonsStrictWinUi(xaml);

        Assert.That(unnamed, Is.Empty,
            "TrackPlanPage buttons with non-string content (e.g., StackPanel/Border/FontIcon/SymbolIcon) or symbol-only text must declare explicit AutomationProperties.Name because WinUI ContentPresenter sets AccessibilityView=Raw.");

        var document = XDocument.Parse(xaml, LoadOptions.SetLineInfo);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var slidersWithoutName = document.Descendants()
            .Where(element => element.Name.LocalName == "Slider"
                && !element.Attributes().Any(attribute =>
                    attribute.Name.LocalName is "AutomationProperties.Name" or "AutomationProperties.LabeledBy"
                    || (attribute.Name.LocalName == "Header" && !string.IsNullOrWhiteSpace(attribute.Value))))
            .Select(element => ((IXmlLineInfo)element).LineNumber)
            .ToList();

        Assert.That(slidersWithoutName, Is.Empty,
            "Sliders in TrackPlanPage.xaml must expose Header or AutomationProperties.Name.");

        var elementsByXName = document.Descendants()
            .Where(element => element.Attribute(x + "Name") is not null)
            .GroupBy(element => element.Attribute(x + "Name")!.Value)
            .ToDictionary(group => group.Key, group => group.First());

        var commandBar = document.Descendants().FirstOrDefault(e => e.Name.LocalName == "CommandBar");
        Assert.That(commandBar, Is.Not.Null, "TrackPlanPage.xaml must contain a CommandBar.");
        Assert.That(commandBar!.Attribute("AutomationProperties.Name")?.Value, Is.Not.Null.And.Not.Empty);

        var overlayCanvas = elementsByXName["OverlayCanvas"];
        using (Assert.EnterMultipleScope())
        {
            foreach (var key in new[]
            {
                "ExportDropDownButton",
                "FitButton",
                "ResetZoomButton",
                "RotateLeftButton",
                "RotateRightButton",
                "ZoomOutButton",
                "ZoomInButton",
                "ZoomSlider",
                "CanvasScrollViewer"
            })
            {
                Assert.That(elementsByXName.ContainsKey(key), Is.True, $"Missing x:Name={key}");
                var name = elementsByXName[key].Attribute("AutomationProperties.Name")?.Value;
                Assert.That(string.IsNullOrWhiteSpace(name), Is.False, $"{key} must declare a non-empty AutomationProperties.Name.");
            }

            Assert.That(overlayCanvas.Name.LocalName, Is.EqualTo("AccessibleCanvas"),
                "OverlayCanvas must use AccessibleCanvas so WinUI exposes a UIA peer.");
            Assert.That(string.IsNullOrWhiteSpace(overlayCanvas.Attribute("AutomationProperties.Name")?.Value), Is.False);
            Assert.That(overlayCanvas.Attribute("IsTabStop")?.Value, Is.EqualTo("True"));
            Assert.That(overlayCanvas.Attribute("UseSystemFocusVisuals")?.Value, Is.EqualTo("True"));
        }
    }

    [Test]
    public void MainWindowButtons_HaveWinUiCompatibleAccessibleNames()
    {
        var root = FindRepositoryRoot();
        var mainWindowPath = Path.Combine(root, "MOBAflow", "View", "MainWindow.xaml");
        var xaml = File.ReadAllText(mainWindowPath);
        var unnamed = FindUnnamedButtonsStrictWinUi(xaml);

        Assert.That(unnamed, Is.Empty,
            "MainWindow buttons with non-string content (e.g., StackPanel or DropDownButton.Content) must declare explicit AutomationProperties.Name because WinUI ContentPresenter sets AccessibilityView=Raw.");

        var document = XDocument.Parse(xaml, LoadOptions.SetLineInfo);
        var errorsToggle = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "ToggleButton"
                && (e.Attribute("IsChecked")?.Value.Contains("ShowDiagnosticErrors", StringComparison.Ordinal) ?? false));
        var warningsToggle = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "ToggleButton"
                && (e.Attribute("IsChecked")?.Value.Contains("ShowDiagnosticWarnings", StringComparison.Ordinal) ?? false));
        var informationToggle = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "ToggleButton"
                && (e.Attribute("IsChecked")?.Value.Contains("ShowDiagnosticInformation", StringComparison.Ordinal) ?? false));
        var speechDropDown = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "DropDownButton"
                && e.Descendants().Any(d => d.Name.LocalName == "TextBlock"
                    && (d.Attribute("Text")?.Value.Contains("SelectedSpeechProviderName", StringComparison.Ordinal) ?? false)));

        using (Assert.EnterMultipleScope())
        {
            foreach (var (controlName, element) in new[]
            {
                ("ShowDiagnosticErrors ToggleButton", errorsToggle),
                ("ShowDiagnosticWarnings ToggleButton", warningsToggle),
                ("ShowDiagnosticInformation ToggleButton", informationToggle),
                ("SelectedSpeechProvider DropDownButton", speechDropDown)
            })
            {
                Assert.That(element, Is.Not.Null, $"Missing {controlName} in MainWindow.xaml.");
                var name = element?.Attribute("AutomationProperties.Name")?.Value;
                Assert.That(string.IsNullOrWhiteSpace(name), Is.False,
                    $"{controlName} must declare a non-empty AutomationProperties.Name.");
            }
        }
    }

    [Test]
    public void MainWindow_BindsOperatingStateBadgeInfoBarAndFailSafeRelease()
    {
        var root = FindRepositoryRoot();
        var mainWindowXaml = File.ReadAllText(Path.Combine(root, "MOBAflow", "View", "MainWindow.xaml"));
        var document = XDocument.Parse(mainWindowXaml, LoadOptions.SetLineInfo);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var badge = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "Border"
                && string.Equals(e.Attribute(x + "Name")?.Value, "OperatingStateBadge", StringComparison.Ordinal));
        var badgeIcon = badge?.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "FontIcon"
                && string.Equals(e.Attribute(x + "Name")?.Value, "OperatingStateBadgeIcon", StringComparison.Ordinal));
        var badgeText = badge?.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "TextBlock"
                && string.Equals(e.Attribute(x + "Name")?.Value, "OperatingStateBadgeText", StringComparison.Ordinal));

        var infoBar = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "InfoBar"
                && string.Equals(e.Attribute(x + "Name")?.Value, "OperatingStateInfoBar", StringComparison.Ordinal));
        var actionButton = infoBar?.Descendants().FirstOrDefault(e => e.Name.LocalName == "Button");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(badge, Is.Not.Null, "MainWindow.xaml must declare OperatingStateBadge Border.");
            Assert.That(badge?.Attribute("Background")?.Value,
                Does.Contain("ResolveOperatingStateBadgeBackground(ViewModel.OperatingState)"));
            Assert.That(badge?.Attribute("BorderBrush")?.Value,
                Does.Contain("ResolveOperatingStateBadgeBorder(ViewModel.OperatingState)"));
            Assert.That(badge?.Attribute("ToolTipService.ToolTip")?.Value,
                Does.Contain("ViewModel.OperatingStateTooltipText"));

            Assert.That(badgeIcon, Is.Not.Null, "OperatingStateBadge must contain OperatingStateBadgeIcon FontIcon.");
            Assert.That(badgeIcon?.Attribute("Glyph")?.Value, Does.Contain("ViewModel.OperatingStateIconGlyph"));
            Assert.That(badgeIcon?.Attribute("Foreground")?.Value,
                Does.Contain("ResolveOperatingStateBadgeForeground(ViewModel.OperatingState)"));
            Assert.That(badgeIcon?.Attribute("AutomationProperties.AccessibilityView")?.Value, Is.EqualTo("Raw"));

            Assert.That(badgeText, Is.Not.Null, "OperatingStateBadge must contain OperatingStateBadgeText TextBlock.");
            Assert.That(badgeText?.Attribute("Text")?.Value, Does.Contain("ViewModel.OperatingStateText"));
            Assert.That(badgeText?.Attribute("Foreground")?.Value,
                Does.Contain("ResolveOperatingStateBadgeForeground(ViewModel.OperatingState)"));
            Assert.That(badgeText?.Attribute("AutomationProperties.Name")?.Value,
                Does.Contain("ViewModel.OperatingStateAccessibleName"));
            Assert.That(badgeText?.Attribute("AutomationProperties.HelpText")?.Value,
                Does.Contain("ViewModel.OperatingStateTooltipText"));
            Assert.That(badgeText?.Attribute("AutomationProperties.LiveSetting")?.Value, Is.EqualTo("Polite"));

            Assert.That(infoBar, Is.Not.Null, "MainWindow.xaml must declare OperatingStateInfoBar.");
            Assert.That(infoBar?.Attribute("IsClosable")?.Value, Is.EqualTo("False"));
            Assert.That(infoBar?.Attribute("AutomationProperties.LiveSetting")?.Value, Is.EqualTo("Assertive"));
            Assert.That(infoBar?.Attribute("IsOpen")?.Value, Does.Contain("ViewModel.ShowOperatingStateInfoBar"));
            Assert.That(infoBar?.Attribute("Visibility")?.Value, Does.Contain("ViewModel.ShowOperatingStateInfoBar"));
            Assert.That(infoBar?.Attribute("Severity")?.Value,
                Does.Contain("ResolveOperatingStateSeverity(ViewModel.OperatingState)"));
            Assert.That(infoBar?.Attribute("Title")?.Value, Does.Contain("ViewModel.OperatingStateInfoBarTitle"));
            Assert.That(infoBar?.Attribute("Message")?.Value, Does.Contain("ViewModel.OperatingStateInfoBarMessage"));

            Assert.That(actionButton, Is.Not.Null, "OperatingStateInfoBar must declare an ActionButton.");
            Assert.That(actionButton?.Attribute("Content")?.Value, Is.EqualTo("Release Fail-Safe"));
            Assert.That(actionButton?.Attribute("AutomationProperties.Name")?.Value, Is.EqualTo("Release Fail-Safe"));
            Assert.That(actionButton?.Attribute("Command")?.Value, Does.Contain("ViewModel.AcknowledgeOperatingStateCommand"));
            Assert.That(actionButton?.Attribute("Visibility")?.Value, Does.Contain("ViewModel.IsFailSafeActive"));
        }
    }

    [Test]
    public void MainWindow_UsesFluentStatusBarPillsWithoutBitmapTrackPowerIcon()
    {
        var root = FindRepositoryRoot();
        var mainWindowXaml = File.ReadAllText(Path.Combine(root, "MOBAflow", "View", "MainWindow.xaml"));
        var document = XDocument.Parse(mainWindowXaml, LoadOptions.SetLineInfo);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var operatingBadge = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "Border"
                && string.Equals(e.Attribute(x + "Name")?.Value, "OperatingStateBadge", StringComparison.Ordinal));
        var trackPowerBadge = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "Border"
                && string.Equals(e.Attribute(x + "Name")?.Value, "TrackPowerBadge", StringComparison.Ordinal));
        var trackPowerIcon = trackPowerBadge?.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "FontIcon"
                && string.Equals(e.Attribute(x + "Name")?.Value, "TrackPowerBadgeIcon", StringComparison.Ordinal));
        var trackPowerText = trackPowerBadge?.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "TextBlock"
                && string.Equals(e.Attribute(x + "Name")?.Value, "TrackPowerBadgeText", StringComparison.Ordinal));
        var z21StatusIcon = document.Descendants()
            .FirstOrDefault(e => string.Equals(e.Attribute(x + "Name")?.Value, "Z21StatusIcon", StringComparison.Ordinal));
        var trackPowerSwitch = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "ToggleSwitch"
                && string.Equals(e.Attribute("AutomationProperties.Name")?.Value, "Track Power", StringComparison.Ordinal));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(operatingBadge?.Attribute("Style")?.Value, Is.EqualTo("{StaticResource StatusBarPillStyle}"));

            Assert.That(trackPowerBadge, Is.Not.Null, "MainWindow.xaml must declare TrackPowerBadge Border.");
            Assert.That(trackPowerBadge?.Attribute("Style")?.Value, Is.EqualTo("{StaticResource StatusBarPillStyle}"));
            Assert.That(trackPowerBadge?.Attribute("Background")?.Value,
                Does.Contain("ResolveTrackPowerBadgeBackground(ViewModel.TrackPowerState)"));
            Assert.That(trackPowerBadge?.Attribute("BorderBrush")?.Value,
                Does.Contain("ResolveTrackPowerBadgeBorder(ViewModel.TrackPowerState)"));
            Assert.That(trackPowerBadge?.Attribute("ToolTipService.ToolTip")?.Value,
                Does.Contain("ViewModel.TrackPowerTooltipText"));

            Assert.That(trackPowerIcon, Is.Not.Null, "TrackPowerBadge must contain TrackPowerBadgeIcon FontIcon.");
            Assert.That(trackPowerIcon?.Attribute("Glyph")?.Value, Does.Contain("ViewModel.TrackPowerIconGlyph"));
            Assert.That(trackPowerIcon?.Attribute("Foreground")?.Value,
                Does.Contain("ResolveTrackPowerBadgeForeground(ViewModel.TrackPowerState)"));
            Assert.That(trackPowerIcon?.Attribute("AutomationProperties.AccessibilityView")?.Value, Is.EqualTo("Raw"));

            Assert.That(trackPowerText, Is.Not.Null, "TrackPowerBadge must contain TrackPowerBadgeText TextBlock.");
            Assert.That(trackPowerText?.Attribute("Text")?.Value, Does.Contain("ViewModel.TrackPowerStatusText"));
            Assert.That(trackPowerText?.Attribute("Foreground")?.Value,
                Does.Contain("ResolveTrackPowerBadgeForeground(ViewModel.TrackPowerState)"));
            Assert.That(trackPowerText?.Attribute("AutomationProperties.Name")?.Value,
                Does.Contain("ViewModel.TrackPowerAccessibleName"));
            Assert.That(trackPowerText?.Attribute("AutomationProperties.HelpText")?.Value,
                Does.Contain("ViewModel.TrackPowerTooltipText"));
            Assert.That(trackPowerText?.Attribute("AutomationProperties.LiveSetting")?.Value, Is.EqualTo("Polite"));

            Assert.That(z21StatusIcon, Is.Not.Null, "MainWindow.xaml must declare Z21StatusIcon.");
            Assert.That(z21StatusIcon?.Name.LocalName, Is.EqualTo("FontIcon"));
            Assert.That(mainWindowXaml, Does.Not.Contain("track_power.png"));

            Assert.That(trackPowerSwitch, Is.Not.Null, "MainWindow.xaml must keep the Track Power ToggleSwitch.");
            Assert.That(trackPowerSwitch?.Attribute("IsEnabled")?.Value,
                Does.Contain("ViewModel.IsOperationalControlEnabled"));
            Assert.That(trackPowerSwitch?.Attribute("IsOn")?.Value,
                Does.Contain("ViewModel.IsTrackPowerOn"));
            Assert.That(trackPowerSwitch?.Attribute("Toggled")?.Value, Is.EqualTo("TrackPower_Toggled"));
            Assert.That(trackPowerSwitch?.Attribute("AutomationProperties.AcceleratorKey")?.Value, Is.EqualTo("Ctrl+P"));
        }
    }

    [Test]
    public void OverviewPage_ExposesCounterFeedbackPointsAndTargetLapCountWithAccessibleNames()
    {
        var root = FindRepositoryRoot();
        var overviewXaml = File.ReadAllText(Path.Combine(root, "MOBAflow", "View", "OverviewPage.xaml"));
        var document = XDocument.Parse(overviewXaml, LoadOptions.SetLineInfo);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var feedbackPointsBox = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "NumberBox"
                && string.Equals(e.Attribute(x + "Name")?.Value, "FeedbackPointsNumberBox", StringComparison.Ordinal));
        var feedbackPointsError = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "TextBlock"
                && string.Equals(e.Attribute(x + "Name")?.Value, "FeedbackPointsErrorText", StringComparison.Ordinal));
        var targetLapBox = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "NumberBox"
                && string.Equals(e.Attribute(x + "Name")?.Value, "TargetLapCountNumberBox", StringComparison.Ordinal));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(feedbackPointsBox, Is.Not.Null);
            Assert.That(feedbackPointsBox?.Attribute("Value")?.Value,
                Does.Contain("ViewModel.SettingsPage.FeedbackPointsEditor.Value").And.Contain("Mode=OneWay"));
            Assert.That(feedbackPointsBox?.Attribute("ValueChanged")?.Value,
                Is.EqualTo("FeedbackPointsNumberBox_ValueChanged"));
            Assert.That(feedbackPointsBox?.Attribute("AutomationProperties.Name")?.Value,
                Is.EqualTo("Global Number of Feedback Points"));

            Assert.That(feedbackPointsError, Is.Not.Null);
            Assert.That(feedbackPointsError?.Attribute("Text")?.Value,
                Does.Contain("ViewModel.SettingsPage.FeedbackPointsEditor.ErrorMessage"));
            Assert.That(feedbackPointsError?.Attribute("Visibility")?.Value,
                Does.Contain("ViewModel.SettingsPage.FeedbackPointsEditor.HasError"));

            Assert.That(targetLapBox, Is.Not.Null);
            Assert.That(targetLapBox?.Attribute("Value")?.Value,
                Does.Contain("Counters.GlobalTargetLapCount").And.Contain("Mode=TwoWay"));
            Assert.That(targetLapBox?.Attribute("AutomationProperties.Name")?.Value,
                Is.EqualTo("Target Lap Count"));
        }
    }

    [Test]
    public void SettingsPage_ExposesCounterFeedbackPointsWithSharedEditorBinding()
    {
        var root = FindRepositoryRoot();
        var settingsXaml = File.ReadAllText(Path.Combine(root, "MOBAflow", "View", "SettingsPage.xaml"));
        var document = XDocument.Parse(settingsXaml, LoadOptions.SetLineInfo);
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var feedbackPointsBox = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "NumberBox"
                && string.Equals(e.Attribute(x + "Name")?.Value, "FeedbackPointsNumberBox", StringComparison.Ordinal));
        var feedbackPointsError = document.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "TextBlock"
                && string.Equals(e.Attribute(x + "Name")?.Value, "FeedbackPointsErrorText", StringComparison.Ordinal));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(feedbackPointsBox, Is.Not.Null);
            Assert.That(feedbackPointsBox?.Attribute("Value")?.Value,
                Does.Contain("ViewModel.FeedbackPointsEditor.Value").And.Contain("Mode=OneWay"));
            Assert.That(feedbackPointsBox?.Attribute("ValueChanged")?.Value,
                Is.EqualTo("FeedbackPointsNumberBox_ValueChanged"));
            Assert.That(feedbackPointsBox?.Attribute("AutomationProperties.Name")?.Value,
                Is.EqualTo("Number of Feedback Points"));

            Assert.That(feedbackPointsError, Is.Not.Null);
            Assert.That(feedbackPointsError?.Attribute("Text")?.Value,
                Does.Contain("ViewModel.FeedbackPointsEditor.ErrorMessage"));
            Assert.That(feedbackPointsError?.Attribute("Visibility")?.Value,
                Does.Contain("ViewModel.FeedbackPointsEditor.HasError"));
        }
    }

    [TestCase("""<DropDownButton><DropDownButton.Content><StackPanel><SymbolIcon Symbol="OpenFile" /><TextBlock Text="Export" /></StackPanel></DropDownButton.Content></DropDownButton>""", true)]
    [TestCase("""<DropDownButton AutomationProperties.Name="Export options"><DropDownButton.Content><StackPanel><SymbolIcon Symbol="OpenFile" /><TextBlock Text="Export" /></StackPanel></DropDownButton.Content></DropDownButton>""", false)]
    [TestCase("""<Button AutomationProperties.Name="" Content="+" />""", true)]
    [TestCase("""<Button xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" AutomationProperties.Name="{x:Null}" Content="+" />""", true)]
    [TestCase("""<Button xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" Content="{x:Null}" />""", true)]
    [TestCase("""<Button Content="+" />""", true)]
    [TestCase("""<Button Content="−" />""", true)]
    [TestCase("""<Button AutomationProperties.Name="Zoom in" Content="+" />""", false)]
    [TestCase("""<Button><Border /></Button>""", true)]
    [TestCase("""<Button><FontIcon Glyph="&#xE710;" /></Button>""", true)]
    [TestCase("""<Button Content="Create Section" />""", false)]
    public void FindUnnamedButtonsStrictWinUi_ReportsNonTextualAndSymbolOnlyButtons(string button, bool reported)
    {
        var xaml = $"""
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            {button}
            </UserControl>
            """;

        Assert.That(FindUnnamedButtonsStrictWinUi(xaml), reported ? Has.Count.EqualTo(1) : Is.Empty);
    }

    [Test]
    public void DesktopIconOnlyButtons_HaveAnExplicitAccessibleName()
    {
        var unnamed = ScanDesktopXaml(FindUnnamedIconOnlyButtons, CountIconOnlyButtonCandidates, "icon-only button");

        Assert.That(unnamed, Is.Empty,
            "Icon-only buttons need a non-empty AutomationProperties.Name, AutomationProperties.LabeledBy, x:Uid or Label; "
            + "an icon, a glyph or a tooltip is not an accessible name.");
    }

    [TestCase("""<Button><SymbolIcon Symbol="Add" /></Button>""", true)]
    [TestCase("""<Button><FontIcon Glyph="&#xE710;" /></Button>""", true)]
    [TestCase("""<Button><PathIcon Data="M0,0 L1,1" /></Button>""", true)]
    [TestCase("""<Button><BitmapIcon UriSource="ms-appx:///Assets/a.png" /></Button>""", true)]
    [TestCase("""<Button><Button.Content><StackPanel><FontIcon Glyph="&#xE710;" /></StackPanel></Button.Content></Button>""", true)]
    [TestCase("""<Button Content="&#xE710;" FontFamily="{StaticResource SymbolThemeFontFamily}" />""", true)]
    [TestCase("""<Button><TextBlock FontFamily="{StaticResource SymbolThemeFontFamily}" Text="&#xE710;" /></Button>""", true)]
    [TestCase("""<Button ToolTipService.ToolTip="Add"><SymbolIcon Symbol="Add" /></Button>""", true)]
    [TestCase("""<Button AutomationProperties.Name=""><SymbolIcon Symbol="Add" /></Button>""", true)]
    [TestCase("""<Button xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" AutomationProperties.Name="{x:Null}"><SymbolIcon Symbol="Add" /></Button>""", true)]
    [TestCase("""<AppBarButton Icon="Add" />""", true)]
    [TestCase("""<AppBarButton><AppBarButton.Icon><FontIcon Glyph="&#xE710;" /></AppBarButton.Icon></AppBarButton>""", true)]
    [TestCase("""<ToggleButton><FontIcon Glyph="&#xE710;" /></ToggleButton>""", true)]
    [TestCase("""<Button><Grid><SymbolIcon Symbol="Add" /><ToolTipService.ToolTip><TextBlock Text="Add" /></ToolTipService.ToolTip></Grid></Button>""", true)]
    [TestCase("""<Button><Grid><SymbolIcon Symbol="Add" /><ToolTipService.ToolTip><ToolTip><TextBlock Text="Add" /></ToolTip></ToolTipService.ToolTip></Grid></Button>""", true)]
    [TestCase("""<Button AutomationProperties.Name="Add"><Grid><SymbolIcon Symbol="Add" /><ToolTipService.ToolTip><TextBlock Text="Add" /></ToolTipService.ToolTip></Grid></Button>""", false)]
    [TestCase("""<Button xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Uid="AddButton"><Grid><SymbolIcon Symbol="Add" /><ToolTipService.ToolTip><TextBlock Text="Add" /></ToolTipService.ToolTip></Grid></Button>""", false)]
    [TestCase("""<Button AutomationProperties.Name="Add"><SymbolIcon Symbol="Add" /></Button>""", false)]
    [TestCase("""<Button AutomationProperties.LabeledBy="{x:Bind AddLabel}"><SymbolIcon Symbol="Add" /></Button>""", false)]
    [TestCase("""<Button xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" x:Uid="AddButton"><SymbolIcon Symbol="Add" /></Button>""", false)]
    [TestCase("""<Button AutomationProperties.Name="{x:Bind AddName, Mode=OneWay}"><SymbolIcon Symbol="Add" /></Button>""", false)]
    [TestCase("""<AppBarButton Icon="Add" Label="Add" />""", false)]
    [TestCase("""<Button><StackPanel><SymbolIcon Symbol="Add" /><TextBlock Text="Add" /></StackPanel></Button>""", false)]
    [TestCase("""<Button><StackPanel><SymbolIcon Symbol="Add" /><TextBlock Text="{x:Bind Title}" /></StackPanel></Button>""", false)]
    [TestCase("""<Button Content="Add" />""", false)]
    [TestCase("""<Button Content="{x:Bind Title}" />""", false)]
    [TestCase("""<Button><Button.Flyout><Flyout><FontIcon Glyph="&#xE710;" /></Flyout></Button.Flyout><TextBlock Text="Details" /></Button>""", false)]
    public void FindUnnamedIconOnlyButtons_ReportsOnlyIconOnlyButtonsWithoutAName(string button, bool reported)
    {
        var xaml = $"""
            <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
            {button}
            </UserControl>
            """;

        Assert.That(FindUnnamedIconOnlyButtons(xaml), reported ? Has.Count.EqualTo(1) : Is.Empty);
    }

    // Scans every desktop XAML file in a stable order and fails if no file or no candidate of the guard's own kind was
    // evaluated, so the guard cannot pass vacuously.
    private static List<string> ScanDesktopXaml(
        Func<string, List<int>> findUnnamed,
        Func<string, int> countCandidates,
        string candidateKind)
    {
        var root = FindRepositoryRoot();
        var desktop = Path.Combine(root, "MOBAflow");
        var files = Directory.EnumerateFiles(desktop, "*.xaml", SearchOption.AllDirectories)
            .Where(path => !IsBuildOutput(Path.GetRelativePath(desktop, path)))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var candidateCount = 0;
        var unnamed = new List<string>();
        foreach (var path in files)
        {
            var xaml = File.ReadAllText(path);
            candidateCount += countCandidates(xaml);
            unnamed.AddRange(findUnnamed(xaml)
                .Select(line => $"{Path.GetRelativePath(root, path).Replace('\\', '/')}:{line}"));
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(files, Is.Not.Empty, "No desktop XAML files were scanned.");
            Assert.That(candidateCount, Is.GreaterThan(0), $"No {candidateKind} elements were found to check.");
        }

        return unnamed;
    }

    private static int CountButtonCandidates(string xaml) =>
        XDocument.Parse(xaml).Descendants()
            .Count(element => ButtonElements.Contains(element.Name.LocalName) || element.Name.LocalName == "ToggleSwitch");

    private static int CountIconOnlyButtonCandidates(string xaml) =>
        XDocument.Parse(xaml).Descendants()
            .Count(element => ButtonElements.Contains(element.Name.LocalName) && IsIconOnly(element));

    private static List<int> FindUnnamedIconOnlyButtons(string xaml)
    {
        var document = XDocument.Parse(xaml, LoadOptions.SetLineInfo);
        return document.Descendants()
            .Where(element => ButtonElements.Contains(element.Name.LocalName)
                && IsIconOnly(element)
                && !HasExplicitAccessibleName(element))
            .Select(element => ((IXmlLineInfo)element).LineNumber)
            .ToList();
    }

    private static bool IsIconOnly(XElement button)
    {
        var content = ContentElements(button).ToList();
        var contentAttribute = button.Attribute("Content")?.Value;
        var hasText = IsReadableText(contentAttribute)
            || content.Any(element => element.Name.LocalName == "TextBlock" && IsReadableText(TextBlockText(element)));
        if (hasText)
        {
            return false;
        }

        return button.Attribute("Icon") is not null
            || button.Elements().Any(child => child.Name.LocalName.EndsWith(".Icon", StringComparison.Ordinal))
            || IsGlyphOnly(contentAttribute)
            || content.Any(element => IconElements.Contains(element.Name.LocalName)
                || (element.Name.LocalName == "TextBlock" && IsGlyphOnly(TextBlockText(element))));
    }

    // Children of the button content; property elements such as a flyout, tooltip or icon are not content. A tooltip
    // nested deeper (for example Grid > ToolTipService.ToolTip > TextBlock) is not content either.
    private static IEnumerable<XElement> ContentElements(XElement button) =>
        button.Elements()
            .Where(child => !child.Name.LocalName.Contains('.', StringComparison.Ordinal)
                || child.Name.LocalName.EndsWith(".Content", StringComparison.Ordinal))
            .SelectMany(ContentSubtree);

    private static IEnumerable<XElement> ContentSubtree(XElement element) =>
        IsToolTip(element) ? [] : element.Elements().SelectMany(ContentSubtree).Prepend(element);

    private static bool IsToolTip(XElement element) =>
        element.Name.LocalName == "ToolTip" || element.Name.LocalName.EndsWith(".ToolTip", StringComparison.Ordinal);

    private static string? TextBlockText(XElement textBlock) =>
        textBlock.Attribute("Text")?.Value ?? (textBlock.HasElements ? null : textBlock.Value);

    private static bool HasExplicitAccessibleName(XElement button) =>
        button.Attributes().Any(attribute =>
            (attribute.Name.LocalName is "AutomationProperties.Name" or "AutomationProperties.LabeledBy" or "Uid"
                && IsUsableTextValue(attribute.Value))
            || (attribute.Name.LocalName == "Label" && IsReadableText(attribute.Value)));

    // A binding or text containing a letter or digit; a private-use glyph such as "&#xE710;" is an icon, not text.
    private static bool IsReadableText(string? value) =>
        value is not null && IsUsableTextValue(value)
        && (value.TrimStart().StartsWith('{') || value.Any(char.IsLetterOrDigit));

    private static bool IsGlyphOnly(string? value) =>
        value is not null && IsUsableTextValue(value) && !value.TrimStart().StartsWith('{')
        && value.Where(character => !char.IsWhiteSpace(character)).All(IsPrivateUseGlyph);

    private static bool IsPrivateUseGlyph(char character) => character is >= '' and <= '';

    private static List<int> FindUnnamedButtons(string xaml)
    {
        var document = XDocument.Parse(xaml, LoadOptions.SetLineInfo);
        return document.Descendants()
            .Where(element => (ButtonElements.Contains(element.Name.LocalName) && !HasAccessibleName(element))
                || (element.Name.LocalName == "ToggleSwitch" && !ToggleSwitchHasAccessibleName(element)))
            .Select(element => ((IXmlLineInfo)element).LineNumber)
            .ToList();
    }

    private static List<int> FindUnnamedButtonsStrictWinUi(string xaml)
    {
        var document = XDocument.Parse(xaml, LoadOptions.SetLineInfo);
        return document.Descendants()
            .Where(element => ButtonElements.Contains(element.Name.LocalName) && !HasWinUiUiAutomationName(element))
            .Select(element => ((IXmlLineInfo)element).LineNumber)
            .ToList();
    }

    private static bool HasWinUiUiAutomationName(XElement button) =>
        button.Attributes().Any(attribute =>
            ((attribute.Name.LocalName is "AutomationProperties.Name" or "AutomationProperties.LabeledBy")
                && IsUsableTextValue(attribute.Value))
            || ((attribute.Name.LocalName is "Content" or "Label")
                && IsUsableTextValue(attribute.Value)
                && attribute.Value.Any(char.IsLetterOrDigit)));

    private static bool IsUsableTextValue(string value) =>
        !string.IsNullOrWhiteSpace(value) &&
        !string.Equals(value.Trim(), "{x:Null}", StringComparison.Ordinal);

    private static bool HasAccessibleName(XElement button)
    {
        if (button.Attributes().Any(attribute =>
                attribute.Name.LocalName is "AutomationProperties.Name" or "AutomationProperties.LabeledBy"
                || (attribute.Name.LocalName is "Content" or "Label" && !string.IsNullOrWhiteSpace(attribute.Value))))
        {
            return true;
        }

        // Text inside the button content names it; text in other property elements such as a flyout or tooltip does not.
        return ContentElements(button).Any(element => element.Name.LocalName == "TextBlock");
    }

    private static bool ToggleSwitchHasAccessibleName(XElement toggleSwitch) =>
        toggleSwitch.Attributes().Any(attribute =>
            attribute.Name.LocalName is "AutomationProperties.Name" or "AutomationProperties.LabeledBy"
            || (attribute.Name.LocalName is "Header" or "OnContent" or "OffContent"
                && !string.IsNullOrWhiteSpace(attribute.Value)
                && attribute.Value != "{x:Null}"))
        || toggleSwitch.Elements().Any(child => child.Name.LocalName is "ToggleSwitch.Header" or "ToggleSwitch.OnContent");

    private static bool IsBuildOutput(string relativePath)
    {
        var first = relativePath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
        return first is "bin" or "obj";
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Moba.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Moba.slnx was not found above the test directory.");
    }

#if WINDOWS
    [Test]
    public void AccessibleCanvas_DeclaresCustomPeerWithGroupAndLandmarkOverrides()
    {
        var canvasType = typeof(Moba.MOBAflow.View.AccessibleCanvas);
        var peerMethod = canvasType.GetMethod(
            "OnCreateAutomationPeer",
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly);

        var peerType = typeof(Moba.MOBAflow.View.AccessibleCanvas.AccessibleCanvasAutomationPeer);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(peerMethod, Is.Not.Null, "AccessibleCanvas must override OnCreateAutomationPeer.");
            Assert.That(peerType.IsSubclassOf(typeof(Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer)), Is.True);
            Assert.That(Moba.MOBAflow.View.AccessibleCanvas.AccessibleCanvasAutomationPeer.ExpectedControlType,
                Is.EqualTo(Microsoft.UI.Xaml.Automation.Peers.AutomationControlType.Group));
            Assert.That(Moba.MOBAflow.View.AccessibleCanvas.AccessibleCanvasAutomationPeer.ExpectedLandmarkType,
                Is.EqualTo(Microsoft.UI.Xaml.Automation.Peers.AutomationLandmarkType.Custom));
            Assert.That(Moba.MOBAflow.View.AccessibleCanvas.AccessibleCanvasAutomationPeer.DefaultLocalizedControlType,
                Is.EqualTo("track plan canvas"));
            Assert.That(Moba.MOBAflow.View.AccessibleCanvas.AccessibleCanvasAutomationPeer.DefaultLocalizedLandmarkType,
                Is.EqualTo("Track plan"));

            foreach (var methodName in new[]
            {
                "GetAutomationControlTypeCore",
                "GetLandmarkTypeCore",
                "GetLocalizedControlTypeCore",
                "GetLocalizedLandmarkTypeCore",
                "GetNameCore",
                "IsControlElementCore",
                "IsContentElementCore"
            })
            {
                var overrideMethod = peerType.GetMethod(
                    methodName,
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly);
                Assert.That(overrideMethod, Is.Not.Null, $"Expected UIA override {methodName} on AccessibleCanvasAutomationPeer.");
            }
        }
    }

    [TestCase("Track plan canvas", "fallback", "Track plan canvas")]
    [TestCase("   ", "Canvas fallback", "Canvas fallback")]
    [TestCase(null, null, "Track plan canvas")]
    public void ResolveAutomationName_PrefersAttachedAutomationNameAndFallsBackCleanly(
        string? attached,
        string? fallback,
        string expected)
    {
        Assert.That(
            Moba.MOBAflow.View.AccessibleCanvas.AccessibleCanvasAutomationPeer.ResolveAutomationName(attached, fallback),
            Is.EqualTo(expected));
    }
#endif
}
