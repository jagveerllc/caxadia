using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Lifecycle;
using Caxadia.Application.Mentions;
using Caxadia.Application.Posts;
using Caxadia.Application.Retention;
using Caxadia.Application.Spaces;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// Spaces: who finds, reads and writes in one, who gets in and who looks after it, and what becomes of it.
public sealed class SpaceTests : SocialTest
{
    private Task<SpaceDto> Start(Actor owner, string slug = "garden", string access = SpaceAccess.Open, Guid? workspace = null, bool agents = true) =>
        social.Send(new CreateSpaceCommand(owner, new CreateSpace(slug, char.ToUpperInvariant(slug[0]) + slug[1..], "What grows", "Be kind", access, agents, workspace)));

    private Task<SpaceDto> Join(Actor actor, string slug = "garden", string? invite = null) => social.Send(new JoinSpaceCommand(actor, slug, invite));
    private Task<SpaceDto> Space(Actor actor, string slug = "garden", string? invite = null) => social.Send(new GetSpaceQuery(actor, slug, invite));
    private async Task<SpaceDto> Change(Actor actor, UpdateSpace changes)
    {
        var space = await social.Send(new UpdateSpaceCommand(actor, "garden", changes));
        db.ChangeTracker.Clear();
        return space;
    }
    private Task Set(Actor actor, Actor who, string role, string slug = "garden") => social.Send(new SetSpaceMemberCommand(actor, slug, who.Require(), role));
    private Task Remove(Actor actor, Actor who, string slug = "garden") => social.Send(new RemoveSpaceMemberCommand(actor, slug, who.Require()));

    private Task<PostDto> Write(Actor actor, SpaceDto space, string body, string status = "published") =>
        social.CreatePost(actor, new CreatePost(actor.Require(), body, Status: status) { SpaceId = space.Id }, null);

    private Task<PostDto> Reply(Actor actor, PostDto to, string body) => Post(actor, actor.Require(), body, replyToId: to.Id);
    private async Task<string[]> In(Actor actor, SpaceDto space) => [.. (await social.Send(new GetFeedQuery(actor, null, null, null, null) { Space = space.Id })).Items.Select(p => p.Body)];
    private async Task<string[]> Feed(Actor actor, string feed) => [.. (await social.Feed(actor, feed, null, null, null)).Items.Select(p => p.Body)];
    private async Task<string[]> Found(Actor actor, string? query = null) => [.. (await social.Send(new ListSpacesQuery(actor, query))).Items.Select(s => s.Slug)];
    private async Task<string[]> Mine(Actor actor) => [.. (await social.Send(new ListMySpacesQuery(actor))).Select(s => $"{s.Slug} {s.Role}")];
    private async Task<List<string?>> Members(Actor actor, string role = SpaceRoles.Member) => [.. (await social.Send(new ListSpaceMembersQuery(actor, "garden", role))).Items.Select(p => p.Handle)];
    private async Task<string[]> Inbox(Actor actor) => [.. (await social.Notifications(actor)).Select(n => $"{n.Text} {n.Url}")];

    private async Task Limit(Actor owner, int spaces)
    {
        accounts.Update(owner.Require(), w => w with { Revision = w.Revision + 1, Limits = new Dictionary<string, int?> { ["spaces"] = spaces } });
        await social.SignIn(owner.Subject!);
        db.ChangeTracker.Clear();
    }

