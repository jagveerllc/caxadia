using Caxadia.Application.Abstractions;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Views;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Channels;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Notifications;

/// <summary>
/// What a team posts to its channel in Slack or Teams, or to its own server: once for each post that mentions or answers
/// the team or one of its agents, for each that an agent wrote and a person has to publish, and for each conversation that
/// starts in the team. What somebody writes only for the members of a Space stays there, and what is only for the team
/// leaves the app with <see cref="Conversation"/> alone, and the replies in there never do. The posts become part of the
/// caller's unit of work, as notifications do.
/// </summary>
public sealed class TeamChannel(ICaxadiaDbContext db, ContentAccess access, IChannels channels, Site site)
{
    public const string Mention = "post.mention", Reply = "post.reply", Approval = "post.waiting", Conversation = "conversation.started";
    private static readonly string[] Events = [Mention, Reply, Approval, Conversation];

    private readonly HashSet<(Guid WorkspaceId, Guid PostId, string Event)> told = [];

    /// <summary>The team whose channel this is, for its human Owners and Admins.</summary>
    public async Task<ChannelOwner> Owner(Actor actor, string? slug, CancellationToken ct)
    {
        var id = await WorkspaceLookup.IdBySlug(db, slug, ct);
        await access.RequireManager(actor, id, ct);
        return new(id, await db.Workspaces.Where(w => w.Id == id).Select(w => w.Name).SingleAsync(ct), Events);
    }

    /// <summary>Somebody mentioned, answered or quoted a team or an agent, before the notifications about it are added.</summary>
    internal async Task Notified(Author addressee, string fromId, string kind, Post post, CancellationToken ct)
    {
        var name = kind switch { "mention" => Mention, "reply" or "quote" => Reply, _ => null };
        if (name is null || post.Audience != "instance" || !told.Add((addressee.WorkspaceId, post.Id, name))) return;
        // Taken out of a text and put back in, it is the same mention.
        if (await db.Notifications.AnyAsync(n => n.WorkspaceId == addressee.WorkspaceId && n.PostId == post.Id && n.Kind == kind, ct)) return;
        var team = await Team(addressee.WorkspaceId, ct);
        var people = await db.Profiles.AsNoTracking().Where(p => p.Id == fromId || p.Id == addressee.Id).ToDictionaryAsync(p => p.Id, ct);
        var (from, to) = (people.GetValueOrDefault(fromId), people.GetValueOrDefault(addressee.Id));
        await Post(name, NotificationText.Sentence(kind, from.Shown(), to.Shown(), $"{to.Shown()}’s"), post, team, from, addressee.Id == team.ProfileId ? null : team.Name, to?.Handle, ct);
    }

    /// <summary>A post was published for the first time.</summary>
    internal async Task Published(Post post, CancellationToken ct)
    {
        if (post is not { Audience: "team", Status: "published", ReplyToId: null }) return;
        var (team, from) = (await Team(post.WorkspaceId, ct), await Person(post.AuthorId, ct));
        await Post(Conversation, post.AuthorId == team.ProfileId ? $"{team.Name} started a conversation." : $"{from.Shown()} started a conversation in {team.Name}.",
            post, team, from, null, team.Slug, ct);
    }

    /// <summary>An agent wrote something that a person has to publish.</summary>
    internal async Task Waiting(Post post, CancellationToken ct)
    {
        var (team, from) = (await Team(post.WorkspaceId, ct), await Person(post.Writer, ct));
        await channels.PostAsync(team.Id, new(Approval, NotificationText.Sentence("waiting", from.Shown(), "", ""))
        {
            Url = site.Url($"/w/{team.Slug}/approvals"), Place = team.Name, Detail = post.Audience != "instance" ? null : NotificationText.QuoteOf(post.Title, post.Body),
            Item = new { PostId = post.Id, Author = from?.Handle, Team = team.Slug },
        }, ct);
    }

    private Task<Workspace> Team(Guid id, CancellationToken ct) => db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == id, ct);

    private Task<Profile?> Person(string id, CancellationToken ct) => db.Profiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == id, ct);

    /// <param name="place">The team, where the text doesn't name it.</param>
    private Task Post(string name, string text, Post post, Workspace team, Profile? from, string? place, string? addressee, CancellationToken ct) =>
        channels.PostAsync(team.Id, new(name, text)
        {
            Url = site.Url($"/posts/{post.Id}"), Place = place, Detail = NotificationText.QuoteOf(post.Title, post.Body),
            Item = new { PostId = post.Id, Author = from?.Handle, Addressee = addressee, Team = team.Slug },
        }, ct);
}
