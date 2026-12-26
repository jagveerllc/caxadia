using Caxadia.Domain;
using Jagveer.Platform.Runtime.Profiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Caxadia.Infrastructure.Persistence;

// Indexes for the read paths; each is justified by an EXPLAIN in docs/performance.md. The posts'
// full-text column and its GIN index, and the trigram index on a profile's lower(Name), are outside the model: the migration
// creates them in SQL, because EF would load a mapped tsvector with every post and can't express an expression index.
internal sealed class PostScaleConfiguration : IEntityTypeConfiguration<Post>
{
    // ContentAccess.VisiblePosts's own row predicate, so a partial index on it serves every feed.
    private const string Readable = "\"Status\" = 'published' AND \"HiddenAt\" IS NULL AND \"DeletedAt\" IS NULL";

    public void Configure(EntityTypeBuilder<Post> b)
    {
        // Discover and every list of published posts, newest first. Drafts (no PublishedAt, so first in descending order),
        // hidden and deleted posts aren't in it, so a page reads its rows and no others.
        b.HasIndex(p => new { p.PublishedAt, p.Id }, "IX_Posts_Feed").IsDescending(true, true).HasFilter(Readable);
        // A thread's replies in order, and a page's reply counts (grouped by ReplyToId).
        b.HasIndex(p => new { p.ReplyToId, p.CreatedAt, p.Id }, "IX_Posts_Replies").HasFilter("\"ReplyToId\" IS NOT NULL");
        // An author's feed, and the Following feed's authored entries (the first posts of threads), newest first.
        b.HasIndex(p => new { p.AuthorId, p.PublishedAt, p.Id }, "IX_Posts_AuthorFeed").IsDescending(false, true, true).IncludeProperties(p => p.ThreadPosition).HasFilter(Readable);
        // The posts after the first of a thread, in order: a small part of the table.
        b.HasIndex(p => new { p.ThreadRootId, p.ThreadPosition }, "IX_Posts_Threads").HasFilter("\"ThreadPosition\" > 0");
        // A team's own conversations, newest first: the team page's list, and their first posts in its members' Following feeds.
        b.HasIndex(p => new { p.WorkspaceId, p.PublishedAt, p.Id }, "IX_Posts_TeamConversations").IsDescending(false, true, true)
            .HasFilter($"\"Audience\" = 'team' AND \"ReplyToId\" IS NULL AND {Readable}");
        // A Space's posts, newest first: its own page, and the first posts in its members' Following feeds.
        b.HasIndex(p => new { p.SpaceId, p.PublishedAt, p.Id }, "IX_Posts_Spaces").IsDescending(false, true, true).HasFilter("\"SpaceId\" IS NOT NULL");
        // Drafts (GET /api/drafts), latest first: a small part of the table.
        b.HasIndex(p => p.UpdatedAt, "IX_Posts_Drafts").IsDescending().HasFilter("\"Status\" = 'draft' AND \"HiddenAt\" IS NULL AND \"DeletedAt\" IS NULL");
        // What a team's agents wrote and a person has to publish, oldest first: a small part of the table too.
        b.HasIndex(p => new { p.WorkspaceId, p.CreatedAt }, "IX_Posts_Waiting").HasFilter("\"Status\" = 'waiting' AND \"DeletedAt\" IS NULL");
        // How many an agent wrote in the last day.
        b.HasIndex(p => new { p.ActorId, p.CreatedAt });
        // Whether an agent wrote anything public, asked for everyone in a list of people.
        b.HasIndex(p => p.AgentId).HasFilter("\"AgentId\" IS NOT NULL");
    }
}

internal sealed class ReactionScaleConfiguration : IEntityTypeConfiguration<Reaction>
{
    public void Configure(EntityTypeBuilder<Reaction> b)
    {
        // The Following feed's repost entries, the reposts of the followed profiles with their time, read from the
        // index alone (the primary key starts with ProfileId too, but would read each row for its kind and time).
        b.HasIndex(r => new { r.ProfileId, r.CreatedAt, r.PostId }, "IX_Reactions_Reposts").HasFilter("\"Kind\" = 'repost'");
        // A page's likes, reposts, votes and who is coming, counted without the reactions of suspended profiles, from the index alone (it replaces the
        // foreign key's index on PostId, which made every counted reaction a read of its row).
        b.HasIndex(r => new { r.PostId, r.Kind, r.ProfileId }).IncludeProperties(r => r.Choice);
    }
}

internal sealed class ProfileScaleConfiguration : IEntityTypeConfiguration<Profile>
{
    public void Configure(EntityTypeBuilder<Profile> b)
    {
        // ContentAccess.Suspended: the few that a moderator hid, and the agents of a hidden team.
        b.HasIndex(p => p.Id, "IX_Profiles_Hidden").HasFilter("\"Hidden\"");
        b.HasIndex(p => p.TeamId).HasFilter("\"TeamId\" IS NOT NULL");
        // Profile search: handles containing the query (LIKE '%q%'), through pg_trgm.
        b.HasIndex(p => p.Handle, "IX_Profiles_Handle_Trigram").HasMethod("gin").HasOperators("gin_trgm_ops");
    }
}