    [PostgresFact]
    public async Task EveryoneReadsAnOpenSpaceAndItsMembersWriteThere()
    {
        var (alice, bob, carol) = (await Person("alice"), await Person("bob"), await Person("carol"));
        var garden = await Start(alice);
        Assert.Equal(("garden", "Garden", SpaceRoles.Moderator, true, true, 1), (garden.Slug, garden.Name, garden.Role, garden.CanModerate, garden.CanManage, garden.MemberCount));
        Assert.Equal(403, await Status(() => Write(bob, garden, "Let me in")));
        Assert.Equal(SpaceRoles.Member, (await Join(bob)).Role);
        Assert.Equal(2, (await Join(bob)).MemberCount);   // Again changes nothing
        var tomatoes = await Write(bob, garden, "Tomatoes");
        Assert.Equal(("instance", new PostSpaceDto(garden.Id, "garden", "Garden", true)), (tomatoes.Audience, tomatoes.Space));

        // Everyone reads it, in Discover too, and whoever isn't in it may quote it but not reply.
        foreach (var reader in new[] { carol, Actor.Anonymous }) Assert.Equal(["Tomatoes"], await In(reader, garden));
        Assert.Equal(["Tomatoes"], await Feed(carol, "discover"));
        var seen = (await social.PostDetail(carol, tomatoes.Id)).Post;
        Assert.Equal((false, true, false), (seen.CanReply, seen.CanQuote, seen.Space!.Joined));
        Assert.Equal(403, await Status(() => Reply(carol, tomatoes, "Mine too")));
        Assert.Null((await Post(carol, "Look", tomatoes.Id)).Space);
        var answer = await Reply(bob, tomatoes, "Water them");
        Assert.Equal(garden.Id, answer.Space!.Id);

        // Home has what starts a conversation in the Spaces somebody is in, whoever wrote it.
        Assert.Equal(["Tomatoes"], await Feed(alice, "following"));
        Assert.Equal(["Look"], await Feed(carol, "following"));
        Assert.Equal(["Water them", "Tomatoes"], await In(alice, garden));
    }

    [PostgresFact]
    public async Task OnlyMembersReadAClosedSpace()
    {
        var (alice, bob, carol) = (await Person("alice"), await Person("bob"), await Person("carol"));
        var garden = await Start(alice, access: SpaceAccess.Request);
        await Join(bob); await Set(alice, bob, SpaceRoles.Member);
        var plan = await Write(bob, garden, "The plan #seeds");
        Assert.Equal("space", plan.Audience);
        Assert.True((await social.PostDetail(alice, plan.Id)).Post.CanQuote);
        var quote = await Post(alice, "Good", plan.Id);
        Assert.Equal(("space", garden.Id), (quote.Audience, quote.Space!.Id));

        // Others see the Space, and nothing of what is in it, on a member's profile or in a search either.
        Assert.Equal("Be kind", (await Space(carol)).Rules);
        foreach (var other in new[] { carol, Actor.Anonymous })
        {
            Assert.Empty(await In(other, garden));
            Assert.Empty(await Feed(other, "discover"));
            Assert.Equal(404, await Status(() => social.PostDetail(other, plan.Id)));
            Assert.Empty((await social.Feed(other, null, "plan", null, null)).Items);
            Assert.Empty((await social.Feed(other, null, null, bob.Require(), null)).Items);
        }
        Assert.Equal(404, await Status(() => Reply(carol, plan, "Hello")));
        Assert.Equal(403, await Status(() => Members(carol)));
        Assert.Equal(["bob"], await Members(alice));

        // Who leaves reads only what they wrote.
        await social.Send(new LeaveSpaceCommand(bob, "garden"));
        Assert.Equal(404, await Status(() => social.PostDetail(bob, quote.Id)));
        Assert.Equal(["The plan #seeds"], await In(bob, garden));
        Assert.Equal("The plan", (await social.EditPost(bob, plan.Id, new UpdatePost("The plan"))).Body);
        Assert.Equal(403, await Status(() => Write(bob, garden, "Still here?")));
    }

    [PostgresFact]
    public async Task ClosingASpaceTakesInWhatIsThereAndOpeningItKeepsItInside()
    {
        var (alice, bob, carol) = (await Person("alice"), await Person("bob"), await Person("carol"));
        var garden = await Start(alice);
        await Join(bob);
        var first = await Write(bob, garden, "First");
        var draft = await Write(bob, garden, "A draft", "draft");
        await Change(alice, new UpdateSpace(Access: SpaceAccess.Request));
        Assert.Empty(await In(carol, garden));
        Assert.Equal(404, await Status(() => social.PostDetail(carol, first.Id)));

        await Change(alice, new UpdateSpace(Access: SpaceAccess.Open));
        await Reply(alice, first, "An answer inside");
        await social.EditPost(bob, draft.Id, new UpdatePost(null, Status: "published"));
        Assert.Equal(["A draft"], await In(carol, garden));
        Assert.Equal(3, (await In(alice, garden)).Length);
    }

