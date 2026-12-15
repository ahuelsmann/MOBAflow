// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Behavior;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

/// <summary>
/// Moves keyboard focus to a named sibling control when an InfoBar closes. Without it, focus is lost when the
/// InfoBar's own button disappears, and keyboard and screen reader users must tab through the page again.
/// </summary>
internal static class FocusAfterInfoBarCloses
{
    public static readonly DependencyProperty TargetNameProperty =
        DependencyProperty.RegisterAttached(
            "TargetName",
            typeof(string),
            typeof(FocusAfterInfoBarCloses),
            new PropertyMetadata(null, OnTargetNameChanged));

    public static string? GetTargetName(DependencyObject element) => (string?)element.GetValue(TargetNameProperty);

    public static void SetTargetName(DependencyObject element, string? value) => element.SetValue(TargetNameProperty, value);

    private static void OnTargetNameChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not InfoBar infoBar || e.NewValue is not string { Length: > 0 })
            return;

        var wasOpen = infoBar.IsOpen;
        infoBar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, (s, _) =>
        {
            var bar = (InfoBar)s;
            var closed = wasOpen && !bar.IsOpen;
            wasOpen = bar.IsOpen;
            if (closed)
                FocusTarget(bar);
        });
    }

    /// <summary>
    /// Decides how to refocus after the InfoBar closed: not at all unless the focus was inside the InfoBar (selection
    /// changes, undo and redo also close it and must not steal focus), with keyboard focus visuals when the keyboard
    /// had focus there.
    /// </summary>
    internal static FocusState? SelectRefocusState(bool focusWasWithinInfoBar, FocusState currentFocusState)
    {
        if (!focusWasWithinInfoBar)
            return null;

        return currentFocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic;
    }

    private static void FocusTarget(InfoBar infoBar)
    {
        var name = GetTargetName(infoBar);
        if (string.IsNullOrEmpty(name) || infoBar.Parent is not FrameworkElement parent || infoBar.XamlRoot == null)
            return;

        // Read the focus now: once the InfoBar has collapsed, the focus is already gone.
        var focused = FocusManager.GetFocusedElement(infoBar.XamlRoot) as DependencyObject;
        var within = IsSameOrDescendant(focused, infoBar);
        var state = SelectRefocusState(within, (focused as UIElement)?.FocusState ?? FocusState.Unfocused);
        if (state is not { } refocusState)
            return;

        // Defer until the closing InfoBar has finished its layout pass.
        infoBar.DispatcherQueue.TryEnqueue(() =>
        {
            if (parent.FindName(name) is Control target)
                target.Focus(refocusState);
        });
    }

    private static bool IsSameOrDescendant(DependencyObject? element, DependencyObject ancestor)
    {
        for (var current = element; current != null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }

        return false;
    }
}
