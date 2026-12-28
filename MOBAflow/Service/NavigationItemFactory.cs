// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.MOBAflow.Service;

using SharedUI.Configuration;

using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;

/// <summary>
/// Factory for creating NavigationViewItems from PageMetadata.
/// Handles icon creation, badge rendering, and Feature Toggle visibility binding.
/// </summary>
internal sealed class NavigationItemFactory
{
    private readonly UiSettings _settings;

    public NavigationItemFactory(UiSettings settings)
    {
        _settings = settings;
    }

    /// <summary>
    /// Creates a NavigationViewItem from a PageMetadata.
    /// </summary>
    public NavigationViewItem CreateItem(PageMetadata page)
    {
        var badgeLabel = GetBadgeLabel(page);
        var item = new NavigationViewItem
        {
            Tag = page.Tag,
            Icon = CreateIcon(page),
            Content = CreateContent(page, badgeLabel)
        };

        // Bold or badged items show a panel as content, which gives Narrator no name; name every item explicitly.
        AutomationProperties.SetName(item, ComposeAccessibleName(page.Title, badgeLabel));

        ApplyVisibility(item, page);

        // Add tooltip for PathIcon pages
        if (!string.IsNullOrEmpty(page.PathIconData))
        {
            ToolTipService.SetToolTip(item, page.Title);
        }

        return item;
    }

    /// <summary>
    /// Creates a NavigationViewItemSeparator.
    /// </summary>
    public NavigationViewItemSeparator CreateSeparator() => new();

    /// <summary>
    /// Updates the visibility of <paramref name="item"/> based on the current Feature Toggle state of <paramref name="page"/>.
    /// </summary>
    public void ApplyVisibility(NavigationViewItem item, PageMetadata page)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(page);

        var isVisible = IsPageVisible(page);
        item.Visibility = isVisible ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Returns whether <paramref name="page"/> should be visible in the navigation pane.
    /// </summary>
    public bool IsPageVisible(PageMetadata page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return string.IsNullOrEmpty(page.FeatureToggleKey)
            || GetFeatureToggleValue(page.FeatureToggleKey);
    }

    /// <summary>
    /// Composes the accessible name of a navigation item: the page title, followed by the badge when one is shown
    /// (for example "Timetable, Preview").
    /// </summary>
    internal static string ComposeAccessibleName(string title, string? badgeLabel) =>
        string.IsNullOrWhiteSpace(badgeLabel) ? title : $"{title}, {badgeLabel}";

    /// <summary>
    /// Creates the icon (FontIcon or PathIcon).
    /// </summary>
    private IconElement CreateIcon(PageMetadata page)
    {
        // Use PathIcon if PathIconData is specified
        if (!string.IsNullOrEmpty(page.PathIconData))
        {
            return new PathIcon
            {
                Data = (Geometry)XamlBindingHelper.ConvertValue(
                    typeof(Geometry), page.PathIconData)
            };
        }

        // Use FontIcon with Glyph
        if (!string.IsNullOrEmpty(page.Icon))
        {
            return new FontIcon { Glyph = page.Icon };
        }

        // Fallback icon
        return new FontIcon { Glyph = "\uE7C3" }; // Page icon
    }

    /// <summary>
    /// Creates the content (title with optional badge).
    /// </summary>
    private static object CreateContent(PageMetadata page, string badgeLabel)
    {
        var hasBadge = !string.IsNullOrEmpty(badgeLabel);

        // Simple title without badge
        if (!hasBadge && !page.IsBold)
        {
            return page.Title;
        }

        // Title with formatting or badge
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8
        };

        // Title TextBlock
        var titleBlock = new TextBlock
        {
            Text = page.Title,
            VerticalAlignment = VerticalAlignment.Center
        };

        if (page.IsBold)
        {
            titleBlock.FontWeight = FontWeights.SemiBold;
        }

        panel.Children.Add(titleBlock);

        // Badge (Preview, etc.)
        if (hasBadge)
        {
            var badge = CreateBadge(badgeLabel);
            panel.Children.Add(badge);
        }

        return panel;
    }

    internal const string PreviewBadgeBorderStyleKey = "NavigationPreviewBadgeStyle";
    internal const string PreviewBadgeTextStyleKey = "NavigationPreviewBadgeTextStyle";
    internal const string CautionBadgeBorderStyleKey = "NavigationCautionBadgeStyle";
    internal const string CautionBadgeTextStyleKey = "NavigationCautionBadgeTextStyle";

    /// <summary>
    /// Resolves the XAML style resource keys for a navigation badge so its background and text
    /// bind via <c>ThemeResource</c> and follow Light, Dark, and High Contrast theme switches live.
    /// </summary>
    internal static (string BorderStyleKey, string TextStyleKey) ResolveBadgeStyleKeys(string label)
    {
        var isPreviewBadge = label.Equals("Preview", StringComparison.OrdinalIgnoreCase);
        return isPreviewBadge
            ? (PreviewBadgeBorderStyleKey, PreviewBadgeTextStyleKey)
            : (CautionBadgeBorderStyleKey, CautionBadgeTextStyleKey);
    }

    /// <summary>
    /// Creates a badge Border element styled with theme-aware XAML styles.
    /// </summary>
    private static Border CreateBadge(string label)
    {
        var (borderStyleKey, textStyleKey) = ResolveBadgeStyleKeys(label);

        var badge = new Border
        {
            Style = TryGetResourceStyle(borderStyleKey)
        };

        var badgeText = new TextBlock
        {
            Text = label,
            Style = TryGetResourceStyle(textStyleKey)
        };

        badge.Child = badgeText;
        return badge;
    }

    private static Style? TryGetResourceStyle(string resourceKey) =>
        Application.Current?.Resources.TryGetValue(resourceKey, out var value) == true && value is Style style
            ? style
            : null;

    /// <summary>
    /// Gets the badge label of a feature-toggle page from settings.
    /// </summary>
    private string GetBadgeLabel(PageMetadata registration) =>
        FeatureToggleRegistry.GetBadgeLabel(_settings.FeatureToggles, registration.FeatureToggleKey) ?? string.Empty;

    /// <summary>
    /// Gets the Feature Toggle value from settings; pages without a registered toggle stay visible.
    /// </summary>
    private bool GetFeatureToggleValue(string key) =>
        FeatureToggleRegistry.GetPageAvailabilityOrDefault(_settings.FeatureToggles, key);
}