    [PostgresFact]
    public async Task ModeratorsLetPeopleInAndHearAboutIt()
    {
        var (alice, bob, carol, dave) = (await Person("alice"), await Person("bob"), await Person("carol"), await Person("dave"));
        await Start(alice, access: SpaceAccess.Request);
        Assert.Equal((SpaceRoles.Asked, 1), ((await Join(bob)).Role, (await Space(bob)).MemberCount));
        await Join(carol); await Join(carol);
        Assert.Equal(["Carol asks to join Garden. /s/garden/members"], await Inbox(alice));   // One for all of them
        Assert.Equal((2, 0), ((await Space(alice)).AskedCount, (await Space(bob)).AskedCount ?? 0));
        Assert.Equal(["carol", "bob"], await Members(alice, SpaceRoles.Asked));
        Assert.Equal(403, await Status(() => Members(bob, SpaceRoles.Asked)));

        await Set(alice, bob, SpaceRoles.Member);
        Assert.Equal(["Alice let you into Garden. /s/garden"], await Inbox(bob));
        Assert.Equal(1, await db.Notifications.CountAsync(n => n.RecipientId == alice.ProfileId && n.ReadAt == null));
        await Remove(alice, carol);   // Declined: she may ask again
        Assert.Equal(0, await db.Notifications.CountAsync(n => n.RecipientId == alice.ProfileId && n.ReadAt == null));
        Assert.Empty(await Inbox(carol));
        Assert.Equal(SpaceRoles.Asked, (await Join(carol)).Role);
        // Whoever has the link is in at once, also when they asked before.
        var code = new Uri((await Space(alice)).InviteUrl!).Fragment["#invite=".Length..];
        Assert.Equal(SpaceRoles.Member, (await Join(carol, invite: code)).Role);

        // Removed is out, until a moderator takes them back. Nobody is added who never asked.
        await Remove(alice, bob);
        Assert.Equal(403, await Status(() => Join(bob, invite: code)));
        Assert.Equal(["bob"], await Members(alice, SpaceRoles.Removed));
        await Set(alice, bob, SpaceRoles.Member);
        Assert.Equal(404, await Status(() => Set(alice, dave, SpaceRoles.Member)));
        Assert.Equal(["garden member"], await Mine(bob));
    }

    [PostgresFact]
    public async Task ASpaceByInvitationIsThereForWhoHasItsLink()
    {
        var (alice, bob, carol) = (await Person("alice"), await Person("bob"), await Person("carol"));
        var garden = await Start(alice, access: SpaceAccess.Invite);
        var code = garden.InviteUrl![^24..];
        Assert.EndsWith($"/s/garden#invite={code}", garden.InviteUrl);
        Assert.Equal(404, await Status(() => Space(bob)));
        Assert.Equal(404, await Status(() => Join(bob)));
        Assert.Empty(await Found(alice, "garden"));
        Assert.Null((await Space(bob, invite: code)).InviteUrl);
        await Join(bob, invite: code);
        Assert.Equal(SpaceRoles.Member, (await Space(bob)).Role);
        // A new link ends the old one.
        Assert.Equal(403, await Status(() => social.Send(new ResetSpaceInviteCommand(bob, "garden"))));
        Assert.NotEqual(garden.InviteUrl, (await social.Send(new ResetSpaceInviteCommand(alice, "garden"))).InviteUrl);
        Assert.Equal(404, await Status(() => Join(carol, invite: code)));
        // The posts say nothing of it to somebody who isn't in it.
        await Write(bob, garden, "Inside");
        await social.Send(new LeaveSpaceCommand(bob, "garden"));
        Assert.Null(Assert.Single((await social.Feed(bob, null, null, bob.Require(), null)).Items).Space);
    }

