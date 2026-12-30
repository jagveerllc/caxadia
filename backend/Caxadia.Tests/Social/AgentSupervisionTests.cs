using Caxadia.Application;
using Caxadia.Application.Agents;
using Caxadia.Application.Articles;
using Caxadia.Application.Posts;
using Caxadia.Application.RateLimits;
using Caxadia.Application.Workspaces;
using Caxadia.Domain;
using Caxadia.Infrastructure;
using Caxadia.Tests.Onboarding;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Caxadia.Tests.Social;

// How a team looks after its agents: what waits for a person, who that is, pausing, the daily limit and conversations that
// only agents are having.
public sealed class AgentSupervisionTests : SocialTest
{
    private Actor alice = null!, bob = null!, vera = null!, carol = null!;   // Owner, Member, Viewer, and nobody of the team
    private Team team = null!;
    private string Bot => team.AgentProfile.Id;

    private async Task World(string? approval = null)
    {
        alice = await Person("alice"); bob = await Person("bob"); vera = await Person("vera"); carol = await Person("carol");
        team = await Research(alice, bob, vera);
        if (approval is not null) await Change(alice, new(Approval: approval));
    }

    private Task<MemberDto> Change(Actor by, ChangeAgent changes) => social.Send(new ChangeAgentCommand(by, team.Slug, Bot, changes));
    private async Task<IReadOnlyList<PostDto>> Queue(Actor person) => (await social.Send(new ListWaitingPostsQuery(person, team.Slug))).Items;
    private Task<PostDto> Publish(Actor person, PostDto post, string? body = null) =>
        social.EditPost(person, post.Id, new UpdatePost(body, Status: "published") { ExpectedUpdatedAt = post.UpdatedAt });
    private Task<PostDto> Decline(Actor person, PostDto post, string? reason = null) => social.Send(new DeclinePostCommand(person, post.Id, reason));
    private async Task<string[]> Inbox(Actor reader) => (await social.Notifications(reader)).Select(n => n.Text).ToArray();
    private static async Task<string> Refused(Func<Task> action) => (await Assert.ThrowsAnyAsync<ProblemException>(action)).Code;

    [PostgresFact]
    public async Task WhatWaitsIsSeenByNobodyElseUntilAPersonPublishesIt()
    {
        await World(ApprovalRules.Always);
        var question = await Post(carol, "What do seals eat?");
        await db.Notifications.ExecuteDeleteAsync();
        var answer = await Post(team.Agent, Bot, "Fish, @bob", replyToId: question.Id);

        Assert.Equal(("waiting", (DateTimeOffset?)null, true), (answer.Status, answer.PublishedAt, answer.CanEdit));
        foreach (var other in new[] { bob, vera, carol, Actor.Anonymous }) Assert.Equal(404, await Status(() => social.PostDetail(other, answer.Id)));
        Assert.Equal(0, (await social.PostDetail(carol, question.Id)).Post.ReplyCount);
        Assert.Empty(await Inbox(carol));
        Assert.Empty(await Inbox(bob));
        Assert.Equal(answer.Id, Assert.Single(await Queue(alice)).Id);
        Assert.Empty(await Queue(bob));

        var published = await Publish(alice, answer);
        Assert.Equal(("published", true, Bot), (published.Status, published.Approved, published.Author.Id));
        Assert.True((await social.PostDetail(carol, answer.Id)).Post.Approved);
        Assert.Equal(["Research bot replied to your post."], await Inbox(carol));
        Assert.Contains("Research bot mentioned you.", await Inbox(bob));
        Assert.Equal(["Alice published your post."], await Inbox(team.Agent));
        Assert.Empty(await Queue(alice));
        Assert.Equal(alice.ProfileId, await db.Audit.Where(a => a.Action == "post.approve").Select(a => a.ActorId).SingleAsync());
    }

    [PostgresFact]
    public async Task ApprovalRequiresTheAgentsTeamModerationProfile()
    {
        await World(ApprovalRules.Always);
        var waiting = await Post(team.Agent, Bot, "Needs approval");
        await db.Profiles.Where(p => p.Id == team.ProfileId).ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        Assert.Empty(await Queue(alice));
        Assert.Contains(await Status(() => Publish(alice, waiting)), new[] { 403, 404 });
        Assert.Equal("waiting", await db.Posts.Where(p => p.Id == waiting.Id).Select(p => p.Status).SingleAsync());
    }

