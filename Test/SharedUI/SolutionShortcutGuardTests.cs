// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.SharedUI;

using Moba.SharedUI.Desktop.Service;

[TestFixture]
internal static class SolutionShortcutGuardTests
{
    [Test]
    public static void ShouldYield_ForTextInputsAndTheirDerivedTypes_ButNotForOtherElements()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(SolutionShortcutGuard.ShouldYield(new TextBox()), Is.True);
            Assert.That(SolutionShortcutGuard.ShouldYield(new CustomTextBox()), Is.True);
            Assert.That(SolutionShortcutGuard.ShouldYield(new NumberBox()), Is.True);
            Assert.That(SolutionShortcutGuard.ShouldYield(new PasswordBox()), Is.True);
            Assert.That(SolutionShortcutGuard.ShouldYield(new RichEditBox()), Is.True);
            Assert.That(SolutionShortcutGuard.ShouldYield(new AutoSuggestBox()), Is.True);
            Assert.That(SolutionShortcutGuard.ShouldYield(new Button()), Is.False);
            Assert.That(SolutionShortcutGuard.ShouldYield(null), Is.False);
        }
    }

    private class TextBox;

    private sealed class CustomTextBox : TextBox;

    private sealed class NumberBox;

    private sealed class PasswordBox;

    private sealed class RichEditBox;

    private sealed class AutoSuggestBox;

    private sealed class Button;
}
