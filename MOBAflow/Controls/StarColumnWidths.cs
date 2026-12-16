// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.MOBAflow.Controls;

/// <summary>One column that shares the available width.</summary>
/// <param name="StarValue">The share of the column.</param>
/// <param name="MinWidth">The width the column never falls below.</param>
internal readonly record struct StarColumn(double StarValue, double MinWidth);

/// <summary>
/// Shares a width between star columns with minimum widths. The WinUI Grid keeps the full share of the other columns
/// when one column needs its minimum, so the columns together become wider than the grid and the last one is cut off.
/// </summary>
internal static class StarColumnWidths
{
    /// <summary>
    /// Returns one width per column. The widths add up to the available width, or to the minimums when these need more.
    /// </summary>
    public static double[] Resolve(double availableWidth, IReadOnlyList<StarColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(columns);
        var widths = new double[columns.Count];
        var open = Enumerable.Range(0, columns.Count).ToList();
        var remaining = availableWidth;
        while (open.Count > 0)
        {
            // A column whose share is too small gets its minimum; the others share what is left.
            var stars = open.Sum(index => columns[index].StarValue);
            var space = remaining;
            var tooSmall = open.FindAll(index => space * columns[index].StarValue / stars < columns[index].MinWidth);
            if (tooSmall.Count == 0)
            {
                open.ForEach(index => widths[index] = space * columns[index].StarValue / stars);
                break;
            }

            foreach (var index in tooSmall)
            {
                widths[index] = columns[index].MinWidth;
                remaining -= widths[index];
                open.Remove(index);
            }
        }

        return widths;
    }

    /// <summary>
    /// Turns widths the user set with a splitter into star values with the same total as before, so they still fit
    /// the share of a column that was collapsed meanwhile.
    /// </summary>
    public static double[] ToStarValues(IReadOnlyList<double> widths, IReadOnlyList<double> previousStarValues)
    {
        ArgumentNullException.ThrowIfNull(widths);
        ArgumentNullException.ThrowIfNull(previousStarValues);
        var factor = previousStarValues.Sum() / widths.Sum();
        return [.. widths.Select(width => width * factor)];
    }
}
