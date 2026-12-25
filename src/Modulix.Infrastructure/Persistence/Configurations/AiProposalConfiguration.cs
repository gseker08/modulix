using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Ai;
using Modulix.Core.Platform;

namespace Modulix.Infrastructure.Persistence.Configurations;

internal sealed class AiProposalConfiguration : IEntityTypeConfiguration<AiProposal>
{
    public void Configure(EntityTypeBuilder<AiProposal> builder)
    {
        builder.ToTable("AiProposals", DatabaseSchemas.Core);
        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).ValueGeneratedNever();
        builder.Property(p => p.TenantId).IsRequired();
        builder.Property(p => p.MembershipId).IsRequired();
        builder.Property(p => p.ActionKey).HasMaxLength(AiProposal.ActionKeyMaxLength).IsRequired();
        builder.Property(p => p.ParametersJson).IsRequired();
        builder.Property(p => p.TargetEntityKey).HasMaxLength(AiProposal.EntityKeyMaxLength).IsRequired();
        builder.Property(p => p.PlanJson).IsRequired();
        builder.Property(p => p.ResultEntityKey).HasMaxLength(AiProposal.EntityKeyMaxLength);
        builder.Property(p => p.ResultNote).HasMaxLength(AiProposal.NoteMaxLength);
        builder.Property(p => p.RowVersion).IsRowVersion();

        builder.HasOne<Membership>()
            .WithMany()
            .HasForeignKey(p => new { p.TenantId, p.MembershipId })
            .HasPrincipalKey(m => new { m.TenantId, m.Id })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(p => new { p.TenantId, p.MembershipId, p.CreatedAt });
    }
}
