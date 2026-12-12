using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class CompetitorConfiguration : IEntityTypeConfiguration<Competitor>
{
    public void Configure(EntityTypeBuilder<Competitor> builder)
    {
        CrmTables.ConfigureCommon(builder, "Competitors");
        builder.Property(c => c.Name).HasMaxLength(Competitor.NameMaxLength).IsRequired();
        builder.Property(c => c.NormalizedName).HasMaxLength(Competitor.NameMaxLength).IsRequired();
        builder.Property(c => c.Website).HasMaxLength(Competitor.WebsiteMaxLength);
        builder.Property(c => c.City).HasMaxLength(Competitor.PlaceMaxLength);
        builder.Property(c => c.Country).HasMaxLength(Competitor.PlaceMaxLength);
        builder.Property(c => c.Description).HasMaxLength(Competitor.TextMaxLength);
        builder.Property(c => c.Strengths).HasMaxLength(Competitor.TextMaxLength);
        builder.Property(c => c.Weaknesses).HasMaxLength(Competitor.TextMaxLength);
        builder.Property(c => c.Opportunities).HasMaxLength(Competitor.TextMaxLength);
        builder.Property(c => c.Threats).HasMaxLength(Competitor.TextMaxLength);
        builder.Property(c => c.Notes).HasMaxLength(Competitor.TextMaxLength);
        builder.HasIndex(c => new { c.TenantId, c.NormalizedName }).IsUnique().HasDatabaseName("UX_Competitors_NormalizedName");
    }
}
