using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Caxadia.Infrastructure.Persistence;

internal sealed class ExportConfiguration : IEntityTypeConfiguration<Export>
{
    public void Configure(EntityTypeBuilder<Export> b)
    {
        // The requester's and the team's exports go with the account or team purge, which deletes them explicitly
        // (and their stored files) before the profile or workspace.
        b.HasOne<Author>().WithMany().HasForeignKey(e => e.RequestedById).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Workspace>().WithMany().HasForeignKey(e => e.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        b.Property(e => e.Kind).HasMaxLength(16);
        b.Property(e => e.State).HasMaxLength(16);
        b.Property(e => e.StorageKey).HasMaxLength(200);
        // One pending export per person, even when two requests race.
        b.HasIndex(e => e.RequestedById).IsUnique().HasFilter("\"State\" = 'pending'").HasDatabaseName("IX_Exports_RequestedById_Pending");
        b.HasIndex(e => new { e.RequestedById, e.CreatedAt });
        // The export job's queue and the expiry sweep.
        b.HasIndex(e => new { e.State, e.CreatedAt });
        b.HasIndex(e => e.WorkspaceId);
    }
}

internal sealed class ExportBlobConfiguration : IEntityTypeConfiguration<ExportBlob>
{
    public void Configure(EntityTypeBuilder<ExportBlob> b)
    {
        b.HasKey(x => new { x.ExportId, x.Part });
        b.HasOne<Export>().WithMany().HasForeignKey(x => x.ExportId).OnDelete(DeleteBehavior.Cascade);
    }
}
