using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class QuickCampaignConfiguration : IEntityTypeConfiguration<QuickCampaign>
{
    public void Configure(EntityTypeBuilder<QuickCampaign> builder)
    {
        CrmTables.ConfigureCommon(builder, "QuickCampaigns");
        builder.Property(c => c.Name).HasMaxLength(QuickCampaign.NameMaxLength).IsRequired();
        builder.Property(c => c.ActivityType).HasMaxLength(20).IsRequired();
        builder.Property(c => c.OwnerMode).HasMaxLength(20).IsRequired();
        builder.Property(c => c.Subject).HasMaxLength(QuickCampaign.SubjectMaxLength).IsRequired();
        builder.Property(c => c.Body).HasMaxLength(QuickCampaign.BodyMaxLength);
        builder.Property(c => c.TargetType).HasMaxLength(20).IsRequired();
        builder.Property(c => c.Status).HasMaxLength(20).IsRequired();
        builder.HasIndex(c => new { c.TenantId, c.CreatedAt }).HasDatabaseName("IX_QuickCampaigns_CreatedAt");
        builder.ToTable(t => t.HasCheckConstraint(
            "CK_QuickCampaigns_Counts",
            "[TotalCount] >= 0 AND [CreatedCount] >= 0 AND [SkippedCount] >= 0 AND [FailedCount] >= 0 AND [CreatedCount] + [SkippedCount] + [FailedCount] = [TotalCount]"));
    }
}

internal sealed class QuickCampaignTargetConfiguration : IEntityTypeConfiguration<QuickCampaignTarget>
{
    public void Configure(EntityTypeBuilder<QuickCampaignTarget> builder)
    {
        CrmTables.ConfigureCommon(builder, "QuickCampaignTargets");
        builder.Property(t => t.TargetType).HasMaxLength(20).IsRequired();
        builder.Property(t => t.TargetName).HasMaxLength(QuickCampaignTarget.TargetNameMaxLength).IsRequired();
        builder.Property(t => t.Status).HasMaxLength(20).IsRequired();
        builder.Property(t => t.Reason).HasMaxLength(QuickCampaignTarget.ReasonMaxLength);
        builder.HasIndex(t => new { t.TenantId, t.QuickCampaignId, t.TargetType, t.TargetId }).IsUnique().HasDatabaseName("UX_QuickCampaignTargets_Target");

        builder.HasOne<QuickCampaign>()
            .WithMany()
            .HasForeignKey(t => new { t.TenantId, t.QuickCampaignId })
            .HasPrincipalKey(c => new { c.TenantId, c.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
