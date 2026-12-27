using Caxadia.Application;
using Caxadia.Application.Activity;
using Caxadia.Application.Agents;
using Jagveer.Platform.Runtime.Keys;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Workspaces;

// A team's activity (A1): its audit log as its Owners and Admins read it, naming the actor, the credential it acted
// through (A2) and the target; and its agents' credentials (A3): when each was issued and last used.
public sealed class TeamActivityTests : PostgresTest
{
    private Task<ActivityPageDto> Activity(Actor actor, string slug, string? actorId = null, string? actors = null, Guid? credential = null, string? cursor = null, int limit = 50) =>
        social.Send(new GetTeamActivityQuery(actor, slug, actorId, actors, credential, cursor, limit));

    private async Task<string> Handle(Actor actor) => (await social.Me(actor)).Profile.Handle!;

    private async Task<(Actor Alice, Actor Bob, WorkspaceDto Team, ProfileDto Agent)> Research()
    {
        var alice = await Human("alice"); var bob = await Human("bob");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        await social.Join(team, bob, "Member");
        var agent = await social.CreateAgent(alice, team.Slug, new("research-bot", "Research bot"));
        return (alice, bob, team, agent);
    }

    [PostgresFact]
    public async Task ActivityNamesWhoActedThroughWhichCredentialAndOnWhat()
    {
        var (alice, bob, team, agent) = await Research();
        var issued = await social.CreateCredential(alice, team.Slug, agent.Id, new("Publisher", ["read", "post"]));
        var bot = (await social.AuthenticateAgent(issued.Token))!;
        var post = await social.CreatePost(bot, new(agent.Id, "A first draft of a finding"), null);
        await social.EditPost(bot, post.Id, new UpdatePost("A finding from the agent,\n  spread over lines"));
        var teamPost = await social.CreatePost(alice, new(team.ExternalId, "Posted by a person as the team"), null);
        await social.Send(new ChangeAgentCommand(alice, team.Slug, agent.Id, new("Viewer")));

        var page = await Activity(alice, team.Slug);
        Assert.Equal(["agent.role", "post.create", "post.edit", "post.create", "credential.create", "agent.create"],
            page.Items.Select(i => i.Action));
        Assert.Null(page.NextCursor);

        var byAgent = page.Items[3];
        Assert.Equal(("research-bot", "agent"), (byAgent.Actor!.Handle, byAgent.Actor.Kind));
        Assert.Equal(new ActivityCredentialDto(issued.Id, "agent", "Publisher"), byAgent.Credential);
        Assert.Equal(("post", post.Id, "A finding from the agent, spread over lines", "post"), (byAgent.Target!.Kind, byAgent.Target.Post!.Id, byAgent.Target.Post.Excerpt, byAgent.Target.Post.Kind));
        var byPerson = page.Items[1];
        Assert.Equal((await Handle(alice), (ActivityCredentialDto?)null, teamPost.Id), (byPerson.Actor!.Handle, byPerson.Credential, byPerson.Target!.Post!.Id));
        var credential = page.Items.Single(i => i.Action == "credential.create");
        Assert.Equal(("credential", "research-bot", "Publisher"), (credential.Target!.Kind, credential.Target.Profile!.Handle, credential.Target.Credential!.Name));
        var role = page.Items.Single(i => i.Action == "agent.role");
        Assert.Equal(("profile", "research-bot", "Viewer"), (role.Target!.Kind, role.Target.Profile!.Handle, role.Target.Role));

        // Filters: the agents, one credential, one actor, the people.
        Assert.Equal(["post.edit", "post.create"], (await Activity(alice, team.Slug, actors: "agents")).Items.Select(i => i.Action));
        Assert.Equal(["post.edit", "post.create"], (await Activity(alice, team.Slug, credential: issued.Id)).Items.Select(i => i.Action));
        Assert.Equal(["agent.role", "post.create", "credential.create", "agent.create"], (await Activity(alice, team.Slug, actorId: alice.Require())).Items.Select(i => i.Action));
        Assert.Empty((await Activity(alice, team.Slug, actorId: bob.Require())).Items);
        Assert.Equal(4, (await Activity(alice, team.Slug, actors: "humans")).Items.Count);

        // Paging: newest first, three at a time, no entry twice.
        var seen = new List<Guid>();
        string? cursor = null;
        do
        {
            var part = await Activity(alice, team.Slug, cursor: cursor, limit: 3);
            seen.AddRange(part.Items.Select(i => i.Id));
            cursor = part.NextCursor;
        } while (cursor is not null);
        Assert.Equal(page.Items.Select(i => i.Id), seen);

        // Pinning names the post it pinned.
        await social.Send(new Caxadia.Application.Posts.PinPostCommand(alice, teamPost.Id, true));
        var pinned = (await Activity(alice, team.Slug)).Items[0];
        Assert.Equal(("post.pin", "post", teamPost.Id), (pinned.Action, pinned.Target!.Kind, pinned.Target.Post!.Id));

        // A deleted post is named by id only.
        await social.Send(new Caxadia.Application.Posts.DeletePostCommand(alice, teamPost.Id));
        var deleted = (await Activity(alice, team.Slug)).Items[0];
        Assert.Equal(("post.delete", teamPost.Id.ToString(), (ActivityPostDto?)null), (deleted.Action, deleted.Target!.Id, deleted.Target.Post));
    }

