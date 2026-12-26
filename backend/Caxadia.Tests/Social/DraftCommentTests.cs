using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Mentions;
using Caxadia.Application.Posts;
using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

// What the people of a team say about its drafts: who reads and writes it, who hears about it, and when it goes.
public sealed class DraftCommentTests : SocialTest
{
    private Actor alice = null!, bob = null!, cyd = null!, vera = null!, carol = null!;   // Owner, two Members, a Viewer, and nobody of the team
    private Team team = null!;

    private async Task<PostDto> World()
    {
        alice = await Person("alice"); bob = await Person("bob"); cyd = await Person("cyd"); vera = await Person("vera"); carol = await Person("carol");
        team = await Research(alice, bob, vera);
        await social.Join(team.Workspace, cyd, "Member");
        return await Draft(bob, "We found something");
    }

    private Task<PostDto> Draft(Actor by, string body) => social.CreatePost(by, new CreatePost(team.ProfileId, body, Status: "draft"), null);
    private Task<DraftCommentDto> Say(Actor by, PostDto draft, string text) => social.Send(new AddDraftCommentCommand(by, draft.Id, text));
    private Task<DraftCommentPageDto> Read(Actor by, PostDto draft, string? cursor = null, int limit = 50) => social.Send(new ListDraftCommentsQuery(by, draft.Id, cursor, limit));
    private Task Delete(Actor by, PostDto draft, Guid comment) => social.Send(new DeleteDraftCommentCommand(by, draft.Id, comment));
    private async Task<string[]> Inbox(Actor reader) => (await social.Notifications(reader)).Where(n => n.ReadAt is null).Select(n => n.Text).ToArray();
    private Task<PostDto> Publish(Actor by, PostDto draft) => social.EditPost(by, draft.Id, new UpdatePost(null, Status: "published"));

    [PostgresFact]
    public async Task ThoseWhoCanEditATeamsDraftTalkAboutItUntilItIsPublished()
    {
        var draft = await World();
        Assert.Equal(0, draft.CommentCount);
        var first = await Say(alice, draft, "  Which numbers are these?  ");
        await Say(bob, draft, "From May");
        await Say(cyd, draft, "Add a chart");

        var page = await Read(bob, draft, limit: 2);
        Assert.Equal([("Alice", "Which numbers are these?", false), ("Bob", "From May", true)], page.Items.Select(c => (c.Author.Name, c.Body, c.CanDelete)));
        page = await Read(bob, draft, page.NextCursor, 2);
        Assert.Equal((null, "Add a chart"), (page.NextCursor, Assert.Single(page.Items).Body));
        Assert.Equal(3, (await social.PostDetail(cyd, draft.Id)).Post.CommentCount);
        Assert.Equal(3, Assert.Single(await social.Drafts(alice)).CommentCount);

        // Not the team's Viewer, nor anybody else, nor its agent.
        foreach (var other in new[] { vera, carol })
        {
            Assert.Equal(404, await Status(() => Read(other, draft)));
            Assert.Equal(404, await Status(() => Say(other, draft, "Hello")));
        }
        Assert.Equal(403, await Status(() => Read(team.Agent, draft)));
        Assert.Null((await social.PostDetail(team.Agent, draft.Id)).Post.CommentCount);

        Assert.Equal(404, await Status(() => Delete(bob, draft, first.Id)));
        await Delete(alice, draft, first.Id);
        Assert.Equal(400, await Status(() => Say(alice, draft, " ")));
        Assert.Equal(400, await Status(() => Say(alice, draft, new string('a', 1001))));

        var published = await Publish(alice, draft);
        Assert.Null(published.CommentCount);
        Assert.Empty(await db.DraftComments.ToListAsync());
        Assert.Equal(409, await Status(() => Read(alice, draft)));
        Assert.Equal(409, await Status(() => Say(alice, draft, "Too late")));

        // Nobody else sees a person's own draft.
        var own = await social.CreatePost(alice, new CreatePost(alice.Require(), "Mine", Status: "draft"), null);
        Assert.Null(own.CommentCount);
        Assert.Equal(409, await Status(() => Say(alice, own, "Note to self")));
    }

    [PostgresFact]
    public async Task TheWriterThoseWhoCommentedAndThoseMentionedHearAboutACommentOnce()
    {
        var draft = await World();
        await Say(alice, draft, "Looks good, @cyd? And @vera, @carol, @research_bot?");
        const string said = "Alice commented on a draft.";
        var told = Assert.Single(await social.Notifications(bob));
        Assert.Equal(("comment", said, "Research", $"/posts/{draft.Id}", null, null), (told.Kind, told.Text, told.Place, told.Url, told.Quote, told.Post));
        Assert.Equal([said], await Inbox(cyd));
        foreach (var other in new[] { alice, vera, carol, team.Agent }) Assert.Empty(await Inbox(other));

        await Say(cyd, draft, "It does");
        Assert.Equal(["Cyd commented on a draft."], await Inbox(bob));
        Assert.Equal(["Cyd commented on a draft."], await Inbox(alice));
        Assert.Equal([said], await Inbox(cyd));

        // Who no longer edits for the team hears nothing more.
        await db.Notifications.ExecuteDeleteAsync();
        await db.Memberships.Where(m => m.ProfileId == bob.ProfileId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, "Viewer"));
        await Say(alice, draft, "Then I publish it");
        Assert.Empty(await Inbox(bob));
        Assert.Equal([said], await Inbox(cyd));
        await social.Send(new DeletePostCommand(alice, draft.Id));
        Assert.Empty(await Inbox(cyd));
        Assert.Empty(await db.DraftComments.ToListAsync());
    }

    [PostgresFact]
    public async Task WhatAnAgentWroteIsDiscussedByThoseWhoLookAfterIt()
    {
        await World();
        await social.Send(new ChangeAgentCommand(alice, team.Slug, team.AgentProfile.Id, new(Approval: ApprovalRules.Always, ResponsibleId: bob.ProfileId)));
        var waiting = await Post(team.Agent, team.AgentProfile.Id, "Fish");
        await db.Notifications.ExecuteDeleteAsync();
        await Say(alice, waiting, "@bob, @cyd, is that so?");
        Assert.Equal(["Alice commented on a draft."], await Inbox(bob));
        Assert.Empty(await Inbox(cyd));
        Assert.Equal(404, await Status(() => Read(cyd, waiting)));
        Assert.Equal(1, Assert.Single((await social.Send(new ListWaitingPostsQuery(bob, team.Slug))).Items).CommentCount);
    }

    [PostgresFact]
    public async Task ACommentMentionsOnlyThoseWhoCanEditTheDraft()
    {
        var draft = await World();
        Task<ProfileDto[]> Ask(string? query, string? handles) => social.Send(new ListMentionsQuery(alice, alice.Require(), null, query, handles, draft.Id));
        Assert.Equal(["bob"], (await Ask("bo", null)).Select(p => p.Handle));
        Assert.Empty(await Ask("ver", null));
        Assert.Equal(["bob", "cyd"], (await Ask(null, "bob,cyd,vera,carol,research_bot")).Select(p => p.Handle));
        Assert.Equal(404, await Status(() => social.Send(new ListMentionsQuery(carol, carol.Require(), null, "bo", null, draft.Id))));
    }
}
