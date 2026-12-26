using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;

namespace Caxadia.Tests.Social;

public sealed class KnownAuthorsTests : SocialTest
{
    [PostgresFact]
    public async Task WhatIsPublicIsShownBeforeItsAuthorSignsInAgain()
    {
        var team = await Research(await Person("alice"), await Person("bob"), await Person("carol"));
        await Post(team.Agent, team.AgentProfile.Id, "By the agent");
        await Post(team.Owner, "By a person");
        var reader = await Person("dora", onlyReads: true);
        // A database from before the app kept these copies, or one that lost them.
        await db.Set<Profile>().Where(p => p.Id != reader.Require()).ExecuteDeleteAsync();
        Assert.Empty((await social.Feed(reader, null, null, null, null)).Items);

        await social.Hear();

        Assert.Equal(["By a person", "By the agent"], (await social.Feed(reader, null, null, null, null)).Items.Select(p => p.Body).Order());
    }
}
