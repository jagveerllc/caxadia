using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Lifecycle;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Caxadia.Application.Retention;
using Caxadia.Application.Spaces;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Lifecycle;

// Regressions in the data lifecycle: first requests, whom an export names and the team export's rule.
public sealed class LifecycleReviewTests : LifecycleTest
{
    // Concurrent first requests for one subject still converge on one profile.
    [PostgresFact]
    public async Task ConcurrentFirstRequestsStillShareOneProfile()
    {
        var contexts = Enumerable.Range(0, 4).Select(_ => NewDb()).ToList();
        try
        {
            var services = contexts.ConvertAll(c => new SocialHandlers(c, accounts));
            var ids = await Task.WhenAll(services.Select(s => s.SignIn("dana")));
            Assert.Single(ids.Distinct());
            Assert.Equal(1, await db.Authors.CountAsync(p => p.Subject == "dana"));
            services.ForEach(s => s.Dispose());
        }
        finally
        {
            foreach (var c in contexts) await c.DisposeAsync();
        }
    }

    // An account export names whom they muted only while that person hasn't blocked them; otherwise the ID stays, unnamed.
    [PostgresFact]
    public async Task AnAccountExportNamesNoProfileThatBlockedTheRequester()
    {
        var (alice, mallory, bob) = (await Person("alice"), await Person("mallory"), await Person("bob"));
        await social.Relate(mallory, alice.Require(), "block", true);
        await social.Mute(alice, mallory.Require());
        await social.Mute(alice, bob.Require());
        await Rename(mallory.Require(), "renamed-secret");

        var export = await social.Send(new RequestAccountExportCommand(alice));
        using var zip = await Exported(alice, export);
        var mutes = Json(zip, "mutes.json").EnumerateArray().ToDictionary(m => m.GetProperty("profileId").GetString()!, m => m.GetProperty("handle").GetString());
        Assert.Equal(new Dictionary<string, string?> { [mallory.Require()] = null, [bob.Require()] = "bob" }, mutes);
        Assert.DoesNotContain("renamed-secret", AllText(zip));
    }

    // D24: the team is its agents' responsible party, so its export holds content its Owner can't read in the app (a
    // suspended agent's posts, hidden posts, agents' drafts), each marked with its moderation state, and says so.
    [PostgresFact]
    public async Task ATeamExportHoldsAllTeamAndAgentContentMarkedWithItsModerationState()
    {
        var (owner, member, viewer) = (await Person("owner"), await Person("member"), await Person("viewer"));
        var t = await Research(owner, member, viewer);
        var hidden = await Post(t.Agent, t.AgentProfile.Id, "AGENT HIDDEN body");
        await Hide(hidden.Id);
        var draft = await Article(t.Agent, t.AgentProfile.Id, "Agent draft", "AGENT DRAFT body", "draft", "team");
        var plain = await Post(member, t.ProfileId, "TEAM PLAIN body");
        await Suspend(t.AgentProfile.Id);
        foreach (var id in new[] { hidden.Id, draft.Id })
            Assert.Equal(404, await Status(() => social.PostDetail(owner, id)));

        var export = await social.Send(new RequestTeamExportCommand(owner, t.Slug));
        using var zip = await Exported(owner, export);
        var posts = Json(zip, "posts.json").EnumerateArray().ToDictionary(p => p.GetProperty("id").GetGuid());
        Assert.Equal((true, true), (posts[hidden.Id].GetProperty("hidden").GetBoolean(), posts[hidden.Id].GetProperty("authorSuspended").GetBoolean()));
        Assert.Equal((false, true), (posts[draft.Id].GetProperty("hidden").GetBoolean(), posts[draft.Id].GetProperty("authorSuspended").GetBoolean()));
        Assert.Equal((false, false), (posts[plain.Id].GetProperty("hidden").GetBoolean(), posts[plain.Id].GetProperty("authorSuspended").GetBoolean()));
        var readme = new StreamReader(zip.GetEntry("README.txt")!.Open()).ReadToEnd();
        Assert.Contains("responsible party for its agents", readme);
        Assert.Contains("authorSuspended", readme);
        Assert.NotNull(zip.GetEntry("README.txt"));
    }

