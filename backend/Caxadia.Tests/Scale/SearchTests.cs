using Caxadia.Application;
using Caxadia.Application.Posts;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Scale;

// Search: posts by full-text search, profiles by trigram-indexed substring, and every result still
// filtered through ContentAccess for each kind of viewer.
public sealed class SearchTests : Social.SocialTest
{
    private async Task<string[]> Bodies(Actor actor, string query) =>
        (await social.Feed(actor, null, query, null, null, 50)).Items.Select(p => p.Body).Order(StringComparer.Ordinal).ToArray();

    [PostgresFact]
    public async Task PostSearchMatchesWordsAndPrefixesOfTheLastWord()
    {
        var alice = await Person("alice");
        await Post(alice, "The Zebra crossing at dawn");
        await Post(alice, "Team-only plans for O'Neil's birthday");
        await Post(alice, "A quick brown fox");
        await social.CreatePost(alice, new CreatePost(alice.Require(), "The body says nothing", "Quarterly zebrafish report", "article"), null);
        // Whole words, any case, the last word as a prefix, the title too.
        Assert.Equal(["The Zebra crossing at dawn", "The body says nothing"], await Bodies(alice, "ZEB"));
        Assert.Equal(["The Zebra crossing at dawn", "The body says nothing"], await Bodies(alice, "zebra"));
        Assert.Equal(["The Zebra crossing at dawn"], await Bodies(alice, "zebra da"));
        Assert.Equal(["The body says nothing"], await Bodies(alice, "quarterly zebrafish"));
        // Every word must match; a word in the middle must match whole (search is by word, no longer by substring).
        Assert.Empty(await Bodies(alice, "zebra fox"));
        Assert.Empty(await Bodies(alice, "ebra"));
        Assert.Empty(await Bodies(alice, "zeb crossing"));
        // Web-search syntax: phrases, or, exclusion; hyphenated words and apostrophes.
        Assert.Equal(["The Zebra crossing at dawn"], await Bodies(alice, "\"zebra crossing\""));
        Assert.Equal(["A quick brown fox", "The Zebra crossing at dawn"], await Bodies(alice, "fox or crossing"));
        Assert.Equal(["The body says nothing"], await Bodies(alice, "report -crossing"));
        Assert.Empty(await Bodies(alice, "dawn -zebra"));
        Assert.Equal(["Team-only plans for O'Neil's birthday"], await Bodies(alice, "team-only o'neil"));
        // Other forms of a word, in phrases and exclusions too, and words that say nothing need not be there.
        Assert.Equal(["The Zebra crossing at dawn"], await Bodies(alice, "zebras crossed"));
        Assert.Equal(["The Zebra crossing at dawn"], await Bodies(alice, "\"the zebras crossed\""));
        Assert.Equal(["The body says nothing"], await Bodies(alice, "reports -crossed"));
        Assert.Equal(["A quick brown fox"], await Bodies(alice, "the foxes"));
        Assert.Empty(await Bodies(alice, "zebras foxes"));
        // Nothing to search for finds nothing, without an error.
        Assert.Empty(await Bodies(alice, "!!! ---"));
        Assert.Empty(await Bodies(alice, "\""));
    }

