using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Ai;
using Modulix.Core.Platform;

namespace Modulix.Infrastructure.Persistence.Configurations;

internal sealed class AiUsageConfiguration : IEntityTypeConfiguration<AiUsage>
{
    public void Configure(EntityTypeBuilder<AiUsage> builder)
    {
        builder.ToTable("AiUsage", DatabaseSchemas.Core);
        builder.HasKey(u => u.Id);
        builder.Property(u => u.Id).ValueGeneratedNever();
        builder.Property(u => u.TenantId).IsRequired();
        builder.Property(u => u.MembershipId).IsRequired();
        builder.Property(u => u.Purpose).HasMaxLength(AiUsage.PurposeMaxLength).IsRequired();
        builder.Property(u => u.Model).HasMaxLength(AiUsage.ModelMaxLength).IsRequired();

        builder.HasOne<Membership>()
            .WithMany()
            .HasForeignKey(u => new { u.TenantId, u.MembershipId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(u => new { u.TenantId, u.CreatedAt });
    }
}
