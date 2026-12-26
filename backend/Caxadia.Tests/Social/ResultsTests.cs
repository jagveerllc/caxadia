using Caxadia.Application;
using Caxadia.Application.Posts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

public sealed class ResultsTests : SocialTest
{
    private Task Reads(Actor actor, params Guid[] posts) => social.Send(new CountReadsCommand(actor, posts));

    private async Task<int?> ReadCount(Actor viewer, Guid post) => (await social.PostDetail(viewer, post)).Post.ReadCount;

    private Task<TeamResultsDto> Results(Actor viewer, Team team, int days = 30, string? cursor = null, int limit = 20) =>
        social.Send(new GetTeamResultsQuery(viewer, team.Slug, days, cursor, limit));

    [PostgresFact]
    public async Task ReadsAreCountedForThoseWhoCanEditAPostAndNeverTheirOwn()
    {
        var (ada, ben, cyd) = (await Person("ada"), await Person("ben"), await Person("cyd"));
        var (first, second) = (await Post(ada, "First"), await Post(ada, "Second"));
        var draft = await social.CreatePost(ada, new CreatePost(ada.Require(), "Not yet", Status: "draft"), null);
        Assert.Equal(0, await ReadCount(ada, first.Id));
        Assert.Null(draft.ReadCount);

        await Reads(ben, first.Id, first.Id, second.Id, draft.Id, Guid.NewGuid());     // Once each, and only what they can read
        await Reads(cyd, first.Id);
        await Reads(ada, first.Id, second.Id);
        Assert.Equal((2, 1), (await ReadCount(ada, first.Id), await ReadCount(ada, second.Id)));
        Assert.Null(await ReadCount(ben, first.Id));
        Assert.Equal(2, await db.PostReads.CountAsync());

        Assert.Equal(400, await Status(() => Reads(ben)));
        Assert.Equal(400, await Status(() => Reads(ben, [.. Enumerable.Range(0, 101).Select(_ => Guid.NewGuid())])));
    }

    [PostgresFact]
    public async Task ManyPeopleCanReadTheSamePostsAtOnce()
    {
        var ada = await Person("ada");
        var posts = new List<Guid>();
        for (var i = 0; i < 5; i++) posts.Add((await Post(ada, $"Post {i}")).Id);
        var readers = new List<Actor>();
        for (var i = 0; i < 8; i++) readers.Add(await Person($"reader{i}"));
        await Task.WhenAll(readers.Select(async (reader, i) =>
        {
            await using var own = NewDb();
            using var handlers = new SocialHandlers(own, accounts);
            await handlers.Send(new CountReadsCommand(reader, i % 2 == 0 ? posts : [.. posts.AsEnumerable().Reverse()]));
        }));
        foreach (var post in posts) Assert.Equal(8, await ReadCount(ada, post));
    }

    [PostgresFact]
    public async Task ATeamSeesHowItsPostsDid()
    {
        var (ada, ben, cyd, dan) = (await Person("ada"), await Person("ben"), await Person("cyd"), await Person("dan"));
        var team = await Research(ada, ben, cyd);
        var older = await Post(ada, team.ProfileId, "We are hiring");
        var newer = await Post(team.Agent, team.AgentProfile.Id, "What we found");
        await Post(ben, "My own");
        await social.CreatePost(ben, new CreatePost(ben.Require(), "Between us", Audience: "team") { TeamId = team.Workspace.Id }, null);
        await Reads(dan, older.Id, newer.Id);
        await Reads(cyd, older.Id);
        await Reads(ben, older.Id, newer.Id);                                           // Their own team's
        await social.React(dan, older.Id, "like", true);
        await social.React(dan, older.Id, "repost", true);
        await social.React(dan, older.Id, "bookmark", true);
        await Post(dan, dan.Require(), "Where?", replyToId: older.Id);
        await Post(ada, team.ProfileId, "In Bern", replyToId: older.Id);
        await Post(dan, "Look at this", newer.Id);

        var results = await Results(ben, team);
        Assert.Equal(["What we found", "We are hiring"], results.Items.Select(p => p.Body));
        Assert.Equal([1, 2], results.Items.Select(p => p.ReadCount));
        Assert.Null(await ReadCount(cyd, newer.Id));
        Assert.Equal(new TeamTotalsDto(2, 3, 1, 1, 2, 1), results.Totals);

        var first = await Results(ben, team, limit: 1);
        var second = await Results(ben, team, cursor: first.NextCursor, limit: 1);
        Assert.Equal((newer.Id, older.Id), (Assert.Single(first.Items).Id, Assert.Single(second.Items).Id));
        Assert.Equal(results.Totals, first.Totals);
        Assert.Null(second.Totals);
        Assert.Null(second.NextCursor);

        await db.Posts.Where(p => p.Id == older.Id).ExecuteUpdateAsync(s => s.SetProperty(p => p.PublishedAt, p => p.PublishedAt - TimeSpan.FromDays(8)));
        db.ChangeTracker.Clear();
        Assert.Equal(new TeamTotalsDto(1, 1, 0, 0, 0, 1), (await Results(ada, team, days: 7)).Totals);

        Assert.Equal(403, await Status(() => Results(cyd, team)));                      // A Viewer
        Assert.Equal(403, await Status(() => Results(team.Agent, team)));
        Assert.Equal(404, await Status(() => Results(dan, team)));
        Assert.Equal(400, await Status(() => Results(ada, team, days: 0)));
    }
}
