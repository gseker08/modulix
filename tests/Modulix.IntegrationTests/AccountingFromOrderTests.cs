using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Modulix.Core.Contracts.Currency;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Accounting;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Orders;
using Modulix.Shared.Records;
using Orders = Modulix.Modules.Orders.OrdersModule.Permissions;
using static Modulix.Modules.Accounting.AccountingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Muhasebe dilim 5: siparişten satış faturası. Mutlu yol (taslak, kalemler, kaynak sipariş, birim fiyat), kısmi faturalama ve kalan, doğrulamalar
/// (taslak sipariş, cari yok, kalan aşımı, yinelenen kalem), defter bağları (taslak silme, taslak kalem değişimi, kesilmiş fatura iptali),
/// tenant izolasyonu ve yetki (fatura yazma izni, sipariş tutarı görme izni).
/// </summary>
public class AccountingFromOrderTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Accounts = "/api/records/" + AccountingAccess.AccountEntityKey;
    private const string Sales = "/api/records/" + AccountingAccess.SalesInvoiceEntityKey;
    private const string FromOrder = "/api/accounting/sales-invoices/from-order";

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Whole_order_becomes_a_draft_with_source_order_and_a_second_request_finds_nothing_left()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(admin, s);
        await CreateAccountAsync(admin, order.PartyId);

        FromOrderPreviewDto preview = await PreviewAsync(admin, new FromOrderRequest(order.Id, s.CompanyId));
        Assert.Equal(2, preview.Lines.Count);
        Assert.Equal(2760m, preview.GrossTotal);
        Assert.Equal((2m, 1000m, 2m), (preview.Lines[0].Quantity, preview.Lines[0].UnitPrice, preview.Lines[0].RemainingQuantity));
        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>(Sales))!.Items);

        RecordResponse draft = await CreateAsync(admin, new FromOrderRequest(order.Id, s.CompanyId, Notes: "Siparişten"));
        Assert.Equal("draft", draft.Values["status"]!.GetValue<string>());
        Assert.Equal(order.Number, draft.Values["sourceOrderNumber"]!.GetValue<string>());
        Assert.Equal(order.Id.ToString(), draft.Values["sourceOrderId"]!.GetValue<string>());
        Assert.Equal(2760m, draft.Values["grossTotal"]!.GetValue<decimal>());
        JsonArray lines = draft.Values["lines"]!.AsArray();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.NotNull(l!["sourceOrderLineId"]));
        Assert.Equal(1000m, lines[0]!["unitPrice"]!.GetValue<decimal>());

        ValidationProblemDetails none = await ValidationProblemAsync(await admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.CompanyId)));
        Assert.True(none.Errors.ContainsKey("lines"));
    }

    [Fact]
    public async Task Partial_billing_leaves_the_rest_and_over_billing_or_duplicate_lines_are_rejected()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(admin, s);
        await CreateAccountAsync(admin, order.PartyId);
        FromOrderPreviewDto all = await PreviewAsync(admin, new FromOrderRequest(order.Id, s.CompanyId));
        Guid server = all.Lines[0].OrderLineId;

        RecordResponse first = await CreateAsync(admin, new FromOrderRequest(order.Id, s.CompanyId, Lines: [new FromOrderLineRequest(server, 1m)]));
        Assert.Equal(1200m, first.Values["grossTotal"]!.GetValue<decimal>());

        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(
            order.Id, s.CompanyId, Lines: [new FromOrderLineRequest(server, 2m)])))).Errors.ContainsKey("lines"));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(
            order.Id, s.CompanyId, Lines: [new FromOrderLineRequest(server, 0.5m), new FromOrderLineRequest(server, 0.5m)])))).Errors.ContainsKey("lines"));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(
            order.Id, s.CompanyId, Lines: [new FromOrderLineRequest(Guid.NewGuid(), 1m)])))).Errors.ContainsKey("lines"));

        // Kalan: sunucundan 1 ve kurulumun tamamı.
        FromOrderPreviewDto rest = await PreviewAsync(admin, new FromOrderRequest(order.Id, s.CompanyId));
        Assert.Equal([1m, 1m], rest.Lines.Select(l => l.Quantity));
        Assert.Equal(1560m, rest.GrossTotal);
        await CreateAsync(admin, new FromOrderRequest(order.Id, s.CompanyId));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.CompanyId)))).Errors.ContainsKey("lines"));
    }

    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(1, 2, 0)]
    public async Task Slices_of_one_order_line_add_up_to_the_order_line_net(int first, int second, int third)
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);

        // 3 adet, 100,00 net: birim fiyat 33,3333; dilimler ayrı yuvarlanınca 99,99 kalırdı.
        OrderDto order = await ApprovedOrderAsync(admin, s, ("Paket", 3m, 33.333333m));
        await CreateAccountAsync(admin, order.PartyId);
        Guid line = (await PreviewAsync(admin, new FromOrderRequest(order.Id, s.CompanyId))).Lines[0].OrderLineId;

        List<decimal> nets = [];
        foreach (int quantity in new[] { first, second, third }.Where(q => q > 0))
        {
            FromOrderRequest request = new(order.Id, s.CompanyId, Lines: [new FromOrderLineRequest(line, quantity)]);
            FromOrderPreviewDto preview = await PreviewAsync(admin, request);
            Assert.Empty(preview.Warnings);
            nets.Add((await CreateAsync(admin, request)).Values["netTotal"]!.GetValue<decimal>());
        }

        Assert.Equal(100m, nets.Sum());
    }

    [Fact]
    public async Task Draft_order_and_missing_account_or_other_company_are_rejected()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto draftOrder = await CreateOrderAsync(admin, s.CrmCompanyId);
        await CreateAccountAsync(admin, draftOrder.PartyId);
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(draftOrder.Id, s.CompanyId)))).Errors.Count > 0);

        OrderDto order = await ApprovedOrderAsync(admin, s);
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.OtherCompanyId)))).Errors.ContainsKey("companyId"));

        // Başka şirkette cari olsa bile sipariş ilk faturalandığı şirkette kalır.
        await CreateAccountAsync(admin, order.PartyId, s.OtherCompanyId);
        await CreateAsync(admin, new FromOrderRequest(order.Id, s.CompanyId, Lines: [new FromOrderLineRequest((await PreviewAsync(admin, new FromOrderRequest(order.Id, s.CompanyId))).Lines[0].OrderLineId, 1m)]));
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.OtherCompanyId)))).Errors.ContainsKey("companyId"));
    }

    [Fact]
    public async Task Deleting_the_draft_editing_its_lines_and_cancelling_the_issued_invoice_give_the_quantity_back()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(admin, s);
        await CreateAccountAsync(admin, order.PartyId);

        // Taslak silinince serbest kalır.
        RecordResponse draft = await CreateAsync(admin, new FromOrderRequest(order.Id, s.CompanyId));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Sales}/{draft.Id}?version={draft.Version}")).StatusCode);
        Assert.Equal(2, (await PreviewAsync(admin, new FromOrderRequest(order.Id, s.CompanyId))).Lines.Count);

        // Taslak kalem değişimi: kaynaklı kalemin miktarı 2 -> 1 olunca 1 serbest kalır; artış kalanı aşamaz; yeni kaynak kalem uydurulamaz.
        draft = await CreateAsync(admin, new FromOrderRequest(order.Id, s.CompanyId));
        JsonArray current = draft.Values["lines"]!.AsArray();
        string serverLine = current[0]!["sourceOrderLineId"]!.GetValue<string>();
        string serviceLine = current[1]!["sourceOrderLineId"]!.GetValue<string>();
        JsonObject Edit(decimal serverQuantity, string? extraSource = null)
        {
            JsonArray array = [Line("Sunucu", serverQuantity, 1000m, serverLine), Line("Kurulum", 1m, 300m, serviceLine)];
            if (extraSource is not null)
            {
                array.Add(Line("Uydurma", 1m, 10m, extraSource));
            }

            return new JsonObject { ["lines"] = array };
        }

        HttpResponseMessage lowered = await admin.PutAsJsonAsync($"{Sales}/{draft.Id}", new RecordWriteRequest(Edit(1m), draft.Version));
        Assert.True(lowered.StatusCode == HttpStatusCode.OK, await lowered.Content.ReadAsStringAsync());
        RecordResponse afterEdit = (await lowered.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal(serverLine, afterEdit.Values["lines"]!.AsArray()[0]!["sourceOrderLineId"]!.GetValue<string>());
        FromOrderPreviewDto freed = await PreviewAsync(admin, new FromOrderRequest(order.Id, s.CompanyId));
        Assert.Equal(1m, Assert.Single(freed.Lines).Quantity);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PutAsJsonAsync($"{Sales}/{draft.Id}", new RecordWriteRequest(Edit(3m), afterEdit.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PutAsJsonAsync($"{Sales}/{draft.Id}", new RecordWriteRequest(Edit(1m, Guid.NewGuid().ToString()), afterEdit.Version))).StatusCode);

        // Genel uçtan yeni faturaya kaynak sipariş kalemi yazılamaz.
        RecordResponse account = (await admin.GetFromJsonAsync<RecordPageResponse>(Accounts))!.Items.Single();
        HttpResponseMessage forged = await admin.PostAsJsonAsync(Sales, new RecordWriteRequest(new JsonObject
        {
            ["accountId"] = account.Id.ToString(), ["invoiceDate"] = Iso(DateOnly.FromDateTime(DateTime.UtcNow)),
            ["lines"] = new JsonArray(Line("Uydurma", 1m, 10m, serverLine)),
        }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, forged.StatusCode);

        // Kesilmiş fatura iptal edilince serbest kalır.
        RecordResponse remaining = await CreateAsync(admin, new FromOrderRequest(order.Id, s.CompanyId));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.CompanyId))).StatusCode);
        HttpResponseMessage issued = await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{remaining.Id}/issue", new IssueInvoiceRequest(remaining.Version));
        Assert.True(issued.StatusCode == HttpStatusCode.OK, await issued.Content.ReadAsStringAsync());
        RecordResponse issuedInvoice = (await issued.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
        Assert.Equal(order.Number, issuedInvoice.Values["sourceOrderNumber"]!.GetValue<string>());
        HttpResponseMessage cancelled = await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{remaining.Id}/cancel", new CancelInvoiceRequest(issuedInvoice.Version, "Yanlış fatura"));
        Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        Assert.Single((await PreviewAsync(admin, new FromOrderRequest(order.Id, s.CompanyId))).Lines, l => l.Name == "Sunucu" && l.Quantity == 1m);
    }

    [Fact]
    public async Task Draft_from_order_cannot_move_to_another_account()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(admin, s);
        await CreateAccountAsync(admin, order.PartyId);
        HttpResponseMessage otherCrm = await admin.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Başka Ltd."));
        Assert.Equal(HttpStatusCode.Created, otherCrm.StatusCode);
        Guid otherParty = (await otherCrm.Content.ReadFromJsonAsync<CompanyDto>())!.PartyId!.Value;
        RecordResponse otherAccount = await CreateAccountAsync(admin, otherParty);

        RecordResponse draft = await CreateAsync(admin, new FromOrderRequest(order.Id, s.CompanyId));
        HttpResponseMessage moved = await admin.PutAsJsonAsync($"{Sales}/{draft.Id}", new RecordWriteRequest(new JsonObject { ["accountId"] = otherAccount.Id.ToString() }, draft.Version));
        Assert.True((await ValidationProblemAsync(moved)).Errors.ContainsKey("accountId"));
    }

    [Fact]
    public async Task Parallel_from_order_requests_for_the_same_remainder_do_not_leak_a_server_error()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(admin, s);
        await CreateAccountAsync(admin, order.PartyId);

        HttpResponseMessage[] results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.CompanyId))));
        Assert.DoesNotContain(results, r => (int)r.StatusCode >= 500);
        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.True(r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity));
        Assert.Single((await admin.GetFromJsonAsync<RecordPageResponse>(Sales))!.Items);
    }

    [Fact]
    public async Task The_account_is_chosen_by_the_order_currency()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto dollarOrder = await ApprovedOrderAsync(admin, s, "USD");
        OrderDto liraOrder = await ApprovedOrderAsync(admin, s);
        RecordResponse lira = await CreateAccountAsync(admin, dollarOrder.PartyId);

        // Yalnız TRY carisi varken USD sipariş faturalanmaz; defter değişmez.
        ValidationProblemDetails missing = await ValidationProblemAsync(await admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(dollarOrder.Id, s.CompanyId)));
        string message = Assert.Single(missing.Errors["companyId"]);
        Assert.Contains("USD", message);
        Assert.Contains("cari açın", message);
        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>(Sales))!.Items);

        // Erişilemeyen (başka) şirketteki USD cari seçilmez.
        await CreateAccountAsync(admin, dollarOrder.PartyId, s.OtherCompanyId, "USD");
        using HttpClient biller = await LoginAsync(s.Biller);
        Assert.Contains("USD", Assert.Single((await ValidationProblemAsync(await biller.PostAsJsonAsync(FromOrder, new FromOrderRequest(dollarOrder.Id, s.CompanyId)))).Errors["companyId"]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await biller.PostAsJsonAsync(FromOrder, new FromOrderRequest(dollarOrder.Id, s.OtherCompanyId))).StatusCode);

        RecordResponse dollar = await CreateAccountAsync(admin, dollarOrder.PartyId, currency: "USD");
        FromOrderPreviewDto preview = await PreviewAsync(admin, new FromOrderRequest(dollarOrder.Id, s.CompanyId));
        Assert.Equal((dollar.Id, "USD"), (preview.AccountId, preview.Currency));
        Assert.Contains(preview.Warnings, w => w.Contains("kur"));
        Assert.Equal(2, preview.Lines.Count);
        // Reddedilen denemeler deftere yazmamıştır: faturalanan 0, kalan sipariş miktarı kadardır.
        Assert.All(preview.Lines, l => Assert.Equal((0m, l.OrderedQuantity), (l.BilledQuantity, l.RemainingQuantity)));

        FromOrderPreviewDto liraPreview = await PreviewAsync(admin, new FromOrderRequest(liraOrder.Id, s.CompanyId));
        Assert.Equal((lira.Id, "TRY"), (liraPreview.AccountId, liraPreview.Currency));
        Assert.Empty(liraPreview.Warnings);

        // Kur yokken taslak oluşur ama kesilemez; kur girilince kesilir ve yerel tutar dolar.
        RecordResponse draft = await CreateAsync(admin, new FromOrderRequest(dollarOrder.Id, s.CompanyId));
        Assert.Equal((dollar.Id.ToString(), "USD"), (draft.Values["accountId"]!.GetValue<string>(), draft.Values["currency"]!.GetValue<string>()));
        string issue = $"/api/accounting/sales-invoices/{draft.Id}/issue";
        Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(issue, new IssueInvoiceRequest(draft.Version)))).Errors.ContainsKey("currency"));
        HttpResponseMessage rate = await admin.PostAsJsonAsync("/api/records/" + CurrencyEntities.ExchangeRate, new RecordWriteRequest(new JsonObject
        {
            ["fromCurrency"] = "USD", ["toCurrency"] = "TRY", ["rate"] = 40m,
            ["validOn"] = Iso(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-7)), ["source"] = ExchangeRateSources.Manual,
        }));
        Assert.True(rate.StatusCode == HttpStatusCode.Created, await rate.Content.ReadAsStringAsync());
        HttpResponseMessage issued = await admin.PostAsJsonAsync(issue, new IssueInvoiceRequest(draft.Version));
        Assert.True(issued.StatusCode == HttpStatusCode.OK, await issued.Content.ReadAsStringAsync());
        RecordResponse invoice = (await issued.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
        Assert.Equal(40m, invoice.Values["exchangeRate"]!.GetValue<decimal>());
        Assert.Equal(110400m, invoice.Values["grossTotalLocal"]!.GetValue<decimal>());

        // USD faturaya tahsilat yalnız USD cariden; TRY carinin bakiyesi ve ekstresi etkilenmez.
        JsonObject Receipt(Guid accountId) => new()
        {
            ["accountId"] = accountId.ToString(), ["amount"] = 1000m, ["allocations"] = new JsonArray(new JsonObject { ["invoiceId"] = invoice.Id.ToString(), ["amount"] = 1000m }),
            ["paymentDate"] = Iso(DateOnly.Parse(invoice.Values["invoiceDate"]!.GetValue<string>(), CultureInfo.InvariantCulture)), ["method"] = "bank",
        };
        string payments = "/api/records/" + AccountingAccess.ReceiptEntityKey;
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(payments, new RecordWriteRequest(Receipt(lira.Id)))).StatusCode);
        HttpResponseMessage paid = await admin.PostAsJsonAsync(payments, new RecordWriteRequest(Receipt(dollar.Id)));
        Assert.True(paid.StatusCode == HttpStatusCode.Created, await paid.Content.ReadAsStringAsync());
        Assert.Equal(0m, (await admin.GetFromJsonAsync<RecordResponse>($"{Accounts}/{lira.Id}"))!.Values["balance"]!.GetValue<decimal>());
        Assert.Equal(1760m, (await admin.GetFromJsonAsync<RecordResponse>($"{Accounts}/{dollar.Id}"))!.Values["balance"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task No_account_or_an_unusable_account_in_the_order_currency_is_rejected()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(admin, s, "USD");

        ValidationProblemDetails none = await ValidationProblemAsync(await admin.PostAsJsonAsync(FromOrder + "/preview", new FromOrderRequest(order.Id, s.CompanyId)));
        Assert.Contains("USD", Assert.Single(none.Errors["companyId"]));

        // Kullanılabilir TRY cari olsa bile pasif ya da müşteri olmayan USD cari yerine ona düşülmez.
        await CreateAccountAsync(admin, order.PartyId);
        RecordResponse dollar = await CreateAccountAsync(admin, order.PartyId, currency: "USD");
        foreach (JsonObject change in new JsonObject[] { new() { ["status"] = "passive" }, new() { ["status"] = "active", ["isCustomer"] = false, ["isSupplier"] = true } })
        {
            HttpResponseMessage updated = await admin.PutAsJsonAsync($"{Accounts}/{dollar.Id}", new RecordWriteRequest(change, dollar.Version));
            Assert.True(updated.StatusCode == HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
            dollar = (await updated.Content.ReadFromJsonAsync<RecordResponse>())!;
            Assert.True((await ValidationProblemAsync(await admin.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.CompanyId)))).Errors.ContainsKey("companyId"));
        }

        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>(Sales))!.Items);
    }

    [Fact]
    public async Task Another_tenant_cannot_invoice_the_order()
    {
        Setup a = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        OrderDto order = await ApprovedOrderAsync(adminA, a);
        Setup b = await SetUpAsync();
        using HttpClient adminB = await LoginAsync(b.Admin);
        await CreateAccountAsync(adminB, (await CreateOrderAsync(adminB, b.CrmCompanyId)).PartyId);

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, b.CompanyId))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync(FromOrder + "/preview", new FromOrderRequest(order.Id, b.CompanyId))).StatusCode);
    }

    [Fact]
    public async Task Invoice_write_and_order_financials_permissions_are_required()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        OrderDto order = await ApprovedOrderAsync(admin, s);
        await CreateAccountAsync(admin, order.PartyId);

        using HttpClient reader = await LoginAsync(s.Reader);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.CompanyId))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(FromOrder + "/preview", new FromOrderRequest(order.Id, s.CompanyId))).StatusCode);

        using HttpClient noFinancials = await LoginAsync(s.NoFinancials);
        Assert.Equal(HttpStatusCode.Forbidden, (await noFinancials.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.CompanyId))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noFinancials.PostAsJsonAsync(FromOrder + "/preview", new FromOrderRequest(order.Id, s.CompanyId))).StatusCode);

        using HttpClient biller = await LoginAsync(s.Biller);
        Assert.Equal(HttpStatusCode.Created, (await biller.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.CompanyId))).StatusCode);
    }

    private sealed record Setup(Guid TenantId, ModulixUser Admin, ModulixUser Reader, ModulixUser NoFinancials, ModulixUser Biller, Guid CompanyId, Guid OtherCompanyId, Guid CrmCompanyId, ModulixUser Approver);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "orders", enabled: true);
        var company = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var other = await factory.CreateCompanyAsync(tenant.Id, "İkinci Şirket");
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var noFinancials = await factory.CreateUserAsync(tenant);
        var biller = await factory.CreateUserAsync(tenant);
        var approver = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin, approver);
        foreach (var user in new[] { reader, noFinancials, biller })
        {
            await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(user.Id, tenant.Id), company.Id);
        }

        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, SalesInvoicesRead, Orders.OrdersRead, Orders.FinancialsRead], reader);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, SalesInvoicesRead, SalesInvoicesWrite, Orders.OrdersRead], noFinancials);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, SalesInvoicesRead, SalesInvoicesWrite, Orders.OrdersRead, Orders.FinancialsRead], biller);
        using HttpClient client = await LoginAsync(admin);
        HttpResponseMessage crm = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        Assert.Equal(HttpStatusCode.Created, crm.StatusCode);
        return new Setup(tenant.Id, admin, reader, noFinancials, biller, company.Id, other.Id, (await crm.Content.ReadFromJsonAsync<CompanyDto>())!.Id, approver);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static JsonObject Line(string name, decimal quantity, decimal unitPrice, string? source = null)
    {
        JsonObject line = new() { ["name"] = name, ["quantity"] = quantity, ["unitPrice"] = unitPrice, ["taxRatePercent"] = 20m, ["discountPercent"] = 0m };
        if (source is not null)
        {
            line["sourceOrderLineId"] = source;
        }

        return line;
    }

    private static async Task<RecordResponse> CreateAccountAsync(HttpClient client, Guid partyId, Guid? companyId = null, string currency = "TRY")
    {
        JsonObject values = new() { ["partyId"] = partyId.ToString(), ["isCustomer"] = true, ["currency"] = currency };
        if (companyId is { } id)
        {
            values["companyId"] = id.ToString();
        }

        HttpResponseMessage response = await client.PostAsJsonAsync(Accounts, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<FromOrderPreviewDto> PreviewAsync(HttpClient client, FromOrderRequest request)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(FromOrder + "/preview", request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<FromOrderPreviewDto>())!;
    }

    private static async Task<RecordResponse> CreateAsync(HttpClient client, FromOrderRequest request)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(FromOrder, request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }

    private Task<OrderDto> ApprovedOrderAsync(HttpClient client, Setup s, params (string Name, decimal Quantity, decimal Price)[] lines) =>
        ApproveAsync(client, s, CreateOrderAsync(client, s.CrmCompanyId, lines));

    private Task<OrderDto> ApprovedOrderAsync(HttpClient client, Setup s, string currency) =>
        ApproveAsync(client, s, CreateOrderAsync(client, s.CrmCompanyId, currency));

    private async Task<OrderDto> ApproveAsync(HttpClient client, Setup s, Task<OrderDto> created)
    {
        OrderDto order = await created;
        await TransitionAsync(client, order.Id, "submit-for-approval");
        using HttpClient approver = await LoginAsync(s.Approver);
        return await TransitionAsync(approver, order.Id, "approve");
    }

    private static Task<OrderDto> CreateOrderAsync(HttpClient client, Guid crmCompanyId, params (string Name, decimal Quantity, decimal Price)[] lines) =>
        CreateOrderAsync(client, crmCompanyId, "TRY", lines);

    private static async Task<OrderDto> CreateOrderAsync(HttpClient client, Guid crmCompanyId, string currency, params (string Name, decimal Quantity, decimal Price)[] lines)
    {
        HttpResponseMessage create = await client.PostAsJsonAsync("/api/crm/quotes", new SaveQuoteRequest("Cihaz ve kurulum teklifi", crmCompanyId, Currency: currency, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        QuoteDto quote = (await create.Content.ReadFromJsonAsync<QuoteDto>())!;
        foreach ((string name, decimal quantity, decimal price) in lines.Length > 0 ? lines : [("Sunucu", 2m, 1000m), ("Kurulum", 1m, 300m)])
        {
            HttpResponseMessage added = await client.PostAsJsonAsync("/api/crm/quote-lines", new SaveQuoteLineRequest(quote.Id, name, "Free", null, quantity, price, null, "None", 0m, 20m, null, "Standard"));
            Assert.True(added.StatusCode == HttpStatusCode.Created, await added.Content.ReadAsStringAsync());
        }

        await QuoteTransitionAsync(client, quote.Id, "present");
        QuoteDto accepted = await QuoteTransitionAsync(client, quote.Id, "record-accepted");
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/orders/from-quote/{accepted.Id}", new CreateOrderFromQuoteRequest());
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<OrderDto>())!;
    }

    private static async Task<OrderDto> TransitionAsync(HttpClient client, Guid id, string action)
    {
        OrderDto current = (await client.GetFromJsonAsync<OrderDto>($"/api/orders/orders/{id}"))!;
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/orders/orders/{id}/{action}", new OrderTransitionRequest(current.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<OrderDto>())!;
    }

    private static async Task<QuoteDto> QuoteTransitionAsync(HttpClient client, Guid id, string action)
    {
        QuoteDto current = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{id}"))!;
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/crm/quotes/{id}/{action}", new QuoteTransitionRequest(current.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<QuoteDto>())!;
    }
}
