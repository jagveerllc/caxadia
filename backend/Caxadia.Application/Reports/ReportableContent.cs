using System.Globalization;
using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Media;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Reports;

/// <summary>
/// What people can report here: posts, replies and articles (all <c>post</c>), and Spaces for what their page says. Reports of people, teams and agents are the shared
/// packages'. Accounts has the queue, the moderators and the appeals. A copy of what the person sees goes there, and the
/// decision comes back.
/// </summary>
public sealed class ReportableContent(ICaxadiaDbContext db, ContentAccess access, MediaStore media, IImageProcessor images, Site site) : IReportableContent
{
    private const string Post = "post", Space = "space";

    private const int MaxImages = 4;
    private const int MaxImageBytes = 300 * 1024;
    private const long MaxImagePixels = 100_000_000;   // They were smaller when they were uploaded
    private static readonly int[] ImageSides = [800, 360];

    public async Task<ReportedItem?> CopyAsync(string kind, string id, string reporterSub, CancellationToken ct)
    {
        if (kind is not (Post or Space) || !Guid.TryParse(id, out var itemId) ||
            await access.People().Where(p => p.Subject == reporterSub).Select(p => p.Id).SingleOrDefaultAsync(ct) is not { } reporterId)
            return null;
        var reporter = new Actor(reporterId, reporterSub, false, new HashSet<string>());
        return kind == Space ? await CopySpace(itemId, reporter, ct) : await CopyPost(itemId, reporter, ct);
    }

    public async Task SetHiddenAsync(ReportDecision decision, CancellationToken ct)
    {
        if (!Guid.TryParse(decision.ItemId, out var id)) return;
        DateTimeOffset? hidden = decision.Hidden ? decision.DecidedAt.ToUniversalTime() : null;
        if (decision.Kind == Post && await db.Posts.SingleOrDefaultAsync(p => p.Id == id, ct) is { } post) post.HiddenAt = hidden;
        if (decision.Kind == Space && await db.Spaces.SingleOrDefaultAsync(s => s.Id == id, ct) is { } space) space.HiddenAt = hidden;
    }

    // What a team writes for its members only is the team's own business.
    private async Task<ReportedItem?> CopyPost(Guid id, Actor reporter, CancellationToken ct)
    {
        var visible = await access.ModeratedPosts(reporter, ct);
        if (await visible.SingleOrDefaultAsync(p => p.Id == id && p.Audience != "team", ct) is not { } post) return null;
        var attached = await db.MediaObjects.Where(m => m.PostId == id && !m.OfLink && m.DeletedAt == null).OrderBy(m => m.Position).Take(MaxImages).ToListAsync(ct);
        return new ReportedItem(Post, id.ToString(), Version(post.EditedAt ?? post.PublishedAt ?? post.CreatedAt), site.Url($"/{(post.Kind == "article" ? "articles" : "posts")}/{id}"))
        {
            Author = await Owner(await db.Authors.Where(a => a.Id == post.AuthorId).Select(a => a.WorkspaceId).SingleAsync(ct), ct),
            Title = post.Title,
            Text = post.Body,
            Context = post.ReplyToId is { } replyTo ? await visible.Where(p => p.Id == replyTo && p.Audience != "team").Select(p => p.Body).SingleOrDefaultAsync(ct) : null,
            Images = await Copy(attached, ct),
        };
    }

    // A Space has no time of its last change, so its version is what it says.
    private async Task<ReportedItem?> CopySpace(Guid id, Actor reporter, CancellationToken ct)
    {
        if (await access.VisibleSpaces(reporter).SingleOrDefaultAsync(s => s.Id == id, ct) is not { } space) return null;
        var text = $"{space.Description}\n\n{space.Rules}".Trim();
        return new ReportedItem(Space, id.ToString(), Hashing.Sha256($"{space.Name}\n{text}")[..16], site.Url($"/s/{space.Slug}"))
        {
            Author = await Owner(space.WorkspaceId, ct), Title = space.Name, Text = text,
        };
    }

    // The person whose Personal workspace it is, or the team.
    private async Task<ReportedAuthor> Owner(Guid workspaceId, CancellationToken ct) =>
        await db.Authors.Where(a => a.WorkspaceId == workspaceId && a.Kind == ProfileKinds.Person).Select(a => a.Subject).SingleOrDefaultAsync(ct) is { } sub ? new(Sub: sub)
            : new(WorkspaceId: await db.Workspaces.Where(w => w.Id == workspaceId).Select(w => w.ProfileId).SingleAsync(ct));

    private static string Version(DateTimeOffset time) => time.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);

    // Small enough for the report. One that can't be read or stays too large is left out: the text is reported anyway.
    private async Task<IReadOnlyList<ReportedImage>> Copy(IReadOnlyList<MediaObject> found, CancellationToken ct)
    {
        var copies = new List<ReportedImage>();
        foreach (var item in found)
            try
            {
                if (await Shrink(item, ct) is { } copy) copies.Add(new ReportedImage(copy.ContentType, copy.Content));
            }
            catch (ProblemException)
            {
            }
        return copies;
    }

    private async Task<ProcessedImage?> Shrink(MediaObject item, CancellationToken ct)
    {
        await using var stored = await media.OpenReadAsync(item, ct);
        using var bytes = new MemoryStream();
        await stored.CopyToAsync(bytes, ct);
        foreach (var side in ImageSides)
            if (await images.ProcessAsync(bytes.ToArray(), new ImageLimits(side, MaxImagePixels), ct) is { Content.Length: <= MaxImageBytes } small) return small;
        return null;
    }
}
