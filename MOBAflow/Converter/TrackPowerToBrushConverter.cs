// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Converter;

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;

using Moba.MOBAflow.View;
using Moba.SharedUI.Desktop.ViewModel;

/// <summary>
/// Converts <see cref="TrackPowerStateKind"/> values into theme-aware WinUI 3 Fluent 2 brushes for the status bar pill.
/// </summary>
internal sealed partial class TrackPowerToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, string language)
    {
        var state = value is TrackPowerStateKind trackPowerState
            ? trackPowerState
            : TrackPowerStateKind.Off;
        var role = parameter as string;

        return ResolveBrush(role, state, ThemeResourceResolver.GetDefaultThemeRoot());
    }

    public object ConvertBack(object value, Type targetType, object parameter, string language)
        => throw new NotSupportedException();

    internal static Brush ResolveBrush(string? role, TrackPowerStateKind state, FrameworkElement? element)
    {
        var resourceKey = ResolveResourceKey(role, state);
        return ThemeResourceResolver.ResolveBrush(element, resourceKey, Colors.Transparent);
    }

    internal static string ResolveResourceKey(string? role, TrackPowerStateKind state)
    {
        var normalizedRole = string.Equals(role, "Background", StringComparison.OrdinalIgnoreCase)
            ? "Background"
            : string.Equals(role, "Border", StringComparison.OrdinalIgnoreCase)
                ? "Border"
                : "Foreground";

        return (normalizedRole, state) switch
        {
            ("Background", TrackPowerStateKind.On) => "SystemFillColorSuccessBackgroundBrush",
            ("Border", TrackPowerStateKind.On) => "ControlStrokeColorDefaultBrush",
            ("Foreground", TrackPowerStateKind.On) => "SystemFillColorSuccessBrush",
            ("Background", TrackPowerStateKind.ShortCircuit) => "SystemFillColorCriticalBackgroundBrush",
            ("Border", TrackPowerStateKind.ShortCircuit) => "SystemFillColorCriticalBrush",
            ("Foreground", TrackPowerStateKind.ShortCircuit) => "SystemFillColorCriticalBrush",
            ("Background", _) => "SystemFillColorNeutralBackgroundBrush",
            ("Border", _) => "ControlStrokeColorDefaultBrush",
            _ => "TextFillColorSecondaryBrush"
        };
    }
}
