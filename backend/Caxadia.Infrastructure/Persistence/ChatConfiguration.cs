using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Caxadia.Infrastructure.Persistence;

internal sealed class ChatActionConfiguration : IEntityTypeConfiguration<ChatAction>
{
    public void Configure(EntityTypeBuilder<ChatAction> b)
    {
        b.HasIndex(a => a.ExpiresAt);
        b.HasIndex(a => a.MessageId);
        b.Property(a => a.Name).HasMaxLength(100);
    }
}

internal sealed class ChatConversationConfiguration : IEntityTypeConfiguration<ChatConversation>
{
    public void Configure(EntityTypeBuilder<ChatConversation> b)
    {
        // A person's list in one workspace, most recently used first.
        b.HasIndex(c => new { c.ProfileId, c.WorkspaceId, c.UpdatedAt, c.Id });
        b.HasIndex(c => c.WorkspaceId);
        b.Property(c => c.Title).HasMaxLength(ChatConversation.MaxTitleLength * 2);
    }
}

internal sealed class ChatConversationMessageConfiguration : IEntityTypeConfiguration<ChatConversationMessage>
{
    public void Configure(EntityTypeBuilder<ChatConversationMessage> b)
    {
        b.HasIndex(m => new { m.ConversationId, m.Sequence }).IsUnique();
        b.HasOne<ChatConversation>().WithMany().HasForeignKey(m => m.ConversationId).OnDelete(DeleteBehavior.Cascade);
        b.Property(m => m.Role).HasMaxLength(16);
        b.Property(m => m.Model).HasMaxLength(200);
    }
}
