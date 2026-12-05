using Modulix.Core.Contracts.Modules;
using Modulix.Core.Modules;
using Modulix.Modules.Accounting.Domain;
using Modulix.Shared.Accounting;

namespace Modulix.Modules.Accounting.Tests;

/// <summary>
/// Muhasebe dilim 1–2 (veritabanı gerektirmez): fatura tutar hesabı (satır iskontosu, KDV hariç fiyat, satır düzeyinde yuvarlama), kesim ve
/// iptal kuralları, modül kaydı (izinler, rol şablonları, şirket başına seri, bölümler) ve arayüzün kullandığı anahtarların sunucuyla aynılığı.
/// </summary>
public class AccountingRulesTests
{
    private static readonly IModule Module = new AccountingModule();
    private static readonly DateOnly Today = new(2026, 12, 5);

    [Fact]
    public void Totals_apply_the_line_discount_before_tax_and_round_each_line()
    {
        InvoiceTotals totals = InvoiceCalculator.Calculate(
        [
            new InvoiceLineInput(3m, 1000m, 10m, 20m),
            new InvoiceLineInput(2m, 49.995m, 0m, 10m),
            new InvoiceLineInput(1m, 0m, 0m, 0m),
        ]);

        Assert.Equal((2700m, 540m, 3240m), (totals.Lines[0].Net, totals.Lines[0].Tax, totals.Lines[0].Gross));
        Assert.Equal((99.99m, 10m, 109.99m), (totals.Lines[1].Net, totals.Lines[1].Tax, totals.Lines[1].Gross));
        Assert.Equal((2799.99m, 550m, 3349.99m), (totals.Net, totals.Tax, totals.Gross));
        Assert.Equal(totals.Lines.Sum(l => l.Gross), totals.Gross);
        Assert.Equal(4800m, InvoiceCalculator.ToLocal(120m, 40m));
        Assert.Equal(0.01m, InvoiceCalculator.ToLocal(0.005m, 1m));
    }

    [Fact]
    public void Only_a_draft_with_lines_dated_this_year_and_not_in_the_future_can_be_issued()
    {
        Assert.Null(InvoiceRules.CanIssue(Invoice.Statuses.Draft, 1, Today, Today));
        Assert.Equal("status", InvoiceRules.CanIssue(Invoice.Statuses.Issued, 1, Today, Today)?.Field);
        Assert.Equal("lines", InvoiceRules.CanIssue(Invoice.Statuses.Draft, 0, Today, Today)?.Field);
        Assert.Equal(AccountingMessages.Invoice.DateInFuture.Key, InvoiceRules.CanIssue(Invoice.Statuses.Draft, 1, Today.AddDays(1), Today)?.Message.Key);
        Assert.Equal(AccountingMessages.Invoice.DateOtherYear.Key, InvoiceRules.CanIssue(Invoice.Statuses.Draft, 1, new DateOnly(2025, 12, 31), Today)?.Message.Key);
        Assert.True(InvoiceRules.IsEditable(Invoice.Statuses.Draft));
        Assert.False(InvoiceRules.IsEditable(Invoice.Statuses.Issued));
        Assert.False(InvoiceRules.IsEditable(Invoice.Statuses.Cancelled));
    }

    [Fact]
    public void Only_an_issued_invoice_is_cancelled_and_the_reason_is_required()
    {
        Assert.Null(InvoiceRules.CanCancel(Invoice.Statuses.Issued, "Yanlış cari"));
        Assert.Equal(AccountingMessages.Invoice.DraftNotCancellable.Key, InvoiceRules.CanCancel(Invoice.Statuses.Draft, "Gereksiz")?.Message.Key);
        Assert.Equal(AccountingMessages.Invoice.AlreadyCancelled.Key, InvoiceRules.CanCancel(Invoice.Statuses.Cancelled, "Tekrar")?.Message.Key);
        Assert.Equal("reason", InvoiceRules.CanCancel(Invoice.Statuses.Issued, "  ")?.Field);
        Assert.Equal("reason", InvoiceRules.CanCancel(Invoice.Statuses.Issued, new string('x', Invoice.ReasonMaxLength + 1))?.Field);
    }

    [Fact]
    public void Payment_is_allocated_to_open_invoices_in_the_given_order_and_the_rest_stays_as_an_advance()
    {
        Guid first = Guid.NewGuid(), second = Guid.NewGuid(), third = Guid.NewGuid();
        Dictionary<Guid, decimal> plan = PaymentRules.AutoAllocate(150m, [(first, 100m), (Guid.NewGuid(), 0m), (second, 80m), (third, 40m)]);
        Assert.Equal([(first, 100m), (second, 50m)], plan.Select(p => (p.Key, p.Value)));

        Dictionary<Guid, decimal> advance = PaymentRules.AutoAllocate(500m, [(first, 100m), (second, 80m)]);
        Assert.Equal(180m, advance.Values.Sum());
        Assert.Empty(PaymentRules.AutoAllocate(100m, []));
    }

