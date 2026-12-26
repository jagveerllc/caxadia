using Caxadia.Application.Agents;
using Caxadia.Domain;

namespace Caxadia.Application.Media;

/// <summary>Checks shared by the media commands (and the upload endpoints, before they read a body).</summary>
public static class MediaRules
{
    /// <summary>
    /// A signed-in human, or an agent credential that may post, publish
    /// articles or write drafts: the uploader's profile.
    /// </summary>
    public static string RequireUploader(Actor actor)
    {
        var id = actor.Require();
        if (actor.IsDelegated) throw new RuleException(403, "Upload images in the app.");
        if (actor.IsPaused) throw new AgentPausedException();
        if (actor.IsScoped && !actor.Scopes.Contains("post") && !actor.Scopes.Contains("article") && !actor.Scopes.Contains("drafts"))
            throw new RuleException(403, "Credential requires the post, article or drafts scope.");
        return id;
    }

    /// <summary>Alt text, trimmed: null when blank, else 1 to 1,500 characters (grapheme clusters).</summary>
    public static string? AltText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Rules.Text(value, 1, MediaObject.MaxAltTextCharacters, "Alt text");

    public static void RequireSize(byte[] content, MediaOptions settings)
    {
        if (content.LongLength > settings.MaxImageBytes) throw new FileTooLargeException(settings.MaxImageBytes);
        if (content.Length == 0) throw new UnsupportedImageException("The upload is empty.");
    }
}