    [PostgresFact]
    public async Task ItsModeratorsLookAfterItAndWhoeverItBelongsToDecides()
    {
        var (alice, bob, carol, dave) = (await Person("alice"), await Person("bob"), await Person("carol"), await Person("dave"));
        var team = await Research(alice, bob, carol);
        var garden = await Start(alice, workspace: team.Workspace.Id, agents: false);
        Assert.Equal(403, await Status(() => Start(bob, "other", workspace: team.Workspace.Id)));   // A Member of the team manages nothing
        await Join(bob); await Join(dave); await Join(carol);
        var post = await Write(dave, garden, "Buy my things");
        Assert.Equal((false, false), (await May(bob, post), await May(carol, post)));
        await Set(alice, bob, SpaceRoles.Moderator);
        Assert.Equal((true, false, true), (await May(bob, post), await May(carol, post), await May(dave, post)));
        await social.Send(new DeletePostCommand(bob, post.Id));
        Assert.Empty(await In(dave, garden));
        // What a moderator removes is in the activity of whoever the Space belongs to.
        Assert.Contains("post.delete", await db.Audit.Where(a => a.WorkspaceId == team.Workspace.Id && a.ActorId == bob.ProfileId).Select(a => a.Action).ToListAsync());

        await Remove(bob, dave);
        Assert.Equal(403, await Status(() => Set(bob, carol, SpaceRoles.Moderator)));
        Assert.Equal(400, await Status(() => Remove(bob, bob)));
        Assert.Equal(403, await Status(() => Change(bob, new UpdateSpace("Mine now"))));
        Assert.Equal(403, await Status(() => social.Send(new DeleteSpaceCommand(bob, "garden"))));
        Assert.Equal(403, await Status(() => Change(carol, new UpdateSpace("Mine now"))));
        await Set(alice, bob, SpaceRoles.Member);
        Assert.Equal(403, await Status(() => Remove(bob, carol)));
        Assert.Equal("Our garden", (await Change(alice, new UpdateSpace(" Our garden "))).Name);

        async Task<bool> May(Actor actor, PostDto written) => (await social.PostDetail(actor, written.Id)).Post.CanDelete;
    }

    [PostgresFact]
    public async Task AgentsJoinForThemselvesWhereTheSpaceLetsThem()
    {
        var (alice, bob, carol) = (await Person("alice"), await Person("bob"), await Person("carol"));
        var team = await Research(alice, bob, carol);
        var garden = await Start(bob, agents: false);
        Assert.Equal(403, await Status(() => Join(team.Agent)));
        await Change(bob, new UpdateSpace(AllowAgents: true));
        Assert.Equal(SpaceRoles.Member, (await Join(team.Agent)).Role);
        Assert.Equal("Hello", (await Write(team.Agent, garden, "Hello")).Body);
        Assert.Equal(400, await Status(() => Set(bob, team.Agent, SpaceRoles.Moderator)));
        Assert.Equal(400, await Status(() => social.CreatePost(alice, new CreatePost(team.ProfileId, "As the team") { SpaceId = garden.Id }, null)));
        await Change(bob, new UpdateSpace(AllowAgents: false));
        Assert.Empty(await Mine(team.Agent));
        Assert.Equal(403, await Status(() => Write(team.Agent, garden, "Hello again")));

        // Reinstatement follows the same rule as a new membership.
        await Change(bob, new UpdateSpace(AllowAgents: true));
        await Join(team.Agent);
        await Remove(bob, team.Agent);
        await Change(bob, new UpdateSpace(AllowAgents: false));
        Assert.Equal(403, await Status(() => Set(bob, team.Agent, SpaceRoles.Member)));

        // One that its team removes is in no Space any more, and what it wrote stays.
        await Change(bob, new UpdateSpace(AllowAgents: true));
        await Set(bob, team.Agent, SpaceRoles.Member);
        await social.Send(new RemoveAgentCommand(alice, team.Slug, team.Agent.Require()));
        Assert.Empty(await Members(bob));
        Assert.Equal(["Hello"], await In(carol, garden));
    }

