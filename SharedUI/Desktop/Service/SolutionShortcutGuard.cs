// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Desktop.Service;

/// <summary>
/// Decides whether a focused element keeps <c>Ctrl+Z</c> / <c>Ctrl+Y</c> for its own text undo. Text inputs
/// own those keys, so the solution-wide Undo/Redo must yield and never run a second undo on the same keystroke.
/// The check matches the type names along the base-type chain, so this platform-neutral assembly needs no WinUI types
/// and derived controls (a <c>NumberBox</c> hosts a <c>TextBox</c>) are covered too.
/// </summary>
public static class SolutionShortcutGuard
{
    private static readonly HashSet<string> TextInputTypeNames =
        ["TextBox", "NumberBox", "PasswordBox", "RichEditBox", "AutoSuggestBox"];

    /// <summary>Gets whether the element is a text input with its own text undo.</summary>
    /// <param name="focusedElement">The focused element, or <see langword="null"/> when nothing has focus.</param>
    public static bool IsTextInput(object? focusedElement)
    {
        for (var type = focusedElement?.GetType(); type is not null; type = type.BaseType)
        {
            if (TextInputTypeNames.Contains(type.Name))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Gets whether the solution Undo/Redo shortcut must yield to the focused element.</summary>
    /// <param name="focusedElement">The focused element, or <see langword="null"/>.</param>
    public static bool ShouldYield(object? focusedElement) => IsTextInput(focusedElement);
}