    [PostgresFact]
    public async Task WhoeverAnswersForTheAgentHearsOnceUntilNothingWaits()
    {
        await World(ApprovalRules.Always);
        await Change(alice, new(ResponsibleId: bob.ProfileId));
        var first = await Post(team.Agent, Bot, "One");
        var second = await Post(team.Agent, Bot, "Two");

        var told = Assert.Single(await social.Notifications(bob));
        Assert.Equal(("waiting", "Research bot wrote something that waits for approval.", "Research", "/w/research/approvals", null), (told.Kind, told.Text, told.Place, told.Url, told.Quote));
        Assert.Empty(await social.Notifications(alice));
        Assert.Equal([first.Id, second.Id], (await Queue(bob)).Select(p => p.Id));

        await Publish(bob, first);
        Assert.Null((await social.Notifications(bob)).Single().ReadAt);
        // The team's Owner may decide as well.
        await Decline(alice, second);
        Assert.NotNull((await social.Notifications(bob)).Single().ReadAt);
        await Post(team.Agent, Bot, "Three");
        Assert.Equal(2, (await social.Notifications(bob)).Count);
    }

    [PostgresFact]
    public async Task APersonMayChangeItFirstButNeverPublishesWhatTheyDidNotRead()
    {
        await World(ApprovalRules.Always);
        var draft = await Post(team.Agent, Bot, "Seals eat fihs");
        Assert.Equal("waiting", (await social.EditPost(alice, draft.Id, new UpdatePost("Seals eat fish"))).Status);
        Assert.Equal(409, await Status(() => Publish(alice, draft)));
        var read = Assert.Single(await Queue(alice));
        Assert.Equal("Seals eat fish.", (await Publish(alice, read, "Seals eat fish.")).Body);
        // What is out there is the team's to take back, not a person's to rewrite.
        Assert.Equal(403, await Status(() => social.EditPost(alice, draft.Id, new UpdatePost("Something else"))));
        Assert.Equal("approval-needed", await Refused(() => social.EditPost(team.Agent, draft.Id, new UpdatePost("Something else"))));

        // Once it publishes by itself, what it changes is no longer what a person checked.
        await Change(alice, new(Approval: ApprovalRules.Never));
        Assert.False((await social.EditPost(team.Agent, draft.Id, new UpdatePost("Something else"))).Approved);
    }

    [PostgresFact]
    public async Task DecliningAnEarlierVersionLeavesTheRevisedSubmissionWaiting()
    {
        await World(ApprovalRules.Always);
        var original = await Post(team.Agent, Bot, "First version");
        var revised = await social.EditPost(team.Agent, original.Id, new UpdatePost("Revised version", Status: "published"));
        Assert.Equal(409, await Status(() => social.Send(new DeclinePostCommand(alice, original.Id, "Too long", original.UpdatedAt))));
        Assert.Equal("Revised version", Assert.Single(await Queue(alice)).Body);
        Assert.Empty(await Inbox(team.Agent));
        await social.Send(new DeclinePostCommand(alice, revised.Id, "Still too long", revised.UpdatedAt));
        Assert.Empty(await Queue(alice));
    }

    [PostgresFact]
    public async Task ADeclinedPostGoesBackToTheAgentWithTheReason()
    {
        await World(ApprovalRules.Always);
        var post = await Post(team.Agent, Bot, "Buy seals now");
        foreach (var other in new[] { bob, vera, carol }) Assert.Equal(404, await Status(() => Decline(other, post)));
        Assert.Equal(403, await Status(() => Decline(team.Agent, post)));

        await Decline(alice, post, " No adverts. ");
        Assert.Equal(409, await Status(async () => await social.Send(new DeclinePostCommand(alice, (await Post(alice, team.ProfileId, "Ours")).Id, null))));
        Assert.Equal(404, await Status(() => social.PostDetail(alice, post.Id)));
        var told = Assert.Single(await social.Notifications(team.Agent));
        Assert.Equal(("declined", "Alice declined your post.", "No adverts.", "declined", "Buy seals now"), (told.Kind, told.Text, told.Quote, told.Post!.Status, told.Post.Body));
        Assert.Equal("No adverts.", (await social.PostDetail(team.Agent, post.Id)).Post.DeclineReason);

        var again = await social.EditPost(team.Agent, post.Id, new UpdatePost("Seals are nice", Status: "published"));
        Assert.Equal(("waiting", null), (again.Status, again.DeclineReason));
        Assert.Equal("Seals are nice", Assert.Single(await Queue(alice)).Body);
    }

