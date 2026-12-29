using System.Net;
using System.Net.Http.Json;
using Caxadia.Application;
using Caxadia.Application.Spaces;
using Caxadia.Domain;
using Jagveer.Platform.Contracts.Accounts;
using Jagveer.Platform.Runtime.Accounts;
using Microsoft.EntityFrameworkCore;
using static Caxadia.Tests.Media.TestImages;

namespace Caxadia.Tests.Moderation;

// Accounts has the queue of reports and the moderators. Caxadia sends a copy of what the person sees, and hides or shows
// what comes back.
public sealed class ReportTests : Social.SocialTest
{
    private Task<ReportedItem?> Copy(Actor reporter, string kind, string id) =>
        social.Service<IReportableContent>().CopyAsync(kind, id, reporter.Subject!, default);

    [PostgresFact]
    public async Task ThePostIsCopiedAsThePersonSeesIt()
    {
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        var image = await social.Send(new Application.Media.UploadMediaCommand(bob, Png(), "Chart", null));
        var first = await Post(alice, "Where do you buy?");
        var reply = await social.CreatePost(bob, new CreatePost(bob.Require(), "Buy cheap stuff", ReplyToId: first.Id) { MediaIds = [image.Id] }, null);
        var article = await social.CreatePost(bob, new CreatePost(bob.Require(), "A long story", "Cheap stuff", "article"), null);

        var copy = (await Copy(alice, "post", $"{reply.Id}"))!;
        Assert.Equal(("post", reply.Id.ToString(), $"{TestApps.PublicUrl}/posts/{reply.Id}"), (copy.Kind, copy.Id, copy.Url));
        Assert.Equal((null, "Buy cheap stuff", "Where do you buy?"), (copy.Title, copy.Text, copy.Context));
        Assert.Equal(new ReportedAuthor(Sub: "bob"), copy.Author);
        Assert.InRange(Assert.Single(copy.Images).Data.Length, 1, 300 * 1024);

        copy = (await Copy(alice, "post", $"{article.Id}"))!;
        Assert.Equal(("Cheap stuff", $"{TestApps.PublicUrl}/articles/{article.Id}"), (copy.Title, copy.Url));

        // A change of what the public sees is a new version.
        await social.EditPost(bob, reply.Id, new UpdatePost("Buy expensive stuff"));
        Assert.NotEqual((await Copy(alice, "post", $"{reply.Id}"))!.Version, (await Copy(alice, "post", $"{article.Id}"))!.Version);
    }

    [PostgresFact]
    public async Task ATeamsPostNamesTheTeamAsItsAuthor()
    {
        var (owner, member, viewer, outsider) = (await Person("owner"), await Person("member"), await Person("viewer"), await Person("outsider"));
        var t = await Research(owner, member, viewer);
        var teamPost = await Post(member, t.ProfileId, "Team announcement");
        Assert.Equal(new ReportedAuthor(WorkspaceId: t.Workspace.ExternalId), (await Copy(outsider, "post", $"{teamPost.Id}"))!.Author);
    }

    [PostgresFact]
    public async Task OnlyWhatThePersonSeesAndWhatIsPublicCanBeReported()
    {
        var (owner, member, viewer) = (await Person("owner"), await Person("member"), await Person("viewer"));
        var (outsider, blocker) = (await Person("outsider"), await Person("blocker"));
        var t = await Research(owner, member, viewer);
        var teamOnly = await Post(member, t.ProfileId, "Team-only plans", "team");
        var draft = await social.CreatePost(owner, new CreatePost(owner.Require(), "Draft body", "Draft", "article", Status: "draft"), null);
        var blocked = await Post(blocker, "Blocking outsider");
        await social.Relate(blocker, outsider.Require(), "block", true);

        foreach (var (reporter, kind, id) in new[]
        {
            (outsider, "post", $"{teamOnly.Id}"), (member, "post", $"{teamOnly.Id}"), (outsider, "post", $"{draft.Id}"), (owner, "post", $"{draft.Id}"),
            (outsider, "post", $"{blocked.Id}"), (outsider, "profile", blocker.Require()), (outsider, "post", $"{Guid.NewGuid()}"), (outsider, "story", $"{blocked.Id}"),
        })
            Assert.Null(await Copy(reporter, kind, id));
        Assert.Null(await social.Service<IReportableContent>().CopyAsync("post", "not-an-id", "outsider", default));
    }

