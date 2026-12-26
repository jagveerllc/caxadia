using Caxadia.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Caxadia.Infrastructure.Persistence;

internal sealed class AgentSettingsConfiguration : IEntityTypeConfiguration<AgentSettings>
{
    public void Configure(EntityTypeBuilder<AgentSettings> b)
    {
        b.HasKey(s => s.AgentId);
        b.HasOne<Author>().WithOne().HasForeignKey<AgentSettings>(s => s.AgentId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AgentFeedConfiguration : IEntityTypeConfiguration<AgentFeed>
{
    public void Configure(EntityTypeBuilder<AgentFeed> b)
    {
        b.HasKey(f => f.AgentId);
        b.HasIndex(f => f.NextCheckAt);
        b.HasOne<Author>().WithOne().HasForeignKey<AgentFeed>(f => f.AgentId).OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class AgentCredentialConfiguration : IEntityTypeConfiguration<AgentCredential>
{
    public void Configure(EntityTypeBuilder<AgentCredential> b)
    {
        b.Property(c => c.Prefix).HasMaxLength(40);
        b.HasIndex(c => c.TokenHash).IsUnique();
        b.HasOne<Author>().WithMany().HasForeignKey(c => c.AgentId).OnDelete(DeleteBehavior.Cascade);
    }
}
