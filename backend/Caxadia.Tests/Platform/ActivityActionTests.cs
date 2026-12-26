using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace Caxadia.Tests.Platform;

/// <summary>
/// Everything the server writes to a team's activity has words: in docs/api.md for whoever reads the log over the API, and in
/// the app's sentences, where an action without them shows as its code.
/// </summary>
public sealed partial class ActivityActionTests
{
    [Fact]
    public void EveryActionIsDocumentedAndHasASentenceInTheApp()
    {
        var root = new DirectoryInfo(Path.GetDirectoryName(Here())!).Parent!.Parent!.Parent!.FullName;
        var actions = new[] { "Caxadia.Application", "Caxadia.Infrastructure", "Caxadia.Api" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, "backend", project), "*.cs", SearchOption.AllDirectories))
            .SelectMany(file => Entry().Matches(File.ReadAllText(file)))
            .SelectMany(entry => Action().Matches(entry.Value).Select(action => action.Groups[1].Value)).Distinct().ToList();
        Assert.Contains("key.revoke", actions);
        Assert.Contains("agent.remove.accounts", actions);
        var sentences = File.ReadAllText(Path.Combine(root, "spa", "caxadia", "src", "app", "features", "teams", "activity-text.ts"));
        var docs = File.ReadAllText(Path.Combine(root, "docs", "api.md"));
        docs = docs[docs.IndexOf("### Team activity", StringComparison.Ordinal)..docs.IndexOf("## Spaces", StringComparison.Ordinal)];
        Assert.All(actions, action =>
        {
            Assert.True(sentences.Contains($"case '{action}':", StringComparison.Ordinal), $"activity-text.ts has no words for {action}.");
            // The docs list the actions of one kind as `post.create`, `.edit`, `.approve`.
            Assert.True(docs.Contains($"`{action}`", StringComparison.Ordinal) || docs.Contains($"`{action[action.IndexOf('.')..]}`", StringComparison.Ordinal),
                $"docs/api.md doesn't list {action}.");
        });
    }

    private static string Here([CallerFilePath] string path = "") => path;

    [GeneratedRegex("""AddAudit\([^;]*;|new AuditEntry[^;]*;""")]
    private static partial Regex Entry();

    [GeneratedRegex("\"([a-z]+\\.[a-z][a-z.-]+)\"")]
    private static partial Regex Action();
}
