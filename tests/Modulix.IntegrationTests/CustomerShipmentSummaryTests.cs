using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0053 dilim 4: firma kartı müşteri sevkiyat özeti. Mutlu yol (açık, yolda, son sevkiyat, teslim yüzdesi, en çok güzergâh), bilinmeyen müşteri
/// için boş özet, tenant izolasyonu ve yetki (okuma izni yoksa 403).
/// </summary>
public class CustomerShipmentSummaryTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Requests = "/api/records/logistics.transport-request";
    private const string Shipments = "/api/records/logistics.shipment";
    private const string Parties = "/api/records/core.party";

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Summary_counts_open_in_transit_last_delivery_success_and_top_route()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);

        var delivered = await InTransitAsync(manager, s.CustomerId);
        await DeliverAsync(manager, delivered, "delivered", null);
        var failed = await InTransitAsync(manager, s.CustomerId);
        await DeliverAsync(manager, failed, "failed", "Alıcı yerinde yoktu");
        var onTheRoad = await InTransitAsync(manager, s.CustomerId);
        var pending = await ApprovedShipmentAsync(manager, s.CustomerId);

        var summary = await SummaryAsync(manager, s.CustomerId);
        Assert.Equal(4, summary.Total);
        Assert.Equal(2, summary.Open);
        Assert.Equal(1, summary.InTransit);
        Assert.Equal(0, summary.Late);
        Assert.NotNull(summary.Last);
        Assert.Contains(summary.Last!.Id, new[] { delivered.Id, failed.Id, onTheRoad.Id, pending.Id });
        Assert.Equal(Iso(Today.AddDays(1)), Iso(summary.Last.PickupDate));
        Assert.Equal(new CustomerDeliverySuccessDto(1, 0, 1, 50.0m), summary.Delivery);
        Assert.Equal(new CustomerTopRouteDto("Ankara", "TR", "İzmir", "TR", 4), summary.TopRoute);
    }

    [Fact]
    public async Task Late_counts_only_open_shipments_whose_delivery_by_has_passed()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);

        var overdue = await ApprovedShipmentAsync(manager, s.CustomerId);
        var upcoming = await ApprovedShipmentAsync(manager, s.CustomerId);
        var undated = await ApprovedShipmentAsync(manager, s.CustomerId);
        await SetDatesAsync(s.TenantId, overdue.Id, Today.AddDays(-10), Today.AddDays(-5));
        await SetDatesAsync(s.TenantId, upcoming.Id, Today.AddDays(-1), Today.AddDays(5));
        await SetDatesAsync(s.TenantId, undated.Id, Today.AddDays(-1), null);

        var summary = await SummaryAsync(manager, s.CustomerId);
        Assert.Equal(3, summary.Total);
        Assert.Equal(3, summary.Open);
        Assert.Equal(1, summary.Late);
    }

    [Fact]
    public async Task Top_route_ignores_shipments_older_than_twelve_months_but_total_counts_them()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);

        var old = await ApprovedShipmentAsync(manager, s.CustomerId);
        await ApprovedShipmentAsync(manager, s.CustomerId);
        await SetDatesAsync(s.TenantId, old.Id, Today.AddMonths(-13), null);

        var summary = await SummaryAsync(manager, s.CustomerId);
        Assert.Equal(2, summary.Total);
        Assert.Equal(new CustomerTopRouteDto("Ankara", "TR", "İzmir", "TR", 1), summary.TopRoute);
    }

    [Fact]
    public async Task Unknown_customer_returns_an_empty_summary()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);

        var summary = await SummaryAsync(manager, Guid.NewGuid());
        Assert.Equal(0, summary.Total);
        Assert.Equal(0, summary.Open);
        Assert.Equal(0, summary.Late);
        Assert.Null(summary.Last);
        Assert.Null(summary.Delivery);
        Assert.Null(summary.TopRoute);

        // Sevkiyatı olmayan gerçek firma da aynı boş özeti alır.
        Assert.Equal(0, (await SummaryAsync(manager, s.CustomerId)).Total);
    }

    [Fact]
    public async Task Another_tenant_gets_an_empty_summary_for_the_customer()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var managerA = await LoginAsync(a.Manager);
        using var managerB = await LoginAsync(b.Manager);
        await ApprovedShipmentAsync(managerA, a.CustomerId);

        Assert.Equal(1, (await SummaryAsync(managerA, a.CustomerId)).Total);
        var foreign = await SummaryAsync(managerB, a.CustomerId);
        Assert.Equal(0, foreign.Total);
        Assert.Null(foreign.Last);
        Assert.Null(foreign.TopRoute);
    }

    [Fact]
    public async Task Summary_requires_the_shipment_read_permission()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var outsider = await LoginAsync(s.Outsider);
        await ApprovedShipmentAsync(manager, s.CustomerId);

        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync($"/api/logistics/customers/{s.CustomerId}/summary")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/logistics/customers/{s.CustomerId}/summary")).StatusCode);
    }

    // --- yardımcılar ---

    // Geçmiş tarihli kayıt genel uçtan doğrulamaya takıldığı için tarihler doğrudan veritabanında ayarlanır.
    private async Task SetDatesAsync(Guid tenantId, Guid shipmentId, DateOnly pickup, DateOnly? deliveryBy)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        int rows = await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE [logistics].[Shipments] SET [PickupDate] = {pickup}, [DeliveryBy] = {deliveryBy} WHERE [Id] = {shipmentId} AND [TenantId] = {tenantId}");
        Assert.Equal(1, rows);
    }

    private sealed record Setup(Guid TenantId, Guid CustomerId, ModulixUser Manager, ModulixUser Outsider);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var manager = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, RequestsWrite, RequestsApprove, ShipmentsRead, ShipmentsWrite, TripsRead, TripsWrite], Scope.All, manager);

        using var adminClient = await LoginAsync(admin);
        var customer = await PostAsync(adminClient, Parties, new JsonObject { ["name"] = $"Müşteri {Guid.NewGuid():N}"[..20], ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        return new Setup(tenant.Id, customer.Id, manager, outsider);
    }

    private static async Task<CustomerShipmentSummaryDto> SummaryAsync(HttpClient client, Guid partyId)
    {
        var response = await client.GetAsync($"/api/logistics/customers/{partyId}/summary");
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<CustomerShipmentSummaryDto>())!;
    }

    private static async Task<RecordResponse> ApprovedShipmentAsync(HttpClient manager, Guid customerId)
    {
        var request = await PostAsync(manager, Requests, new JsonObject
        {
            ["customerPartyId"] = customerId.ToString(),
            ["pickupCity"] = "Ankara",
            ["deliveryCity"] = "İzmir",
            ["pickupDate"] = Iso(Today.AddDays(1)),
            ["cargoDescription"] = "24 palet gıda",
            ["weightKg"] = 12_000,
        });
        var approved = await ActAsync(manager, "requests", request, "approve");
        var shipment = await manager.GetFromJsonAsync<RecordResponse>($"{Shipments}/{approved.Values["shipmentId"]!.GetValue<string>()}");
        return shipment!;
    }

    private static async Task<RecordResponse> InTransitAsync(HttpClient manager, Guid customerId)
    {
        var shipment = await ApprovedShipmentAsync(manager, customerId);
        var trip = await PostAsync(manager, "/api/records/logistics.trip", new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });
        var assigned = await manager.PostAsJsonAsync($"/api/logistics/trips/{trip.Id}/shipments", new AssignShipmentRequest(shipment.Id));
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        shipment = (await assigned.Content.ReadFromJsonAsync<RecordResponse>())!;
        return await ActAsync(manager, "shipments", await ActAsync(manager, "shipments", shipment, "startLoading"), "depart");
    }

    private static async Task DeliverAsync(HttpClient client, RecordResponse shipment, string outcome, string? failureReason)
    {
        var request = outcome == "failed"
            ? new RecordDeliveryRequest(shipment.Version, outcome, null, false, false, failureReason, null)
            : new RecordDeliveryRequest(shipment.Version, outcome, "Ali Yılmaz", false, false, null, null);
        var response = await client.PostAsJsonAsync($"/api/logistics/shipments/{shipment.Id}/delivery", request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<RecordResponse> ActAsync(HttpClient client, string kind, RecordResponse record, string action)
    {
        var response = await client.PostAsJsonAsync($"/api/logistics/{kind}/{record.Id}/actions", new RunLogisticsActionRequest(action, record.Version, null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
