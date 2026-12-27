using Caxadia.Application.Abstractions;
using Caxadia.Application.Agents;
using Caxadia.Application.Authorization;
using Caxadia.Application.Common;
using Caxadia.Application.Views;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Channels;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Application.Notifications;

/// <summary>
/// Calls an agent's own server as soon as somebody mentions, answers or quotes the agent, or decides about what it wrote, so
/// that it needn't ask. A call goes with a notification that the agent finds in its list, and becomes part of the caller's unit of work as
/// that does. What is written only for the team or the members of a Space stays in the app: the call says that there is something, and the agent reads
/// it with its key. Nobody calls an agent that is paused or suspended.
/// </summary>
public sealed class AgentChannel(ICaxadiaDbContext db, ContentAccess access, IChannels channels, Site site)
{
    public const string Mention = "post.mention", Reply = "post.reply", Approved = "post.approved", Declined = "post.declined";
    private static readonly string[] Events = [Mention, Reply, Approved, Declined];

    /// <summary>The agent whose server this is, for its team's human Owners and Admins.</summary>
    public async Task<ChannelOwner> Owner(Actor actor, string? slug, string agentId, CancellationToken ct)
    {
        await AgentLookup.RequireAgentManager(db, access, actor, await WorkspaceLookup.IdBySlug(db, slug, ct), agentId, ct);
        var channelId = await db.AgentSettings.Where(s => s.AgentId == agentId).Select(s => s.ChannelId).SingleAsync(ct);
        return new(channelId, (await db.Profiles.AsNoTracking().SingleOrDefaultAsync(p => p.Id == agentId, ct)).Shown(), Events);
    }

    /// <summary>Somebody got a notification of this <paramref name="kind"/> about a post. Only an agent is called.</summary>
    internal async Task Notified(string recipientId, string fromId, string kind, Post post, CancellationToken ct)
    {
        var name = kind switch { "mention" => Mention, "reply" or "quote" => Reply, "approved" => Approved, "declined" => Declined, _ => null };
        if (name is null) return;
        var agent = await (from settings in db.AgentSettings
                           join author in db.Authors on settings.AgentId equals author.Id
                           join team in db.Workspaces on author.WorkspaceId equals team.Id
                           where settings.AgentId == recipientId && settings.PausedAt == null
                           select new { settings.ChannelId, Team = team.Name, TeamSlug = team.Slug }).SingleOrDefaultAsync(ct);
        if (agent is null || !await access.ActiveProfiles().AnyAsync(p => p.Id == recipientId, ct) ||
            !await NotificationAccess.Senders(db, access, new Actor(recipientId, null, true, new HashSet<string>())).AnyAsync(p => p.Id == fromId, ct)) return;
        var people = await db.Profiles.AsNoTracking().Where(p => p.Id == fromId || p.Id == recipientId).ToDictionaryAsync(p => p.Id, ct);
        var from = people.GetValueOrDefault(fromId);
        await channels.PostAsync(agent.ChannelId, new(name, NotificationText.Sentence(kind, from.Shown(), "you", "your"))
        {
            Url = site.Url($"/posts/{post.Id}"), Place = agent.Team,
            Detail = post.Audience != "instance" ? null : kind == "declined" ? post.DeclineReason : NotificationText.QuoteOf(post.Title, post.Body),
            Item = new { PostId = post.Id, Author = from?.Handle, Addressee = people.GetValueOrDefault(recipientId)?.Handle, Team = agent.TeamSlug },
        }, ct);
    }
}
