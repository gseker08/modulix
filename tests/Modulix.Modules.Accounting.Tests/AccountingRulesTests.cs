using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Pricing;
using Modulix.Core.Modules;
using Modulix.Modules.Accounting.Domain;
using Modulix.Shared.Accounting;

namespace Modulix.Modules.Accounting.Tests;

/// <summary>
/// Muhasebe dilim 1–3 (veritabanı gerektirmez): fatura tutar hesabı (satır iskontosu, KDV hariç fiyat, satır düzeyinde yuvarlama), kesim ve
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
        Assert.Equal(JournalEntry.MaxLines, AccountingAccess.MaxJournalLines);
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
        Assert.Equal("YF-2026-00001", catalog.FindNumberSeries(AccountingModule.JournalNumberSeries)!.Format(1, 2026));
        Assert.True(catalog.FindNumberSeries(AccountingModule.JournalNumberSeries)!.PerCompany);
        Assert.Equal("MI-2026-00001", catalog.FindNumberSeries(AccountingModule.SalesRefundNumberSeries)!.Format(1, 2026));
        Assert.Equal("TI-2026-00001", catalog.FindNumberSeries(AccountingModule.PurchaseRefundNumberSeries)!.Format(1, 2026));
        Assert.True(catalog.FindNumberSeries(AccountingModule.SalesRefundNumberSeries)!.PerCompany);
        Assert.True(catalog.FindNumberSeries(AccountingModule.PurchaseRefundNumberSeries)!.PerCompany);
        Assert.Equal(
            [AccountingModule.Features.SalesInvoices, AccountingModule.Features.PurchaseInvoices,
                AccountingModule.Features.SalesReturns, AccountingModule.Features.PurchaseReturns, AccountingModule.Features.GeneralLedger,
                AccountingModule.Features.EDocuments],
            Module.OptionalFeatures.Select(f => f.Key));
        Assert.Equal(
            [AccountingModule.Features.SalesInvoices, AccountingModule.Features.PurchaseInvoices, AccountingModule.Features.SalesReturns, AccountingModule.Features.PurchaseReturns, AccountingModule.Features.GeneralLedger,
                AccountingModule.Features.EDocuments],
            [AccountingAccess.SalesInvoicesFeature, AccountingAccess.PurchaseInvoicesFeature, AccountingAccess.SalesReturnsFeature, AccountingAccess.PurchaseReturnsFeature, AccountingAccess.GeneralLedgerFeature,
                AccountingAccess.EDocumentsFeature]);
    }

    [Fact]
    public void Return_remaining_quantity_follows_previous_returns_and_a_full_return_matches_the_original_totals_without_rounding_drift()
    {
        // 3 x 33,33 + %20 KDV: asıl kalem net 99,99, KDV 20,00 (yuvarlanmış), brüt 119,99.
        InvoiceTotals original = InvoiceCalculator.Calculate([new InvoiceLineInput(3m, 33.33m, 0m, 20m)]);
        ReturnOriginalLine line = new(3m, 33.33m, 0m, 20m, original.Lines[0].Net, original.Lines[0].Tax, original.Lines[0].Gross);

        Assert.Equal(3m, ReturnRules.Remaining(line, ReturnedSoFar.None));
        Assert.False(ReturnRules.ExceedsRemaining(line, ReturnedSoFar.None, 3m));
        Assert.True(ReturnRules.ExceedsRemaining(line, ReturnedSoFar.None, 3.01m));

        // Önce 1 adet iade: tutar tek kalemden hesaplanır.
        LineAmounts first = ReturnRules.Amounts(line, ReturnedSoFar.None, 1m);
        ReturnedSoFar afterFirst = new(1m, first.Net, first.Tax, first.Gross);
        Assert.Equal(2m, ReturnRules.Remaining(line, afterFirst));
        Assert.True(ReturnRules.ExceedsRemaining(line, afterFirst, 2.5m));

        // Kalanın tamamı: tutar asıl toplamdan önceki iadeler düşülerek bulunur; iki iade asıl toplamla birebir eşittir.
        LineAmounts rest = ReturnRules.Amounts(line, afterFirst, 2m);
        Assert.Equal(original.Lines[0].Net, first.Net + rest.Net);
        Assert.Equal(original.Lines[0].Tax, first.Tax + rest.Tax);
        Assert.Equal(original.Lines[0].Gross, first.Gross + rest.Gross);
        Assert.Equal(0m, ReturnRules.Remaining(line, new ReturnedSoFar(3m, original.Lines[0].Net, original.Lines[0].Tax, original.Lines[0].Gross)));

        Assert.False(ReturnRules.ExceedsOriginalTotal(100m, 40m, 60m));
        Assert.True(ReturnRules.ExceedsOriginalTotal(100m, 40m, 60.01m));
    }

    [Fact]
    public void Return_amounts_reduce_the_open_amount_and_the_balance_sign_is_negative_for_sales_returns_and_positive_for_purchase_returns()
    {
        Invoice invoice = new() { Kind = Invoice.Kinds.Sales, Status = Invoice.Statuses.Issued, GrossTotal = 1000m, PaidAmount = 300m, ReturnedAmount = 200m };
        Assert.Equal(500m, invoice.OpenAmount);
        invoice.ReturnedAmount = 900m;
        Assert.Equal(0m, invoice.OpenAmount);

        // Tahsilat ve iade birlikte toplamı karşılayınca ödeme durumu "ödendi" olur.
        Assert.Equal(InvoiceRules.PaymentStatuses.Partial, InvoiceRules.PaymentStatus(Invoice.Statuses.Issued, 1000m, 300m, 200m));
        Assert.Equal(InvoiceRules.PaymentStatuses.Paid, InvoiceRules.PaymentStatus(Invoice.Statuses.Issued, 1000m, 300m, 700m));
        Assert.Equal(InvoiceRules.PaymentStatuses.Paid, InvoiceRules.PaymentStatus(Invoice.Statuses.Issued, 1000m, 0m, 1000m));

        // İade belgesinin kendi açık tutarı yoktur.
        Assert.Equal(0m, new Invoice { Kind = Invoice.Kinds.SalesReturn, Status = Invoice.Statuses.Issued, GrossTotal = 50m }.OpenAmount);

        Assert.Equal(1, InvoiceRules.BalanceSign(Invoice.Kinds.Sales));
        Assert.Equal(-1, InvoiceRules.BalanceSign(Invoice.Kinds.Purchase));
        Assert.Equal(-1, InvoiceRules.BalanceSign(Invoice.Kinds.SalesReturn));
        Assert.Equal(1, InvoiceRules.BalanceSign(Invoice.Kinds.PurchaseReturn));
        Assert.Equal(Invoice.Kinds.Sales, InvoiceRules.OriginalKindOf(Invoice.Kinds.SalesReturn));
        Assert.Equal(Invoice.Kinds.Purchase, InvoiceRules.OriginalKindOf(Invoice.Kinds.PurchaseReturn));
        Assert.True(InvoiceRules.IsReturnKind(Invoice.Kinds.PurchaseReturn));
        Assert.False(InvoiceRules.IsReturnKind(Invoice.Kinds.Sales));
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
        Assert.DoesNotContain(clerk.Permissions, p => p.EndsWith(".issue", StringComparison.Ordinal) || p.EndsWith(".cancel", StringComparison.Ordinal)
            || p.EndsWith(".post", StringComparison.Ordinal) || p.EndsWith(".reverse", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(1200, 1200, 300, 300, 0, 0, 300)] // tam ödenmiş fatura: iadenin tamamı
    [InlineData(1200, 1200, 300, 300, 100, 100, 200)] // kısmi geri ödemeden sonra kalan
    [InlineData(1200, 1000, 300, 300, 0, 0, 100)] // kısmi ödenmiş: yalnız fazla ödeme
    [InlineData(1200, 0, 300, 300, 0, 0, 0)] // ödenmemiş fatura: yok
    [InlineData(1200, 1000, 600, 300, 0, 300, 100)] // kardeş iadeler aynı fazlayı paylaşır
    [InlineData(1200, 1000, 600, 300, 0, 400, 0)]
    public void Refundable_amount_is_limited_by_the_return_and_by_the_surplus_shared_with_sibling_returns(
        int gross, int paid, int returned, int returnGross, int refundedOnReturn, int refundedOnOriginal, int expected)
    {
        decimal surplus = RefundRules.Surplus(gross, paid, returned);
        Assert.Equal(expected, RefundRules.Refundable(returnGross, refundedOnReturn, surplus, refundedOnOriginal));
    }

    [Fact]
    public void Refundable_amount_keeps_kurus_precision()
    {
        decimal surplus = RefundRules.Surplus(119.99m, 100m, 39.99m);
        Assert.Equal(20m, surplus);
        Assert.Equal(19.99m, RefundRules.Refundable(39.99m, 0m, surplus, 0.01m));
        Assert.Equal(0.01m, RefundRules.Refundable(39.99m, 39.98m, 100m, 39.98m));
    }

    [Theory]
    [InlineData(Payment.Kinds.Receipt, false, false, false, "receipt")]
    [InlineData(Payment.Kinds.Disbursement, true, true, false, "disbursement")]
    [InlineData(Payment.Kinds.SalesRefund, true, false, true, "sales-refund")]
    [InlineData(Payment.Kinds.PurchaseRefund, false, true, true, "purchase-refund")]
    public void Payment_kinds_decide_direction_side_and_journal_source(string kind, bool moneyOut, bool supplierSide, bool refund, string source)
    {
        Assert.Equal((moneyOut, supplierSide, refund), (Payment.Kinds.IsMoneyOut(kind), Payment.Kinds.IsSupplierSide(kind), Payment.Kinds.IsRefund(kind)));
        Assert.Equal(source, JournalEntry.Sources.OfPayment(kind));
        Assert.Contains(source, JournalEntry.Sources.All);
    }

    [Fact]
    public void An_unknown_payment_kind_is_an_error()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Payment.Kinds.IsMoneyOut("x"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Payment.Kinds.IsSupplierSide("x"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Payment.Kinds.IsRefund("x"));
        Assert.Throws<ArgumentOutOfRangeException>(() => JournalEntry.Sources.OfPayment("x"));
    }

    [Fact]
    public void Refund_permissions_follow_the_role_templates_and_forms_have_the_payment_layout()
    {
        string[] read = [AccountingModule.Permissions.SalesRefundsRead, AccountingModule.Permissions.PurchaseRefundsRead];
        string[] write = [AccountingModule.Permissions.SalesRefundsWrite, AccountingModule.Permissions.PurchaseRefundsWrite];
        string[] cancel = [AccountingModule.Permissions.SalesRefundsCancel, AccountingModule.Permissions.PurchaseRefundsCancel];
        IReadOnlyList<string> Of(string key) => Module.RoleTemplates.Single(t => t.Key == key).Permissions;

        Assert.All(read.Concat(write).Concat(cancel), p => Assert.Contains(p, Of("accounting.accountant")));
        Assert.All(read.Concat(write), p => Assert.Contains(p, Of("accounting.clerk")));
        Assert.All(cancel, p => Assert.DoesNotContain(p, Of("accounting.clerk")));
        Assert.All(read, p => Assert.Contains(p, Of("accounting.viewer")));
        Assert.All(write.Concat(cancel), p => Assert.DoesNotContain(p, Of("accounting.viewer")));

        string[] Keys(string entity) => [.. AccountingForms.All.Single(f => f.EntityKey == entity).Fields.Select(f => f.Key)];
        Assert.Equal(Keys(AccountingModule.Entities.Receipt), Keys(AccountingModule.Entities.SalesRefund));
        Assert.Equal(Keys(AccountingModule.Entities.Receipt), Keys(AccountingModule.Entities.PurchaseRefund));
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
                AccountingModule.Permissions.SalesRefundsRead, AccountingModule.Permissions.SalesRefundsWrite, AccountingModule.Permissions.SalesRefundsCancel,
                AccountingModule.Permissions.PurchaseRefundsRead, AccountingModule.Permissions.PurchaseRefundsWrite, AccountingModule.Permissions.PurchaseRefundsCancel,
                AccountingModule.Permissions.LedgerRead, AccountingModule.Permissions.LedgerWrite, AccountingModule.Permissions.JournalRead,
                AccountingModule.Permissions.JournalWrite, AccountingModule.Permissions.JournalPost, AccountingModule.Permissions.JournalReverse,
            ],
            [
                AccountingAccess.AccountsRead, AccountingAccess.AccountsWrite,
                AccountingAccess.SalesInvoicesRead, AccountingAccess.SalesInvoicesWrite,
                AccountingAccess.SalesInvoicesIssue, AccountingAccess.SalesInvoicesCancel,
                AccountingAccess.PurchaseInvoicesRead, AccountingAccess.PurchaseInvoicesWrite,
                AccountingAccess.PurchaseInvoicesIssue, AccountingAccess.PurchaseInvoicesCancel,
                AccountingAccess.ReceiptsRead, AccountingAccess.ReceiptsWrite, AccountingAccess.ReceiptsCancel,
                AccountingAccess.DisbursementsRead, AccountingAccess.DisbursementsWrite, AccountingAccess.DisbursementsCancel,
                AccountingAccess.SalesRefundsRead, AccountingAccess.SalesRefundsWrite, AccountingAccess.SalesRefundsCancel,
                AccountingAccess.PurchaseRefundsRead, AccountingAccess.PurchaseRefundsWrite, AccountingAccess.PurchaseRefundsCancel,
                AccountingAccess.LedgerRead, AccountingAccess.LedgerWrite, AccountingAccess.JournalRead,
                AccountingAccess.JournalWrite, AccountingAccess.JournalPost, AccountingAccess.JournalReverse,
            ]);
        Assert.Equal(
            [
                AccountingModule.Entities.Account, AccountingModule.Entities.SalesInvoice, AccountingModule.Entities.PurchaseInvoice,
                AccountingModule.Entities.SalesReturn, AccountingModule.Entities.PurchaseReturn, AccountingModule.Entities.Receipt, AccountingModule.Entities.Disbursement,
                AccountingModule.Entities.SalesRefund, AccountingModule.Entities.PurchaseRefund,
                AccountingModule.Entities.LedgerAccount, AccountingModule.Entities.JournalEntry,
            ],
            [
                AccountingAccess.AccountEntityKey, AccountingAccess.SalesInvoiceEntityKey, AccountingAccess.PurchaseInvoiceEntityKey,
                AccountingAccess.SalesReturnEntityKey, AccountingAccess.PurchaseReturnEntityKey,
                AccountingAccess.ReceiptEntityKey, AccountingAccess.DisbursementEntityKey,
                AccountingAccess.SalesRefundEntityKey, AccountingAccess.PurchaseRefundEntityKey,
                AccountingAccess.LedgerAccountEntityKey, AccountingAccess.JournalEntryEntityKey,
            ]);
        Assert.Equal(
            [
                AccountingLookupDefinitions.AccountParty, AccountingLookupDefinitions.SalesInvoiceAccount, AccountingLookupDefinitions.SalesInvoiceOwner,
                AccountingLookupDefinitions.PurchaseInvoiceAccount, AccountingLookupDefinitions.PurchaseInvoiceOwner,
                AccountingLookupDefinitions.ReceiptAccount, AccountingLookupDefinitions.ReceiptOwner,
                AccountingLookupDefinitions.DisbursementAccount, AccountingLookupDefinitions.DisbursementOwner,
                AccountingLookupDefinitions.SalesRefundAccount, AccountingLookupDefinitions.SalesRefundOwner,
                AccountingLookupDefinitions.PurchaseRefundAccount, AccountingLookupDefinitions.PurchaseRefundOwner,
            ],
            [
                AccountingAccess.AccountPartyLookup, AccountingAccess.SalesInvoiceAccountLookup, AccountingAccess.SalesInvoiceOwnerLookup,
                AccountingAccess.PurchaseInvoiceAccountLookup, AccountingAccess.PurchaseInvoiceOwnerLookup,
                AccountingAccess.ReceiptAccountLookup, AccountingAccess.ReceiptOwnerLookup,
                AccountingAccess.DisbursementAccountLookup, AccountingAccess.DisbursementOwnerLookup,
                AccountingAccess.SalesRefundAccountLookup, AccountingAccess.SalesRefundOwnerLookup,
                AccountingAccess.PurchaseRefundAccountLookup, AccountingAccess.PurchaseRefundOwnerLookup,
            ]);
    }

    [Fact]
    public void Default_forms_have_several_tabs_and_keep_identity_on_the_first_tab()
    {
        Assert.Equal(
            [
                AccountingModule.Entities.Account, AccountingModule.Entities.SalesInvoice, AccountingModule.Entities.PurchaseInvoice,
                AccountingModule.Entities.SalesReturn, AccountingModule.Entities.PurchaseReturn, AccountingModule.Entities.Receipt, AccountingModule.Entities.Disbursement,
                AccountingModule.Entities.SalesRefund, AccountingModule.Entities.PurchaseRefund,
                AccountingModule.Entities.LedgerAccount, AccountingModule.Entities.JournalEntry,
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

    [Fact]
    public void Only_a_balanced_draft_with_two_one_sided_lines_not_in_the_future_can_be_posted()
    {
        Assert.Null(JournalRules.CanPost(JournalEntry.Statuses.Draft, [(100m, 0m), (0m, 60m), (0m, 40m)], Today, Today));
        Assert.Equal(AccountingMessages.Journal.NotDraft.Key, JournalRules.CanPost(JournalEntry.Statuses.Posted, [(1m, 0m), (0m, 1m)], Today, Today)?.Message.Key);
        Assert.Equal(AccountingMessages.Journal.TooFewLines.Key, JournalRules.CanPost(JournalEntry.Statuses.Draft, [(0m, 0m)], Today, Today)?.Message.Key);
        Assert.Equal(AccountingMessages.Journal.LineSide.Key, JournalRules.CanPost(JournalEntry.Statuses.Draft, [(1m, 1m), (0m, 0m)], Today, Today)?.Message.Key);
        Assert.Equal(AccountingMessages.Journal.Unbalanced(0m, 0m).Key, JournalRules.CanPost(JournalEntry.Statuses.Draft, [(100m, 0m), (0m, 99.99m)], Today, Today)?.Message.Key);
        Assert.Equal("entryDate", JournalRules.CanPost(JournalEntry.Statuses.Draft, [(1m, 0m), (0m, 1m)], Today.AddDays(1), Today)?.Field);
        Assert.False(JournalRules.IsOneSided(-1m, 0m));
        Assert.True(JournalRules.IsOneSided(0m, 0.01m));
    }

    [Fact]
    public void Only_a_posted_original_entry_is_reversed_with_a_reason()
    {
        Assert.Null(JournalRules.CanReverse(JournalEntry.Statuses.Posted, null, "Yanlış hesap"));
        Assert.Equal(AccountingMessages.Journal.NotPosted.Key, JournalRules.CanReverse(JournalEntry.Statuses.Draft, null, "Yanlış")?.Message.Key);
        Assert.Equal(AccountingMessages.Journal.NotPosted.Key, JournalRules.CanReverse(JournalEntry.Statuses.Reversed, null, "Tekrar")?.Message.Key);
        Assert.Equal(AccountingMessages.Journal.ReversalNotReversible.Key, JournalRules.CanReverse(JournalEntry.Statuses.Posted, Guid.NewGuid(), "Geri")?.Message.Key);
        Assert.Equal("reason", JournalRules.CanReverse(JournalEntry.Statuses.Posted, null, "x")?.Field);
    }

    [Fact]
    public void Tdhp_template_has_unique_valid_codes_and_covers_the_default_mapping()
    {
        System.Text.RegularExpressions.Regex pattern = new(LedgerAccount.CodePattern);
        Assert.All(LedgerTemplate.Tdhp, a => Assert.Matches(pattern, a.Code));
        Assert.Equal(LedgerTemplate.Tdhp.Count, LedgerTemplate.Tdhp.Select(a => a.Code).Distinct().Count());
        Assert.DoesNotMatch(pattern, "12");
        Assert.DoesNotMatch(pattern, "120.");
        Assert.Matches(pattern, "120.01.003");

        JournalMapping map = JournalMapping.Default;
        HashSet<string> codes = [.. LedgerTemplate.Tdhp.Select(a => a.Code)];
        Assert.All(
            new[] { map.Receivable, map.Sales, map.SalesTax, map.Payable, map.Purchase, map.PurchaseTax, map.Cash, map.Bank, map.Card, map.CheckReceived, map.CheckGiven, map.Other },
            code => Assert.Contains(code, codes));
        Assert.Equal("101", map.CashAccountFor(Payment.Methods.Check, disbursement: false));
        Assert.Equal("103", map.CashAccountFor(Payment.Methods.Check, disbursement: true));
        Assert.Equal("100", map.CashAccountFor(Payment.Methods.Cash, disbursement: true));
    }
}
