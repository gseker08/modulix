using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Persistence;

// e-belge tabloları (dilim 7, ADR-0065): "accounting" şemasında tenant verisi; migration'da Row-Level Security politikasına eklenir.

internal sealed class EDocumentProfileConfiguration : IEntityTypeConfiguration<EDocumentProfile>
{
    public void Configure(EntityTypeBuilder<EDocumentProfile> builder)
    {
        AccountingTables.ConfigureCommon(builder, "EDocumentProfiles");
        builder.Property(p => p.SellerName).HasMaxLength(EDocumentProfile.SellerNameMaxLength).IsRequired();
        builder.Property(p => p.TaxNumber).HasMaxLength(11).IsUnicode(false).IsRequired();
        builder.Property(p => p.TaxOffice).HasMaxLength(EDocumentProfile.TaxOfficeMaxLength);
        builder.Property(p => p.Address).HasMaxLength(EDocumentProfile.AddressMaxLength).IsRequired();
        builder.Property(p => p.District).HasMaxLength(EDocumentProfile.CityMaxLength).IsRequired();
        builder.Property(p => p.City).HasMaxLength(EDocumentProfile.CityMaxLength).IsRequired();
        builder.Property(p => p.SenderAlias).HasMaxLength(EDocumentProfile.AliasMaxLength);
        builder.Property(p => p.InvoicePrefix).HasMaxLength(EDocumentRules.PrefixLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(p => p.ArchivePrefix).HasMaxLength(EDocumentRules.PrefixLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(p => p.DefaultScenario).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(p => p.Provider).HasMaxLength(EDocumentProfile.ProviderMaxLength).IsUnicode(false).IsRequired();

        // Şirket başına tek ayar: eşzamanlı ikinci oluşturma benzersiz anahtara çarpar.
        builder.HasIndex(p => new { p.TenantId, p.CompanyId }).IsUnique().HasDatabaseName("UX_EDocumentProfiles_Company");
    }
}

internal sealed class EDocumentConfiguration : IEntityTypeConfiguration<EDocument>
{
    public void Configure(EntityTypeBuilder<EDocument> builder)
    {
        AccountingTables.ConfigureCommon(builder, "EDocuments");
        builder.Property(d => d.InvoiceNumber).HasMaxLength(Invoice.NumberMaxLength);
        builder.Property(d => d.Kind).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(d => d.Scenario).HasMaxLength(20).IsUnicode(false);
        builder.Property(d => d.Number).HasMaxLength(EDocument.NumberLength).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(d => d.Status).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(d => d.Provider).HasMaxLength(EDocumentProfile.ProviderMaxLength).IsUnicode(false).IsRequired();
        builder.Property(d => d.ProviderReference).HasMaxLength(EDocument.ProviderReferenceMaxLength);
        builder.Property(d => d.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(d => d.GrossTotal).HasPrecision(18, 2);
        builder.Property(d => d.ReceiverName).HasMaxLength(Party.NameMaxLength);
        builder.Property(d => d.ReceiverTaxNumber).HasMaxLength(Party.TaxNumberMaxLength);
        builder.Property(d => d.ReceiverAlias).HasMaxLength(EDocumentProfile.AliasMaxLength);
        builder.Property(d => d.Xml).IsRequired();
        builder.Property(d => d.XmlSha256).HasMaxLength(64).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(d => d.LastError).HasMaxLength(EDocument.ErrorMaxLength);
        builder.Property(d => d.CancelReason).HasMaxLength(EDocument.ReasonMaxLength);

        // Fatura bağı (TenantId, Id) üzerinden: başka tenant'ın faturasına veritabanı düzeyinde de bağlanılamaz.
        builder.HasOne<Invoice>().WithMany().HasForeignKey(d => new { d.TenantId, d.InvoiceId })
            .HasPrincipalKey(i => new { i.TenantId, i.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(d => d.Events).WithOne().HasForeignKey(e => new { e.TenantId, e.EDocumentId })
            .HasPrincipalKey(d => new { d.TenantId, d.Id }).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(d => new { d.TenantId, d.Ettn }).IsUnique().HasDatabaseName("UX_EDocuments_Ettn");
        builder.HasIndex(d => new { d.TenantId, d.CompanyId, d.Number }).IsUnique().HasDatabaseName("UX_EDocuments_Number");

        // Faturanın tek etkin e-belgesi: reddedilen ya da iptal edilen belgenin yerine yenisi açılabilir; eşzamanlı ikinci gönderim bu anahtara çarpar.
        builder.HasIndex(d => new { d.TenantId, d.InvoiceId }).IsUnique().HasFilter("[Status] IN ('queued', 'sending', 'sent', 'delivered', 'accepted', 'failed')").HasDatabaseName("UX_EDocuments_ActiveInvoice");
        builder.HasIndex(d => new { d.TenantId, d.Status, d.UpdatedAt }).HasDatabaseName("IX_EDocuments_Queue");
        builder.HasIndex(d => new { d.TenantId, d.CompanyId, d.CreatedAt }).HasDatabaseName("IX_EDocuments_List");
    }
}

internal sealed class EDocumentEventConfiguration : IEntityTypeConfiguration<EDocumentEvent>
{
    public void Configure(EntityTypeBuilder<EDocumentEvent> builder)
    {
        builder.ToTable("EDocumentEvents", AccountingTables.Schema);
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.TenantId).IsRequired();
        builder.Property(e => e.CompanyId).IsRequired();
        builder.Property(e => e.FromStatus).HasMaxLength(20).IsUnicode(false);
        builder.Property(e => e.ToStatus).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(e => e.Message).HasMaxLength(EDocument.ErrorMaxLength);
        builder.HasIndex(e => new { e.TenantId, e.EDocumentId, e.OccurredAt }).HasDatabaseName("IX_EDocumentEvents_Document");
    }
}
