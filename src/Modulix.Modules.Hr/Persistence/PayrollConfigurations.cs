using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Modulix.Modules.Hr.Domain;

namespace Modulix.Modules.Hr.Persistence;

// Bordro tabloları (ADR-0063) "hr" şemasındadır; migration'da her tablo Row-Level Security politikasına eklenir. Benzersizlik TenantId ile birliktedir.

internal sealed class SalaryCardConfiguration : IEntityTypeConfiguration<SalaryCard>
{
    public void Configure(EntityTypeBuilder<SalaryCard> builder)
    {
        HrTables.ConfigureCommon(builder, "SalaryCards");
        builder.Property(c => c.Kind).HasMaxLength(10).IsUnicode(false).IsRequired();
        builder.Property(c => c.Amount).HasPrecision(18, 2);
        builder.Property(c => c.Currency).HasMaxLength(3).IsFixedLength().IsUnicode(false).IsRequired();
        builder.Property(c => c.Frequency).HasMaxLength(10).IsUnicode(false).IsRequired();
        builder.Property(c => c.Status).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(c => c.CancelReason).HasMaxLength(SalaryCard.CancelReasonMaxLength);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_SalaryCards_Currency", "[Currency] = 'TRY'");
            t.HasCheckConstraint("CK_SalaryCards_Kind", "[Kind] IN ('gross','net')");
            t.HasCheckConstraint("CK_SalaryCards_Amount", "[Amount] > 0");
        });

        builder.HasOne<Employee>().WithMany().HasForeignKey(c => new { c.TenantId, c.EmployeeId })
            .HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Restrict);

        // Aynı çalışanda aynı başlangıçta tek etkin kart; iptal edilen kartın yerine aynı tarihle yenisi açılabilir.
        builder.HasIndex(c => new { c.TenantId, c.EmployeeId, c.EffectiveFrom }).IsUnique()
            .HasFilter("[Status] <> 'cancelled'").HasDatabaseName("UX_SalaryCards_EmployeeFrom");
    }
}

internal sealed class PayrollParameterSetConfiguration : IEntityTypeConfiguration<PayrollParameterSet>
{
    public void Configure(EntityTypeBuilder<PayrollParameterSet> builder)
    {
        HrTables.ConfigureCommon(builder, "PayrollParameterSets");
        builder.Property(p => p.MinWageGross).HasPrecision(18, 2);
        builder.Property(p => p.SgkEmployeeRate).HasPrecision(9, 6);
        builder.Property(p => p.UnemploymentEmployeeRate).HasPrecision(9, 6);
        builder.Property(p => p.SgkEmployerRate).HasPrecision(9, 6);
        builder.Property(p => p.EmployerDiscountRate).HasPrecision(9, 6);
        builder.Property(p => p.UnemploymentEmployerRate).HasPrecision(9, 6);
        builder.Property(p => p.SgkCeilingMultiplier).HasPrecision(9, 4);
        builder.Property(p => p.StampTaxRate).HasPrecision(9, 6);
        builder.Property(p => p.IncomeTaxBrackets).HasMaxLength(PayrollParameterSet.BracketsMaxLength).IsRequired();
        builder.Property(p => p.Notes).HasMaxLength(PayrollParameterSet.NotesMaxLength);

        builder.HasIndex(p => new { p.TenantId, p.EffectiveFrom }).IsUnique().HasDatabaseName("UX_PayrollParameterSets_From");
    }
}

internal sealed class PayrollPeriodConfiguration : IEntityTypeConfiguration<PayrollPeriod>
{
    public void Configure(EntityTypeBuilder<PayrollPeriod> builder)
    {
        HrCompanyTables.ConfigureCommon(builder, "PayrollPeriods");
        builder.Property(p => p.Status).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(p => p.Notes).HasMaxLength(PayrollPeriod.NotesMaxLength);
        builder.Property(p => p.CancelReason).HasMaxLength(PayrollPeriod.CancelReasonMaxLength);
        builder.Property(p => p.PaymentMethod).HasMaxLength(10).IsUnicode(false);
        builder.Property(p => p.PaymentUndoReason).HasMaxLength(PayrollPeriod.CancelReasonMaxLength);
        // Veritabanı varsayılanı şart: yayın sırasında eski sürüm sütunu vermeden satır ekler.
        builder.Property(p => p.PaymentRevision).HasDefaultValue(0);
        builder.ToTable(t => t.HasCheckConstraint("CK_PayrollPeriods_Month", "[Month] BETWEEN 1 AND 12"));

        builder.HasOne<PayrollParameterSet>().WithMany().HasForeignKey(p => new { p.TenantId, p.ParameterSetId })
            .HasPrincipalKey(s => new { s.TenantId, s.Id }).OnDelete(DeleteBehavior.Restrict);

        // İptal olmayan dönemler arasında şirket, yıl ve ay tekildir (iptal + yeni dönemle düzeltme).
        builder.HasIndex(p => new { p.TenantId, p.CompanyId, p.Year, p.Month }).IsUnique()
            .HasFilter("[Status] <> 'cancelled'").HasDatabaseName("UX_PayrollPeriods_Month");
        builder.HasIndex(p => new { p.TenantId, p.CompanyId, p.Status }).HasDatabaseName("IX_PayrollPeriods_Status");
    }
}

