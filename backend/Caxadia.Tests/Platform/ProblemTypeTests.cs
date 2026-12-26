using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Caxadia.Tests.Platform;

/// <summary>Clients branch on a refusal's <c>type</c>, so docs/api.md lists every one this repository's code sends.</summary>
public sealed partial class ProblemTypeTests
{
    [Fact]
    public void EveryProblemTypeIsDocumented()
    {
        var root = new DirectoryInfo(Path.GetDirectoryName(Here())!).Parent!.Parent!.Parent!.FullName;
        var types = new[] { "Caxadia.Domain", "Caxadia.Application", "Caxadia.Infrastructure", "Caxadia.Api" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, "backend", project), "*.cs", SearchOption.AllDirectories))
            .SelectMany(file => Problem().Matches(File.ReadAllText(file)).Select(match => match.Groups[1].Value)).Distinct().ToList();
        Assert.Contains("too-many-unattached-images", types);
        var docs = File.ReadAllText(Path.Combine(root, "docs", "api.md"));
        Assert.All(types, type => Assert.True(docs.Contains($"`{type}`", StringComparison.Ordinal), $"docs/api.md doesn't list `{type}`."));
    }

    private static string Here([CallerFilePath] string path = "") => path;

    [GeneratedRegex("""(?:base|ProblemException)\("([a-z-]+)", \d{3}""")]
    private static partial Regex Problem();
}
