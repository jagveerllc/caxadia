using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Caxadia.Infrastructure.Persistence;

internal sealed class MediaObjectConfiguration : IEntityTypeConfiguration<MediaObject>
{
    public void Configure(EntityTypeBuilder<MediaObject> b)
    {
        // Posts and profiles are never hard-deleted yet; whoever purges them removes their media first, through the
        // cleanup path, so stored objects aren't orphaned.
        b.HasOne<Author>().WithMany().HasForeignKey(m => m.UploaderId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Post>().WithMany().HasForeignKey(m => m.PostId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Workspace>().WithMany().HasForeignKey(m => m.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
        // A workspace's image storage is summed from this index alone.
        b.HasIndex(m => m.WorkspaceId).IncludeProperties(m => m.ByteLength);
        b.HasIndex(m => new { m.PostId, m.Position });
        b.HasIndex(m => new { m.UploaderId, m.IdempotencyKey }).IsUnique();
        // The cleanup job's two sweeps: unattached uploads by age, and deleted media.
        b.HasIndex(m => m.CreatedAt).HasFilter("\"PostId\" IS NULL");
        b.HasIndex(m => m.DeletedAt).HasFilter("\"DeletedAt\" IS NOT NULL");
        b.Property(m => m.ContentType).HasMaxLength(40);
        b.Property(m => m.StorageKey).HasMaxLength(200);
        b.Property(m => m.IdempotencyKey).HasMaxLength(36);
        b.Property(m => m.RequestHash).HasMaxLength(64);
    }
}

internal sealed class MediaBlobConfiguration : IEntityTypeConfiguration<MediaBlob>
{
    public void Configure(EntityTypeBuilder<MediaBlob> b)
    {
        b.HasKey(x => x.MediaId);
        b.HasOne<MediaObject>().WithOne().HasForeignKey<MediaBlob>(x => x.MediaId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class PendingMediaDeletionConfiguration : IEntityTypeConfiguration<PendingMediaDeletion>
{
    public void Configure(EntityTypeBuilder<PendingMediaDeletion> b)
    {
        b.HasKey(x => x.StorageKey);
        b.Property(x => x.StorageKey).HasMaxLength(200);
        b.HasIndex(x => x.QueuedAt);
    }
}
