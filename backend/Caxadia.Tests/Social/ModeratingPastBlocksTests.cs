using Caxadia.Application;
using Caxadia.Application.Activity;
using Caxadia.Application.Posts;
using Caxadia.Application.Spaces;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;

namespace Caxadia.Tests.Social;

// A block hides two people from each other. Whoever looks after a Space or a team still reads there what the other one
// writes, and can remove it and them: nobody gets out of a moderator's reach by blocking them, or by being blocked.
public sealed class ModeratingPastBlocksTests : SocialTest
{
    private Task<SpaceDto> Start(Actor owner, string access) =>
        social.Send(new CreateSpaceCommand(owner, new CreateSpace("garden", "Garden", "What grows", "Be kind", access)));
    private Task Join(Actor actor) => social.Send(new JoinSpaceCommand(actor, "garden", null));
    private Task Set(Actor actor, Actor who, string role) => social.Send(new SetSpaceMemberCommand(actor, "garden", who.Require(), role));
    private Task<PostDto> Write(Actor actor, SpaceDto space, string body, Guid? replyToId = null) =>
        social.CreatePost(actor, new CreatePost(actor.Require(), body, ReplyToId: replyToId) { SpaceId = replyToId is null ? space.Id : null }, null);
    private async Task<string[]> In(Actor actor, SpaceDto space) =>
        [.. (await social.Send(new GetFeedQuery(actor, null, null, null, null) { Space = space.Id })).Items.Select(p => $"{p.Body}{(p.Author.Blocked ? " (blocked)" : "")}")];
    private async Task<string[]> Feed(Actor actor, string? feed, string? query = null) => [.. (await social.Feed(actor, feed, query, null, null)).Items.Select(p => p.Body)];
    private async Task<string[]> Members(Actor actor, string role = SpaceRoles.Member) =>
        [.. (await social.Send(new ListSpaceMembersQuery(actor, "garden", role))).Items.Select(p => $"{p.Handle}{(p.Blocked ? " (blocked)" : "")}")];
    private Task Block(Actor who, Actor whom) => social.Relate(who, whom.Require(), RelationKinds.Block, true);

    [PostgresTheory]
    [InlineData(SpaceAccess.Open, true)]
    [InlineData(SpaceAccess.Open, false)]
    [InlineData(SpaceAccess.Request, true)]
    [InlineData(SpaceAccess.Request, false)]
    public async Task ModeratorsReachWhomABlockHidesFromThem(string access, bool memberBlocks)
    {
        var (alice, bob, carol) = (await Person("alice"), await Person("bob"), await Person("carol"));
        var garden = await Start(alice, access);
        foreach (var one in new[] { bob, carol }) { await Join(one); if (access != SpaceAccess.Open) await Set(alice, one, SpaceRoles.Member); }
        var hello = await Write(alice, garden, "Hello");
        await Block(memberBlocks ? bob : alice, memberBlocks ? alice : bob);
        var spam = await Write(bob, garden, "Spam");
        var question = await Write(carol, garden, "Is this spam?");
        var more = await Write(bob, garden, "No", question.Id);

        // She reads it where she looks after things, and is told why she does.
        Assert.Equal(["No (blocked)", "Is this spam?", "Spam (blocked)", "Hello"], await In(alice, garden));
        Assert.Equal(["bob (blocked)", "carol"], (await Members(alice)).Order());
        var seen = (await social.PostDetail(alice, spam.Id)).Post;
        Assert.Equal((true, true, false, false, false), (seen.Author.Blocked, seen.CanDelete, seen.CanEdit, seen.CanReply, seen.CanQuote));
        var asked = await social.PostDetail(alice, question.Id);
        Assert.Equal((1, "No", true), (asked.Post.ReplyCount, Assert.Single(asked.Replies).Body, asked.Post.CanReply));
        Assert.Equal("Is this spam?", (await social.PostDetail(alice, more.Id)).Ancestors.Single().Body);

        // She only looks after it: the block stands for everything else, and for him.
        Assert.Equal(404, await Status(() => Write(alice, garden, "Stop", spam.Id)));
        Assert.Equal(404, await Status(() => social.React(alice, spam.Id, "like", true)));
        Assert.Equal(404, await Status(() => Post(alice, "Look", spam.Id)));
        foreach (var feed in new[] { "following", "discover" }) Assert.DoesNotContain("Spam", await Feed(alice, feed));
        Assert.DoesNotContain("Spam", await Feed(alice, null, "spam"));
        Assert.Equal(["No", "Is this spam?", "Spam"], await In(bob, garden));
        Assert.Equal(404, await Status(() => social.PostDetail(bob, hello.Id)));
        Assert.Equal(["bob", "carol"], (await Members(bob)).Order());

        await social.Send(new DeletePostCommand(alice, spam.Id));
        Assert.Equal(["No", "Is this spam?", "Hello"], await In(carol, garden));
        await social.Send(new RemoveSpaceMemberCommand(alice, "garden", bob.Require()));
        Assert.Equal(["bob (blocked)"], await Members(alice, SpaceRoles.Removed));
        Assert.Equal(403, await Status(() => Write(bob, garden, "More")));
    }

