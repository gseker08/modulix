using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class DuplicateScanConfiguration : IEntityTypeConfiguration<DuplicateScan>
{
    public void Configure(EntityTypeBuilder<DuplicateScan> builder)
    {
        CrmTables.ConfigureCommon(builder, "DuplicateScans");
        builder.Property(s => s.EntityType).HasMaxLength(DuplicateScan.EntityTypeMaxLength).IsUnicode(false).IsRequired();
        builder.Property(s => s.Status).HasMaxLength(DuplicateScan.StatusMaxLength).IsUnicode(false).IsRequired();
        builder.Property(s => s.PartialReason).HasMaxLength(DuplicateScan.PartialReasonMaxLength);
        builder.Property(s => s.RuleSnapshot);
        builder.HasIndex(s => new { s.TenantId, s.EntityType, s.StartedAt });
    }
}

internal sealed class DuplicateScanGroupConfiguration : IEntityTypeConfiguration<DuplicateScanGroup>
{
    public void Configure(EntityTypeBuilder<DuplicateScanGroup> builder)
    {
        CrmTables.ConfigureCommon(builder, "DuplicateScanGroups");
        builder.Property(g => g.Strength).HasMaxLength(DuplicateScanGroup.StrengthMaxLength).IsUnicode(false).IsRequired();
        builder.Property(g => g.RuleNames).IsRequired();
        builder.Property(g => g.MemberIds).IsRequired();
        builder.HasIndex(g => new { g.TenantId, g.ScanId, g.Position });

        // Tarama silinince (30 gün temizliği, kullanıcı silmesi, son-10 sınırı) grupları da gider.
        builder.HasOne<DuplicateScan>()
            .WithMany()
            .HasForeignKey(g => new { g.TenantId, g.ScanId })
            .HasPrincipalKey(s => new { s.TenantId, s.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class DuplicateDismissalConfiguration : IEntityTypeConfiguration<DuplicateDismissal>
{
    public void Configure(EntityTypeBuilder<DuplicateDismissal> builder)
    {
        CrmTables.ConfigureCommon(builder, "DuplicateDismissals");
        builder.Property(d => d.EntityType).HasMaxLength(DuplicateDismissal.EntityTypeMaxLength).IsUnicode(false).IsRequired();
        builder.HasIndex(d => new { d.TenantId, d.EntityType, d.LowId, d.HighId }).IsUnique();
    }
}
