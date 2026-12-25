using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Persistence;

internal sealed class SalesDocumentConfiguration : IEntityTypeConfiguration<SalesDocument>
{
    public void Configure(EntityTypeBuilder<SalesDocument> builder)
    {
        CrmTables.ConfigureCommon(builder, "SalesDocuments");
        builder.Property(d => d.Name).HasMaxLength(SalesDocument.NameMaxLength).IsRequired();
        builder.Property(d => d.DocumentType).HasMaxLength(SalesDocument.TypeMaxLength).IsUnicode(false).IsRequired();
        builder.Property(d => d.Subject).HasMaxLength(SalesDocument.SubjectMaxLength);
        builder.Property(d => d.Description).HasMaxLength(SalesDocument.DescriptionMaxLength);
        builder.Property(d => d.Status).HasMaxLength(SalesDocument.StatusMaxLength).IsUnicode(false).IsRequired();
        builder.HasIndex(d => new { d.TenantId, d.Status, d.DocumentType });
        builder.HasIndex(d => new { d.TenantId, d.ValidTo });
        builder.Ignore(d => d.LinkCount);
    }
}

internal sealed class SalesDocumentLinkConfiguration : IEntityTypeConfiguration<SalesDocumentLink>
{
    public void Configure(EntityTypeBuilder<SalesDocumentLink> builder)
    {
        CrmTables.ConfigureCommon(builder, "SalesDocumentLinks");
        builder.Property(l => l.LinkType).HasMaxLength(SalesDocumentLink.LinkTypeMaxLength).IsUnicode(false).IsRequired();
        builder.HasIndex(l => new { l.TenantId, l.SalesDocumentId, l.LinkType, l.TargetId }).IsUnique();
        builder.HasIndex(l => new { l.TenantId, l.LinkType, l.TargetId });
        builder.HasOne<SalesDocument>()
            .WithMany()
            .HasForeignKey(l => new { l.TenantId, l.SalesDocumentId })
            .HasPrincipalKey(d => new { d.TenantId, d.Id })
            .OnDelete(DeleteBehavior.Restrict);
    }
}