    [PostgresFact]
    public async Task WhoeverAsksToJoinIsCountedListedAndAnnouncedAlike()
    {
        var (alice, bob, carol) = (await Person("alice"), await Person("bob"), await Person("carol"));
        await Start(alice, SpaceAccess.Request);
        await Join(carol);
        await Block(bob, alice);
        await Join(bob);
        Assert.Equal(2, (await social.Send(new GetSpaceQuery(alice, "garden", null))).AskedCount);
        Assert.Equal(["bob (blocked)", "carol"], (await Members(alice, SpaceRoles.Asked)).Order());
        Assert.Equal("Bob asks to join Garden.", Assert.Single(await social.Notifications(alice)).Text);
        Assert.Equal(1, await social.NewCount(alice));
    }

    // The Space belongs to a team: its Owners and Admins look after it without being in it.
    [PostgresFact]
    public async Task WhoeverManagesTheTeamReachesPeopleInItsSpacesToo()
    {
        var (alice, bob, vera, carol) = (await Person("alice"), await Person("bob"), await Person("vera"), await Person("carol"));
        var team = await Research(alice, bob, vera);
        var garden = await social.Send(new CreateSpaceCommand(alice, new CreateSpace("garden", "Garden", "", "", SpaceAccess.Open, true, team.Workspace.Id)));
        await Join(carol);
        await social.Join(team.Workspace, vera, "Admin");
        await Block(carol, vera);
        var spam = await Write(carol, garden, "Spam");
        Assert.Equal(["Spam (blocked)"], await In(vera, garden));
        await social.Send(new DeletePostCommand(vera, spam.Id));
        Assert.Empty(await In(bob, garden));
    }

    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OwnersReachWhatIsWrittenInTheirTeamPastABlock(bool memberBlocks)
    {
        var (alice, bob, vera) = (await Person("alice"), await Person("bob"), await Person("vera"));
        var team = await Research(alice, bob, vera);
        Task<PostDto> Say(Actor who, string body) => social.CreatePost(who, new CreatePost(who.Require(), body, Audience: "team") { TeamId = team.Workspace.Id }, null);
        async Task<string[]> Conversations(Actor who) =>
            [.. (await social.Send(new GetFeedQuery(who, null, null, null, null, Replies: "exclude") { Team = team.Workspace.Id })).Items.Select(p => p.Body)];
        var plan = await Say(alice, "Plan");
        await Block(memberBlocks ? bob : alice, memberBlocks ? alice : bob);
        await Block(bob, vera);
        var rude = await Say(bob, "Rude");

        Assert.Equal(["Rude", "Plan"], await Conversations(alice));
        Assert.Equal((true, true, false), ((await social.PostDetail(alice, rude.Id)).Post is var p && p.Author.Blocked, p.CanDelete, p.CanReply));
        Assert.Contains((await social.Workspace(alice, team.Slug)).Members, m => m.Profile is { Handle: "bob", Blocked: true });
        Assert.Contains("Bob", (await social.Send(new GetTeamActivityQuery(alice, team.Slug))).Items.Select(e => e.Actor?.Name));
        // Whoever doesn't look after the team keeps what a block means, and so does an Owner's Home.
        Assert.Equal(["Plan"], await Conversations(vera));
        Assert.DoesNotContain((await social.Workspace(vera, team.Slug)).Members, m => m.Profile.Handle == "bob");
        Assert.Equal(404, await Status(() => social.PostDetail(bob, plan.Id)));
        Assert.DoesNotContain("Rude", await Feed(alice, "following"));
        // Nor does a key act past it.
        var (_, key) = await IssueKey(alice, team.Workspace.Id, "post");
        Assert.Equal(404, await Status(() => social.PostDetail(key, rude.Id)));

        await social.Send(new DeletePostCommand(alice, rude.Id));
        Assert.Empty(await Conversations(bob));
    }
}
