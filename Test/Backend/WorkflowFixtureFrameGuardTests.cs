// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Backend;

using Moba.Backend.Protocol;
using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>
/// Keeps placeholder bytes out of Command fixtures (#582): a raw Command action must carry a complete Z21 frame, so
/// a literal that is not one has to be a named negative vector. Scans <c>BytesBase64</c> string literals and
/// <c>Convert.ToBase64String</c> and <c>CreateCommandWorkflow</c> byte-array literals in the test sources and the test solution file.
/// </summary>
[TestFixture]
internal static partial class WorkflowFixtureFrameGuardTests
{
    /// <summary>Intentional negative inputs, keyed by file name and the hexadecimal bytes; each one needs a reason.</summary>
    private static readonly Dictionary<(string File, string Hex), string> NamedNegativeVectors = new()
    {
        [("WorkflowEffectPlannerTests.cs", "00")] = "incomplete-frame and legacy-drive planner cases use the old placeholder byte (TestCase literals are not scanned)",
        [("CommandViewModelTests.cs", "01 02 03")] = "Encoding 3 shows the not-supported message",
        [("CommandViewModelTests.cs", "00")] = "placeholder and incomplete-frame editor tests",
        [("WorkflowsHistoryTests.cs", "00")] = "entering an address on a placeholder command is one undoable step",
    };

    private static readonly string[] ExpectedSampleHexes = ["01 02 03", "04 00 10 00", "00", "04 00 10 00", "01", "04 00 10 00"];

    [Test]
    public static void CommandFixtureLiterals_AreCompleteFramesOrNamedNegativeVectors()
    {
        var root = FindRepositoryRoot();
        var used = new HashSet<(string File, string Hex)>();
        var unexpected = new List<string>();

        foreach (var (relative, hex) in FindLiterals(root))
        {
            var bytes = FrameTestData.Hex(hex);
            if (Z21Command.IsCompleteFrameSequence(bytes))
                continue;

            var key = (Path.GetFileName(relative), hex);
            if (NamedNegativeVectors.ContainsKey(key))
                used.Add(key);
            else
                unexpected.Add($"{relative}: [{hex}] is not a complete Z21 frame; use a real frame such as 04 00 10 00 or name it as a negative vector");
        }

        var stale = NamedNegativeVectors.Keys.Where(key => !used.Contains(key)).Select(key => $"{key.File}: [{key.Hex}] is listed but no longer used").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unexpected, Is.Empty);
            Assert.That(stale, Is.Empty);
        }
    }

    [Test]
    public static void FindLiterals_DecodesBase64AndByteArrayLiterals()
    {
        const string source = """
            new() { BytesBase64 = "AQID" }, "bytesBase64": "BAAQAA==", Convert.ToBase64String([0x00]), Convert.ToBase64String(new byte[] { 4, 0, 16, 0 })
            var workflow = CreateCommandWorkflow((byte[][])[new byte[] { 0x01 }, new byte[] { 4, 0, 16, 0 }]);
            """;

        var hexes = ParseLiterals(source).ToList();

        Assert.That(hexes, Is.EqualTo(ExpectedSampleHexes));
    }

    private static IEnumerable<(string Relative, string Hex)> FindLiterals(string root)
    {
        var testRoot = Path.Combine(root, "Test");
        foreach (var file in Directory.EnumerateFiles(testRoot, "*.*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal))
                continue;
            if (!relative.EndsWith(".cs", StringComparison.Ordinal) && !relative.EndsWith(".json", StringComparison.Ordinal))
                continue;
            if (Path.GetFileName(relative) == nameof(WorkflowFixtureFrameGuardTests) + ".cs")
                continue;

            foreach (var hex in ParseLiterals(File.ReadAllText(file)))
                yield return (relative, hex);
        }
    }

    private static IEnumerable<string> ParseLiterals(string text)
    {
        foreach (var match in Base64LiteralPattern().Matches(text).Cast<Match>())
        {
            byte[] bytes;
            try
            {
                bytes = Convert.FromBase64String(match.Groups[1].Value);
            }
            catch (FormatException)
            {
                continue;
            }

            if (bytes.Length > 0)
                yield return FormatHex(bytes);
        }

        foreach (var literal in WorkflowByteArrayLiterals(text))
        {
            var parts = literal.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            var parsed = new List<byte>();
            var numeric = true;
            foreach (var part in parts)
            {
                var ok = part.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                    ? byte.TryParse(part.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value)
                    : byte.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
                if (!ok)
                {
                    numeric = false;
                    break;
                }

                parsed.Add(value);
            }

            if (numeric && parsed.Count > 0)
                yield return FormatHex([.. parsed]);
        }
    }

    /// <summary>Byte-array literals passed to <c>Convert.ToBase64String</c> or to a <c>CreateCommandWorkflow(...)</c> fixture helper.</summary>
    private static IEnumerable<string> WorkflowByteArrayLiterals(string text)
    {
        foreach (var match in ByteArrayLiteralPattern().Matches(text).Cast<Match>())
            yield return match.Groups[1].Value;

        foreach (var call in CommandWorkflowCallPattern().Matches(text).Cast<Match>())
        {
            foreach (var inner in InlineByteArrayPattern().Matches(call.Groups[1].Value).Cast<Match>())
                yield return inner.Groups[1].Value;
        }
    }

    private static string FormatHex(byte[] bytes) => string.Join(' ', bytes.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Moba.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("Moba.slnx was not found above the test directory.");
    }

    [GeneratedRegex(@"[Bb]ytesBase64""?\s*[=:]\s*""([A-Za-z0-9+/=]+)""")]
    private static partial Regex Base64LiteralPattern();

    [GeneratedRegex(@"CreateCommandWorkflow\(([^;]*)\);")]
    private static partial Regex CommandWorkflowCallPattern();

    [GeneratedRegex(@"new\s+byte\[\]\s*\{([^}]*)\}")]
    private static partial Regex InlineByteArrayPattern();

    [GeneratedRegex(@"ToBase64String\(\s*(?:new\s+byte\[\]\s*)?[\[{]([^\]}]*)[\]}]\s*\)")]
    private static partial Regex ByteArrayLiteralPattern();
}
