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
/// referenced by the architecture tests; that is also why this fixture lives under Test/Architecture and not in the
/// Backend mutation lane) instead of regular expressions, so nested collection expressions, the enclosing type and the
/// enclosing test method are known exactly. Each file is parsed twice, without and with the <c>WINDOWS</c> symbol (the
/// only symbol the test sources use in <c>#if</c>), and the records are merged.
/// Scanned: string literals assigned to <c>BytesBase64</c>, and every all-numeric array or collection literal inside a
/// <c>Convert.ToBase64String(...)</c> or <c>CreateCommandWorkflow(...)</c> call (also nested, as in <c>[[0x00]]</c>);
/// plus <c>bytesBase64</c> values in the test JSON files. Empty payloads, undecodable Base64 and the offset overloads
/// of <c>ToBase64String</c> are reported as records of their own (<c>&lt;empty&gt;</c>, <c>&lt;undecodable&gt;</c>,
/// <c>&lt;unsupported&gt;</c>) so they are never silently skipped. Known limit: bytes passed through variables or
/// helpers (<c>ToBase64String(bytes)</c>, <c>Hex("...")</c>, <c>[TestCase]</c> strings) are not literals and are not
/// checked; such a fixture fails its own test as soon as it runs through the planner, so the scanner is not extended
/// for it.
/// </summary>
[TestFixture]
internal static class WorkflowFixtureFrameGuardTests
{
    private const string EmptyPayload = "<empty>";
    private const string UndecodablePayload = "<undecodable>";
    private const string UnsupportedPayload = "<unsupported>";

    private static readonly string[] ScannedInvocations = ["ToBase64String", "CreateCommandWorkflow"];

    /// <summary>
    /// Intentional negative inputs, scoped to repository-relative file, qualified type, test method (or field/property)
    /// and bytes; a same-valued literal anywhere else is still reported. Each entry carries its reason.
    /// </summary>
    private static readonly Dictionary<ExemptionKey, string> NamedNegativeVectors = new()
    {
        [new("Test/Backend/WorkflowEffectPlannerTests.cs", "Moba.Test.Backend.WorkflowEffectPlannerTests", "Plan_RawIncompleteFrameOnAnAddressedLegacyDrive_KeepsTheDirectionMessage", "00")] = "an address makes it a legacy drive action",
        [new("Test/Backend/WorkflowEffectPlannerTests.cs", "Moba.Test.Backend.WorkflowEffectPlannerTests", "Plan_Encoding2WithAddress_IsUnaffectedByStoredIncompleteBytes", "00")] = "Encoding 2 builds its own bytes and ignores the stored ones",
        [new("Test/SharedUI/CommandViewModelTests.cs", "Moba.Test.SharedUI.CommandViewModelTests", "EncodingOtherThan2_WithoutAddress_ShowsNotSupportedAndIsNotSent", "01 02 03")] = "Encoding 3 shows the not-supported message",
        [new("Test/SharedUI/CommandViewModelTests.cs", "Moba.Test.SharedUI.CommandViewModelTests", "StateMessages_UsePlainWordsInsteadOfEncodingJargon", "01 02 03")] = "Encoding 3 shows the not-supported message",
        [new("Test/SharedUI/CommandViewModelTests.cs", "Moba.Test.SharedUI.CommandViewModelTests", "EnteringAnAddressOnAPlaceholderCommand_StartsAFreshEncoding2ActionWithoutAskingToConfirm", "00")] = "placeholder command editor test",
        [new("Test/SharedUI/CommandViewModelTests.cs", "Moba.Test.SharedUI.CommandViewModelTests", "RawIncompleteFrame_EnteringAnAddress_SwitchesToTheDrivePathAndClearsTheRawWarning", "00")] = "incomplete-frame editor test",
        [new("Test/SharedUI/CommandViewModelTests.cs", "Moba.Test.SharedUI.CommandViewModelTests", "RawIncompleteFrame_DoesNotOverrideTheOlderMessages", "00")] = "incomplete-frame editor test",
        [new("Test/SharedUI/WorkflowsHistoryTests.cs", "Moba.Test.SharedUI.SolutionSessionHistoryTests", "EnteringAnAddressOnAPlaceholderCommand_IsOneUndoableStepThatRestoresThePlaceholder", "00")] = "placeholder command history test",
    };

