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
/// Muhasebe dilim 6: dövizli tahsilat/ödemede realize kur farkı. Mutlu yol (kâr 646, zarar 656, ödeme simetrisi, birden çok fatura, iptalde ters fiş),
/// doğrulama (eşlenen hesap yoksa kayıt durur; TRY'de kur farkı yok), tenant izolasyonu ve yetki.
/// </summary>
public class AccountingRealizedFxTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Parties = "/api/records/core.party";
    private const string Accounts = "/api/records/" + AccountingAccess.AccountEntityKey;
    private const string Sales = "/api/records/" + AccountingAccess.SalesInvoiceEntityKey;
    private const string Purchases = "/api/records/" + AccountingAccess.PurchaseInvoiceEntityKey;
    private const string Receipts = "/api/records/" + AccountingAccess.ReceiptEntityKey;
    private const string Disbursements = "/api/records/" + AccountingAccess.DisbursementEntityKey;
    private const string Ledger = "/api/records/" + AccountingAccess.LedgerAccountEntityKey;
    private const string Journal = "/api/records/" + AccountingAccess.JournalEntryEntityKey;
    private const string Rates = "/api/records/" + CurrencyEntities.ExchangeRate;

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).DateTime);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Theory]
    [InlineData(32, "646", 0, 2000)]
    [InlineData(28, "656", 2000, 0)]
    public async Task A_foreign_receipt_closes_at_the_invoice_rate_and_books_the_difference(int paymentRate, string fxCode, int fxDebit, int fxCredit)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareAsync(admin, (Today.AddDays(-10), 30m), (Today.AddDays(-1), paymentRate));
        RecordResponse customer = await CreateAccountAsync(admin, "Dövizli Müşteri", "USD");
        RecordResponse invoice = await IssueAsync(admin, "sales-invoices", await DraftAsync(admin, Sales, customer.Id, 1000m, Today.AddDays(-5)));

        RecordResponse receipt = await PostAsync(admin, Receipts, ReceiptValues(customer.Id, 1000m, (invoice.Id, 1000m)));
        Assert.Equal(paymentRate, receipt.Values["exchangeRate"]!.GetValue<decimal>());
        Assert.Equal(fxCredit - fxDebit, receipt.Values["fxDifferenceLocal"]!.GetValue<decimal>());
        Assert.Equal(fxCredit - fxDebit, receipt.Values["allocations"]![0]!["fxDifferenceLocal"]!.GetValue<decimal>());
        Assert.Equal(30m, receipt.Values["allocations"]![0]!["invoiceExchangeRate"]!.GetValue<decimal>());
        Assert.Equal(
            [("102", paymentRate * 1000m, 0m), ("120", 0m, 30000m), (fxCode, (decimal)fxDebit, (decimal)fxCredit)],
            Assert.Single(await EntriesForAsync(admin, receipt.Id)).Values["lines"]!.AsArray().Select(Line));
    }

    [Theory]
    [InlineData(32, "656", 2000, 0)]
    [InlineData(28, "646", 0, 2000)]
    public async Task A_foreign_disbursement_mirrors_the_receipt_with_payable_and_opposite_fx_accounts(int paymentRate, string fxCode, int fxDebit, int fxCredit)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareAsync(admin, (Today.AddDays(-10), 30m), (Today.AddDays(-1), paymentRate));
        RecordResponse supplier = await CreateAccountAsync(admin, "Dövizli Tedarikçi", "USD", customer: false, supplier: true);
        RecordResponse invoice = await IssueAsync(admin, "purchase-invoices", await DraftAsync(admin, Purchases, supplier.Id, 1000m, Today.AddDays(-5), "TED-1"));

        // Ödemede kur yükselirse zarar (656), düşerse kâr (646).
        RecordResponse payment = await PostAsync(admin, Disbursements, ReceiptValues(supplier.Id, 1000m, (invoice.Id, 1000m)));
        Assert.Equal(
            [("320", 30000m, 0m), ("102", 0m, paymentRate * 1000m), (fxCode, (decimal)fxDebit, (decimal)fxCredit)],
            Assert.Single(await EntriesForAsync(admin, payment.Id)).Values["lines"]!.AsArray().Select(Line));
    }

    [Fact]
    public async Task Two_invoices_at_different_rates_book_one_net_fx_line_and_cancel_reverses_everything()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareAsync(admin, (Today.AddDays(-10), 30m), (Today.AddDays(-4), 31m), (Today.AddDays(-1), 32m));
        RecordResponse customer = await CreateAccountAsync(admin, "İki Faturalı", "USD");
        RecordResponse first = await IssueAsync(admin, "sales-invoices", await DraftAsync(admin, Sales, customer.Id, 1000m, Today.AddDays(-5)));
        RecordResponse second = await IssueAsync(admin, "sales-invoices", await DraftAsync(admin, Sales, customer.Id, 1000m, Today.AddDays(-2)));
        Assert.Equal((30m, 31m), (first.Values["exchangeRate"]!.GetValue<decimal>(), second.Values["exchangeRate"]!.GetValue<decimal>()));

        RecordResponse receipt = await PostAsync(admin, Receipts, ReceiptValues(customer.Id, 2000m, (first.Id, 1000m), (second.Id, 1000m)));
        Assert.Equal(3000m, receipt.Values["fxDifferenceLocal"]!.GetValue<decimal>());
        Assert.Equal([2000m, 1000m], receipt.Values["allocations"]!.AsArray().Select(a => a!["fxDifferenceLocal"]!.GetValue<decimal>()).Order().Reverse());
        Assert.Equal(
            [("102", 64000m, 0m), ("120", 0m, 61000m), ("646", 0m, 3000m)],
            Assert.Single(await EntriesForAsync(admin, receipt.Id)).Values["lines"]!.AsArray().Select(Line));

        HttpResponseMessage cancel = await admin.PostAsJsonAsync($"/api/accounting/receipts/{receipt.Id}/cancel", new CancelPaymentRequest(receipt.Version, "Hatalı"));
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        TrialBalanceDto trial = (await admin.GetFromJsonAsync<TrialBalanceDto>("/api/accounting/trial-balance"))!;
        Assert.Equal(0m, trial.Rows.Single(r => r.Code == "102").ClosingBalance);
        Assert.Equal(0m, trial.Rows.Single(r => r.Code == "646").ClosingBalance);
        Assert.Equal(61000m, trial.Rows.Single(r => r.Code == "120").ClosingBalance);
        Assert.Equal(2, (await EntriesForAsync(admin, receipt.Id)).Count);
    }

    [Fact]
    public async Task A_missing_fx_account_stops_the_receipt_and_a_local_receipt_has_no_fx_line()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareAsync(admin, (Today.AddDays(-10), 30m), (Today.AddDays(-1), 32m));
        RecordResponse customer = await CreateAccountAsync(admin, "Dövizli Müşteri", "USD");
        RecordResponse invoice = await IssueAsync(admin, "sales-invoices", await DraftAsync(admin, Sales, customer.Id, 1000m, Today.AddDays(-5)));

        await SetSettingAsync(admin, "accounting.journal.map.fx-gain", "999");
        ValidationProblemDetails problem = await ValidationProblemAsync(await admin.PostAsJsonAsync(Receipts,
            new RecordWriteRequest(ReceiptValues(customer.Id, 1000m, (invoice.Id, 1000m)))));
        Assert.True(problem.Errors.ContainsKey("journal"));
        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>(Receipts))!.Items);

        // Hesap düzelince kayıt geçer; TRY tahsilatında kur farkı satırı ve kur yoktur.
        await SetSettingAsync(admin, "accounting.journal.map.fx-gain", "646");
        RecordResponse local = await CreateAccountAsync(admin, "Yerel Müşteri", "TRY");
        RecordResponse localInvoice = await IssueAsync(admin, "sales-invoices", await DraftAsync(admin, Sales, local.Id, 100m, Today));
        RecordResponse receipt = await PostAsync(admin, Receipts, ReceiptValues(local.Id, 100m, (localInvoice.Id, 100m)));
        Assert.Null(receipt.Values["exchangeRate"]);
        Assert.DoesNotContain(Assert.Single(await EntriesForAsync(admin, receipt.Id)).Values["lines"]!.AsArray().Select(Line), l => l.Item1 is "646" or "656");
    }

    [Fact]
    public async Task Another_tenant_cannot_see_the_receipt_or_its_entry()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        await PrepareAsync(adminA, (Today.AddDays(-10), 30m), (Today.AddDays(-1), 32m));
        RecordResponse customer = await CreateAccountAsync(adminA, "A Müşterisi", "USD");
        RecordResponse invoice = await IssueAsync(adminA, "sales-invoices", await DraftAsync(adminA, Sales, customer.Id, 1000m, Today.AddDays(-5)));
        RecordResponse receipt = await PostAsync(adminA, Receipts, ReceiptValues(customer.Id, 1000m, (invoice.Id, 1000m)));
        RecordResponse entry = Assert.Single(await EntriesForAsync(adminA, receipt.Id));

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Receipts}/{receipt.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Journal}/{entry.Id}")).StatusCode);
        Assert.Empty((await adminB.GetFromJsonAsync<RecordPageResponse>(Receipts))!.Items);
        Assert.Empty(await EntriesForAsync(adminB, receipt.Id));
    }

    [Fact]
    public async Task A_reader_cannot_record_a_foreign_receipt()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        await PrepareAsync(admin, (Today.AddDays(-10), 30m), (Today.AddDays(-1), 32m));
        RecordResponse customer = await CreateAccountAsync(admin, "Dövizli Müşteri", "USD");
        RecordResponse invoice = await IssueAsync(admin, "sales-invoices", await DraftAsync(admin, Sales, customer.Id, 1000m, Today.AddDays(-5)));

        using HttpClient reader = await LoginAsync(s.Reader);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Receipts,
            new RecordWriteRequest(ReceiptValues(customer.Id, 1000m, (invoice.Id, 1000m))))).StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>(Receipts))!.Items);
    }

    private sealed record Setup(Guid TenantId, ModulixUser Admin, ModulixUser Reader);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        var company = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(reader.Id, tenant.Id), company.Id);
        await factory.CreateRoleAsync(tenant.Id, [ReceiptsRead, AccountsRead], reader);
        return new Setup(tenant.Id, admin, reader);
    }

    /// <summary>Hesap planını yükler, otomatik fişi açar ve verilen günlere USD kurlarını yazar.</summary>
    private static async Task PrepareAsync(HttpClient admin, params (DateOnly Day, decimal Rate)[] rates)
    {
        HttpResponseMessage load = await admin.PostAsJsonAsync("/api/accounting/ledger-accounts/load-template", new LoadLedgerTemplateRequest(null));
        Assert.True(load.StatusCode == HttpStatusCode.OK, await load.Content.ReadAsStringAsync());
        await SetSettingAsync(admin, "accounting.journal.auto-post", "true");
        foreach ((DateOnly day, decimal rate) in rates)
        {
            await PostAsync(admin, Rates, new JsonObject { ["fromCurrency"] = "USD", ["toCurrency"] = "TRY", ["rate"] = rate, ["validOn"] = Iso(day), ["source"] = ExchangeRateSources.Manual });
        }
    }

    private static (string, decimal, decimal) Line(JsonNode? l) =>
        (l!["ledgerCode"]!.GetValue<string>(), l["debit"]!.GetValue<decimal>(), l["credit"]!.GetValue<decimal>());

    private static JsonObject ReceiptValues(Guid accountId, decimal amount, params (Guid Invoice, decimal Amount)[] allocations) => new()
    {
        ["accountId"] = accountId.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = amount, ["method"] = "bank",
        ["allocations"] = new JsonArray([.. allocations.Select(a => (JsonNode)new JsonObject { ["invoiceId"] = a.Invoice.ToString(), ["amount"] = a.Amount })]),
    };

    private static async Task<List<RecordResponse>> EntriesForAsync(HttpClient client, Guid sourceId) =>
        [.. (await client.GetFromJsonAsync<RecordPageResponse>($"{Journal}?sourceId={sourceId}"))!.Items];

    private static async Task<RecordResponse> DraftAsync(HttpClient client, string url, Guid accountId, decimal net, DateOnly date, string? supplierDocumentNo = null)
    {
        JsonObject values = new()
        {
            ["accountId"] = accountId.ToString(), ["invoiceDate"] = Iso(date),
            ["lines"] = new JsonArray(new JsonObject { ["name"] = "Hizmet", ["quantity"] = 1m, ["unitPrice"] = net, ["taxRatePercent"] = 0m }),
        };
        if (supplierDocumentNo is not null)
        {
            values["supplierDocumentNo"] = supplierDocumentNo;
        }

        return await PostAsync(client, url, values);
    }

    private static async Task<RecordResponse> IssueAsync(HttpClient client, string kind, RecordResponse invoice)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/accounting/{kind}/{invoice.Id}/issue", new IssueInvoiceRequest(invoice.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> CreateAccountAsync(HttpClient client, string name, string currency, bool customer = true, bool supplier = false)
    {
        RecordResponse party = await PostAsync(client, Parties, new JsonObject { ["name"] = name });
        return await PostAsync(client, Accounts, new JsonObject
        {
            ["partyId"] = party.Id.ToString(), ["isCustomer"] = customer, ["isSupplier"] = supplier, ["currency"] = currency,
        });
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        HttpResponseMessage response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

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
