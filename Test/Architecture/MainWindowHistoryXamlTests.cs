// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Architecture;

using System.Xml.Linq;

/// <summary>The shell Undo/Redo buttons must be named, show the step description and own their keyboard accelerators.</summary>
[TestFixture]
internal static class MainWindowHistoryXamlTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";

    [TestCase("UndoCommand", "Undo", "UndoTooltip", "OnUndoAccelerator")]
    [TestCase("RedoCommand", "Redo", "RedoTooltip", "OnRedoAccelerator")]
    public static void CommandBarButton_HasNameHelpTextTooltipIconAndAccelerators(
        string command, string name, string tooltip, string handler)
    {
        var button = LoadMainWindow().Descendants(Xaml + "AppBarButton")
            .Single(element => ((string?)element.Attribute("Command"))?.Contains($"ViewModel.{command}", StringComparison.Ordinal) == true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That((string?)button.Attribute("AutomationProperties.Name"), Is.EqualTo(name));
            Assert.That((string?)button.Attribute("Label"), Is.EqualTo(name));
            Assert.That((string?)button.Attribute("AutomationProperties.HelpText"), Does.Contain(tooltip));
            Assert.That((string?)button.Attribute("ToolTipService.ToolTip"), Does.Contain(tooltip));
            Assert.That(button.Descendants(Xaml + "FontIcon"), Is.Not.Empty);
            var accelerators = button.Descendants(Xaml + "KeyboardAccelerator").ToList();
            Assert.That(accelerators, Is.Not.Empty);
            Assert.That(accelerators.Select(item => (string?)item.Attribute("Invoked")), Has.All.EqualTo(handler));
            Assert.That(accelerators.Select(item => (string?)item.Attribute("Modifiers")), Has.All.StartsWith("Control"));
        }
    }

    [Test]
    public static void RedoButton_AcceptsCtrlYAndCtrlShiftZ()
    {
        var keys = LoadMainWindow().Descendants(Xaml + "AppBarButton")
            .Single(element => ((string?)element.Attribute("Label")) == "Redo")
            .Descendants(Xaml + "KeyboardAccelerator")
            .Select(item => ((string?)item.Attribute("Key"), (string?)item.Attribute("Modifiers")));

        Assert.That(keys, Is.EquivalentTo(((string?, string?)[])[("Y", "Control"), ("Z", "Control,Shift")]));
    }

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

    private static XElement LoadMainWindow()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MOBAflow", "View", "MainWindow.xaml")))
        {
            directory = directory.Parent;
        }

        Assert.That(directory, Is.Not.Null, "Repository root not found.");
        return XDocument.Load(Path.Combine(directory!.FullName, "MOBAflow", "View", "MainWindow.xaml")).Root!;
    }
}
