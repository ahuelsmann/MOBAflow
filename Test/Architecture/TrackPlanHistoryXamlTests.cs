// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Architecture;

using System.Xml.Linq;

/// <summary>
/// <c>TrackPlanPage</c> toolbar Undo/Redo buttons and accelerators must stay bound to the shared history,
/// yield when a text input is focused, and treat <c>Ctrl+Shift+Z</c> as Redo with exactly one owner per key press.
/// </summary>
[TestFixture]
internal static class TrackPlanHistoryXamlTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [TestCase("UndoButton", "UndoCommand", "Undo", "UndoTooltip", "Ctrl+Z")]
    [TestCase("RedoButton", "RedoCommand", "Redo", "RedoTooltip", "Ctrl+Y")]
    public static void ToolbarButton_HasAccessibleNameTooltipCommandAndNoButtonAccelerator(
        string xName, string command, string name, string tooltip, string hint)
    {
        var button = LoadTrackPlanPage().Descendants(Xaml + "AppBarButton")
            .Single(element => (string?)element.Attribute(X + "Name") == xName);

        using (Assert.EnterMultipleScope())
        {
            Assert.That((string?)button.Attribute("AutomationProperties.Name"), Is.EqualTo(name));
            Assert.That((string?)button.Attribute("Label"), Is.EqualTo(name));
            Assert.That((string?)button.Attribute("Command"), Does.Contain($"ViewModel.{command}"));
            Assert.That((string?)button.Attribute("AutomationProperties.HelpText"), Does.Contain(tooltip));
            Assert.That((string?)button.Attribute("ToolTipService.ToolTip"), Does.Contain(tooltip));
            Assert.That((string?)button.Attribute("KeyboardAcceleratorTextOverride"), Is.EqualTo(hint));
            Assert.That(button.Descendants(Xaml + "KeyboardAccelerator"), Is.Empty);
        }
    }

    [Test]
    public static void PageKeyboardAccelerators_IncludeCtrlZ_CtrlY_AndCtrlShiftZ()
    {
        var page = LoadTrackPlanPage();
        var keys = page.Element(Xaml + "Page.KeyboardAccelerators")!
            .Elements(Xaml + "KeyboardAccelerator")
            .Select(item => ((string?)item.Attribute("Key"), (string?)item.Attribute("Modifiers"), (string?)item.Attribute("Invoked")))
            .Where(item => item.Item1 is "Z" or "Y")
            .ToList();

        Assert.That(keys, Is.EquivalentTo(((string?, string?, string?)[])[
            ("Z", "Control", "OnUndoAccelerator"),
            ("Y", "Control", "OnRedoAccelerator"),
            ("Z", "Control,Shift", "OnRedoAccelerator")]));
    }

    [Test]
    public static void CodeBehind_GuardsHistoryShortcutsAgainstTextInputs_AndMapsCtrlShiftZToRedo()
    {
        var code = File.ReadAllText(Path.Combine(FindRepositoryRoot(), "MOBAflow", "View", "TrackPlanPage.xaml.cs"));

        var undoStart = code.IndexOf("void OnUndoAccelerator(", StringComparison.Ordinal);
        var redoStart = code.IndexOf("void OnRedoAccelerator(", StringComparison.Ordinal);
        var keyDownStart = code.IndexOf("Task HandlePageKeyDownAsync(", StringComparison.Ordinal);
        var keyDownEnd = code.IndexOf("void OnPlanChanged(", keyDownStart, StringComparison.Ordinal);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(undoStart, Is.GreaterThanOrEqualTo(0));
            Assert.That(redoStart, Is.GreaterThan(undoStart));
            Assert.That(keyDownStart, Is.GreaterThan(redoStart));
            Assert.That(keyDownEnd, Is.GreaterThan(keyDownStart));
        }

        var undoBody = code[undoStart..redoStart];
        var redoBody = code[redoStart..keyDownStart];
        var keyDownBody = code[keyDownStart..keyDownEnd];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(code, Does.Contain("SolutionShortcutGuard.ShouldYield("));
            Assert.That(undoBody, Does.Contain("args.Handled = ViewModel.TryHandleHistoryShortcut(HistoryShortcut.Undo"));
            Assert.That(redoBody, Does.Contain("args.Handled = ViewModel.TryHandleHistoryShortcut(HistoryShortcut.Redo"));
            Assert.That(keyDownBody, Does.Contain("ViewModel.TryHandleHistoryKeyDown("));
            Assert.That(keyDownBody, Does.Contain("DialogService.IsContentDialogOpen("));
            Assert.That(keyDownBody, Does.Contain("e.Handled = handled;"));
        }
    }

    [Test]
    public static void StatusText_UsesPoliteLiveRegion()
    {
        var statusText = LoadTrackPlanPage().Descendants(Xaml + "TextBlock")
            .Single(element => (string?)element.Attribute(X + "Name") == "StatusText");

        Assert.That((string?)statusText.Attribute("AutomationProperties.LiveSetting"), Is.EqualTo("Polite"));
    }

    private static XElement LoadTrackPlanPage() =>
        XDocument.Load(Path.Combine(FindRepositoryRoot(), "MOBAflow", "View", "TrackPlanPage.xaml")).Root!;

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "MOBAflow", "View", "TrackPlanPage.xaml")))
        {
            directory = directory.Parent;
        }

        Assert.That(directory, Is.Not.Null, "Repository root not found.");
        return directory!.FullName;
    }
}
