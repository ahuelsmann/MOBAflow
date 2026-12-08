// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Behavior;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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
            var open = ((InfoBar)s).IsOpen;
            var closed = wasOpen && !open;
            wasOpen = open;
            if (closed)
                FocusTarget((InfoBar)s);
        });
    }

    private static void FocusTarget(InfoBar infoBar)
    {
        var name = GetTargetName(infoBar);
        if (string.IsNullOrEmpty(name) || infoBar.Parent is not FrameworkElement parent)
            return;

        // Defer until the closing InfoBar has finished its layout pass, otherwise focus lands on the removed button.
        infoBar.DispatcherQueue.TryEnqueue(() =>
        {
            if (parent.FindName(name) is Control target)
                target.Focus(FocusState.Programmatic);
        });
    }
}
