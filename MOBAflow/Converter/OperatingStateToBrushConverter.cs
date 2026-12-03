// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Converter;

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

using Moba.MOBAflow.View;
using Moba.SharedUI.Desktop.ViewModel;

/// <summary>
/// Converts <see cref="OperatingStateKind"/> values into theme-aware Fluent brushes for the shell status badge.
/// Set <see cref="Role"/> on the converter resource (<c>Background</c>, <c>Border</c>, or <c>Foreground</c>).
/// </summary>
public sealed class OperatingStateToBrushConverter : IValueConverter
{
    public string Role { get; set; } = "Foreground";

    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var state = value is OperatingStateKind operatingState
            ? operatingState
            : OperatingStateKind.Recovering;
        var role = parameter as string ?? Role;
        var element = parameter as FrameworkElement ?? ThemeResourceResolver.GetDefaultThemeRoot();

        return ResolveBrush(role, state, element);
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();

    internal static Brush ResolveBrush(string? role, OperatingStateKind state, FrameworkElement? element)
    {
        var resourceKey = ResolveResourceKey(role, state);
        return ThemeResourceResolver.ResolveBrush(element, resourceKey, Colors.Transparent);
    }

    internal static string ResolveResourceKey(string? role, OperatingStateKind state)
    {
        var normalizedRole = string.Equals(role, "Background", StringComparison.OrdinalIgnoreCase)
            ? "Background"
            : string.Equals(role, "Border", StringComparison.OrdinalIgnoreCase)
                ? "Border"
                : "Foreground";

        return (normalizedRole, state) switch
        {
            ("Background", OperatingStateKind.Normal) => "MobaOperatingStateNormalBadgeBackgroundBrush",
            ("Border", OperatingStateKind.Normal) => "MobaOperatingStateNormalBadgeBorderBrush",
            ("Foreground", OperatingStateKind.Normal) => "MobaOperatingStateNormalBadgeForegroundBrush",
            ("Background", OperatingStateKind.Degraded) => "MobaOperatingStateDegradedBadgeBackgroundBrush",
            ("Border", OperatingStateKind.Degraded) => "MobaOperatingStateDegradedBadgeBorderBrush",
            ("Foreground", OperatingStateKind.Degraded) => "MobaOperatingStateDegradedBadgeForegroundBrush",
            ("Background", OperatingStateKind.FailSafe) => "MobaOperatingStateFailSafeBadgeBackgroundBrush",
            ("Border", OperatingStateKind.FailSafe) => "MobaOperatingStateFailSafeBadgeBorderBrush",
            ("Foreground", OperatingStateKind.FailSafe) => "MobaOperatingStateFailSafeBadgeForegroundBrush",
            ("Background", _) => "MobaOperatingStateRecoveringBadgeBackgroundBrush",
            ("Border", _) => "MobaOperatingStateRecoveringBadgeBorderBrush",
            _ => "MobaOperatingStateRecoveringBadgeForegroundBrush"
        };
    }
}
