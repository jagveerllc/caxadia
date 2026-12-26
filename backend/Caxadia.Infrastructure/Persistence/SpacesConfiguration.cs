using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Caxadia.Infrastructure.Persistence;

internal sealed class SpaceConfiguration : IEntityTypeConfiguration<Space>
{
    public void Configure(EntityTypeBuilder<Space> b)
    {
        b.HasIndex(s => s.Slug).IsUnique();
        b.Property(s => s.Access).HasMaxLength(20);
        // Whoever erases a workspace first gives its Spaces to somebody else, or erases them.
        b.HasOne<Workspace>().WithMany().HasForeignKey(s => s.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SpaceMemberConfiguration : IEntityTypeConfiguration<SpaceMember>
{
    public void Configure(EntityTypeBuilder<SpaceMember> b)
    {
        b.HasKey(m => new { m.SpaceId, m.AuthorId });
        b.HasIndex(m => m.AuthorId);
        // A Space's members page: one role, the newest first.
        b.HasIndex(m => new { m.SpaceId, m.Role, m.CreatedAt, m.AuthorId }).IsDescending(false, false, true, true);
        b.Property(m => m.Role).HasMaxLength(20);
        b.HasOne<Space>().WithMany().HasForeignKey(m => m.SpaceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Author>().WithMany().HasForeignKey(m => m.AuthorId).OnDelete(DeleteBehavior.Cascade);
    }
}
