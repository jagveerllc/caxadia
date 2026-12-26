using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Caxadia.Infrastructure.Persistence;

internal sealed class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        // Pages are newest first by (CreatedAt, Id) for one recipient.
        b.HasIndex(n => new { n.RecipientId, n.CreatedAt, n.Id }).IsDescending(false, true, true);
        // The unread count reads only unread rows, however many a recipient has read.
        b.HasIndex(n => new { n.RecipientId, n.CreatedAt }).HasFilter("\"ReadAt\" IS NULL").HasDatabaseName("IX_Notifications_Unread");
        // The repeat check: what one actor caused one recipient lately.
        b.HasIndex(n => new { n.RecipientId, n.ActorId, n.CreatedAt }).HasDatabaseName("IX_Notifications_Repeats");
        // The group a new like, repost or follow joins: the recipient's groups started lately (their first rows only).
        b.HasIndex(n => new { n.RecipientId, n.Kind, n.PostId, n.CreatedAt }).HasFilter("\"GroupId\" = \"Id\"").HasDatabaseName("IX_Notifications_GroupStarts");
        // Grouped pages: a group's rows, newest first.
        b.HasIndex(n => new { n.RecipientId, n.GroupId, n.CreatedAt }).HasFilter("\"GroupId\" IS NOT NULL").HasDatabaseName("IX_Notifications_Groups");
    }
}

internal sealed class NotificationPreferenceConfiguration : IEntityTypeConfiguration<NotificationPreference>
{
    public void Configure(EntityTypeBuilder<NotificationPreference> b)
    {
        b.HasKey(p => new { p.ProfileId, p.Kind });
        b.Property(p => p.Kind).HasMaxLength(20);
        b.Property(p => p.Audience).HasMaxLength(20);
        // Erasing a profile erases its preferences.
        b.HasOne<Author>().WithMany().HasForeignKey(p => p.ProfileId).OnDelete(DeleteBehavior.Cascade);
    }
}
