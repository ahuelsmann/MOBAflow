// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Architecture;

using System.Text.RegularExpressions;
using System.Xml.Linq;

/// <summary>The shell Undo/Redo buttons must be named, show the step description and own their keyboard accelerators.</summary>
[TestFixture]
internal static class MainWindowHistoryXamlTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [TestCase("UndoCommand", "Undo", "UndoTooltip", "Ctrl+Z")]
    [TestCase("RedoCommand", "Redo", "RedoTooltip", "Ctrl+Y")]
    public static void CommandBarButton_HasNameHelpTextTooltipIconAndShortcutHint(
        string command, string name, string tooltip, string hint)
    {
        var button = LoadMainWindow().Descendants(Xaml + "AppBarButton")
            .Single(element => ((string?)element.Attribute("Command"))?.Contains($"ViewModel.{command}", StringComparison.Ordinal) == true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That((string?)button.Attribute("AutomationProperties.Name"), Is.EqualTo(name));
            Assert.That((string?)button.Attribute("Label"), Is.EqualTo(name));
            Assert.That((string?)button.Attribute("AutomationProperties.HelpText"), Does.Contain(tooltip));
            Assert.That((string?)button.Attribute("ToolTipService.ToolTip"), Does.Contain(tooltip));
            Assert.That((string?)button.Attribute("KeyboardAcceleratorTextOverride"), Is.EqualTo(hint));
            Assert.That(button.Descendants(Xaml + "FontIcon"), Is.Not.Empty);
            Assert.That(button.Descendants(Xaml + "KeyboardAccelerator"), Is.Empty,
                "The accelerators belong on RootGrid; on the button, Handled=false would invoke it.");
        }
    }

    [Test]
    public static void RootGrid_OwnsTheUndoAndRedoAccelerators()
    {
        var rootGrid = LoadMainWindow().Descendants(Xaml + "Grid")
            .Single(element => element.Attributes().Any(a => a.Name.LocalName == "Name" && a.Value == "RootGrid"));
        var keys = rootGrid.Element(Xaml + "Grid.KeyboardAccelerators")!
            .Elements(Xaml + "KeyboardAccelerator")
            .Select(item => ((string?)item.Attribute("Key"), (string?)item.Attribute("Modifiers"), (string?)item.Attribute("Invoked")));

        Assert.That(keys, Is.EquivalentTo(((string?, string?, string?)[])[
            ("Z", "Control", "OnUndoAccelerator"),
            ("Y", "Control", "OnRedoAccelerator"),
            ("Z", "Control,Shift", "OnRedoAccelerator")]));
    }

    [Test]
    public static void NoAcceleratorSitsOnAnInvokableControl()
    {
        // WinUI invokes a button, menu item or hyperlink when its accelerator handler leaves Handled=false.
        var invokable = LoadMainWindow().Descendants(Xaml + "KeyboardAccelerator")
            .Where(accelerator => accelerator.Ancestors().Any(ancestor => IsInvokable(ancestor.Name.LocalName)))
            .Select(accelerator => (string?)accelerator.Attribute("Key"))
            .ToList();

        Assert.That(invokable, Is.Empty);
    }

    [TestCase("OnUndoAccelerator", "HistoryShortcut.Undo")]
    [TestCase("OnRedoAccelerator", "HistoryShortcut.Redo")]
    public static void AcceleratorHandlers_SetHandledFromTheViewModelDecision(string handler, string shortcut)
    {
        var code = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "MOBAflow", "View", "MainWindow.xaml.cs"));
        var start = code.IndexOf($"void {handler}(", StringComparison.Ordinal);

        Assert.That(start, Is.GreaterThanOrEqualTo(0));
        var statement = code[start..code.IndexOf(';', start)];
        Assert.That(statement,
            Does.Match(@"args\.Handled\s*=\s*ViewModel\.TryHandleHistoryShortcut\(" + Regex.Escape(shortcut) + ","));
    }

    [TestCase("MainWindow.xaml.cs", "OnUndoAccelerator", "HistoryShortcut.Undo")]
    [TestCase("MainWindow.xaml.cs", "OnRedoAccelerator", "HistoryShortcut.Redo")]
    [TestCase("TrackPlanPage.xaml.cs", "OnUndoAccelerator", "HistoryShortcut.Undo")]
    [TestCase("TrackPlanPage.xaml.cs", "OnRedoAccelerator", "HistoryShortcut.Redo")]
    public static void AcceleratorHandlers_PassTheOpenContentDialogStateSoUndoNeverRunsBehindADialog(string file, string handler, string shortcut)
    {
        var code = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "MOBAflow", "View", file));
        var start = code.IndexOf($"void {handler}(", StringComparison.Ordinal);

        Assert.That(start, Is.GreaterThanOrEqualTo(0));
        var body = code[start..code.IndexOf(';', code.IndexOf("args.Handled", start, StringComparison.Ordinal))];
        Assert.That(body, Does.Contain(shortcut).And.Contain("DialogService.IsContentDialogOpen("));
    }

    private static bool IsInvokable(string elementName) =>
        elementName.EndsWith("Button", StringComparison.Ordinal)
        || elementName.StartsWith("MenuFlyoutItem", StringComparison.Ordinal)
        || elementName is "ToggleMenuFlyoutItem" or "RadioMenuFlyoutItem" or "NavigationViewItem" or "ListViewItem" or "ComboBoxItem";

    [Test]
    public static void HistoryStatusInfoBar_IsPoliteAndClosable()
    {
        var infoBar = LoadMainWindow().Descendants(Xaml + "InfoBar")
            .Single(element => ((string?)element.Attributes().FirstOrDefault(a => a.Name.LocalName == "Name")) == "HistoryStatusInfoBar");

        using (Assert.EnterMultipleScope())
        {
            Assert.That((string?)infoBar.Attribute("AutomationProperties.LiveSetting"), Is.EqualTo("Polite"));
            Assert.That((string?)infoBar.Attribute("IsClosable"), Is.EqualTo("True"));
            Assert.That((string?)infoBar.Attribute("CloseButtonCommand"), Does.Contain("DismissHistoryStatusCommand"));
        }
    }

    private static XElement LoadMainWindow() =>
        XDocument.Load(Path.Combine(FindRepositoryRoot(), "MOBAflow", "View", "MainWindow.xaml")).Root!;

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MOBAflow", "View", "MainWindow.xaml")))
        {
            directory = directory.Parent;
        }

        Assert.That(directory, Is.Not.Null, "Repository root not found.");
        return directory!.FullName;
    }
}
