// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.

namespace Moba.Test.Architecture;

using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Moba.Backend.Protocol;
using Moba.Test.Backend;
using System.Globalization;
using System.Text.Json;

/// <summary>
/// Keeps placeholder bytes out of Command fixtures (#582): a raw Command action must carry a complete Z21 frame, so
/// a byte literal that is not one has to be a named negative vector. The test sources are parsed with Roslyn (already
/// referenced by the architecture tests, which is also why this fixture lives under Test/Architecture and not in the Backend mutation lane) instead of regular expressions, so nested collection expressions and the
/// enclosing test method are known exactly.
/// Scanned: string literals assigned to <c>BytesBase64</c>, and every all-numeric array or collection literal inside a
/// <c>Convert.ToBase64String(...)</c> or <c>CreateCommandWorkflow(...)</c> call (also nested, as in <c>[[0x00]]</c>);
/// plus <c>bytesBase64</c> values in the test JSON files. Known limit: bytes passed through variables or helpers
/// (<c>ToBase64String(bytes)</c>, <c>Hex("...")</c>, <c>[TestCase]</c> strings) are not literals and are not checked; such
/// a fixture fails its own test as soon as it runs through the planner, so the scanner is not extended for it.
/// </summary>
[TestFixture]
internal static class WorkflowFixtureFrameGuardTests
{
    private static readonly string[] ScannedInvocations = ["ToBase64String", "CreateCommandWorkflow"];

    /// <summary>
    /// Intentional negative inputs, scoped to the named test method (or field/property) of one file; a same-valued
    /// literal in any other method is still reported. Each entry carries its reason.
    /// </summary>
    private static readonly Dictionary<(string File, string Member, string Hex), string> NamedNegativeVectors = new()
    {
        [("WorkflowEffectPlannerTests.cs", "Plan_RawIncompleteFrameOnAnAddressedLegacyDrive_KeepsTheDirectionMessage", "00")] = "an address makes it a legacy drive action",
        [("WorkflowEffectPlannerTests.cs", "Plan_Encoding2WithAddress_IsUnaffectedByStoredIncompleteBytes", "00")] = "Encoding 2 builds its own bytes and ignores the stored ones",
        [("CommandViewModelTests.cs", "EncodingOtherThan2_WithoutAddress_ShowsNotSupportedAndIsNotSent", "01 02 03")] = "Encoding 3 shows the not-supported message",
        [("CommandViewModelTests.cs", "StateMessages_UsePlainWordsInsteadOfEncodingJargon", "01 02 03")] = "Encoding 3 shows the not-supported message",
        [("CommandViewModelTests.cs", "EnteringAnAddressOnAPlaceholderCommand_StartsAFreshEncoding2ActionWithoutAskingToConfirm", "00")] = "placeholder command editor test",
        [("CommandViewModelTests.cs", "RawIncompleteFrame_EnteringAnAddress_SwitchesToTheDrivePathAndClearsTheRawWarning", "00")] = "incomplete-frame editor test",
        [("CommandViewModelTests.cs", "RawIncompleteFrame_DoesNotOverrideTheOlderMessages", "00")] = "incomplete-frame editor test",
        [("WorkflowsHistoryTests.cs", "EnteringAnAddressOnAPlaceholderCommand_IsOneUndoableStepThatRestoresThePlaceholder", "00")] = "placeholder command history test",
    };

    private static readonly string[] ExpectedSourceVectors =
    [
        "Fourth:01 02 03",
        "First:00", "First:04 00 10 00",
        "Second:01", "Second:04 00 10 00",
        "Third:00 01", "Third:02",
        "Field:03",
    ];

    private static readonly string[] ExpectedJsonVectors = ["01 02 03", "04 00 10 00"];

    private const string NestedSample = """
        class Samples
        {
            void First() { var workflow = CreateCommandWorkflow([[0x00], [4, 0, 16, 0]]); }
            void Second() { var workflow = CreateCommandWorkflow((byte[][])[new byte[] { 0x01 }, new byte[] { 4, 0, 16, 0 }]); }
            void Third() { var text = Convert.ToBase64String(new byte[] { 0x00, 0x01 }) + Convert.ToBase64String([0x02]); }
            void Fourth() { var action = new WorkflowAction { Command = new() { BytesBase64 = "AQID" } }; }
            void Fifth() { var skipped = Convert.ToBase64String([.. frame]) + Convert.ToBase64String([]) + Convert.ToBase64String(Build()); }
            void Sixth() { var other = new byte[] { 0x09 }; }
            static readonly string Field = Convert.ToBase64String([0x03]);
        }
        """;

