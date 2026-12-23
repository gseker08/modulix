using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class LeadAssignmentRuleConfiguration : IEntityTypeConfiguration<LeadAssignmentRule>
{
    public void Configure(EntityTypeBuilder<LeadAssignmentRule> builder)
    {
        CrmTables.ConfigureCommon(builder, "LeadAssignmentRules");
        builder.Property(r => r.Name).HasMaxLength(LeadAssignmentRule.NameMaxLength).IsRequired();
        builder.Property(r => r.Source).HasMaxLength(LeadAssignmentRule.ConditionMaxLength);
        builder.Property(r => r.SectorKey).HasMaxLength(LeadAssignmentRule.ConditionMaxLength);
        builder.Property(r => r.City).HasMaxLength(LeadAssignmentRule.ConditionMaxLength);
        builder.Property(r => r.Country).HasMaxLength(LeadAssignmentRule.ConditionMaxLength);
        builder.Property(r => r.Priority).HasMaxLength(20);
        builder.Property(r => r.Distribution).HasMaxLength(20).IsRequired();
        builder.HasIndex(r => new { r.TenantId, r.Name }).IsUnique().HasDatabaseName("UX_LeadAssignmentRules_Name");
        builder.HasIndex(r => new { r.TenantId, r.IsActive, r.Position });
        builder.ToTable(t => t.HasCheckConstraint("CK_LeadAssignmentRules_Values", "[Position] >= 0 AND ([MaxOpenLeads] IS NULL OR [MaxOpenLeads] > 0)"));
    }
}

internal sealed class LeadAssignmentRuleMemberConfiguration : IEntityTypeConfiguration<LeadAssignmentRuleMember>
{
    public void Configure(EntityTypeBuilder<LeadAssignmentRuleMember> builder)
    {
        CrmTables.ConfigureCommon(builder, "LeadAssignmentRuleMembers");
        builder.HasIndex(m => new { m.TenantId, m.RuleId, m.UserId }).IsUnique().HasDatabaseName("UX_LeadAssignmentRuleMembers_User");
        builder.HasIndex(m => new { m.TenantId, m.UserId });

        builder.HasOne<LeadAssignmentRule>()
            .WithMany()
            .HasForeignKey(m => new { m.TenantId, m.RuleId })
            .HasPrincipalKey(r => new { r.TenantId, r.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}

internal sealed class LeadAssignmentRuleTeamConfiguration : IEntityTypeConfiguration<LeadAssignmentRuleTeam>
{
    public void Configure(EntityTypeBuilder<LeadAssignmentRuleTeam> builder)
    {
        CrmTables.ConfigureCommon(builder, "LeadAssignmentRuleTeams");
        builder.HasIndex(t => new { t.TenantId, t.RuleId, t.TeamId }).IsUnique().HasDatabaseName("UX_LeadAssignmentRuleTeams_Team");

        // Önceki sürüm bu tabloyu bilmeden kuralı silebilmeli: silme veritabanında zincirlenir.
        builder.HasOne<LeadAssignmentRule>()
            .WithMany()
            .HasForeignKey(t => new { t.TenantId, t.RuleId })
            .HasPrincipalKey(r => new { r.TenantId, r.Id })
            .OnDelete(DeleteBehavior.Cascade);
    }
}
