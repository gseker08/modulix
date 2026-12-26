using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Events;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Orders;
using Modulix.Shared.Records;
using Modulix.Shared.Warehouse;
using static Modulix.Modules.Orders.OrdersModule.Permissions;
using static Modulix.Modules.Warehouse.WarehouseModule.Permissions;
using Crm = Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Depo çıkışı bildirimi (<c>orders.stock-issue-notice</c>): siparişe bağlı çıkış ve ters kaydı sipariş tarihçesine hareket başına bir bilgi satırı
/// olarak düşer; teslimatın durumu ve miktarı değişmez. Tekrar teslim, geri alınan işlem, uyuşmayan sipariş ve başka tenant, kapalı ve salt okunur
/// modül, yetki.
/// Olay işleyicisini doğrudan çalıştırdığı için olay testleri koleksiyonunda, sırayla koşar.
/// </summary>
[Collection(EventTestCollection.Name)]
public class StockIssueNoticeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Movements = "/api/records/warehouse.stock-movement";
    private const string Base = "/api/warehouse/order-issues";

    [Fact]
    public async Task An_issue_and_its_reversal_leave_one_line_each_and_the_delivery_stays_unchanged()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        World w = await WorldAsync(s, admin);

        OrderStockIssueResultDto issued = await IssueAsync(keeper, w.Delivery.Id, new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 1.5m));
        await DrainAsync(s.Tenant.Id);
        OrderHistoryDto row = Assert.Single(await NoticesAsync(admin, w.Order.Id));
        Assert.Null(row.Reason);
        Assert.Null(row.ShipmentNotice);
        Assert.Equal(Guid.Empty, row.ActorId);
        StockIssueNoticeDto notice = row.StockIssue!;
        Assert.Equal(new StockIssueNoticeDto(w.Delivery.Id, w.Delivery.Number, w.Line, issued.MovementIds[0], "SNC-1", "Sunucu", 1.5m, "Adet", "L1", false), notice);

        // En az bir kez teslim: aynı olayın tekrarı ikinci satır yazmaz.
        await ReplayAsync(s.Tenant.Id);
        Assert.Single(await NoticesAsync(admin, w.Order.Id));

        // Genel uçtan ters kayıt da bildirilir.
        RecordResponse reversal = await PostAsync(admin, Movements, new JsonObject { ["typeKey"] = "Correction", ["reversesMovementId"] = issued.MovementIds[0].ToString() });
        await DrainAsync(s.Tenant.Id);
        await ReplayAsync(s.Tenant.Id);
        List<StockIssueNoticeDto> notices = [.. (await NoticesAsync(admin, w.Order.Id)).Select(h => h.StockIssue!)];
        Assert.Equal(2, notices.Count);
        Assert.Equal(notice with { MovementId = reversal.Id, Reversed = true }, Assert.Single(notices, n => n.Reversed));

        DeliveryViewDto after = (await FulfillmentAsync(admin, w.Order.Id)).Deliveries.Single();
        Assert.Equal(State(w.Delivery), State(after));
        await AssertDeliveriesSucceededAsync(s.Tenant.Id);
    }

    [Fact]
    public async Task Every_movement_of_a_multi_line_issue_gets_its_own_line_even_when_replayed()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        World w = await WorldAsync(s, admin);

        OrderStockIssueResultDto issued = await IssueAsync(keeper, w.Delivery.Id,
            new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 0.5m), new OrderStockIssueLineRequest(w.Line, w.Lot2, w.B, 0.5m));
        await DrainAsync(s.Tenant.Id);
        await ReplayAsync(s.Tenant.Id);

        Assert.Equal(2, issued.MovementIds.Count);
        List<OrderHistoryDto> rows = await NoticesAsync(admin, w.Order.Id);
        Assert.Equal(issued.MovementIds.Order(), rows.Select(h => h.StockIssue!.MovementId).Order());
    }

    [Fact]
    public async Task A_rejected_issue_and_an_unlinked_movement_publish_nothing()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        World w = await WorldAsync(s, admin);

        // İkinci satırda yetersiz stok: ilk satırın hareketi ve olayı da geri alınır.
        HttpResponseMessage response = await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id),
            new CreateOrderStockIssueRequest(Guid.NewGuid(), [new(w.Line, w.Lot1, w.A, 1m), new(w.Line, w.Lot2, w.A, 1m)]));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        // Bağsız hareket (genel uçtan giriş) olay üretmez.
        await PostAsync(admin, Movements, new JsonObject { ["typeKey"] = "Receipt", ["lotId"] = w.Lot1.ToString(), ["toLocationId"] = w.A.ToString(), ["quantity"] = 1 });

        Assert.Equal(0, await StockEventCountAsync(s.Tenant.Id));
    }

    [Fact]
    public async Task A_rejected_reversal_publishes_nothing_and_keeps_the_balance()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        World w = await WorldAsync(s, admin);
        OrderStockIssueResultDto issued = await IssueAsync(keeper, w.Delivery.Id, new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 1m));
        var reversal = new JsonObject { ["typeKey"] = "Correction", ["reversesMovementId"] = issued.MovementIds[0].ToString() };
        await PostAsync(admin, Movements, reversal);
        int events = await StockEventCountAsync(s.Tenant.Id);
        decimal balance = await BalanceAsync(s.Tenant.Id, w.Lot1, w.A);

        // Geri alınmış hareket yeniden geri alınamaz.
        HttpResponseMessage again = await admin.PostAsJsonAsync(Movements, new RecordWriteRequest((JsonObject)reversal.DeepClone()));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, again.StatusCode);
        Assert.Equal(2, events);
        Assert.Equal(events, await StockEventCountAsync(s.Tenant.Id));
        Assert.Equal(balance, await BalanceAsync(s.Tenant.Id, w.Lot1, w.A));
    }

    [Fact]
    public async Task A_delivery_that_does_not_belong_to_the_named_order_or_tenant_writes_nothing()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient keeperA = await LoginAsync(a.Keeper);
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        World w = await WorldAsync(a, adminA);
        World other = await WorldAsync(b, adminB);

        // Bozuk ya da kötü niyetli yük: olay B'nin siparişini ve teslimatını gösteriyor.
        await IssueAsync(keeperA, w.Delivery.Id, new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 0.5m));
        await RewritePayloadAsync(a.Tenant.Id, (w.Order.Id, other.Order.Id), (w.Delivery.Id, other.Delivery.Id));
        // Aynı tenant: teslimat doğru, sipariş başka.
        await IssueAsync(keeperA, w.Delivery.Id, new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 0.5m));
        Guid unrelated = Guid.NewGuid();
        await RewritePayloadAsync(a.Tenant.Id, (w.Order.Id, unrelated));
        await DrainAsync(a.Tenant.Id);

        await AssertDeliveriesSucceededAsync(a.Tenant.Id);
        Assert.Empty(await NoticesAsync(adminA, w.Order.Id));
        Assert.Empty(await NoticesAsync(adminB, other.Order.Id));
        Assert.Equal(other.Delivery.Version, (await FulfillmentAsync(adminB, other.Order.Id)).Deliveries.Single().Version);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/orders/orders/{w.Order.Id}/history")).StatusCode);
    }

    [Fact]
    public async Task Closed_or_read_only_orders_receive_nothing()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        World w = await WorldAsync(s, admin);

        await IssueAsync(keeper, w.Delivery.Id, new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 0.5m));
        await factory.SetEntitlementEndAsync(s.Tenant.Id, "orders", DateTimeOffset.UtcNow.AddDays(-90));
        await DrainAsync(s.Tenant.Id);
        await factory.SetEntitlementEndAsync(s.Tenant.Id, "orders", null);
        Assert.Empty(await NoticesAsync(admin, w.Order.Id));
        // Salt okunurda abone yazmadan tamamlar.
        Assert.Equal([EventDeliveryStatus.Succeeded], await DeliveryStatusesAsync(s.Tenant.Id));

        await IssueAsync(keeper, w.Delivery.Id, new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 0.5m));
        await factory.SetModuleAsync(s.Tenant.Id, "orders", enabled: false);
        await DrainAsync(s.Tenant.Id);
        await factory.SetModuleAsync(s.Tenant.Id, "orders", enabled: true);
        Assert.Empty(await NoticesAsync(admin, w.Order.Id));
        // Kapalı modül için teslim açılmaz; olay dağıtılmış sayılır ve modül açılınca da işlenmez.
        Assert.Equal([EventDeliveryStatus.Succeeded], await DeliveryStatusesAsync(s.Tenant.Id));
        Assert.Equal(0, await factory.ScalarAsync<int>(s.Tenant.Id,
            "SELECT COUNT(*) FROM platform.OutboxMessages WHERE TenantId = @t AND EventType LIKE 'warehouse.stock.%' AND DispatchedAt IS NULL", ("@t", s.Tenant.Id)));
    }

    [Fact]
    public async Task The_line_follows_order_visibility()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient reader = await LoginAsync(s.NoWrite);
        using HttpClient noOrders = await LoginAsync(s.NoOrders);
        using HttpClient own = await LoginAsync(s.Own);
        World w = await WorldAsync(s, admin);
        await IssueAsync(keeper, w.Delivery.Id, new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 1m));
        await DrainAsync(s.Tenant.Id);

        Assert.Single(await NoticesAsync(reader, w.Order.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await noOrders.GetAsync($"/api/orders/orders/{w.Order.Id}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"/api/orders/orders/{w.Order.Id}/history")).StatusCode);
    }

    // ---- Yardımcılar ----

    private static string PreviewUrl(Guid delivery) => $"{Base}/deliveries/{delivery}/preview";

    private static string IssueUrl(Guid delivery) => $"{Base}/deliveries/{delivery}";

    private static DateOnly Tomorrow => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);

    private static async Task<OrderStockIssueResultDto> IssueAsync(HttpClient client, Guid delivery, params OrderStockIssueLineRequest[] lines)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(IssueUrl(delivery), new CreateOrderStockIssueRequest(Guid.NewGuid(), lines));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<OrderStockIssueResultDto>())!;
    }

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<FulfillmentDto> FulfillmentAsync(HttpClient client, Guid orderId) =>
        (await client.GetFromJsonAsync<FulfillmentDto>($"/api/orders/orders/{orderId}/fulfillment"))!;

    /// <summary>Teslimatın olayla değişmemesi gereken alanları (sürüm dışında).</summary>
    private static (Guid, string, DateOnly, DateOnly?, string?, decimal) State(DeliveryViewDto d) =>
        (d.Id, d.Status, d.PlannedDate, d.ActualDate, d.ReceiverName, d.Lines.Sum(l => l.Delivered));

    private static async Task<List<OrderHistoryDto>> NoticesAsync(HttpClient client, Guid orderId) =>
        [.. (await client.GetFromJsonAsync<List<OrderHistoryDto>>($"/api/orders/orders/{orderId}/history"))!.Where(h => h.Kind == "StockIssueNotice")];

    /// <summary>Henüz dağıtılmamış depo olaylarının yükündeki kimlikleri değiştirir.</summary>
    private async Task RewritePayloadAsync(Guid tenantId, params (Guid From, Guid To)[] changes)
    {
        foreach ((Guid from, Guid to) in changes)
        {
            await SqlAsync(tenantId,
                "UPDATE platform.OutboxMessages SET Payload = REPLACE(Payload, {1}, {2}) WHERE TenantId = {0} AND DispatchedAt IS NULL AND EventType LIKE 'warehouse.stock.%' AND CHARINDEX({1}, Payload) > 0",
                tenantId, from.ToString(), to.ToString());
        }
    }

    private async Task DrainAsync(Guid tenantId)
    {
        for (int i = 0; i < 50; i++)
        {
            using var scope = factory.OpenScope(tenantId);
            var round = await scope.ServiceProvider.GetRequiredService<EventDispatcher>().RunOnceAsync(CancellationToken.None);
            if (round.Dispatched == 0 && round.Delivered == 0)
            {
                return;
            }
        }
    }

    /// <summary>Bildirim teslimlerini yeniden "bekliyor" yapar: en az bir kez teslim garantisinin tekrarını taklit eder.</summary>
    private async Task ReplayAsync(Guid tenantId)
    {
        using (var scope = factory.OpenScope(tenantId))
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database.ExecuteSqlRawAsync(
                "DELETE FROM platform.EventDeliveries WHERE TenantId = {0}; UPDATE platform.OutboxMessages SET DispatchedAt = NULL WHERE TenantId = {0}", tenantId);
        }

        await DrainAsync(tenantId);
    }

    private Task<int> StockEventCountAsync(Guid tenantId) => factory.ScalarAsync<int>(tenantId,
        "SELECT COUNT(*) FROM platform.OutboxMessages WHERE TenantId = @t AND EventType LIKE 'warehouse.stock.%'", ("@t", tenantId));

    private Task<decimal> BalanceAsync(Guid tenantId, Guid lot, Guid location) => factory.ScalarAsync<decimal>(tenantId,
        "SELECT Quantity FROM warehouse.StockBalances WHERE TenantId = @t AND LotId = @l AND LocationId = @o", ("@t", tenantId), ("@l", lot), ("@o", location));

    /// <summary>Bildirim teslimlerinin durumları, olay sırasıyla.</summary>
    private async Task<List<EventDeliveryStatus>> DeliveryStatusesAsync(Guid tenantId)
    {
        using var scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.EventDeliveries.AsNoTracking()
            .Where(d => d.TenantId == tenantId && d.Subscription == "orders.stock-issue-notice")
            .OrderBy(d => d.Status).Select(d => d.Status).ToListAsync();
    }

    private async Task AssertDeliveriesSucceededAsync(Guid tenantId)
    {
        using var scope = factory.OpenScope(tenantId);
        List<EventDelivery> deliveries = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EventDeliveries.AsNoTracking()
            .Where(d => d.TenantId == tenantId && d.Subscription == "orders.stock-issue-notice").ToListAsync();
        Assert.NotEmpty(deliveries);
        Assert.All(deliveries, d => Assert.Equal(EventDeliveryStatus.Succeeded, d.Status));
    }

    private sealed record World(
        OrderDto Order, DeliveryViewDto Delivery, Guid Line, Guid ServiceLine, Guid Item, Guid Lot1, Guid Lot2, Guid OtherLot, Guid A, Guid B);

    /// <summary>
    /// CRM ürününe bağlı kart (iki parti, iki lokasyonda 5'er adet), birimi farklı bağsız kart (A'da 3 kg) ve bu ürünün kalemi için planlı
    /// 2 adetlik teslimat.
    /// </summary>
    private async Task<World> WorldAsync(Setup s, HttpClient admin)
    {
        HttpResponseMessage unitResponse = await admin.PostAsJsonAsync("/api/crm/units", new SaveMeasureUnitRequest("DP1", "Depo birimi", "count"));
        Assert.True(unitResponse.IsSuccessStatusCode, await unitResponse.Content.ReadAsStringAsync());
        MeasureUnitDto unit = (await unitResponse.Content.ReadFromJsonAsync<MeasureUnitDto>())!;
        HttpResponseMessage productResponse = await admin.PostAsJsonAsync("/api/crm/products", new SaveProductRequest("SNC", "Sunucu ürünü", unit.Id, "Product", "Active"));
        Assert.True(productResponse.IsSuccessStatusCode, await productResponse.Content.ReadAsStringAsync());
        Guid product = (await productResponse.Content.ReadFromJsonAsync<ProductDto>())!.Id;

        using HttpClient sales = await LoginAsync(s.Sales);
        using HttpClient ops = await LoginAsync(s.Ops);
        OrderDto order = await AcceptedOrderAsync(s, sales, ops);
        await SqlAsync(s.Tenant.Id, "UPDATE orders.OrderLines SET ProductId = {0}, UnitName = N'adet' WHERE OrderId = {1} AND Name = 'Sunucu'", product, order.Id);
        Guid line = await factory.ScalarAsync<Guid>(s.Tenant.Id, "SELECT Id FROM orders.OrderLines WHERE TenantId = @t AND OrderId = @o AND Name = N'Sunucu'",
            ("@t", s.Tenant.Id), ("@o", order.Id));
        Guid serviceLine = await factory.ScalarAsync<Guid>(s.Tenant.Id, "SELECT Id FROM orders.OrderLines WHERE TenantId = @t AND OrderId = @o AND Name = N'Kurulum'",
            ("@t", s.Tenant.Id), ("@o", order.Id));
        HttpResponseMessage planned = await ops.PostAsJsonAsync($"/api/orders/orders/{order.Id}/deliveries",
            new PlanDeliveryRequest(Tomorrow.AddDays(5), [new QuantityDto(line, 2m)]));
        Assert.True(planned.StatusCode == HttpStatusCode.Created, await planned.Content.ReadAsStringAsync());
        DeliveryViewDto delivery = (await planned.Content.ReadFromJsonAsync<DeliveryViewDto>())!;

        RecordResponse facility = await PostAsync(admin, "/api/records/warehouse.facility", new JsonObject { ["code"] = "DP", ["name"] = "Çıkış tesisi" });
        await PostAsync(admin, "/api/records/warehouse.location-level", new JsonObject
        {
            ["facilityId"] = facility.Id.ToString(), ["position"] = 1, ["key"] = "bin", ["name"] = "Göz", ["characterSet"] = "alphanumeric", ["minLength"] = 1, ["maxLength"] = 8,
        });
        Guid a = (await PostAsync(admin, "/api/records/warehouse.location", new JsonObject { ["facilityId"] = facility.Id.ToString(), ["value"] = "A1" })).Id;
        Guid b = (await PostAsync(admin, "/api/records/warehouse.location", new JsonObject { ["facilityId"] = facility.Id.ToString(), ["value"] = "B1" })).Id;
        Guid item = (await PostAsync(admin, "/api/records/warehouse.stock-item", new JsonObject { ["code"] = "SNC-1", ["name"] = "Sunucu", ["productId"] = product.ToString() })).Id;
        Guid other = (await PostAsync(admin, "/api/records/warehouse.stock-item", new JsonObject { ["code"] = "KG-1", ["name"] = "Dökme", ["unitKey"] = "Kilogram" })).Id;
        Guid owner = (await PostAsync(admin, "/api/records/core.party", new JsonObject { ["name"] = "Malik Ltd.", ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] })).Id;
        async Task<Guid> Lot(string number, Guid stockItem, Guid location, int quantity)
        {
            Guid lot = (await PostAsync(admin, "/api/records/warehouse.lot", new JsonObject
            {
                ["lotNo"] = number, ["stockItemId"] = stockItem.ToString(), ["ownerPartyId"] = owner.ToString(),
            })).Id;
            await PostAsync(admin, Movements, new JsonObject { ["typeKey"] = "Receipt", ["lotId"] = lot.ToString(), ["toLocationId"] = location.ToString(), ["quantity"] = quantity });
            return lot;
        }

        Guid lot1 = await Lot("L1", item, a, 5);
        Guid lot2 = await Lot("L2", item, b, 5);
        Guid otherLot = await Lot("L3", other, a, 3);
        return new World(order, delivery, line, serviceLine, item, lot1, lot2, otherLot, a, b);
    }

    private static SaveHandoverRequest Full(long version, Guid responsible) => new(
        version, Scope: "Sunucu cihazlarının kurulumu", Deliverables: "Kurulu cihazlar ve rapor", Location: "Gebze depo", ContactName: "Ali Veli", ContactPhone: "0532 000 00 00",
        TargetStartDate: new DateOnly(2099, 12, 1), TargetEndDate: new DateOnly(2099, 12, 15), Priority: "High", ResponsibleUserId: responsible,
        CompletionCriteria: "Cihazlar çalışır durumda", AcceptanceCriteria: "Müşteri kabul tutanağını imzalar");

    private async Task<OrderDto> AcceptedOrderAsync(Setup s, HttpClient sales, HttpClient ops)
    {
        var order = await ApprovedOrderAsync(s, sales);
        await SqlAsync(s.Tenant.Id, "UPDATE orders.OrderLines SET Kind = 'Product' WHERE OrderId = {0} AND Name = 'Sunucu'", order.Id);
        var created = await sales.PostAsJsonAsync($"/api/orders/orders/{order.Id}/handover", new { });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var detail = (await created.Content.ReadFromJsonAsync<HandoverDetailDto>())!;
        var saved = await sales.PutAsJsonAsync($"/api/orders/handovers/{detail.Handover.Id}", Full(detail.Handover.Version, s.Ops.Id));
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        detail = (await sales.GetFromJsonAsync<HandoverDetailDto>($"/api/orders/orders/{order.Id}/handover"))!;
        foreach (var item in detail.Items)
        {
            var done = await sales.PutAsJsonAsync($"/api/orders/handover-items/{item.Id}", new SaveHandoverItemRequest(detail.Handover.Id, item.Text, true, null, item.Version));
            Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        }

        detail = (await sales.GetFromJsonAsync<HandoverDetailDto>($"/api/orders/orders/{order.Id}/handover"))!;
        var sent = await sales.PostAsJsonAsync($"/api/orders/handovers/{detail.Handover.Id}/send", new HandoverActionRequest(detail.Handover.Version));
        Assert.True(sent.StatusCode == HttpStatusCode.OK, await sent.Content.ReadAsStringAsync());
        var sentDetail = (await sent.Content.ReadFromJsonAsync<HandoverDetailDto>())!;
        var accepted = await ops.PostAsJsonAsync($"/api/orders/handovers/{sentDetail.Handover.Id}/accept", new HandoverActionRequest(sentDetail.Handover.Version, "Kabul"));
        Assert.True(accepted.StatusCode == HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        return order;
    }

    private async Task SqlAsync(Guid tenantId, string sql, params object[] args)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.True(await db.Database.ExecuteSqlRawAsync(sql, args) >= 1);
    }

    private async Task<OrderDto> ApprovedOrderAsync(Setup s, HttpClient sales)
    {
        var accepted = await AcceptedQuoteAsync(sales, s.CompanyId);
        var response = await sales.PostAsJsonAsync($"/api/orders/from-quote/{accepted.Id}", new CreateOrderFromQuoteRequest());
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var order = (await response.Content.ReadFromJsonAsync<OrderDto>())!;
        using var approver = await LoginAsync(s.Approver);
        await TransitionAsync(sales, order.Id, "submit-for-approval");
        return await TransitionAsync(approver, order.Id, "approve");
    }

    private static async Task<OrderDto> TransitionAsync(HttpClient client, Guid id, string action)
    {
        var current = (await client.GetFromJsonAsync<OrderDto>($"/api/orders/orders/{id}"))!;
        var response = await client.PostAsJsonAsync($"/api/orders/orders/{id}/{action}", new OrderTransitionRequest(current.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<OrderDto>())!;
    }

    private static async Task<QuoteDto> AcceptedQuoteAsync(HttpClient client, Guid companyId)
    {
        var create = await client.PostAsJsonAsync("/api/crm/quotes", new SaveQuoteRequest("Cihaz ve kurulum teklifi", companyId, ValidUntil: DateTimeOffset.UtcNow.AddDays(30)));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var quote = (await create.Content.ReadFromJsonAsync<QuoteDto>())!;
        foreach (var (name, quantity, price) in new[] { ("Sunucu", 2m, 7431.29m), ("Kurulum", 1m, 5827.61m) })
        {
            var added = await client.PostAsJsonAsync("/api/crm/quote-lines", new SaveQuoteLineRequest(quote.Id, name, "Free", null, quantity, price, null, "None", 0m, 20m, null, "Standard"));
            Assert.True(added.StatusCode == HttpStatusCode.Created, await added.Content.ReadAsStringAsync());
        }

        await QuoteTransitionAsync(client, quote.Id, "present");
        return await QuoteTransitionAsync(client, quote.Id, "record-accepted");
    }

    private static async Task<QuoteDto> QuoteTransitionAsync(HttpClient client, Guid id, string action)
    {
        var current = (await client.GetFromJsonAsync<QuoteDto>($"/api/crm/quotes/{id}"))!;
        var response = await client.PostAsJsonAsync($"/api/crm/quotes/{id}/{action}", new QuoteTransitionRequest(current.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<QuoteDto>())!;
    }

    private sealed record Setup(
        Tenant Tenant, ModulixUser Admin, ModulixUser Sales, ModulixUser Approver, ModulixUser Ops, ModulixUser Keeper, ModulixUser NoWrite,
        ModulixUser NoOrders, ModulixUser Own, Guid CompanyId);

    private async Task<Setup> SetUpAsync()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "orders", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "warehouse", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        ModulixUser sales = await factory.CreateUserAsync(tenant);
        ModulixUser approver = await factory.CreateUserAsync(tenant);
        ModulixUser ops = await factory.CreateUserAsync(tenant);
        ModulixUser keeper = await factory.CreateUserAsync(tenant);
        ModulixUser noWrite = await factory.CreateUserAsync(tenant);
        ModulixUser noOrders = await factory.CreateUserAsync(tenant);
        ModulixUser own = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);

        string[] quoteWork = [Crm.CompaniesRead, Crm.QuotesRead, Crm.QuotesWrite, Crm.QuotesPresent, Crm.QuotesRecordDecision, Crm.QuotesManualPrice];
        string[] activityWork = [Crm.ActivitiesRead, Crm.ActivitiesWrite, Crm.ActivitiesAssign];
        await factory.CreateRoleAsync(tenant.Id, [OrdersRead, OrdersCreate, OrdersWrite, FinancialsRead, HandoversWrite, HandoversSend, .. quoteWork, .. activityWork], Scope.All, sales);
        await factory.CreateRoleAsync(tenant.Id, [OrdersRead, FinancialsRead, OrdersApprove, OrdersCancel], Scope.All, approver);
        await factory.CreateRoleAsync(tenant.Id, [OrdersRead, HandoversAccept, JobsAssign, JobsManage, FulfillmentRecord, .. activityWork], Scope.All, ops);

        using HttpClient client = await LoginAsync(admin);
        // Depo sorumlusu şablonu sipariş okuma iznini de getirir.
        RoleTemplateDto template = (await client.GetFromJsonAsync<List<RoleTemplateDto>>("/api/roles/templates"))!.Single(t => t.Key == "warehouse.manager");
        Assert.Contains(OrdersRead, template.Permissions);
        await factory.CreateRoleAsync(tenant.Id, template.Permissions, (Scope)template.Scope, keeper);
        string[] warehouse = [MovementsRead, LotsRead, StockItemsRead, LocationsRead];
        await factory.CreateRoleAsync(tenant.Id, [.. warehouse, OrdersRead], Scope.All, noWrite);
        await factory.CreateRoleAsync(tenant.Id, [.. warehouse, MovementsWrite], Scope.All, noOrders);
        await factory.CreateRoleAsync(tenant.Id, [.. warehouse, MovementsWrite, OrdersRead], Scope.Own, own);
        HttpResponseMessage company = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        Assert.Equal(HttpStatusCode.Created, company.StatusCode);
        Guid companyId = (await company.Content.ReadFromJsonAsync<CompanyDto>())!.Id;
        return new Setup(tenant, admin, sales, approver, ops, keeper, noWrite, noOrders, own, companyId);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
