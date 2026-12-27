using System.Net;
using System.Net.Http.Json;
using Caxadia.Application;
using Caxadia.Application.Posts;
using Caxadia.Application.Profiles;
using Caxadia.Application.Spaces;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// Somebody who takes part only in a closed Space or a team's own conversations has a page for the people there, who can mute,
// block and report them. For everyone else they aren't here.
public sealed class ClosedPlacesTests : SocialTest
{
    private Task<SpaceDto> Start(Actor owner, string access) =>
        social.Send(new CreateSpaceCommand(owner, new CreateSpace("garden", "Garden", "What grows", "Be kind", access)));
    private Task Join(Actor actor) => social.Send(new JoinSpaceCommand(actor, "garden", null));
    private Task Let(Actor moderator, Actor who) => social.Send(new SetSpaceMemberCommand(moderator, "garden", who.Require(), SpaceRoles.Member));
    private Task<int> Page(Actor viewer, string handle) => Status(() => Details(viewer, handle));
    private async Task<string?[]> Search(Actor viewer, string query) => [.. (await social.Profiles(viewer, query)).Select(p => p.Handle)];

    private Task<FeedDto> From(Actor viewer) => social.Send(new GetFeedQuery(viewer, null, null, null, null) { From = "bob" });

    private static async Task<HttpStatusCode> Report(HttpClient http, string profileId) =>
        (await http.PostAsJsonAsync("/api/reports", new { kind = "profile", id = profileId, category = "spam", reason = "Spam" })).StatusCode;

    [PostgresFact]
    public async Task WhoWritesOnlyInAClosedSpaceHasAPageForItsMembers()
    {
        var (alice, dave, erin) = (await Person("alice"), await Person("dave", onlyReads: true), await Person("erin"));
        var bob = await Person("bob", onlyReads: true);
        var garden = await Start(alice, SpaceAccess.Request);

        // Whoever looks after the Space sees who asks; the others don't.
        await Join(bob); await Join(dave); await Let(alice, dave);
        Assert.Equal((200, 404, 404), (await Page(alice, "bob"), await Page(dave, "bob"), await Page(erin, "bob")));
        await Let(alice, bob);
        await social.CreatePost(bob, new CreatePost(bob.Require(), "Tomatoes") { SpaceId = garden.Id }, null);
        foreach (var (viewer, status) in new[] { (alice, 200), (dave, 200), (bob, 200), (erin, 404), (Actor.Anonymous, 404) }) Assert.Equal(status, await Page(viewer, "bob"));

        // Nobody finds him by his name, nor can mention him where he would learn of a post that isn't for him.
        Assert.DoesNotContain("bob", await Search(dave, "bob"));
        Assert.Equal(["Tomatoes"], (await From(dave)).Items.Select(p => p.Body));
        Assert.Equal(404, await Status(() => From(erin)));

        await social.Send(new SetMuteCommand(dave, "bob", true));
        Assert.Equal("bob", Assert.Single((await social.Send(new ListMutedQuery(dave))).Items).Handle);
        using var app = new TestApps.Oidc(connection, accounts);
        using var member = app.Client("dave", "dave");
        using var other = app.Client("erin", "erin");
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound), (await Report(member, bob.Require()), await Report(other, bob.Require())));
        Assert.Equal((HttpStatusCode.NoContent, HttpStatusCode.NotFound),
            ((await member.PutAsync("/api/profiles/bob/block", null)).StatusCode, (await other.PutAsync("/api/profiles/bob/block", null)).StatusCode));
        db.ChangeTracker.Clear();
        Assert.Empty((await social.Send(new GetFeedQuery(dave, null, null, null, null) { Space = garden.Id })).Items);
    }

    [PostgresFact]
    public async Task ADeletedSpaceLeavesNoPageOfWhoWroteOnlyThere()
    {
        var (alice, bob, erin) = (await Person("alice"), await Person("bob", onlyReads: true), await Person("erin"));
        var garden = await Start(alice, SpaceAccess.Open);
        await Join(bob);
        var post = await social.CreatePost(bob, new CreatePost(bob.Require(), "Tomatoes") { SpaceId = garden.Id }, null);
        await social.React(bob, post.Id, "like", true);
        await social.Send(new LeaveSpaceCommand(bob, "garden"));
        Assert.Equal(200, await Page(erin, "bob"));
        await social.Send(new DeleteSpaceCommand(alice, "garden"));
        Assert.Equal((404, 404), (await Page(erin, "bob"), await Page(Actor.Anonymous, "bob")));
        await social.Send(new DeleteSpaceCommand(alice, "garden", Restore: true));
        Assert.Equal(200, await Page(erin, "bob"));
    }

    [PostgresFact]
    public async Task WhoLeftOrWasRemovedKeepsThePageWhereTheyAreStillSeen()
    {
        var (alice, bob, dave) = (await Person("alice"), await Person("bob", onlyReads: true), await Person("dave", onlyReads: true));
        var garden = await Start(alice, SpaceAccess.Request);
        foreach (var one in new[] { bob, dave }) { await Join(one); await Let(alice, one); }
        await social.Send(new RemoveSpaceMemberCommand(alice, "garden", bob.Require()));
        Assert.Equal((200, 404), (await Page(alice, "bob"), await Page(dave, "bob")));
        await Let(alice, bob);
        await social.CreatePost(bob, new CreatePost(bob.Require(), "Tomatoes") { SpaceId = garden.Id }, null);
        await social.Send(new LeaveSpaceCommand(bob, "garden"));
        Assert.Equal((200, 200, 404), (await Page(alice, "bob"), await Page(dave, "bob"), await Page(bob, "dave")));
    }

    [PostgresFact]
    public async Task WhoWroteInATeamAndLeftItHasAPageForItsMembers()
    {
        var (alice, bob, vera, carol) = (await Person("alice"), await Person("bob", onlyReads: true), await Person("vera"), await Person("carol"));
        var team = await Research(alice, bob, vera);
        await social.CreatePost(bob, new CreatePost(bob.Require(), "Plan", Audience: "team") { TeamId = team.Workspace.Id }, null);
        await social.Leave(team.Workspace, bob);
        Assert.Equal((200, 404), (await Page(vera, "bob"), await Page(carol, "bob")));
        // A key of hers acts for one workspace, and knows nobody more than everyone does.
        var (_, key) = await IssueKey(vera, await PersonalWorkspace(vera), "read");
        Assert.Equal(404, await Page(key, "bob"));
    }

    // They are listed for everyone.
    [PostgresFact]
    public async Task MembersOfAnOpenSpaceAndWhoComesToAnEventHaveAPage()
    {
        var (alice, bob, carol) = (await Person("alice"), await Person("bob", onlyReads: true), await Person("carol", onlyReads: true));
        await Start(alice, SpaceAccess.Open);
        await Join(bob);
        var fair = await social.CreatePost(alice, new CreatePost(alice.Require(), "Seed fair") { Event = new(DateTimeOffset.UtcNow.AddDays(3), null, "The square") }, null);
        await social.React(carol, fair.Id, "coming", true);
        foreach (var handle in new[] { "bob", "carol" }) Assert.Equal(200, await Page(Actor.Anonymous, handle));
        await social.Send(new LeaveSpaceCommand(bob, "garden"));
        await social.React(carol, fair.Id, "coming", false);
        foreach (var handle in new[] { "bob", "carol" }) Assert.Equal(404, await Page(Actor.Anonymous, handle));
    }
}
