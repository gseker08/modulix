using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Access;
using Modulix.Shared.Audit;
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
/// Sipariş teslimatından depodan çıkış: onaylı siparişin teslimatından hareketler ya hepsi ya hiçbiri yazılır ve sipariş kalemine bağlanır;
/// teslimat değişmez. Doğrulama, tekrar/eşzamanlılık, ters kayıt ve yeniden planlama zinciri, tenant izolasyonu, yetki, modül kapalı/salt
/// okunur ve gümrük altındaki parti.
/// </summary>
public class WarehouseOrderIssueTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Movements = "/api/records/warehouse.stock-movement";
    private const string Balances = "/api/records/warehouse.stock-balance";
    private const string Base = "/api/warehouse/order-issues";

    [Fact]
    public async Task Issue_from_a_planned_delivery_lowers_balances_links_movements_and_leaves_the_delivery_unchanged()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        World w = await WorldAsync(s, admin);

        OrderStockIssuePreviewDto preview = (await keeper.GetFromJsonAsync<OrderStockIssuePreviewDto>(PreviewUrl(w.Delivery.Id)))!;
        Assert.Equal((true, true, false), (preview.OrderApproved, preview.DeliveryOpen, preview.DeliveryDelivered));
        OrderStockIssueLineDto line = Assert.Single(preview.Lines);
        Assert.Equal((2m, 0m, (decimal?)2m, (Guid?)w.Item), (line.PlannedQuantity, line.IssuedQuantity, line.SuggestedQuantity, line.SelectedStockItemId));
        Assert.True(Assert.Single(line.MatchedItems).UnitMatches);

        OrderStockIssueSourcesDto sources = (await keeper.GetFromJsonAsync<OrderStockIssueSourcesDto>($"{Base}/stock-items/{w.Item}/sources"))!;
        Assert.Equal([(w.Lot1, w.A, 5m), (w.Lot2, w.B, 5m)], sources.Sources.Select(x => (x.LotId, x.LocationId, x.Quantity)).OrderBy(x => x.LocationId == w.A ? 0 : 1));
        Assert.All(sources.Sources, x => Assert.False(string.IsNullOrEmpty(x.OwnerName)));

        HttpResponseMessage response = await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id),
            new CreateOrderStockIssueRequest(Guid.NewGuid(), [new(w.Line, w.Lot1, w.A, 1m), new(w.Line, w.Lot2, w.B, 1m)]));
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        OrderStockIssueResultDto result = (await response.Content.ReadFromJsonAsync<OrderStockIssueResultDto>())!;
        Assert.Equal(2, result.MovementIds.Count);
        Assert.Equal((4m, 4m), (await BalanceAsync(admin, w.Lot1, w.A), await BalanceAsync(admin, w.Lot2, w.B)));

        RecordResponse movement = (await admin.GetFromJsonAsync<RecordResponse>($"{Movements}/{result.MovementIds[0]}"))!;
        Assert.Equal((w.Order.Id.ToString(), w.Delivery.Id.ToString(), w.Line.ToString()), (Text(movement, "orderId"), Text(movement, "deliveryId"), Text(movement, "orderLineId")));
        Assert.Equal(2, (await ListAsync(admin, Movements, $"orderId={w.Order.Id}")).Count);
        AuditPageResponse history = (await admin.GetFromJsonAsync<AuditPageResponse>($"{Movements}/{movement.Id}/history"))!;
        Assert.NotEmpty(history.Items);

        OrderStockIssueSummaryDto[] summary = (await keeper.GetFromJsonAsync<OrderStockIssueSummaryDto[]>($"{Base}/{w.Order.Id}"))!;
        OrderStockIssueSummaryDto row = Assert.Single(summary);
        Assert.Equal((w.Delivery.Id, w.Line, w.Item, 2m, "Piece"), (row.DeliveryId, row.OrderLineId, row.StockItemId, row.Quantity, row.UnitKey));

        // Çıkış teslim sayılmaz (K1).
        FulfillmentDto fulfillment = await FulfillmentAsync(admin, w.Order.Id);
        Assert.Equal(("Planned", 0m), (fulfillment.Deliveries.Single().Status, fulfillment.Products.Single().Delivered));
    }

    [Fact]
    public async Task Invalid_issues_are_rejected_and_nothing_is_written()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient ops = await LoginAsync(s.Ops);
        World w = await WorldAsync(s, admin);

        async Task<ValidationProblemDetails> Reject(params OrderStockIssueLineRequest[] lines) =>
            await ValidationProblemAsync(await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id), new CreateOrderStockIssueRequest(Guid.NewGuid(), lines)));

        // Aynı birimde planlanan 2 aşılamaz.
        Assert.Contains("lines[1].quantity", (await Reject(new(w.Line, w.Lot1, w.A, 2m), new(w.Line, w.Lot2, w.B, 0.5m))).Errors.Keys);
        // İkinci satırdaki yetersiz stok (L2 bu lokasyonda yok) ilk satırı da geri alır.
        ValidationProblemDetails shortage = await Reject(new(w.Line, w.Lot1, w.A, 1m), new(w.Line, w.Lot2, w.A, 1m));
        Assert.Contains("lines[1].quantity", shortage.Errors.Keys);
        // Başka teslimatın (bu teslimatta olmayan) kalemi.
        Assert.Contains("lines[0].orderLineId", (await Reject(new OrderStockIssueLineRequest(w.ServiceLine, w.Lot1, w.A, 1m))).Errors.Keys);
        Assert.Contains("lines[0].lotId", (await Reject(new OrderStockIssueLineRequest(w.Line, Guid.NewGuid(), w.A, 1m))).Errors.Keys);
        Assert.Contains("lines[0].quantity", (await Reject(new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 0m))).Errors.Keys);
        Assert.Contains("lines", (await Reject()).Errors.Keys);
        Assert.Contains("idempotencyKey", (await ValidationProblemAsync(await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id),
            new CreateOrderStockIssueRequest(Guid.Empty, [new(w.Line, w.Lot1, w.A, 1m)])))).Errors.Keys);

        // Pasif parti.
        await SqlAsync(s.Tenant.Id, "UPDATE warehouse.Lots SET IsActive = 0 WHERE Id = {0}", w.Lot1);
        Assert.Contains("lines[0].lotId", (await Reject(new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 1m))).Errors.Keys);
        await SqlAsync(s.Tenant.Id, "UPDATE warehouse.Lots SET IsActive = 1 WHERE Id = {0}", w.Lot1);

        // Hizmet kalemi.
        await SqlAsync(s.Tenant.Id, "UPDATE orders.OrderLines SET Kind = 'Service' WHERE Id = {0}", w.Line);
        Assert.Contains("lines[0].orderLineId", (await Reject(new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 1m))).Errors.Keys);
        await SqlAsync(s.Tenant.Id, "UPDATE orders.OrderLines SET Kind = 'Product' WHERE Id = {0}", w.Line);

        CreateOrderStockIssueRequest one = new(Guid.NewGuid(), [new(w.Line, w.Lot1, w.A, 1m)]);
        await SqlAsync(s.Tenant.Id, "UPDATE orders.Orders SET Status = 'Draft' WHERE Id = {0}", w.Order.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id), one)).StatusCode);
        await SqlAsync(s.Tenant.Id, "UPDATE orders.Orders SET Status = 'Approved' WHERE Id = {0}", w.Order.Id);

        HttpResponseMessage failed = await ops.PostAsJsonAsync($"/api/orders/deliveries/{w.Delivery.Id}/fail", new DeliveryActionRequest(w.Delivery.Version, Reason: "Adres kapalı"));
        Assert.True(failed.StatusCode == HttpStatusCode.OK, await failed.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Conflict, (await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id), one)).StatusCode);

        Assert.Empty(await ListAsync(admin, Movements, $"orderId={w.Order.Id}"));
        Assert.Equal((5m, 5m), (await BalanceAsync(admin, w.Lot1, w.A), await BalanceAsync(admin, w.Lot2, w.B)));

        // Genel uçtan bağ alanı yazılamaz (K10).
        ValidationProblemDetails direct = await ValidationProblemAsync(await admin.PostAsJsonAsync(Movements, new RecordWriteRequest(new JsonObject
        {
            ["typeKey"] = "Issue", ["lotId"] = w.Lot1.ToString(), ["fromLocationId"] = w.A.ToString(), ["quantity"] = 1,
            ["orderId"] = w.Order.Id.ToString(), ["deliveryId"] = w.Delivery.Id.ToString(), ["orderLineId"] = w.Line.ToString(),
        })));
        Assert.Contains("orderId", direct.Errors.Keys);
    }

    [Fact]
    public async Task Repeated_and_concurrent_requests_do_not_issue_twice()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient second = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        World w = await WorldAsync(s, admin);

        CreateOrderStockIssueRequest request = new(Guid.NewGuid(), [new(w.Line, w.Lot1, w.A, 1m)]);
        HttpResponseMessage[] same = await Task.WhenAll(keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id), request), second.PostAsJsonAsync(IssueUrl(w.Delivery.Id), request));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Conflict], same.Select(r => r.StatusCode).Order());
        Assert.Equal(HttpStatusCode.Conflict, (await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id), request)).StatusCode);
        Assert.Equal(4m, await BalanceAsync(admin, w.Lot1, w.A));

        // Farklı anahtarla eşzamanlı iki istek planlananı birlikte aşamaz (kalan 1).
        HttpResponseMessage[] different = await Task.WhenAll(
            keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id), request with { IdempotencyKey = Guid.NewGuid() }),
            second.PostAsJsonAsync(IssueUrl(w.Delivery.Id), request with { IdempotencyKey = Guid.NewGuid() }));
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.UnprocessableEntity], different.Select(r => r.StatusCode).Order());
        Assert.Equal(3m, await BalanceAsync(admin, w.Lot1, w.A));
    }

    [Fact]
    public async Task Reversal_lowers_the_net_quantity_and_a_rescheduled_delivery_counts_earlier_issues()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient ops = await LoginAsync(s.Ops);
        World w = await WorldAsync(s, admin);

        OrderStockIssueResultDto first = await IssueAsync(keeper, w.Delivery.Id, new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 2m));
        RecordResponse reversal = await PostAsync(admin, Movements, new JsonObject { ["typeKey"] = "Correction", ["reversesMovementId"] = first.MovementIds[0].ToString() });
        Assert.Equal((w.Order.Id.ToString(), w.Delivery.Id.ToString(), w.Line.ToString()), (Text(reversal, "orderId"), Text(reversal, "deliveryId"), Text(reversal, "orderLineId")));
        Assert.Empty((await keeper.GetFromJsonAsync<OrderStockIssueSummaryDto[]>($"{Base}/{w.Order.Id}"))!);
        await IssueAsync(keeper, w.Delivery.Id, new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 1.5m));
        Assert.Equal(1.5m, Assert.Single((await keeper.GetFromJsonAsync<OrderStockIssueSummaryDto[]>($"{Base}/{w.Order.Id}"))!).Quantity);

        HttpResponseMessage failed = await ops.PostAsJsonAsync($"/api/orders/deliveries/{w.Delivery.Id}/fail", new DeliveryActionRequest(w.Delivery.Version, Reason: "Adres kapalı"));
        Assert.True(failed.StatusCode == HttpStatusCode.OK, await failed.Content.ReadAsStringAsync());
        DeliveryViewDto old = (await failed.Content.ReadFromJsonAsync<DeliveryViewDto>())!;
        HttpResponseMessage rescheduled = await ops.PostAsJsonAsync($"/api/orders/deliveries/{old.Id}/reschedule",
            new DeliveryActionRequest(old.Version, Reason: "Yeni gün", PlannedDate: Tomorrow.AddDays(9)));
        Assert.True(rescheduled.IsSuccessStatusCode, await rescheduled.Content.ReadAsStringAsync());
        DeliveryViewDto next = (await FulfillmentAsync(admin, w.Order.Id)).Deliveries.Single(d => d.RescheduledFromId == old.Id);

        // İptal/başarısızlık hareketi geri almaz (K8); yeni teslimatta eski net çıkış sayılır (K9).
        Assert.Equal(3.5m, await BalanceAsync(admin, w.Lot1, w.A));
        OrderStockIssueLineDto line = Assert.Single((await keeper.GetFromJsonAsync<OrderStockIssuePreviewDto>(PreviewUrl(next.Id)))!.Lines);
        Assert.Equal((1.5m, (decimal?)0.5m), (line.IssuedQuantity, line.SuggestedQuantity));
        Assert.Contains("lines[0].quantity", (await ValidationProblemAsync(await keeper.PostAsJsonAsync(IssueUrl(next.Id),
            new CreateOrderStockIssueRequest(Guid.NewGuid(), [new(w.Line, w.Lot1, w.A, 1m)])))).Errors.Keys);
        await IssueAsync(keeper, next.Id, new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 0.5m));
    }

    [Fact]
    public async Task Another_tenants_records_are_not_found_and_not_listed()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient adminA = await LoginAsync(a.Admin);
        using HttpClient adminB = await LoginAsync(b.Admin);
        using HttpClient keeperA = await LoginAsync(a.Keeper);
        using HttpClient keeperB = await LoginAsync(b.Keeper);
        World wa = await WorldAsync(a, adminA);
        World wb = await WorldAsync(b, adminB);
        await IssueAsync(keeperA, wa.Delivery.Id, new OrderStockIssueLineRequest(wa.Line, wa.Lot1, wa.A, 1m));

        CreateOrderStockIssueRequest request = new(Guid.NewGuid(), [new(wa.Line, wb.Lot1, wb.A, 1m)]);
        Assert.Equal(HttpStatusCode.NotFound, (await keeperB.GetAsync(PreviewUrl(wa.Delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await keeperB.PostAsJsonAsync(IssueUrl(wa.Delivery.Id), request)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await keeperB.GetAsync($"{Base}/{wa.Order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await keeperB.GetAsync($"{Base}/stock-items/{wa.Item}/sources")).StatusCode);
        Assert.Contains("lines[0].lotId", (await ValidationProblemAsync(await keeperA.PostAsJsonAsync(IssueUrl(wa.Delivery.Id), request))).Errors.Keys);
        Assert.Contains("lines[0].locationId", (await ValidationProblemAsync(await keeperA.PostAsJsonAsync(IssueUrl(wa.Delivery.Id),
            new CreateOrderStockIssueRequest(Guid.NewGuid(), [new(wa.Line, wa.Lot1, wb.A, 1m)])))).Errors.Keys);
        Assert.Empty((await keeperB.GetFromJsonAsync<OrderStockIssueSummaryDto[]>($"{Base}/{wb.Order.Id}"))!);
        Assert.Empty(await ListAsync(adminB, Movements, $"orderId={wa.Order.Id}"));
        Assert.Equal(5m, await BalanceAsync(adminB, wb.Lot1, wb.A));
    }

    [Fact]
    public async Task Warehouse_write_order_read_permission_and_record_scope_are_required()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient noWrite = await LoginAsync(s.NoWrite);
        using HttpClient noOrders = await LoginAsync(s.NoOrders);
        using HttpClient own = await LoginAsync(s.Own);
        World w = await WorldAsync(s, admin);
        CreateOrderStockIssueRequest request = new(Guid.NewGuid(), [new(w.Line, w.Lot1, w.A, 1m)]);

        foreach (HttpClient client in new[] { noWrite, noOrders })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(PreviewUrl(w.Delivery.Id))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(IssueUrl(w.Delivery.Id), request)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"{Base}/stock-items/{w.Item}/sources")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await noWrite.GetAsync($"{Base}/{w.Order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await noOrders.GetAsync($"{Base}/{w.Order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync(PreviewUrl(w.Delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.PostAsJsonAsync(IssueUrl(w.Delivery.Id), request)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Base}/{w.Order.Id}")).StatusCode);

        // Depo hareketi okuma izni olmayan (sipariş gören) kullanıcıya canlı depo bilgisi dönmez.
        using HttpClient ops = await LoginAsync(s.Ops);
        Assert.Equal(HttpStatusCode.Forbidden, (await ops.GetAsync($"{Base}/{w.Order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ops.GetAsync(PreviewUrl(w.Delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ops.PostAsJsonAsync(IssueUrl(w.Delivery.Id), request)).StatusCode);
        Assert.Empty(await ListAsync(admin, Movements, $"orderId={w.Order.Id}"));
    }

    [Fact]
    public async Task Read_only_warehouse_blocks_issuing_read_only_orders_does_not_and_closed_modules_hide_the_bridge()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient keeper = await LoginAsync(s.Keeper);
        World w = await WorldAsync(s, admin);
        CreateOrderStockIssueRequest request = new(Guid.NewGuid(), [new(w.Line, w.Lot1, w.A, 1m)]);

        await factory.SetEntitlementEndAsync(s.Tenant.Id, "warehouse", DateTimeOffset.UtcNow.AddDays(-90));
        Assert.Equal(HttpStatusCode.OK, (await keeper.GetAsync(PreviewUrl(w.Delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id), request)).StatusCode);
        await factory.SetEntitlementEndAsync(s.Tenant.Id, "warehouse", null);

        await factory.SetEntitlementEndAsync(s.Tenant.Id, "orders", DateTimeOffset.UtcNow.AddDays(-90));
        Assert.Equal(HttpStatusCode.OK, (await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id), request)).StatusCode);

        await factory.SetModuleAsync(s.Tenant.Id, "orders", enabled: false);
        Assert.Equal(HttpStatusCode.NotFound, (await keeper.GetAsync(PreviewUrl(w.Delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await keeper.GetAsync($"{Base}/{w.Order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id), request with { IdempotencyKey = Guid.NewGuid() })).StatusCode);

        // Depo kapalıyken köprünün bütün uçları kapalıdır; sipariş teslimatı çalışmaya devam eder (K11).
        await factory.SetModuleAsync(s.Tenant.Id, "orders", enabled: true);
        await factory.SetEntitlementEndAsync(s.Tenant.Id, "orders", null);
        await factory.SetModuleAsync(s.Tenant.Id, "warehouse", enabled: false);
        Assert.Equal(HttpStatusCode.Forbidden, (await keeper.GetAsync(PreviewUrl(w.Delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await keeper.GetAsync($"{Base}/stock-items/{w.Item}/sources")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await keeper.GetAsync($"{Base}/{w.Order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id), request with { IdempotencyKey = Guid.NewGuid() })).StatusCode);
        using HttpClient ops = await LoginAsync(s.Ops);
        Assert.Equal("Planned", (await FulfillmentAsync(ops, w.Order.Id)).Deliveries.Single().Status);
    }

    [Fact]
    public async Task A_delivered_delivery_still_allows_issuing()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient ops = await LoginAsync(s.Ops);
        World w = await WorldAsync(s, admin);

        // Teslim edilmiş teslimattan çıkış serbesttir (K2).
        HttpResponseMessage delivered = await ops.PostAsJsonAsync($"/api/orders/deliveries/{w.Delivery.Id}/deliver",
            new DeliveryActionRequest(w.Delivery.Version, ReceiverName: "Ali Veli", ActualDate: DateOnly.FromDateTime(DateTime.UtcNow)));
        Assert.True(delivered.StatusCode == HttpStatusCode.OK, await delivered.Content.ReadAsStringAsync());
        OrderStockIssuePreviewDto preview = (await keeper.GetFromJsonAsync<OrderStockIssuePreviewDto>(PreviewUrl(w.Delivery.Id)))!;
        Assert.Equal((true, true), (preview.DeliveryOpen, preview.DeliveryDelivered));
        await IssueAsync(keeper, w.Delivery.Id, new OrderStockIssueLineRequest(w.Line, w.Lot1, w.A, 1m));
        Assert.Equal(4m, await BalanceAsync(admin, w.Lot1, w.A));
    }

    [Fact]
    public async Task A_cancelled_delivery_rejects_issuing()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient ops = await LoginAsync(s.Ops);
        World w = await WorldAsync(s, admin);

        HttpResponseMessage cancelled = await ops.PostAsJsonAsync($"/api/orders/deliveries/{w.Delivery.Id}/cancel",
            new DeliveryActionRequest(w.Delivery.Version, "Müşteri vazgeçti"));
        Assert.True(cancelled.StatusCode == HttpStatusCode.OK, await cancelled.Content.ReadAsStringAsync());
        Assert.False((await keeper.GetFromJsonAsync<OrderStockIssuePreviewDto>(PreviewUrl(w.Delivery.Id)))!.DeliveryOpen);
        Assert.Equal(HttpStatusCode.Conflict, (await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id),
            new CreateOrderStockIssueRequest(Guid.NewGuid(), [new(w.Line, w.Lot1, w.A, 1m)]))).StatusCode);
        Assert.Equal(5m, await BalanceAsync(admin, w.Lot1, w.A));
    }

    [Fact]
    public async Task An_inactive_stock_item_is_neither_listed_nor_issued()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        World w = await WorldAsync(s, admin);
        await SqlAsync(s.Tenant.Id, "UPDATE warehouse.StockItems SET IsActive = 0 WHERE Id = {0}", w.Item);

        Assert.Equal(HttpStatusCode.NotFound, (await keeper.GetAsync($"{Base}/stock-items/{w.Item}/sources")).StatusCode);
        Assert.Contains("lines[0].lotId", (await ValidationProblemAsync(await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id),
            new CreateOrderStockIssueRequest(Guid.NewGuid(), [new(w.Line, w.Lot1, w.A, 1m)])))).Errors.Keys);
        Assert.Equal(5m, await BalanceAsync(admin, w.Lot1, w.A));
    }

    [Fact]
    public async Task A_matched_line_rejects_another_items_lot_while_an_unmatched_line_accepts_any_active_item()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        World w = await WorldAsync(s, admin);

        // Kalemin ürününe bağlı etkin kart var: başka kartın partisi reddedilir (K4).
        Assert.Contains("lines[0].lotId", (await ValidationProblemAsync(await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id),
            new CreateOrderStockIssueRequest(Guid.NewGuid(), [new(w.Line, w.OtherLot, w.A, 1m)])))).Errors.Keys);
        Assert.Equal(3m, await BalanceAsync(admin, w.OtherLot, w.A));

        // Eşleşen kart kalmayınca herhangi bir etkin karttan çıkılır.
        await SqlAsync(s.Tenant.Id, "UPDATE warehouse.StockItems SET ProductId = NULL WHERE Id = {0}", w.Item);
        await IssueAsync(keeper, w.Delivery.Id, new OrderStockIssueLineRequest(w.Line, w.OtherLot, w.A, 1m));
        Assert.Equal(2m, await BalanceAsync(admin, w.OtherLot, w.A));
    }

    [Fact]
    public async Task A_bonded_lot_is_neither_listed_nor_issued()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient keeper = await LoginAsync(s.Keeper);
        World w = await WorldAsync(s, admin);
        Guid importer = (await PostAsync(admin, "/api/records/core.party", new JsonObject
        {
            ["name"] = "İthalatçı A.Ş.", ["taxNumber"] = Guid.NewGuid().ToString("N")[..10], ["relationshipRoles"] = new JsonArray("ithalatci-malik"),
        })).Id;
        RecordResponse declaration = await PostAsync(admin, "/api/records/warehouse.customs-declaration", new JsonObject
        {
            ["registrationNo"] = "25341300IM00000001", ["registrationDate"] = "2026-03-10", ["importerPartyId"] = importer.ToString(), ["customsOffice"] = "Mersin",
        });
        RecordResponse declarationLine = await PostAsync(admin, "/api/records/warehouse.customs-declaration-line", new JsonObject
        {
            ["declarationId"] = declaration.Id.ToString(), ["lineNo"] = 1, ["gtip"] = "0902.30.00", ["description"] = "Eşya", ["containerTypeKey"] = "Pallet",
            ["containerCount"] = 1, ["grossKg"] = 10, ["netKg"] = 9, ["originCountryKey"] = "CN", ["quantity"] = 10, ["unitKey"] = "Piece",
        });
        await SqlAsync(s.Tenant.Id, "UPDATE warehouse.Lots SET DeclarationLineId = {0} WHERE Id = {1}", declarationLine.Id, w.Lot1);

        OrderStockIssueSourcesDto sources = (await keeper.GetFromJsonAsync<OrderStockIssueSourcesDto>($"{Base}/stock-items/{w.Item}/sources"))!;
        Assert.Equal([w.Lot2], sources.Sources.Select(x => x.LotId));
        Assert.Contains("lines[0].lotId", (await ValidationProblemAsync(await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id),
            new CreateOrderStockIssueRequest(Guid.NewGuid(), [new(w.Line, w.Lot1, w.A, 1m)])))).Errors.Keys);
        Assert.Equal(5m, await BalanceAsync(admin, w.Lot1, w.A));
    }

    [Fact]
    public async Task An_owner_hidden_from_the_caller_is_listed_without_its_name()
    {
        Setup s = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient keeper = await LoginAsync(s.Keeper);
        World w = await WorldAsync(s, admin);
        HttpResponseMessage created = await admin.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Gizli Malik A.Ş."));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        CompanyDto hidden = (await created.Content.ReadFromJsonAsync<CompanyDto>())!;
        await SqlAsync(s.Tenant.Id, "UPDATE warehouse.Lots SET OwnerPartyId = {0} WHERE Id = {1}", hidden.PartyId!, w.Lot1);

        // Kapsam dışı firmayı gizleyen rol (ADR-0026 K8): CRM firmasını yalnız kendi kayıtlarında görür.
        ModulixUser limited = await factory.CreateUserAsync(s.Tenant);
        HttpResponseMessage role = await admin.PostAsJsonAsync("/api/roles", new SaveRoleRequest(
            "Sınırlı depocu", [MovementsRead, MovementsWrite, LotsRead, StockItemsRead, LocationsRead, OrdersRead, Crm.CompaniesRead],
            Scope: Modulix.Shared.Access.RecordScope.Own, HideOutOfScopeShared: true));
        Assert.True(role.IsSuccessStatusCode, await role.Content.ReadAsStringAsync());
        await AssignAsync(s.Tenant.Id, limited, (await role.Content.ReadFromJsonAsync<RoleDto>())!.Id);
        using HttpClient restricted = await LoginAsync(limited);

        string url = $"{Base}/stock-items/{w.Item}/sources";
        HttpResponseMessage response = await restricted.GetAsync(url);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.DoesNotContain("Gizli Malik", body, StringComparison.Ordinal);
        OrderStockIssueSourcesDto sources = (await response.Content.ReadFromJsonAsync<OrderStockIssueSourcesDto>())!;
        Assert.Null(sources.Sources.Single(x => x.LotId == w.Lot1).OwnerName);
        Assert.Equal("Malik Ltd.", sources.Sources.Single(x => x.LotId == w.Lot2).OwnerName);

        // Görebilen kullanıcıya ad döner.
        OrderStockIssueSourcesDto visible = (await keeper.GetFromJsonAsync<OrderStockIssueSourcesDto>(url))!;
        Assert.Equal("Gizli Malik A.Ş.", visible.Sources.Single(x => x.LotId == w.Lot1).OwnerName);
    }

    [Fact]
    public async Task Every_issued_movement_is_written_to_the_audit_log()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        World w = await WorldAsync(s, admin);

        OrderStockIssueResultDto result = await IssueAsync(keeper, w.Delivery.Id,
            new(w.Line, w.Lot1, w.A, 1m), new(w.Line, w.Lot2, w.B, 1m));

        Assert.Equal(2, result.MovementIds.Count);
        foreach (Guid id in result.MovementIds)
        {
            AuditPageResponse history = (await admin.GetFromJsonAsync<AuditPageResponse>($"{Movements}/{id}/history"))!;
            AuditEntryDto entry = Assert.Single(history.Items);
            Assert.Equal(("warehouse.stock-movement", id, s.Keeper.Id), (entry.EntityKey, entry.RecordId, entry.UserId));
        }
    }

    [Fact]
    public async Task The_template_warehouse_manager_issues_but_cannot_change_the_order_or_see_amounts()
    {
        Setup s = await SetUpAsync();
        using HttpClient keeper = await LoginAsync(s.Keeper);
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient approver = await LoginAsync(s.Approver);
        World w = await WorldAsync(s, admin);
        string[] amounts = ["7431.29", "5827.61", "14862.58", "20690.19", "24828.2", "1165.52"];
        string lines = $"/api/orders/order-lines?orderId={w.Order.Id}";
        // Denetimin boşa geçmediği: tutar izni olan aynı kalemlerde birim fiyatı görür.
        Assert.Contains(amounts[0], await approver.GetStringAsync(lines), StringComparison.Ordinal);

        HttpResponseMessage issued = await keeper.PostAsJsonAsync(IssueUrl(w.Delivery.Id),
            new CreateOrderStockIssueRequest(Guid.NewGuid(), [new(w.Line, w.Lot1, w.A, 1m)]));
        string result = await issued.Content.ReadAsStringAsync();
        Assert.True(issued.StatusCode == HttpStatusCode.OK, result);

        List<string> bridge = [result];
        foreach (string url in new[] { PreviewUrl(w.Delivery.Id), $"{Base}/stock-items/{w.Item}/sources", $"{Base}/{w.Order.Id}", $"{Movements}?orderId={w.Order.Id}" })
        {
            bridge.Add(await keeper.GetStringAsync(url));
        }

        foreach (string json in bridge)
        {
            foreach (string word in new[] { "price", "total", "gross", "discount", "amount", "tax" })
            {
                // "totalCount" sayfa bilgisidir, tutar değil.
                Assert.DoesNotContain(word, json.Replace("totalCount", string.Empty), StringComparison.OrdinalIgnoreCase);
            }
        }

        foreach (string url in new[] { $"/api/orders/orders/{w.Order.Id}", lines, $"/api/orders/orders/{w.Order.Id}/fulfillment" })
        {
            bridge.Add(await keeper.GetStringAsync(url));
        }

        foreach (string json in bridge)
        {
            foreach (string amount in amounts)
            {
                Assert.DoesNotContain(amount, json, StringComparison.Ordinal);
            }
        }

        // Sipariş yazma eylemleri kapalıdır.
        DeliveryActionRequest action = new(w.Delivery.Version, Reason: "Deneme", ReceiverName: "Ali", ActualDate: DateOnly.FromDateTime(DateTime.UtcNow), PlannedDate: Tomorrow.AddDays(9));
        foreach (string name in new[] { "deliver", "fail", "cancel", "reschedule" })
        {
            Assert.Equal((name, HttpStatusCode.Forbidden), (name, (await keeper.PostAsJsonAsync($"/api/orders/deliveries/{w.Delivery.Id}/{name}", action)).StatusCode));
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await keeper.PostAsJsonAsync($"/api/orders/orders/{w.Order.Id}/deliveries",
            new PlanDeliveryRequest(Tomorrow.AddDays(6), [new QuantityDto(w.Line, 1m)]))).StatusCode);
        foreach (string name in new[] { "cancel", "approve", "submit-for-approval" })
        {
            Assert.Equal((name, HttpStatusCode.Forbidden), (name, (await keeper.PostAsJsonAsync($"/api/orders/orders/{w.Order.Id}/{name}",
                new OrderTransitionRequest(w.Order.Version, "Deneme"))).StatusCode));
        }

        FulfillmentDto fulfillment = await FulfillmentAsync(admin, w.Order.Id);
        Assert.Equal("Planned", fulfillment.Deliveries.Single().Status);
    }

    // ---- Yardımcılar ----

    private static string PreviewUrl(Guid delivery) => $"{Base}/deliveries/{delivery}/preview";

    private static string IssueUrl(Guid delivery) => $"{Base}/deliveries/{delivery}";

    private static DateOnly Tomorrow => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);

    private static string? Text(RecordResponse record, string field) => record.Values[field]?.GetValue<string>();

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

    private static async Task<IReadOnlyList<RecordResponse>> ListAsync(HttpClient client, string url, string query)
    {
        HttpResponseMessage response = await client.GetAsync($"{url}?pageSize=100&{query}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordPageResponse>())!.Items;
    }

    private static async Task<decimal> BalanceAsync(HttpClient client, Guid lot, Guid location)
    {
        IReadOnlyList<RecordResponse> rows = await ListAsync(client, Balances, $"lotId={lot}&locationId={location}");
        return rows.Count == 0 ? 0m : rows.Single().Values["quantity"]!.GetValue<decimal>();
    }

    private static async Task<FulfillmentDto> FulfillmentAsync(HttpClient client, Guid orderId) =>
        (await client.GetFromJsonAsync<FulfillmentDto>($"/api/orders/orders/{orderId}/fulfillment"))!;

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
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

    private async Task AssignAsync(Guid tenantId, ModulixUser user, Guid roleId)
    {
        Guid membershipId = await factory.GetMembershipIdAsync(user.Id, tenantId);
        using var scope = factory.OpenScope(tenantId);
        var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
        Assert.True(await roles.SetMembershipRolesAsync(membershipId, [roleId], CancellationToken.None));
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