    private const string NestedSample = """
        namespace N;

        class Samples
        {
            void First() { var workflow = CreateCommandWorkflow([[0x00], [4, 0, 16, 0]]); }
            void Second() { var workflow = CreateCommandWorkflow((byte[][])[new byte[] { 0x01 }, new byte[] { 4, 0, 16, 0 }]); }
            void Third() { var text = Convert.ToBase64String(new byte[] { 0x00, 0x01 }) + Convert.ToBase64String([0x02]); }
            void Fourth() { var action = new WorkflowAction { Command = new() { BytesBase64 = "AQID" } }; }
            void Fifth() { var skipped = Convert.ToBase64String([.. frame]) + Convert.ToBase64String(Build()); }
            void Sixth() { var other = new byte[] { 0x09 }; }
            static readonly string Field = Convert.ToBase64String([0x03]);
            void Empty() { var a = Convert.ToBase64String([]); var b = Convert.ToBase64String(new byte[0]); var c = CreateCommandWorkflow([[]]); var d = CreateCommandWorkflow([]); }
            void Strings() { var a = new() { BytesBase64 = "!!!" }; var b = new() { BytesBase64 = "" }; }
            void Offsets() { var a = Convert.ToBase64String(new byte[] { 4, 0, 16, 0 }, 0, 4); var b = Convert.ToBase64String([0x08], 0, 1, Base64FormattingOptions.None); }
            void Options() { var a = Convert.ToBase64String(new byte[] { 4, 0, 16, 0 }, Base64FormattingOptions.None); }
            void OptionsInVariable() { var a = Convert.ToBase64String(new byte[] { 0x0C }, options); }
            void OptionsNamedFirst() { var a = Convert.ToBase64String(options: o, inArray: new byte[] { 0x0D }); }
            void SpanOptionsReversed() { var a = Convert.ToBase64String(options: o, bytes: [0x0E]); var b = Convert.ToBase64String(bytes: [0x0F]); }
            void SizedZero() { var a = Convert.ToBase64String(new byte[0u]); }
            void Widths() { var a = Convert.ToBase64String([(byte)0u, 0x05L, 7UL, 255, 1u]); var b = Convert.ToBase64String([256, 1]); }
        #if WINDOWS
            void OnlyOnWindows() { var a = Convert.ToBase64String([0x0B]); }
        #endif
        }
        """;

    private static readonly string[] ExpectedSourceVectors =
    [
        "N.Samples.First:00", "N.Samples.First:04 00 10 00",
        "N.Samples.Second:01", "N.Samples.Second:04 00 10 00",
        "N.Samples.Third:00 01", "N.Samples.Third:02",
        "N.Samples.Fourth:01 02 03",
        "N.Samples.Field:03",
        "N.Samples.Empty:<empty>",
        "N.Samples.Strings:<undecodable>", "N.Samples.Strings:<empty>",
        "N.Samples.Offsets:<unsupported>",
        "N.Samples.Options:04 00 10 00",
        "N.Samples.OptionsInVariable:0C",
        "N.Samples.OptionsNamedFirst:0D",
        "N.Samples.SpanOptionsReversed:0E", "N.Samples.SpanOptionsReversed:0F",
        "N.Samples.SizedZero:<empty>",
        "N.Samples.Widths:00 05 07 FF 01",
        "N.Samples.OnlyOnWindows:0B",
    ];

    private static readonly string[] ExpectedJsonVectors = ["01 02 03", "04 00 10 00", EmptyPayload, UndecodablePayload];

