using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Currency;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Accounting;
using Modulix.Shared.Accounting;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Lookups;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Accounting.AccountingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Muhasebe dilim 1: cari hesap ve satış/alış faturası. Mutlu yol (cari, taslak kalemli fatura, sunucu toplamı, kesimde boşluksuz numara ve
/// snapshot, iptal numarayı korur, denetim kaydı), doğrulama (kalemsiz kesim, KDV oranı, ikinci cari, kur yokken numara harcanmaz, alışta
/// tedarikçi belge numarası), tenant izolasyonu (başka tenant'ın cari ve faturası görünmez, RLS), şirket kapsamı (başka şirketin faturası
/// görünmez), yetki (okuyan yazamaz, taslak hazırlayan kesemez, kesen iptal edemez) ve modül/bölüm kapalıyken 403.
/// </summary>
public class AccountingInvoiceTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Parties = "/api/records/core.party";
    private const string Accounts = "/api/records/" + AccountingAccess.AccountEntityKey;
    private const string Sales = "/api/records/" + AccountingAccess.SalesInvoiceEntityKey;
    private const string Purchases = "/api/records/" + AccountingAccess.PurchaseInvoiceEntityKey;
    private const string Rates = "/api/records/" + CurrencyEntities.ExchangeRate;

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).DateTime);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Draft_invoice_is_totalled_on_the_server_issued_with_a_gapless_number_and_cancelled_with_its_number_kept()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse account = await CreateAccountAsync(admin, "Mavi Lojistik A.Ş.", paymentTermDays: 30);
        Assert.Equal(s.DefaultCompanyId.ToString(), account.Values["companyId"]!.GetValue<string>());
        Assert.Equal("Mavi Lojistik A.Ş.", account.Values["name"]!.GetValue<string>());

        RecordResponse draft = await PostAsync(admin, Sales, new JsonObject
        {
            ["accountId"] = account.Id.ToString(),
            ["invoiceDate"] = Iso(Today),
            ["lines"] = Lines(Line("Danışmanlık", 3m, 1000m, 20m, discount: 10m), Line("Kitap", 2m, 49.995m, 10m)),
        });
        Assert.Equal("draft", draft.Values["status"]!.GetValue<string>());
        Assert.Null(draft.Values["number"]);
        Assert.Equal(Iso(Today.AddDays(30)), draft.Values["dueDate"]!.GetValue<string>());
        // 3 × 1000 − %10 = 2700 + %20 = 540; 2 × 49,995 = 99,99 + %10 = 10,00 (satır düzeyinde yuvarlanır).
        Assert.Equal(2799.99m, draft.Values["netTotal"]!.GetValue<decimal>());
        Assert.Equal(550m, draft.Values["taxTotal"]!.GetValue<decimal>());
        Assert.Equal(3349.99m, draft.Values["grossTotal"]!.GetValue<decimal>());

        // Önizleme aynı hesabı verir, yazmaz.
        InvoicePreviewDto preview = (await (await admin.PostAsJsonAsync("/api/accounting/invoices/preview", new InvoicePreviewRequest(
            [new InvoicePreviewLine(3m, 1000m, 10m, 20m), new InvoicePreviewLine(2m, 49.995m, 0m, 10m)]))).Content.ReadFromJsonAsync<InvoicePreviewDto>())!;
        Assert.Equal(3349.99m, preview.GrossTotal);

        IssueInvoiceResponse issued = await IssueAsync(admin, Sales, draft);
        string year = Today.Year.ToString(CultureInfo.InvariantCulture);
        Assert.Equal($"SF-{year}-00001", issued.Invoice.Values["number"]!.GetValue<string>());
        Assert.Equal("issued", issued.Invoice.Values["status"]!.GetValue<string>());
        Assert.Equal("Mavi Lojistik A.Ş.", issued.Invoice.Values["accountName"]!.GetValue<string>());
        Assert.Equal(3349.99m, issued.Invoice.Values["grossTotalLocal"]!.GetValue<decimal>());

        // Kesilmiş fatura değiştirilemez, silinemez ve ikinci kez kesilemez.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"{Sales}/{draft.Id}",
            new RecordWriteRequest(new JsonObject { ["notes"] = "değişiklik" }, issued.Invoice.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Sales}/{draft.Id}?version={issued.Invoice.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{draft.Id}/issue",
            new IssueInvoiceRequest(issued.Invoice.Version))).StatusCode);

        // Firma kartı sonradan değişse de kesilmiş belge değişmez (snapshot).
        Guid partyId = Guid.Parse(account.Values["partyId"]!.GetValue<string>());
        RecordResponse party = await GetAsync(admin, $"{Parties}/{partyId}");
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"{Parties}/{partyId}",
            new RecordWriteRequest(new JsonObject { ["name"] = "Mavi Lojistik Yeni Ünvan" }, party.Version))).StatusCode);
        Assert.Equal("Mavi Lojistik A.Ş.", (await GetAsync(admin, $"{Sales}/{draft.Id}")).Values["accountName"]!.GetValue<string>());

        // İkinci fatura sıradaki numarayı alır.
        RecordResponse second = await DraftAsync(admin, Sales, account.Id);
        Assert.Equal($"SF-{year}-00002", (await IssueAsync(admin, Sales, second)).Invoice.Values["number"]!.GetValue<string>());

        // İptal gerekçe ister; iptal edilen fatura numarasını korur, yeniden iptal edilemez.
        ValidationProblemDetails noReason = await ValidationProblemAsync(await admin.PostAsJsonAsync(
            $"/api/accounting/sales-invoices/{draft.Id}/cancel", new CancelInvoiceRequest(issued.Invoice.Version, " ")));
        Assert.True(noReason.Errors.ContainsKey("reason"));
        HttpResponseMessage cancel = await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{draft.Id}/cancel",
            new CancelInvoiceRequest(issued.Invoice.Version, "Yanlış cari"));
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        RecordResponse cancelled = (await cancel.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal(("cancelled", $"SF-{year}-00001", "Yanlış cari"),
            (cancelled.Values["status"]!.GetValue<string>(), cancelled.Values["number"]!.GetValue<string>(), cancelled.Values["cancelReason"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{draft.Id}/cancel",
            new CancelInvoiceRequest(cancelled.Version, "Tekrar"))).StatusCode);

        AuditPageResponse history = (await admin.GetFromJsonAsync<AuditPageResponse>($"{Sales}/{draft.Id}/history"))!;
        Assert.True(history.Items.Count >= 3);

        // Faturası olan cari silinmez.
        RecordResponse current = await GetAsync(admin, $"{Accounts}/{account.Id}");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Accounts}/{account.Id}?version={current.Version}")).StatusCode);
    }

    [Fact]
    public async Task Invalid_invoices_are_rejected_and_a_failed_issue_does_not_consume_a_number()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse account = await CreateAccountAsync(admin, "Kırmızı Ticaret");

        // Aynı firma aynı şirkette ikinci cari olamaz.
        ValidationProblemDetails duplicate = await ValidationProblemAsync(await admin.PostAsJsonAsync(Accounts, new RecordWriteRequest(new JsonObject
        {
            ["partyId"] = account.Values["partyId"]!.DeepClone(), ["isCustomer"] = true,
        })));
        Assert.True(duplicate.Errors.ContainsKey("partyId"));

        ValidationProblemDetails badLine = await ValidationProblemAsync(await admin.PostAsJsonAsync(Sales, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["invoiceDate"] = Iso(Today), ["lines"] = Lines(Line("Hizmet", 1m, 100m, 18m)),
        })));
        Assert.True(badLine.Errors.ContainsKey("lines"));

        ValidationProblemDetails badQuantity = await ValidationProblemAsync(await admin.PostAsJsonAsync(Sales, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["invoiceDate"] = Iso(Today), ["lines"] = Lines(Line("Hizmet", 0m, 100m, 20m)),
        })));
        Assert.True(badQuantity.Errors.ContainsKey("lines"));

        // Kalemsiz fatura kesilmez.
        RecordResponse empty = await PostAsync(admin, Sales, new JsonObject { ["accountId"] = account.Id.ToString(), ["invoiceDate"] = Iso(Today) });
        ValidationProblemDetails noLines = await ValidationProblemAsync(await admin.PostAsJsonAsync(
            $"/api/accounting/sales-invoices/{empty.Id}/issue", new IssueInvoiceRequest(empty.Version)));
        Assert.True(noLines.Errors.ContainsKey("lines"));

        // Euro carisi: kur yokken kesim 422 ve numara harcanmaz; kur girilince ilk numara verilir.
        RecordResponse euro = await CreateAccountAsync(admin, "Avrupa GmbH", currency: "EUR");
        RecordResponse euroDraft = await DraftAsync(admin, Sales, euro.Id);
        Assert.Equal("EUR", euroDraft.Values["currency"]!.GetValue<string>());
        ValidationProblemDetails noRate = await ValidationProblemAsync(await admin.PostAsJsonAsync(
            $"/api/accounting/sales-invoices/{euroDraft.Id}/issue", new IssueInvoiceRequest(euroDraft.Version)));
        Assert.True(noRate.Errors.ContainsKey("currency"));
        Assert.Equal("draft", (await GetAsync(admin, $"{Sales}/{euroDraft.Id}")).Values["status"]!.GetValue<string>());

        await PostAsync(admin, Rates, new JsonObject { ["fromCurrency"] = "EUR", ["toCurrency"] = "TRY", ["rate"] = 40m, ["validOn"] = Iso(Today.AddDays(-7)), ["source"] = ExchangeRateSources.Manual });
        IssueInvoiceResponse issued = await IssueAsync(admin, Sales, await GetAsync(admin, $"{Sales}/{euroDraft.Id}"));
        Assert.Equal($"SF-{Today.Year}-00001", issued.Invoice.Values["number"]!.GetValue<string>());
        Assert.Equal(40m, issued.Invoice.Values["exchangeRate"]!.GetValue<decimal>());
        Assert.Equal(4800m, issued.Invoice.Values["grossTotalLocal"]!.GetValue<decimal>());

        // Faturası olan carinin para birimi değişmez.
        RecordResponse euroNow = await GetAsync(admin, $"{Accounts}/{euro.Id}");
        ValidationProblemDetails currencyLocked = await ValidationProblemAsync(await admin.PutAsJsonAsync($"{Accounts}/{euro.Id}",
            new RecordWriteRequest(new JsonObject { ["currency"] = "USD" }, euroNow.Version)));
        Assert.True(currencyLocked.Errors.ContainsKey("currency"));

        // Taslak iptal edilmez (silinir).
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{empty.Id}/cancel",
            new CancelInvoiceRequest(empty.Version, "Gereksiz"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Sales}/{empty.Id}?version={empty.Version}")).StatusCode);
    }

    [Fact]
    public async Task An_organization_has_one_account_per_currency_in_each_company()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse lira = await CreateAccountAsync(admin, "Çok Dövizli Ltd.");
        JsonNode partyId = lira.Values["partyId"]!;
        JsonObject Values(string currency) => new() { ["partyId"] = partyId.DeepClone(), ["isCustomer"] = true, ["currency"] = currency };

        // Başka para biriminde cari açılır; aynı para birimi (küçük harfle de) ikinci kez açılmaz.
        RecordResponse dollar = await PostAsync(admin, Accounts, Values("USD"));
        foreach (string currency in new[] { "USD", "usd" })
        {
            ValidationProblemDetails duplicate = await ValidationProblemAsync(await admin.PostAsJsonAsync(Accounts, new RecordWriteRequest(Values(currency))));
            Assert.True(duplicate.Errors.ContainsKey("partyId"));
        }

        // Cari seçicide etiket para birimini taşır; aynı firmanın carileri ayırt edilir.
        LookupPageDto lookup = (await admin.GetFromJsonAsync<LookupPageDto>($"/api/lookups/{AccountingLookupDefinitions.SalesInvoiceAccount}/search?q=dövizli"))!;
        Assert.Equal(["Çok Dövizli Ltd. TRY", "Çok Dövizli Ltd. USD"], lookup.Items.Select(i => i.Label).Order(StringComparer.Ordinal));

        // Carinin para birimi, firmanın zaten carisi olan para birimine güncellenemez; kayıt değişmez.
        ValidationProblemDetails taken = await ValidationProblemAsync(await admin.PutAsJsonAsync($"{Accounts}/{dollar.Id}",
            new RecordWriteRequest(new JsonObject { ["currency"] = "TRY" }, dollar.Version)));
        Assert.True(taken.Errors.ContainsKey("currency"));
        RecordResponse unchanged = await GetAsync(admin, $"{Accounts}/{dollar.Id}");
        Assert.Equal(("USD", dollar.Version), (unchanged.Values["currency"]!.GetValue<string>(), unchanged.Version));

        // Kendi para birimini yeniden göndermek ve boş bir para birimine geçmek serbesttir.
        HttpResponseMessage same = await admin.PutAsJsonAsync($"{Accounts}/{dollar.Id}",
            new RecordWriteRequest(new JsonObject { ["currency"] = "USD", ["notes"] = "döviz" }, dollar.Version));
        Assert.True(same.StatusCode == HttpStatusCode.OK, await same.Content.ReadAsStringAsync());
        RecordResponse saved = (await same.Content.ReadFromJsonAsync<RecordResponse>())!;
        HttpResponseMessage moved = await admin.PutAsJsonAsync($"{Accounts}/{dollar.Id}",
            new RecordWriteRequest(new JsonObject { ["currency"] = "EUR" }, saved.Version));
        Assert.True(moved.StatusCode == HttpStatusCode.OK, await moved.Content.ReadAsStringAsync());

        // Cari pasifken de aynı para biriminde yenisi açılmaz.
        HttpResponseMessage passive = await admin.PutAsJsonAsync($"{Accounts}/{lira.Id}",
            new RecordWriteRequest(new JsonObject { ["status"] = "passive" }, lira.Version));
        Assert.True(passive.StatusCode == HttpStatusCode.OK, await passive.Content.ReadAsStringAsync());
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(Accounts, new RecordWriteRequest(Values("TRY"))))).Errors.ContainsKey("partyId"));

        // Başka tenant'ta aynı ünvan ve para birimi bundan etkilenmez.
        Setup other = await SetUpAsync();
        using HttpClient adminB = await LoginAsync(other.Admin);
        await CreateAccountAsync(adminB, "Çok Dövizli Ltd.");

        // Eşzamanlı iki aynı para birimli oluşturmada yalnız biri başarılı olur.
        HttpResponseMessage[] parallel = await Task.WhenAll(Enumerable.Range(0, 2)
            .Select(_ => admin.PostAsJsonAsync(Accounts, new RecordWriteRequest(Values("GBP")))));
        Assert.Equal(1, parallel.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.All(parallel.Where(r => r.StatusCode != HttpStatusCode.Created),
            r => Assert.True(r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, r.StatusCode.ToString()));
    }

    [Fact]
    public async Task Purchase_invoices_need_the_suppliers_document_number_once_per_supplier_and_get_no_series_number()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse supplier = await CreateAccountAsync(admin, "Tedarik Ltd.", customer: false, supplier: true);
        RecordResponse customerOnly = await CreateAccountAsync(admin, "Sadece Müşteri");

        ValidationProblemDetails notSupplier = await ValidationProblemAsync(await admin.PostAsJsonAsync(Purchases, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = customerOnly.Id.ToString(), ["invoiceDate"] = Iso(Today),
        })));
        Assert.True(notSupplier.Errors.ContainsKey("accountId"));

        RecordResponse draft = await DraftAsync(admin, Purchases, supplier.Id);
        ValidationProblemDetails missing = await ValidationProblemAsync(await admin.PostAsJsonAsync(
            $"/api/accounting/purchase-invoices/{draft.Id}/issue", new IssueInvoiceRequest(draft.Version)));
        Assert.True(missing.Errors.ContainsKey("supplierDocumentNo"));

        HttpResponseMessage update = await admin.PutAsJsonAsync($"{Purchases}/{draft.Id}",
            new RecordWriteRequest(new JsonObject { ["supplierDocumentNo"] = "ABC2026000000123" }, draft.Version));
        Assert.True(update.StatusCode == HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
        IssueInvoiceResponse issued = await IssueAsync(admin, Purchases, (await update.Content.ReadFromJsonAsync<RecordResponse>())!);
        Assert.Null(issued.Invoice.Values["number"]);
        Assert.Equal("issued", issued.Invoice.Values["status"]!.GetValue<string>());

        ValidationProblemDetails again = await ValidationProblemAsync(await admin.PostAsJsonAsync(Purchases, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = supplier.Id.ToString(), ["invoiceDate"] = Iso(Today), ["supplierDocumentNo"] = "ABC2026000000123",
        })));
        Assert.True(again.Errors.ContainsKey("supplierDocumentNo"));

        // Alış ve satış ayrı kayıt türleridir: alış faturası satış ucundan görünmez.
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"{Sales}/{draft.Id}")).StatusCode);
    }

    [Fact]
    public async Task The_suppliers_document_number_is_unique_across_the_suppliers_currency_accounts()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse lira = await CreateAccountAsync(admin, "İki Dövizli Tedarik", customer: false, supplier: true);
        RecordResponse dollar = await PostAsync(admin, Accounts, new JsonObject
        {
            ["partyId"] = lira.Values["partyId"]!.DeepClone(), ["isSupplier"] = true, ["currency"] = "USD",
        });
        RecordResponse other = await CreateAccountAsync(admin, "Başka Tedarik", "USD", customer: false, supplier: true);
        JsonObject Values(Guid accountId) => new() { ["accountId"] = accountId.ToString(), ["invoiceDate"] = Iso(Today), ["supplierDocumentNo"] = "DVZ-1" };
        await PostAsync(admin, Purchases, Values(lira.Id));

        ValidationProblemDetails taken = await ValidationProblemAsync(await admin.PostAsJsonAsync(Purchases, new RecordWriteRequest(Values(dollar.Id))));
        Assert.True(taken.Errors.ContainsKey("supplierDocumentNo"));

        // Başka firma aynı belge numarasını kullanabilir.
        await PostAsync(admin, Purchases, Values(other.Id));
    }

    [Fact]
    public async Task Another_tenant_and_another_company_cannot_see_the_invoices()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        RecordResponse account = await CreateAccountAsync(adminA, "A Firması");
        RecordResponse invoice = await DraftAsync(adminA, Sales, account.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Sales}/{invoice.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Accounts}/{account.Id}")).StatusCode);
        Assert.Empty((await adminB.GetFromJsonAsync<RecordPageResponse>(Sales))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"/api/accounting/sales-invoices/{invoice.Id}/issue",
            new IssueInvoiceRequest(invoice.Version))).StatusCode);
        ValidationProblemDetails foreignAccount = await ValidationProblemAsync(await adminB.PostAsJsonAsync(Sales, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["invoiceDate"] = Iso(Today),
        })));
        Assert.True(foreignAccount.Errors.ContainsKey("accountId"));

        // RLS: B tenant'ının oturum bağlamıyla ham sorgu A'nın faturalarını görmez.
        using (IServiceScope scope = factory.OpenScope(b.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM accounting.Invoices").SingleAsync());
            Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM accounting.InvoiceLines").SingleAsync());
        }

        // Şirket kapsamı: yalnızca ikinci şirkete görevli kullanıcı ana şirketin cari ve faturasını görmez, ana şirkete yazamaz.
        RecordResponse foreign = await GetAsync(adminA, $"{Sales}/{invoice.Id}");
        Assert.Equal(a.DefaultCompanyId.ToString(), foreign.Values["companyId"]!.GetValue<string>());
        using HttpClient branch = await LoginAsync(a.SecondCompanyUser);
        Assert.Equal(HttpStatusCode.NotFound, (await branch.GetAsync($"{Sales}/{invoice.Id}")).StatusCode);
        Assert.Empty((await branch.GetFromJsonAsync<RecordPageResponse>(Sales))!.Items);
        Assert.Empty((await branch.GetFromJsonAsync<RecordPageResponse>(Accounts))!.Items);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await branch.PostAsJsonAsync(Accounts, new RecordWriteRequest(new JsonObject
        {
            ["partyId"] = account.Values["partyId"]!.DeepClone(), ["companyId"] = a.DefaultCompanyId.ToString(), ["isCustomer"] = true,
        }))).StatusCode);

        // Seri şirket başınadır: ana şirket bir fatura kesmişken ikinci şirketin ilk faturası da 00001 alır.
        string year = Today.Year.ToString(CultureInfo.InvariantCulture);
        Assert.Equal($"SF-{year}-00001", (await IssueAsync(adminA, Sales, invoice)).Invoice.Values["number"]!.GetValue<string>());
        RecordResponse branchAccount = await CreateAccountAsync(branch, "Şube Müşterisi");
        RecordResponse branchInvoice = await DraftAsync(branch, Sales, branchAccount.Id);
        Assert.Equal(a.SecondCompanyId.ToString(), branchInvoice.Values["companyId"]!.GetValue<string>());
        Assert.Equal($"SF-{year}-00001", (await IssueAsync(branch, Sales, branchInvoice)).Invoice.Values["number"]!.GetValue<string>());
        Assert.Equal($"SF-{year}-00002", (await IssueAsync(adminA, Sales, await DraftAsync(adminA, Sales, account.Id))).Invoice.Values["number"]!.GetValue<string>());
    }

    [Fact]
    public async Task Readers_cannot_write_clerks_cannot_issue_issuers_cannot_cancel_and_closed_sections_are_forbidden()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        RecordResponse account = await CreateAccountAsync(admin, "Yetki Firması");
        RecordResponse draft = await DraftAsync(admin, Sales, account.Id);

        using HttpClient reader = await LoginAsync(s.Reader);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Sales}/{draft.Id}")).StatusCode);

        // Cari yazma izni olmayan cari açamaz (boş bir para biriminde de).
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Accounts, new RecordWriteRequest(new JsonObject
        {
            ["partyId"] = account.Values["partyId"]!.DeepClone(), ["isCustomer"] = true, ["currency"] = "USD",
        }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Sales, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["invoiceDate"] = Iso(Today),
        }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync($"/api/accounting/sales-invoices/{draft.Id}/issue",
            new IssueInvoiceRequest(draft.Version))).StatusCode);

        using HttpClient clerk = await LoginAsync(s.Clerk);
        Assert.Equal(HttpStatusCode.OK, (await clerk.PutAsJsonAsync($"{Sales}/{draft.Id}",
            new RecordWriteRequest(new JsonObject { ["notes"] = "hazır" }, draft.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clerk.PostAsJsonAsync($"/api/accounting/sales-invoices/{draft.Id}/issue",
            new IssueInvoiceRequest(draft.Version + 1))).StatusCode);

        // Kesme izni olan, fatura yazma izni olmadan keser; iptal izni yoksa iptal edemez.
        using HttpClient issuer = await LoginAsync(s.Issuer);
        IssueInvoiceResponse issued = await IssueAsync(issuer, Sales, await GetAsync(admin, $"{Sales}/{draft.Id}"));
        Assert.Equal(HttpStatusCode.Forbidden, (await issuer.PostAsJsonAsync($"/api/accounting/sales-invoices/{draft.Id}/cancel",
            new CancelInvoiceRequest(issued.Invoice.Version, "Yetkisiz iptal"))).StatusCode);

        using HttpClient outsider = await LoginAsync(s.Outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(Sales)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(Accounts)).StatusCode);

        // Bölüm kapalı: satış faturaları 403, cari (çekirdek) açık kalır.
        await CloseSectionAsync(admin, "accounting.e-documents,accounting.sales-invoices,accounting.sales-returns");
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Sales)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{draft.Id}/cancel",
            new CancelInvoiceRequest(issued.Invoice.Version, "Kapalı bölüm"))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync(Accounts)).StatusCode);

        // Modül kapalı: bütün uçlar 403.
        await factory.SetModuleAsync(s.TenantId, AccountingAccess.ModuleKey, enabled: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync(Accounts)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsJsonAsync("/api/accounting/invoices/preview", new InvoicePreviewRequest([]))).StatusCode);
    }

    private sealed record Setup(
        Guid TenantId, Guid DefaultCompanyId, Guid SecondCompanyId, ModulixUser Admin, ModulixUser Reader, ModulixUser Clerk, ModulixUser Issuer, ModulixUser Outsider,
        ModulixUser SecondCompanyUser);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        var company = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var second = await factory.CreateCompanyAsync(tenant.Id, "İkinci Şirket");
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var clerk = await factory.CreateUserAsync(tenant);
        var issuer = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        var branch = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        foreach (var user in new[] { reader, clerk, issuer, outsider })
        {
            await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(user.Id, tenant.Id), company.Id);
        }

        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(branch.Id, tenant.Id), second.Id);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, SalesInvoicesRead], reader);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, AccountsWrite, SalesInvoicesRead, SalesInvoicesWrite], clerk);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, SalesInvoicesRead, SalesInvoicesIssue], issuer);
        await factory.CreateRoleAsync(tenant.Id, ["core.audit.read"], outsider);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, AccountsWrite, SalesInvoicesRead, SalesInvoicesWrite, SalesInvoicesIssue], branch);
        return new Setup(tenant.Id, company.Id, second.Id, admin, reader, clerk, issuer, outsider, branch);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> CreateAccountAsync(
        HttpClient client, string name, string currency = "TRY", int paymentTermDays = 0, bool customer = true, bool supplier = false)
    {
        RecordResponse party = await PostAsync(client, Parties, new JsonObject { ["name"] = name });
        return await PostAsync(client, Accounts, new JsonObject
        {
            ["partyId"] = party.Id.ToString(), ["isCustomer"] = customer, ["isSupplier"] = supplier, ["currency"] = currency,
            ["paymentTermDays"] = paymentTermDays,
        });
    }

    private static Task<RecordResponse> DraftAsync(HttpClient client, string url, Guid accountId) =>
        PostAsync(client, url, new JsonObject
        {
            ["accountId"] = accountId.ToString(), ["invoiceDate"] = Iso(Today), ["lines"] = Lines(Line("Hizmet bedeli", 1m, 100m, 20m)),
        });

    private static JsonObject Line(string name, decimal quantity, decimal unitPrice, decimal taxRate, decimal discount = 0m) => new()
    {
        ["name"] = name, ["quantity"] = quantity, ["unitPrice"] = unitPrice, ["taxRatePercent"] = taxRate, ["discountPercent"] = discount,
    };

    private static JsonArray Lines(params JsonObject[] lines) => [.. lines];

    private static async Task<IssueInvoiceResponse> IssueAsync(HttpClient client, string url, RecordResponse invoice)
    {
        string kind = url == Sales ? "sales-invoices" : "purchase-invoices";
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/accounting/{kind}/{invoice.Id}/issue", new IssueInvoiceRequest(invoice.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!;
    }

    private static async Task CloseSectionAsync(HttpClient client, string feature)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == "accounting.features.disabled");
        HttpResponseMessage response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { ["accounting.features.disabled"] = new(feature, setting.Version) }));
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
