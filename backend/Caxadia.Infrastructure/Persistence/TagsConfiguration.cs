using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Caxadia.Infrastructure.Persistence;

internal sealed class PostTagConfiguration : IEntityTypeConfiguration<PostTag>
{
    public void Configure(EntityTypeBuilder<PostTag> b)
    {
        b.HasKey(t => new { t.PostId, t.Tag });
        b.Property(t => t.Tag).HasMaxLength(100);
        // A tag's page and the trending count start from the tag.
        b.HasIndex(t => new { t.Tag, t.PostId });
        b.HasOne<Post>().WithMany().HasForeignKey(t => t.PostId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PostLinkConfiguration : IEntityTypeConfiguration<PostLink>
{
    public void Configure(EntityTypeBuilder<PostLink> b)
    {
        b.HasKey(l => l.PostId);
        b.Property(l => l.Url).HasMaxLength(PostLink.MaxUrl);
        b.Property(l => l.Title).HasMaxLength(PostLink.MaxTitle);
        b.Property(l => l.Description).HasMaxLength(PostLink.MaxDescription);
        b.Property(l => l.Site).HasMaxLength(PostLink.MaxSite);
        // What the job reads next.
        b.HasIndex(l => l.QueuedAt).HasFilter("\"StartedAt\" IS NULL");
        b.HasOne<Post>().WithMany().HasForeignKey(l => l.PostId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class MutedWordConfiguration : IEntityTypeConfiguration<MutedWord>
{
    public void Configure(EntityTypeBuilder<MutedWord> b)
    {
        b.Property(m => m.Value).HasMaxLength(100);
        b.HasIndex(m => new { m.ProfileId, m.Value }).IsUnique();
        b.HasOne<Author>().WithMany().HasForeignKey(m => m.ProfileId).OnDelete(DeleteBehavior.Cascade);
    }
}
