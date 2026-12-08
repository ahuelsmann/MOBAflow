// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Behavior;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;

/// <summary>
/// Raises <see cref="AutomationEvents.LiveRegionChanged"/> for a TextBlock whenever its text or visibility changes
/// and the text is visible and non-empty. WinUI 3 does not announce changes from <c>AutomationProperties.LiveSetting</c>
/// alone, so screen readers would miss a message that appears or changes while the user is editing.
/// </summary>
internal static class LiveRegionAnnouncer
{
    public static readonly DependencyProperty AnnounceChangesProperty =
        DependencyProperty.RegisterAttached(
            "AnnounceChanges",
            typeof(bool),
            typeof(LiveRegionAnnouncer),
            new PropertyMetadata(false, OnAnnounceChangesChanged));

    public static bool GetAnnounceChanges(DependencyObject element) => (bool)element.GetValue(AnnounceChangesProperty);

    public static void SetAnnounceChanges(DependencyObject element, bool value) => element.SetValue(AnnounceChangesProperty, value);

    /// <summary>Gets whether a change should be announced: only visible, non-empty text is.</summary>
    internal static bool ShouldAnnounce(Visibility visibility, string? text) =>
        visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(text);

    private static void OnAnnounceChangesChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBlock textBlock || e.NewValue is not true)
            return;

        textBlock.RegisterPropertyChangedCallback(TextBlock.TextProperty, static (s, _) => Announce(s));
        textBlock.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, static (s, _) => Announce(s));
    }

    private static void Announce(DependencyObject sender)
    {
        if (sender is not TextBlock textBlock || !ShouldAnnounce(textBlock.Visibility, textBlock.Text))
            return;

        TryGetPeer(textBlock)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static AutomationPeer? TryGetPeer(UIElement element)
    {
        if (FrameworkElementAutomationPeer.FromElement(element) is { } existing)
            return existing;

        // CsWinRT metadata marks CreatePeerForElement non-nullable although it can return null at runtime.
        object? created = FrameworkElementAutomationPeer.CreatePeerForElement(element);
        return created as AutomationPeer;
    }
}