    [PostgresFact]
    public async Task PostSearchShowsOnlyWhatTheViewerCanRead()
    {
        var (alice, bob, vera, carol, mallory, sam) = (await Person("alice"), await Person("bob"), await Person("vera"), await Person("carol"), await Person("mallory"), await Person("sam"));
        var team = await Research(alice, bob, vera);
        await Post(alice, "walrus for everyone");
        await Post(alice, team.ProfileId, "walrus for the team", audience: "team");
        await social.CreatePost(alice, new CreatePost(alice.Require(), "walrus draft", "Walrus", "article", Status: "draft"), null);
        var hidden = await Post(carol, "walrus hidden");
        await Hide(hidden.Id);
        var deleted = await Post(carol, "walrus deleted");
        await social.Send(new DeletePostCommand(carol, deleted.Id));
        await Post(mallory, "walrus from mallory");
        await social.Relate(mallory, carol.Require(), "block", true);
        await Post(sam, "walrus from sam");
        await Suspend(sam.Require());
        db.ChangeTracker.Clear();

        string[] everyone = ["walrus for everyone", "walrus from mallory"];
        Assert.Equal(["walrus for everyone", "walrus for the team", "walrus from mallory"], await Bodies(alice, "walrus"));
        Assert.Equal(["walrus for everyone", "walrus for the team", "walrus from mallory"], await Bodies(vera, "walrus"));
        Assert.Equal(["walrus for everyone", "walrus for the team", "walrus from mallory"], await Bodies(team.Agent, "walr"));
        // An outsider, a blocked person (either way), anonymous: no team-only post, draft, hidden, deleted or suspended one.
        Assert.Equal(["walrus for everyone"], await Bodies(carol, "walrus"));
        Assert.Equal(["walrus for everyone", "walrus from mallory"], await Bodies(Actor.Anonymous, "walrus"));
        Assert.Equal(["walrus for everyone", "walrus from mallory"], await Bodies(mallory, "walrus"));
        // The suspended author still finds their own posts (read-only), and nobody else does.
        Assert.Equal(["walrus for everyone", "walrus from mallory", "walrus from sam"], await Bodies(sam, "walrus"));
        // A team member who leaves stops finding the team's posts at once.
        await social.Leave(team.Workspace, vera);
        Assert.Equal(everyone, await Bodies(vera, "walrus"));
        // Search composes with the other filters: kind, author, following.
        Assert.Empty((await social.Feed(alice, null, "walrus", null, null, 50, "article")).Items);
        Assert.Equal(["walrus from mallory"], (await social.Feed(alice, null, "walrus", mallory.Require(), null)).Items.Select(p => p.Body));
    }

    [PostgresFact]
    public async Task ProfileSearchMatchesPartsOfHandlesAndNamesOfVisibleProfilesOnly()
    {
        var alice = await Person("alice");
        var bob = await Person("bob-smith");
        var carol = await Person("bobxsmith");
        var mallory = await Person("mallory");
        var sam = await Person("samsmith");
        await Describe(mallory.Require(), card => card with { Name = "Agent Smith" });
        await Suspend(sam.Require());
        string[] Handles(ProfileDto[] profiles) => profiles.Select(p => p.Handle!).ToArray();
        // Any part of a handle or (case-insensitively) of a display name.
        Assert.Equal(["bob-smith", "bobxsmith", "mallory"], Handles(await social.Profiles(alice, "smith")));
        Assert.Equal(["mallory"], Handles(await social.Profiles(alice, "AGENT sm")));
        Assert.Equal(["alice"], Handles(await social.Profiles(alice, "lic")));
        // With its @ too, and the closest handle first.
        Assert.Equal(["mallory"], Handles(await social.Profiles(alice, "@mallory")));
        Assert.Equal(["samsmith", "bob-smith", "bobxsmith"], Handles(await social.Profiles(sam, "s")).Take(3));
        // LIKE's wildcards are plain characters.
        Assert.Empty(await social.Profiles(alice, "b_s"));
        Assert.Empty(await social.Profiles(alice, "%"));
        Assert.Empty(await social.Profiles(alice, "\\"));
        // Blocked either way, or suspended: not found.
        await social.Relate(mallory, alice.Require(), "block", true);
        Assert.Equal(["bob-smith", "bobxsmith"], Handles(await social.Profiles(alice, "smith")));
        Assert.Equal(["bob-smith", "bobxsmith", "mallory"], Handles(await social.Profiles(Actor.Anonymous, "smith")));
        Assert.DoesNotContain("samsmith", Handles(await social.Profiles(carol, "smith")));
        Assert.Contains("samsmith", Handles(await social.Profiles(sam, "smith")));
    }
}