    [Test]
    public static void CommandFixtureLiterals_AreCompleteFramesOrNamedNegativeVectors()
    {
        var vectors = FindVectors(FindRepositoryRoot()).ToList();

        var unexpected = Unexpected(vectors, NamedNegativeVectors, out var used);
        var stale = NamedNegativeVectors.Keys.Where(key => !used.Contains(key))
            .Select(key => $"{key.File} {key.Type}.{key.Member}: [{key.Hex}] is listed but no longer used").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unexpected, Is.Empty);
            Assert.That(stale, Is.Empty);
        }
    }

    [Test]
    public static void Parser_FindsNestedCollectionsEmptyUndecodableOffsetAndWiderLiteralCasesAndWindowsOnlyCode()
    {
        var found = ParseSource("Test/Samples.cs", NestedSample).Select(vector => $"{vector.Type}.{vector.Member}:{vector.Hex}").ToList();

        Assert.That(found, Is.EquivalentTo(ExpectedSourceVectors));
    }

    [Test]
    public static void Parser_DoesNotReportAnEmptyListOfCommandsOrNonLiteralArguments()
    {
        var found = ParseSource("Test/Samples.cs", """
            class Samples
            {
                void Quiet() { var a = CreateCommandWorkflow([]); var b = Convert.ToBase64String([.. frame]); var c = Convert.ToBase64String(Build()); }
            }
            """).ToList();

        Assert.That(found, Is.Empty);
    }

    [Test]
    public static void Parser_FindsNestedJsonProperty()
    {
        var found = ParseJson("Test/solution.json", """{ "a": [ { "action": { "bytesBase64": "AQID" } } ], "bytesBase64": "BAAQAA==", "b": { "bytesBase64": "" }, "c": { "bytesBase64": "!!!" } }""").Select(vector => vector.Hex).ToList();

        Assert.That(found, Is.EqualTo(ExpectedJsonVectors));
    }

    [Test]
    public static void Exemptions_AreScopedToTheNamedMember()
    {
        var vectors = ParseSource("Test/Samples.cs", """
            namespace N;
            class Samples
            {
                void Allowed() { var workflow = CreateCommandWorkflow([[0x00]]); }
                void SameBytesElsewhere() { var workflow = CreateCommandWorkflow([[0x00]]); }
                void Complete() { var workflow = CreateCommandWorkflow([[4, 0, 16, 0]]); }
            }
            """).ToList();
        var allowed = new Dictionary<ExemptionKey, string> { [new("Test/Samples.cs", "N.Samples", "Allowed", "00")] = "negative vector" };

        var unexpected = Unexpected(vectors, allowed, out var used);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unexpected, Has.Count.EqualTo(1));
            Assert.That(unexpected[0], Does.Contain("SameBytesElsewhere"));
            Assert.That(used, Is.EqualTo(new[] { new ExemptionKey("Test/Samples.cs", "N.Samples", "Allowed", "00") }));
        }
    }

    [Test]
    public static void Exemptions_DoNotLeakToTheSameMethodNameInAnotherClassOrTheSameFileNameInAnotherDirectory()
    {
        const string Source = """
            namespace N;
            class First { void Method() { var a = CreateCommandWorkflow([[0x00]]); } }
            class Second { void Method() { var a = CreateCommandWorkflow([[0x00]]); } }
            """;
        var vectors = ParseSource("Test/A/Samples.cs", Source).Concat(ParseSource("Test/B/Samples.cs", Source)).ToList();
        var allowed = new Dictionary<ExemptionKey, string> { [new("Test/A/Samples.cs", "N.First", "Method", "00")] = "negative vector" };

        var unexpected = Unexpected(vectors, allowed, out var used);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(used, Has.Count.EqualTo(1));
            Assert.That(unexpected, Has.Count.EqualTo(3));
            Assert.That(unexpected, Has.None.Contains("Test/A/Samples.cs N.First.Method"));
        }
    }

    [Test]
    public static void Exemptions_CanNameEmptyUndecodableAndUnsupportedPayloads()
    {
        var vectors = ParseSource("Test/Samples.cs", """
            class Samples
            {
                void Intentional() { var a = Convert.ToBase64String([]); }
            }
            """).ToList();
        var allowed = new Dictionary<ExemptionKey, string> { [new("Test/Samples.cs", "Samples", "Intentional", EmptyPayload)] = "empty payload on purpose" };

        var unexpected = Unexpected(vectors, allowed, out _);

        Assert.That(unexpected, Is.Empty);
    }

    private static List<string> Unexpected(
        IEnumerable<FixtureVector> vectors,
        Dictionary<ExemptionKey, string> allowed,
        out HashSet<ExemptionKey> used)
    {
        used = [];
        var unexpected = new List<string>();
        foreach (var vector in vectors)
        {
            var isMarker = vector.Hex.StartsWith('<');
            if (!isMarker && Z21Command.IsCompleteFrameSequence(FrameTestData.Hex(vector.Hex)))
                continue;

            var key = new ExemptionKey(vector.File, vector.Type, vector.Member, vector.Hex);
            if (allowed.ContainsKey(key))
            {
                used.Add(key);
                continue;
            }

            var what = isMarker ? $"has an {vector.Hex} payload" : $"[{vector.Hex}] is not a complete Z21 frame";
            unexpected.Add($"{vector.File} {vector.Type}.{vector.Member}: {what}; use a real frame such as 04 00 10 00 or list it as a negative vector of that test");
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

    /// <summary>Parses the source without and with the <c>WINDOWS</c> symbol and merges the records (identical records collapse).</summary>
    private static IEnumerable<FixtureVector> ParseSource(string file, string source) =>
        ParseSource(file, source, []).Concat(ParseSource(file, source, ["WINDOWS"])).Distinct();

    private static IEnumerable<FixtureVector> ParseSource(string file, string source, string[] symbols)
    {
        var options = CSharpParseOptions.Default.WithPreprocessorSymbols(symbols);
        var root = CSharpSyntaxTree.ParseText(source, options).GetRoot();

        foreach (var assignment in root.DescendantNodes().OfType<AssignmentExpressionSyntax>())
        {
            if (NameOf(assignment.Left) != "BytesBase64"
                || assignment.Right is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal)
            {
                continue;
            }

            yield return new FixtureVector(file, TypeOf(assignment), MemberOf(assignment), Describe(literal.Token.ValueText));
        }

        foreach (var call in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = NameOf(call.Expression);
            if (!ScannedInvocations.Contains(name))
                continue;

            var arguments = call.ArgumentList.Arguments;
            SyntaxNode scanned = call.ArgumentList;
            if (name == "ToBase64String" && arguments.Count > 1)
            {
                // One- and two-argument overloads take the whole payload (the second argument is the formatting options);
                // the offset and length overloads (3 or 4 arguments) are not evaluated.
                if (arguments.Count == 2)
                {
                    scanned = arguments.FirstOrDefault(argument => argument.NameColon?.Name.Identifier.Text is "inArray" or "bytes") ?? arguments[0];
                }
                else
                {
                    if (ContainsLiteralArray(call.ArgumentList))
                        yield return new FixtureVector(file, TypeOf(call), MemberOf(call), UnsupportedPayload);
                    continue;
                }
            }

            // An empty list of commands is not a payload; an empty direct payload or an empty inner vector is.
            foreach (var bytes in NumericVectors(scanned, topLevelMayBeEmpty: name == "ToBase64String"))
                yield return new FixtureVector(file, TypeOf(call), MemberOf(call), bytes.Length == 0 ? EmptyPayload : Format(bytes));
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
                            && property.Value.ValueKind == JsonValueKind.String)
                        {
                            found.Add(new FixtureVector(file, string.Empty, string.Empty, Describe(property.Value.GetString())));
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

    /// <summary>
    /// Every array or collection literal below <paramref name="node"/> whose elements are all integral literals in byte
    /// range. An empty literal is returned (as an empty array) when it is nested in another literal, or when
    /// <paramref name="topLevelMayBeEmpty"/> says an empty outermost literal is itself a payload.
    /// </summary>
    private static IEnumerable<byte[]> NumericVectors(SyntaxNode node, bool topLevelMayBeEmpty)
    {
        foreach (var descendant in node.DescendantNodesAndSelf())
        {
            var elements = descendant switch
            {
                CollectionExpressionSyntax collection => collection.Elements.Select(element => (element as ExpressionElementSyntax)?.Expression).ToList(),
                ArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions.Cast<ExpressionSyntax?>().ToList(),
                ArrayCreationExpressionSyntax creation => EmptyArrayCreation(creation) ? [] : null,
                ImplicitArrayCreationExpressionSyntax { Initializer: { } initializer } => initializer.Expressions.Cast<ExpressionSyntax?>().ToList(),
                _ => null,
            };

            if (elements is null)
                continue;

            if (elements.Count == 0)
            {
                if (topLevelMayBeEmpty || IsNestedInLiteral(descendant, node))
                    yield return [];

                continue;
            }

            if (TryNumbers(elements, out var bytes))
                yield return bytes;
        }
    }

    private static bool EmptyArrayCreation(ArrayCreationExpressionSyntax creation) =>
        creation.Type.RankSpecifiers.Count == 1
        && creation.Type.RankSpecifiers[0].Sizes is [LiteralExpressionSyntax size]
        && TryIntegral(size.Token.Value, out var length)
        && length == 0;

    private static bool ContainsLiteralArray(SyntaxNode node) =>
        node.DescendantNodes().Any(descendant => descendant is CollectionExpressionSyntax or ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax);

    private static bool IsNestedInLiteral(SyntaxNode candidate, SyntaxNode scanRoot) =>
        candidate.Ancestors().TakeWhile(ancestor => ancestor != scanRoot.Parent)
            .Any(ancestor => ancestor is CollectionExpressionSyntax or ArrayCreationExpressionSyntax or ImplicitArrayCreationExpressionSyntax);

    /// <summary>Converts the elements when every one is an integral literal 0-255 (a spread or any other expression fails).</summary>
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
                || !TryIntegral(literal.Token.Value, out var number)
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

    private static bool TryIntegral(object? value, out long number)
    {
        switch (value)
        {
            case int i:
                number = i;
                return true;
            case uint u:
                number = u;
                return true;
            case long l:
                number = l;
                return true;
            case ulong ul when ul <= long.MaxValue:
                number = (long)ul;
                return true;
            default:
                number = 0;
                return false;
        }
    }

    private static string NameOf(ExpressionSyntax expression) => expression switch
    {
        MemberAccessExpressionSyntax access => access.Name.Identifier.Text,
        IdentifierNameSyntax identifier => identifier.Identifier.Text,
        GenericNameSyntax generic => generic.Identifier.Text,
        _ => string.Empty,
    };

    private static string TypeOf(SyntaxNode node)
    {
        var types = node.Ancestors().OfType<BaseTypeDeclarationSyntax>().Select(type => type.Identifier.Text).Reverse();
        var namespaces = node.Ancestors().OfType<BaseNamespaceDeclarationSyntax>().Select(ns => ns.Name.ToString()).Reverse();
        return string.Join('.', namespaces.Concat(types));
    }

    private static string MemberOf(SyntaxNode node) => node.Ancestors().OfType<MemberDeclarationSyntax>().FirstOrDefault() switch
    {
        MethodDeclarationSyntax method => method.Identifier.Text,
        PropertyDeclarationSyntax property => property.Identifier.Text,
        FieldDeclarationSyntax field => field.Declaration.Variables[0].Identifier.Text,
        ConstructorDeclarationSyntax constructor => constructor.Identifier.Text,
        _ => "<type>",
    };

    /// <summary>Decodes a Base64 literal into hex, or into the <c>&lt;empty&gt;</c> / <c>&lt;undecodable&gt;</c> marker.</summary>
    private static string Describe(string? base64)
    {
        if (string.IsNullOrWhiteSpace(base64))
            return EmptyPayload;

        try
        {
            var bytes = Convert.FromBase64String(base64);
            return bytes.Length == 0 ? EmptyPayload : Format(bytes);
        }
        catch (FormatException)
        {
            return UndecodablePayload;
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

    /// <summary>One byte literal, located by repository-relative file, qualified type and member.</summary>
    private sealed record FixtureVector(string File, string Type, string Member, string Hex);

    /// <summary>Identifies one named negative vector.</summary>
    private sealed record ExemptionKey(string File, string Type, string Member, string Hex);
}
