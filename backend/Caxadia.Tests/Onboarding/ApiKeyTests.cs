using Caxadia.Application;
using Caxadia.Application.Profiles;
using Caxadia.Application.Common;
using Caxadia.Application.Media;
using Caxadia.Application.Posts;
using Caxadia.Application.Keys;
using Caxadia.Application.Tags;
using Caxadia.Domain;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Onboarding;

// What an API key (caxk_) stands for: its person, within its scopes, while they may use the workspace. How keys are made and
// kept is the shared packages'.
public sealed class ApiKeyTests : OnboardingTest
{
    [PostgresFact]
    public async Task AKeyIsItsPersonWithinItsScopesUntilItExpiresOrTheyAreHiddenOrDeleted()
    {
        var alice = await Person("alice");
        var (key, actor) = await Token(alice, "post");
        Assert.Equal((alice.ProfileId, false, true, key.Id), (actor.ProfileId, actor.IsAgent, actor.IsDelegated, actor.CredentialId));
        Assert.Equal(["post", "read"], actor.Scopes.Order());

        async Task<bool> Works() => await social.Service<ApiKeyActors>().Find(key.Id) is not null;
        await db.ApiKeys.ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
        Assert.False(await Works());
        await db.ApiKeys.ExecuteUpdateAsync(s => s.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddDays(1)));
        Assert.True(await Works());

        await Suspend(alice.Require());
        Assert.False(await Works());
        await Unsuspend(alice.Require());
        Assert.True(await Works());

        await DeletionPending(alice.Subject!);
        Assert.False(await Works());
    }

    // What only they see of what they chose. What others see of it too, such as a like or a follow, isn't kept from a key.
    [PostgresFact]
    public async Task AKeyIsNotToldWhatItsPersonKeepsToThemselves()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        var post = await social.CreatePost(bob, new(bob.Require(), "Lake or hills?") { Poll = new(["Lake", "Hills"], 3) }, null);
        await social.Send(new VoteCommand(alice, post.Id, 1));
        foreach (var kind in new[] { "bookmark", "like" }) await social.React(alice, post.Id, kind, true);
        await Follow(alice, bob.Require());
        await social.Send(new SetSubscriptionCommand(alice, "bob", true));

        var (_, key) = await Token(alice, "post");
        var assistant = key with { CredentialId = null };
        await social.Mute(alice, bob.Require());
        var spoiler = await Post(await Person("carol"), "Spoilers ahead");
        await social.Send(new AddMutedWordCommand(alice, new("spoilers")));
        foreach (var (reader, told) in new[] { (alice, true), (key, false), (assistant, false) })
        {
            var read = (await social.PostDetail(reader, post.Id)).Post;
            Assert.Equal((told ? 1 : null, told ? 1 : null, told), (read.Poll!.Choice, read.Poll.Options[1].VoteCount, read.Bookmarked));
            Assert.Equal((told, told), (read.Author.Muted, read.Author.Subscribed));
            Assert.Equal((true, true, true), (read.Liked, read.CanReply, read.Author.Following));
            Assert.Equal(told, (await social.Feed(reader, "discover", null, null, null)).Items.Any(p => p.Id == spoiler.Id));
        }
        Assert.Equal(403, await Status(() => social.Feed(assistant, "bookmarks", null, null, null)));
        await social.CreatePost(key, new(alice.Require(), "Hills", ReplyToId: post.Id), null);
    }

    [PostgresFact]
    public async Task ScopesBoundTheDelegatedHumanReadOnlyWritesNothingAndSeesNoDrafts()
    {
        var alice = await Person("alice");
        var bob = await Person("bob");
        var bobPost = await Post(bob, "Bob's post");
        var draft = await social.CreatePost(alice, new CreatePost(alice.Require(), "Private draft", "Draft", "article", Status: "draft"), null);
        var (_, reader) = await Token(alice);

        // Reads work as alice.
        Assert.Equal("alice", (await social.Me(reader)).Profile.Handle);
        Assert.Contains((await social.Feed(reader, "discover", null, null, null)).Items, p => p.Id == bobPost.Id);
        // Writes need post (or article/drafts) scope.
        Assert.Equal(403, await Status(() => Post(reader, "Through a read token")));
        Assert.Equal(403, await Status(() => social.React(reader, bobPost.Id, "like", true)));
        Assert.Equal(403, await Status(() => social.Send(new SetMuteCommand(reader, "bob", true))));
        Assert.Equal(403, await Status(() => social.Send(new UploadMediaCommand(reader, Png(), null, null))));
        Assert.Equal(403, await Status(() => social.Send(new Application.Notifications.MarkNotificationsReadCommand(reader))));
        // Drafts are not readable through a token that can't edit them.
        Assert.Empty(await social.Drafts(reader));
        Assert.Equal(404, await Status(() => social.PostDetail(reader, draft.Id)));

        // A post-scoped token posts and reacts as alice, but can't touch articles.
        var (_, poster) = await Token(alice, "post");
        var posted = await Post(poster, "Through my client");
        Assert.Equal(alice.ProfileId, posted.Author.Id);
        Assert.True(posted.CanEdit);
        await social.React(poster, bobPost.Id, "like", true);
        await Follow(poster, bob.Require());
        Assert.Equal(403, await Status(() => social.CreatePost(poster, new CreatePost(alice.Require(), "Article", "Title", "article"), null)));
        Assert.Empty(await social.Drafts(poster));
        Assert.Equal(404, await Status(() => social.PostDetail(poster, draft.Id)));

        // A delegated token is alice, not an agent: it never edits as bob, and a personal key cannot publish as a team.
        Assert.Equal(403, await Status(() => social.CreatePost(poster, new CreatePost(bob.Require(), "As bob"), null)));
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        Assert.Equal(404, await Status(() => Post(poster, team.ExternalId, "As the team", "team")));
        var (_, teamPoster) = await IssueKey(alice, team.Id, "post");
        Assert.Equal(team.ExternalId, (await Post(teamPoster, team.ExternalId, "As the team", "team")).Author.Id);
    }
}
