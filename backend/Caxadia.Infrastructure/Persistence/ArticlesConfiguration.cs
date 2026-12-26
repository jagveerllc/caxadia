using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Caxadia.Infrastructure.Persistence;

internal sealed class ArticleRevisionConfiguration : IEntityTypeConfiguration<ArticleRevision>
{
    public void Configure(EntityTypeBuilder<ArticleRevision> b)
    {
        b.HasOne<Post>().WithMany(p => p.Revisions).HasForeignKey(r => r.PostId).OnDelete(DeleteBehavior.Cascade);
        // Two saves racing for the same number: one fails (409) instead of both claiming it.
        b.HasIndex(r => new { r.PostId, r.Number }).IsUnique();
    }
}

// The article columns of Post (the rest of Post is configured in PostsConfiguration).
internal sealed class ArticlePostConfiguration : IEntityTypeConfiguration<Post>
{
    public void Configure(EntityTypeBuilder<Post> b)
    {
        b.Property(p => p.Slug).HasMaxLength(80);
        // A reader URL names exactly one article, even when two first publishes race.
        b.HasIndex(p => new { p.AuthorId, p.Slug }).IsUnique().HasFilter("\"Slug\" IS NOT NULL");
        // Declared so EF keeps it: the slug index is filtered, so it can't serve author lookups of other posts.
        b.HasIndex(p => p.AuthorId);
        // The scheduled publishing job reads the due drafts, oldest first; only scheduled rows are indexed.
        b.HasIndex(p => p.PublishAt).HasFilter("\"PublishAt\" IS NOT NULL");
        b.Property(p => p.ScheduleProblem).HasMaxLength(500);
    }
}
