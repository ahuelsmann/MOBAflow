// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Service;

using Moba.SharedUI.Interface;

/// <summary>
/// Pure decision helpers for <see cref="TrainCardPrintService"/> that do not need live WinRT print objects.
/// </summary>
internal static class TrainCardPrintPolicy
{
    private const double DipPerInch = 96.0;
    private const double MillimetersPerInch = 25.4;
    private const double IsoA5WidthMillimeters = 148.0;
    private const double IsoA5HeightMillimeters = 210.0;
    private const double IsoA5ToleranceDip = 24.0;

    /// <summary>
    /// Trusts the measured page size: a portrait page within tolerance of 148 x 210 mm is A5 regardless of the
    /// <c>MediaSize</c> label a driver reports; a different measured size is never A5.
    /// </summary>
    public static bool IsIsoA5Portrait(double widthDip, double heightDip)
    {
        if (!double.IsFinite(widthDip) || !double.IsFinite(heightDip) || heightDip <= widthDip)
        {
            return false;
        }

        var expectedWidth = (IsoA5WidthMillimeters / MillimetersPerInch) * DipPerInch;
        var expectedHeight = (IsoA5HeightMillimeters / MillimetersPerInch) * DipPerInch;
        return Math.Abs(widthDip - expectedWidth) <= IsoA5ToleranceDip
            && Math.Abs(heightDip - expectedHeight) <= IsoA5ToleranceDip;
    }

    /// <summary>Builds the terminal Failed result for a callback stage without echoing driver or user data.</summary>
    public static TrainCardPrintResult CreateCallbackFailureResult(string stage, bool usedA5Portrait, string? mediaNote) =>
        new(
            TrainCardPrintStatus.Failed,
            $"Printing failed while {stage}. The planned consist card remains open; check the selected printer and try again.",
            UsedRequestedA5Portrait: usedA5Portrait,
            MediaNote: mediaNote);
}
