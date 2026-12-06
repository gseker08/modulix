using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Accounting;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Accounting.AccountingModule.Permissions;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Müşteri zaman çizelgesinin muhasebe kaynakları (ADR-0053, dilim 2e): müşterinin carisine kesilen satış/alış faturaları, tahsilat ve ödemeler
/// CRM kayıtlarıyla aynı akışta görünür. Mutlu yol (satır, sıralama, kaynak süzgeci, sayfalama, açık iş sayısı), taraf kaydına bağlı cari yok,
/// tenant izolasyonu, izin ve bölüm kapalıyken kaynak yok.
/// </summary>
public class CustomerTimelineAccountingTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string SalesSource = "accounting.sales-invoices";
    private const string PurchaseSource = "accounting.purchase-invoices";
    private const string ReceiptSource = "accounting.receipts";
    private const string DisbursementSource = "accounting.disbursements";
    private const string Parties = "/api/records/core.party";
    private const string Accounts = "/api/records/" + AccountingAccess.AccountEntityKey;
    private const string Sales = "/api/records/" + AccountingAccess.SalesInvoiceEntityKey;
    private const string Purchases = "/api/records/" + AccountingAccess.PurchaseInvoiceEntityKey;
    private const string Receipts = "/api/records/" + AccountingAccess.ReceiptEntityKey;

    private static DateOnly Today => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul")).DateTime);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Timeline_includes_the_customers_invoices_and_receipts_newest_first_with_open_count_and_source_filter()
    {
        var (_, admin, _) = await TenantWithAdminAsync();
        using var client = await LoginAsync(admin);
        var company = await CreateCompanyAsync(client, "Fatura A.Ş.");
        var account = await CreateAccountAsync(client, company.PartyId!.Value);

        var draft = await PostAsync(client, Sales, InvoiceValues(account.Id, 100m));
        var issued = await IssueAsync(client, "sales-invoices", await PostAsync(client, Sales, InvoiceValues(account.Id, 200m)));
        var receipt = await PostAsync(client, Receipts, new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 50m, ["method"] = "bank",
        });

        // Başka müşterinin faturası çizelgeye girmez.
        var other = await CreateCompanyAsync(client, "Başka Ltd.");
        var otherAccount = await CreateAccountAsync(client, other.PartyId!.Value);
        await PostAsync(client, Sales, InvoiceValues(otherAccount.Id, 10m));

        var timeline = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Contains(SalesSource, timeline.Sources);
        Assert.Contains(ReceiptSource, timeline.Sources);
        Assert.Equal([AccountingAccess.ReceiptEntityKey, AccountingAccess.SalesInvoiceEntityKey, AccountingAccess.SalesInvoiceEntityKey],
            timeline.Items.Select(i => i.EntityKey));
        Assert.Equal([receipt.Id, issued.Invoice.Id, draft.Id], timeline.Items.Select(i => i.RecordId));
        Assert.Equal("bank", timeline.Items[0].Type);
        Assert.Equal(issued.Invoice.Values["number"]!.GetValue<string>(), timeline.Items[1].Reference);
        Assert.Equal("issued", timeline.Items[1].Status);
        // Tahsilat faturaya verilmeden kaydedildi: en eski vadeli kesilmiş faturaya kendiliğinden eşlenir (kısmi ödeme).
        Assert.Equal("partial", timeline.Items[1].Type);
        Assert.Equal(string.Empty, timeline.Items[2].Title);
        Assert.Equal("draft", timeline.Items[2].Status);

        // Açık iş: yalnız kesilmiş ve tamamen tahsil edilmemiş satış faturası (taslak sayılmaz).
        var summary = (await client.GetFromJsonAsync<CustomerTimelineSummaryDto>($"/api/crm/companies/{company.Id}/timeline/summary"))!;
        Assert.Equal(1, Assert.Single(summary.Open, o => o.Source == SalesSource).Count);

        // Kaynak süzgeci ve imleçli sayfalama.
        var onlyReceipts = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?sources={ReceiptSource}"))!;
        Assert.Equal(receipt.Id, Assert.Single(onlyReceipts.Items).RecordId);
        var first = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?take=1"))!;
        var before = Uri.EscapeDataString(first.NextBefore!.Value.ToString("O", CultureInfo.InvariantCulture));
        var second = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?take=1&before={before}"))!;
        Assert.Equal(issued.Invoice.Id, Assert.Single(second.Items).RecordId);
    }

    [Fact]
    public async Task Timeline_is_empty_for_a_customer_without_an_account_and_rejects_invalid_filters()
    {
        var (_, admin, _) = await TenantWithAdminAsync();
        using var client = await LoginAsync(admin);
        var company = await CreateCompanyAsync(client, "Carisiz A.Ş.");

        var timeline = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Contains(SalesSource, timeline.Sources);
        Assert.Contains(PurchaseSource, timeline.Sources);
        Assert.Contains(DisbursementSource, timeline.Sources);
        Assert.Empty(timeline.Items);

        // Geçersiz kaynak anahtarı mevcut kalıpla 400 döner.
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/crm/companies/{company.Id}/timeline?sources=accounting.nope")).StatusCode);

        // Depo süzgeci: geçersiz taraf kimliği doğrulama hatasıdır.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync($"{Sales}?partyId=not-a-guid")).StatusCode);
    }

    [Fact]
    public async Task Timeline_never_shows_another_tenants_invoices()
    {
        var (_, adminA, _) = await TenantWithAdminAsync();
        var (_, adminB, _) = await TenantWithAdminAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var companyA = await CreateCompanyAsync(clientA, "A Tenant A.Ş.");
        var accountA = await CreateAccountAsync(clientA, companyA.PartyId!.Value);
        await PostAsync(clientA, Sales, InvoiceValues(accountA.Id, 100m));
        var companyB = await CreateCompanyAsync(clientB, "B Tenant A.Ş.");

        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/crm/companies/{companyA.Id}/timeline")).StatusCode);
        var own = (await clientB.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{companyB.Id}/timeline"))!;
        Assert.Contains(SalesSource, own.Sources);
        Assert.Empty(own.Items);

        // Depo süzgeci de başka tenant'ın carisine uzanmaz.
        Assert.Empty((await clientB.GetFromJsonAsync<RecordPageResponse>($"{Sales}?partyId={companyA.PartyId}"))!.Items);
    }

    [Fact]
    public async Task Timeline_accounting_sources_follow_permission_and_closed_sections()
    {
        var (tenant, admin, operatingId) = await TenantWithAdminAsync();
        using var adminClient = await LoginAsync(admin);
        var company = await CreateCompanyAsync(adminClient, "Yetki A.Ş.");
        var account = await CreateAccountAsync(adminClient, company.PartyId!.Value);
        await PostAsync(adminClient, Sales, InvoiceValues(account.Id, 100m));
        await PostAsync(adminClient, Receipts, new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["paymentDate"] = Iso(Today), ["amount"] = 10m, ["method"] = "cash",
        });

        // Muhasebe izni yok: kaynak da satır da yok.
        var crmOnly = await factory.CreateUserAsync(tenant);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(crmOnly.Id, tenant.Id), operatingId);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead], Scope.All, crmOnly);
        using var crmOnlyClient = await LoginAsync(crmOnly);
        var withoutAccounting = (await crmOnlyClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.DoesNotContain(withoutAccounting.Sources, s => s.StartsWith("accounting.", StringComparison.Ordinal));
        Assert.Empty(withoutAccounting.Items);

        // Yalnız satış faturası okuma izni: yalnız o kaynak.
        var reader = await factory.CreateUserAsync(tenant);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(reader.Id, tenant.Id), operatingId);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, SalesInvoicesRead], Scope.All, reader);
        using var readerClient = await LoginAsync(reader);
        var visible = (await readerClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Equal([SalesSource], visible.Sources.Where(s => s.StartsWith("accounting.", StringComparison.Ordinal)));
        Assert.Equal([AccountingAccess.SalesInvoiceEntityKey], visible.Items.Select(i => i.EntityKey));

        // Satış faturaları bölümü kapalı (ADR-0062): tahsilat da bu bölüme bağlıdır; ikisinin de kaynağı ve satırı yok, alış bölümü açık kalır.
        // Satıştan iadeler ve e-Belge bölümleri satış faturalarına bağlıdır; birlikte kapatılır.
        await CloseSectionAsync(adminClient, AccountingAccess.EDocumentsFeature + "," + AccountingAccess.SalesInvoicesFeature + ",accounting.sales-returns");
        var closed = (await adminClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.DoesNotContain(SalesSource, closed.Sources);
        Assert.DoesNotContain(ReceiptSource, closed.Sources);
        Assert.Contains(PurchaseSource, closed.Sources);
        Assert.Contains(DisbursementSource, closed.Sources);
        Assert.DoesNotContain(closed.Items, i => i.EntityKey is AccountingAccess.SalesInvoiceEntityKey or AccountingAccess.ReceiptEntityKey);

        // Alış faturası depo süzgeci taraf kaydına göre çalışır (alış kaynağı ayrı bölümdür).
        Assert.Empty((await adminClient.GetFromJsonAsync<RecordPageResponse>($"{Purchases}?partyId={company.PartyId}"))!.Items);
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin, Guid OperatingCompanyId)> TenantWithAdminAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        var operating = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return (tenant, admin, operating.Id);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<CompanyDto> CreateCompanyAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var company = (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
        Assert.NotNull(company.PartyId);
        return company;
    }

    private static Task<RecordResponse> CreateAccountAsync(HttpClient client, Guid partyId) =>
        PostAsync(client, Accounts, new JsonObject
        {
            ["partyId"] = partyId.ToString(), ["isCustomer"] = true, ["isSupplier"] = false, ["currency"] = "TRY", ["paymentTermDays"] = 0,
        });

    private static JsonObject InvoiceValues(Guid accountId, decimal net) => new()
    {
        ["accountId"] = accountId.ToString(), ["invoiceDate"] = Iso(Today),
        ["lines"] = new JsonArray(new JsonObject { ["name"] = "Hizmet", ["quantity"] = 1m, ["unitPrice"] = net, ["taxRatePercent"] = 20m }),
    };

    private static async Task<IssueInvoiceResponse> IssueAsync(HttpClient client, string kind, RecordResponse invoice)
    {
        var response = await client.PostAsJsonAsync($"/api/accounting/{kind}/{invoice.Id}/issue", new IssueInvoiceRequest(invoice.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!;
    }

    private static async Task CloseSectionAsync(HttpClient client, string feature)
    {
        var setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == "accounting.features.disabled");
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { ["accounting.features.disabled"] = new(feature, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
