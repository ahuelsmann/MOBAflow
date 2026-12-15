#if WINDOWS
// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.MOBAflow;

using Microsoft.UI.Xaml;

using Moba.MOBAflow.Behavior;

[TestFixture]
internal static class DriveEditorBehaviorTests
{
    [TestCase(true, "Enter a locomotive address", true, true)]
    [TestCase(false, "Enter a locomotive address", true, false)]
    [TestCase(true, "", true, false)]
    [TestCase(true, "   ", true, false)]
    [TestCase(true, null, true, false)]
    [TestCase(true, "Enter a locomotive address", false, false)]
    public static void ShouldAnnounce_OnlyForVisibleNonEmptyTextWithAListener(bool visible, string? text, bool listener, bool expected)
    {
        Assert.That(LiveRegionAnnouncer.ShouldAnnounce(visible, text, listener), Is.EqualTo(expected));
    }

    [Test]
    public static void SelectRefocusState_FocusOutsideTheInfoBar_DoesNotMoveFocus()
    {
        Assert.That(FocusAfterInfoBarCloses.SelectRefocusState(false, FocusState.Keyboard), Is.Null);
    }

    [Test]
    public static void SelectRefocusState_KeyboardFocusInsideTheInfoBar_RefocusesWithKeyboard()
    {
        Assert.That(FocusAfterInfoBarCloses.SelectRefocusState(true, FocusState.Keyboard), Is.EqualTo(FocusState.Keyboard));
    }

    [TestCase(FocusState.Pointer)]
    [TestCase(FocusState.Programmatic)]
    [TestCase(FocusState.Unfocused)]
    public static void SelectRefocusState_OtherFocusInsideTheInfoBar_RefocusesProgrammatically(FocusState current)
    {
        Assert.That(FocusAfterInfoBarCloses.SelectRefocusState(true, current), Is.EqualTo(FocusState.Programmatic));
    }
}
#endif
