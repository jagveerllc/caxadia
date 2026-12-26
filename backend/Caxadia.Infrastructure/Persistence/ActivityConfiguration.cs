using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Caxadia.Infrastructure.Persistence;

// The audit log, read as a team's activity (A1): newest first per workspace, optionally for one actor.
internal sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> b)
    {
        b.Property(a => a.CredentialKind).HasMaxLength(16);
        b.HasIndex(a => new { a.WorkspaceId, a.CreatedAt, a.Id });
        b.HasIndex(a => new { a.WorkspaceId, a.ActorId, a.CreatedAt });
    }
}
