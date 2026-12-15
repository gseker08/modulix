using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class DuplicateRuleConfiguration : IEntityTypeConfiguration<DuplicateRule>
{
    public void Configure(EntityTypeBuilder<DuplicateRule> builder)
    {
        CrmTables.ConfigureCommon(builder, "DuplicateRules");
        builder.Property(r => r.Name).HasMaxLength(DuplicateRule.NameMaxLength).IsRequired();
        builder.Property(r => r.EntityType).HasMaxLength(DuplicateRule.EntityTypeMaxLength).IsUnicode(false).IsRequired();
        builder.Property(r => r.Status).HasMaxLength(DuplicateRule.StatusMaxLength).IsUnicode(false).IsRequired();
        builder.HasIndex(r => new { r.TenantId, r.EntityType, r.Status });
        // Ad tür başına benzersizdir (uygulama denetiminin yarış durumuna karşı veritabanı güvencesi).
        builder.HasIndex(r => new { r.TenantId, r.EntityType, r.Name }).IsUnique();
    }
}

internal sealed class DuplicateRuleConditionConfiguration : IEntityTypeConfiguration<DuplicateRuleCondition>
{
    public void Configure(EntityTypeBuilder<DuplicateRuleCondition> builder)
    {
        CrmTables.ConfigureCommon(builder, "DuplicateRuleConditions");
        builder.Property(c => c.Field).HasMaxLength(DuplicateRuleCondition.FieldMaxLength).IsUnicode(false).IsRequired();
        builder.Property(c => c.Mode).HasMaxLength(DuplicateRuleCondition.ModeMaxLength).IsUnicode(false).IsRequired();
        builder.HasIndex(c => new { c.TenantId, c.RuleId, c.Position });
        builder.ToTable(t => t.HasCheckConstraint("CK_DuplicateRuleConditions_Length", "[Length] IS NULL OR [Length] BETWEEN 1 AND 50"));

        builder.HasOne<DuplicateRule>()
            .WithMany()
            .HasForeignKey(c => new { c.TenantId, c.RuleId })
            .HasPrincipalKey(r => new { r.TenantId, r.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
