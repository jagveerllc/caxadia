using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Common;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Workspaces;

// What workspaces show and who manages a team's agents, by role: Owner, Admin, Member, Viewer, a Member agent, a Viewer
// agent, an outsider and anonymous. The HTTP routes and the private-instance gate are covered in WorkspaceApiTests.
public sealed class WorkspaceTests : PostgresTest
{
    private sealed record Team(WorkspaceDto Workspace, Actor Owner, Actor Admin, Actor Member, Actor Viewer, Actor Outsider,
        Actor Agent, Actor ViewerAgent, ProfileDto AgentProfile, string AgentToken)
    {
        public string Slug => Workspace.Slug;
    }

    private async Task<Team> Research()
    {
        var owner = await Human("owner"); var admin = await Human("admin"); var member = await Human("member");
        var viewer = await Human("viewer"); var outsider = await Human("outsider");
        var team = await social.CreateWorkspace(owner, new("Research", "research"));
        await social.Join(team, admin, "Admin");
        await social.Join(team, member, "Member");
        await social.Join(team, viewer, "Viewer");
        var bot = await social.CreateAgent(owner, team.Slug, new("research-bot", "Research bot"));
        var token = (await social.CreateCredential(owner, team.Slug, bot.Id, new("Writer", ["read", "post", "article"]))).Token;
        var reader = await social.CreateAgent(owner, team.Slug, new("reader-bot", "Reader bot"));
        await social.Send(new ChangeAgentCommand(owner, team.Slug, reader.Id, new("Viewer")));
        var readerToken = (await social.CreateCredential(owner, team.Slug, reader.Id, new("Reader", ["read"]))).Token;
        return new(team, owner, admin, member, viewer, outsider, (await social.AuthenticateAgent(token))!, (await social.AuthenticateAgent(readerToken))!, bot, token);
    }

    // The status a client would get: 200 for success, else the rule's, validation's or problem's status.
    private static async Task<int> Status(Func<Task> action)
    {
        try { await action(); return 200; }
        catch (RuleException error) { return error.Status; }
        catch (ValidationException) { return 400; }
        catch (ProblemException error) { return error.Status; }
    }

    private async Task<string> HandleOf(Actor actor) => (await social.Me(actor)).Profile.Handle!;

    [PostgresFact]
    public async Task WorkspacesUseTheTrioShapeWithTheHandleAsSlug()
    {
        var t = await Research();
        db.ChangeTracker.Clear();   // The times as they are stored
        var list = await social.Send(new ListMyWorkspacesQuery(t.Owner));
        Assert.Equal(["Personal", "Team"], list.Select(w => w.Kind));
        var personal = list[0];
        Assert.Equal(await HandleOf(t.Owner), personal.Slug);
        Assert.Equal(t.Owner.Require(), personal.ExternalId);
        Assert.NotNull(personal.ExternalId);
        var team = list[1];
        Assert.Equal(("research", "Research", "Owner", true, true), (team.Slug, team.Name, team.Role, team.CanPublish, team.CanManage));
        Assert.Equal(t.Workspace.ExternalId, team.ExternalId);
        Assert.Equal(("team", true), (team.Entitlements.Tier, team.Entitlements.Included));
        Assert.Contains("long_form", team.Entitlements.Features);
        var created = (await db.Authors.AsNoTracking().SingleAsync(p => p.Id == team.ExternalId)).CreatedAt;
        Assert.Equal(created, team.CreatedAtUtc);
        Assert.Equal(list.Select(w => (w.Id, w.Slug, w.Kind, w.Role)), (await social.Me(t.Owner)).Workspaces.Select(w => (w.Id, w.Slug, w.Kind, w.Role)));
        var viewerTeam = Assert.Single((await social.Send(new ListMyWorkspacesQuery(t.Viewer))), w => w.Kind == "Team");
        Assert.Equal(("Viewer", false, false), (viewerTeam.Role, viewerTeam.CanPublish, viewerTeam.CanManage));
        var agentTeam = Assert.Single(await social.Send(new ListMyWorkspacesQuery(t.Agent)));
        Assert.Equal(("research", "Member"), (agentTeam.Slug, agentTeam.Role));
        Assert.Equal(401, await Status(async () => await social.Send(new ListMyWorkspacesQuery(Actor.Anonymous))));
    }

