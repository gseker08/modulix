using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class BulkDeleteJobConfiguration : IEntityTypeConfiguration<BulkDeleteJob>
{
    public void Configure(EntityTypeBuilder<BulkDeleteJob> builder)
    {
        CrmTables.ConfigureCommon(builder, "BulkDeleteJobs");
        builder.Property(j => j.Name).HasMaxLength(BulkDeleteJob.NameMaxLength).IsRequired();
        builder.Property(j => j.EntityType).HasMaxLength(BulkDeleteJob.EntityTypeMaxLength).IsUnicode(false).IsRequired();
        builder.Property(j => j.Criteria).HasMaxLength(BulkDeleteJob.CriteriaMaxLength).IsRequired();
        builder.Property(j => j.Mode).HasMaxLength(BulkDeleteJob.ModeMaxLength).IsUnicode(false).IsRequired();
        builder.Property(j => j.Recurrence).HasMaxLength(BulkDeleteJob.RecurrenceMaxLength).IsUnicode(false).IsRequired();
        builder.Property(j => j.Status).HasMaxLength(BulkDeleteJob.StatusMaxLength).IsUnicode(false).IsRequired();
        builder.Property(j => j.StopReason).HasMaxLength(BulkDeleteJob.StopReasonMaxLength).IsUnicode(false);
        builder.Property(j => j.CriteriaHash).HasMaxLength(BulkDeleteJob.CriteriaHashLength).IsUnicode(false).IsRequired();
        builder.HasIndex(j => new { j.TenantId, j.Status, j.NextRunAt });
    }
}

internal sealed class BulkDeleteRunConfiguration : IEntityTypeConfiguration<BulkDeleteRun>
{
    public void Configure(EntityTypeBuilder<BulkDeleteRun> builder)
    {
        CrmTables.ConfigureCommon(builder, "BulkDeleteRuns");
        builder.Property(r => r.Status).HasMaxLength(BulkDeleteRun.StatusMaxLength).IsUnicode(false).IsRequired();
        builder.Property(r => r.StopReason).HasMaxLength(BulkDeleteRun.StopReasonMaxLength).IsUnicode(false);
        builder.Property(r => r.Mode).HasMaxLength(BulkDeleteRun.ModeMaxLength).IsUnicode(false).IsRequired();
        builder.HasIndex(r => new { r.JobId, r.Slot }).IsUnique();
        builder.HasIndex(r => new { r.TenantId, r.StartedAt });

        // Tenant başına tek Running çalışma (yarış durumunda ikinci ekleme benzersizlik hatası verir).
        builder.HasIndex(r => r.TenantId, "UX_BulkDeleteRuns_TenantId_Running")
            .IsUnique()
            .HasFilter("[Status] = 'Running'");

        // İş silinince çalışmaları da gider.
        builder.HasOne<BulkDeleteJob>()
            .WithMany()
            .HasForeignKey(r => new { r.TenantId, r.JobId })
            .HasPrincipalKey(j => new { j.TenantId, j.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}

internal sealed class BulkDeleteRunItemConfiguration : IEntityTypeConfiguration<BulkDeleteRunItem>
{
    public void Configure(EntityTypeBuilder<BulkDeleteRunItem> builder)
    {
        CrmTables.ConfigureCommon(builder, "BulkDeleteRunItems");
        builder.Property(i => i.Outcome).HasMaxLength(BulkDeleteRunItem.OutcomeMaxLength).IsUnicode(false).IsRequired();
        builder.Property(i => i.ReasonCode).HasMaxLength(BulkDeleteRunItem.ReasonCodeMaxLength).IsUnicode(false);
        builder.HasIndex(i => new { i.TenantId, i.RunId });

        builder.HasOne<BulkDeleteRun>()
            .WithMany()
            .HasForeignKey(i => new { i.TenantId, i.RunId })
            .HasPrincipalKey(r => new { r.TenantId, r.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