    [Test]
    public static void CommandFixtureLiterals_AreCompleteFramesOrNamedNegativeVectors()
    {
        var vectors = FindVectors(FindRepositoryRoot()).ToList();

        var unexpected = Unexpected(vectors, NamedNegativeVectors, out var used);
        var stale = NamedNegativeVectors.Keys.Where(key => !used.Contains(key))
            .Select(key => $"{key.File} {key.Member}: [{key.Hex}] is listed but no longer used").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unexpected, Is.Empty);
            Assert.That(stale, Is.Empty);
        }
    }

    [Test]
    public static void Parser_FindsNestedCollectionExpressionsAndNamesTheEnclosingMember()
    {
        var found = ParseSource("Samples.cs", NestedSample).Select(vector => $"{vector.Member}:{vector.Hex}").ToList();

        Assert.That(found, Is.EqualTo(ExpectedSourceVectors));
    }

    [Test]
    public static void Parser_FindsNestedJsonProperty()
    {
        var found = ParseJson("solution.json", """{ "a": [ { "action": { "bytesBase64": "AQID" } } ], "bytesBase64": "BAAQAA==" }""").Select(vector => vector.Hex).ToList();

        Assert.That(found, Is.EqualTo(ExpectedJsonVectors));
    }

    [Test]
    public static void Exemptions_AreScopedToTheNamedMember()
    {
        var vectors = ParseSource("Samples.cs", """
            class Samples
            {
                void Allowed() { var workflow = CreateCommandWorkflow([[0x00]]); }
                void SameBytesElsewhere() { var workflow = CreateCommandWorkflow([[0x00]]); }
                void Complete() { var workflow = CreateCommandWorkflow([[4, 0, 16, 0]]); }
            }
            """).ToList();
        var allowed = new Dictionary<(string File, string Member, string Hex), string> { [("Samples.cs", "Allowed", "00")] = "negative vector" };

        var unexpected = Unexpected(vectors, allowed, out var used);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unexpected, Has.Count.EqualTo(1));
            Assert.That(unexpected[0], Does.Contain("SameBytesElsewhere"));
            Assert.That(used, Is.EqualTo(new[] { ("Samples.cs", "Allowed", "00") }));
        }
    }

    private static List<string> Unexpected(
        IEnumerable<FixtureVector> vectors,
        Dictionary<(string File, string Member, string Hex), string> allowed,
        out HashSet<(string File, string Member, string Hex)> used)
    {
        used = [];
        var unexpected = new List<string>();
        foreach (var vector in vectors)
        {
            if (Z21Command.IsCompleteFrameSequence(FrameTestData.Hex(vector.Hex)))
                continue;

            var key = (Path.GetFileName(vector.File), vector.Member, vector.Hex);
            if (allowed.ContainsKey(key))
                used.Add(key);
            else
                unexpected.Add($"{vector.File} {vector.Member}: [{vector.Hex}] is not a complete Z21 frame; use a real frame such as 04 00 10 00 or list it as a negative vector of that test");
        }

        return unexpected;
    }

    private static IEnumerable<FixtureVector> FindVectors(string root)
    {
        foreach (var file in Directory.EnumerateFiles(Path.Combine(root, "Test"), "*.*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (relative.Contains("/bin/", StringComparison.Ordinal) || relative.Contains("/obj/", StringComparison.Ordinal))
                continue;

            if (relative.EndsWith(".cs", StringComparison.Ordinal))
            {
                foreach (var vector in ParseSource(relative, File.ReadAllText(file)))
                    yield return vector;
            }
            else if (relative.EndsWith(".json", StringComparison.Ordinal))
            {
                foreach (var vector in ParseJson(relative, File.ReadAllText(file)))
                    yield return vector;
            }
        }
    }

    private static IEnumerable<FixtureVector> ParseSource(string file, string source)
    {
        var root = CSharpSyntaxTree.ParseText(source).GetRoot();

        foreach (var assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            if (NameOf(assignment.Left) == "BytesBase64"
                && assignment.Right is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal
                && TryDecode(literal.Token.ValueText, out var bytes))
            {
                yield return new FixtureVector(file, MemberOf(assignment), Format(bytes));
            }
        }

        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (!ScannedInvocations.Contains(NameOf(call.Expression)))
                continue;

            foreach (var bytes in NumericVectors(call.ArgumentList))
                yield return new FixtureVector(file, MemberOf(call), Format(bytes));
        }
    }

    private static List<FixtureVector> ParseJson(string file, string json)
    {
        using var document = JsonDocument.Parse(json);
        var found = new List<FixtureVector>();
        Walk(document.RootElement);
        return found;

        void Walk(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        if (string.Equals(property.Name, "bytesBase64", StringComparison.OrdinalIgnoreCase)
                            && property.Value.ValueKind == JsonValueKind.String
                            && TryDecode(property.Value.GetString(), out var bytes))
                        {
                            found.Add(new FixtureVector(file, string.Empty, Format(bytes)));
                        }

                        Walk(property.Value);
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                        Walk(item);
                    break;
            }
        }
    }

    /// <summary>Every non-empty array or collection literal below <paramref name="node"/> whose elements are all numeric literals.</summary>
    private static IEnumerable<byte[]> NumericVectors(SyntaxNode node)
    {
        foreach (var descendant in node.DescendantNodesAndSelf())
        {
            var elements = descendant switch
            {
                CollectionExpressionSyntax collection => collection.Elements.Select(element => (element as ExpressionElementSyntax)?.Expression).ToList(),
                ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions.Cast<ExpressionSyntax?>().ToList(),
                ImplicitArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions.Cast<ExpressionSyntax?>().ToList(),
                _ => null,
            };

            if (elements is { Count: > 0 } && TryNumbers(elements, out var bytes))
                yield return bytes;
        }
    }

    /// <summary>Converts the elements when every one is a numeric literal 0-255 (a spread or any other expression fails).</summary>
    private static bool TryNumbers(List<ExpressionSyntax?> elements, out byte[] bytes)
    {
        var values = new List<byte>(elements.Count);
        foreach (var element in elements)
        {
            var expression = element;
            while (expression is CastExpressionSyntax or ParenthesizedExpressionSyntax)
            {
                expression = expression is CastExpressionSyntax cast ? cast.Expression : ((ParenthesizedExpressionSyntax)expression).Expression;
            }

            if (expression is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.NumericLiteralExpression } literal
                || literal.Token.Value is not int number
                || number is < 0 or > 255)
            {
                bytes = [];
                return false;
            }

            values.Add((byte)number);
        }

        bytes = [.. values];
        return true;
    }

    private static string NameOf(ExpressionSyntax expression) => expression switch
    {
        MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
        IdentifierNameSyntax identifier => identifier.Identifier.Text,
        GenericNameSyntax generic => generic.Identifier.Text,
        _ => string.Empty,
    };

    private static string MemberOf(SyntaxNode node) => node.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault() switch
    {
        MethodDeclarationSyntax method => method.Identifier.Text,
        PropertyDeclarationSyntax property => property.Identifier.Text,
        FieldDeclarationSyntax field => field.Declaration.Variables[0].Identifier.Text,
        ConstructorDeclarationSyntax constructor => constructor.Identifier.Text,
        _ => "<type>",
    };

    private static bool TryDecode(string? base64, out byte[] bytes)
    {
        bytes = [];
        if (string.IsNullOrWhiteSpace(base64))
            return false;

        try
        {
            bytes = Convert.FromBase64String(base64);
            return bytes.Length > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static string Format(byte[] bytes) => string.Join(' ', bytes.Select(value => value.ToString("X2", CultureInfo.InvariantCulture)));

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Moba.slnx")))
            directory = directory.Parent;

        return directory?.FullName ?? throw new InvalidOperationException("Moba.slnx was not found above the test directory.");
    }

    private sealed record FixtureVector(string File, string Member, string Hex);
}