    [PostgresFact]
    public async Task AnInviteIsNotReportAccessAndASpaceModeratorCannotOverrideAPlatformHold()
    {
        var (owner, member, stranger) = (await Person("owner"), await Person("member"), await Person("stranger"));
        var space = await social.Send(new CreateSpaceCommand(owner,
            new CreateSpace("garden", "Garden", "Seeds", "Be kind", SpaceAccess.Invite, false, null)));
        var invite = new Uri(space.InviteUrl!).Fragment["#invite=".Length..];
        Assert.Null(await Copy(stranger, "space", invite));
        Assert.Null(await Copy(stranger, "space", space.Id.ToString()));
        await social.Send(new JoinSpaceCommand(member, "garden", invite));
        await social.Send(new SetSpaceMemberCommand(owner, "garden", member.Require(), SpaceRoles.Moderator));
        var copy = await Copy(member, "space", space.Id.ToString());
        Assert.NotNull(copy);
        Assert.DoesNotContain(invite, copy.Url);
        Assert.DoesNotContain(invite, copy.Text);
        var content = social.Service<IReportableContent>();
        foreach (var hidden in new[] { true, true, false })
        {
            await content.SetHiddenAsync(new ReportDecision(1, "space", space.Id.ToString(), null, hidden, DateTimeOffset.UtcNow), default);
            await db.SaveChangesAsync();
            db.ChangeTracker.Clear();
            Assert.Equal(hidden, await Copy(member, "space", space.Id.ToString()) == null);
            Assert.Null(await Copy(stranger, "space", space.Id.ToString()));
        }
    }

    [PostgresFact]
    public async Task AReportReachesAccountsAndADecisionHidesAndShows()
    {
        var clock = new TestClock();
        using var app = new TestApps.Oidc(connection, accounts, "public")
        {
            ConfigureServices = services => Microsoft.Extensions.DependencyInjection.Extensions.ServiceCollectionDescriptorExtensions
                .Replace(services, Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Singleton<TimeProvider>(clock)),
        };
        var (alice, bob) = (await Person("alice"), await Person("bob"));
        var post = await Post(bob, "Buy cheap stuff");
        using var reporter = app.Client("alice");
        using var author = app.Client("bob");
        using var anonymous = app.Client();
        object body = new { kind = "post", id = post.Id, category = "spam", reason = "Third time today." };

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/api/reports", body)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await reporter.PostAsJsonAsync("/api/reports", new { kind = "post", id = Guid.NewGuid(), category = "spam" })).StatusCode);
        Assert.Empty(accounts.Reports);
        Assert.Equal(HttpStatusCode.NoContent, (await reporter.PostAsJsonAsync("/api/reports", body)).StatusCode);
        var report = Assert.Single(accounts.Reports);
        Assert.Equal(("alice", "spam", "Third time today."), (report.GetProperty("reporter").GetString(), report.GetProperty("category").GetString(), report.GetProperty("reason").GetString()));
        Assert.Equal("Buy cheap stuff", report.GetProperty("item").GetProperty("text").GetString());

        Assert.Equal(HttpStatusCode.NoContent, (await reporter.PostAsJsonAsync("/api/reports", new { kind = "profile", id = bob.Require(), category = "impersonation" })).StatusCode);
        Assert.Equal($"{TestApps.PublicUrl}/u/bob", accounts.Reports[1].GetProperty("item").GetProperty("url").GetString());

        accounts.Decide("post", post.Id.ToString(), hidden: true);
        await app.Services.RunAccountsJobs();
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/api/posts/{post.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await author.GetAsync($"/api/posts/{post.Id}")).StatusCode);

        accounts.Decide("post", post.Id.ToString(), hidden: false);
        accounts.Describe(bob.Require(), card => card with { Hidden = true });
        accounts.Decide("post", Guid.NewGuid().ToString(), hidden: true);   // Something that is gone
        await app.Services.RunAccountsJobs();
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/api/profiles/bob")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await author.PostAsJsonAsync("/api/posts", new { authorId = bob.Require(), body = "Still here?" })).StatusCode);

        accounts.Describe(bob.Require(), card => card with { Hidden = false });
        await app.Services.RunAccountsJobs();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync($"/api/posts/{post.Id}")).StatusCode);
    }
}
