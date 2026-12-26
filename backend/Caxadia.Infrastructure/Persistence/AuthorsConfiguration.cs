using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Caxadia.Infrastructure.Persistence;

internal sealed class AuthorConfiguration : IEntityTypeConfiguration<Author>
{
    public void Configure(EntityTypeBuilder<Author> b)
    {
        // No foreign key to the profile with the same id: that comes later when Accounts doesn't answer.
        b.Property(a => a.Kind).HasMaxLength(10);
        b.HasIndex(a => a.Subject).IsUnique();
        b.Property(a => a.Subject).HasMaxLength(500);
    }
}
internal sealed class WorkspaceConfiguration : IEntityTypeConfiguration<Workspace>
{
    public void Configure(EntityTypeBuilder<Workspace> b)
    {
        b.HasIndex(w => w.ProfileId).IsUnique();
        b.Property(w => w.Slug).HasMaxLength(64);
        // Every page and request of a workspace starts with its address. Accounts can give a freed one to another, and
        // tells that later, so two may have the same for a while.
        b.HasIndex(w => w.Slug);
        b.Property(w => w.Plan).HasColumnType("jsonb");
    }
}
internal sealed class DeletedTeamConfiguration : IEntityTypeConfiguration<DeletedTeam>
{
    public void Configure(EntityTypeBuilder<DeletedTeam> b)
    {
        b.HasKey(t => t.ProfileId);
    }
}
internal sealed class MembershipConfiguration : IEntityTypeConfiguration<Membership>
{
    public void Configure(EntityTypeBuilder<Membership> b)
    {
        b.HasKey(m => new { m.WorkspaceId, m.ProfileId });
        b.HasOne<Workspace>().WithMany().HasForeignKey(m => m.WorkspaceId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Author>().WithMany().HasForeignKey(m => m.ProfileId).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class MuteConfiguration : IEntityTypeConfiguration<Mute>
{
    public void Configure(EntityTypeBuilder<Mute> b)
    {
        b.HasKey(m => new { m.SourceId, m.TargetId });
        // No foreign key to the target: somebody who isn't here can be muted too.
        b.HasOne<Author>().WithMany().HasForeignKey(m => m.SourceId).OnDelete(DeleteBehavior.Cascade);
    }
}
internal sealed class SubscriptionConfiguration : IEntityTypeConfiguration<Subscription>
{
    public void Configure(EntityTypeBuilder<Subscription> b)
    {
        b.HasKey(s => new { s.SubscriberId, s.AuthorId });
        b.HasIndex(s => s.AuthorId);
        b.HasOne<Author>().WithMany().HasForeignKey(s => s.SubscriberId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Author>().WithMany().HasForeignKey(s => s.AuthorId).OnDelete(DeleteBehavior.Cascade);
    }
}
