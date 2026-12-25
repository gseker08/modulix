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
        builder.Ignore(a => a.Balance);
        builder.Property(a => a.Code).HasMaxLength(Account.CodeMaxLength);
        builder.Property(a => a.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(a => a.RiskLimit).HasPrecision(18, 2);
        builder.Property(a => a.Status).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(a => a.Notes).HasMaxLength(Account.NotesMaxLength);

        // Firma bağı (TenantId, Id) üzerinden: başka tenant'ın firmasına veritabanı düzeyinde de bağlanılamaz.
        builder.HasOne<Party>().WithMany().HasForeignKey(a => new { a.TenantId, a.PartyId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(a => new { a.TenantId, a.CompanyId, a.PartyId, a.Currency }).IsUnique().HasDatabaseName("UX_Accounts_PartyCurrency");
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
        builder.Property(i => i.SourceOrderNumber).HasMaxLength(Invoice.NumberMaxLength);
        builder.Property(i => i.CancelReason).HasMaxLength(Invoice.ReasonMaxLength);
        builder.Property(i => i.PaidAmount).HasPrecision(18, 2).HasDefaultValue(0m);
        builder.Property(i => i.ReturnedAmount).HasPrecision(18, 2).HasDefaultValue(0m);
        builder.Ignore(i => i.OpenAmount);
        builder.Ignore(i => i.RefundableAmount);
        builder.Ignore(i => i.OriginalInvoiceNumber);

        builder.HasOne<Account>().WithMany().HasForeignKey(i => new { i.TenantId, i.AccountId })
            .HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);

        // İade faturası asıl faturaya bağlanır (dilim 4); aynı tenant'ta olmak zorundadır, iade yoksa boştur (kısmi null: kısıt işlemez).
        builder.HasOne<Invoice>().WithMany().HasForeignKey(i => new { i.TenantId, i.OriginalInvoiceId })
            .HasPrincipalKey(i => new { i.TenantId, i.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(i => i.Lines).WithOne().HasForeignKey(l => new { l.TenantId, l.InvoiceId })
            .HasPrincipalKey(i => new { i.TenantId, i.Id }).OnDelete(DeleteBehavior.Cascade);

        // Numara şirket içinde tektir (seri şirket başınadır; iptal edilen de numarasını tutar); alışta tedarikçinin, satıştan iadede müşterinin belge numarası
        // aynı caride ve aynı türde tektir (alış faturası ile satıştan iade numaraları birbirine çarpmaz).
        builder.HasIndex(i => new { i.TenantId, i.CompanyId, i.Number }).IsUnique().HasFilter("[Number] IS NOT NULL").HasDatabaseName("UX_Invoices_Number");
        builder.HasIndex(i => new { i.TenantId, i.AccountId, i.Kind, i.SupplierDocumentNo }).IsUnique()
            .HasFilter("[SupplierDocumentNo] IS NOT NULL").HasDatabaseName("UX_Invoices_SupplierDocument");
        builder.HasIndex(i => new { i.TenantId, i.OriginalInvoiceId }).HasFilter("[OriginalInvoiceId] IS NOT NULL").HasDatabaseName("IX_Invoices_Original");
        builder.HasIndex(i => new { i.TenantId, i.SourceOrderId }).HasFilter("[SourceOrderId] IS NOT NULL").HasDatabaseName("IX_Invoices_SourceOrder");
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

internal sealed class OrderLineBillingConfiguration : IEntityTypeConfiguration<OrderLineBilling>
{
    public void Configure(EntityTypeBuilder<OrderLineBilling> builder)
    {
        builder.ToTable("OrderLineBillings", AccountingTables.Schema);
        builder.HasKey(b => b.Id);
        builder.Property(b => b.Id).ValueGeneratedNever();
        builder.Property(b => b.TenantId).IsRequired();
        builder.Property(b => b.CompanyId).IsRequired();
        builder.Property(b => b.BilledQuantity).HasPrecision(18, 4);
        builder.Property(b => b.Version).IsConcurrencyToken();

        // Sipariş kalemi başına tek defter satırı: eşzamanlı ilk faturalamada ikincisi benzersiz anahtara çarpar.
        builder.HasIndex(b => new { b.TenantId, b.OrderLineId }).IsUnique().HasDatabaseName("UX_OrderLineBillings_Line");
        builder.HasIndex(b => new { b.TenantId, b.OrderId }).HasDatabaseName("IX_OrderLineBillings_Order");
        builder.ToTable(t => t.HasCheckConstraint("CK_OrderLineBillings_Quantity", "[BilledQuantity] >= 0"));
    }
}

internal sealed class PaymentConfiguration : IEntityTypeConfiguration<Payment>
{
    public void Configure(EntityTypeBuilder<Payment> builder)
    {
        AccountingTables.ConfigureCommon(builder, "Payments");
        builder.Property(p => p.Kind).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(p => p.Number).HasMaxLength(Payment.NumberMaxLength);
        builder.Property(p => p.Amount).HasPrecision(18, 2);
        builder.Property(p => p.AllocatedAmount).HasPrecision(18, 2);
        builder.Property(p => p.ExchangeRate).HasPrecision(18, 8);
        builder.Property(p => p.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(p => p.Method).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(p => p.Reference).HasMaxLength(Payment.ReferenceMaxLength);
        builder.Property(p => p.Notes).HasMaxLength(Payment.NotesMaxLength);
        builder.Property(p => p.Status).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(p => p.AccountName).HasMaxLength(Party.NameMaxLength);
        builder.Property(p => p.CancelReason).HasMaxLength(Payment.ReasonMaxLength);

        builder.HasOne<Account>().WithMany().HasForeignKey(p => new { p.TenantId, p.AccountId })
            .HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(p => p.Allocations).WithOne().HasForeignKey(a => new { a.TenantId, a.PaymentId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Cascade);

        // Makbuz numarası şirket ve tür içinde tektir (tahsilat ve ödeme ayrı seridir).
        builder.HasIndex(p => new { p.TenantId, p.CompanyId, p.Kind, p.Number }).IsUnique().HasFilter("[Number] IS NOT NULL").HasDatabaseName("UX_Payments_Number");
        builder.HasIndex(p => new { p.TenantId, p.CompanyId, p.Kind, p.Status, p.PaymentDate }).HasDatabaseName("IX_Payments_List");
        builder.HasIndex(p => new { p.TenantId, p.AccountId }).HasDatabaseName("IX_Payments_Account");
        builder.HasIndex(p => new { p.TenantId, p.OwnerId }).HasDatabaseName("IX_Payments_Owner");
    }
}

internal sealed class PaymentAllocationConfiguration : IEntityTypeConfiguration<PaymentAllocation>
{
    public void Configure(EntityTypeBuilder<PaymentAllocation> builder)
    {
        builder.ToTable("PaymentAllocations", AccountingTables.Schema);
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).ValueGeneratedNever();
        builder.Property(a => a.TenantId).IsRequired();
        builder.Property(a => a.CompanyId).IsRequired();
        builder.Property(a => a.Amount).HasPrecision(18, 2);
        builder.Property(a => a.InvoiceNumber).HasMaxLength(Invoice.SupplierDocumentNoMaxLength);
        builder.Property(a => a.InvoiceExchangeRate).HasPrecision(18, 8);
        builder.Property(a => a.FxDifferenceLocal).HasPrecision(18, 2);

        // Eşlenen fatura silinemez (kesilmiş fatura zaten silinmez); başka tenant'ın faturasına bağlanamaz.
        builder.HasOne<Invoice>().WithMany().HasForeignKey(a => new { a.TenantId, a.InvoiceId })
            .HasPrincipalKey(i => new { i.TenantId, i.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(a => new { a.TenantId, a.PaymentId, a.InvoiceId }).IsUnique().HasDatabaseName("UX_PaymentAllocations_Invoice");
        builder.HasIndex(a => new { a.TenantId, a.InvoiceId }).HasDatabaseName("IX_PaymentAllocations_Invoice");
    }
}

internal sealed class LedgerAccountConfiguration : IEntityTypeConfiguration<LedgerAccount>
{
    public void Configure(EntityTypeBuilder<LedgerAccount> builder)
    {
        AccountingTables.ConfigureCommon(builder, "LedgerAccounts");
        builder.Property(a => a.Code).HasMaxLength(LedgerAccount.CodeMaxLength).IsUnicode(false).IsRequired();
        builder.Property(a => a.Name).HasMaxLength(LedgerAccount.NameMaxLength).IsRequired();
        builder.Property(a => a.Status).HasMaxLength(20).IsUnicode(false).IsRequired();

        // Hesap kodu şirketin hesap planında tektir.
        builder.HasIndex(a => new { a.TenantId, a.CompanyId, a.Code }).IsUnique().HasDatabaseName("UX_LedgerAccounts_Code");
    }
}

internal sealed class JournalEntryConfiguration : IEntityTypeConfiguration<JournalEntry>
{
    public void Configure(EntityTypeBuilder<JournalEntry> builder)
    {
        AccountingTables.ConfigureCommon(builder, "JournalEntries");
        builder.Property(e => e.Number).HasMaxLength(JournalEntry.NumberMaxLength);
        builder.Property(e => e.Description).HasMaxLength(JournalEntry.DescriptionMaxLength);
        builder.Property(e => e.Status).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(e => e.Source).HasMaxLength(30).IsUnicode(false).IsRequired();
        builder.Property(e => e.SourceNumber).HasMaxLength(JournalEntry.SourceNumberMaxLength);
        builder.Property(e => e.ReverseReason).HasMaxLength(JournalEntry.ReasonMaxLength);
        builder.Property(e => e.TotalDebit).HasPrecision(18, 2);
        builder.Property(e => e.TotalCredit).HasPrecision(18, 2);

        builder.HasMany(e => e.Lines).WithOne().HasForeignKey(l => new { l.TenantId, l.JournalEntryId })
            .HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Cascade);

        // Fiş numarası şirket içinde tektir (seri şirket başınadır).
        builder.HasIndex(e => new { e.TenantId, e.CompanyId, e.Number }).IsUnique().HasFilter("[Number] IS NOT NULL").HasDatabaseName("UX_JournalEntries_Number");
        builder.HasIndex(e => new { e.TenantId, e.CompanyId, e.Status, e.EntryDate }).HasDatabaseName("IX_JournalEntries_List");
        builder.HasIndex(e => new { e.TenantId, e.Source, e.SourceId }).HasDatabaseName("IX_JournalEntries_Source");
    }
}

internal sealed class JournalLineConfiguration : IEntityTypeConfiguration<JournalLine>
{
    public void Configure(EntityTypeBuilder<JournalLine> builder)
    {
        builder.ToTable("JournalLines", AccountingTables.Schema);
        builder.HasKey(l => l.Id);
        builder.Property(l => l.Id).ValueGeneratedNever();
        builder.Property(l => l.TenantId).IsRequired();
        builder.Property(l => l.CompanyId).IsRequired();
        builder.Property(l => l.Debit).HasPrecision(18, 2);
        builder.Property(l => l.Credit).HasPrecision(18, 2);
        builder.Property(l => l.Description).HasMaxLength(JournalLine.DescriptionMaxLength);
        builder.Ignore(l => l.LedgerCode);
        builder.Ignore(l => l.LedgerName);

        // Hesap ve cari bağı (TenantId, Id) üzerinden: başka tenant'ın hesabına bağlanılamaz; kullanılmış hesap ve cari silinemez.
        builder.HasOne<LedgerAccount>().WithMany().HasForeignKey(l => new { l.TenantId, l.LedgerAccountId })
            .HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Account>().WithMany().HasForeignKey(l => new { l.TenantId, l.AccountId })
            .HasPrincipalKey(a => new { a.TenantId, a.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(l => new { l.TenantId, l.JournalEntryId, l.Position }).HasDatabaseName("IX_JournalLines_Entry");
        builder.HasIndex(l => new { l.TenantId, l.LedgerAccountId }).HasDatabaseName("IX_JournalLines_Ledger");
        builder.HasIndex(l => new { l.TenantId, l.AccountId }).HasDatabaseName("IX_JournalLines_Account");
    }
}