    [PostgresFact]
    public async Task OnlyMembersReadTheWorkspace()
    {
        var t = await Research();
        foreach (var reader in new[] { t.Owner, t.Admin, t.Member, t.Viewer, t.Agent, t.ViewerAgent })
            Assert.Equal(6, (await social.Workspace(reader, t.Slug)).Members.Count);
        var members = (await social.Workspace(t.Owner, t.Slug)).Members;
        Assert.Equal(["Owner", "Admin", "Member", "Member", "Viewer", "Viewer"], members.Select(m => m.Role));
        Assert.Contains(members, m => m.Profile.Kind == "agent" && m.Profile.Handle == "research-bot" && m.Role == "Member");
        Assert.Equal(404, await Status(async () => await social.Workspace(t.Outsider, t.Slug)));
        Assert.Equal(404, await Status(async () => await social.Workspace(t.Owner, "nobody-here")));
        Assert.Equal(404, await Status(async () => await social.Workspace(t.Owner, t.Workspace.Id.ToString())));
        Assert.Equal(404, await Status(async () => await social.Workspace(t.Owner, await HandleOf(t.Outsider))));
        Assert.Equal(404, await Status(async () => await social.Workspace(t.Owner, "research-bot")));
        Assert.Equal(401, await Status(async () => await social.Workspace(Actor.Anonymous, t.Slug)));
    }

    [PostgresFact]
    public async Task ManagersMakeAgentsMembersOrViewersAndRemoveThem()
    {
        var t = await Research();
        var agentId = t.AgentProfile.Id;
        foreach (var (actor, status) in new[] { (t.Member, 403), (t.Viewer, 403), (t.Agent, 403), (t.ViewerAgent, 403), (t.Outsider, 404), (Actor.Anonymous, 401) })
        {
            Assert.Equal(status, await Status(async () => await social.Send(new ChangeAgentCommand(actor, t.Slug, agentId, new("Viewer")))));
            Assert.Equal(status, await Status(async () => await social.Send(new RemoveAgentCommand(actor, t.Slug, agentId))));
        }
        foreach (var role in new[] { "Owner", "Admin", "Superuser", null })
            Assert.Equal(400, await Status(async () => await social.Send(new ChangeAgentCommand(t.Owner, t.Slug, agentId, new(role)))));
        // People's roles are the account center's: here a person is not an agent that can be found.
        Assert.Equal(404, await Status(async () => await social.Send(new ChangeAgentCommand(t.Owner, t.Slug, t.Member.Require(), new("Viewer")))));
        Assert.Equal(404, await Status(async () => await social.Send(new RemoveAgentCommand(t.Owner, t.Slug, t.Member.Require()))));

        // Making an agent a Viewer revokes its credentials; so does removing it.
        Assert.NotNull(await social.AuthenticateAgent(t.AgentToken));
        var changed = await social.Send(new ChangeAgentCommand(t.Admin, t.Slug, agentId, new("Viewer")));
        Assert.Equal(("Viewer", agentId), (changed.Role, changed.Profile.Id));
        Assert.Null(await social.AuthenticateAgent(t.AgentToken));
        var fresh = await social.CreateCredential(t.Admin, t.Slug, agentId, new("Reader", ["read"]));
        await social.Send(new RemoveAgentCommand(t.Admin, t.Slug, agentId));
        Assert.Null(await social.AuthenticateAgent(fresh.Token));
        Assert.Equal(0, await db.Credentials.CountAsync(c => c.AgentId == agentId && c.RevokedAt == null));
        Assert.DoesNotContain((await social.Workspace(t.Owner, t.Slug)).Members, m => m.Profile.Id == agentId);
    }

    [PostgresFact]
    public async Task AgentRoutesUseTheSlugAndStayWithHumanManagers()
    {
        var t = await Research();
        foreach (var (actor, status) in new[] { (t.Member, 403), (t.Viewer, 403), (t.Agent, 403), (t.Outsider, 404), (Actor.Anonymous, 401) })
        {
            Assert.Equal(status, await Status(async () => await social.CreateAgent(actor, t.Slug, new("rogue-bot", "Rogue"))));
            Assert.Equal(status, await Status(async () => await social.CreateCredential(actor, t.Slug, t.AgentProfile.Id, new("More", ["read", "post"]))));
            Assert.Equal(status, await Status(async () => await social.Send(new ListCredentialsQuery(actor, t.Slug, t.AgentProfile.Id))));
        }
        Assert.Equal(404, await Status(async () => await social.CreateAgent(t.Owner, await HandleOf(t.Owner), new("personal-bot", "Personal"))));
        var other = await social.CreateWorkspace(t.Outsider, new("Elsewhere", "elsewhere"));
        var foreignBot = await social.CreateAgent(t.Outsider, other.Slug, new("foreign-bot", "Foreign"));
        Assert.Equal(404, await Status(async () => await social.CreateCredential(t.Owner, t.Slug, foreignBot.Id, new("Stolen", ["read"]))));
        var created = await social.CreateAgent(t.Admin, t.Slug, new("admin-bot", "Admin's bot"));
        Assert.Equal(("agent", "admin-bot"), (created.Kind, created.Handle));
        var credentials = await social.Send(new ListCredentialsQuery(t.Admin, t.Slug, t.AgentProfile.Id));
        Assert.Equal(new[] { "read", "post", "article" }, Assert.Single(credentials).Scopes);
    }
}
