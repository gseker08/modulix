using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Modulix.Core.Contracts.Currency;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Accounting;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Accounting.AccountingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Muhasebe dilim 4: satıştan ve alıştan iade faturası. Mutlu yol (kısmi ve tam iade, asıl faturada iade edilen/açık tutar, cari bakiye = ekstre
/// toplamı, alıştan iade numarası, otomatik fişler, dövizde asıl kur, iptalle geri alma), doğrulama (miktar aşımı, taslak/iptal faturaya iade,
/// belge numarası, iadesi olan faturanın iptali), tenant izolasyonu ve yetki (okuma/yazma/kesme/iptal ayrımı, satış izni alıştan iadeye yetmez).
/// </summary>
public class AccountingReturnTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Parties = "/api/records/core.party";
    private const string Accounts = "/api/records/" + AccountingAccess.AccountEntityKey;
    private const string Sales = "/api/records/" + AccountingAccess.SalesInvoiceEntityKey;
    private const string Purchases = "/api/records/" + AccountingAccess.PurchaseInvoiceEntityKey;
    private const string SalesReturns = "/api/records/" + AccountingAccess.SalesReturnEntityKey;
    private const string PurchaseReturns = "/api/records/" + AccountingAccess.PurchaseReturnEntityKey;
    private const string Ledger = "/api/records/" + AccountingAccess.LedgerAccountEntityKey;
    private const string Journal = "/api/records/" + AccountingAccess.JournalEntryEntityKey;
    private const string Rates = "/api/records/" + CurrencyEntities.ExchangeRate;

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).DateTime);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Year => Today.Year.ToString(CultureInfo.InvariantCulture);

    [Fact]
    public async Task Partial_and_full_sales_returns_reduce_the_original_open_amount_and_the_balance_equals_the_statement_and_cancelling_gives_it_back()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse account = await CreateAccountAsync(admin, "İade Müşterisi");

        // 10 x 100 (+%20) = 1200 ve 3 x 33,33 (+%20) = 119,99: toplam 1319,99.
        RecordResponse original = await IssueAsync(admin, "sales-invoices", await PostAsync(admin, Sales, new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["invoiceDate"] = Iso(Today),
            ["lines"] = new JsonArray(Line("Ürün A", 10m, 100m), Line("Ürün B", 3m, 33.33m)),
        }));
        Assert.Equal(1319.99m, original.Values["grossTotal"]!.GetValue<decimal>());
        Assert.Equal(1319.99m, await BalanceAsync(admin, account.Id));

        ReturnableLinesDto returnable = await ReturnableAsync(admin, "sales-invoices", original.Id);
        Assert.True(returnable.CanReturn);
        Assert.Equal([10m, 3m], returnable.Lines.Select(l => l.RemainingQuantity));
        Guid lineA = returnable.Lines[0].LineId;
        Guid lineB = returnable.Lines[1].LineId;

        // Kısmi iade: 4 adet A = 400 + 80 KDV = 480; müşteri belge numarası kesimde zorunludur (taslakta boş olabilir).
        RecordResponse undocumented = await PostAsync(admin, SalesReturns, ReturnValues(original.Id, [(lineA, 4m)], documentNo: null));
        ValidationProblemDetails noDocument = await ValidationProblemAsync(await admin.PostAsJsonAsync(
            $"/api/accounting/sales-returns/{undocumented.Id}/issue", new IssueInvoiceRequest(undocumented.Version)));
        Assert.True(noDocument.Errors.ContainsKey("supplierDocumentNo"));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{SalesReturns}/{undocumented.Id}?version={undocumented.Version}")).StatusCode);
        RecordResponse draft = await PostAsync(admin, SalesReturns, ReturnValues(original.Id, [(lineA, 4m)], "MIA-1"));
        Assert.Equal(("draft", 480m), (draft.Values["status"]!.GetValue<string>(), draft.Values["grossTotal"]!.GetValue<decimal>()));
        Assert.Equal(account.Id.ToString(), draft.Values["accountId"]!.GetValue<string>());
        Assert.Equal(1319.99m, await BalanceAsync(admin, account.Id));
        RecordResponse first = await IssueAsync(admin, "sales-returns", draft);
        Assert.Equal("issued", first.Values["status"]!.GetValue<string>());

        RecordResponse afterFirst = await GetAsync(admin, $"{Sales}/{original.Id}");
        Assert.Equal((480m, 839.99m), (afterFirst.Values["returnedAmount"]!.GetValue<decimal>(), afterFirst.Values["openAmount"]!.GetValue<decimal>()));
        Assert.Equal("partial", afterFirst.Values["paymentStatus"]!.GetValue<string>());
        Assert.Equal(839.99m, await BalanceAsync(admin, account.Id));
        AccountStatementDto statement = await StatementAsync(admin, account.Id);
        Assert.Equal(839.99m, statement.ClosingBalance);
        AccountStatementLineDto returnLine = Assert.Single(statement.Lines, l => l.DocumentType == "sales-return");
        Assert.Equal((480m, 0m), (returnLine.Credit, returnLine.Debit));

        // Kalan miktar düştü; aşan iade reddedilir.
        Assert.Equal([6m, 3m], (await ReturnableAsync(admin, "sales-invoices", original.Id)).Lines.Select(l => l.RemainingQuantity));
        ValidationProblemDetails exceeds = await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesReturns, new RecordWriteRequest(
            ReturnValues(original.Id, [(lineA, 7m)], "MIA-2"))));
        Assert.NotEmpty(exceeds.Errors);

        // Kesilmiş iadesi olan asıl fatura iptal edilemez.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{original.Id}/cancel",
            new CancelInvoiceRequest(afterFirst.Version, "İadesi var"))).StatusCode);

        // Aynı müşteri belge numarası ikinci iadede kullanılamaz.
        ValidationProblemDetails duplicate = await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesReturns, new RecordWriteRequest(
            ReturnValues(original.Id, [(lineA, 1m)], "MIA-1"))));
        Assert.True(duplicate.Errors.ContainsKey("supplierDocumentNo"));

        // Kalanın tamamı: tam iade asıl toplamla birebir kapanır (yuvarlama farkı kalmaz).
        RecordResponse second = await IssueAsync(admin, "sales-returns", await PostAsync(admin, SalesReturns,
            ReturnValues(original.Id, [(lineA, 6m), (lineB, 3m)], "MIA-2")));
        Assert.Equal(839.99m, second.Values["grossTotal"]!.GetValue<decimal>());
        RecordResponse full = await GetAsync(admin, $"{Sales}/{original.Id}");
        Assert.Equal((1319.99m, 0m, "paid"), (full.Values["returnedAmount"]!.GetValue<decimal>(), full.Values["openAmount"]!.GetValue<decimal>(),
            full.Values["paymentStatus"]!.GetValue<string>()));
        Assert.Equal(0m, await BalanceAsync(admin, account.Id));
        Assert.Equal(0m, (await StatementAsync(admin, account.Id)).ClosingBalance);
        Assert.False((await ReturnableAsync(admin, "sales-invoices", original.Id)).CanReturn);
        Assert.NotEmpty((await ValidationProblemAsync(await admin.PostAsJsonAsync(SalesReturns, new RecordWriteRequest(
            ReturnValues(original.Id, [(lineA, 1m)], "MIA-3"))))).Errors);

        // İptal gerekçe ister ve geri alır: iade edilen tutar ve bakiye eski haline döner.
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync($"/api/accounting/sales-returns/{second.Id}/cancel",
            new CancelInvoiceRequest(second.Version, " ")))).Errors.ContainsKey("reason"));
        HttpResponseMessage cancel = await admin.PostAsJsonAsync($"/api/accounting/sales-returns/{second.Id}/cancel", new CancelInvoiceRequest(second.Version, "Yanlış iade"));
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        RecordResponse reverted = await GetAsync(admin, $"{Sales}/{original.Id}");
        Assert.Equal((480m, 839.99m), (reverted.Values["returnedAmount"]!.GetValue<decimal>(), reverted.Values["openAmount"]!.GetValue<decimal>()));
        Assert.Equal(839.99m, await BalanceAsync(admin, account.Id));
        Assert.Equal(839.99m, (await StatementAsync(admin, account.Id)).ClosingBalance);
        Assert.Equal("cancelled", (await GetAsync(admin, $"{SalesReturns}/{second.Id}")).Values["status"]!.GetValue<string>());

        // Son iade de iptal edilince asıl fatura yeniden iptal edilebilir.
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/accounting/sales-returns/{first.Id}/cancel",
            new CancelInvoiceRequest((await GetAsync(admin, $"{SalesReturns}/{first.Id}")).Version, "Vazgeçildi"))).StatusCode);
        RecordResponse clean = await GetAsync(admin, $"{Sales}/{original.Id}");
        Assert.Equal(0m, clean.Values["returnedAmount"]!.GetValue<decimal>());
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{original.Id}/cancel",
            new CancelInvoiceRequest(clean.Version, "İade yok"))).StatusCode);
    }

    [Fact]
    public async Task Purchase_return_gets_a_series_number_posts_a_debit_line_and_draft_or_cancelled_invoices_cannot_be_returned()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse supplier = await CreateAccountAsync(admin, "İade Tedarikçisi", customer: false, supplier: true);

        RecordResponse draftPurchase = await PostAsync(admin, Purchases, new JsonObject
        {
            ["accountId"] = supplier.Id.ToString(), ["invoiceDate"] = Iso(Today), ["supplierDocumentNo"] = "ALIS-1",
            ["lines"] = new JsonArray(Line("Hammadde", 5m, 200m)),
        });

        // Taslak faturaya iade açılamaz.
        Assert.NotEmpty((await ValidationProblemAsync(await admin.PostAsJsonAsync(PurchaseReturns, new RecordWriteRequest(
            ReturnValues(draftPurchase.Id, [(Guid.NewGuid(), 1m)], null))))).Errors);
        Assert.False((await ReturnableAsync(admin, "purchase-invoices", draftPurchase.Id)).CanReturn);

        RecordResponse purchase = await IssueAsync(admin, "purchase-invoices", draftPurchase);
        Assert.Equal(-1200m, await BalanceAsync(admin, supplier.Id));
        Guid line = (await ReturnableAsync(admin, "purchase-invoices", purchase.Id)).Lines.Single().LineId;

        // Alıştan iade: tedarikçi belge numarası istenmez; seri numarası (IF-) kesimde verilir; tedarikçi borcu düşer, ekstrede borç satırı olur.
        RecordResponse draft = await PostAsync(admin, PurchaseReturns, ReturnValues(purchase.Id, [(line, 2m)], null));
        Assert.Null(draft.Values["number"]);
        RecordResponse issued = await IssueAsync(admin, "purchase-returns", draft);
        Assert.Equal($"IF-{Year}-00001", issued.Values["number"]!.GetValue<string>());
        Assert.Equal(480m, issued.Values["grossTotal"]!.GetValue<decimal>());
        Assert.Equal(-720m, await BalanceAsync(admin, supplier.Id));
        AccountStatementDto statement = await StatementAsync(admin, supplier.Id);
        Assert.Equal(-720m, statement.ClosingBalance);
        AccountStatementLineDto debit = Assert.Single(statement.Lines, l => l.DocumentType == "purchase-return");
        Assert.Equal((480m, 0m), (debit.Debit, debit.Credit));
        RecordResponse original = await GetAsync(admin, $"{Purchases}/{purchase.Id}");
        Assert.Equal(480m, original.Values["returnedAmount"]!.GetValue<decimal>());

        // Alıştan iadeyi iptal etmek bakiyeyi geri verir; iptal edilmiş faturaya iade açılamaz.
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/accounting/purchase-returns/{issued.Id}/cancel",
            new CancelInvoiceRequest(issued.Version, "Hatalı iade"))).StatusCode);
        Assert.Equal(-1200m, await BalanceAsync(admin, supplier.Id));
        RecordResponse current = await GetAsync(admin, $"{Purchases}/{purchase.Id}");
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/accounting/purchase-invoices/{purchase.Id}/cancel",
            new CancelInvoiceRequest(current.Version, "Fatura iptal"))).StatusCode);
        Assert.NotEmpty((await ValidationProblemAsync(await admin.PostAsJsonAsync(PurchaseReturns, new RecordWriteRequest(
            ReturnValues(purchase.Id, [(line, 1m)], null))))).Errors);
        Assert.False((await ReturnableAsync(admin, "purchase-invoices", purchase.Id)).CanReturn);
    }

    [Fact]
    public async Task Returns_post_reversible_journal_entries_and_a_foreign_currency_return_uses_the_original_exchange_rate()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await SetSettingAsync(admin, "accounting.journal.auto-post", "true");
        HttpResponseMessage template = await admin.PostAsJsonAsync("/api/accounting/ledger-accounts/load-template", new LoadLedgerTemplateRequest(null));
        Assert.True(template.StatusCode == HttpStatusCode.OK, await template.Content.ReadAsStringAsync());

        RecordResponse customer = await CreateAccountAsync(admin, "Fişli Müşteri");
        RecordResponse supplier = await CreateAccountAsync(admin, "Fişli Tedarikçi", customer: false, supplier: true);

        // Satıştan iade: 610 borç (net) + 391 borç (KDV) / 120 alacak (cari bağlı).
        RecordResponse sale = await IssueAsync(admin, "sales-invoices", await PostAsync(admin, Sales, new JsonObject
        {
            ["accountId"] = customer.Id.ToString(), ["invoiceDate"] = Iso(Today), ["lines"] = new JsonArray(Line("Ürün", 1m, 100m)),
        }));
        Guid saleLine = (await ReturnableAsync(admin, "sales-invoices", sale.Id)).Lines.Single().LineId;
        RecordResponse salesReturn = await IssueAsync(admin, "sales-returns", await PostAsync(admin, SalesReturns, ReturnValues(sale.Id, [(saleLine, 1m)], "MIA-9")));
        RecordResponse salesEntry = Assert.Single(await EntriesForAsync(admin, salesReturn.Id));
        Assert.Equal(("posted", "sales-return"), (salesEntry.Values["status"]!.GetValue<string>(), salesEntry.Values["source"]!.GetValue<string>()));
        Assert.Equal(
            [("120", 0m, 120m, customer.Id.ToString()), ("391", 20m, 0m, null), ("610", 100m, 0m, null)],
            salesEntry.Values["lines"]!.AsArray().Select(l => (l!["ledgerCode"]!.GetValue<string>(), l["debit"]!.GetValue<decimal>(), l["credit"]!.GetValue<decimal>(),
                l["accountId"]?.GetValue<string>())).OrderBy(l => l.Item1, StringComparer.Ordinal));

        // Alıştan iade: 320 borç (cari) / 153 + 191 alacak.
        RecordResponse purchase = await IssueAsync(admin, "purchase-invoices", await PostAsync(admin, Purchases, new JsonObject
        {
            ["accountId"] = supplier.Id.ToString(), ["invoiceDate"] = Iso(Today), ["supplierDocumentNo"] = "ALIS-7", ["lines"] = new JsonArray(Line("Mal", 1m, 200m)),
        }));
        Guid purchaseLine = (await ReturnableAsync(admin, "purchase-invoices", purchase.Id)).Lines.Single().LineId;
        RecordResponse purchaseReturn = await IssueAsync(admin, "purchase-returns", await PostAsync(admin, PurchaseReturns, ReturnValues(purchase.Id, [(purchaseLine, 1m)], null)));
        Assert.Equal(
            [("153", 0m, 200m), ("191", 0m, 40m), ("320", 240m, 0m)],
            Assert.Single(await EntriesForAsync(admin, purchaseReturn.Id)).Values["lines"]!.AsArray()
                .Select(l => (l!["ledgerCode"]!.GetValue<string>(), l["debit"]!.GetValue<decimal>(), l["credit"]!.GetValue<decimal>()))
                .OrderBy(l => l.Item1, StringComparer.Ordinal));

        // İade iptali kendi fişini ters kayıtla sıfırlar.
        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"/api/accounting/sales-returns/{salesReturn.Id}/cancel",
            new CancelInvoiceRequest(salesReturn.Version, "Yanlış iade"))).StatusCode);
        List<RecordResponse> entries = await EntriesForAsync(admin, salesReturn.Id);
        Assert.Equal(2, entries.Count);
        Assert.Contains(entries, e => e.Values["status"]!.GetValue<string>() == "reversed");

        // Dövizli iade: asıl faturanın kuru kullanılır, sonradan girilen yeni kur etkilemez.
        RecordResponse euro = await CreateAccountAsync(admin, "Euro Müşteri", currency: "EUR");
        await PostAsync(admin, Rates, new JsonObject { ["fromCurrency"] = "EUR", ["toCurrency"] = "TRY", ["rate"] = 40m, ["validOn"] = Iso(Today.AddDays(-7)), ["source"] = ExchangeRateSources.Manual });
        RecordResponse euroSale = await IssueAsync(admin, "sales-invoices", await PostAsync(admin, Sales, new JsonObject
        {
            ["accountId"] = euro.Id.ToString(), ["invoiceDate"] = Iso(Today), ["lines"] = new JsonArray(Line("İhracat", 10m, 10m)),
        }));
        Assert.Equal(40m, euroSale.Values["exchangeRate"]!.GetValue<decimal>());
        await PostAsync(admin, Rates, new JsonObject { ["fromCurrency"] = "EUR", ["toCurrency"] = "TRY", ["rate"] = 50m, ["validOn"] = Iso(Today), ["source"] = ExchangeRateSources.Manual });
        Guid euroLine = (await ReturnableAsync(admin, "sales-invoices", euroSale.Id)).Lines.Single().LineId;
        RecordResponse euroReturn = await IssueAsync(admin, "sales-returns", await PostAsync(admin, SalesReturns, ReturnValues(euroSale.Id, [(euroLine, 5m)], "MIA-EUR")));
        Assert.Equal("EUR", euroReturn.Values["currency"]!.GetValue<string>());
        Assert.Equal(40m, euroReturn.Values["exchangeRate"]!.GetValue<decimal>());
        Assert.Equal((60m, 2400m), (euroReturn.Values["grossTotal"]!.GetValue<decimal>(), euroReturn.Values["grossTotalLocal"]!.GetValue<decimal>()));
    }

    [Fact]
    public async Task Another_tenant_cannot_open_a_return_for_or_read_the_returnable_lines_of_this_tenants_invoice()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        RecordResponse account = await CreateAccountAsync(adminA, "A Müşterisi");
        RecordResponse invoice = await IssueAsync(adminA, "sales-invoices", await PostAsync(adminA, Sales, new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["invoiceDate"] = Iso(Today), ["lines"] = new JsonArray(Line("Ürün", 2m, 50m)),
        }));
        Guid line = (await ReturnableAsync(adminA, "sales-invoices", invoice.Id)).Lines.Single().LineId;

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/accounting/sales-invoices/{invoice.Id}/returnable-lines")).StatusCode);
        ValidationProblemDetails problem = await ValidationProblemAsync(await adminB.PostAsJsonAsync(SalesReturns, new RecordWriteRequest(
            ReturnValues(invoice.Id, [(line, 1m)], "MIA-B"))));
        Assert.True(problem.Errors.ContainsKey("originalInvoiceId"));
        Assert.Empty((await adminB.GetFromJsonAsync<RecordPageResponse>(SalesReturns))!.Items);
        Assert.Equal(0m, (await GetAsync(adminA, $"{Sales}/{invoice.Id}")).Values["returnedAmount"]!.GetValue<decimal>());

        // Başka tenant'ın iadesi de görünmez.
        RecordResponse own = await PostAsync(adminA, SalesReturns, ReturnValues(invoice.Id, [(line, 1m)], "MIA-A"));
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{SalesReturns}/{own.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"/api/accounting/sales-returns/{own.Id}/issue", new IssueInvoiceRequest(own.Version))).StatusCode);
    }

    [Fact]
    public async Task Readers_cannot_write_clerks_cannot_issue_issuers_cannot_cancel_and_a_sales_return_permission_does_not_cover_purchase_returns()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse customer = await CreateAccountAsync(admin, "Yetki Müşterisi");
        RecordResponse supplier = await CreateAccountAsync(admin, "Yetki Tedarikçisi", customer: false, supplier: true);
        RecordResponse sale = await IssueAsync(admin, "sales-invoices", await PostAsync(admin, Sales, new JsonObject
        {
            ["accountId"] = customer.Id.ToString(), ["invoiceDate"] = Iso(Today), ["lines"] = new JsonArray(Line("Ürün", 4m, 25m)),
        }));
        RecordResponse purchase = await IssueAsync(admin, "purchase-invoices", await PostAsync(admin, Purchases, new JsonObject
        {
            ["accountId"] = supplier.Id.ToString(), ["invoiceDate"] = Iso(Today), ["supplierDocumentNo"] = "ALIS-P", ["lines"] = new JsonArray(Line("Mal", 4m, 25m)),
        }));
        Guid saleLine = (await ReturnableAsync(admin, "sales-invoices", sale.Id)).Lines.Single().LineId;
        Guid purchaseLine = (await ReturnableAsync(admin, "purchase-invoices", purchase.Id)).Lines.Single().LineId;
        RecordResponse adminDraft = await PostAsync(admin, SalesReturns, ReturnValues(sale.Id, [(saleLine, 1m)], "MIA-P1"));

        using HttpClient reader = await LoginAsync(s.Reader);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{SalesReturns}/{adminDraft.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(SalesReturns, new RecordWriteRequest(ReturnValues(sale.Id, [(saleLine, 1m)], "MIA-R")))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"/api/accounting/sales-invoices/{sale.Id}/returnable-lines")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync(PurchaseReturns)).StatusCode);

        // Taslak hazırlayan (yazma) keser ve iptal edemez.
        using HttpClient clerk = await LoginAsync(s.Clerk);
        Assert.Equal(HttpStatusCode.OK, (await clerk.GetAsync($"/api/accounting/sales-invoices/{sale.Id}/returnable-lines")).StatusCode);
        RecordResponse clerkDraft = await PostAsync(clerk, SalesReturns, ReturnValues(sale.Id, [(saleLine, 1m)], "MIA-C"));
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.PostAsJsonAsync($"/api/accounting/sales-returns/{clerkDraft.Id}/issue", new IssueInvoiceRequest(clerkDraft.Version))).StatusCode);

        // Kesen iptal edemez.
        using HttpClient issuer = await LoginAsync(s.Issuer);
        RecordResponse issued = (await (await issuer.PostAsJsonAsync($"/api/accounting/sales-returns/{clerkDraft.Id}/issue",
            new IssueInvoiceRequest(clerkDraft.Version))).Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
        Assert.Equal("issued", issued.Values["status"]!.GetValue<string>());
        Assert.Equal(HttpStatusCode.Forbidden, (await issuer.PostAsJsonAsync($"/api/accounting/sales-returns/{issued.Id}/cancel",
            new CancelInvoiceRequest(issued.Version, "Yetkisiz"))).StatusCode);

        // Satış iade izinleri alıştan iadeye yetmez.
        using HttpClient salesUser = await LoginAsync(s.SalesReturnUser);
        RecordResponse own = await PostAsync(salesUser, SalesReturns, ReturnValues(sale.Id, [(saleLine, 1m)], "MIA-S"));
        RecordResponse ownIssued = await IssueAsync(salesUser, "sales-returns", own);
        Assert.Equal(HttpStatusCode.OK, (await salesUser.PostAsJsonAsync($"/api/accounting/sales-returns/{ownIssued.Id}/cancel",
            new CancelInvoiceRequest(ownIssued.Version, "Geri alındı"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await salesUser.GetAsync(PurchaseReturns)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await salesUser.PostAsJsonAsync(PurchaseReturns, new RecordWriteRequest(ReturnValues(purchase.Id, [(purchaseLine, 1m)], null)))).StatusCode);
        RecordResponse purchaseDraft = await PostAsync(admin, PurchaseReturns, ReturnValues(purchase.Id, [(purchaseLine, 1m)], null));
        Assert.Equal(HttpStatusCode.Forbidden, (await salesUser.PostAsJsonAsync($"/api/accounting/purchase-returns/{purchaseDraft.Id}/issue", new IssueInvoiceRequest(purchaseDraft.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await salesUser.GetAsync($"/api/accounting/purchase-invoices/{purchase.Id}/returnable-lines")).StatusCode);

        // İade bölümü kapalıyken satıştan iade 403; asıl fatura bölümü açık kalır.
        await SetSettingAsync(admin, "accounting.features.disabled", "accounting.sales-returns");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(SalesReturns)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(Sales)).StatusCode);

        using HttpClient outsider = await LoginAsync(s.Outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(PurchaseReturns)).StatusCode);
    }

    private sealed record Setup(
        Guid TenantId, ModulixUser Admin, ModulixUser Reader, ModulixUser Clerk, ModulixUser Issuer, ModulixUser SalesReturnUser, ModulixUser Outsider);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        var company = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var clerk = await factory.CreateUserAsync(tenant);
        var issuer = await factory.CreateUserAsync(tenant);
        var salesUser = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        foreach (var user in new[] { reader, clerk, issuer, salesUser, outsider })
        {
            await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(user.Id, tenant.Id), company.Id);
        }

        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, SalesInvoicesRead, SalesReturnsRead], reader);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, SalesInvoicesRead, SalesReturnsRead, SalesReturnsWrite], clerk);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, SalesInvoicesRead, SalesReturnsRead, SalesReturnsIssue], issuer);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, SalesInvoicesRead, SalesReturnsRead, SalesReturnsWrite, SalesReturnsIssue, SalesReturnsCancel], salesUser);
        await factory.CreateRoleAsync(tenant.Id, ["core.audit.read"], outsider);
        return new Setup(tenant.Id, admin, reader, clerk, issuer, salesUser, outsider);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static JsonObject Line(string name, decimal quantity, decimal unitPrice) => new()
    {
        ["name"] = name, ["quantity"] = quantity, ["unitPrice"] = unitPrice, ["taxRatePercent"] = 20m, ["discountPercent"] = 0m,
    };

    private static JsonObject ReturnValues(Guid originalId, (Guid LineId, decimal Quantity)[] lines, string? documentNo)
    {
        JsonObject values = new()
        {
            ["originalInvoiceId"] = originalId.ToString(), ["invoiceDate"] = Iso(Today),
            ["lines"] = new JsonArray([.. lines.Select(l => (JsonNode)new JsonObject { ["originalLineId"] = l.LineId.ToString(), ["quantity"] = l.Quantity })]),
        };
        if (documentNo is not null)
        {
            values["supplierDocumentNo"] = documentNo;
        }

        return values;
    }

    private static async Task<ReturnableLinesDto> ReturnableAsync(HttpClient client, string kind, Guid invoiceId)
    {
        HttpResponseMessage response = await client.GetAsync($"/api/accounting/{kind}/{invoiceId}/returnable-lines");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ReturnableLinesDto>())!;
    }

    private static async Task<AccountStatementDto> StatementAsync(HttpClient client, Guid accountId) =>
        (await client.GetFromJsonAsync<AccountStatementDto>($"/api/accounting/accounts/{accountId}/statement"))!;

    private static async Task<decimal> BalanceAsync(HttpClient client, Guid accountId) =>
        (await GetAsync(client, $"{Accounts}/{accountId}")).Values["balance"]!.GetValue<decimal>();

    private static async Task<List<RecordResponse>> EntriesForAsync(HttpClient client, Guid sourceId) =>
        [.. (await client.GetFromJsonAsync<RecordPageResponse>($"{Journal}?sourceId={sourceId}"))!.Items];

    private static async Task<RecordResponse> CreateAccountAsync(HttpClient client, string name, bool customer = true, bool supplier = false, string currency = "TRY")
    {
        RecordResponse party = await PostAsync(client, Parties, new JsonObject { ["name"] = name });
        return await PostAsync(client, Accounts, new JsonObject
        {
            ["partyId"] = party.Id.ToString(), ["isCustomer"] = customer, ["isSupplier"] = supplier, ["currency"] = currency,
        });
    }

    private static async Task<RecordResponse> IssueAsync(HttpClient client, string kind, RecordResponse invoice)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/accounting/{kind}/{invoice.Id}/issue", new IssueInvoiceRequest(invoice.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        HttpResponseMessage response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<RecordResponse> GetAsync(HttpClient client, string url) => (await client.GetFromJsonAsync<RecordResponse>(url))!;

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
