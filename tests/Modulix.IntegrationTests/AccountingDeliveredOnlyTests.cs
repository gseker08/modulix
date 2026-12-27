using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Accounting;
using Modulix.Shared.Auth;
using Modulix.Shared.Contracts;
using Modulix.Shared.Crm;
using Modulix.Shared.Orders;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Accounting.AccountingModule.Permissions;
using Orders = Modulix.Modules.Orders.OrdersModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Siparişten faturada "yalnızca teslim edilen" ayarı: kapalıyken eski davranış; açıkken ürün kalemi teslim edilenle sınırlı (önizleme, taslak,
/// taslak artışı, kesim), hizmet kalemi serbest, eşzamanlılık, tenant izolasyonu ve yetki.
/// </summary>
public class AccountingDeliveredOnlyTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Sales = "/api/records/" + AccountingAccess.SalesInvoiceEntityKey;
    private const string FromOrder = "/api/accounting/sales-invoices/from-order";
    private const string SettingKey = "accounting.order-billing.delivered-only";
    private const string NothingText = "Teslim edilmiş ve faturalanmamış miktar yok.";
    private const string NotReachedText = "teslim edilen miktarı aşıyor";

    [Fact]
    public async Task With_the_setting_off_an_undelivered_order_is_billed_in_full()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        (OrderDto order, _) = await OrderAsync(s, admin);

        FromOrderPreviewDto preview = await PreviewAsync(admin, new FromOrderRequest(order.Id, s.CompanyId));

        Assert.False(preview.DeliveredOnly);
        Assert.All(preview.Lines, l => Assert.Null(l.DeliveredQuantity));
        Assert.Equal([10m], preview.Lines.Select(l => l.Quantity));
        await CreateAsync(admin, new FromOrderRequest(order.Id, s.CompanyId));
    }

    [Fact]
    public async Task With_the_setting_on_and_nothing_delivered_preview_and_draft_are_rejected()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        (OrderDto order, Guid server) = await OrderAsync(s, admin);
        await SetDeliveredOnlyAsync(admin, "true");

        foreach (string url in new[] { FromOrder + "/preview", FromOrder })
        {
            Assert.Equal(NothingText, await LineErrorAsync(admin, url, new FromOrderRequest(order.Id, s.CompanyId)));
            Assert.Contains("(0", await LineErrorAsync(admin, url, new FromOrderRequest(order.Id, s.CompanyId, Lines: [new FromOrderLineRequest(server, 1m)])));
        }

        Assert.Empty((await admin.GetFromJsonAsync<RecordPageResponse>(Sales))!.Items);
        await SetDeliveredOnlyAsync(admin, "false");
        Assert.Equal(0m, Assert.Single((await PreviewAsync(admin, new FromOrderRequest(order.Id, s.CompanyId))).Lines).BilledQuantity);
    }

    [Fact]
    public async Task Billing_follows_deliveries_counts_drafts_and_releases_them()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        (OrderDto order, Guid server) = await OrderAsync(s, admin);
        await SetDeliveredOnlyAsync(admin, "true");
        await DeliverAsync(admin, order.Id, server, 4m);
        FromOrderRequest all = new(order.Id, s.CompanyId);

        FromOrderPreviewDto preview = await PreviewAsync(admin, all);
        Assert.True(preview.DeliveredOnly);
        FromOrderPreviewLineDto line = Assert.Single(preview.Lines);
        Assert.Equal((4m, 4m, 4m), (line.Quantity, line.RemainingQuantity, line.DeliveredQuantity));
        Assert.Contains("(4", await LineErrorAsync(admin, FromOrder, all with { Lines = [new FromOrderLineRequest(server, 5m)] }));

        RecordResponse draft = await CreateAsync(admin, all);
        Assert.Equal(NothingText, await LineErrorAsync(admin, FromOrder, all));

        // Taslak miktarını teslim edilenin üstüne çıkarmak teslimat nedeniyle reddedilir; taslak ve kalan miktar değişmez.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Sales}/{draft.Id}?version={draft.Version}")).StatusCode);
        draft = await CreateAsync(admin, all with { Lines = [new FromOrderLineRequest(server, 3m)] });
        HttpResponseMessage over = await EditQuantityAsync(admin, draft, 5m);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, over.StatusCode);
        JsonNode overBody = JsonNode.Parse(await over.Content.ReadAsStringAsync())!;
        Assert.Contains("teslim edilmiş ve faturalanmamış miktarını (1", Assert.Single(overBody["errors"]!["lines"]!.AsArray())!.GetValue<string>());
        RecordResponse unchanged = (await admin.GetFromJsonAsync<RecordResponse>($"{Sales}/{draft.Id}"))!;
        Assert.Equal(3m, unchanged.Values["lines"]!.AsArray()[0]!["quantity"]!.GetValue<decimal>());
        Assert.Equal(1m, Assert.Single((await PreviewAsync(admin, all)).Lines).RemainingQuantity);

        // Silme rezervi geri verir.
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Sales}/{draft.Id}?version={draft.Version}")).StatusCode);
        draft = await CreateAsync(admin, all);

        // Kesilmiş fatura iptali de geri verir.
        RecordResponse issued = await IssueOkAsync(admin, draft);
        HttpResponseMessage cancelled = await admin.PostAsJsonAsync($"/api/accounting/sales-invoices/{draft.Id}/cancel", new CancelInvoiceRequest(issued.Version, "Yanlış fatura"));
        Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        await IssueOkAsync(admin, await CreateAsync(admin, all));

        // Yeni teslimat yalnız farkı açar.
        await DeliverAsync(admin, order.Id, server, 6m);
        Assert.Equal(6m, Assert.Single((await PreviewAsync(admin, all)).Lines).Quantity);
        await IssueOkAsync(admin, await CreateAsync(admin, all));
    }

    [Fact]
    public async Task Planned_failed_and_cancelled_deliveries_do_not_count()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        (OrderDto order, Guid server) = await OrderAsync(s, admin);
        await SetDeliveredOnlyAsync(admin, "true");

        DeliveryViewDto failed = await PlanAsync(admin, order.Id, server, 3m);
        HttpResponseMessage fail = await admin.PostAsJsonAsync($"/api/orders/deliveries/{failed.Id}/fail", new DeliveryActionRequest(failed.Version, Reason: "Adres kapalı"));
        Assert.True(fail.StatusCode == HttpStatusCode.OK, await fail.Content.ReadAsStringAsync());
        DeliveryViewDto cancelled = await PlanAsync(admin, order.Id, server, 3m);
        HttpResponseMessage cancel = await admin.PostAsJsonAsync($"/api/orders/deliveries/{cancelled.Id}/cancel", new DeliveryActionRequest(cancelled.Version, Reason: "Vazgeçildi"));
        Assert.True(cancel.StatusCode == HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());
        await PlanAsync(admin, order.Id, server, 3m);

        Assert.Equal(NothingText, await LineErrorAsync(admin, FromOrder + "/preview", new FromOrderRequest(order.Id, s.CompanyId)));
    }

    [Fact]
    public async Task Service_lines_stay_billable_up_to_the_ordered_quantity()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        (OrderDto order, _) = await OrderAsync(s, admin, withService: true);
        await SetDeliveredOnlyAsync(admin, "true");

        FromOrderPreviewLineDto service = Assert.Single((await PreviewAsync(admin, new FromOrderRequest(order.Id, s.CompanyId))).Lines);

        Assert.Equal(("Kurulum", 1m), (service.Name, service.Quantity));
        Assert.Null(service.DeliveredQuantity);
        await IssueOkAsync(admin, await CreateAsync(admin, new FromOrderRequest(order.Id, s.CompanyId)));
    }

    [Fact]
    public async Task Drafts_made_while_off_are_checked_again_on_issue_including_other_drafts()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient issuer = await LoginAsync(s.Issuer);
        (OrderDto order, Guid server) = await OrderAsync(s, admin);
        FromOrderRequest five = new(order.Id, s.CompanyId, Lines: [new FromOrderLineRequest(server, 5m)]);
        RecordResponse first = await CreateAsync(admin, five);
        RecordResponse second = await CreateAsync(admin, five);
        await DeliverAsync(admin, order.Id, server, 5m);
        await SetDeliveredOnlyAsync(admin, "true");

        // Sipariş izni olmayan kesen kullanıcı için de sınır geçerlidir; taslak ve numara değişmez.
        foreach (RecordResponse draft in new[] { first, second })
        {
            HttpResponseMessage refused = await IssueAsync(issuer, draft);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Contains(NotReachedText, await refused.Content.ReadAsStringAsync());
            Assert.Equal("draft", (await admin.GetFromJsonAsync<RecordResponse>($"{Sales}/{draft.Id}"))!.Values["status"]!.GetValue<string>());
        }

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Sales}/{second.Id}?version={second.Version}")).StatusCode);
        RecordResponse issued = await IssueOkAsync(issuer, first);
        Assert.EndsWith("00001", issued.Values["number"]!.GetValue<string>());
    }

    [Fact]
    public async Task Force_closed_order_cannot_bill_the_undelivered_rest()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        (OrderDto order, Guid server) = await OrderAsync(s, admin);
        await SetDeliveredOnlyAsync(admin, "true");
        await DeliverAsync(admin, order.Id, server, 4m);
        await TransitionAsync(admin, order.Id, "force-close", "Kalan gönderilmeyecek");

        Assert.Equal(4m, Assert.Single((await PreviewAsync(admin, new FromOrderRequest(order.Id, s.CompanyId))).Lines).Quantity);
        await LineErrorAsync(admin, FromOrder, new FromOrderRequest(order.Id, s.CompanyId, Lines: [new FromOrderLineRequest(server, 5m)]));
    }

    [Fact]
    public async Task Parallel_drafts_cannot_exceed_the_delivered_quantity()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        (OrderDto order, Guid server) = await OrderAsync(s, admin);
        await SetDeliveredOnlyAsync(admin, "true");
        await DeliverAsync(admin, order.Id, server, 5m);
        FromOrderRequest five = new(order.Id, s.CompanyId, Lines: [new FromOrderLineRequest(server, 5m)]);

        HttpResponseMessage[] results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => admin.PostAsJsonAsync(FromOrder, five)));

        Assert.Equal(1, results.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.Created), r => Assert.True(r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity));
        Assert.Single((await admin.GetFromJsonAsync<RecordPageResponse>(Sales))!.Items);
    }

    [Fact]
    public async Task Setting_stays_inside_the_tenant()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        (OrderDto orderA, _) = await OrderAsync(a, adminA);
        (OrderDto orderB, _) = await OrderAsync(b, adminB);
        await SetDeliveredOnlyAsync(adminA, "true");

        await CreateAsync(adminB, new FromOrderRequest(orderB.Id, b.CompanyId));
        Assert.Equal(NothingText, await LineErrorAsync(adminA, FromOrder, new FromOrderRequest(orderA.Id, a.CompanyId)));
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsJsonAsync(FromOrder + "/preview", new FromOrderRequest(orderA.Id, b.CompanyId))).StatusCode);
    }

    [Fact]
    public async Task Changing_the_setting_and_billing_need_their_permissions()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        (OrderDto order, _) = await OrderAsync(s, admin);
        using HttpClient issuer = await LoginAsync(s.Issuer);

        SettingDto setting = await SettingAsync(admin);
        HttpResponseMessage denied = await issuer.PutAsJsonAsync("/api/settings",
            new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { [SettingKey] = new("true", setting.Version) }));
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await issuer.PostAsJsonAsync(FromOrder, new FromOrderRequest(order.Id, s.CompanyId))).StatusCode);
    }

    [Fact]
    public async Task Priced_package_is_limited_by_the_component_ratio_or_its_own_delivery_whichever_is_greater()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        OrderDto order = await PackageOrderAsync(s, admin, approver);
        await SetDeliveredOnlyAsync(admin, "true");
        List<OrderLineDto> lines = (await admin.GetFromJsonAsync<PagedResult<OrderLineDto>>($"/api/orders/order-lines?orderId={order.Id}"))!.Items.ToList();
        Guid package = lines.Single(l => l.ParentSourceLineKey is null).Id;
        Guid one = lines.Single(l => l.ParentSourceLineKey is not null && l.Quantity == 2m).Id;
        Guid five = lines.Single(l => l.ParentSourceLineKey is not null && l.Quantity == 10m).Id;
        FromOrderRequest all = new(order.Id, s.CompanyId);
        Assert.Equal(NothingText, await LineErrorAsync(admin, FromOrder + "/preview", all));

        // Bileşen oranları 2/2 ve 5/10: en düşük oranla 2 paketin 1'i faturalanabilir.
        await DeliverAsync(admin, order.Id, one, 2m);
        await DeliverAsync(admin, order.Id, five, 5m);
        FromOrderPreviewLineDto line = Assert.Single((await PreviewAsync(admin, all)).Lines);
        Assert.Equal((package, 1m, 1m), (line.OrderLineId, line.Quantity, line.DeliveredQuantity));
        Assert.Contains("(1", await LineErrorAsync(admin, FromOrder, all with { Lines = [new FromOrderLineRequest(package, 2m)] }));
        await IssueOkAsync(admin, await CreateAsync(admin, all));

        // Paket kaleminin kendi teslimi (2) bileşen oranından (1) büyük: sınır 2 olur, kalan 1.
        await DeliverAsync(admin, order.Id, package, 2m);
        line = Assert.Single((await PreviewAsync(admin, all)).Lines);
        Assert.Equal((1m, 2m), (line.Quantity, line.DeliveredQuantity));
        await IssueOkAsync(admin, await CreateAsync(admin, all));
    }

    [Fact]
    public async Task Issued_sales_return_reopens_delivered_quantity_until_it_is_cancelled()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        (OrderDto order, Guid server) = await OrderAsync(s, admin);
        await SetDeliveredOnlyAsync(admin, "true");
        await DeliverAsync(admin, order.Id, server, 4m);
        FromOrderRequest all = new(order.Id, s.CompanyId);
        RecordResponse invoice = await IssueOkAsync(admin, await CreateAsync(admin, all));
        Assert.Equal(NothingText, await LineErrorAsync(admin, FromOrder + "/preview", all));

        RecordResponse salesReturn = await IssuedReturnAsync(admin, invoice, 1m);

        FromOrderPreviewLineDto line = Assert.Single((await PreviewAsync(admin, all)).Lines);
        Assert.Equal((1m, 1m, 4m), (line.Quantity, line.RemainingQuantity, line.DeliveredQuantity));
        Assert.Contains("(1", await LineErrorAsync(admin, FromOrder, all with { Lines = [new FromOrderLineRequest(server, 2m)] }));
        Assert.Equal(1m, Assert.Single((await PreviewAsync(admin, all with { Lines = [new FromOrderLineRequest(server, 1m)] })).Lines).Quantity);

        // Yeniden faturalamadan önce iade iptali kalanı yine sıfırlar.
        HttpResponseMessage cancelled = await admin.PostAsJsonAsync($"/api/accounting/sales-returns/{salesReturn.Id}/cancel",
            new CancelInvoiceRequest(salesReturn.Version, "Yanlış iade"));
        Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        Assert.Equal(NothingText, await LineErrorAsync(admin, FromOrder + "/preview", all));
        Assert.Equal(NothingText, await LineErrorAsync(admin, FromOrder, all));
    }

    /// <summary>Tek kalemli kesilmiş faturaya verilen miktarda satıştan iade açar ve keser.</summary>
    private static async Task<RecordResponse> IssuedReturnAsync(HttpClient client, RecordResponse invoice, decimal quantity)
    {
        ReturnableLinesDto returnable = (await client.GetFromJsonAsync<ReturnableLinesDto>($"/api/accounting/sales-invoices/{invoice.Id}/returnable-lines"))!;
        JsonObject values = new()
        {
            ["originalInvoiceId"] = invoice.Id.ToString(),
            ["invoiceDate"] = invoice.Values["invoiceDate"]!.GetValue<string>(),
            ["supplierDocumentNo"] = $"IADE-{Guid.NewGuid():N}"[..16],
            ["companyId"] = invoice.Values["companyId"]!.GetValue<string>(),
            ["lines"] = new JsonArray(new JsonObject { ["originalLineId"] = returnable.Lines.Single().LineId.ToString(), ["quantity"] = quantity }),
        };
        RecordResponse draft = await PostCreatedAsync<RecordResponse>(client, "/api/records/" + AccountingAccess.SalesReturnEntityKey, new RecordWriteRequest(values));
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/accounting/sales-returns/{draft.Id}/issue", new IssueInvoiceRequest(draft.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
    }

    private sealed record Setup(Guid TenantId, ModulixUser Admin, ModulixUser Approver, ModulixUser Issuer, Guid CompanyId, Guid CrmCompanyId);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        foreach (string module in new[] { "crm", "orders", AccountingAccess.ModuleKey })
        {
            await factory.SetModuleAsync(tenant.Id, module, enabled: true);
        }

        var company = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        ModulixUser approver = await factory.CreateUserAsync(tenant);
        ModulixUser issuer = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin, approver);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(issuer.Id, tenant.Id), company.Id);
        await factory.CreateRoleAsync(tenant.Id, [AccountsRead, SalesInvoicesRead, SalesInvoicesIssue], Scope.All, issuer);
        using HttpClient client = await LoginAsync(admin);
        CompanyDto crm = await PostCreatedAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        return new Setup(tenant.Id, admin, approver, issuer, company.Id, crm.Id);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    /// <summary>Onaylı sipariş (10 adet ürün, istenirse 1 hizmet), devri kabul edilmiş ve carisi açılmış. Dönen kimlik ürün kalemidir.</summary>
    private async Task<(OrderDto Order, Guid Server)> OrderAsync(Setup s, HttpClient admin, bool withService = false)
    {
        QuoteDto quote = await PostCreatedAsync<QuoteDto>(admin, "/api/crm/quotes",
            new SaveQuoteRequest("Cihaz teklifi", s.CrmCompanyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        foreach ((string name, decimal quantity) in new[] { ("Sunucu", 10m), ("Kurulum", 1m) }.Take(withService ? 2 : 1))
        {
            await PostCreatedAsync<QuoteLineDto>(admin, "/api/crm/quote-lines",
                new SaveQuoteLineRequest(quote.Id, name, "Free", null, quantity, 100m, null, "None", 0m, 20m, null, "Standard"));
        }

        await QuoteTransitionAsync(admin, quote.Id, "present");
        await QuoteTransitionAsync(admin, quote.Id, "record-accepted");
        OrderDto order = await PostCreatedAsync<OrderDto>(admin, $"/api/orders/from-quote/{quote.Id}", new CreateOrderFromQuoteRequest());
        await TransitionAsync(admin, order.Id, "submit-for-approval");
        using HttpClient approver = await LoginAsync(s.Approver);
        order = await TransitionAsync(approver, order.Id, "approve");
        await AcceptHandoverAsync(s, admin, approver, order.Id);
        await PostCreatedAsync<RecordResponse>(admin, "/api/records/" + AccountingAccess.AccountEntityKey,
            new RecordWriteRequest(new JsonObject { ["partyId"] = order.PartyId.ToString(), ["isCustomer"] = true, ["currency"] = "TRY" }));
        PagedResult<OrderLineDto> lines = (await admin.GetFromJsonAsync<PagedResult<OrderLineDto>>($"/api/orders/order-lines?orderId={order.Id}"))!;
        return (order, lines.Items.Single(l => l.Name == "Sunucu").Id);
    }

    /// <summary>Fiyatlı 2 paket (paket başına 1 ve 5 adet ürün bileşeni) içeren, onaylı, devri kabul edilmiş ve carisi açılmış sipariş.</summary>
    private async Task<OrderDto> PackageOrderAsync(Setup s, HttpClient admin, HttpClient approver)
    {
        MeasureUnitDto unit = await PostCreatedAsync<MeasureUnitDto>(admin, "/api/crm/units", new SaveMeasureUnitRequest("PKT", "Adet paket", "count"));
        Task<ProductDto> ProductAsync(string code) => PostCreatedAsync<ProductDto>(admin, "/api/crm/products",
            new SaveProductRequest(code, $"Ürün {code}", unit.Id, Status: "Active", QuantityPrecision: 2));

        ProductDto package = await ProductAsync("PK-1");
        foreach (decimal quantity in new[] { 1m, 5m })
        {
            ProductDto component = await ProductAsync($"BL-{quantity}");
            await PostCreatedAsync<ProductComponentDto>(admin, "/api/crm/product-components",
                new SaveProductComponentRequest(package.Id, component.Id, quantity, IsOptional: false));
        }

        QuoteDto quote = await PostCreatedAsync<QuoteDto>(admin, "/api/crm/quotes",
            new SaveQuoteRequest("Paket teklifi", s.CrmCompanyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        await PostCreatedAsync<QuoteLineDto>(admin, "/api/crm/quote-lines",
            new SaveQuoteLineRequest(quote.Id, "Paket", "Product", package.Id, 2m, 100m, null, TaxRatePercent: 20m));
        await QuoteTransitionAsync(admin, quote.Id, "present");
        await QuoteTransitionAsync(admin, quote.Id, "record-accepted");
        OrderDto order = await PostCreatedAsync<OrderDto>(admin, $"/api/orders/from-quote/{quote.Id}", new CreateOrderFromQuoteRequest());
        await TransitionAsync(admin, order.Id, "submit-for-approval");
        order = await TransitionAsync(approver, order.Id, "approve");
        await CompleteHandoverAsync(s, admin, approver, order.Id);
        await PostCreatedAsync<RecordResponse>(admin, "/api/records/" + AccountingAccess.AccountEntityKey,
            new RecordWriteRequest(new JsonObject { ["partyId"] = order.PartyId.ToString(), ["isCustomer"] = true, ["currency"] = "TRY" }));
        return order;
    }

    /// <summary>Teslimat planlamak için devir kabul edilir; serbest teklif kalemi ürün kalemine çevrilir.</summary>
    private async Task AcceptHandoverAsync(Setup s, HttpClient admin, HttpClient approver, Guid orderId)
    {
        using (IServiceScope scope = factory.OpenScope(s.TenantId))
        {
            ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Equal(1, await db.Database.ExecuteSqlRawAsync("UPDATE orders.OrderLines SET Kind = 'Product' WHERE OrderId = {0} AND Name = 'Sunucu'", orderId));
        }

        await CompleteHandoverAsync(s, admin, approver, orderId);
    }

    private static async Task CompleteHandoverAsync(Setup s, HttpClient admin, HttpClient approver, Guid orderId)
    {
        HandoverDetailDto detail = await PostCreatedAsync<HandoverDetailDto>(admin, $"/api/orders/orders/{orderId}/handover", new { });
        HttpResponseMessage saved = await admin.PutAsJsonAsync($"/api/orders/handovers/{detail.Handover.Id}", new SaveHandoverRequest(
            detail.Handover.Version, Scope: "Sunucu kurulumu", Deliverables: "Kurulu cihazlar", Location: "Gebze", ContactName: "Ali Veli", ContactPhone: "0532 000 00 00",
            TargetStartDate: new DateOnly(2099, 12, 1), TargetEndDate: new DateOnly(2099, 12, 15), Priority: "High", ResponsibleUserId: s.Approver.Id,
            CompletionCriteria: "Çalışır durumda", AcceptanceCriteria: "Kabul tutanağı"));
        Assert.True(saved.StatusCode == HttpStatusCode.OK, await saved.Content.ReadAsStringAsync());
        string url = $"/api/orders/orders/{orderId}/handover";
        foreach (var item in (await admin.GetFromJsonAsync<HandoverDetailDto>(url))!.Items)
        {
            HttpResponseMessage done = await admin.PutAsJsonAsync($"/api/orders/handover-items/{item.Id}",
                new SaveHandoverItemRequest(detail.Handover.Id, item.Text, true, null, item.Version));
            Assert.True(done.StatusCode == HttpStatusCode.OK, await done.Content.ReadAsStringAsync());
        }

        detail = (await admin.GetFromJsonAsync<HandoverDetailDto>(url))!;
        HttpResponseMessage sent = await admin.PostAsJsonAsync($"/api/orders/handovers/{detail.Handover.Id}/send", new HandoverActionRequest(detail.Handover.Version));
        Assert.True(sent.StatusCode == HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());
        detail = (await sent.Content.ReadFromJsonAsync<HandoverDetailDto>())!;
        HttpResponseMessage accepted = await approver.PostAsJsonAsync($"/api/orders/handovers/{detail.Handover.Id}/accept",
            new HandoverActionRequest(detail.Handover.Version, "Kabul"));
        Assert.True(accepted.StatusCode == HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
    }

    private static Task<DeliveryViewDto> PlanAsync(HttpClient client, Guid orderId, Guid lineId, decimal quantity) =>
        PostCreatedAsync<DeliveryViewDto>(client, $"/api/orders/orders/{orderId}/deliveries",
            new PlanDeliveryRequest(new DateOnly(2027, 1, 8), [new QuantityDto(lineId, quantity)]));

    private static async Task DeliverAsync(HttpClient client, Guid orderId, Guid lineId, decimal quantity)
    {
        DeliveryViewDto delivery = await PlanAsync(client, orderId, lineId, quantity);
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/orders/deliveries/{delivery.Id}/deliver",
            new DeliveryActionRequest(delivery.Version, ReceiverName: "Ali Veli", Lines: [new QuantityDto(lineId, quantity)]));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task<SettingDto> SettingAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == SettingKey);

    private static async Task SetDeliveredOnlyAsync(HttpClient client, string value)
    {
        SettingDto setting = await SettingAsync(client);
        HttpResponseMessage response = await client.PutAsJsonAsync("/api/settings",
            new SaveSettingsRequest(new Dictionary<string, SettingWriteDto> { [SettingKey] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<FromOrderPreviewDto> PreviewAsync(HttpClient client, FromOrderRequest request)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(FromOrder + "/preview", request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<FromOrderPreviewDto>())!;
    }

    private static Task<RecordResponse> CreateAsync(HttpClient client, FromOrderRequest request) => PostCreatedAsync<RecordResponse>(client, FromOrder, request);

    /// <summary>422 beklenir; "lines" alanının tek iletisini döndürür.</summary>
    private static async Task<string> LineErrorAsync(HttpClient client, string url, FromOrderRequest request)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(url, request);
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        JsonNode body = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        return Assert.Single(body["errors"]!["lines"]!.AsArray())!.GetValue<string>();
    }

    private static Task<HttpResponseMessage> EditQuantityAsync(HttpClient client, RecordResponse draft, decimal quantity)
    {
        JsonObject line = draft.Values["lines"]!.AsArray()[0]!.DeepClone().AsObject();
        JsonObject edited = new()
        {
            ["name"] = line["name"]!.DeepClone(), ["quantity"] = quantity, ["unitPrice"] = line["unitPrice"]!.DeepClone(),
            ["taxRatePercent"] = 20m, ["discountPercent"] = 0m, ["sourceOrderLineId"] = line["sourceOrderLineId"]!.DeepClone(),
        };
        return client.PutAsJsonAsync($"{Sales}/{draft.Id}", new RecordWriteRequest(new JsonObject { ["lines"] = new JsonArray(edited) }, draft.Version));
    }

    private static Task<HttpResponseMessage> IssueAsync(HttpClient client, RecordResponse draft) =>
        client.PostAsJsonAsync($"/api/accounting/sales-invoices/{draft.Id}/issue", new IssueInvoiceRequest(draft.Version));

    private static async Task<RecordResponse> IssueOkAsync(HttpClient client, RecordResponse draft)
    {
        HttpResponseMessage response = await IssueAsync(client, draft);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<IssueInvoiceResponse>())!.Invoice;
    }

    private static async Task<T> PostCreatedAsync<T>(HttpClient client, string url, object body)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static async Task<OrderDto> TransitionAsync(HttpClient client, Guid id, string action, string? reason = null)
    {
        OrderDto current = (await client.GetFromJsonAsync<OrderDto>($"/api/orders/orders/{id}"))!;
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/orders/orders/{id}/{action}", new OrderTransitionRequest(current.Version, reason));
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
