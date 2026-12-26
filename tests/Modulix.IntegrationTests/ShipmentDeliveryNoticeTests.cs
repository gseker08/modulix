using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Events;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Logistics;
using Modulix.Shared.Orders;
using Modulix.Shared.Records;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using static Modulix.Modules.Orders.OrdersModule.Permissions;
using Crm = Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Sevkiyat teslim bildirimi (<c>orders.shipment-notice</c>): sipariş kaynaklı sevkiyatın sonucu sipariş tarihçesine bir kez bildirim olarak düşer,
/// teslimatın durumu ve miktarı hiç değişmez (her zaman insan onaylar). Tam, kısmi, hasarlı, eksik ve başarısız sonuç, tekrar teslim, elle teslimle
/// sıra ve eşzamanlılık, iptal edilen teslimat, kapalı ve salt okunur modül, tenant yalıtımı ve yetki.
/// Olay işleyicisini doğrudan çalıştırdığı için olay testleri koleksiyonunda, sırayla koşar (paralel sınıfların olaylarıyla kilitlenmesin).
/// </summary>
[Collection(EventTestCollection.Name)]
public class ShipmentDeliveryNoticeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Requests = "/api/records/logistics.transport-request";

    [Fact]
    public async Task A_full_delivery_only_leaves_a_notice_and_a_person_confirms_it_with_the_suggested_values()
    {
        Setup s = await SetUpAsync();
        using HttpClient ops = await LoginAsync(s.Ops);
        Shipped shipped = await InTransitAsync(s);
        await DeliverShipmentAsync(s, shipped, "delivered", "Ali Yılmaz");
        await DrainAsync(s.Tenant.Id);

        DeliveryViewDto delivery = await DeliveryOfAsync(ops, shipped);
        Assert.Equal(("Planned", (DateOnly?)null, (string?)null), (delivery.Status, delivery.ActualDate, delivery.ReceiverName));
        Assert.Equal(0m, delivery.Lines.Single().Delivered);
        ShipmentNoticeDto notice = delivery.ShipmentNotice!;
        Assert.Equal(("delivered", "Ali Yılmaz", delivery.Number, false, false), (notice.Outcome, notice.ReceivedBy, notice.DeliveryNumber, notice.Damaged, notice.Shortage));
        OrderHistoryDto row = Assert.Single(await NoticesAsync(ops, shipped.Order.Id));
        Assert.Null(row.Reason);
        Assert.Equal(notice, row.ShipmentNotice);
        Assert.Equal(Guid.Empty, row.ActorId);

        // En az bir kez teslim: aynı olayın tekrarı ikinci satır yazmaz.
        await ReplayAsync(s.Tenant.Id);
        Assert.Single(await NoticesAsync(ops, shipped.Order.Id));

        // İnsan onayı: öneri değerleriyle teslimat kaydedilir; ürün kalemi tamamlanır, sipariş kendiliğinden kapanmaz.
        DeliveryViewDto delivered = await OkAsync(await ConfirmAsync(ops, await DeliveryOfAsync(ops, shipped), notice.ReceivedBy!, DateOnly.FromDateTime(notice.ReceivedAt.UtcDateTime)));
        Assert.Equal(("Delivered", 2m), (delivered.Status, delivered.Lines.Single().Delivered));
        Assert.Equal(0m, (await FulfillmentAsync(ops, shipped.Order.Id)).Products.Single().Remaining);
        Assert.Equal("Approved", (await ops.GetFromJsonAsync<OrderDto>($"/api/orders/orders/{shipped.Order.Id}"))!.Status);
    }

    [Theory]
    [InlineData("partial", false, true)]
    [InlineData("delivered", true, false)]
    [InlineData("delivered", false, true)]
    [InlineData("failed", false, false)]
    public async Task Problem_outcomes_leave_one_notice_and_the_delivery_stays_planned(string outcome, bool damaged, bool shortage)
    {
        Setup s = await SetUpAsync();
        using HttpClient ops = await LoginAsync(s.Ops);
        Shipped shipped = await InTransitAsync(s);
        await DeliverShipmentAsync(s, shipped, outcome, outcome == "failed" ? null : "Depo şefi", damaged, shortage, outcome == "failed" ? "Alıcı yerinde yoktu" : null,
            outcome == "partial" ? "1 koli eksik" : null);
        await DrainAsync(s.Tenant.Id);

        DeliveryViewDto delivery = await DeliveryOfAsync(ops, shipped);
        Assert.Equal("Planned", delivery.Status);
        Assert.Equal(0m, delivery.Lines.Single().Delivered);
        ShipmentNoticeDto notice = Assert.Single(await NoticesAsync(ops, shipped.Order.Id)).ShipmentNotice!;
        Assert.Equal((outcome, damaged, shortage), (notice.Outcome, notice.Damaged, notice.Shortage));
        Assert.Equal(outcome == "failed" ? "Alıcı yerinde yoktu" : null, notice.FailureReason);

        Assert.Equal("Delivered", (await OkAsync(await ConfirmAsync(ops, delivery, "Depo şefi", null))).Status);
    }

    [Fact]
    public async Task A_manual_or_cancelled_delivery_is_never_changed_by_the_event()
    {
        Setup s = await SetUpAsync();
        using HttpClient ops = await LoginAsync(s.Ops);

        Shipped manual = await InTransitAsync(s);
        await DeliverShipmentAsync(s, manual, "delivered", "Sevkiyattaki kişi");
        await OkAsync(await ConfirmAsync(ops, await DeliveryOfAsync(ops, manual), "Elle girilen", null));
        await DrainAsync(s.Tenant.Id);
        DeliveryViewDto kept = await DeliveryOfAsync(ops, manual);
        Assert.Equal(("Delivered", "Elle girilen", 2m), (kept.Status, kept.ReceiverName, kept.Lines.Single().Delivered));
        Assert.Single(await NoticesAsync(ops, manual.Order.Id));

        Shipped cancelled = await InTransitAsync(s);
        await DeliverShipmentAsync(s, cancelled, "delivered", "Ali");
        DeliveryViewDto planned = await DeliveryOfAsync(ops, cancelled);
        await OkAsync(await ops.PostAsJsonAsync($"/api/orders/deliveries/{planned.Id}/cancel", new DeliveryActionRequest(planned.Version, "Müşteri vazgeçti")));
        await DrainAsync(s.Tenant.Id);
        DeliveryViewDto after = await DeliveryOfAsync(ops, cancelled);
        Assert.Equal(("Cancelled", 0m), (after.Status, after.Lines.Single().Delivered));
        Assert.Single(await NoticesAsync(ops, cancelled.Order.Id));
        await AssertDeliveriesSucceededAsync(s.Tenant.Id);
    }

    [Theory]
    [InlineData("fail")]
    [InlineData("reschedule")]
    public async Task A_failed_or_rescheduled_delivery_is_not_changed_and_the_notice_is_not_moved_to_a_new_delivery(string action)
    {
        Setup s = await SetUpAsync();
        using HttpClient ops = await LoginAsync(s.Ops);
        Shipped shipped = await InTransitAsync(s);
        await DeliverShipmentAsync(s, shipped, "delivered", "Ali");
        DeliveryViewDto planned = await DeliveryOfAsync(ops, shipped);
        await OkAsync(await ops.PostAsJsonAsync($"/api/orders/deliveries/{planned.Id}/fail", new DeliveryActionRequest(planned.Version, "Araç arızası")));
        if (action == "reschedule")
        {
            // Yalnız başarısız teslimat yeniden planlanır: yeni bir teslimat doğar.
            DeliveryViewDto failed = await DeliveryOfAsync(ops, shipped);
            HttpResponseMessage rescheduled = await ops.PostAsJsonAsync($"/api/orders/deliveries/{planned.Id}/reschedule",
                new DeliveryActionRequest(failed.Version, "Yeni tarih", PlannedDate: Tomorrow.AddDays(9)));
            Assert.True(rescheduled.IsSuccessStatusCode, await rescheduled.Content.ReadAsStringAsync());
            Assert.Equal(2, (await FulfillmentAsync(ops, shipped.Order.Id)).Deliveries.Count);
        }

        List<DeliveryViewDto> before = [.. (await FulfillmentAsync(ops, shipped.Order.Id)).Deliveries];
        Assert.NotEqual("Planned", before.Single(d => d.Id == shipped.DeliveryId).Status);

        await DrainAsync(s.Tenant.Id);

        List<DeliveryViewDto> after = [.. (await FulfillmentAsync(ops, shipped.Order.Id)).Deliveries];
        Assert.Equal(before.Select(State).Order(), after.Select(State).Order());
        Assert.All(after.Where(d => d.Id != shipped.DeliveryId), d => Assert.Null(d.ShipmentNotice));
        Assert.Equal(shipped.DeliveryId, Assert.Single(await NoticesAsync(ops, shipped.Order.Id)).ShipmentNotice!.DeliveryId);
        await AssertDeliveriesSucceededAsync(s.Tenant.Id);
    }

    [Theory]
    [InlineData("cancel")]
    [InlineData("force-close")]
    public async Task A_cancelled_or_closed_order_keeps_its_state_and_gets_only_one_notice(string action)
    {
        Setup s = await SetUpAsync();
        using HttpClient ops = await LoginAsync(s.Ops);
        using HttpClient closer = await LoginAsync(action == "cancel" ? s.Approver : s.Admin);
        Shipped shipped = await InTransitAsync(s);
        await DeliverShipmentAsync(s, shipped, "delivered", "Ali");
        await TransitionAsync(closer, shipped.Order.Id, action, "Müşteri vazgeçti");
        string status = (await closer.GetFromJsonAsync<OrderDto>($"/api/orders/orders/{shipped.Order.Id}"))!.Status;
        Assert.Equal(action == "cancel" ? "Cancelled" : "Closed", status);
        DeliveryViewDto before = await DeliveryOfAsync(ops, shipped);

        await DrainAsync(s.Tenant.Id);
        await ReplayAsync(s.Tenant.Id);

        Assert.Equal(State(before), State(await DeliveryOfAsync(ops, shipped)));
        Assert.Equal(status, (await closer.GetFromJsonAsync<OrderDto>($"/api/orders/orders/{shipped.Order.Id}"))!.Status);
        Assert.Single(await NoticesAsync(ops, shipped.Order.Id));
        await AssertDeliveriesSucceededAsync(s.Tenant.Id);
    }

    [Fact]
    public async Task A_delivery_that_does_not_belong_to_the_named_order_writes_nothing()
    {
        Setup s = await SetUpAsync();
        using HttpClient ops = await LoginAsync(s.Ops);
        Shipped shipped = await InTransitAsync(s);
        (OrderDto otherOrder, DeliveryViewDto otherDelivery) = await PlannedDeliveryAsync(s);
        // Aynı tenant: talep ilk siparişi, ama diğer siparişin teslimatını gösteriyor.
        await SqlAsync(s.Tenant.Id, "UPDATE logistics.TransportRequests SET ExternalRef = {0} WHERE Id = {1}",
            $"{shipped.Order.Id:N}/{otherDelivery.Id:N}/{Guid.NewGuid():N}", shipped.RequestId);
        DeliveryViewDto mine = await DeliveryOfAsync(ops, shipped);

        await DeliverShipmentAsync(s, shipped, "delivered", "Ali");
        await DrainAsync(s.Tenant.Id);

        await AssertDeliveriesSucceededAsync(s.Tenant.Id);
        Assert.Empty(await NoticesAsync(ops, shipped.Order.Id));
        Assert.Empty(await NoticesAsync(ops, otherOrder.Id));
        DeliveryViewDto mineAfter = await DeliveryOfAsync(ops, shipped);
        DeliveryViewDto otherAfter = (await FulfillmentAsync(ops, otherOrder.Id)).Deliveries.Single();
        Assert.Equal((mine.Version, State(mine)), (mineAfter.Version, State(mineAfter)));
        Assert.Equal((otherDelivery.Version, State(otherDelivery)), (otherAfter.Version, State(otherAfter)));
    }

    [Fact]
    public async Task A_manual_delivery_racing_the_event_produces_one_delivery_and_one_notice()
    {
        Setup s = await SetUpAsync();
        using HttpClient ops = await LoginAsync(s.Ops);
        Shipped shipped = await InTransitAsync(s);
        await DeliverShipmentAsync(s, shipped, "delivered", "Ali");
        DeliveryViewDto planned = await DeliveryOfAsync(ops, shipped);

        Task<HttpResponseMessage> manual = ConfirmAsync(ops, planned, "Elle", null);
        await Task.WhenAll(manual, DrainAsync(s.Tenant.Id));
        // Bildirim önce yazıldıysa teslimatın sürümü artmıştır: elle kayıt 409 alır ve güncel sürümle yinelenir.
        if ((await manual).StatusCode == HttpStatusCode.Conflict)
        {
            await OkAsync(await ConfirmAsync(ops, await DeliveryOfAsync(ops, shipped), "Elle", null));
        }

        // Teslim yazımı çakışırsa abone yeniden dener.
        await RetryNowAsync(s.Tenant.Id);
        await DrainAsync(s.Tenant.Id);
        DeliveryViewDto delivery = await DeliveryOfAsync(ops, shipped);
        Assert.Equal(("Delivered", "Elle", 2m), (delivery.Status, delivery.ReceiverName, delivery.Lines.Single().Delivered));
        Assert.Single(await NoticesAsync(ops, shipped.Order.Id));
    }

    [Fact]
    public async Task Closed_or_read_only_orders_receive_nothing_and_logistics_being_off_does_not_hide_the_stored_notice()
    {
        Setup s = await SetUpAsync();
        using HttpClient ops = await LoginAsync(s.Ops);

        Shipped readOnly = await InTransitAsync(s);
        await DeliverShipmentAsync(s, readOnly, "delivered", "Ali");
        await factory.SetEntitlementEndAsync(s.Tenant.Id, "orders", DateTimeOffset.UtcNow.AddDays(-90));
        await DrainAsync(s.Tenant.Id);
        await factory.SetEntitlementEndAsync(s.Tenant.Id, "orders", null);
        Assert.Empty(await NoticesAsync(ops, readOnly.Order.Id));

        Shipped closed = await InTransitAsync(s);
        await DeliverShipmentAsync(s, closed, "delivered", "Ali");
        await factory.SetModuleAsync(s.Tenant.Id, "orders", enabled: false);
        await DrainAsync(s.Tenant.Id);
        await factory.SetModuleAsync(s.Tenant.Id, "orders", enabled: true);
        Assert.Empty(await NoticesAsync(ops, closed.Order.Id));

        Shipped open = await InTransitAsync(s);
        await DeliverShipmentAsync(s, open, "delivered", "Ali");
        await DrainAsync(s.Tenant.Id);
        await factory.SetModuleAsync(s.Tenant.Id, "logistics", enabled: false);
        Assert.NotNull((await DeliveryOfAsync(ops, open)).ShipmentNotice);
    }

    [Fact]
    public async Task An_event_naming_another_tenants_delivery_changes_neither_tenant()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient opsA = await LoginAsync(a.Ops);
        using HttpClient opsB = await LoginAsync(b.Ops);
        Shipped inA = await InTransitAsync(a);
        (OrderDto orderB, DeliveryViewDto deliveryB) = await PlannedDeliveryAsync(b);
        // Kötü niyetli ya da bozuk kaynak: A'nın talebi B'nin siparişini ve teslimatını gösteriyor.
        await SqlAsync(a.Tenant.Id, "UPDATE logistics.TransportRequests SET ExternalRef = {0} WHERE Id = {1}", $"{orderB.Id:N}/{deliveryB.Id:N}/{Guid.NewGuid():N}", inA.RequestId);

        await DeliverShipmentAsync(a, inA, "delivered", "Ali");
        await DrainAsync(a.Tenant.Id);

        await AssertDeliveriesSucceededAsync(a.Tenant.Id);
        Assert.Empty(await NoticesAsync(opsA, inA.Order.Id));
        Assert.Empty(await NoticesAsync(opsB, orderB.Id));
        Assert.Equal(deliveryB.Version, (await FulfillmentAsync(opsB, orderB.Id)).Deliveries.Single().Version);
        Assert.Equal(HttpStatusCode.NotFound, (await opsB.GetAsync($"/api/orders/orders/{inA.Order.Id}/history")).StatusCode);
    }

    [Fact]
    public async Task The_notice_follows_order_visibility_and_confirming_needs_the_fulfillment_permission()
    {
        Setup s = await SetUpAsync();
        using HttpClient ops = await LoginAsync(s.Ops);
        using HttpClient reader = await LoginAsync(s.NoWrite);
        using HttpClient noOrders = await LoginAsync(s.NoOrders);
        using HttpClient own = await LoginAsync(s.Own);
        Shipped shipped = await InTransitAsync(s);
        await DeliverShipmentAsync(s, shipped, "delivered", "Ali");
        await DrainAsync(s.Tenant.Id);

        Assert.Single(await NoticesAsync(reader, shipped.Order.Id));
        Assert.Equal(HttpStatusCode.Forbidden, (await ConfirmAsync(reader, await DeliveryOfAsync(ops, shipped), "Ali", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noOrders.GetAsync($"/api/orders/orders/{shipped.Order.Id}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"/api/orders/orders/{shipped.Order.Id}/history")).StatusCode);
    }

    // --- yardımcılar ---

    /// <summary>Teslimatın olayla değişmemesi gereken alanları (sürüm dışında).</summary>
    private static (Guid, string, DateOnly, DateOnly?, string?, decimal) State(DeliveryViewDto d) =>
        (d.Id, d.Status, d.PlannedDate, d.ActualDate, d.ReceiverName, d.Lines.Sum(l => l.Delivered));

    private static async Task TransitionAsync(HttpClient client, Guid orderId, string action, string reason)
    {
        OrderDto current = (await client.GetFromJsonAsync<OrderDto>($"/api/orders/orders/{orderId}"))!;
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/orders/orders/{orderId}/{action}", new OrderTransitionRequest(current.Version, reason));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {await response.Content.ReadAsStringAsync()}");
    }

    private sealed record Shipped(OrderDto Order, Guid DeliveryId, Guid RequestId, Guid ShipmentId);

    private sealed record Setup(
        Tenant Tenant, ModulixUser Admin, ModulixUser Sales, ModulixUser Approver, ModulixUser Ops, ModulixUser Planner, ModulixUser NoWrite,
        ModulixUser NoOrders, ModulixUser Own, Guid CompanyId);

    /// <summary>Siparişin teslimatından açılan talep onaylanır, sevkiyat sefere eklenip yola çıkarılır.</summary>
    private async Task<Shipped> InTransitAsync(Setup s)
    {
        using HttpClient planner = await LoginAsync(s.Planner);
        (OrderDto order, DeliveryViewDto delivery) = await PlannedDeliveryAsync(s);
        HttpResponseMessage created = await planner.PostAsJsonAsync($"/api/logistics/requests/from-order/deliveries/{delivery.Id}",
            new CreateTransportRequestFromOrderRequest("Ftl", PickupCity: "Ankara", DeliveryCity: "İzmir", PickupDate: Tomorrow, DeliveryBy: Tomorrow.AddDays(2)));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        RecordResponse request = (await created.Content.ReadFromJsonAsync<RecordResponse>())!;
        RecordResponse approved = await ActAsync(planner, "requests", request, "approve");
        Guid shipmentId = Guid.Parse(approved.Values["shipmentId"]!.GetValue<string>());
        HttpResponseMessage trip = await planner.PostAsJsonAsync("/api/records/logistics.trip",
            new RecordWriteRequest(new JsonObject { ["plannedStart"] = Tomorrow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) }));
        Assert.True(trip.StatusCode == HttpStatusCode.Created, await trip.Content.ReadAsStringAsync());
        Guid tripId = (await trip.Content.ReadFromJsonAsync<RecordResponse>())!.Id;
        HttpResponseMessage assigned = await planner.PostAsJsonAsync($"/api/logistics/trips/{tripId}/shipments", new AssignShipmentRequest(shipmentId));
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        RecordResponse shipment = (await assigned.Content.ReadFromJsonAsync<RecordResponse>())!;
        await ActAsync(planner, "shipments", await ActAsync(planner, "shipments", shipment, "startLoading"), "depart");
        return new Shipped(order, delivery.Id, request.Id, shipmentId);
    }

    private async Task DeliverShipmentAsync(
        Setup s, Shipped shipped, string outcome, string? receivedBy, bool damaged = false, bool shortage = false, string? failureReason = null, string? notes = null)
    {
        using HttpClient planner = await LoginAsync(s.Planner);
        RecordResponse shipment = (await planner.GetFromJsonAsync<RecordResponse>($"/api/records/logistics.shipment/{shipped.ShipmentId}"))!;
        HttpResponseMessage response = await planner.PostAsJsonAsync($"/api/logistics/shipments/{shipped.ShipmentId}/delivery",
            new RecordDeliveryRequest(shipment.Version, outcome, receivedBy, damaged, shortage, failureReason, notes));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, DeliveryViewDto delivery, string receiver, DateOnly? actualDate) =>
        client.PostAsJsonAsync($"/api/orders/deliveries/{delivery.Id}/deliver", new DeliveryActionRequest(delivery.Version, ReceiverName: receiver, ActualDate: actualDate));

    private static async Task<DeliveryViewDto> DeliveryOfAsync(HttpClient client, Shipped shipped) =>
        (await FulfillmentAsync(client, shipped.Order.Id)).Deliveries.Single(d => d.Id == shipped.DeliveryId);

    private static async Task<List<OrderHistoryDto>> NoticesAsync(HttpClient client, Guid orderId) =>
        [.. (await client.GetFromJsonAsync<List<OrderHistoryDto>>($"/api/orders/orders/{orderId}/history"))!.Where(h => h.Kind == "ShipmentNotice")];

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

    private async Task RetryNowAsync(Guid tenantId)
    {
        using var scope = factory.OpenScope(tenantId);
        await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database.ExecuteSqlRawAsync(
            "UPDATE platform.EventDeliveries SET NextAttemptAt = SYSUTCDATETIME() WHERE TenantId = {0} AND CompletedAt IS NULL", tenantId);
    }

    private async Task AssertDeliveriesSucceededAsync(Guid tenantId)
    {
        using var scope = factory.OpenScope(tenantId);
        List<EventDelivery> deliveries = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().EventDeliveries.AsNoTracking()
            .Where(d => d.TenantId == tenantId && d.Subscription == "orders.shipment-notice").ToListAsync();
        Assert.NotEmpty(deliveries);
        Assert.All(deliveries, d => Assert.Equal(EventDeliveryStatus.Succeeded, d.Status));
    }

    private static DateOnly Tomorrow => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);

    private static async Task<RecordResponse> ActAsync(HttpClient client, string kind, RecordResponse record, string action, string? reason = null)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/logistics/{kind}/{record.Id}/actions", new RunLogisticsActionRequest(action, record.Version, reason));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<FulfillmentDto> FulfillmentAsync(HttpClient client, Guid orderId) =>
        (await client.GetFromJsonAsync<FulfillmentDto>($"/api/orders/orders/{orderId}/fulfillment"))!;

    private static async Task<DeliveryViewDto> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<DeliveryViewDto>())!;
    }

    /// <summary>Onaylı ve devri kabul edilmiş sipariş ile 2 adet ürün için planlı teslimat.</summary>
    private async Task<(OrderDto Order, DeliveryViewDto Delivery)> PlannedDeliveryAsync(Setup s)
    {
        using HttpClient sales = await LoginAsync(s.Sales);
        using HttpClient ops = await LoginAsync(s.Ops);
        OrderDto order = await AcceptedOrderAsync(s, sales, ops);
        ProductLineDto line = (await FulfillmentAsync(ops, order.Id)).Products.Single();
        HttpResponseMessage response = await ops.PostAsJsonAsync($"/api/orders/orders/{order.Id}/deliveries",
            new PlanDeliveryRequest(Tomorrow.AddDays(5), [new QuantityDto(line.LineId, 2m)]));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (order, (await response.Content.ReadFromJsonAsync<DeliveryViewDto>())!);
    }

    private async Task<Setup> SetUpAsync()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "orders", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        ModulixUser admin = await factory.CreateUserAsync(tenant);
        ModulixUser sales = await factory.CreateUserAsync(tenant);
        ModulixUser approver = await factory.CreateUserAsync(tenant);
        ModulixUser ops = await factory.CreateUserAsync(tenant);
        ModulixUser planner = await factory.CreateUserAsync(tenant);
        ModulixUser noWrite = await factory.CreateUserAsync(tenant);
        ModulixUser noOrders = await factory.CreateUserAsync(tenant);
        ModulixUser own = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);

        string[] quoteWork = [Crm.CompaniesRead, Crm.QuotesRead, Crm.QuotesWrite, Crm.QuotesPresent, Crm.QuotesRecordDecision, Crm.QuotesManualPrice];
        string[] activityWork = [Crm.ActivitiesRead, Crm.ActivitiesWrite, Crm.ActivitiesAssign];
        await factory.CreateRoleAsync(tenant.Id, [OrdersRead, OrdersCreate, OrdersWrite, FinancialsRead, HandoversWrite, HandoversSend, .. quoteWork, .. activityWork], Scope.All, sales);
        await factory.CreateRoleAsync(tenant.Id, [OrdersRead, FinancialsRead, OrdersApprove, OrdersCancel], Scope.All, approver);
        await factory.CreateRoleAsync(tenant.Id, [OrdersRead, HandoversAccept, JobsAssign, JobsManage, FulfillmentRecord, .. activityWork], Scope.All, ops);
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, RequestsWrite, RequestsApprove, ShipmentsRead, ShipmentsWrite, TripsRead, TripsWrite, OrdersRead], Scope.All, planner);
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, OrdersRead], Scope.All, noWrite);
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, RequestsWrite], Scope.All, noOrders);
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, RequestsWrite, OrdersRead], Scope.Own, own);
        using HttpClient client = await LoginAsync(admin);
        HttpResponseMessage company = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        Assert.Equal(HttpStatusCode.Created, company.StatusCode);
        Guid companyId = (await company.Content.ReadFromJsonAsync<CompanyDto>())!.Id;
        return new Setup(tenant, admin, sales, approver, ops, planner, noWrite, noOrders, own, companyId);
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

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
