using Caxadia.Application;
using Caxadia.Application.Posts;
using Caxadia.Application.Tags;

namespace Caxadia.Tests.Social;

// Muted words and tags: a person's own setting; their feeds mark the posts that contain one, never their own.
public sealed class MutedWordTests : SocialTest
{
    private static List<string> Matches(string[] muted, string text, params string[] tags) =>
        new MutedWordSet(muted.Select(v => MutedWordRules.Normalize(v)!)).Matches(null, text, tags);

    [Fact]
    public void WordsMatchWholeWordsPhrasesAndTags()
    {
        Assert.Equal(["cat"], Matches(["Cat"], "A CAT sat"));
        Assert.Empty(Matches(["cat"], "category and concatenate"));
        Assert.Equal(["cat"], Matches(["cat"], "about #cat"));
        Assert.Equal(["big cat"], Matches(["big  cat"], "the BIG\n cat"));
        Assert.Empty(Matches(["big cat"], "big fat cat"));
        // A #tag matches the post's tags only.
        Assert.Equal(["#spoilers"], Matches(["#Spoilers"], "no words here", "spoilers"));
        Assert.Empty(Matches(["#spoilers"], "spoilers in the text"));
        // Symbols and unspaced scripts.
        Assert.Equal(["c++"], Matches(["C++"], "I write c++ daily"));
        Assert.Empty(Matches(["c++"], "abc++"));
        Assert.Equal(["猫"], Matches(["猫"], "黒猫です"));
        Assert.Equal(["🍕"], Matches(["🍕"], "pizza🍕time"));
        // Each match once, in the order they were muted.
        Assert.Equal(["zebra", "ant"], Matches(["zebra", "ant", "bee"], "ant zebra ant"));

        Assert.Equal("big cat", MutedWordRules.Normalize("  Big \t Cat "));
        Assert.Equal("#rust", MutedWordRules.Normalize("#Rust"));
        Assert.Null(MutedWordRules.Normalize("#2026"));
        Assert.Null(MutedWordRules.Normalize("   "));
        Assert.Null(MutedWordRules.Normalize(new string('a', MutedWordRules.MaxLength + 1)));
    }

    [PostgresFact]
    public async Task FeedsMarkPostsWithMutedWordsButNotYourOwnOrBookmarks()
    {
        var alice = await Person("alice"); var bob = await Person("bob");
        var plain = await Post(bob, "Plain post");
        var spoiler = await Post(bob, "No Spoilers here, I promise");
        var tagged = await Post(bob, "Release notes #Rust");
        var mine = await Post(alice, "My own spoilers");
        await social.React(alice, spoiler.Id, "bookmark", true);
        await social.Send(new AddMutedWordCommand(alice, new("spoilers")));
        await social.Send(new AddMutedWordCommand(alice, new("#rust", DateTimeOffset.UtcNow.AddDays(1))));
        // An expired mute is ignored.
        db.MutedWords.Add(new() { ProfileId = alice.Require(), Value = "plain", CreatedAt = DateTimeOffset.UtcNow.AddDays(-2), ExpiresAt = DateTimeOffset.UtcNow.AddDays(-1) });
        await db.SaveChangesAsync();

        var feed = (await social.Feed(alice, "discover", null, null, null)).Items.ToDictionary(p => p.Id, p => p.MutedWords);
        Assert.Equal(["spoilers"], feed[spoiler.Id]);
        Assert.Equal(["#rust"], feed[tagged.Id]);
        Assert.Null(feed[plain.Id]);
        Assert.Null(feed[mine.Id]);
        // Searches and tag pages too; bookmarks and other people's feeds don't.
        Assert.Equal(["spoilers"], Assert.Single((await social.Feed(alice, "discover", "promise", null, null)).Items).MutedWords);
        Assert.Equal(["#rust"], Assert.Single((await social.Send(new GetFeedQuery(alice, null, null, null, null) { Tag = "rust" })).Items).MutedWords);
        Assert.Null(Assert.Single((await social.Feed(alice, "bookmarks", null, null, null)).Items).MutedWords);
        Assert.All((await social.Feed(bob, "discover", null, null, null)).Items, p => Assert.Null(p.MutedWords));
    }

    [PostgresFact]
    public async Task MutedWordsAreAPersonsOwnSetting()
    {
        var alice = await Person("alice"); var bob = await Person("bob"); var viewer = await Person("viewer");
        var t = await Research(alice, bob, viewer);

        var added = await social.Send(new AddMutedWordCommand(alice, new(" Spoilers ")));
        Assert.True(added.Created);
        Assert.Equal("spoilers", added.Word.Value);
        Assert.Null(added.Word.ExpiresAt);
        // Muting it again changes when it ends.
        var until = DateTimeOffset.UtcNow.AddDays(7);
        var again = await social.Send(new AddMutedWordCommand(alice, new("SPOILERS", until)));
        Assert.False(again.Created);
        Assert.Equal(added.Word.Id, again.Word.Id);
        var listed = Assert.Single(await social.Send(new ListMutedWordsQuery(alice)));
        Assert.Equal(until.ToUnixTimeMilliseconds(), listed.ExpiresAt!.Value.ToUnixTimeMilliseconds());
        Assert.Empty(await social.Send(new ListMutedWordsQuery(bob)));

        // Shape, end, limit and ownership.
        Assert.Equal(400, await Status(() => social.Send(new AddMutedWordCommand(alice, new("#2026")))));
        Assert.Equal(400, await Status(() => social.Send(new AddMutedWordCommand(alice, new("past", DateTimeOffset.UtcNow.AddMinutes(-1))))));
        Assert.Equal(404, await Status(() => social.Send(new RemoveMutedWordCommand(bob, added.Word.Id))));
        for (var i = 1; i < MutedWordRules.MaxWords; i++) await social.Send(new AddMutedWordCommand(alice, new($"word{i}")));
        Assert.Equal(400, await Status(() => social.Send(new AddMutedWordCommand(alice, new("one too many")))));
        await social.Send(new RemoveMutedWordCommand(alice, added.Word.Id));
        Assert.Equal(MutedWordRules.MaxWords - 1, (await social.Send(new ListMutedWordsQuery(alice))).Count);
        Assert.Equal(200, await Status(() => social.Send(new AddMutedWordCommand(alice, new("one more")))));

        // Agents and API keys can't read or change them.
        Assert.Equal(403, await Status(() => social.Send(new ListMutedWordsQuery(t.Agent))));
        Assert.Equal(403, await Status(() => social.Send(new AddMutedWordCommand(t.Agent, new("spoilers")))));
        var (_, delegated) = await IssueKey(alice, await PersonalWorkspace(alice));
        Assert.Equal(403, await Status(() => social.Send(new ListMutedWordsQuery(delegated))));
        // Their key respects the filter without revealing their private list.
        var news = await Post(bob, "Word5 news");
        Assert.Equal(["word5"], (await social.Feed(alice, "discover", null, null, null)).Items.Single(p => p.Id == news.Id).MutedWords);
        Assert.DoesNotContain((await social.Feed(delegated, "discover", null, null, null)).Items, p => p.Id == news.Id);
    }
}
