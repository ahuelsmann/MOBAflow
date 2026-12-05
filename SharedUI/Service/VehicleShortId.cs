// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.SharedUI.Service;

using System.Globalization;

/// <summary>
/// Short, human-friendly vehicle identifier: the last block of the GUID (12 hex characters, uppercase).
/// It is not guaranteed to be unique; the full GUID stays available in the editor and in <c>solution.json</c>.
/// </summary>
public static class VehicleShortId
{
    /// <summary>Label printed in front of a short ID.</summary>
    public const string Label = "Short ID";

    private const int BlockLength = 12;
    private const int MinimumPrefixLength = 4;

    /// <summary>Formats the last GUID block (the 12 hex characters after the last '-') in uppercase.</summary>
    public static string Format(Guid id) =>
        id.ToString("N", CultureInfo.InvariantCulture)[^BlockLength..].ToUpperInvariant();

    /// <summary>
    /// Returns whether <paramref name="query"/> identifies <paramref name="id"/>: the full GUID in any common format,
    /// the last block, or a prefix of the last block with at least four hex characters. Case-insensitive; blank never matches.
    /// </summary>
    public static bool Matches(Guid id, string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return false;

        var text = query.Trim();
        if (Guid.TryParse(text, out var parsed))
            return parsed == id;

        if (text.Length < MinimumPrefixLength || text.Length > BlockLength || !IsHex(text))
            return false;

        return Format(id).StartsWith(text, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsHex(string text)
    {
        foreach (var c in text)
        {
            if (!char.IsAsciiHexDigit(c))
                return false;
        }

        return true;
    }
}
