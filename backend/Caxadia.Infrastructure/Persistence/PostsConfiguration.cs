using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Caxadia.Infrastructure.Persistence;

internal sealed class PostConfiguration : IEntityTypeConfiguration<Post>
{
    public void Configure(EntityTypeBuilder<Post> b)
    {
        b.HasOne<Author>().WithMany().HasForeignKey(p => p.AuthorId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Workspace>().WithMany().HasForeignKey(p => p.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Space>().WithMany().HasForeignKey(p => p.SpaceId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(p => p.WorkspaceId);   // Beside IX_Posts_TeamConversations, which holds only some of a workspace's posts
        b.HasIndex(p => new { p.CreatedAt, p.Id });
        b.HasIndex(p => new { p.ActorId, p.IdempotencyKey }).IsUnique();
        b.Property(p => p.IdempotencyKey).HasMaxLength(36);
        // Feeds order by publication time; quote counts look quotes up by the quoted post.
        b.HasIndex(p => new { p.PublishedAt, p.Id }).IsDescending(true, true);
        b.HasIndex(p => p.QuoteOfId);
    }
}
internal sealed class PostReadsConfiguration : IEntityTypeConfiguration<PostReads>
{
    public void Configure(EntityTypeBuilder<PostReads> b)
    {
        b.HasKey(r => r.PostId);
        b.HasOne<Post>().WithOne().HasForeignKey<PostReads>(r => r.PostId).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class DraftCommentConfiguration : IEntityTypeConfiguration<DraftComment>
{
    public void Configure(EntityTypeBuilder<DraftComment> b)
    {
        b.HasIndex(c => new { c.PostId, c.CreatedAt });
        b.HasOne<Post>().WithMany().HasForeignKey(c => c.PostId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Author>().WithMany().HasForeignKey(c => c.AuthorId).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class ReactionConfiguration : IEntityTypeConfiguration<Reaction>
{
    public void Configure(EntityTypeBuilder<Reaction> b)
    {
        b.HasKey(r => new { r.ProfileId, r.PostId, r.Kind });
        b.HasOne<Post>().WithMany().HasForeignKey(r => r.PostId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Author>().WithMany().HasForeignKey(r => r.ProfileId).OnDelete(DeleteBehavior.Cascade);
        // Rows that predate the column take the migration's time.
        b.Property(r => r.CreatedAt).HasDefaultValueSql("now()");
    }
}
