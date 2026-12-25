using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Accounting;
using Modulix.Shared.Auth;
using Modulix.Shared.Contracts;
using Modulix.Shared.Crm;
using Modulix.Shared.Logistics;
using Modulix.Shared.Orders;
using Modulix.Shared.Records;
using static Modulix.Modules.Orders.OrdersModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Paketin otomatik bileşenlerinin siparişe taşınması: tam ve kısmi dönüşüm, iptal sonrası yeniden alım, değişiklik talebi, sözleşme ve taşıma
/// köprülerine sızmama, tenant izolasyonu ve yetki.
/// </summary>
public class OrderPackageComponentTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string QuoteLines = "/api/crm/quote-lines";

    [Fact]
    public async Task Full_conversion_carries_automatic_components_with_zero_amounts_and_keeps_totals()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        QuoteDto quote = await AcceptedPackageQuoteAsync(admin, s.CompanyId, "A", 2m);

        AcceptedQuoteDto handover = (await admin.GetFromJsonAsync<AcceptedQuoteDto>($"/api/crm/quotes/{quote.Id}/handover"))!;
        Assert.Equal(3, handover.Lines.Count(l => l.IsPackageComponent));
        Assert.All(handover.Lines.Where(l => l.IsPackageComponent), l => Assert.Equal((0m, 0m, 0m, 0m), (l.UnitPrice, l.Net, l.Tax, l.Gross)));

        OrderSourceDto preview = (await admin.GetFromJsonAsync<OrderSourceDto>($"/api/orders/from-quote/{quote.Id}"))!;
        OrderSourceLineDto package = preview.Lines.Single(l => !l.IsPackageComponent);
        Assert.All(preview.Lines.Where(l => l.IsPackageComponent), l => Assert.Equal(package.StableKey, l.ParentLineKey));

        OrderDto order = await CreateOrderAsync(admin, quote.Id);
        Assert.Equal((quote.NetTotal, quote.TaxTotal, quote.GrossTotal), (order.NetTotal, order.TaxTotal, order.GrossTotal));
        List<OrderLineDto> lines = await OrderLinesAsync(admin, order.Id);
        // Elle eklenen (tanımdan gelmeyen) PackageChild satırı da kendi fiyatı devredilmeden, 0 tutarla siparişe girer.
        Assert.Equal(new[] { 2m, 2m, 7m, 10m }, lines.Select(l => l.Quantity).OrderBy(q => q).ToArray());
        OrderLineDto manual = lines.Single(l => l.Name == "Elle");
        Assert.Equal((0m, 0m, 0m), (manual.UnitPrice, manual.Net, manual.Gross));
        Assert.All(lines.Where(l => l.ParentSourceLineKey is not null), l => Assert.Equal((0m, 0m, 0m), (l.UnitPrice, l.Net, l.Gross)));

        OrderSourceDto after = (await admin.GetFromJsonAsync<OrderSourceDto>($"/api/orders/from-quote/{quote.Id}"))!;
        Assert.True(after.FullyConverted);
    }

    [Fact]
    public async Task Partial_conversion_derives_components_rejects_their_keys_and_releases_them_on_cancel()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        QuoteDto quote = await AcceptedPackageQuoteAsync(admin, s.CompanyId, "B", 10m);
        OrderSourceDto preview = (await admin.GetFromJsonAsync<OrderSourceDto>($"/api/orders/from-quote/{quote.Id}"))!;
        Guid package = preview.Lines.Single(l => !l.IsPackageComponent).StableKey;
        Guid component = preview.Lines.First(l => l.IsPackageComponent).StableKey;

        HttpResponseMessage rejected = await admin.PostAsJsonAsync($"/api/orders/from-quote/{quote.Id}",
            new CreateOrderFromQuoteRequest("Partial", [new(package, 3m), new(component, 1m)]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<PagedResult<OrderDto>>($"/api/orders/orders?sourceQuoteId={quote.Id}"))!.Items);

        OrderDto first = await CreateOrderAsync(admin, quote.Id, new CreateOrderFromQuoteRequest("Partial", [new(package, 3m)]));
        Assert.Equal(new[] { 2.1m, 3m, 3m, 15m }, await QuantitiesAsync(admin, first.Id));
        OrderDto second = await CreateOrderAsync(admin, quote.Id, new CreateOrderFromQuoteRequest("Partial", [new(package, 7m)]));
        Assert.Equal(new[] { 4.9m, 7m, 7m, 35m }, await QuantitiesAsync(admin, second.Id));
        Assert.Equal(quote.GrossTotal, first.GrossTotal + second.GrossTotal);

        await TransitionAsync(admin, second.Id, "cancel", "Vazgeçildi");
        OrderDto again = await CreateOrderAsync(admin, quote.Id, new CreateOrderFromQuoteRequest("Partial", [new(package, 7m)]));
        Assert.Equal(new[] { 4.9m, 7m, 7m, 35m }, await QuantitiesAsync(admin, again.Id));
    }

    [Fact]
    public async Task Change_requests_scale_components_with_the_package_and_refuse_direct_component_quantities()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        QuoteDto quote = await AcceptedPackageQuoteAsync(admin, s.CompanyId, "C", 10m);
        OrderDto order = await CreateOrderAsync(admin, quote.Id);
        await TransitionAsync(admin, order.Id, "submit-for-approval");
        await TransitionAsync(approver, order.Id, "approve");
        List<OrderLineDto> lines = await OrderLinesAsync(admin, order.Id);
        OrderLineDto package = lines.Single(l => l.ParentSourceLineKey is null);
        OrderLineDto component = lines.First(l => l.ParentSourceLineKey is not null);
        string url = $"/api/orders/orders/{order.Id}/change-requests";

        HttpResponseMessage direct = await admin.PostAsJsonAsync(url, new OrderChangeRequestInputDto("Bileşen azalsın", Lines: [new(component.Id, 1m)]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, direct.StatusCode);

        HttpResponseMessage created = await admin.PostAsJsonAsync(url, new OrderChangeRequestInputDto("Paket azaldı", Lines: [new(package.Id, 5m)]));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        OrderChangeRequestDto request = (await created.Content.ReadFromJsonAsync<OrderChangeRequestDto>())!;
        Assert.Equal(package.Id, Assert.Single(request.Changes.Lines).LineId);

        HttpResponseMessage applied = await approver.PostAsJsonAsync($"/api/orders/change-requests/{request.Id}/approve", new DecideOrderChangeRequest(request.Version));
        Assert.True(applied.StatusCode == HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        Assert.Equal(new[] { 3.5m, 5m, 5m, 25m },
            (await OrderLinesAsync(admin, order.Id)).Select(l => l.Quantity - l.CancelledQuantity).OrderBy(q => q).ToArray());

        // Azaltmayla deftere serbest kalan 5 paket, bileşenleriyle orantılı olarak yeniden alınabilir.
        OrderDto released = await CreateOrderAsync(admin, quote.Id, new CreateOrderFromQuoteRequest("Partial", [new(package.SourceQuoteLineKey, 5m)]));
        Assert.Equal(new[] { 3.5m, 5m, 5m, 25m }, await QuantitiesAsync(admin, released.Id));
        Assert.True((await admin.GetFromJsonAsync<OrderSourceDto>($"/api/orders/from-quote/{quote.Id}"))!.FullyConverted);
    }

    [Fact]
    public async Task Invoice_preview_and_draft_leave_components_out_and_keep_the_order_amounts()
    {
        S s = await SetUpAsync(accounting: true);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        QuoteDto quote = await AcceptedPackageQuoteAsync(admin, s.CompanyId, "F", 2m);
        OrderDto order = await CreateOrderAsync(admin, quote.Id);
        await TransitionAsync(admin, order.Id, "submit-for-approval");
        await TransitionAsync(approver, order.Id, "approve");

        HttpResponseMessage account = await admin.PostAsJsonAsync($"/api/records/{AccountingAccess.AccountEntityKey}",
            new RecordWriteRequest(new JsonObject { ["partyId"] = order.PartyId.ToString(), ["isCustomer"] = true, ["currency"] = "TRY" }));
        Assert.True(account.StatusCode == HttpStatusCode.Created, await account.Content.ReadAsStringAsync());

        HttpResponseMessage response = await admin.PostAsJsonAsync("/api/accounting/sales-invoices/from-order/preview",
            new FromOrderRequest(order.Id, s.LegalCompanyId));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        FromOrderPreviewDto preview = (await response.Content.ReadFromJsonAsync<FromOrderPreviewDto>())!;
        Assert.Equal("Kalem", Assert.Single(preview.Lines).Name);
        Assert.Equal((order.NetTotal, order.TaxTotal, order.GrossTotal), (preview.NetTotal, preview.TaxTotal, preview.GrossTotal));

        HttpResponseMessage created = await admin.PostAsJsonAsync("/api/accounting/sales-invoices/from-order", new FromOrderRequest(order.Id, s.LegalCompanyId));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        RecordResponse draft = (await created.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Single(draft.Values["lines"]!.AsArray());
        Assert.Equal(order.GrossTotal, draft.Values["grossTotal"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task Components_of_an_unselected_optional_package_are_not_taken()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        QuoteDto quote = await AcceptedPackageQuoteAsync(admin, s.CompanyId, "G", 2m, optionalPackages: 3m);

        // Tanım gereği opsiyonel paketin de bileşenleri teklifte vardır (2 + 2 otomatik, 1 + 1 elle bileşen), yalnız seçili paketinkiler devredilir.
        AcceptedQuoteDto handover = (await admin.GetFromJsonAsync<AcceptedQuoteDto>($"/api/crm/quotes/{quote.Id}/handover"))!;
        Assert.Equal(3, handover.Lines.Count(l => l.IsPackageComponent));
        OrderDto order = await CreateOrderAsync(admin, quote.Id);
        Assert.Equal(new[] { 2m, 2m, 7m, 10m }, await QuantitiesAsync(admin, order.Id));
    }

    [Fact]
    public async Task Contract_and_transport_bridges_do_not_see_package_components()
    {
        S s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        QuoteDto quote = await AcceptedPackageQuoteAsync(admin, s.CompanyId, "D", 2m);

        QuoteSourceDto contract = (await admin.GetFromJsonAsync<QuoteSourceDto>($"/api/contracts/from-quote/{quote.Id}"))!;
        Assert.Equal("Kalem", Assert.Single(contract.Lines).Name);

        TransportRequestFromQuotePreviewDto transport = (await admin.GetFromJsonAsync<TransportRequestFromQuotePreviewDto>($"/api/logistics/requests/from-quote/{quote.Id}/preview"))!;
        Assert.Equal(["Kalem"], transport.LineNames);
    }

    [Fact]
    public async Task Components_stay_inside_the_tenant_and_need_the_financial_permission()
    {
        S a = await SetUpAsync();
        S b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        QuoteDto quote = await AcceptedPackageQuoteAsync(adminA, a.CompanyId, "E", 2m);

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/orders/from-quote/{quote.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync($"/api/orders/from-quote/{quote.Id}", new CreateOrderFromQuoteRequest())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/crm/quotes/{quote.Id}/handover")).StatusCode);

        ModulixUser limited = await factory.CreateUserAsync(a.Tenant);
        await factory.CreateRoleAsync(a.Tenant.Id, [OrdersRead, OrdersCreate, Modulix.Modules.Crm.CrmModule.Permissions.QuotesRead], Scope.All, limited);
        using HttpClient limitedClient = await LoginAsync(limited);
        Assert.Equal(HttpStatusCode.Forbidden, (await limitedClient.PostAsJsonAsync($"/api/orders/from-quote/{quote.Id}", new CreateOrderFromQuoteRequest())).StatusCode);
        Assert.Empty((await adminA.GetFromJsonAsync<PagedResult<OrderDto>>($"/api/orders/orders?sourceQuoteId={quote.Id}"))!.Items);
    }

    // ---- yardımcılar

    private sealed record S(Core.Platform.Tenant Tenant, ModulixUser Admin, ModulixUser Approver, Guid CompanyId, Guid LegalCompanyId = default);

    /// <summary>Bileşen miktarları 1 ve 5 olan paket (+ elle eklenen bir PackageChild satırı) içeren, kabul edilmiş teklif.</summary>
    private static async Task<QuoteDto> AcceptedPackageQuoteAsync(HttpClient client, Guid companyId, string tag, decimal packages, decimal? optionalPackages = null)
    {
        MeasureUnitDto unit = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest($"U{tag}", $"Adet {tag}", "count"));

        async Task<ProductDto> ProductAsync(string code) =>
            await PostAsync<ProductDto>(client, "/api/crm/products", new SaveProductRequest(code, $"Ürün {code}", unit.Id, Status: "Active", QuantityPrecision: 2));

        ProductDto package = await ProductAsync($"PK-{tag}");
        decimal[] componentQuantities = [1m, 5m];
        for (int i = 0; i < componentQuantities.Length; i++)
        {
            ProductDto component = await ProductAsync($"BL-{tag}-{i}");
            await PostAsync<ProductComponentDto>(client, "/api/crm/product-components",
                new SaveProductComponentRequest(package.Id, component.Id, componentQuantities[i], IsOptional: false));
        }

        QuoteDto quote = await PostAsync<QuoteDto>(client, "/api/crm/quotes", new SaveQuoteRequest("Teklif", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        QuoteLineDto line = await PostAsync<QuoteLineDto>(client, QuoteLines,
            new SaveQuoteLineRequest(quote.Id, "Kalem", "Product", package.Id, packages, 100m, null, TaxRatePercent: 20m));
        ProductDto extra = await ProductAsync($"EK-{tag}");
        if (optionalPackages is { } optional)
        {
            QuoteLineDto unselected = await PostAsync<QuoteLineDto>(client, QuoteLines,
                new SaveQuoteLineRequest(quote.Id, "Opsiyonel", "Product", package.Id, optional, 100m, null, TaxRatePercent: 20m, Role: "Optional"));
            await PostAsync<QuoteLineDto>(client, QuoteLines,
                new SaveQuoteLineRequest(quote.Id, "Seçilmemiş elle", "Product", extra.Id, 4m, 10m, null, TaxRatePercent: 20m, Role: "PackageChild",
                    ParentStableKey: unselected.StableKey));
        }

        await PostAsync<QuoteLineDto>(client, QuoteLines,
            new SaveQuoteLineRequest(quote.Id, "Elle", "Product", extra.Id, 7m, 10m, null, TaxRatePercent: 20m, Role: "PackageChild", ParentStableKey: line.StableKey));

        await QuoteTransitionAsync(client, quote.Id, "present");
        return await QuoteTransitionAsync(client, quote.Id, "record-accepted");
    }

    private static async Task<QuoteDto> QuoteTransitionAsync(HttpClient client, Guid id, string action)
    {
        QuoteDto current = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{id}"))!;
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/crm/quotes/{id}/{action}", new QuoteTransitionRequest(current.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<QuoteDto>())!;
    }

    private static async Task<OrderDto> CreateOrderAsync(HttpClient client, Guid quoteId, CreateOrderFromQuoteRequest? request = null)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/orders/from-quote/{quoteId}", request ?? new CreateOrderFromQuoteRequest());
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<OrderDto>())!;
    }

    private static async Task TransitionAsync(HttpClient client, Guid id, string action, string? reason = null)
    {
        OrderDto current = (await client.GetFromJsonAsync<OrderDto>($"/api/orders/orders/{id}"))!;
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/orders/orders/{id}/{action}", new OrderTransitionRequest(current.Version, reason));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<List<OrderLineDto>> OrderLinesAsync(HttpClient client, Guid orderId) =>
        (await client.GetFromJsonAsync<PagedResult<OrderLineDto>>($"/api/orders/order-lines?orderId={orderId}"))!.Items.ToList();

    private static async Task<decimal[]> QuantitiesAsync(HttpClient client, Guid orderId) =>
        (await OrderLinesAsync(client, orderId)).Select(l => l.Quantity).OrderBy(q => q).ToArray();

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{url} {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task<S> SetUpAsync(bool accounting = false)
    {
        Core.Platform.Tenant tenant = await factory.CreateTenantAsync();
        foreach (string module in new[] { "crm", "orders", "contracts", "logistics" })
        {
            await factory.SetModuleAsync(tenant.Id, module, enabled: true);
        }

        Guid legalCompanyId = default;
        if (accounting)
        {
            await factory.SetModuleAsync(tenant.Id, AccountingAccess.ModuleKey, enabled: true);
            legalCompanyId = (await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true)).Id;
        }

        ModulixUser admin = await factory.CreateUserAsync(tenant);
        ModulixUser approver = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin, approver);
        using HttpClient client = await LoginAsync(admin);
        CompanyDto company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        return new S(tenant, admin, approver, company.Id, legalCompanyId);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
