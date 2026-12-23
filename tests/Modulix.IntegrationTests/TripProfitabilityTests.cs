using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0038 dilim 9b ilk adım: sefer kârlılığı raporu. Mutlu yol ve müşteri kırılımı, bekleyen/reddedilen masraf ve iptal/devam eden kayıtların dışlanması,
/// karışık para birimi, tarih aralığı doğrulaması, tenant izolasyonu, yetki (üç izin birlikte) ve CSV denetim kaydı.
/// </summary>
public class TripProfitabilityTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Requests = "/api/records/logistics.transport-request";
    private const string Shipments = "/api/records/logistics.shipment";
    private const string Trips = "/api/records/logistics.trip";
    private const string Expenses = "/api/records/logistics.trip-expense";
    private const string Parties = "/api/records/core.party";
    private const string AuditKey = "logistics.profitability";
    private const string RoutesAuditKey = "logistics.profitability.routes";
    private const string Lanes = "/api/records/logistics.lane";

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Range => $"from={Iso(Today)}&to={Iso(Today.AddDays(10))}";

    [Fact]
    public async Task Happy_path_computes_trip_totals_and_customer_breakdown()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var reader = await LoginAsync(s.Reader);
        var trip = await CompletedTripAsync(s, manager, [10_000m, 5_000m], 9_000m, [(1_000m, "TRY", "approved")]);
        await AddExpenseAsync(manager, trip.Id, 200m, "TRY", "pending");
        await AddExpenseAsync(manager, trip.Id, 300m, "TRY", "rejected");

        var report = await TripsAsync(reader, Range);
        var row = Assert.Single(report.Items);
        Assert.Equal(trip.Id, row.TripId);
        Assert.Equal(("TRY", false, 15_000m, 10_000m, 5_000m, 33.33m), (row.Currency, row.IsMixed, row.Freight, row.Cost, row.Margin, row.MarginPercent));
        Assert.Equal((2, 0, 1), (row.ShipmentCount, row.UnpricedShipmentCount, row.PendingExpenseCount));
        Assert.Equal(1, report.TotalCount);
        var total = Assert.Single(report.Totals);
        Assert.Equal(new ProfitTotalDto("TRY", 1, 15_000m, 10_000m, 5_000m, 33.33m), total);

        var customers = (await GetOkAsync<CustomerProfitabilityDto>(reader, $"/api/logistics/profitability/customers?{Range}"));
        var customer = Assert.Single(customers.Items);
        Assert.Equal(s.CustomerName, customer.Name);
        Assert.Equal(("TRY", 2, 15_000m, 1, 10_000m, 5_000m, 33.33m, 0),
            (customer.Currency, customer.ShipmentCount, customer.Freight, customer.DirectTripCount, customer.DirectCost, customer.DirectMargin, customer.DirectMarginPercent, customer.UnallocatedTripCount));
    }

    [Fact]
    public async Task Pending_rejected_cancelled_and_unfinished_records_are_left_out()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var reader = await LoginAsync(s.Reader);

        var trip = await CompletedTripAsync(s, manager, [4_000m], null, []);
        await AddExpenseAsync(manager, trip.Id, 700m, "TRY", "pending");
        await AddExpenseAsync(manager, trip.Id, 800m, "TRY", "rejected");
        await SetTripAsync(s.TenantId, trip.Id, "planning", null, null); // sevkiyat atamak için geçici olarak planlamaya döner
        var cancelled = await AddShipmentAsync(s, manager, trip.Id);
        await SetShipmentAsync(s.TenantId, cancelled, 99_999m, "TRY", "cancelled");
        await AddShipmentAsync(s, manager, trip.Id);
        await SetTripAsync(s.TenantId, trip.Id, "completed", null, null);

        var inProgress = await CompletedTripAsync(s, manager, [8_000m], null, []);
        await SetTripAsync(s.TenantId, inProgress.Id, "inProgress", null, null);
        var cancelledTrip = await CompletedTripAsync(s, manager, [6_000m], null, []);
        await SetTripAsync(s.TenantId, cancelledTrip.Id, "cancelled", null, null);

        var report = await TripsAsync(reader, Range);
        var row = Assert.Single(report.Items);
        Assert.Equal(trip.Id, row.TripId);
        Assert.Equal((4_000m, 0m, 4_000m, 100m), (row.Freight, row.Cost, row.Margin, row.MarginPercent));
        Assert.Equal((1, 1, 1), (row.ShipmentCount, row.UnpricedShipmentCount, row.PendingExpenseCount));
        var total = Assert.Single(report.Totals);
        Assert.Equal((1, 4_000m), (total.TripCount, total.Freight));
    }

    [Fact]
    public async Task Mixed_currency_trip_has_no_margin_and_lists_amounts_per_currency()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var reader = await LoginAsync(s.Reader);
        await CompletedTripAsync(s, manager, [1_000m], null, [(50m, "EUR", "approved")]);

        var report = await TripsAsync(reader, Range);
        var row = Assert.Single(report.Items);
        Assert.True(row.IsMixed);
        Assert.Null(row.Currency);
        Assert.Null(row.Margin);
        Assert.Null(row.MarginPercent);
        Assert.Equal([new MoneyDto("TRY", 1_000m)], row.FreightByCurrency);
        Assert.Equal([new MoneyDto("EUR", 50m)], row.CostByCurrency);
        Assert.Equal(1, report.MixedCount);
        Assert.Empty(report.Totals);
    }

    [Theory]
    [InlineData("")]
    [InlineData("from=2026-01-01")]
    [InlineData("from=01.01.2026&to=2026-01-31")]
    [InlineData("from=2026-02-01&to=2026-01-01")]
    [InlineData("from=2025-01-01&to=2026-01-02")]
    [InlineData("from=2026-01-01&to=2026-01-31&page=0")]
    [InlineData("from=2026-01-01&to=2026-01-31&pageSize=101")]
    public async Task Invalid_range_or_paging_returns_400(string query)
    {
        var s = await SetUpAsync();
        using var reader = await LoginAsync(s.Reader);

        Assert.Equal(HttpStatusCode.BadRequest, (await reader.GetAsync($"/api/logistics/profitability/trips?{query}")).StatusCode);
        if (!query.Contains("page", StringComparison.Ordinal))
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await reader.GetAsync($"/api/logistics/profitability/customers?{query}")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await reader.GetAsync($"/api/logistics/profitability/trips/export?{query}")).StatusCode);
        }
    }

    [Fact]
    public async Task Range_of_exactly_366_days_is_accepted()
    {
        var s = await SetUpAsync();
        using var reader = await LoginAsync(s.Reader);

        var response = await reader.GetAsync("/api/logistics/profitability/trips?from=2026-01-01&to=2027-01-01");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Another_tenant_cannot_see_the_trips_amounts_or_csv()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var managerA = await LoginAsync(a.Manager);
        using var readerA = await LoginAsync(a.Reader);
        using var readerB = await LoginAsync(b.Reader);
        var trip = await CompletedTripAsync(a, managerA, [10_000m, 5_000m], 9_000m, [(1_000m, "TRY", "approved")]);
        var number = trip.Values["number"]!.GetValue<string>();

        Assert.Equal(1, (await TripsAsync(readerA, Range)).TotalCount);

        var foreign = await TripsAsync(readerB, Range);
        Assert.Equal(0, foreign.TotalCount);
        Assert.Empty(foreign.Items);
        Assert.Empty(foreign.Totals);
        Assert.Empty((await GetOkAsync<CustomerProfitabilityDto>(readerB, $"/api/logistics/profitability/customers?{Range}")).Items);

        var csv = await readerB.GetAsync($"/api/logistics/profitability/trips/export?{Range}");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        var text = await csv.Content.ReadAsStringAsync();
        Assert.DoesNotContain(number, text);
        Assert.DoesNotContain("15000", text);
        Assert.Single(text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task Another_company_of_the_same_tenant_cannot_see_the_trip()
    {
        // Şirket kapsamı (ADR-0008, ADR-0038): sefer, sevkiyat ve masraf şirkete aittir; başka şirketin okuyucusu raporda görmez.
        var s = await SetUpAsync();
        var first = await factory.CreateCompanyAsync(s.TenantId, "Ana Şirket", isDefault: true);
        var second = await factory.CreateCompanyAsync(s.TenantId, "İkinci Şirket");
        ModulixUser otherReader;
        using (var scope = factory.Services.CreateScope())
        {
            var tenant = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Tenants.SingleAsync(t => t.Id == s.TenantId);
            otherReader = await factory.CreateUserAsync(tenant);
        }

        await factory.CreateRoleAsync(s.TenantId, [FreightRead, TripsRead, ExpensesRead], Scope.All, otherReader);
        await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(s.Manager.Id, s.TenantId), first.Id);
        await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(s.Reader.Id, s.TenantId), first.Id);
        await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(otherReader.Id, s.TenantId), second.Id);
        using var manager = await LoginAsync(s.Manager);
        using var reader = await LoginAsync(s.Reader);
        using var other = await LoginAsync(otherReader);
        await CompletedTripAsync(s, manager, [10_000m], 4_000m, [(1_000m, "TRY", "approved")]);

        Assert.Equal(1, (await TripsAsync(reader, Range)).TotalCount);

        var foreign = await TripsAsync(other, Range);
        Assert.Equal(0, foreign.TotalCount);
        Assert.Empty(foreign.Items);
        Assert.Empty((await GetOkAsync<CustomerProfitabilityDto>(other, $"/api/logistics/profitability/customers?{Range}")).Items);
    }

    [Fact]
    public async Task Each_of_the_three_permissions_is_required_and_no_amount_leaks()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        await CompletedTripAsync(s, manager, [10_000m, 5_000m], 9_000m, [(1_000m, "TRY", "approved")]);

        foreach (var user in new[] { s.NoFreight, s.NoTrips, s.NoExpenses })
        {
            using var client = await LoginAsync(user);
            foreach (var path in new[] { "trips", "customers", "trips/export" })
            {
                var response = await client.GetAsync($"/api/logistics/profitability/{path}?{Range}");
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                var body = await response.Content.ReadAsStringAsync();
                Assert.DoesNotContain("15000", body);
                Assert.DoesNotContain("10000", body);
            }
        }

        // Reddedilen CSV isteği denetim kaydı yazmaz.
        Assert.Empty(await ExportEntriesAsync(s.TenantId));

        using var reader = await LoginAsync(s.Reader);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"/api/logistics/profitability/trips?{Range}")).StatusCode);
    }

    [Fact]
    public async Task Csv_contains_the_trip_row_and_writes_an_audit_entry_without_amounts()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var reader = await LoginAsync(s.Reader);
        var trip = await CompletedTripAsync(s, manager, [10_000m, 5_000m], 9_000m, [(1_000m, "TRY", "approved")]);
        var number = trip.Values["number"]!.GetValue<string>();

        var response = await reader.GetAsync($"/api/logistics/profitability/trips/export?{Range}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/csv", response.Content.Headers.ContentType!.ToString(), StringComparison.Ordinal);
        var lines = (await response.Content.ReadAsStringAsync()).Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("number,plannedStart,carrier,type,", lines[0], StringComparison.Ordinal);
        Assert.StartsWith(number + ",", lines[1], StringComparison.Ordinal);
        Assert.EndsWith(",TRY,15000.00,10000.00,5000.00,33.33", lines[1], StringComparison.Ordinal);

        var entry = Assert.Single(await ExportEntriesAsync(s.TenantId));
        Assert.Equal(s.Reader.Id, entry.UserId);
        var changes = JsonNode.Parse(entry.Changes)!;
        Assert.Equal(1, changes["count"]!.GetValue<int>());
        var filters = changes["filters"]!.GetValue<string>();
        Assert.Contains("from=" + Iso(Today), filters, StringComparison.Ordinal);
        Assert.DoesNotContain("15000", entry.Changes, StringComparison.Ordinal);
        Assert.DoesNotContain("5000", entry.Changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Routes_happy_path_splits_freight_and_direct_cost_per_route()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var reader = await LoginAsync(s.Reader);
        await CompletedTripAsync(s, manager, [10_000m, 5_000m], 9_000m, [(1_000m, "TRY", "approved")]);
        await CompletedTripAsync(s, manager, [4_000m], 2_000m, [], "Ankara", "Bursa");

        var report = await GetOkAsync<RouteProfitabilityDto>(reader, $"/api/logistics/profitability/routes?{Range}");
        Assert.Equal(2, report.Items.Count);
        var izmir = report.Items[0];
        Assert.Equal(("Ankara", "TR", "İzmir", "TR", "TRY", 2, 15_000m), (izmir.OriginCity, izmir.OriginCountry, izmir.DestinationCity, izmir.DestinationCountry, izmir.Currency, izmir.ShipmentCount, izmir.Freight));
        Assert.Equal((1, 10_000m, 5_000m, 33.33m, 0), (izmir.DirectTripCount, izmir.DirectCost, izmir.DirectMargin, izmir.DirectMarginPercent, izmir.UnallocatedTripCount));
        var bursa = report.Items[1];
        Assert.Equal(("Bursa", 1, 4_000m), (bursa.DestinationCity, bursa.ShipmentCount, bursa.Freight));
        Assert.Equal((1, 2_000m, 2_000m, 50m, 0), (bursa.DirectTripCount, bursa.DirectCost, bursa.DirectMargin, bursa.DirectMarginPercent, bursa.UnallocatedTripCount));
    }

    [Theory]
    [InlineData("")]
    [InlineData("from=2026-01-01")]
    [InlineData("to=2026-01-31")]
    [InlineData("from=2026-02-01&to=2026-01-01")]
    [InlineData("from=2025-01-01&to=2026-01-02")]
    public async Task Routes_invalid_range_returns_400(string query)
    {
        var s = await SetUpAsync();
        using var reader = await LoginAsync(s.Reader);

        Assert.Equal(HttpStatusCode.BadRequest, (await reader.GetAsync($"/api/logistics/profitability/routes?{query}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await reader.GetAsync($"/api/logistics/profitability/routes/export?{query}")).StatusCode);
    }

    [Fact]
    public async Task Routes_of_another_tenant_are_never_visible()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var managerA = await LoginAsync(a.Manager);
        using var readerA = await LoginAsync(a.Reader);
        using var readerB = await LoginAsync(b.Reader);
        await CompletedTripAsync(a, managerA, [10_000m], 4_000m, [], "Konya", "Mersin");

        Assert.Single((await GetOkAsync<RouteProfitabilityDto>(readerA, $"/api/logistics/profitability/routes?{Range}")).Items);
        Assert.Empty((await GetOkAsync<RouteProfitabilityDto>(readerB, $"/api/logistics/profitability/routes?{Range}")).Items);
    }

    [Fact]
    public async Task Routes_require_all_three_permissions_and_leak_no_data()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        await CompletedTripAsync(s, manager, [10_000m], 4_000m, [], "Konya", "Mersin");

        foreach (var user in new[] { s.NoFreight, s.NoTrips, s.NoExpenses })
        {
            using var client = await LoginAsync(user);
            foreach (var path in new[] { "routes", "routes/export" })
            {
                var response = await client.GetAsync($"/api/logistics/profitability/{path}?{Range}");
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
                var body = await response.Content.ReadAsStringAsync();
                Assert.DoesNotContain("10000", body);
                Assert.DoesNotContain("Konya", body);
            }
        }

        // Reddedilen CSV isteği denetim kaydı yazmaz.
        Assert.Empty(await ExportEntriesAsync(s.TenantId, RoutesAuditKey));
    }

    [Fact]
    public async Task Routes_link_to_the_single_active_lane_and_only_count_multiple_ones()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var admin = await LoginAsync(s.Admin);
        await factory.CreateRoleAsync(s.TenantId, [FreightRead, TripsRead, ExpensesRead, LanesRead], Scope.All, s.Reader);
        using var reader = await LoginAsync(s.Reader);
        await CompletedTripAsync(s, manager, [10_000m], 4_000m, [], "Konya", "Mersin");
        var lane = await AddLaneAsync(admin, s.CustomerId, "konya", "MERSİN");
        await AddLaneAsync(admin, s.CustomerId, "Konya", "Mersin", isActive: false);
        await AddLaneAsync(admin, s.CustomerId, "Mersin", "Konya"); // ters yön eşleşmez

        var single = Assert.Single((await RoutesAsync(reader)).Items);
        Assert.Equal((lane.Id, 1), (single.LaneId, single.LaneCount));

        var other = await PostAsync(admin, Parties, new JsonObject { ["name"] = "İkinci müşteri", ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        await AddLaneAsync(admin, other.Id, "Konya", "Mersin");

        var multiple = Assert.Single((await RoutesAsync(reader)).Items);
        Assert.Equal(((Guid?)null, 2), (multiple.LaneId, multiple.LaneCount));
    }

    [Fact]
    public async Task Routes_without_lane_permission_return_no_lane_information()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var admin = await LoginAsync(s.Admin);
        using var reader = await LoginAsync(s.Reader);
        await CompletedTripAsync(s, manager, [10_000m], 4_000m, [], "Konya", "Mersin");
        var lane = await AddLaneAsync(admin, s.CustomerId, "Konya", "Mersin");

        var response = await reader.GetAsync($"/api/logistics/profitability/routes?{Range}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(lane.Id.ToString(), await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        var row = Assert.Single((await RoutesAsync(reader)).Items);
        Assert.Equal(((Guid?)null, 0), (row.LaneId, row.LaneCount));
    }

    [Fact]
    public async Task Routes_never_link_to_a_lane_of_another_tenant()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var managerA = await LoginAsync(a.Manager);
        using var adminB = await LoginAsync(b.Admin);
        await factory.CreateRoleAsync(a.TenantId, [FreightRead, TripsRead, ExpensesRead, LanesRead], Scope.All, a.Reader);
        using var readerA = await LoginAsync(a.Reader);
        await CompletedTripAsync(a, managerA, [10_000m], 4_000m, [], "Konya", "Mersin");
        await AddLaneAsync(adminB, b.CustomerId, "Konya", "Mersin");

        var row = Assert.Single((await RoutesAsync(readerA)).Items);
        Assert.Equal(((Guid?)null, 0), (row.LaneId, row.LaneCount));
    }

    [Fact]
    public async Task Routes_csv_contains_the_route_row_and_writes_an_audit_entry_without_amounts()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var reader = await LoginAsync(s.Reader);
        await CompletedTripAsync(s, manager, [10_000m, 5_000m], 9_000m, [(1_000m, "TRY", "approved")], "Konya", "Mersin");

        var response = await reader.GetAsync($"/api/logistics/profitability/routes/export?{Range}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/csv", response.Content.Headers.ContentType!.ToString(), StringComparison.Ordinal);
        Assert.Equal($"lojistik-karlilik-guzergah-{Iso(Today)}-{Iso(Today.AddDays(10))}.csv", response.Content.Headers.ContentDisposition!.FileName);
        var lines = (await response.Content.ReadAsStringAsync()).Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("originCity,originCountry,destinationCity,destinationCountry,currency,", lines[0], StringComparison.Ordinal);
        Assert.EndsWith(",laneCount,allocatedTripCount,allocatedFreight,allocatedCost,totalMargin,totalMarginPercent", lines[0], StringComparison.Ordinal);
        Assert.Equal("Konya,TR,Mersin,TR,TRY,2,15000.00,1,10000.00,5000.00,33.33,0,0,0,,,5000.00,33.33", lines[1]);

        var entry = Assert.Single(await ExportEntriesAsync(s.TenantId, RoutesAuditKey));
        Assert.Equal(s.Reader.Id, entry.UserId);
        var changes = JsonNode.Parse(entry.Changes)!;
        Assert.Equal(1, changes["count"]!.GetValue<int>());
        Assert.Contains("from=" + Iso(Today), changes["filters"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Contains("allocation=trip", changes["filters"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.DoesNotContain("15000", entry.Changes, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Routes_csv_of_another_tenant_has_no_rows()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var managerA = await LoginAsync(a.Manager);
        using var readerB = await LoginAsync(b.Reader);
        await CompletedTripAsync(a, managerA, [10_000m], 4_000m, [], "Konya", "Mersin");

        var response = await readerB.GetAsync($"/api/logistics/profitability/routes/export?{Range}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Konya", text);
        Assert.Single(text.Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    [Fact]
    public async Task Allocation_parameter_wins_over_the_tenant_setting_and_splits_shared_cost()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var admin = await LoginAsync(s.Admin);
        using var reader = await LoginAsync(s.Reader);
        await SharedTripAsync(s, manager, admin);

        // Parametre ve kayıtlı ayar yokken navlun payı.
        var unset = await CustomersAsync(reader);
        Assert.Equal(("trip", "freight"), (unset.Allocation, unset.DefaultAllocation));
        Assert.Equal([3_000m, 6_000m], unset.Items.Select(r => r.AllocatedCost!.Value).Order());

        await SetSettingAsync(admin, AllocationSetting, "none");
        var none = await CustomersAsync(reader);
        Assert.Equal(("trip", "none"), (none.Allocation, none.DefaultAllocation));
        Assert.All(none.Items, r => Assert.Equal((0, 1, (decimal?)null), (r.AllocatedTripCount, r.UnallocatedTripCount, r.TotalMargin)));

        await SetSettingAsync(admin, AllocationSetting, "freight");
        var configured = await CustomersAsync(reader, "&allocation=");
        Assert.Equal(("trip", "freight"), (configured.Allocation, configured.DefaultAllocation));
        Assert.Equal([3_000m, 6_000m], configured.Items.Select(r => r.AllocatedCost!.Value).Order());
        Assert.All(configured.Items, r => Assert.Equal((1, 0), (r.AllocatedTripCount, r.UnallocatedTripCount)));

        var equal = await CustomersAsync(reader, "&allocation=equal");
        Assert.Equal("equal", equal.Allocation);
        Assert.Equal([4_500m, 4_500m], equal.Items.Select(r => r.AllocatedCost!.Value));
        Assert.Equal("none", (await CustomersAsync(reader, "&allocation=none")).Allocation);

        // Sevkiyatların ağırlığı aynı (12.000 kg): ağırlık payı yarı yarıyadır.
        var weight = await GetOkAsync<RouteProfitabilityDto>(reader, $"/api/logistics/profitability/routes?{Range}&allocation=weight");
        Assert.Equal("weight", weight.Allocation);
        Assert.Equal([4_500m, 4_500m], weight.Items.Select(r => r.AllocatedCost!.Value));

        var csv = await reader.GetAsync($"/api/logistics/profitability/routes/export?{Range}&allocation=equal");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        var entry = Assert.Single(await ExportEntriesAsync(s.TenantId, RoutesAuditKey));
        Assert.Contains("allocation=equal", JsonNode.Parse(entry.Changes)!["filters"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("customers")]
    [InlineData("routes")]
    [InlineData("routes/export")]
    public async Task Invalid_allocation_returns_400_but_403_without_all_permissions(string path)
    {
        var s = await SetUpAsync();
        using var reader = await LoginAsync(s.Reader);
        var url = $"/api/logistics/profitability/{path}?{Range}&allocation=volume";

        Assert.Equal(HttpStatusCode.BadRequest, (await reader.GetAsync(url)).StatusCode);
        foreach (var user in new[] { s.NoFreight, s.NoTrips, s.NoExpenses })
        {
            using var client = await LoginAsync(user);
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(url)).StatusCode);
        }

        Assert.Empty(await ExportEntriesAsync(s.TenantId, RoutesAuditKey));
    }

    [Fact]
    public async Task Allocation_setting_of_one_tenant_does_not_affect_another()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var managerB = await LoginAsync(b.Manager);
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        using var readerB = await LoginAsync(b.Reader);
        await SharedTripAsync(b, managerB, adminB);

        await SetSettingAsync(adminA, AllocationSetting, "equal");

        var report = await CustomersAsync(readerB);
        Assert.Equal(("trip", "freight"), (report.Allocation, report.DefaultAllocation));
        Assert.Equal([3_000m, 6_000m], report.Items.Select(r => r.AllocatedCost!.Value).Order());
    }

    [Fact]
    public async Task Trip_allocation_is_set_on_a_completed_trip_audited_and_wins_over_the_setting()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var admin = await LoginAsync(s.Admin);
        using var reader = await LoginAsync(s.Reader);
        await SharedTripAsync(s, manager, admin);
        RecordResponse trip = await SingleTripAsync(manager);

        // Yardımcı hakedişi SQL ile yazar; kayıt kuralı hakedişte taşıyıcı ister, bu yüzden taşıyıcı da aynı yolla verilir.
        await Sql(s.TenantId, $"UPDATE [logistics].[Trips] SET [CarrierPartyId] = {s.CustomerId} WHERE [Id] = {trip.Id} AND [TenantId] = {s.TenantId}");
        trip = await SingleTripAsync(manager);

        // Genel güncelleme tamamlanmış seferde hâlâ reddedilir.
        var generic = await manager.PutAsJsonAsync($"{Trips}/{trip.Id}", new RecordWriteRequest(new JsonObject { ["costAllocation"] = "equal" }, trip.Version));
        Assert.Equal(HttpStatusCode.Conflict, generic.StatusCode);

        var response = await SetAllocationAsync(manager, trip.Id, "equal", trip.Version);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var updated = (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal("equal", updated.Values["costAllocation"]!.GetValue<string>());
        Assert.Equal("completed", updated.Values["status"]!.GetValue<string>());

        using (var scope = factory.OpenScope(s.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            var entries = await db.AuditLog.Where(a => a.Action == AuditAction.Updated && a.EntityKey == "logistics.trip" && a.RecordId == trip.Id).ToListAsync();
            Assert.Contains(entries, e => e.Changes.Contains("costAllocation", StringComparison.Ordinal));
        }

        // Seferin tipi firma ayarını (navlun payı) ezer; istek parametresi seferi ezer.
        var own = await CustomersAsync(reader);
        Assert.Equal(("trip", "freight"), (own.Allocation, own.DefaultAllocation));
        Assert.Equal([4_500m, 4_500m], own.Items.Select(r => r.AllocatedCost!.Value));
        var forced = await CustomersAsync(reader, "&allocation=freight");
        Assert.Equal(("freight", "freight"), (forced.Allocation, forced.DefaultAllocation));
        Assert.Equal([3_000m, 6_000m], forced.Items.Select(r => r.AllocatedCost!.Value).Order());

        // Boş değer seferin tipini temizler: firma ayarına döner.
        var cleared = await SetAllocationAsync(manager, trip.Id, "", updated.Version);
        Assert.True(cleared.StatusCode == HttpStatusCode.OK, await cleared.Content.ReadAsStringAsync());
        Assert.Null((await cleared.Content.ReadFromJsonAsync<RecordResponse>())!.Values["costAllocation"]);
        Assert.Equal([3_000m, 6_000m], (await CustomersAsync(reader)).Items.Select(r => r.AllocatedCost!.Value).Order());
    }

    [Fact]
    public async Task Trip_allocation_rejects_invalid_value_stale_version_and_cancelled_trip()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        var trip = await CompletedTripAsync(s, manager, [1_000m], null, []);
        trip = await SingleTripAsync(manager);

        var invalid = await SetAllocationAsync(manager, trip.Id, "volume", trip.Version);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Contains("costAllocation", await invalid.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.OK, (await SetAllocationAsync(manager, trip.Id, "weight", trip.Version)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await SetAllocationAsync(manager, trip.Id, "equal", trip.Version)).StatusCode);

        await SetTripAsync(s.TenantId, trip.Id, "cancelled", null, null);
        var current = await SingleTripAsync(manager);
        Assert.Equal(HttpStatusCode.Conflict, (await SetAllocationAsync(manager, trip.Id, "equal", current.Version)).StatusCode);
        Assert.Equal("weight", (await SingleTripAsync(manager)).Values["costAllocation"]!.GetValue<string>());
    }

    [Fact]
    public async Task Trip_allocation_of_another_tenant_is_not_found_and_requires_trip_write_permission()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var managerA = await LoginAsync(a.Manager);
        using var managerB = await LoginAsync(b.Manager);
        using var readerA = await LoginAsync(a.Reader);
        await CompletedTripAsync(a, managerA, [1_000m], null, []);
        var trip = await SingleTripAsync(managerA);

        Assert.Equal(HttpStatusCode.NotFound, (await SetAllocationAsync(managerB, trip.Id, "equal", trip.Version)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetAllocationAsync(readerA, trip.Id, "equal", trip.Version)).StatusCode);
        Assert.Null((await SingleTripAsync(managerA)).Values["costAllocation"]);
    }

    [Fact]
    public async Task Trip_allocation_is_not_found_outside_the_users_company_scope()
    {
        var s = await SetUpAsync();
        var second = await factory.CreateCompanyAsync(s.TenantId, "İkinci Şirket");
        var first = await factory.CreateCompanyAsync(s.TenantId, "Ana Şirket", isDefault: true);
        await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(s.Manager.Id, s.TenantId), first.Id);
        var secondCompanyUser = s.Unassigned;
        await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(secondCompanyUser.Id, s.TenantId), second.Id);
        await factory.CreateRoleAsync(s.TenantId, [TripsRead, TripsWrite], Scope.All, secondCompanyUser);
        using var manager = await LoginAsync(s.Manager);
        using var outsider = await LoginAsync(secondCompanyUser);
        await CompletedTripAsync(s, manager, [1_000m], null, []);
        var trip = await SingleTripAsync(manager);

        // Aynı üye kendi şirketinin seferinde tipi değiştirebilir: ret izin eksikliğinden değil, şirket kapsamındandır.
        var own = await PostAsync(outsider, Trips, new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });
        Assert.Equal(HttpStatusCode.OK, (await SetAllocationAsync(outsider, own.Id, "weight", own.Version)).StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await SetAllocationAsync(outsider, trip.Id, "equal", trip.Version)).StatusCode);
        var unchanged = await GetOkAsync<RecordResponse>(manager, $"{Trips}/{trip.Id}");
        Assert.Null(unchanged.Values["costAllocation"]);
        Assert.Equal(trip.Version, unchanged.Version);
    }

    [Theory]
    [InlineData("customers")]
    [InlineData("routes")]
    [InlineData("routes/export")]
    public async Task Trip_is_not_a_valid_report_allocation_parameter(string path)
    {
        var s = await SetUpAsync();
        using var reader = await LoginAsync(s.Reader);

        var response = await reader.GetAsync($"/api/logistics/profitability/{path}?{Range}&allocation=trip");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await ExportEntriesAsync(s.TenantId, RoutesAuditKey));
    }

    // --- yardımcılar ---

    private static Task<HttpResponseMessage> SetAllocationAsync(HttpClient client, Guid tripId, string? value, long version) =>
        client.PutAsJsonAsync($"/api/logistics/trips/{tripId}/cost-allocation", new SetTripCostAllocationRequest(value, version));

    private static async Task<RecordResponse> SingleTripAsync(HttpClient client)
    {
        var page = await GetOkAsync<JsonObject>(client, Trips);
        Guid id = Guid.Parse(Assert.Single(page["items"]!.AsArray())!["id"]!.GetValue<string>());
        return await GetOkAsync<RecordResponse>(client, $"{Trips}/{id}");
    }

    private const string AllocationSetting = "logistics.profitability.cost-allocation";

    private static Task<CustomerProfitabilityDto> CustomersAsync(HttpClient client, string extra = "") =>
        GetOkAsync<CustomerProfitabilityDto>(client, $"/api/logistics/profitability/customers?{Range}{extra}");

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    // İki müşterili ve iki güzergâhlı tamamlanmış sefer: navlun 10.000 ve 5.000, maliyet 9.000.
    private async Task SharedTripAsync(Setup s, HttpClient manager, HttpClient admin)
    {
        currentTenant = s.TenantId;
        var other = await PostAsync(admin, Parties, new JsonObject { ["name"] = "İkinci müşteri", ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        var trip = await PostAsync(manager, Trips, new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });
        Guid first = await AddShipmentAsync(s, manager, trip.Id);
        await SetShipmentAsync(s.TenantId, first, 10_000m, "TRY", "delivered");
        Guid second = await AddShipmentAsync(s with { CustomerId = other.Id }, manager, trip.Id, deliveryCity: "Bursa");
        await SetShipmentAsync(s.TenantId, second, 5_000m, "TRY", "delivered");
        await SetTripAsync(s.TenantId, trip.Id, "completed", 9_000m, "TRY");
    }

    private static Task<RecordResponse> AddLaneAsync(HttpClient client, Guid partyId, string originCity, string destinationCity, bool isActive = true) =>
        PostAsync(client, Lanes, new JsonObject
        {
            ["partyId"] = partyId.ToString(), ["role"] = "customer", ["originCity"] = originCity, ["destinationCity"] = destinationCity, ["isActive"] = isActive,
        });

    private static Task<RouteProfitabilityDto> RoutesAsync(HttpClient client) =>
        GetOkAsync<RouteProfitabilityDto>(client, $"/api/logistics/profitability/routes?{Range}");

    private async Task<List<Modulix.Infrastructure.Records.AuditLogEntry>> ExportEntriesAsync(Guid tenantId, string entityKey = AuditKey)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.AuditLog.Where(a => a.Action == AuditAction.Exported && a.EntityKey == entityKey).ToListAsync();
    }

    private async Task Sql(Guid tenantId, FormattableString sql)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.Database.ExecuteSqlInterpolatedAsync(sql));
    }

    // Tamamlanmış sefer iş akışıyla çok adım istediği için durum ve tutarlar doğrudan veritabanında ayarlanır (tenant süzgeçli).
    private Task SetTripAsync(Guid tenantId, Guid tripId, string status, decimal? settlement, string? currency) =>
        Sql(tenantId, $"UPDATE [logistics].[Trips] SET [Status] = {status}, [SettlementAmount] = {settlement}, [SettlementCurrency] = {currency} WHERE [Id] = {tripId} AND [TenantId] = {tenantId}");

    private Task SetShipmentAsync(Guid tenantId, Guid shipmentId, decimal? amount, string? currency, string status) =>
        Sql(tenantId, $"UPDATE [logistics].[Shipments] SET [FreightAmount] = {amount}, [FreightCurrency] = {currency}, [Status] = {status} WHERE [Id] = {shipmentId} AND [TenantId] = {tenantId}");

    private Task SetExpenseStatusAsync(Guid tenantId, Guid expenseId, string status) =>
        Sql(tenantId, $"UPDATE [logistics].[TripExpenses] SET [Status] = {status} WHERE [Id] = {expenseId} AND [TenantId] = {tenantId}");

    private async Task AddExpenseAsync(HttpClient manager, Guid tripId, decimal amount, string currency, string status)
    {
        var expense = await PostAsync(manager, Expenses, new JsonObject
        {
            ["tripId"] = tripId.ToString(), ["kindKey"] = "Toll", ["description"] = "Köprü", ["expenseDate"] = Iso(Today), ["amount"] = amount, ["currency"] = currency,
        });
        if (status != "pending")
        {
            await SetExpenseStatusAsync(currentTenant, expense.Id, status);
        }
    }

    private Guid currentTenant;

    private async Task<Guid> AddShipmentAsync(Setup s, HttpClient manager, Guid tripId, string pickupCity = "Ankara", string deliveryCity = "İzmir")
    {
        var request = await PostAsync(manager, Requests, new JsonObject
        {
            ["customerPartyId"] = s.CustomerId.ToString(),
            ["pickupCity"] = pickupCity,
            ["deliveryCity"] = deliveryCity,
            ["pickupDate"] = Iso(Today.AddDays(1)),
            ["cargoDescription"] = "24 palet gıda",
            ["weightKg"] = 12_000,
        });
        var approved = await ActAsync(manager, "requests", request, "approve");
        var shipmentId = Guid.Parse(approved.Values["shipmentId"]!.GetValue<string>());
        var shipment = (await manager.GetFromJsonAsync<RecordResponse>($"{Shipments}/{shipmentId}"))!;
        var assigned = await manager.PostAsJsonAsync($"/api/logistics/trips/{tripId}/shipments", new AssignShipmentRequest(shipment.Id));
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        return shipmentId;
    }

    /// <summary>Tamamlanmış sefer kurar: sevkiyatlar atanır, navlunlar ve hakediş SQL ile yazılır, masraflar onay durumuyla eklenir.</summary>
    private async Task<RecordResponse> CompletedTripAsync(Setup s, HttpClient manager, decimal[] freights, decimal? settlement, (decimal Amount, string Currency, string Status)[] expenses, string pickupCity = "Ankara", string deliveryCity = "İzmir")
    {
        currentTenant = s.TenantId;
        var trip = await PostAsync(manager, Trips, new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });
        foreach (decimal freight in freights)
        {
            Guid shipmentId = await AddShipmentAsync(s, manager, trip.Id, pickupCity, deliveryCity);
            await SetShipmentAsync(s.TenantId, shipmentId, freight, "TRY", "delivered");
        }

        foreach (var expense in expenses)
        {
            await AddExpenseAsync(manager, trip.Id, expense.Amount, expense.Currency, expense.Status);
        }

        await SetTripAsync(s.TenantId, trip.Id, "completed", settlement, settlement is null ? null : "TRY");
        return trip;
    }

    private sealed record Setup(Guid TenantId, Guid CustomerId, string CustomerName, ModulixUser Admin, ModulixUser Manager, ModulixUser Reader, ModulixUser NoFreight, ModulixUser NoTrips, ModulixUser NoExpenses, ModulixUser Unassigned);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var manager = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var noFreight = await factory.CreateUserAsync(tenant);
        var noTrips = await factory.CreateUserAsync(tenant);
        var noExpenses = await factory.CreateUserAsync(tenant);
        var unassigned = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, [RequestsRead, RequestsWrite, RequestsApprove, ShipmentsRead, ShipmentsWrite, TripsRead, TripsWrite, ExpensesRead, ExpensesWrite], Scope.All, manager);
        await factory.CreateRoleAsync(tenant.Id, [FreightRead, TripsRead, ExpensesRead], Scope.All, reader);
        await factory.CreateRoleAsync(tenant.Id, [TripsRead, ExpensesRead], Scope.All, noFreight);
        await factory.CreateRoleAsync(tenant.Id, [FreightRead, ExpensesRead], Scope.All, noTrips);
        await factory.CreateRoleAsync(tenant.Id, [FreightRead, TripsRead], Scope.All, noExpenses);

        using var adminClient = await LoginAsync(admin);
        string name = $"Müşteri {Guid.NewGuid():N}"[..20];
        var customer = await PostAsync(adminClient, Parties, new JsonObject { ["name"] = name, ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        return new Setup(tenant.Id, customer.Id, name, admin, manager, reader, noFreight, noTrips, noExpenses, unassigned);
    }

    private static Task<TripProfitabilityDto> TripsAsync(HttpClient client, string query) =>
        GetOkAsync<TripProfitabilityDto>(client, $"/api/logistics/profitability/trips?{query}");

    private static async Task<T> GetOkAsync<T>(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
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
