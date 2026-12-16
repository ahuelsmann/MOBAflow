// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Behavior;

using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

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

    /// <summary>
    /// Gets whether a change should be announced: only effectively visible, non-empty text, and only when a screen
    /// reader listens (otherwise no peer is created).
    /// </summary>
    internal static bool ShouldAnnounce(bool effectivelyVisible, string? text, bool listenerExists) =>
        effectivelyVisible && listenerExists && !string.IsNullOrWhiteSpace(text);

    private static void OnAnnounceChangesChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBlock textBlock || e.NewValue is not true)
            return;

        textBlock.RegisterPropertyChangedCallback(TextBlock.TextProperty, static (s, _) => Announce(s));
        textBlock.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, static (s, _) => Announce(s));
    }

    /// <summary>Announces the current text of a TextBlock once, also when it did not change.</summary>
    internal static void Announce(DependencyObject sender)
    {
        if (sender is not TextBlock textBlock)
            return;

        // Text and visibility bindings update one after the other (the message changes before its panel becomes
        // visible), so decide after the pending binding updates have been applied.
        textBlock.DispatcherQueue.TryEnqueue(() =>
        {
            if (!ShouldAnnounce(IsEffectivelyVisible(textBlock), textBlock.Text, AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)))
                return;

            TryGetPeer(textBlock)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        });
    }

    private static bool IsEffectivelyVisible(UIElement element)
    {
        if (element.XamlRoot == null)
            return false;

        DependencyObject? current = element;
        while (current != null)
        {
            if (current is UIElement { Visibility: not Visibility.Visible })
                return false;

            current = VisualTreeHelper.GetParent(current);
        }

        return true;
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