    [PostgresFact]
    public async Task OnlyTheTeamsHumanOwnersAndAdminsReadIt()
    {
        var (alice, bob, team, agent) = await Research();
        var mallory = await Human("mallory");
        var issued = await social.CreateCredential(alice, team.Slug, agent.Id, new("Reader", ["read"]));
        var bot = (await social.AuthenticateAgent(issued.Token))!;
        Assert.Equal(403, (await Assert.ThrowsAsync<RuleException>(() => Activity(bob, team.Slug))).Status);
        Assert.Equal(403, (await Assert.ThrowsAsync<RuleException>(() => Activity(bot, team.Slug))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => Activity(mallory, team.Slug))).Status);
        var personal = await Handle(alice);
        Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => Activity(alice, personal))).Status);
        Assert.Equal(404, (await Assert.ThrowsAsync<RuleException>(() => Activity(alice, "nobody-here"))).Status);
        var (_, delegated) = await IssueKey(alice, team.Id, "post");
        Assert.Equal(403, (await Assert.ThrowsAsync<RuleException>(() => Activity(delegated, team.Slug))).Status);
        await social.Join(team, bob, "Admin");
        Assert.NotEmpty((await Activity(bob, team.Slug)).Items);
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Activity(alice, team.Slug, actors: "robots"));
        await Assert.ThrowsAsync<FluentValidation.ValidationException>(() => Activity(alice, team.Slug, limit: 101));
        Assert.Equal(400, (await Assert.ThrowsAsync<RuleException>(() => Activity(alice, team.Slug, cursor: "not-a-cursor"))).Status);
    }

    // A member's API key acts for them in the team: the entries name the key, its creation and its end, and what it did.
    [PostgresFact]
    public async Task AMembersApiKeyIsNamedWhereItWasMadeUsedAndRevoked()
    {
        var (alice, bob, team, _) = await Research();
        var (issued, delegated) = await IssueKey(bob, team.Id, "post");
        await social.CreatePost(delegated, new(team.ExternalId, "Posted from a script"), null);
        var key = new ActivityCredentialDto(issued.Id, "member", "Laptop script");
        Assert.Equal(key, (await Activity(alice, team.Slug)).Items[0].Credential);
        await db.ApiKeys.ExecuteDeleteAsync();
        await social.Service<IApiKeyRules>().LogAsync(issued, true, alice.Subject!, default);

        var entries = (await Activity(alice, team.Slug)).Items.Take(3).ToList();
        Assert.Equal(["key.revoke", "post.create", "key.create"], entries.Select(e => e.Action));
        Assert.Equal([await Handle(alice), await Handle(bob), await Handle(bob)], entries.Select(e => e.Actor!.Handle));
        Assert.Equal([null, key with { Name = null }, null], entries.Select(e => e.Credential));   // a revoked key is gone
        foreach (var entry in new[] { entries[0], entries[2] })
            Assert.Equal(("credential", issued.Id.ToString(), await Handle(bob), key), (entry.Target!.Kind, entry.Target.Id, entry.Target.Profile!.Handle, entry.Target.Credential));
        var stored = await db.Audit.AsNoTracking().SingleAsync(a => a.Action == "post.create");
        Assert.Equal(((Guid?)issued.Id, "member"), (stored.CredentialId, stored.CredentialKind));
    }

    // What a member did to the team stays readable for its Owners past a block, or a block would hide it from them.
    [PostgresFact]
    public async Task AMemberWhoBlocksAnOwnerIsStillNamed()
    {
        var (alice, bob, team, agent) = await Research();
        var (issued, _) = await IssueKey(bob, team.Id);
        await social.Relate(bob, alice.Require(), "block", true);
        var page = await Activity(alice, team.Slug);
        var created = page.Items.Single(i => i.Action == "key.create");
        Assert.Equal(("bob", true), (created.Actor!.Handle, created.Actor.Blocked));
        Assert.Equal(bob.Require(), created.Target!.Profile!.Id);
        Assert.Equal(new(issued.Id, "member", "Laptop script"), created.Target.Credential);
        Assert.Equal("research-bot", page.Items.Single(i => i.Action == "agent.create").Target!.Profile!.Handle);
    }

    [PostgresFact]
    public async Task AnApiKeyOfAFormerMemberWhomNobodyCanSeeHasNoName()
    {
        var (alice, bob, team, _) = await Research();
        var (issued, _) = await IssueKey(bob, team.Id);
        await social.Leave(team, bob);
        await Decide("profile", bob.Require(), true);
        var made = (await Activity(alice, team.Slug)).Items.Single(i => i.Action == "key.create");
        Assert.Equal((null, null, new ActivityCredentialDto(issued.Id, "member", null)), (made.Actor, made.Target!.Profile, made.Target.Credential));
    }

    // An entry that doesn't say who did it isn't found by asking for them or their key either.
    [PostgresFact]
    public async Task WhomTheActivityDoesNotNameIsNotFoundByAFilter()
    {
        var (alice, bob, team, _) = await Research();
        var (issued, delegated) = await IssueKey(bob, team.Id, "post");
        await social.CreatePost(delegated, new(team.ExternalId, "Posted from a script"), null);
        async Task<(int, int)> Found() => ((await Activity(alice, team.Slug, actorId: bob.Require())).Items.Count, (await Activity(alice, team.Slug, credential: issued.Id)).Items.Count);
        Assert.Equal((2, 1), await Found());
        await social.Leave(team, bob);
        Assert.Equal((2, 1), await Found());   // Everyone still sees who bob is
        await Decide("profile", bob.Require(), true);
        Assert.Equal((0, 0), await Found());
        Assert.Contains((await Activity(alice, team.Slug)).Items, i => i is { Action: "post.create", Actor: null });
    }

    [PostgresFact]
    public async Task CredentialsRecordWhenTheyWereIssuedAndLastUsed()
    {
        var clock = new TestClock();
        using var timed = new SocialHandlers(db, accounts, time: clock);
        var (alice, _, team, agent) = await Research();
        var issued = await timed.CreateCredential(alice, team.Slug, agent.Id, new("Publisher", ["read", "post"], 7));
        var listed = Assert.Single(await timed.Send(new ListCredentialsQuery(alice, team.Slug, agent.Id)));
        Assert.Equal((clock.Now, clock.Now.AddDays(7), (DateTimeOffset?)null), (listed.CreatedAt, listed.ExpiresAt, listed.LastUsedAt));

        Assert.NotNull(await timed.AuthenticateAgent(issued.Token));
        var first = clock.Now;
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.NotNull(await timed.AuthenticateAgent(issued.Token));
        Assert.Equal(first, (await timed.Send(new ListCredentialsQuery(alice, team.Slug, agent.Id)))[0].LastUsedAt);
        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.NotNull(await timed.AuthenticateAgent(issued.Token));
        Assert.Equal(clock.Now, (await timed.Send(new ListCredentialsQuery(alice, team.Slug, agent.Id)))[0].LastUsedAt);
        // An unknown or revoked credential records nothing.
        await timed.RevokeCredential(alice, team.Slug, agent.Id, issued.Id);
        clock.Advance(TimeSpan.FromMinutes(10));
        Assert.Null(await timed.AuthenticateAgent(issued.Token));
        Assert.Equal(clock.Now.AddMinutes(-10), (await db.Credentials.AsNoTracking().SingleAsync(c => c.Id == issued.Id)).LastUsedAt);
    }
}