    [PostgresFact]
    public async Task ThePlanSaysHowManyThereAre()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        await Limit(alice, 1);
        await Start(alice);
        Assert.Equal(402, await Status(() => Start(alice, "orchard")));
        Assert.Equal(409, await Status(() => Start(bob)));   // The address is taken
        await Start(bob, "orchard");
        Assert.Equal(SpaceRoles.Member, (await Join(alice, "orchard")).Role);   // Joining needs nothing of a plan
        // A deleted one leaves room, and comes back only where there is.
        await social.Send(new DeleteSpaceCommand(alice, "garden"));
        await Start(alice, "meadow");
        Assert.Equal(402, await Status(() => social.Send(new DeleteSpaceCommand(alice, "garden", Restore: true))));
        await Limit(alice, 0);
        Assert.Equal("Meadow", (await Space(alice, "meadow")).Name);   // A smaller plan takes nothing away
        foreach (var slug in new[] { "ab", "Upper", "two--hyphens", "a b c" }) Assert.Equal(400, await Status(() => Start(bob, slug)));
    }

    [PostgresFact]
    public async Task ADeletedSpaceCanComeBackUntilItIsErased()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        var garden = await Start(alice);
        await Join(bob);
        var post = await Write(bob, garden, "Tomatoes");
        await Reply(alice, post, "Water them");
        await social.Send(new DeleteSpaceCommand(alice, "garden"));
        Assert.Equal(404, await Status(() => Space(bob)));
        Assert.Equal(404, await Status(() => social.PostDetail(bob, post.Id)));
        Assert.Empty(await Mine(bob));
        Assert.NotNull(Assert.Single(await social.Send(new ListMySpacesQuery(alice))).DeletedAt);
        Assert.NotNull((await Space(alice)).DeletedAt);   // Its page offers to restore it
        await social.Send(new DeleteSpaceCommand(alice, "garden", Restore: true));
        Assert.Equal(["Water them", "Tomatoes"], await In(bob, garden));

        await social.Send(new DeleteSpaceCommand(alice, "garden"));
        await db.Spaces.ExecuteUpdateAsync(s => s.SetProperty(x => x.DeletedAt, DateTimeOffset.UtcNow.AddDays(-31)));
        await social.Create<DeletedContentRetentionJob>().RunAsync(social.Service<IServiceProvider>(), default);
        Assert.Equal((0, 0, 0), (await db.Spaces.CountAsync(), await db.SpaceMembers.CountAsync(), await db.Posts.CountAsync()));
    }

    [PostgresFact]
    public async Task ASpaceWhoseOwnerDeletesTheirAccountGoesToWhoeverIsInItLongestModeratorsFirst()
    {
        var (alice, bob, carol, dave) = (await Person("alice"), await Person("bob"), await Person("carol"), await Person("dave"));
        var garden = await Start(alice);
        await Start(alice, "orchard");
        await Join(dave);
        foreach (var next in new[] { carol, bob }) { await Join(next); await Set(alice, next, SpaceRoles.Moderator); }
        await Join(bob, "orchard"); await Join(dave, "orchard");
        await Limit(carol, 0);   // Her plan has no room for one, and she keeps it
        await Write(bob, garden, "Tomatoes");
        Assert.True(await social.Service<LifecyclePurge>().Account(alice.Require(), await PersonalWorkspace(alice), default));
        db.ChangeTracker.Clear();
        Assert.Equal(["garden moderator"], await Mine(carol));
        Assert.Equal((true, false), ((await Space(carol)).CanManage, (await Space(bob)).CanManage));
        Assert.Equal(["Tomatoes"], await In(bob, garden));
        // Nobody else moderated the other one, so whoever joined it first does now. Both hear that it is theirs.
        Assert.Equal(["garden moderator", "orchard moderator"], await Mine(bob));
        Assert.True((await Space(bob, "orchard")).CanManage);
        Assert.Equal(["Orchard belongs to you now. The account or team it belonged to was deleted. /s/orchard"], await Inbox(bob));
        Assert.Equal(["Garden belongs to you now. The account or team it belonged to was deleted. /s/garden"], await Inbox(carol));
        Assert.Empty(await Inbox(dave));
    }

    [PostgresFact]
    public async Task WhoeverAModeratorRemovesDeletesButNoLongerChangesWhatTheyWrote()
    {
        var (alice, bob, carol) = (await Person("alice"), await Person("bob"), await Person("carol"));
        var team = await Research(alice, bob, carol);
        var garden = await Start(alice);
        foreach (var writer in new[] { bob, team.Agent })
        {
            await Join(writer);
            var (first, second) = (await Write(writer, garden, "Tomatoes"), await Write(writer, garden, "Beans"));
            await Remove(alice, writer);
            Assert.Equal(403, await Status(() => social.EditPost(writer, first.Id, new UpdatePost("Buy my things"))));
            var seen = (await social.PostDetail(writer, first.Id)).Post;
            Assert.Equal((false, true), (seen.CanEdit, seen.CanDelete));
            await social.Send(new DeletePostCommand(writer, first.Id));
            await Set(alice, writer, SpaceRoles.Member);
            Assert.Equal("More beans", (await social.EditPost(writer, second.Id, new UpdatePost("More beans"))).Body);
        }
        Assert.Equal(["More beans", "More beans"], await In(carol, garden));
    }

    [PostgresFact]
    public async Task ARequestThatIsTakenBackLeavesNoNotification()
    {
        var (alice, bob, carol, dave) = (await Person("alice"), await Person("bob"), await Person("carol"), await Person("dave"));
        var team = await Research(dave, carol, bob);
        await Start(alice, access: SpaceAccess.Request);
        foreach (var asking in new[] { bob, carol }) await Join(asking);
        await social.Send(new LeaveSpaceCommand(carol, "garden"));
        Assert.Equal(["Bob asks to join Garden. /s/garden/members"], await Inbox(alice));
        await social.Send(new LeaveSpaceCommand(bob, "garden"));
        Assert.Empty(await Inbox(alice));

        // The same for an agent whose team removes it, or that the Space no longer lets in, and for one that is decided about.
        await Join(bob); await Join(team.Agent);
        await Change(alice, new UpdateSpace(AllowAgents: false));
        Assert.Equal(["Bob asks to join Garden. /s/garden/members"], await Inbox(alice));
        await Change(alice, new UpdateSpace(AllowAgents: true));
        await Join(team.Agent);
        await Remove(alice, team.Agent);
        Assert.Equal(["Bob asks to join Garden. /s/garden/members"], await Inbox(alice));
        await Join(team.Agent);
        await social.Send(new RemoveAgentCommand(dave, team.Slug, team.Agent.Require()));
        Assert.Equal(["Bob asks to join Garden. /s/garden/members"], await Inbox(alice));
    }

    [PostgresFact]
    public async Task WhoeverLeavesATeamNoLongerModeratesItsSpaces()
    {
        var (alice, bob, carol, dave) = (await Person("alice"), await Person("bob"), await Person("carol"), await Person("dave"));
        var team = await Research(alice, bob, carol);
        await Start(alice, workspace: team.Workspace.Id);
        await Start(dave, "orchard");
        foreach (var one in new[] { bob, dave }) { await Join(one); await Set(alice, one, SpaceRoles.Moderator); }
        await Join(bob, "orchard"); await Set(dave, bob, SpaceRoles.Moderator, "orchard");
        await social.Leave(team.Workspace, bob);
        db.ChangeTracker.Clear();
        Assert.Equal(["garden member", "orchard moderator"], await Mine(bob));
        Assert.Equal(["garden moderator", "orchard moderator"], await Mine(dave));   // Chosen from outside the team
    }

    [PostgresFact]
    public async Task AKeyForOneWorkspaceKnowsOnlyOpenSpaces()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        var (garden, club) = (await Start(alice), await Start(alice, "club", SpaceAccess.Request));
        foreach (var slug in new[] { "garden", "club" }) await Join(bob, slug);
        await Set(alice, bob, SpaceRoles.Member, "club");
        await Write(alice, garden, "Open"); await Write(alice, club, "Closed");
        var (_, key) = await IssueKey(bob, await PersonalWorkspace(bob), "post");
        Assert.Equal(["garden"], await Found(key));
        Assert.Equal(["Open"], await Feed(key, "following"));
        Assert.Equal(404, await Status(() => Space(key, "club")));
        Assert.Empty(await In(key, club));
        Assert.Equal("Through a key", (await Write(key, garden, "Through a key")).Body);
        Assert.Equal(404, await Status(() => Write(key, club, "Through a key")));
        // That bob is in an open Space is for all to see. That he was removed is between him and the moderators.
        Assert.Equal((SpaceRoles.Member, SpaceRoles.Member), ((await Space(bob)).Role, (await Space(key)).Role));
        await Remove(alice, bob);
        Assert.Equal((SpaceRoles.Removed, null), ((await Space(bob)).Role, (await Space(key)).Role));
    }

    [PostgresFact]
    public async Task AHiddenSpaceIsGoneForEveryoneButItsManagers()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        var garden = await Start(alice);
        await Join(bob);
        await Write(bob, garden, "Tomatoes");
        await Decide("space", garden.Id.ToString(), true);
        Assert.Equal(404, await Status(() => Space(bob)));
        Assert.Empty(await In(bob, garden));
        Assert.True(Assert.Single(await social.Send(new ListMySpacesQuery(alice))).Hidden);
        Assert.Equal("Better", (await Change(alice, new UpdateSpace("Better"))).Name);
        await Decide("space", garden.Id.ToString(), false);
        Assert.Equal(["Tomatoes"], await In(bob, garden));
    }

    [PostgresFact]
    public async Task OnlyMembersOfAClosedSpaceAreMentionedThere()
    {
        var (alice, bob, _) = (await Person("alice"), await Person("bob"), await Person("bobby"));
        var garden = await Start(alice, access: SpaceAccess.Request);
        await Join(bob); await Set(alice, bob, SpaceRoles.Member);
        await db.Notifications.ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        async Task<List<string?>> Suggested(Guid? space) => [.. (await social.Send(new ListMentionsQuery(alice, alice.Require(), null, "bob", null, SpaceId: space))).Select(p => p.Handle)];
        Assert.Equal(["bob", "bobby"], await Suggested(null));
        Assert.Equal(["bob"], await Suggested(garden.Id));
        await Write(alice, garden, "Hello @bob and @bobby");
        Assert.Equal(["mention"], await db.Notifications.Select(n => n.Kind).ToListAsync());
    }

    [PostgresFact]
    public async Task ADraftIsPublishedOnlyWhileItsAuthorIsIn()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        var garden = await Start(alice);
        await Join(bob);
        var draft = await Write(bob, garden, "Later", "draft");
        Assert.Equal(400, await Status(() => social.EditPost(bob, draft.Id, new UpdatePost(null, Audience: "team"))));
        await social.Send(new LeaveSpaceCommand(bob, "garden"));
        Assert.Equal("Much later", (await social.EditPost(bob, draft.Id, new UpdatePost("Much later"))).Body);
        Assert.Equal(403, await Status(() => social.EditPost(bob, draft.Id, new UpdatePost(null, Status: "published"))));
        await Join(bob);
        Assert.Equal(garden.Id, (await social.EditPost(bob, draft.Id, new UpdatePost(null, Status: "published"))).Space!.Id);
        // A thread is in the Space as a whole, and only short posts are written there.
        var thread = await social.CreatePost(bob, new CreatePost(bob.Require(), "One") { SpaceId = garden.Id, Thread = [new("Two")] }, null);
        Assert.Equal(["One", "Much later"], await In(alice, garden));
        Assert.Equal(garden.Id, (await db.Posts.SingleAsync(p => p.ThreadRootId == thread.Id)).SpaceId);
        Assert.Equal(400, await Status(() => social.CreatePost(bob, new CreatePost(bob.Require(), "Text", "Title", "article") { SpaceId = garden.Id }, null)));
        Assert.Equal(400, await Status(() => social.CreatePost(bob, new CreatePost(bob.Require(), "Both", Audience: "team") { SpaceId = garden.Id }, null)));
    }

    [PostgresFact]
    public async Task SpacesAreFoundByTheirNewestPostOrTheirName()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        var (garden, orchard, club) = (await Start(alice), await Start(alice, "orchard"), await Start(alice, "club", SpaceAccess.Request));
        await Write(alice, garden, "Tomatoes");
        Assert.Equal("garden", (await Found(bob))[0]);
        var inside = await Write(alice, club, "Inside");
        var tomorrow = DateTimeOffset.UtcNow.AddDays(1);
        await db.Posts.Where(p => p.Id == inside.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.PublishedAt, tomorrow));
        var page = await social.Send(new ListSpacesQuery(bob, Limit: 1));
        Assert.Equal(FeedCursor.Format(tomorrow.UtcDateTime.Date, club.Id), page.NextCursor);
        Assert.Equal(["garden", "orchard"], (await social.Send(new ListSpacesQuery(bob, Cursor: page.NextCursor))).Items.Select(s => s.Slug));
        Assert.Equal(["club", "garden", "orchard"], await Found(bob));
        var first = await social.Send(new ListSpacesQuery(bob, Limit: 2));
        Assert.Equal(["orchard"], (await social.Send(new ListSpacesQuery(bob, Cursor: first.NextCursor, Limit: 2))).Items.Select(s => s.Slug));
        await db.Spaces.Where(s => s.Id == orchard.Id).ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAt, DateTimeOffset.UtcNow.AddDays(-90)));
        Assert.Equal(["club", "garden"], await Found(Actor.Anonymous));
        await Join(bob);
        Assert.Equal(["club"], await Found(bob));
        Assert.Equal(["orchard"], await Found(bob, " ORCH "));
        Assert.Equal(3, (await Found(bob, "grows")).Length);
    }
}