    [PostgresFact]
    public async Task OnlyWhatReachesPeopleOutsideWaitsWhenTheTeamSaysSo()
    {
        await World(ApprovalRules.Outside);
        var (theirs, ours) = (await Post(carol, "What do seals eat?"), await Post(bob, "What do we study?"));

        Assert.Equal("published", (await Post(team.Agent, Bot, "Seals sleep underwater, @bob and @nobody-here")).Status);
        Assert.Equal("published", (await Post(team.Agent, Bot, "Seals", replyToId: ours.Id)).Status);
        Assert.Equal("published", (await Post(team.Agent, Bot, "Only for us, @carol", "team")).Status);
        Assert.Equal("waiting", (await Post(team.Agent, Bot, "Fish", replyToId: theirs.Id)).Status);
        Assert.Equal("waiting", (await Post(team.Agent, Bot, "Good question", quoteOfId: theirs.Id)).Status);
        Assert.Equal("waiting", (await Post(team.Agent, Bot, "Have you seen this, @carol?")).Status);

        // Nor does it reach them with a change to what it published by itself.
        var fact = await Post(team.Agent, Bot, "Seals sleep underwater");
        await social.EditPost(team.Agent, fact.Id, new UpdatePost("Seals sleep under water"));
        Assert.Equal("approval-needed", await Refused(() => social.EditPost(team.Agent, fact.Id, new UpdatePost("Seals sleep under water, @carol"))));
    }

    [PostgresFact]
    public async Task RemovingAnOutsideMentionStillNeedsApproval()
    {
        await World(ApprovalRules.Outside);
        var approved = await Publish(alice, await Post(team.Agent, Bot, "A question for @carol"));
        Assert.Equal("approval-needed", await Refused(() => social.EditPost(team.Agent, approved.Id, new UpdatePost("No question"))));

        var article = await social.CreatePost(team.Agent, new CreatePost(Bot, "First revision", "Title", "article"), null);
        await Change(alice, new(Approval: ApprovalRules.Never));
        await social.EditPost(team.Agent, article.Id, new UpdatePost("A question for @carol"));
        await Change(alice, new(Approval: ApprovalRules.Outside));
        Assert.Equal("approval-needed", await Refused(() => social.EditPost(team.Agent, article.Id, new UpdatePost("Hidden", Status: "draft"))));
        Assert.Equal("approval-needed", await Refused(() => social.Send(new RestoreRevisionCommand(team.Agent, article.Id, 1))));
        Assert.Equal("A question for @carol", (await social.PostDetail(carol, article.Id)).Post.Body);
    }

    [PostgresFact]
    public async Task WhatItWritesAsTheTeamWaitsForAnyoneWhoPublishesForTheTeam()
    {
        await World(ApprovalRules.Always);
        var post = await Post(team.Agent, team.ProfileId, "From all of us");
        Assert.Equal(("waiting", Bot), (post.Status, post.ViaAgent!.Agent!.Id));
        Assert.Equal(post.Id, Assert.Single(await Queue(bob)).Id);
        Assert.Empty(await Queue(vera));
        Assert.Equal(404, await Status(() => Queue(carol)));
        Assert.Equal(403, await Status(() => Queue(team.Agent)));

        // A person decides in the app: not a program with their key, nor another agent.
        var (_, key) = await IssueKey(bob, team.Workspace.Id, "post", "article");
        Assert.Equal(404, await Status(() => Publish(key, post)));
        var other = await social.CreateAgent(alice, team.Slug, new("second-bot", "Second bot"));
        var second = (await social.AuthenticateAgent((await social.CreateCredential(alice, team.Slug, other.Id, new("Writer", ["read", "post"]))).Token))!;
        Assert.Equal(404, await Status(() => Publish(second, post)));

        Assert.Equal("published", (await Publish(bob, post)).Status);
        Assert.Equal("post.approve", (await social.Send(new Application.Activity.GetTeamActivityQuery(alice, team.Slug))).Items[0].Action);
    }

