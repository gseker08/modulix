using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class SalesSequenceConfiguration : IEntityTypeConfiguration<SalesSequence>
{
    public void Configure(EntityTypeBuilder<SalesSequence> builder)
    {
        CrmTables.ConfigureCommon(builder, "SalesSequences");
        builder.Property(s => s.Name).HasMaxLength(SalesSequence.NameMaxLength).IsRequired();
        builder.Property(s => s.TargetType).HasMaxLength(20).IsRequired();
        builder.Property(s => s.Status).HasMaxLength(20).IsRequired();
        builder.Property(s => s.DayMode).HasMaxLength(20).IsRequired();
        builder.Property(s => s.Description).HasMaxLength(SalesSequence.DescriptionMaxLength);
        builder.HasIndex(s => new { s.TenantId, s.Name }).IsUnique().HasDatabaseName("UX_SalesSequences_Name");
        builder.HasIndex(s => new { s.TenantId, s.Status });
    }
}

internal sealed class SalesSequenceStepConfiguration : IEntityTypeConfiguration<SalesSequenceStep>
{
    public void Configure(EntityTypeBuilder<SalesSequenceStep> builder)
    {
        CrmTables.ConfigureCommon(builder, "SalesSequenceSteps");
        builder.Property(s => s.Kind).HasMaxLength(10).IsRequired();
        builder.Property(s => s.Title).HasMaxLength(SalesSequenceStep.TitleMaxLength).IsRequired();
        builder.Property(s => s.Instructions).HasMaxLength(SalesSequenceStep.InstructionsMaxLength);
        builder.HasIndex(s => new { s.TenantId, s.SequenceId, s.Position }).IsUnique().HasDatabaseName("UX_SalesSequenceSteps_Position");
        builder.ToTable(t => t.HasCheckConstraint("CK_SalesSequenceSteps_Values", "[Position] > 0 AND [WaitDays] >= 0 AND [WaitDays] <= 90"));
        builder.HasOne<SalesSequence>()
            .WithMany()
            .HasForeignKey(s => new { s.TenantId, s.SequenceId })
            .HasPrincipalKey(q => new { q.TenantId, q.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class SalesSequenceEnrollmentConfiguration : IEntityTypeConfiguration<SalesSequenceEnrollment>
{
    public void Configure(EntityTypeBuilder<SalesSequenceEnrollment> builder)
    {
        CrmTables.ConfigureCommon(builder, "SalesSequenceEnrollments");
        builder.Property(e => e.Status).HasMaxLength(20).IsRequired();
        builder.Property(e => e.EndReason).HasMaxLength(SalesSequenceEnrollment.EndReasonMaxLength);
        builder.Property(e => e.CurrentDueAt).HasColumnType("date");

        // Kayıt başına tek etkin bağlantı; iş listesi sorgusu vade sırasıyla etkin bağlantıları okur.
        builder.HasIndex(e => new { e.TenantId, e.LeadId }).IsUnique().HasDatabaseName("UX_SalesSequenceEnrollments_ActiveLead")
            .HasFilter("[Status] = 'Active' AND [LeadId] IS NOT NULL");
        builder.HasIndex(e => new { e.TenantId, e.OpportunityId }).IsUnique().HasDatabaseName("UX_SalesSequenceEnrollments_ActiveOpportunity")
            .HasFilter("[Status] = 'Active' AND [OpportunityId] IS NOT NULL");
        builder.HasIndex(e => new { e.TenantId, e.CurrentDueAt }).HasDatabaseName("IX_SalesSequenceEnrollments_Due")
            .HasFilter("[Status] = 'Active'");
        builder.HasIndex(e => new { e.TenantId, e.SequenceId });
        builder.ToTable(t => t.HasCheckConstraint(
            "CK_SalesSequenceEnrollments_Target",
            "([LeadId] IS NOT NULL AND [OpportunityId] IS NULL) OR ([LeadId] IS NULL AND [OpportunityId] IS NOT NULL)"));

        builder.HasOne<SalesSequence>()
            .WithMany()
            .HasForeignKey(e => new { e.TenantId, e.SequenceId })
            .HasPrincipalKey(q => new { q.TenantId, q.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Lead>()
            .WithMany()
            .HasForeignKey(e => new { e.TenantId, e.LeadId })
            .HasPrincipalKey(l => new { l.TenantId, l.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Opportunity>()
            .WithMany()
            .HasForeignKey(e => new { e.TenantId, e.OpportunityId })
            .HasPrincipalKey(o => new { o.TenantId, o.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
