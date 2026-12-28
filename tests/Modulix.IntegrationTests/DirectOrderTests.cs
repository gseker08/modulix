using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Accounting;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Orders;
using Modulix.Shared.Records;
using static Modulix.Modules.Orders.OrdersModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>ADR-0023: tekliften bağımsız (doğrudan) sipariş. Mutlu yol, doğrulama, tenant izolasyonu ve yetki.</summary>
public class DirectOrderTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Url = "/api/orders/direct";

    [Fact]
    public async Task Direct_order_is_created_edited_and_goes_through_approval()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await ProductAsync(admin, price: 100m);

        var found = (await admin.GetFromJsonAsync<List<DirectOrderCatalogItemDto>>($"{Url}/catalog?search={product.Code}"))!;
        Assert.Equal((product.Id, 20m), (Assert.Single(found).ProductId, found[0].TaxRatePercent));
        var suggested = (await admin.GetFromJsonAsync<DirectOrderCatalogPriceDto>($"{Url}/catalog/{product.Id}/price?quantity=2&currency=TRY"))!;
        Assert.Equal(100m, suggested.UnitPrice);
        var inclusive = (await admin.GetFromJsonAsync<DirectOrderCatalogPriceDto>($"{Url}/catalog/{product.Id}/price?priceIncludesTax=true"))!;
        Assert.Equal(120m, inclusive.UnitPrice);

        var request = new SaveDirectOrderRequest(s.PartyId, Lines:
        [
            new(ProductId: product.Id, Quantity: 2m),
            new(Name: "Montaj", Kind: "Service", Quantity: 1m, UnitPrice: 300m, DiscountPercent: 10m, TaxRatePercent: 0m),
        ]);
        var preview = await PostAsync<DirectOrderPreviewDto>(admin, $"{Url}/preview", request);
        Assert.Equal((470m, 40m, 510m), (preview.NetTotal, preview.TaxTotal, preview.GrossTotal));
        Assert.Empty((await admin.GetFromJsonAsync<PagedResult<OrderDto>>("/api/orders/orders"))!.Items);

        var order = await CreateAsync(admin, request);
        Assert.Equal(("Draft", "Direct", "Anka Ltd.", "Anka Ltd."), (order.Status, order.AcceptanceMethod, order.Title, order.CustomerName));
        Assert.Null(order.SourceQuoteId);
        Assert.Equal((470m, 40m, 510m), (order.NetTotal, order.TaxTotal, order.GrossTotal));
        var lines = await LinesAsync(admin, order.Id);
        Assert.Equal([product.Name, "Montaj"], lines.Select(l => l.Name));
        Assert.Equal([100m, 300m], lines.Select(l => l.UnitPrice));
        Assert.All(lines, l => Assert.Null(l.SourceQuoteId));
        Assert.Equal(2, lines.Select(l => l.SourceQuoteLineKey).Distinct().Count());

        // Birinci kalem güncellenir, ikincisi silinir, yeni serbest kalem eklenir.
        var update = await admin.PutAsJsonAsync($"{Url}/{order.Id}", new SaveDirectOrderRequest(s.PartyId, order.Version, "Depo siparişi", Lines:
        [
            new(lines[0].Id, product.Id, Quantity: 3m),
            new(Name: "Nakliye", Quantity: 1m, UnitPrice: 50m, TaxRatePercent: 20m),
        ]));
        Assert.True(update.StatusCode == HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
        var updated = (await update.Content.ReadFromJsonAsync<OrderDto>())!;
        Assert.Equal(("Depo siparişi", 350m, 70m, 420m), (updated.Title, updated.NetTotal, updated.TaxTotal, updated.GrossTotal));
        var after = await LinesAsync(admin, order.Id);
        Assert.Equal([product.Name, "Nakliye"], after.Select(l => l.Name));
        Assert.Equal((lines[0].Id, 3m, 3m, lines[0].SourceQuoteLineKey), (after[0].Id, after[0].Quantity, after[0].AcceptedQuantity, after[0].SourceQuoteLineKey));

        // Yalnızca kalem değişse de sürüm artar: eski sürüm 409.
        var stale = await admin.PutAsJsonAsync($"{Url}/{order.Id}", new SaveDirectOrderRequest(s.PartyId, order.Version, Lines: []));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal(2, (await LinesAsync(admin, order.Id)).Count);

        var submitted = await TransitionAsync(admin, order.Id, "submit-for-approval", updated.Version);
        Assert.Equal("PendingApproval", submitted.Status);
        var locked = await admin.PutAsJsonAsync($"{Url}/{order.Id}", new SaveDirectOrderRequest(s.PartyId, submitted.Version, Lines: []));
        Assert.Equal(HttpStatusCode.Conflict, locked.StatusCode);
        using var approver = await LoginAsync(s.Approver);
        Assert.Equal("Approved", (await TransitionAsync(approver, order.Id, "approve", submitted.Version)).Status);

        var history = (await admin.GetFromJsonAsync<List<OrderHistoryDto>>($"/api/orders/orders/{order.Id}/history"))!;
        Assert.Equal(["CreatedDirect", "DirectUpdated", "SubmittedForApproval", "Approved"], history.Select(h => h.Kind));
    }

    [Fact]
    public async Task Invalid_values_empty_orders_and_header_changes_are_rejected()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        SaveDirectOrderLine good = new(Name: "Kalem", Quantity: 1m, UnitPrice: 10m, TaxRatePercent: 20m);

        foreach (var bad in new[]
                 {
                     good with { Quantity = 0m }, good with { Quantity = -1m }, good with { UnitPrice = -1m }, good with { UnitPrice = null },
                     good with { TaxRatePercent = 101m }, good with { TaxRatePercent = -1m }, good with { DiscountPercent = 101m },
                     good with { Name = null }, good with { Kind = "Package" }, good with { Id = Guid.NewGuid() },
                 })
        {
            var response = await admin.PostAsJsonAsync(Url, new SaveDirectOrderRequest(s.PartyId, Lines: [bad]));
            Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{bad}: {response.StatusCode}");
        }

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(Url, new SaveDirectOrderRequest(Guid.Empty, Lines: [good]))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PostAsJsonAsync(Url, new SaveDirectOrderRequest(s.PartyId, Currency: "T", Lines: [good]))).StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<PagedResult<OrderDto>>("/api/orders/orders"))!.Items);

        // Kalemsiz sipariş kaydedilir ama onaya gönderilemez; kalem yokken para birimi değişir, varken değişmez.
        var empty = await CreateAsync(admin, new SaveDirectOrderRequest(s.PartyId));
        var submit = await admin.PostAsJsonAsync($"/api/orders/orders/{empty.Id}/submit-for-approval", new OrderTransitionRequest(empty.Version));
        Assert.Equal(HttpStatusCode.Conflict, submit.StatusCode);
        var usd = await admin.PutAsJsonAsync($"{Url}/{empty.Id}", new SaveDirectOrderRequest(s.PartyId, empty.Version, Currency: "USD", Lines: [good]));
        Assert.True(usd.StatusCode == HttpStatusCode.OK, await usd.Content.ReadAsStringAsync());
        var withLine = (await usd.Content.ReadFromJsonAsync<OrderDto>())!;
        Assert.Equal("USD", withLine.Currency);
        var line = (await LinesAsync(admin, empty.Id)).Single();
        foreach (var change in new[]
                 {
                     new SaveDirectOrderRequest(s.PartyId, withLine.Version, Currency: "EUR", Lines: [good with { Id = line.Id }]),
                     new SaveDirectOrderRequest(s.PartyId, withLine.Version, Currency: "USD", PriceIncludesTax: true, Lines: [good with { Id = line.Id }]),
                 })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.PutAsJsonAsync($"{Url}/{empty.Id}", change)).StatusCode);
        }

        // Genel uç sunucu alanlarını yazmaz.
        _ = await admin.PutAsJsonAsync($"/api/records/orders.order/{empty.Id}",
            new { version = withLine.Version, values = new Dictionary<string, object> { ["currency"] = "EUR", ["grossTotal"] = 1m } });
        var same = (await admin.GetFromJsonAsync<OrderDto>($"/api/orders/orders/{empty.Id}"))!;
        Assert.Equal(("USD", 12m), (same.Currency, same.GrossTotal));
    }

    [Fact]
    public async Task Another_tenant_cannot_see_the_order_or_lend_its_records()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var productB = await ProductAsync(adminB, price: 5m);
        var contactB = await PostAsync<ContactDto>(adminB, "/api/crm/contacts", new SaveContactRequest("Bora", "Deniz", b.CompanyId));
        SaveDirectOrderLine line = new(Name: "Kalem", Quantity: 1m, UnitPrice: 10m);
        var order = await CreateAsync(adminA, new SaveDirectOrderRequest(a.PartyId, Lines: [line]));

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PutAsJsonAsync($"{Url}/{order.Id}", new SaveDirectOrderRequest(b.PartyId, order.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/orders/orders/{order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminA.GetAsync($"{Url}/catalog/{productB.Id}/price")).StatusCode);
        Assert.Empty((await adminA.GetFromJsonAsync<List<DirectOrderCatalogItemDto>>($"{Url}/catalog?search={productB.Code}"))!);
        foreach (var foreign in new[]
                 {
                     new SaveDirectOrderRequest(b.PartyId, Lines: [line]),
                     new SaveDirectOrderRequest(a.PartyId, PersonId: contactB.PersonId, Lines: [line]),
                     new SaveDirectOrderRequest(a.PartyId, Lines: [new(ProductId: productB.Id, Quantity: 1m, UnitPrice: 1m)]),
                 })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await adminA.PostAsJsonAsync(Url, foreign)).StatusCode);
        }

        Assert.Single((await adminA.GetFromJsonAsync<PagedResult<OrderDto>>("/api/orders/orders"))!.Items);
        Assert.Equal(10m, (await adminA.GetFromJsonAsync<OrderDto>($"/api/orders/orders/{order.Id}"))!.GrossTotal);
    }

    [Fact]
    public async Task Permissions_scope_and_quote_locked_lines_are_enforced()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var noCreate = await LoginAsync(s.NoCreate);
        using var noWrite = await LoginAsync(s.NoWrite);
        using var noFinancials = await LoginAsync(s.NoFinancials);
        using var own = await LoginAsync(s.OwnOnly);
        var request = new SaveDirectOrderRequest(s.PartyId, Lines: [new(Name: "Kalem", Quantity: 1m, UnitPrice: 10m)]);
        var order = await CreateAsync(admin, request);
        var line = (await LinesAsync(admin, order.Id)).Single();
        var update = request with { Version = order.Version, Lines = [] };

        Assert.Equal(HttpStatusCode.Forbidden, (await noCreate.PostAsJsonAsync(Url, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noFinancials.PostAsJsonAsync(Url, request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noWrite.PutAsJsonAsync($"{Url}/{order.Id}", update)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noFinancials.PutAsJsonAsync($"{Url}/{order.Id}", update)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noFinancials.PostAsJsonAsync($"{Url}/preview", request)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noFinancials.GetAsync($"{Url}/catalog")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.PutAsJsonAsync($"{Url}/{order.Id}", update)).StatusCode);

        // Genel uçlar: sipariş ve kalem oluşturulamaz, kalem silinemez.
        Assert.NotEqual(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/orders/orders", new SaveOrderRequest(0, Title: "Boş"))).StatusCode);
        Assert.NotEqual(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/orders/order-lines", new SaveOrderLineRequest(0, "Ek"))).StatusCode);
        Assert.NotEqual(HttpStatusCode.Created, (await admin.PostAsJsonAsync("/api/records/orders.order-line",
            new { values = new Dictionary<string, object> { ["orderId"] = order.Id, ["name"] = "Kaçak" } })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/orders/order-lines/{line.Id}?version={line.Version}")).StatusCode);
        Assert.Equal(line.Id, Assert.Single(await LinesAsync(admin, order.Id)).Id);

        // Tekliften gelen siparişin kalemleri doğrudan sipariş ucundan değişmez.
        var quote = await PostAsync<QuoteDto>(admin, "/api/crm/quotes", new SaveQuoteRequest("Teklif", s.CompanyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        _ = await PostAsync<QuoteLineDto>(admin, "/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Kurulum", "Free", null, 1m, 100m, null, "None", 0m, 0m, null, "Standard"));
        foreach (var action in new[] { "present", "record-accepted" })
        {
            var current = (await admin.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{quote.Id}"))!;
            _ = await PostAsync<QuoteDto>(admin, $"/api/crm/quotes/{quote.Id}/{action}", new QuoteTransitionRequest(current.Version), HttpStatusCode.OK);
        }

        var fromQuote = await PostAsync<OrderDto>(admin, $"/api/orders/from-quote/{quote.Id}", new CreateOrderFromQuoteRequest());
        var rejected = await admin.PutAsJsonAsync($"{Url}/{fromQuote.Id}", request with { Version = fromQuote.Version, Lines = [] });
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.Single(await LinesAsync(admin, fromQuote.Id));

        // CRM kapalıyken serbest kalemle sipariş açılır; katalog kullanılamaz.
        await factory.SetModuleAsync(s.TenantId, "crm", enabled: false);
        _ = await CreateAsync(admin, request);
        Assert.False((await admin.GetAsync($"{Url}/catalog")).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Catalog_respects_crm_product_and_price_permissions()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var noProducts = await LoginAsync(s.NoProducts);
        using var noPrices = await LoginAsync(s.NoPrices);
        var product = await ProductAsync(admin, price: 100m);
        SaveDirectOrderRequest withProduct = new(s.PartyId, Lines: [new(ProductId: product.Id, Quantity: 1m, UnitPrice: 10m, TaxRatePercent: 20m)]);

        // crm.products.read yok: katalog ve fiyat kapalı, ürünlü kalem reddedilir, serbest kalem çalışır.
        Assert.Equal(HttpStatusCode.NotFound, (await noProducts.GetAsync($"{Url}/catalog?search={product.Code}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await noProducts.GetAsync($"{Url}/catalog/{product.Id}/price")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await noProducts.PostAsJsonAsync(Url, withProduct)).StatusCode);
        _ = await CreateAsync(noProducts, new SaveDirectOrderRequest(s.PartyId, Lines: [new(Name: "Kalem", Quantity: 1m, UnitPrice: 10m)]));

        // crm.prices.read yok: katalog gelir, fiyat önerilmez ve uyarı döner.
        var found = (await noPrices.GetFromJsonAsync<List<DirectOrderCatalogItemDto>>($"{Url}/catalog?search={product.Code}"))!;
        Assert.Equal(product.Id, Assert.Single(found).ProductId);
        var price = (await noPrices.GetFromJsonAsync<DirectOrderCatalogPriceDto>($"{Url}/catalog/{product.Id}/price"))!;
        Assert.Null(price.UnitPrice);
        Assert.NotNull(price.Warning);
    }

    [Fact]
    public async Task Product_without_a_valid_tax_rate_and_null_lines_are_rejected()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var product = await ProductAsync(admin, price: 100m, validTo: new DateOnly(2021, 1, 1));

        var found = (await admin.GetFromJsonAsync<List<DirectOrderCatalogItemDto>>($"{Url}/catalog?search={product.Code}"))!;
        Assert.Null(Assert.Single(found).TaxRatePercent);
        var rejected = await admin.PostAsJsonAsync(Url, new SaveDirectOrderRequest(s.PartyId, Lines: [new(ProductId: product.Id, Quantity: 1m, UnitPrice: 10m)]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Contains("lines[0].taxRatePercent", await rejected.Content.ReadAsStringAsync());

        var nullLine = await admin.PostAsJsonAsync(Url, new { partyId = s.PartyId, lines = new object?[] { null } });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nullLine.StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<PagedResult<OrderDto>>("/api/orders/orders"))!.Items);

        // Oran elle girilince kayıt açılır.
        var order = await CreateAsync(admin, new SaveDirectOrderRequest(s.PartyId, Lines: [new(ProductId: product.Id, Quantity: 1m, UnitPrice: 10m, TaxRatePercent: 10m)]));
        Assert.Equal(11m, order.GrossTotal);
    }

    [Fact]
    public async Task Approved_direct_order_without_a_quote_flows_to_handover_delivery_and_invoice()
    {
        var s = await SetUpAsync();
        await factory.SetModuleAsync(s.TenantId, AccountingAccess.ModuleKey, enabled: true);
        var legal = await factory.CreateCompanyAsync(s.TenantId, "Ana Şirket", isDefault: true);
        using var admin = await LoginAsync(s.Admin);
        using var approver = await LoginAsync(s.Approver);

        var order = await CreateAsync(admin, new SaveDirectOrderRequest(s.PartyId, Lines: [new(Name: "Sunucu", Kind: "Product", Quantity: 2m, UnitPrice: 1000m, TaxRatePercent: 20m)]));
        var submitted = await TransitionAsync(admin, order.Id, "submit-for-approval", order.Version);
        _ = await TransitionAsync(approver, order.Id, "approve", submitted.Version);

        // Devir: hazırla, gönder, kabul et.
        var detail = await PostAsync<HandoverDetailDto>(admin, $"/api/orders/orders/{order.Id}/handover", new { }, HttpStatusCode.Created);
        var saved = await admin.PutAsJsonAsync($"/api/orders/handovers/{detail.Handover.Id}", new SaveHandoverRequest(
            detail.Handover.Version, Scope: "Kurulum", Deliverables: "Cihazlar", Location: "Gebze", ContactName: "Ali Veli", ContactPhone: "0532 000 00 00",
            TargetStartDate: new DateOnly(2099, 12, 1), TargetEndDate: new DateOnly(2099, 12, 15), Priority: "High", ResponsibleUserId: s.Approver.Id,
            CompletionCriteria: "Çalışır", AcceptanceCriteria: "Tutanak"));
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        detail = (await admin.GetFromJsonAsync<HandoverDetailDto>($"/api/orders/orders/{order.Id}/handover"))!;
        foreach (var item in detail.Items)
        {
            var done = await admin.PutAsJsonAsync($"/api/orders/handover-items/{item.Id}", new SaveHandoverItemRequest(detail.Handover.Id, item.Text, true, null, item.Version));
            Assert.True(done.StatusCode == HttpStatusCode.OK, await done.Content.ReadAsStringAsync());
        }

        detail = (await admin.GetFromJsonAsync<HandoverDetailDto>($"/api/orders/orders/{order.Id}/handover"))!;
        var sent = await PostAsync<HandoverDetailDto>(admin, $"/api/orders/handovers/{detail.Handover.Id}/send", new HandoverActionRequest(detail.Handover.Version), HttpStatusCode.OK);
        _ = await PostAsync<HandoverDetailDto>(approver, $"/api/orders/handovers/{sent.Handover.Id}/accept", new HandoverActionRequest(sent.Handover.Version, "Kabul"), HttpStatusCode.OK);

        // Teslimat planı: doğrudan siparişin kalemi planlanabilir.
        var product = (await admin.GetFromJsonAsync<FulfillmentDto>($"/api/orders/orders/{order.Id}/fulfillment"))!.Products.Single();
        Assert.Equal((2m, 2m), (product.Ordered, product.Remaining));
        var delivery = await PostAsync<DeliveryViewDto>(admin, $"/api/orders/orders/{order.Id}/deliveries",
            new PlanDeliveryRequest(new DateOnly(2099, 12, 5), [new QuantityDto(product.LineId, 2m)]), HttpStatusCode.Created);
        Assert.Equal("Planned", delivery.Status);

        // Faturalama kaynağı.
        var account = await admin.PostAsJsonAsync("/api/records/" + AccountingAccess.AccountEntityKey,
            new RecordWriteRequest(new JsonObject { ["partyId"] = s.PartyId.ToString(), ["isCustomer"] = true, ["currency"] = "TRY" }));
        Assert.True(account.StatusCode == HttpStatusCode.Created, await account.Content.ReadAsStringAsync());
        var invoicing = await PostAsync<FromOrderPreviewDto>(admin, "/api/accounting/sales-invoices/from-order/preview", new FromOrderRequest(order.Id, legal.Id), HttpStatusCode.OK);
        Assert.Equal((2400m, 2m), (invoicing.GrossTotal, Assert.Single(invoicing.Lines).RemainingQuantity));
    }

    [Fact]
    public async Task Read_only_license_blocks_direct_writes_but_allows_preview_and_reading()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var request = new SaveDirectOrderRequest(s.PartyId, Lines: [new(Name: "Kalem", Quantity: 1m, UnitPrice: 10m, TaxRatePercent: 20m)]);
        var order = await CreateAsync(admin, request);
        await factory.SetEntitlementEndAsync(s.TenantId, "orders", DateTimeOffset.UtcNow.AddDays(-20));

        var post = await admin.PostAsJsonAsync(Url, request);
        Assert.Equal(HttpStatusCode.Forbidden, post.StatusCode);
        Assert.Contains("salt okunur", await post.Content.ReadAsStringAsync());
        var put = await admin.PutAsJsonAsync($"{Url}/{order.Id}", request with { Version = order.Version, Lines = [] });
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await admin.PostAsJsonAsync($"{Url}/preview", request)).StatusCode);
        Assert.Single((await admin.GetFromJsonAsync<PagedResult<OrderDto>>("/api/orders/orders"))!.Items);
        Assert.Single(await LinesAsync(admin, order.Id));
    }

    private static async Task<T> PostAsync<T>(HttpClient client, string url, object body, HttpStatusCode? expected = null)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(expected is null ? response.IsSuccessStatusCode : response.StatusCode == expected, $"{url}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static Task<OrderDto> CreateAsync(HttpClient client, SaveDirectOrderRequest request) =>
        PostAsync<OrderDto>(client, Url, request, HttpStatusCode.Created);

    private static Task<OrderDto> TransitionAsync(HttpClient client, Guid id, string action, long version) =>
        PostAsync<OrderDto>(client, $"/api/orders/orders/{id}/{action}", new OrderTransitionRequest(version), HttpStatusCode.OK);

    private static async Task<IReadOnlyList<OrderLineDto>> LinesAsync(HttpClient client, Guid orderId) =>
        (await client.GetFromJsonAsync<PagedResult<OrderLineDto>>($"/api/orders/order-lines?orderId={orderId}"))!.Items;

    /// <summary>KDV %20 oranlı (<paramref name="validTo"/> verilirse süresi dolmuş) aktif ürün ve yayımlanmış varsayılan TRY fiyat listesi.</summary>
    private static async Task<ProductDto> ProductAsync(HttpClient client, decimal price, DateOnly? validTo = null)
    {
        var code = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant();
        _ = await PostAsync<TaxRateDto>(client, "/api/crm/tax-rates", new SaveTaxRateRequest("KDV20", "KDV %20", 20m, new DateOnly(2020, 1, 1), validTo));
        var unit = await PostAsync<MeasureUnitDto>(client, "/api/crm/units", new SaveMeasureUnitRequest(code, code, "count"));
        var product = await PostAsync<ProductDto>(client, "/api/crm/products",
            new SaveProductRequest(code, "Ürün " + code, unit.Id, Status: "Active", TaxCategory: "KDV20"));
        var list = await PostAsync<PriceListDto>(client, "/api/crm/price-lists", new SavePriceListRequest("Liste " + code, "TRY"));
        _ = await PostAsync<PriceListItemDto>(client, "/api/crm/price-list-items", new SavePriceListItemRequest(list.Id, product.Id, 1m, price));
        var publish = await client.PutAsJsonAsync($"/api/crm/price-lists/{list.Id}",
            new SavePriceListRequest(list.Name, list.Currency, list.Scope, Status: "Published", Version: list.Version));
        Assert.True(publish.IsSuccessStatusCode, await publish.Content.ReadAsStringAsync());
        return product;
    }

    private sealed record Setup(
        Guid TenantId, ModulixUser Admin, ModulixUser Approver, ModulixUser NoCreate, ModulixUser NoWrite, ModulixUser NoFinancials, ModulixUser OwnOnly,
        ModulixUser NoProducts, ModulixUser NoPrices,
        Guid CompanyId, Guid PartyId);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "orders", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var approver = await factory.CreateUserAsync(tenant);
        var noCreate = await factory.CreateUserAsync(tenant);
        var noWrite = await factory.CreateUserAsync(tenant);
        var noFinancials = await factory.CreateUserAsync(tenant);
        var ownOnly = await factory.CreateUserAsync(tenant);
        var noProducts = await factory.CreateUserAsync(tenant);
        var noPrices = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            foreach (var user in new[] { admin, approver })
            {
                Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(user.Id, tenant.Id), [system.Id], CancellationToken.None));
            }
        }

        await factory.CreateRoleAsync(tenant.Id, [OrdersRead, OrdersWrite, FinancialsRead], Scope.All, noCreate);
        await factory.CreateRoleAsync(tenant.Id, [OrdersRead, OrdersCreate, FinancialsRead], Scope.All, noWrite);
        await factory.CreateRoleAsync(tenant.Id, [OrdersRead, OrdersCreate, OrdersWrite], Scope.All, noFinancials);
        await factory.CreateRoleAsync(tenant.Id, [OrdersRead, OrdersWrite, FinancialsRead], Scope.Own, ownOnly);
        await factory.CreateRoleAsync(tenant.Id, [OrdersRead, OrdersCreate, FinancialsRead, "crm.companies.read", "crm.prices.read"], Scope.All, noProducts);
        await factory.CreateRoleAsync(tenant.Id, [OrdersRead, OrdersCreate, FinancialsRead, "crm.companies.read", "crm.products.read"], Scope.All, noPrices);
        using var client = await LoginAsync(admin);
        var company = await PostAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Anka Ltd."), HttpStatusCode.Created);
        return new Setup(tenant.Id, admin, approver, noCreate, noWrite, noFinancials, ownOnly, noProducts, noPrices, company.Id, company.PartyId!.Value);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
