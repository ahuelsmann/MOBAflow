// Copyright (c) 2026 Andreas Huelsmann. Licensed under MIT. See LICENSE and README.md for details.
namespace Moba.Test.Architecture;

using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

/// <summary>
/// Guards the zero-IO isolation of the automation testbench: its sources must not reference the concrete Z21 client,
/// raw sockets, HTTP clients or the file system.
/// </summary>
[TestFixture]
internal static class AutomationTestbenchIsolationArchitectureTests
{
    private static readonly HashSet<string> BannedTypes = new(StringComparer.Ordinal)
    {
        "Z21",
        "UdpClient",
        "Socket",
        "TcpClient",
        "HttpClient",
        "File",
        "FileStream",
        "Directory",
        "StreamReader",
        "StreamWriter",
        "FileInfo",
        "DirectoryInfo",
        "NetworkStream",
        "WebSocket",
        "Process",
    };

    [Test]
    public static void AutomationTestbenchNamespace_ReferencesNoNetworkOrFileSystemTypes()
    {
        var root = FindRepositoryRoot();
        var directory = Path.Combine(root, "Backend", "Service", "AutomationTestbench");
        var files = Directory.EnumerateFiles(directory, "*.cs", SearchOption.AllDirectories).ToList();
        Assert.That(files, Is.Not.Empty);

        var violations = files
            .SelectMany(file => CSharpSyntaxTree.ParseText(File.ReadAllText(file)).GetRoot()
                .DescendantNodes()
                .OfType<IdentifierNameSyntax>()
                .Where(identifier => BannedTypes.Contains(identifier.Identifier.ValueText))
                .Select(identifier => $"{Path.GetFileName(file)}:{identifier.GetLocation().GetLineSpan().StartLinePosition.Line + 1} uses {identifier.Identifier.ValueText}"))
            .ToList();

        Assert.That(
            violations,
            Is.Empty,
            "The automation testbench must stay zero-IO. Violations: " + string.Join("; ", violations));
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Moba.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Moba.slnx was not found above the test directory.");
    }
}