    // I5: a member who blocked the Owner is left out of members.json, and the audit log and revisions don't name them
    // either: they are null as an actor. The team's own profiles stay named.
    [PostgresFact]
    public async Task ATeamExportDoesNotNameAMemberWhoBlockedTheOwner()
    {
        var (owner, member, viewer) = (await Person("owner"), await Person("member"), await Person("viewer"));
        var t = await Research(owner, member, viewer);
        var article = await Article(member, t.ProfileId, "Team notes", "First", "draft", "team");
        await social.EditPost(member, article.Id, new UpdatePost("Second", "Team notes"));
        await social.Relate(member, owner.Require(), "block", true);

        var export = await social.Send(new RequestTeamExportCommand(owner, t.Slug));
        using var zip = await Exported(owner, export);
        Assert.DoesNotContain(member.Require().ToString(), AllText(zip));
        var audit = Json(zip, "audit.json").EnumerateArray().ToList();
        Assert.Contains(audit, a => a.GetProperty("actorId").ValueKind == System.Text.Json.JsonValueKind.Null);
        Assert.Contains(audit, a => a.GetProperty("actorId").GetString() == owner.Require().ToString());
        var revisions = Json(zip, "posts.json").EnumerateArray().Single(p => p.GetProperty("id").GetGuid() == article.Id).GetProperty("revisions").EnumerateArray().ToList();
        Assert.All(revisions, r => Assert.Equal(System.Text.Json.JsonValueKind.Null, r.GetProperty("actorId").ValueKind));
        // An agent's credential is the team's own: its id stays named.
        Assert.Contains(audit, a => a.GetProperty("action").GetString() == "agent.create" && a.GetProperty("target").GetString() == t.AgentProfile.Id.ToString());
    }

    // Whom an entry is about is hidden like whoever acted: a member who blocked the Owner, a suspended person and an erased one, with
    // what they called their API keys.
    [PostgresFact]
    public async Task ATeamExportDoesNotNameSomebodyHiddenAsATarget()
    {
        var (owner, member, viewer) = (await Person("owner"), await Person("member"), await Person("viewer"));
        var t = await Research(owner, member, viewer);
        var (dora, erin, fred) = (await Person("dora"), await Person("erin"), await Person("fred"));
        await social.Send(new CreateSpaceCommand(owner, new CreateSpace("garden", "Garden", "", "", SpaceAccess.Open, true, t.Workspace.Id)));
        foreach (var person in new[] { dora, erin, fred })
        {
            await social.Send(new JoinSpaceCommand(person, "garden"));
            await social.Send(new SetSpaceMemberCommand(owner, "garden", person.Require(), SpaceRoles.Moderator));
        }
        await social.Send(new RemoveSpaceMemberCommand(owner, "garden", erin.Require()));
        var (key, _) = await IssueKey(member, t.Workspace.Id);
        var (own, _) = await IssueKey(owner, t.Workspace.Id);
        await social.Relate(member, owner.Require(), "block", true);
        await Suspend(dora.Require());
        await DeleteAccount(erin);

        using var zip = await Exported(owner, await social.Send(new RequestTeamExportCommand(owner, t.Slug)));
        var all = AllText(zip);
        foreach (var hidden in new[] { member, dora, erin }) Assert.DoesNotContain(hidden.Require(), all);
        string[] Targets(string action) => [.. Json(zip, "audit.json").EnumerateArray().Where(a => a.GetProperty("action").GetString() == action).Select(a => a.GetProperty("target").GetString()!)];
        Assert.Equal(["hidden garden moderator", "hidden garden moderator", $"{fred.Require()} garden moderator"], Targets("space.role"));
        Assert.Equal(["hidden garden"], Targets("space.remove"));
        Assert.Equal([$"{key.Id} hidden", $"{own.Id} {owner.Require()} Laptop script"], Targets("key.create"));
        Assert.Contains("\"hidden\"", new StreamReader(zip.GetEntry("README.txt")!.Open()).ReadToEnd());
    }

    // The purge clears the idempotency keys of team posts the person wrote.
    [PostgresFact]
    public async Task APurgeClearsTheIdempotencyKeysOfTeamPostsThePersonWrote()
    {
        var (carol, alice, dave) = (await Person("carol"), await Person("alice"), await Person("dave"));
        var t = await Research(carol, alice, dave);
        var teamPost = await social.CreatePost(alice, new CreatePost(t.ProfileId, "TEAM-ONLY by alice", Audience: "team"), Guid.NewGuid().ToString("D"));
        await DeleteAccount(alice);
        var kept = await db.Posts.AsNoTracking().SingleAsync(p => p.Id == teamPost.Id);
        Assert.Equal((alice.Require(), null, null), (kept.ActorId, kept.IdempotencyKey, kept.RequestHash));
    }
}
