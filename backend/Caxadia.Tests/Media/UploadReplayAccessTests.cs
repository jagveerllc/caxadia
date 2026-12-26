using Caxadia.Application;
using Caxadia.Application.Media;
using Caxadia.Domain;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Media;

// An idempotent upload replay answers with the image as it is now, so it must be
// readable now.
public sealed class UploadReplayAccessTests : PostgresTest
{
    [PostgresFact]
    public async Task ReplayAfterLeavingTheTeamDoesNotRevealTheImage()
    {
        var alice = await Human("alice"); var bob = await Human("bob");
        var team = await social.CreateWorkspace(alice, new("Research", "research"));
        await social.Join(team, bob, "Member");
        var key = Guid.NewGuid().ToString();
        var bytes = Png();
        var upload = await social.Send(new UploadMediaCommand(bob, bytes, "chart", key));
        var post = await social.CreatePost(bob, new(team.ExternalId, "Q3 numbers", Audience: "team") { MediaIds = [upload.Id] }, null);

        // While Bob can read the post, a replay answers as before.
        Assert.Equal(upload.Id, (await social.Send(new UploadMediaCommand(bob, bytes, "chart", key))).Id);

        await social.Leave(team, bob);
        await social.Send(new UpdateMediaCommand(alice, upload.Id, "Confidential: written after Bob left"));
        var refused = await Assert.ThrowsAsync<RuleException>(() => social.Send(new UploadMediaCommand(bob, bytes, "chart", key)));
        Assert.Equal(404, refused.Status);
    }

    [PostgresFact]
    public async Task ReplayOfAnImageOnADeletedPostIsNotFound()
    {
        var alice = await Human("alice");
        var key = Guid.NewGuid().ToString();
        var bytes = Png();
        var upload = await social.Send(new UploadMediaCommand(alice, bytes, "chart", key));
        var post = await social.CreatePost(alice, new(alice.Require(), "Soon gone") { MediaIds = [upload.Id] }, null);
        await social.Send(new Caxadia.Application.Posts.DeletePostCommand(alice, post.Id));
        var refused = await Assert.ThrowsAsync<RuleException>(() => social.Send(new UploadMediaCommand(alice, bytes, "chart", key)));
        Assert.Equal(404, refused.Status);
    }
}