    [Fact]
    public void Only_a_recorded_payment_is_cancelled_with_a_reason_and_the_invoice_payment_status_follows_the_paid_amount()
    {
        Assert.Null(PaymentRules.CanCancel(Payment.Statuses.Recorded, "Mükerrer"));
        Assert.Equal(AccountingMessages.Payment.AlreadyCancelled.Key, PaymentRules.CanCancel(Payment.Statuses.Cancelled, "Tekrar")?.Message.Key);
        Assert.Equal("reason", PaymentRules.CanCancel(Payment.Statuses.Recorded, " ")?.Field);

        Assert.Null(InvoiceRules.PaymentStatus(Invoice.Statuses.Draft, 120m, 0m));
        Assert.Null(InvoiceRules.PaymentStatus(Invoice.Statuses.Cancelled, 120m, 0m));
        Assert.Equal("unpaid", InvoiceRules.PaymentStatus(Invoice.Statuses.Issued, 120m, 0m));
        Assert.Equal("partial", InvoiceRules.PaymentStatus(Invoice.Statuses.Issued, 120m, 20m));
        Assert.Equal("paid", InvoiceRules.PaymentStatus(Invoice.Statuses.Issued, 120m, 120m));
        Assert.Equal("paid", InvoiceRules.PaymentStatus(Invoice.Statuses.Issued, 0m, 0m));
    }

    [Fact]
    public void Tax_rates_are_the_turkish_vat_rates_and_the_ui_uses_the_same_list()
    {
        Assert.Equal([0m, 1m, 10m, 20m], InvoiceRules.TaxRates);
        Assert.Equal(InvoiceRules.TaxRates, AccountingAccess.TaxRates);
        Assert.False(InvoiceRules.IsValidTaxRate(18m));
        Assert.Equal(Invoice.MaxLines, AccountingAccess.MaxLines);
    }

    [Fact]
    public void Catalog_with_only_core_and_accounting_registers_the_module_with_a_per_company_sales_series()
    {
        ModuleCatalog catalog = ModuleCatalog.Create(new AccountingModule());

        Assert.Equal(["accounting", "core"], catalog.Modules.Select(m => m.Key).Order(StringComparer.Ordinal));
        Modulix.Core.Contracts.Numbering.NumberSeriesDefinition series = catalog.FindNumberSeries(AccountingModule.SalesInvoiceNumberSeries)!;
        Assert.True(series.PerCompany);
        Assert.Equal("SF-2026-00001", series.Format(1, 2026));
        Assert.Equal("TH-2026-00001", catalog.FindNumberSeries(AccountingModule.ReceiptNumberSeries)!.Format(1, 2026));
        Assert.Equal("OD-2026-00001", catalog.FindNumberSeries(AccountingModule.DisbursementNumberSeries)!.Format(1, 2026));
        Assert.True(catalog.FindNumberSeries(AccountingModule.ReceiptNumberSeries)!.PerCompany);
        Assert.True(catalog.FindNumberSeries(AccountingModule.DisbursementNumberSeries)!.PerCompany);
        Assert.Equal(
            [AccountingModule.Features.SalesInvoices, AccountingModule.Features.PurchaseInvoices],
            Module.OptionalFeatures.Select(f => f.Key));
        Assert.Equal(
            [AccountingModule.Features.SalesInvoices, AccountingModule.Features.PurchaseInvoices],
            [AccountingAccess.SalesInvoicesFeature, AccountingAccess.PurchaseInvoicesFeature]);
    }

    [Fact]
    public void Permissions_and_role_templates_belong_to_the_module_and_the_clerk_cannot_issue_or_cancel()
    {
        HashSet<string> own = Module.Permissions.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);

        Assert.All(own, key => Assert.StartsWith(AccountingModule.ModuleKey + ".", key, StringComparison.Ordinal));
        Assert.All(Module.RoleTemplates, template =>
        {
            Assert.StartsWith(AccountingModule.ModuleKey + ".", template.Key, StringComparison.Ordinal);
            Assert.All(template.Permissions, permission => Assert.Contains(permission, own));
        });

