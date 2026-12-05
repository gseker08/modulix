using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Core.Contracts.SharedRecords;
using Modulix.Modules.Accounting.Domain;

namespace Modulix.Modules.Accounting.Persistence;

// Muhasebe tabloları "accounting" şemasındadır ve tenant verisidir: sorgu filtresi otomatik uygulanır, migration'da her tablo Row-Level
// Security politikasına eklenir (TenantIsolationSql.AddTable). Benzersizlik kuralları TenantId ile birlikte tanımlanır.

internal static class AccountingTables
{
    public const string Schema = AccountingModule.ModuleKey;

    public static void ConfigureCommon<TEntity>(EntityTypeBuilder<TEntity> builder, string table)
        where TEntity : AccountingEntity
    {
        builder.ToTable(table, Schema);
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.TenantId).IsRequired();
        builder.Property(e => e.CompanyId).IsRequired();
        builder.Property(e => e.CreatedAt).IsRequired();
        builder.Property(e => e.UpdatedAt).IsRequired();
        builder.Property(e => e.Version).IsConcurrencyToken();
        builder.Property(e => e.CustomFields);
        builder.HasAlternateKey(e => new { e.TenantId, e.Id });
    }
}

internal sealed class AccountConfiguration : IEntityTypeConfiguration<Account>
{
    public void Configure(EntityTypeBuilder<Account> builder)
    {
        AccountingTables.ConfigureCommon(builder, "Accounts");
        builder.Ignore(a => a.PartyName);
        builder.Ignore(a => a.PartyTaxNumber);
        builder.Property(a => a.Code).HasMaxLength(Account.CodeMaxLength);
        builder.Property(a => a.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(a => a.RiskLimit).HasPrecision(18, 2);
        builder.Property(a => a.Status).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(a => a.Notes).HasMaxLength(Account.NotesMaxLength);

        // Firma bağı (TenantId, Id) üzerinden: başka tenant'ın firmasına veritabanı düzeyinde de bağlanılamaz.
        builder.HasOne<Party>().WithMany().HasForeignKey(a => new { a.TenantId, a.PartyId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(a => new { a.TenantId, a.CompanyId, a.PartyId }).IsUnique().HasDatabaseName("UX_Accounts_Party");
        builder.HasIndex(a => new { a.TenantId, a.CompanyId, a.Code }).IsUnique().HasFilter("[Code] IS NOT NULL").HasDatabaseName("UX_Accounts_Code");
        builder.HasIndex(a => new { a.TenantId, a.CompanyId, a.Status }).HasDatabaseName("IX_Accounts_Status");
    }
}

internal sealed class InvoiceConfiguration : IEntityTypeConfiguration<Invoice>
{
    public void Configure(EntityTypeBuilder<Invoice> builder)
    {
        AccountingTables.ConfigureCommon(builder, "Invoices");
        builder.Property(i => i.Kind).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(i => i.Number).HasMaxLength(Invoice.NumberMaxLength);
        builder.Property(i => i.SupplierDocumentNo).HasMaxLength(Invoice.SupplierDocumentNoMaxLength);
        builder.Property(i => i.Status).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(i => i.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(i => i.ExchangeRate).HasPrecision(18, 8);
        builder.Property(i => i.NetTotal).HasPrecision(18, 2);
        builder.Property(i => i.TaxTotal).HasPrecision(18, 2);
        builder.Property(i => i.GrossTotal).HasPrecision(18, 2);
        builder.Property(i => i.GrossTotalLocal).HasPrecision(18, 2);
        builder.Property(i => i.AccountName).HasMaxLength(Party.NameMaxLength);
        builder.Property(i => i.TaxNumber).HasMaxLength(Party.TaxNumberMaxLength);
        builder.Property(i => i.TaxOffice).HasMaxLength(Party.TaxOfficeMaxLength);
        builder.Property(i => i.Address).HasMaxLength(Party.AddressMaxLength);
        builder.Property(i => i.Notes).HasMaxLength(Invoice.NotesMaxLength);
        builder.Property(i => i.CancelReason).HasMaxLength(Invoice.ReasonMaxLength);

        builder.HasOne<Account>().WithMany().HasForeignKey(i => new { i.TenantId, i.AccountId })
            .HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(i => i.Lines).WithOne().HasForeignKey(l => new { l.TenantId, l.InvoiceId })
            .HasPrincipalKey(i => new { i.TenantId, i.Id }).OnDelete(DeleteBehavior.Cascade);

        // Numara şirket içinde tektir (seri şirket başınadır; iptal edilen de numarasını tutar); alışta tedarikçi belge numarası aynı caride tektir.
        builder.HasIndex(i => new { i.TenantId, i.CompanyId, i.Number }).IsUnique().HasFilter("[Number] IS NOT NULL").HasDatabaseName("UX_Invoices_Number");
        builder.HasIndex(i => new { i.TenantId, i.AccountId, i.SupplierDocumentNo }).IsUnique()
            .HasFilter("[SupplierDocumentNo] IS NOT NULL").HasDatabaseName("UX_Invoices_SupplierDocument");
        builder.HasIndex(i => new { i.TenantId, i.CompanyId, i.Kind, i.Status, i.InvoiceDate }).HasDatabaseName("IX_Invoices_List");
        builder.HasIndex(i => new { i.TenantId, i.AccountId }).HasDatabaseName("IX_Invoices_Account");
        builder.HasIndex(i => new { i.TenantId, i.OwnerId }).HasDatabaseName("IX_Invoices_Owner");
    }
}

internal sealed class InvoiceLineConfiguration : IEntityTypeConfiguration<InvoiceLine>
{
    public void Configure(EntityTypeBuilder<InvoiceLine> builder)
    {
        builder.ToTable("InvoiceLines", AccountingTables.Schema);
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.TenantId).IsRequired();
        builder.Property(l => l.CompanyId).IsRequired();
        builder.Property(l => l.Name).HasMaxLength(InvoiceLine.NameMaxLength).IsRequired();
        builder.Property(l => l.Description).HasMaxLength(InvoiceLine.DescriptionMaxLength);
        builder.Property(l => l.UnitName).HasMaxLength(InvoiceLine.UnitMaxLength);
        builder.Property(l => l.Quantity).HasPrecision(18, 4);
        builder.Property(l => l.UnitPrice).HasPrecision(18, 4);
        builder.Property(l => l.DiscountPercent).HasPrecision(5, 2);
        builder.Property(l => l.TaxRatePercent).HasPrecision(5, 2);
        builder.Property(l => l.Net).HasPrecision(18, 2);
        builder.Property(l => l.Tax).HasPrecision(18, 2);
        builder.Property(l => l.Gross).HasPrecision(18, 2);
        builder.HasIndex(l => new { l.TenantId, l.InvoiceId, l.Position }).HasDatabaseName("IX_InvoiceLines_Invoice");
    }
}