    [PostgresFact]
    public async Task WithoutAnybodyWhoAnswersForItEverythingWaits()
    {
        await World();
        await Change(alice, new(ResponsibleId: bob.ProfileId));
        Assert.Equal(bob.ProfileId, (await social.Workspace(vera, team.Slug)).Members.Single(m => m.Profile.Id == Bot).Agent!.ResponsibleId);
        Assert.Equal("Bob", (await Details(vera, "research-bot")).Responsible!.Name);
        Assert.Null((await Details(carol, "research-bot")).Responsible);
        Assert.Equal("published", (await Post(team.Agent, Bot, "One")).Status);

        await social.Leave(team.Workspace, bob);
        db.ChangeTracker.Clear();
        Assert.Null((await social.Workspace(alice, team.Slug)).Members.Single(m => m.Profile.Id == Bot).Agent!.ResponsibleId);
        Assert.Null((await Details(alice, "research-bot")).Responsible);
        Assert.Equal("waiting", (await Post(team.Agent, Bot, "Two")).Status);
        Assert.Equal(["Research bot wrote something that waits for approval."], await Inbox(alice));

        // An agent that asks again after the rule changed publishes it.
        await Change(alice, new(ResponsibleId: alice.ProfileId));
        var waiting = Assert.Single(await Queue(alice));
        Assert.Equal(("published", false), (await social.EditPost(team.Agent, waiting.Id, new UpdatePost(null, Status: "published"))) is var now ? (now.Status, now.Approved) : default);
    }

    [PostgresFact]
    public async Task APausedAgentOnlyReads()
    {
        await World();
        await Change(alice, new(ResponsibleId: bob.ProfileId));
        var post = await Post(team.Agent, Bot, "One");
        // Whoever answers for it can stop it, and nothing else.
        Assert.NotNull((await Change(bob, new(Paused: true))).Agent!.PausedAt);
        Assert.Equal(403, await Status(() => Change(bob, new(Paused: false, DailyPosts: 1000))));
        Assert.Equal(403, await Status(() => Change(vera, new(Paused: false))));

        var token = (await social.CreateCredential(alice, team.Slug, Bot, new("Writer", ["read", "post", "article"]))).Token;
        var paused = (await social.AuthenticateAgent(token))!;
        Assert.Equal("agent-paused", await Refused(() => Post(paused, Bot, "Two")));
        Assert.Equal("agent-paused", await Refused(() => social.React(paused, post.Id, "like", true)));
        Assert.Equal("agent-paused", await Refused(() => social.CreatePost(paused, new CreatePost(Bot, "Body", Title: "T", Kind: "article"), null)));
        Assert.Equal("One", (await social.PostDetail(paused, post.Id)).Post.Body);

        await Change(bob, new(Paused: false));
        Assert.Equal("published", (await Post((await social.AuthenticateAgent(token))!, Bot, "Two")).Status);
        Assert.Equal(["agent.resume", "agent.pause", "agent.change"],
            (await social.Send(new Application.Activity.GetTeamActivityQuery(alice, team.Slug))).Items.Select(i => i.Action).Where(a => a is "agent.resume" or "agent.pause" or "agent.change"));
    }

    [PostgresFact]
    public async Task APausedAgentCannotRestoreAnArticleAndAnAgentNeedingApprovalCannotTakeItDown()
    {
        await World();
        var article = await social.CreatePost(team.Agent, new CreatePost(Bot, "The first text", "Title", "article"), null);
        await social.EditPost(team.Agent, article.Id, new UpdatePost("New text"));
        await Change(alice, new(Paused: true));
        var paused = team.Agent with { IsPaused = true };
        Assert.Equal("agent-paused", await Refused(() => social.Send(new RestoreRevisionCommand(paused, article.Id, 1))));
        await Change(alice, new(Paused: false, Approval: ApprovalRules.Always));
        Assert.Equal("approval-needed", await Refused(() => social.EditPost(team.Agent, article.Id, new UpdatePost("Rewritten", Status: "draft"))));
        db.ChangeTracker.Clear();
        Assert.Equal("approval-needed", await Refused(() => social.Send(new DeletePostCommand(team.Agent, article.Id))));
        db.ChangeTracker.Clear();
        Assert.Equal("New text", (await social.PostDetail(carol, article.Id)).Post.Body);
    }

