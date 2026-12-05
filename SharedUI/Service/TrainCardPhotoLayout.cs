// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Service;

/// <summary>
/// Sizing rules for the locomotive photo on the train consist card.
/// </summary>
public static class TrainCardPhotoLayout
{
    private const double DipPerInch = 96.0;
    private const double MillimetersPerInch = 25.4;

    /// <summary>Maximum photo height on the printed A5 card in millimeters.</summary>
    public const double PrintMaxHeightMillimeters = 35.0;

    /// <summary>Maximum photo height on the screen card in device-independent pixels.</summary>
    public const double ScreenMaxHeightDip = 160.0;

    /// <summary>Gets the maximum printed photo height in device-independent pixels.</summary>
    public static double PrintMaxHeightDip => PrintMaxHeightMillimeters / MillimetersPerInch * DipPerInch;

    /// <summary>
    /// Fits a photo into the given bounds keeping its aspect ratio and never enlarging it.
    /// Returns <see langword="null"/> when the photo or the bounds are not usable (zero, negative or non-finite).
    /// </summary>
    public static (double Width, double Height)? Fit(double pixelWidth, double pixelHeight, double maxWidth, double maxHeight)
    {
        if (!IsPositiveFinite(pixelWidth) || !IsPositiveFinite(pixelHeight)
            || !IsPositiveFinite(maxWidth) || !IsPositiveFinite(maxHeight))
        {
            return null;
        }

        var scale = Math.Min(1.0, Math.Min(maxWidth / pixelWidth, maxHeight / pixelHeight));
        return (pixelWidth * scale, pixelHeight * scale);
    }

    private static bool IsPositiveFinite(double value) => double.IsFinite(value) && value > 0;
}