        RoleTemplate clerk = Assert.Single(Module.RoleTemplates, t => t.Key == "accounting.clerk");
        Assert.DoesNotContain(clerk.Permissions, p => p.EndsWith(".issue", StringComparison.Ordinal) || p.EndsWith(".cancel", StringComparison.Ordinal));
    }

    [Fact]
    public void Ui_keys_match_the_server_module()
    {
        Assert.Equal(AccountingModule.ModuleKey, AccountingAccess.ModuleKey);
        Assert.Equal(
            [
                AccountingModule.Permissions.AccountsRead, AccountingModule.Permissions.AccountsWrite,
                AccountingModule.Permissions.SalesInvoicesRead, AccountingModule.Permissions.SalesInvoicesWrite,
                AccountingModule.Permissions.SalesInvoicesIssue, AccountingModule.Permissions.SalesInvoicesCancel,
                AccountingModule.Permissions.PurchaseInvoicesRead, AccountingModule.Permissions.PurchaseInvoicesWrite,
                AccountingModule.Permissions.PurchaseInvoicesIssue, AccountingModule.Permissions.PurchaseInvoicesCancel,
                AccountingModule.Permissions.ReceiptsRead, AccountingModule.Permissions.ReceiptsWrite, AccountingModule.Permissions.ReceiptsCancel,
                AccountingModule.Permissions.DisbursementsRead, AccountingModule.Permissions.DisbursementsWrite, AccountingModule.Permissions.DisbursementsCancel,
            ],
            [
                AccountingAccess.AccountsRead, AccountingAccess.AccountsWrite,
                AccountingAccess.SalesInvoicesRead, AccountingAccess.SalesInvoicesWrite,
                AccountingAccess.SalesInvoicesIssue, AccountingAccess.SalesInvoicesCancel,
                AccountingAccess.PurchaseInvoicesRead, AccountingAccess.PurchaseInvoicesWrite,
                AccountingAccess.PurchaseInvoicesIssue, AccountingAccess.PurchaseInvoicesCancel,
                AccountingAccess.ReceiptsRead, AccountingAccess.ReceiptsWrite, AccountingAccess.ReceiptsCancel,
                AccountingAccess.DisbursementsRead, AccountingAccess.DisbursementsWrite, AccountingAccess.DisbursementsCancel,
            ]);
        Assert.Equal(
            [
                AccountingModule.Entities.Account, AccountingModule.Entities.SalesInvoice, AccountingModule.Entities.PurchaseInvoice,
                AccountingModule.Entities.Receipt, AccountingModule.Entities.Disbursement,
            ],
            [
                AccountingAccess.AccountEntityKey, AccountingAccess.SalesInvoiceEntityKey, AccountingAccess.PurchaseInvoiceEntityKey,
                AccountingAccess.ReceiptEntityKey, AccountingAccess.DisbursementEntityKey,
            ]);
        Assert.Equal(
            [
                AccountingLookupDefinitions.AccountParty, AccountingLookupDefinitions.SalesInvoiceAccount, AccountingLookupDefinitions.SalesInvoiceOwner,
                AccountingLookupDefinitions.PurchaseInvoiceAccount, AccountingLookupDefinitions.PurchaseInvoiceOwner,
                AccountingLookupDefinitions.ReceiptAccount, AccountingLookupDefinitions.ReceiptOwner,
                AccountingLookupDefinitions.DisbursementAccount, AccountingLookupDefinitions.DisbursementOwner,
            ],
            [
                AccountingAccess.AccountPartyLookup, AccountingAccess.SalesInvoiceAccountLookup, AccountingAccess.SalesInvoiceOwnerLookup,
                AccountingAccess.PurchaseInvoiceAccountLookup, AccountingAccess.PurchaseInvoiceOwnerLookup,
                AccountingAccess.ReceiptAccountLookup, AccountingAccess.ReceiptOwnerLookup,
                AccountingAccess.DisbursementAccountLookup, AccountingAccess.DisbursementOwnerLookup,
            ]);
    }

    [Fact]
    public void Default_forms_have_several_tabs_and_keep_identity_on_the_first_tab()
    {
        Assert.Equal(
            [
                AccountingModule.Entities.Account, AccountingModule.Entities.SalesInvoice, AccountingModule.Entities.PurchaseInvoice,
                AccountingModule.Entities.Receipt, AccountingModule.Entities.Disbursement,
            ],
            AccountingForms.All.Select(f => f.EntityKey));
        foreach (FormDefinition form in AccountingForms.All)
        {
            Assert.True(form.Tabs.Count >= 2, form.EntityKey);
            Assert.Equal("genel", form.Tabs[0].Key);
            Assert.All(form.Tabs, tab => Assert.Contains(form.Sections, s => s.Tab == tab.Key));
            Assert.Contains(form.Sections, s => s.Key == FormDefinition.ExtrasSection);
            HashSet<string> firstTab = form.Sections.Where(s => s.Tab == form.Tabs[0].Key).Select(s => s.Key).ToHashSet();
            Assert.All(form.Fields.Where(f => f is { Required: true, Fixed: true }), f => Assert.Contains(f.Section, firstTab));
            Assert.All(form.Fields, f => Assert.Contains(f.Span, FormSpans.Allowed));
            Assert.Contains(form.EntityKey, Module.CustomizableEntities.Select(c => c.EntityKey));
        }
    }
}