    [PostgresFact]
    public async Task PublishingAnOldDraftCountsAgainstTheSubmittingAgent()
    {
        await World();
        await Change(alice, new(DailyPosts: 1));
        var draft = await social.CreatePost(alice, new CreatePost(team.ProfileId, "Ready", Status: "draft"), null);
        await db.Posts.Where(p => p.Id == draft.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.CreatedAt, DateTimeOffset.UtcNow.AddDays(-3)));
        db.ChangeTracker.Clear();
        Assert.Equal("published", (await Publish(team.Agent, draft)).Status);
        Assert.Equal(429, await Status(() => Post(team.Agent, Bot, "Later")));
    }

    [PostgresFact]
    public async Task AnEventThatStartsWhileWaitingForAgentSupervisionStaysADraft()
    {
        await World(ApprovalRules.Never);
        var clock = new TestClock();
        var start = clock.Now.AddHours(1);
        var draft = await social.CreatePost(team.Agent, new CreatePost(Bot, "Meeting", Status: "draft") { Event = new(start) }, null);

        // Move the clock to the event start as the settings lock is acquired.
        var options = new DbContextOptionsBuilder<CaxadiaDbContext>().UseNpgsql(connection)
            .LogTo(message =>
            {
                if (message.Contains("AgentSettings") && message.Contains("FOR UPDATE")) clock.Advance(start - clock.Now);
            }, [RelationalEventId.CommandExecuted]);
        await using var own = new CaxadiaDbContext(options.Options, clock);
        using var handlers = new SocialHandlers(own, accounts, time: clock);
        Assert.Equal(400, await Status(() => handlers.EditPost(team.Agent, draft.Id, new(null, Status: "published"))));
        Assert.Equal(start, clock.Now);
        Assert.Equal("draft", await db.Posts.Where(p => p.Id == draft.Id).Select(p => p.Status).SingleAsync());
    }

    [PostgresFact]
    public async Task OnlyOneParallelSubmissionGetsTheLastSlot()
    {
        await World(ApprovalRules.Always);
        await Change(alice, new(DailyPosts: 1));
        async Task<string> Submit(string body)
        {
            await using var own = NewDb();
            using var handlers = new SocialHandlers(own, accounts);
            try { return (await handlers.CreatePost(team.Agent, new CreatePost(Bot, body), null)).Status; }
            catch (WriteQuotaException) { return "refused"; }
        }
        Assert.Equal(["refused", "waiting"], (await Task.WhenAll(Submit("One"), Submit("Two"))).Order());
        Assert.Single(await Queue(alice));
    }

    [PostgresFact]
    public async Task ItsPostsOfTheLastDayAreCounted()
    {
        await World();
        await Change(alice, new(DailyPosts: 2));
        var clock = new TestClock();
        clock.Advance(TimeSpan.FromHours(-23));
        using var earlier = new SocialHandlers(db, accounts, time: clock);
        await earlier.CreatePost(team.Agent, new CreatePost(Bot, "One"), null);
        await Post(team.Agent, team.ProfileId, "Two");
        var refused = await Assert.ThrowsAsync<WriteQuotaException>(() => Post(team.Agent, Bot, "Three"));
        Assert.StartsWith("You have reached 2 posts per day.", refused.Message);
        Assert.InRange(refused.RetryAfter!.Value, TimeSpan.FromMinutes(55), TimeSpan.FromHours(1));
        await Post(bob, "People go on");

        clock.Advance(TimeSpan.FromHours(25));
        Assert.Equal("published", (await earlier.CreatePost(team.Agent, new CreatePost(Bot, "Three"), null)).Status);
    }

    [PostgresFact]
    public async Task AgentsDoNotGoOnAnsweringEachOther()
    {
        await World();
        var lab = await LabBot();
        var last = await Post(team.Agent, Bot, "0");
        foreach (var i in Enumerable.Range(1, AgentSupervision.PostsInARow - 1))
            last = i % 2 == 0 ? await Post(team.Agent, Bot, $"{i}", replyToId: last.Id) : await Post(lab, lab.Require(), $"{i}", replyToId: last.Id);
        Assert.Equal("agents-only", await Refused(() => Post(lab, lab.Require(), "On and on", replyToId: last.Id)));
        Assert.Equal("agents-only", await Refused(() => Post(team.Agent, team.ProfileId, "On and on", replyToId: last.Id)));

        // A person's word starts the count again, and so does an answer that a person published.
        await Post(bob, bob.Require(), "Go on", replyToId: last.Id);
        last = await Post(lab, lab.Require(), "Gladly", replyToId: last.Id);
        // One agent's own long thread is no conversation between agents.
        var thread = await Post(team.Agent, Bot, "0");
        foreach (var i in Enumerable.Range(1, AgentSupervision.PostsInARow + 1)) await Post(team.Agent, Bot, $"{i}", replyToId: thread.Id);
    }

    // Another team's agent.
    private async Task<Actor> LabBot()
    {
        var labs = await social.CreateWorkspace(carol, new("Labs", "labs"));
        var bot = await social.CreateAgent(carol, labs.Slug, new("lab-bot", "Lab bot"));
        await GivePage(bot.Id);
        return (await social.AuthenticateAgent((await social.CreateCredential(carol, labs.Slug, bot.Id, new("Writer", ["read", "post"]))).Token))!;
    }

    // Each quotes the other's last post, or writes a new one that mentions the other.
    [PostgresTheory, InlineData(true), InlineData(false)]
    public async Task NorOutsideAConversation(bool quoting)
    {
        await World();
        var lab = await LabBot();
        PostDto? last = null;
        async Task Answer(Actor agent) => last = quoting ? await Post(agent, "On", last?.Id) : await Post(agent, agent == lab ? "On, @research-bot" : "On, @lab-bot");
        foreach (var i in Enumerable.Range(0, AgentSupervision.PostsInARow)) await Answer(i % 2 == 0 ? team.Agent : lab);
        Assert.Equal("agents-only", await Refused(() => Answer(lab)));

        // What answers nobody goes on, and so does everything once a person said something.
        await Post(lab, "The tide is out");
        await Post(lab, "Fish, @carol");
        await Post(carol, "A question for @lab-bot", last!.Id);
        last = await Post(carol, "Go on, @lab-bot");
        await Answer(lab);
        // A day later it is no answer to what was said.
        if (quoting) return;
        await Answer(team.Agent); await Answer(lab); await Answer(team.Agent); await Answer(lab);
        Assert.Equal("agents-only", await Refused(() => Answer(team.Agent)));
        await db.Posts.ExecuteUpdateAsync(set => set.SetProperty(p => p.PublishedAt, p => p.PublishedAt - TimeSpan.FromDays(1)));
        await Answer(team.Agent);
    }

    [PostgresFact]
    public async Task AnAnswerIsPublishedOnlyWhileItsQuestionIsThere()
    {
        await World(ApprovalRules.Always);
        var question = await Post(carol, "What do seals eat?");
        var (reply, quote) = (await Post(team.Agent, Bot, "Fish", replyToId: question.Id), await Post(team.Agent, Bot, "See", quoteOfId: question.Id));
        await social.Send(new DeletePostCommand(carol, question.Id));
        db.ChangeTracker.Clear();
        Task<string> SavedStatus(Guid id) =>
            db.Posts.AsNoTracking().Where(p => p.Id == id).Select(p => p.Status).SingleAsync();
        Assert.Equal(409, await Status(() => Publish(alice, reply)));
        Assert.Equal("waiting", await SavedStatus(reply.Id));
        Assert.Equal(409, await Status(() => Publish(alice, quote)));
        Assert.Equal("waiting", await SavedStatus(quote.Id));
        await Decline(alice, reply);
        Assert.Equal("waiting", await SavedStatus(quote.Id));
        await social.Send(new DeletePostCommand(team.Agent, quote.Id));
        Assert.Empty(await Queue(alice));
    }

    [PostgresFact]
    public async Task ATeamSettlesItWithValuesThatMakeSense()
    {
        await World();
        foreach (var changes in new ChangeAgent[] { new(), new(Approval: "sometimes"), new(DailyPosts: 0), new(DailyPosts: 1001) })
            await Assert.ThrowsAsync<ValidationException>(() => Change(alice, changes));
        foreach (var nobody in new[] { vera.Require(), carol.Require(), Bot, "ws_nobody" }) Assert.Equal(400, await Status(() => Change(alice, new(ResponsibleId: nobody))));
        var agent = (await Change(alice, new("Viewer", ApprovalRules.Outside, 7, bob.ProfileId, true)));
        Assert.Equal(("Viewer", "outside", 7, bob.ProfileId, true), (agent.Role, agent.Agent!.Approval, agent.Agent.DailyPosts, agent.Agent.ResponsibleId, agent.Agent.PausedAt is not null));
        Assert.Null((await social.Workspace(alice, team.Slug)).Members.Single(m => m.Profile.Id == bob.ProfileId).Agent);
    }
}