internal sealed class PayrollLineConfiguration : IEntityTypeConfiguration<PayrollLine>
{
    public void Configure(EntityTypeBuilder<PayrollLine> builder)
    {
        HrCompanyTables.ConfigureCommon(builder, "PayrollLines");
        builder.Property(l => l.WorkedDays).HasPrecision(4, 1);
        builder.Property(l => l.PaidLeaveDays).HasPrecision(4, 1);
        builder.Property(l => l.UnpaidLeaveDays).HasPrecision(4, 1);
        builder.Property(l => l.OvertimeHours).HasPrecision(5, 1);
        builder.Property(l => l.PayableDays).HasPrecision(4, 1);
        builder.Property(l => l.Note).HasMaxLength(PayrollLine.NoteMaxLength);
        foreach (string money in new[]
        {
            nameof(PayrollLine.MonthlyGross), nameof(PayrollLine.GrossPay), nameof(PayrollLine.AdditionsTotal), nameof(PayrollLine.TotalGross),
            nameof(PayrollLine.SgkBase), nameof(PayrollLine.SgkEmployee), nameof(PayrollLine.UnemploymentEmployee), nameof(PayrollLine.GvBase),
            nameof(PayrollLine.CumulativeGvBase), nameof(PayrollLine.MinWageGvBase), nameof(PayrollLine.CumulativeMinWageBase),
            nameof(PayrollLine.IncomeTax), nameof(PayrollLine.IncomeTaxExemption), nameof(PayrollLine.StampTax), nameof(PayrollLine.StampTaxExemption),
            nameof(PayrollLine.DeductionsTotal), nameof(PayrollLine.NetPay), nameof(PayrollLine.SgkEmployer), nameof(PayrollLine.UnemploymentEmployer),
            nameof(PayrollLine.EmployerCost),
        })
        {
            builder.Property(money).HasPrecision(18, 2);
        }

        builder.HasOne<PayrollPeriod>().WithMany().HasForeignKey(l => new { l.TenantId, l.PeriodId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<Employee>().WithMany().HasForeignKey(l => new { l.TenantId, l.EmployeeId })
            .HasPrincipalKey(e => new { e.TenantId, e.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<SalaryCard>().WithMany().HasForeignKey(l => new { l.TenantId, l.SalaryCardId })
            .HasPrincipalKey(c => new { c.TenantId, c.Id }).OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(l => new { l.TenantId, l.PeriodId, l.EmployeeId }).IsUnique().HasDatabaseName("UX_PayrollLines_PeriodEmployee");
        builder.HasIndex(l => new { l.TenantId, l.EmployeeId }).HasDatabaseName("IX_PayrollLines_Employee");
    }
}

internal sealed class PayrollLineItemConfiguration : IEntityTypeConfiguration<PayrollLineItem>
{
    public void Configure(EntityTypeBuilder<PayrollLineItem> builder)
    {
        HrCompanyTables.ConfigureCommon(builder, "PayrollLineItems");
        builder.Property(i => i.Kind).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(i => i.Description).HasMaxLength(PayrollLineItem.DescriptionMaxLength).IsRequired();
        builder.Property(i => i.Amount).HasPrecision(18, 2);
        builder.ToTable(t => t.HasCheckConstraint("CK_PayrollLineItems_Amount", "[Amount] >= 0"));

        builder.HasOne<PayrollLine>().WithMany().HasForeignKey(i => new { i.TenantId, i.LineId })
            .HasPrincipalKey(l => new { l.TenantId, l.Id }).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(i => new { i.TenantId, i.LineId }).HasDatabaseName("IX_PayrollLineItems_Line");
    }
}

internal sealed class PayrollPaymentConfiguration : IEntityTypeConfiguration<PayrollPayment>
{
    public void Configure(EntityTypeBuilder<PayrollPayment> builder)
    {
        HrCompanyTables.ConfigureCommon(builder, "PayrollPayments");
        builder.Property(p => p.Method).HasMaxLength(10).IsUnicode(false).IsRequired();
        builder.Property(p => p.Status).HasMaxLength(20).IsUnicode(false).IsRequired();
        builder.Property(p => p.CancelReason).HasMaxLength(PayrollPeriod.CancelReasonMaxLength);
        builder.ToTable(t =>
        {
            t.HasCheckConstraint("CK_PayrollPayments_Method", "[Method] IN ('bank','cash')");
            t.HasCheckConstraint("CK_PayrollPayments_Status", "[Status] IN ('active','cancelled')");
        });

        builder.HasOne<PayrollPeriod>().WithMany().HasForeignKey(p => new { p.TenantId, p.PeriodId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(p => new { p.TenantId, p.PeriodId, p.Status }).HasDatabaseName("IX_PayrollPayments_Period");
    }
}

internal sealed class PayrollPaymentLineConfiguration : IEntityTypeConfiguration<PayrollPaymentLine>
{
    public void Configure(EntityTypeBuilder<PayrollPaymentLine> builder)
    {
        HrCompanyTables.ConfigureCommon(builder, "PayrollPaymentLines");
        builder.Property(l => l.Amount).HasPrecision(18, 2);
        builder.ToTable(t => t.HasCheckConstraint("CK_PayrollPaymentLines_Amount", "[Amount] > 0"));

        builder.HasOne<PayrollPayment>().WithMany().HasForeignKey(l => new { l.TenantId, l.PaymentId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<PayrollLine>().WithMany().HasForeignKey(l => new { l.TenantId, l.PayrollLineId })
            .HasPrincipalKey(p => new { p.TenantId, p.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(l => new { l.TenantId, l.PaymentId, l.PayrollLineId }).IsUnique().HasDatabaseName("UX_PayrollPaymentLines_PaymentLine");
        builder.HasIndex(l => new { l.TenantId, l.PeriodId }).HasDatabaseName("IX_PayrollPaymentLines_Period");
    }
}
