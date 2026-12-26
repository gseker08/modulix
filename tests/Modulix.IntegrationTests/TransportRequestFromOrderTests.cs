using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Access;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Logistics;
using Modulix.Shared.Orders;
using Modulix.Shared.Records;
using Modulix.Shared.Reporting;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using static Modulix.Modules.Orders.OrdersModule.Permissions;
using Crm = Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0038 (siparişten taşıma talebi): onaylı siparişin planlı teslimatından "Yeni" talep açılır; teslimatta tek etkin talep (eşzamanlı istek
/// dahil), red/iptal/sevkiyat iptali sonrası yeniden açma, durum ve alan doğrulaması, tenant ve şirket, yetki ve kapsam, modül kapalı ya da salt
/// okunur, hiçbir yanıtta tutar yok.
/// </summary>
public class TransportRequestFromOrderTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Requests = "/api/records/logistics.transport-request";

    [Fact]
    public async Task A_planned_delivery_opens_a_new_request_with_prefilled_fields_audit_event_and_without_any_amount()
    {
        Setup s = await SetUpAsync();
        using HttpClient planner = await LoginAsync(s.Planner);
        using HttpClient admin = await LoginAsync(s.Admin);
        (OrderDto order, DeliveryViewDto delivery) = await PlannedDeliveryAsync(s);

        HttpResponseMessage previewResponse = await planner.GetAsync(PreviewUrl(delivery.Id));
        string previewJson = await previewResponse.Content.ReadAsStringAsync();
        Assert.True(previewResponse.StatusCode == HttpStatusCode.OK, previewJson);
        AssertNoAmount(previewJson);
        TransportRequestFromOrderPreviewDto preview = (await previewResponse.Content.ReadFromJsonAsync<TransportRequestFromOrderPreviewDto>())!;
        Assert.Equal((order.Id, delivery.Number, true, true, false), (preview.OrderId, preview.DeliveryNumber, preview.OrderApproved, preview.DeliveryPlanned, preview.HasActiveRequest));
        Assert.NotNull(preview.CustomerPartyId);
        Assert.Equal(delivery.PlannedDate, preview.PlannedDate);
        Assert.Contains(preview.OrderNumber, preview.CargoDescription);
        Assert.Contains("Sunucu 2", preview.CargoDescription);
        Assert.Empty(preview.ExistingRequests);

        HttpResponseMessage created = await planner.PostAsJsonAsync(CreateUrl(delivery.Id), Full());
        string createdJson = await created.Content.ReadAsStringAsync();
        Assert.True(created.StatusCode == HttpStatusCode.Created, createdJson);
        AssertNoAmount(createdJson);
        RecordResponse request = (await created.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal(("new", "order", preview.CustomerPartyId.ToString(), "Ankara", "İzmir"),
            (Text(request, "status"), Text(request, "source"), Text(request, "customerPartyId"), Text(request, "pickupCity"), Text(request, "deliveryCity")));
        Assert.StartsWith($"{order.Id:N}/{delivery.Id:N}/", Text(request, "externalRef"));
        Assert.Equal(preview.CargoDescription, Text(request, "cargoDescription"));
        Assert.Equal($"Sipariş {preview.OrderNumber}, teslimat {delivery.Number}", Text(request, "notes"));

        AuditPageResponse history = (await admin.GetFromJsonAsync<AuditPageResponse>($"{Requests}/{request.Id}/history"))!;
        Assert.NotEmpty(history.Items);
        Assert.True(await factory.ScalarAsync<int>(s.Tenant.Id,
            "SELECT COUNT(*) FROM platform.OutboxMessages WHERE TenantId = @t AND RecordId = @r", ("@t", s.Tenant.Id), ("@r", request.Id)) >= 1);

        HttpResponseMessage listResponse = await planner.GetAsync(ListUrl(order.Id));
        string listJson = await listResponse.Content.ReadAsStringAsync();
        AssertNoAmount(listJson);
        OrderTransportRequestDto listed = Assert.Single((await listResponse.Content.ReadFromJsonAsync<List<OrderTransportRequestDto>>())!);
        Assert.Equal((request.Id, delivery.Id, "new", true), (listed.Id, listed.DeliveryId, listed.Status, listed.IsActive));

        // Sipariş ve teslimat durumu değişmez.
        Assert.Equal("Planned", (await FulfillmentAsync(admin, order.Id)).Deliveries.Single().Status);
    }

    [Fact]
    public async Task A_delivery_has_at_most_one_active_request_even_under_concurrent_requests()
    {
        Setup s = await SetUpAsync();
        using HttpClient planner = await LoginAsync(s.Planner);
        using HttpClient second = await LoginAsync(s.Planner);
        (OrderDto order, DeliveryViewDto delivery) = await PlannedDeliveryAsync(s);

        HttpResponseMessage[] results = await Task.WhenAll(
            planner.PostAsJsonAsync(CreateUrl(delivery.Id), Full()),
            second.PostAsJsonAsync(CreateUrl(delivery.Id), Full()));
        string bodies = string.Join(" | ", await Task.WhenAll(results.Select(async r => (int)r.StatusCode + " " + await r.Content.ReadAsStringAsync())));
        Assert.True(results.Count(r => r.StatusCode == HttpStatusCode.Created) == 1 && results.Count(r => r.StatusCode == HttpStatusCode.Conflict) == 1, bodies);
        Assert.Equal(HttpStatusCode.Conflict, (await planner.PostAsJsonAsync(CreateUrl(delivery.Id), Full())).StatusCode);
        Assert.Single((await planner.GetFromJsonAsync<RecordPageResponse>($"{Requests}?orderId={order.Id}"))!.Items);
    }

    [Fact]
    public async Task Rejected_cancelled_and_shipment_cancelled_requests_allow_a_new_one_and_keep_the_old_records()
    {
        Setup s = await SetUpAsync();
        using HttpClient planner = await LoginAsync(s.Planner);
        using HttpClient admin = await LoginAsync(s.Admin);
        (OrderDto order, DeliveryViewDto delivery) = await PlannedDeliveryAsync(s);

        RecordResponse first = await CreateAsync(planner, delivery.Id);
        await ActAsync(admin, "requests", first, "reject", "Araç yok");
        RecordResponse secondRequest = await CreateAsync(planner, delivery.Id);
        await ActAsync(admin, "requests", secondRequest, "cancel", "Vazgeçildi");
        RecordResponse third = await CreateAsync(planner, delivery.Id);
        RecordResponse approved = await ActAsync(admin, "requests", third, "approve");

        // Onaylı ve sevkiyatı süren talep etkindir.
        Assert.Equal(HttpStatusCode.Conflict, (await planner.PostAsJsonAsync(CreateUrl(delivery.Id), Full())).StatusCode);
        RecordResponse shipment = (await admin.GetFromJsonAsync<RecordResponse>($"/api/records/logistics.shipment/{Text(approved, "shipmentId")}"))!;
        await ActAsync(admin, "shipments", shipment, "cancel", "Müşteri vazgeçti");

        await CreateAsync(planner, delivery.Id);
        List<OrderTransportRequestDto> all = (await planner.GetFromJsonAsync<List<OrderTransportRequestDto>>(ListUrl(order.Id)))!;
        Assert.Equal(4, all.Count);
        Assert.Single(all, r => r.IsActive);
        Assert.Contains(all, r => r.Status == "approved" && !r.IsActive);
    }

    [Fact]
    public async Task Unplanned_deliveries_unapproved_orders_missing_fields_and_direct_writes_are_rejected()
    {
        Setup s = await SetUpAsync();
        using HttpClient planner = await LoginAsync(s.Planner);
        using HttpClient ops = await LoginAsync(s.Ops);
        (OrderDto order, DeliveryViewDto delivery) = await PlannedDeliveryAsync(s);

        ValidationProblemDetails missing = await ValidationProblemAsync(await planner.PostAsJsonAsync(CreateUrl(delivery.Id), new CreateTransportRequestFromOrderRequest("Ftl")));
        Assert.True(missing.Errors.ContainsKey("pickupCity") && missing.Errors.ContainsKey("deliveryCity") && missing.Errors.ContainsKey("pickupDate"));
        ValidationProblemDetails noMode = await ValidationProblemAsync(await planner.PostAsJsonAsync(CreateUrl(delivery.Id), Full() with { TransportModeKey = null }));
        Assert.True(noMode.Errors.ContainsKey("transportModeKey"));
        ValidationProblemDetails order2 = await ValidationProblemAsync(await planner.PostAsJsonAsync(CreateUrl(delivery.Id), Full() with { DeliveryBy = Tomorrow.AddDays(-1) }));
        Assert.True(order2.Errors.ContainsKey("deliveryBy"));

        // Genel uçtan source=order yazılamaz.
        JsonObject direct = new()
        {
            ["customerPartyId"] = (await planner.GetFromJsonAsync<TransportRequestFromOrderPreviewDto>(PreviewUrl(delivery.Id)))!.CustomerPartyId.ToString(),
            ["pickupCity"] = "Bursa", ["deliveryCity"] = "Konya", ["pickupDate"] = Tomorrow.ToString("yyyy-MM-dd"), ["cargoDescription"] = "Makine",
            ["source"] = "order", ["externalRef"] = $"{order.Id:N}/{delivery.Id:N}/{Guid.NewGuid():N}",
        };
        ValidationProblemDetails blocked = await ValidationProblemAsync(await planner.PostAsJsonAsync(Requests, new RecordWriteRequest(direct)));
        Assert.True(blocked.Errors.ContainsKey("source"));
        Assert.Empty((await planner.GetFromJsonAsync<RecordPageResponse>($"{Requests}?orderId={order.Id}"))!.Items);

        // Başarısız (planlı olmayan) teslimat.
        DeliveryViewDto failed = await OkAsync(await ops.PostAsJsonAsync($"/api/orders/deliveries/{delivery.Id}/fail",
            new DeliveryActionRequest(delivery.Version, Reason: "Adres kapalı")));
        await AssertConflictAsync(await planner.PostAsJsonAsync(CreateUrl(failed.Id), Full()), "logistics.server.from-order.delivery-not-planned");
        Assert.Empty((await planner.GetFromJsonAsync<RecordPageResponse>($"{Requests}?orderId={order.Id}"))!.Items);
    }

    [Fact]
    public async Task A_planned_delivery_of_an_order_that_is_no_longer_approved_is_rejected()
    {
        Setup s = await SetUpAsync();
        using HttpClient planner = await LoginAsync(s.Planner);
        (OrderDto order, DeliveryViewDto delivery) = await PlannedDeliveryAsync(s);

        // Sipariş iptali teslimatı da iptal eder; yalnızca "onaylı değil" sebebini sınamak için durum doğrudan değiştirilir, teslimat planlı kalır.
        await SqlAsync(s.Tenant.Id, "UPDATE orders.Orders SET Status = 'Draft' WHERE Id = {0}", order.Id);
        TransportRequestFromOrderPreviewDto preview = (await planner.GetFromJsonAsync<TransportRequestFromOrderPreviewDto>(PreviewUrl(delivery.Id)))!;
        Assert.Equal((false, true), (preview.OrderApproved, preview.DeliveryPlanned));
        await AssertConflictAsync(await planner.PostAsJsonAsync(CreateUrl(delivery.Id), Full()), "logistics.server.from-order.order-not-approved");
        Assert.Empty((await planner.GetFromJsonAsync<RecordPageResponse>($"{Requests}?orderId={order.Id}"))!.Items);
    }

    [Fact]
    public async Task Explicitly_blank_address_and_notes_stay_blank()
    {
        Setup s = await SetUpAsync();
        using HttpClient planner = await LoginAsync(s.Planner);
        (OrderDto order, DeliveryViewDto delivery) = await PlannedDeliveryAsync(s);
        await SqlAsync(s.Tenant.Id, "UPDATE orders.Orders SET DeliveryAddress = 'Gebze depo' WHERE Id = {0}", order.Id);
        TransportRequestFromOrderPreviewDto preview = (await planner.GetFromJsonAsync<TransportRequestFromOrderPreviewDto>(PreviewUrl(delivery.Id)))!;
        Assert.False(string.IsNullOrEmpty(preview.DeliveryAddress));

        HttpResponseMessage response = await planner.PostAsJsonAsync(CreateUrl(delivery.Id), Full() with { DeliveryAddress = "", Notes = "" });
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        RecordResponse request = (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal((string.Empty, string.Empty), (Text(request, "deliveryAddress"), Text(request, "notes")));

        // İstekte adres hiç yoksa (null) siparişin adresi yazılır. Teslimatta tek etkin talep olduğundan ilki önce reddedilir.
        using HttpClient admin = await LoginAsync(s.Admin);
        await ActAsync(admin, "requests", request, "reject", "Araç yok");
        CreateTransportRequestFromOrderRequest defaults = Full();
        Assert.Null(defaults.DeliveryAddress);
        RecordResponse prefilled = await CreateAsync(planner, delivery.Id);
        Assert.Equal("Gebze depo", Text(prefilled, "deliveryAddress"));
    }

    [Fact]
    public async Task Another_tenants_delivery_is_not_found_and_its_requests_are_not_listed()
    {
        Setup a = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient plannerA = await LoginAsync(a.Planner);
        using HttpClient plannerB = await LoginAsync(b.Planner);
        (OrderDto order, DeliveryViewDto delivery) = await PlannedDeliveryAsync(a);
        await CreateAsync(plannerA, delivery.Id);

        Assert.Equal(HttpStatusCode.NotFound, (await plannerB.GetAsync(PreviewUrl(delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await plannerB.PostAsJsonAsync(CreateUrl(delivery.Id), Full())).StatusCode);
        Assert.Empty((await plannerB.GetFromJsonAsync<List<OrderTransportRequestDto>>(ListUrl(order.Id)))!);
        Assert.Empty((await plannerB.GetFromJsonAsync<RecordPageResponse>($"{Requests}?orderId={order.Id}"))!.Items);
        Assert.Single((await plannerA.GetFromJsonAsync<List<OrderTransportRequestDto>>(ListUrl(order.Id)))!);
    }

    [Fact]
    public async Task Write_permission_order_read_permission_and_record_scope_are_required()
    {
        Setup s = await SetUpAsync();
        using HttpClient noWrite = await LoginAsync(s.NoWrite);
        using HttpClient noOrders = await LoginAsync(s.NoOrders);
        using HttpClient own = await LoginAsync(s.Own);
        (OrderDto order, DeliveryViewDto delivery) = await PlannedDeliveryAsync(s);

        // Siparişin talep listesi logistics.requests.read ister; yazma izni okuma yerine geçmez.
        ModulixUser noRead = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [RequestsWrite, OrdersRead], Scope.All, noRead);
        using HttpClient noReadClient = await LoginAsync(noRead);
        Assert.Equal(HttpStatusCode.Forbidden, (await noReadClient.GetAsync(ListUrl(order.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await noWrite.GetAsync(ListUrl(order.Id))).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await noWrite.GetAsync(PreviewUrl(delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noWrite.PostAsJsonAsync(CreateUrl(delivery.Id), Full())).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noOrders.GetAsync(PreviewUrl(delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noOrders.PostAsJsonAsync(CreateUrl(delivery.Id), Full())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync(PreviewUrl(delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.PostAsJsonAsync(CreateUrl(delivery.Id), Full())).StatusCode);
    }

    [Fact]
    public async Task The_request_goes_to_the_active_company_and_another_company_gets_a_conflict_without_details()
    {
        Setup s = await SetUpAsync();
        (OrderDto order, DeliveryViewDto delivery) = await PlannedDeliveryAsync(s);
        Company first = await factory.CreateCompanyAsync(s.Tenant.Id, "Ana Şirket", isDefault: true);
        Company second = await factory.CreateCompanyAsync(s.Tenant.Id, "İkinci Şirket");
        ModulixUser other = await factory.CreateUserAsync(s.Tenant);
        await factory.AssignCompanyAsync(s.Tenant.Id, await factory.GetMembershipIdAsync(s.Planner.Id, s.Tenant.Id), first.Id);
        await factory.AssignCompanyAsync(s.Tenant.Id, await factory.GetMembershipIdAsync(other.Id, s.Tenant.Id), second.Id);
        await factory.CreateRoleAsync(s.Tenant.Id, [RequestsRead, RequestsWrite, OrdersRead], Scope.All, other);
        using HttpClient planner = await LoginAsync(s.Planner);
        using HttpClient otherClient = await LoginAsync(other);

        RecordResponse request = await CreateAsync(planner, delivery.Id);
        Assert.Equal(first.Id.ToString(), Text(request, "companyId"));

        TransportRequestFromOrderPreviewDto preview = (await otherClient.GetFromJsonAsync<TransportRequestFromOrderPreviewDto>(PreviewUrl(delivery.Id)))!;
        Assert.True(preview.HasActiveRequest);
        Assert.Empty(preview.ExistingRequests);
        HttpResponseMessage conflict = await otherClient.PostAsJsonAsync(CreateUrl(delivery.Id), Full());
        string body = await conflict.Content.ReadAsStringAsync();
        Assert.True(conflict.StatusCode == HttpStatusCode.Conflict, body);
        Assert.DoesNotContain(request.Id.ToString(), body);
        Assert.Empty((await otherClient.GetFromJsonAsync<List<OrderTransportRequestDto>>(ListUrl(order.Id)))!);
    }

    [Fact]
    public async Task Read_only_logistics_blocks_creation_read_only_orders_does_not_and_closed_orders_hides_the_bridge()
    {
        Setup s = await SetUpAsync();
        using HttpClient planner = await LoginAsync(s.Planner);
        (OrderDto order, DeliveryViewDto delivery) = await PlannedDeliveryAsync(s);

        await factory.SetEntitlementEndAsync(s.Tenant.Id, "logistics", DateTimeOffset.UtcNow.AddDays(-90));
        Assert.Equal(HttpStatusCode.OK, (await planner.GetAsync(PreviewUrl(delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await planner.GetAsync(ListUrl(order.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await planner.PostAsJsonAsync(CreateUrl(delivery.Id), Full())).StatusCode);
        await factory.SetEntitlementEndAsync(s.Tenant.Id, "logistics", null);

        await factory.SetEntitlementEndAsync(s.Tenant.Id, "orders", DateTimeOffset.UtcNow.AddDays(-90));
        RecordResponse request = await CreateAsync(planner, delivery.Id);

        await factory.SetModuleAsync(s.Tenant.Id, "orders", enabled: false);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.GetAsync(PreviewUrl(delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.PostAsJsonAsync(CreateUrl(delivery.Id), Full())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await planner.GetAsync(ListUrl(order.Id))).StatusCode);
        Assert.Equal("order", Text((await planner.GetFromJsonAsync<RecordResponse>($"{Requests}/{request.Id}"))!, "source"));
    }

    [Fact]
    public async Task The_logistics_role_built_from_the_template_opens_a_request_and_reads_orders_without_amounts_or_order_actions()
    {
        Setup s = await SetUpAsync();
        Setup b = await SetUpAsync();
        using HttpClient admin = await LoginAsync(s.Admin);
        using HttpClient sales = await LoginAsync(s.Sales);
        (OrderDto order, DeliveryViewDto delivery) = await PlannedDeliveryAsync(s);

        // Onay bekleyen ikinci sipariş: onaylama yetkisi denetlenir.
        QuoteDto quote = await AcceptedQuoteAsync(sales, s.CompanyId);
        HttpResponseMessage fromQuote = await sales.PostAsJsonAsync($"/api/orders/from-quote/{quote.Id}", new CreateOrderFromQuoteRequest());
        Assert.True(fromQuote.StatusCode == HttpStatusCode.Created, await fromQuote.Content.ReadAsStringAsync());
        OrderDto pending = await TransitionAsync(sales, (await fromQuote.Content.ReadFromJsonAsync<OrderDto>())!.Id, "submit-for-approval");

        // Tutar farkı taşıyan gerçek bir değişiklik talebi: liste denetimleri boş veriyle geçmesin.
        Guid removedLineId = await factory.ScalarAsync<Guid>(s.Tenant.Id,
            "SELECT Id FROM orders.OrderLines WHERE TenantId = @t AND OrderId = @o AND Name = N'Kurulum'", ("@t", s.Tenant.Id), ("@o", order.Id));
        HttpResponseMessage changeResponse = await sales.PostAsJsonAsync($"/api/orders/orders/{order.Id}/change-requests",
            new OrderChangeRequestInputDto("Kurulum istenmiyor", Lines: [new OrderLineChangeDto(removedLineId, 0m)]));
        Assert.True(changeResponse.StatusCode == HttpStatusCode.Created, await changeResponse.Content.ReadAsStringAsync());
        OrderChangeRequestDto change = (await changeResponse.Content.ReadFromJsonAsync<OrderChangeRequestDto>())!;
        Assert.Equal(-5827.61m, change.NetDelta);

        List<RoleTemplateDto> templates = (await admin.GetFromJsonAsync<List<RoleTemplateDto>>("/api/roles/templates"))!;
        foreach (string key in new[] { "logistics.operations", "logistics.manager" })
        {
            RoleTemplateDto template = templates.Single(t => t.Key == key);
            ModulixUser user = await factory.CreateUserAsync(s.Tenant);
            await factory.CreateRoleAsync(s.Tenant.Id, template.Permissions, (Scope)template.Scope, user);
            using HttpClient client = await LoginAsync(user);

            HttpResponseMessage preview = await client.GetAsync(PreviewUrl(delivery.Id));
            string previewJson = await preview.Content.ReadAsStringAsync();
            Assert.True(preview.StatusCode == HttpStatusCode.OK, previewJson);
            AssertNoAmount(previewJson);

            HttpResponseMessage created = await client.PostAsJsonAsync(CreateUrl(delivery.Id), Full());
            string createdJson = await created.Content.ReadAsStringAsync();
            Assert.True(created.StatusCode == HttpStatusCode.Created, createdJson);
            AssertNoAmount(createdJson);

            // Teslimatta tek etkin talep olduğundan sonraki şablon için reddedilir.
            await ActAsync(admin, "requests", (await created.Content.ReadFromJsonAsync<RecordResponse>())!, "reject", "Araç yok");

            await AssertNoOrderAmountsAsync(client, order.Id);

            OrderChangeRequestDto seen = Assert.Single((await client.GetFromJsonAsync<List<OrderChangeRequestDto>>($"/api/orders/orders/{order.Id}/change-requests"))!);
            Assert.Equal((change.Id, (decimal?)null, (decimal?)null), (seen.Id, seen.NetDelta, seen.TaxDelta));
            Assert.Contains(change.Id.ToString(), await client.GetStringAsync("/api/records/orders.change-request"));

            // Rapor merkezi izni olmayan şablon rolü CSV dışa aktaramaz.
            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/reports/exports",
                new ExportReportRequest(new() { Dataset = "orders.orders", Columns = ["number"] }, "Siparişler"))).StatusCode);

            JsonNode job = (await client.GetFromJsonAsync<JsonNode>($"/api/orders/operation-jobs?orderId={order.Id}"))!["items"]![0]!;
            using ByteArrayContent file = new([0x25, 0x50, 0x44, 0x46]);
            file.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/pdf");
            ProductLineDto line = (await FulfillmentAsync(client, order.Id)).Products.Single();
            (string Action, HttpResponseMessage Response)[] attempts =
            [
                ("oluştur", await client.PostAsJsonAsync("/api/orders/orders", new SaveOrderRequest(0, Title: "Yeni"))),
                ("düzenle", await client.PutAsJsonAsync($"/api/orders/orders/{order.Id}", new SaveOrderRequest(order.Version, Title: "Değişti"))),
                ("onayla", await client.PostAsJsonAsync($"/api/orders/orders/{pending.Id}/approve", new OrderTransitionRequest(pending.Version))),
                ("değişiklik önizleme", await client.PostAsJsonAsync($"/api/orders/orders/{order.Id}/change-requests/preview",
                    new OrderChangeRequestInputDto("Deneme", Lines: [new OrderLineChangeDto(removedLineId, 0m)]))),
                ("değişiklik talebi", await client.PostAsJsonAsync($"/api/orders/orders/{order.Id}/change-requests",
                    new OrderChangeRequestInputDto("Deneme", Lines: [new OrderLineChangeDto(removedLineId, 0m)]))),
                ("değişiklik onayı", await client.PostAsJsonAsync($"/api/orders/change-requests/{change.Id}/approve", new DecideOrderChangeRequest(change.Version))),
                ("teslimat planla", await client.PostAsJsonAsync($"/api/orders/orders/{order.Id}/deliveries",
                    new PlanDeliveryRequest(Tomorrow.AddDays(6), [new QuantityDto(line.LineId, 1m)]))),
                ("teslimat eylemi", await client.PostAsJsonAsync($"/api/orders/deliveries/{delivery.Id}/fail", new DeliveryActionRequest(delivery.Version, Reason: "Adres kapalı"))),
                ("kanıt yükle", await client.PutAsync($"/api/orders/deliveries/{delivery.Id}/evidence?fileName=kanit.pdf", file)),
                ("iş eylemi", await client.PostAsJsonAsync($"/api/orders/operation-jobs/{job["id"]!.GetValue<Guid>()}/start",
                    new OperationJobActionRequest(job["version"]!.GetValue<long>()))),
            ];
            Assert.All(attempts, a => Assert.True(a.Response.StatusCode == HttpStatusCode.Forbidden, $"{a.Action}: {(int)a.Response.StatusCode}"));
        }

        // Denetimin boşa geçmediği: tutar izni olan kullanıcı aynı değeri görür.
        Assert.Contains("20690.19", await sales.GetStringAsync($"/api/orders/orders/{order.Id}"));

        // Rapor merkezi izni de olan Lojistik kullanıcısı sipariş tutarlarını raporla da okuyamaz.
        ModulixUser reporter = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id,
            [.. templates.Single(t => t.Key == "logistics.manager").Permissions, CoreModule.Permissions.ReadReports], reporter);
        using HttpClient reportClient = await LoginAsync(reporter);
        foreach (ReportSpecDto spec in new ReportSpecDto[]
        {
            new() { Dataset = "orders.orders", Columns = ["number", "netTotal", "grossTotal"] },
            new() { Dataset = "orders.orders", Columns = ["number"] },
            new() { Dataset = "orders.orders", Groups = [new() { Field = "status" }], Measures = [new() { Field = "grossTotal", Aggregation = "sum" }] },
        })
        {
            HttpResponseMessage report = await reportClient.PostAsJsonAsync("/api/reports/run", new RunReportRequest(spec, null, 1, 50));
            string reportJson = await report.Content.ReadAsStringAsync();
            Assert.True(report.StatusCode == HttpStatusCode.OK, reportJson);
            AssertNoAmountValue(reportJson);
            if (spec.Columns is ["number"])
            {
                ReportResultDto result = (await report.Content.ReadFromJsonAsync<ReportResultDto>())!;
                Assert.Equal("ok", result.Status);
                Assert.NotEmpty(result.Rows);
            }
        }

        // CSV dışa aktarma izni eklenen Lojistik kullanıcısı da dosyada tutar göremez.
        ModulixUser exporter = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id,
            [.. templates.Single(t => t.Key == "logistics.manager").Permissions, CoreModule.Permissions.ReadReports, CoreModule.Permissions.ExportReports], exporter);
        ModulixUser financeExporter = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id,
            [OrdersRead, FinancialsRead, CoreModule.Permissions.ReadReports, CoreModule.Permissions.ExportReports], financeExporter);
        using HttpClient exportClient = await LoginAsync(exporter);
        using HttpClient financeClient = await LoginAsync(financeExporter);
        ReportSpecDto withAmounts = new() { Dataset = "orders.orders", Columns = ["number", "netTotal", "grossTotal"] };

        // Denetimin boşa geçmediği: tutar izni olanın dosyasında aynı değer bulunur.
        Assert.Contains("20690.19", await ExportCsvAsync(financeClient, withAmounts));
        // Tutar sütunu ve tutar toplamı istenen dışa aktarma reddedilir; tutarsız sütunlarla dosya üretilir ve tutar içermez.
        foreach (ReportSpecDto spec in new ReportSpecDto[]
        {
            withAmounts,
            new() { Dataset = "orders.orders", Groups = [new() { Field = "status" }], Measures = [new() { Field = "grossTotal", Aggregation = "sum" }] },
        })
        {
            HttpResponseMessage denied = await exportClient.PostAsJsonAsync("/api/reports/exports", new ExportReportRequest(spec, "Siparişler"));
            string deniedJson = await denied.Content.ReadAsStringAsync();
            Assert.True(denied.StatusCode == HttpStatusCode.Forbidden, deniedJson);
            AssertNoAmountValue(deniedJson);
        }

        string csv = await ExportCsvAsync(exportClient, new() { Dataset = "orders.orders", Columns = ["number", "title", "status"] });
        Assert.Contains(order.Number, csv);
        AssertNoAmountValue(csv);

        // Başka firmanın Lojistik kullanıcısı aynı şablonla A'nın sipariş ve teslimatına erişemez.
        using HttpClient adminB = await LoginAsync(b.Admin);
        RoleTemplateDto templateB = (await adminB.GetFromJsonAsync<List<RoleTemplateDto>>("/api/roles/templates"))!.Single(t => t.Key == "logistics.operations");
        ModulixUser userB = await factory.CreateUserAsync(b.Tenant);
        await factory.CreateRoleAsync(b.Tenant.Id, templateB.Permissions, userB);
        using HttpClient clientB = await LoginAsync(userB);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/orders/orders/{order.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync(PreviewUrl(delivery.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PostAsJsonAsync(CreateUrl(delivery.Id), Full())).StatusCode);
    }

    private static async Task AssertNoOrderAmountsAsync(HttpClient client, Guid orderId)
    {
        foreach (string url in new[]
        {
            "/api/orders/orders", $"/api/orders/orders/{orderId}", $"/api/records/orders.order/{orderId}", $"/api/orders/order-lines?orderId={orderId}",
            $"/api/orders/orders/{orderId}/history", $"/api/orders/orders/{orderId}/fulfillment", $"/api/orders/orders/{orderId}/handover",
            $"/api/orders/orders/{orderId}/change-requests", "/api/records/orders.change-request", "/api/orders/summary",
        })
        {
            HttpResponseMessage response = await client.GetAsync(url);
            string json = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {json}");
            AssertNoAmountValue(json);
        }

        OrderDto order = (await client.GetFromJsonAsync<OrderDto>($"/api/orders/orders/{orderId}"))!;
        Assert.Equal((null, null, null), (order.NetTotal, order.TaxTotal, order.GrossTotal));
    }

    /// <summary>CSV dışa aktarır ve indirir; ondalık ayırıcı tutar aramasında fark etmesin diye virgül noktaya çevrilir.</summary>
    private static async Task<string> ExportCsvAsync(HttpClient client, ReportSpecDto spec)
    {
        HttpResponseMessage created = await client.PostAsJsonAsync("/api/reports/exports", new ExportReportRequest(spec, "Siparişler"));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        ReportExportDto export = (await created.Content.ReadFromJsonAsync<ReportExportDto>())!;
        HttpResponseMessage download = await client.GetAsync($"/api/reports/exports/{export.Id}/download");
        Assert.True(download.StatusCode == HttpStatusCode.OK, await download.Content.ReadAsStringAsync());
        return (await download.Content.ReadAsStringAsync()).Replace(',', '.');
    }

    /// <summary>Teklifteki birim fiyatlar ile bunlardan doğan net ve genel toplam yanıtta hiç geçmez (alan adları boş değerle dönebilir).</summary>
    private static void AssertNoAmountValue(string json)
    {
        foreach (string amount in new[] { "7431.29", "5827.61", "14862.58", "20690.19", "24828.2", "1165.52" })
        {
            Assert.DoesNotContain(amount, json, StringComparison.Ordinal);
        }
    }

    private static DateOnly Tomorrow => DateOnly.FromDateTime(DateTime.UtcNow).AddDays(1);

    private static string PreviewUrl(Guid deliveryId) => $"/api/logistics/requests/from-order/deliveries/{deliveryId}/preview";

    private static string CreateUrl(Guid deliveryId) => $"/api/logistics/requests/from-order/deliveries/{deliveryId}";

    private static string ListUrl(Guid orderId) => $"/api/logistics/requests/from-order/{orderId}";

    private static CreateTransportRequestFromOrderRequest Full() =>
        new("Ftl", PickupCity: "Ankara", DeliveryCity: "İzmir", PickupDate: Tomorrow, DeliveryBy: Tomorrow.AddDays(2));

    private static string Text(RecordResponse record, string field) => record.Values[field]?.GetValue<string>() ?? string.Empty;

    private static void AssertNoAmount(string json)
    {
        foreach (string word in new[] { "price", "total", "gross", "discount", "amount", "7431.29", "5827.61", "tax" })
        {
            Assert.DoesNotContain(word, json, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static async Task<RecordResponse> CreateAsync(HttpClient client, Guid deliveryId)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(CreateUrl(deliveryId), Full());
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<RecordResponse> ActAsync(HttpClient client, string kind, RecordResponse record, string action, string? reason = null)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync($"/api/logistics/{kind}/{record.Id}/actions", new RunLogisticsActionRequest(action, record.Version, reason));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task AssertConflictAsync(HttpResponseMessage response, string messageCode)
    {
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode}: {body}");
        Assert.Equal(messageCode, JsonNode.Parse(body)!["messageCode"]?.GetValue<string>());
    }

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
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
        Tenant Tenant, ModulixUser Admin, ModulixUser Sales, ModulixUser Approver, ModulixUser Ops, ModulixUser Planner, ModulixUser NoWrite,
        ModulixUser NoOrders, ModulixUser Own, Guid CompanyId);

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
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, RequestsWrite, OrdersRead], Scope.All, planner);
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, OrdersRead], Scope.All, noWrite);
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, RequestsWrite], Scope.All, noOrders);
        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, RequestsWrite, OrdersRead], Scope.Own, own);
        using HttpClient client = await LoginAsync(admin);
        HttpResponseMessage company = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        Assert.Equal(HttpStatusCode.Created, company.StatusCode);
        Guid companyId = (await company.Content.ReadFromJsonAsync<CompanyDto>())!.Id;
        return new Setup(tenant, admin, sales, approver, ops, planner, noWrite, noOrders, own, companyId);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
