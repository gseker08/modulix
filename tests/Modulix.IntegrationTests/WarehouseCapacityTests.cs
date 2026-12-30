using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using Modulix.Shared.Warehouse;
using static Modulix.Modules.Warehouse.WarehouseModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Depo lokasyon kapasitesi: doğrulama, aşan giriş ve transferin reddi, eşzamanlı giriş, kullanım ucu, alt ağaca uygulama, pano yüzdesi,
/// tenant izolasyonu, yetki ve salt okunur lisans.
/// </summary>
public class WarehouseCapacityTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Facilities = "/api/records/warehouse.facility";
    private const string Locations = "/api/records/warehouse.location";
    private const string Items = "/api/records/warehouse.stock-item";
    private const string Movements = "/api/records/warehouse.stock-movement";
    private const string Usage = "/api/warehouse/locations/usage";

    [Fact]
    public async Task Receipts_and_transfers_over_capacity_are_rejected_and_usage_and_dashboard_report_occupancy()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var w = await WorldAsync(admin);
        await PutAsync(admin, Locations, await GetRecordAsync(admin, w.A), new JsonObject { ["palletCapacity"] = 2, ["weightCapacityKg"] = 100 });
        await PutAsync(admin, Locations, await GetRecordAsync(admin, w.B), new JsonObject { ["weightCapacityKg"] = 10 });

        // 2 kg/birim, 10 birim/palet: 50 birim ağırlık sınırına eşit (kabul) ama 5 palet; 20 birim iki palet.
        await RejectAsync(admin, Move("Receipt", w.Lot, to: w.A, quantity: 50), "palet");
        await PostAsync(admin, Movements, Move("Receipt", w.Lot, to: w.A, quantity: 20));
        await RejectAsync(admin, Move("Receipt", w.Lot, to: w.A, quantity: 1), "palet");

        // Transferde hedefin sınırı geçerlidir; çıkış ve ölçüsü olmayan kart denetlenmez.
        await RejectAsync(admin, Move("Transfer", w.Lot, from: w.A, to: w.B, quantity: 6), "ağırlık");
        await PostAsync(admin, Movements, Move("Transfer", w.Lot, from: w.A, to: w.B, quantity: 5));
        await PostAsync(admin, Movements, Move("Issue", w.Lot, from: w.A, quantity: 5));
        await PostAsync(admin, Movements, Move("Receipt", w.PlainLot, to: w.B, quantity: 1000));

        var usage = await UsageAsync(admin, w.A, w.B, w.C);
        var a = usage.Single(u => u.LocationId == w.A);
        Assert.Equal((2m, 1m, 20m, 50m, true, false), (a.PalletCapacity, a.PalletsUsed, a.WeightUsedKg, a.UsagePercent, a.Occupied, a.MissingMeasure));
        var b = usage.Single(u => u.LocationId == w.B);
        Assert.Equal((10m, 100m, true), (b.WeightUsedKg, b.UsagePercent, b.MissingMeasure));
        var c = usage.Single(u => u.LocationId == w.C);
        Assert.Equal(((decimal?)null, false), (c.UsagePercent, c.Occupied));

        // Kapasite kullanımın altına düşürülebilir; doluluk %100'ü aşar. Tesis: ağırlık (20+10)/(100+5), palet 1/2; en büyüğü palet.
        await PutAsync(admin, Locations, await GetRecordAsync(admin, w.B), new JsonObject { ["weightCapacityKg"] = 5 });
        Assert.Equal(200m, (await UsageAsync(admin, w.B)).Single().UsagePercent);
        var dash = (await admin.GetFromJsonAsync<WarehouseDashboardDto>("/api/warehouse/dashboard"))!;
        var row = Assert.Single(dash.Occupancy!.ByFacility);
        Assert.Equal((3, 2, 50m), (row.Locations, row.Occupied, row.UsagePercent));

        // Ters kayıt denetlenmez; denetim kapatılınca aşan giriş kabul edilir.
        var issue = await PostAsync(admin, Movements, Move("Issue", w.Lot, from: w.B, quantity: 1));
        await PostAsync(admin, Movements, new JsonObject { ["typeKey"] = "Correction", ["reversesMovementId"] = issue.Id.ToString() });
        var facility = (await admin.GetFromJsonAsync<RecordResponse>($"{Facilities}/{w.Facility}"))!;
        Assert.True(facility.Values["enforceCapacity"]!.GetValue<bool>());
        await PutAsync(admin, Facilities, facility, new JsonObject { ["enforceCapacity"] = false });
        await PostAsync(admin, Movements, Move("Receipt", w.Lot, to: w.A, quantity: 500));
    }

    [Fact]
    public async Task Concurrent_receipts_of_different_lots_cannot_exceed_the_limit()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var w = await WorldAsync(admin);
        await PutAsync(admin, Locations, await GetRecordAsync(admin, w.A), new JsonObject { ["weightCapacityKg"] = 20 });

        var responses = await Task.WhenAll(new[] { w.Lot, w.SecondLot, w.Lot, w.SecondLot }
            .Select(lot => admin.PostAsJsonAsync(Movements, new RecordWriteRequest(Move("Receipt", lot, to: w.A, quantity: 10)))));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Created);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Created),
            r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Conflict, HttpStatusCode.UnprocessableEntity }));
        Assert.Equal(100m, (await UsageAsync(admin, w.A)).Single().UsagePercent);
    }

    [Fact]
    public async Task Capacity_and_unit_measures_are_validated()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var w = await WorldAsync(admin);
        var location = await GetRecordAsync(admin, w.A);

        foreach (var field in new[] { "palletCapacity", "weightCapacityKg", "volumeCapacityM3" })
        {
            foreach (var bad in new[] { 0m, -1m, 1.0001m })
            {
                var response = await admin.PutAsJsonAsync($"{Locations}/{w.A}", new RecordWriteRequest(new JsonObject { [field] = bad }, location.Version));
                Assert.Contains(field, (await ProblemAsync(response)).Errors.Keys);
            }
        }

        foreach (var field in new[] { "unitWeightKg", "unitVolumeM3", "unitsPerPallet" })
        {
            var response = await admin.PostAsJsonAsync(Items, new RecordWriteRequest(new JsonObject { ["code"] = $"X-{field}", ["name"] = "Hatalı", [field] = 0 }));
            Assert.Contains(field, (await ProblemAsync(response)).Errors.Keys);
        }

        var tiny = await PostAsync(admin, Items, new JsonObject { ["code"] = $"KUCUK-{w.Suffix}", ["name"] = "Küçük", ["unitVolumeM3"] = 0.000001m });
        Assert.Equal(0.000001m, tiny.Values["unitVolumeM3"]!.GetValue<decimal>());

        var apply = await admin.PutAsJsonAsync($"/api/warehouse/locations/{w.A}/capacity", new WarehouseCapacityApplyRequest(0, null, null, location.Version));
        Assert.Contains("palletCapacity", (await ProblemAsync(apply)).Errors.Keys);
        var tooMany = await admin.GetAsync($"{Usage}?{string.Join('&', Enumerable.Range(0, 101).Select(_ => $"ids={Guid.NewGuid()}"))}");
        Assert.Contains("ids", (await ProblemAsync(tooMany)).Errors.Keys);
    }

    [Fact]
    public async Task Capacity_is_applied_to_the_whole_subtree_with_version_check_and_audit()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var w = await WorldAsync(admin);
        await PostAsync(admin, "/api/records/warehouse.location-level", Level(w.Facility, 2, "kat"));
        var child = await PostAsync(admin, Locations, new JsonObject { ["facilityId"] = w.Facility.ToString(), ["parentId"] = w.A.ToString(), ["value"] = "1" });
        var url = $"/api/warehouse/locations/{w.A}/capacity";
        var root = await GetRecordAsync(admin, w.A);

        Assert.Equal((HttpStatusCode)428, (await admin.PutAsJsonAsync(url, new WarehouseCapacityApplyRequest(1, null, null, null))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync(url, new WarehouseCapacityApplyRequest(1, null, null, root.Version + 5))).StatusCode);

        var applied = await admin.PutAsJsonAsync(url, new WarehouseCapacityApplyRequest(3, 250.5m, null, root.Version));
        Assert.True(applied.StatusCode == HttpStatusCode.OK, await applied.Content.ReadAsStringAsync());
        Assert.Equal(new WarehouseCapacityApplyResult(2, 2), await applied.Content.ReadFromJsonAsync<WarehouseCapacityApplyResult>());
        var updated = await GetRecordAsync(admin, child.Id);
        Assert.Equal((3m, 250.5m), (updated.Values["palletCapacity"]!.GetValue<decimal>(), updated.Values["weightCapacityKg"]!.GetValue<decimal>()));
        Assert.Null((await GetRecordAsync(admin, w.B)).Values["palletCapacity"]);
        Assert.Equal(2, await factory.ScalarAsync<int>(s.TenantId,
            "SELECT COUNT(DISTINCT [RecordId]) FROM [core].[AuditLog] WHERE [EntityKey] = 'warehouse.location' AND [RecordId] IN (@a, @b) AND [Changes] LIKE '%palletCapacity%';",
            ("@a", w.A), ("@b", child.Id)));

        // Boş değer temizler.
        root = await GetRecordAsync(admin, w.A);
        var cleared = await admin.PutAsJsonAsync(url, new WarehouseCapacityApplyRequest(null, null, null, root.Version));
        Assert.Equal(HttpStatusCode.OK, cleared.StatusCode);
        Assert.Null((await GetRecordAsync(admin, child.Id)).Values["weightCapacityKg"]);
    }

    [Fact]
    public async Task Volume_limit_counts_all_lots_and_a_transfer_follows_the_target_facility()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var source = await WorldAsync(admin);
        var target = await WorldAsync(admin);
        var bulky = await PostAsync(admin, Items, new JsonObject { ["code"] = $"HCM-{source.Suffix}", ["name"] = "Hacimli", ["unitVolumeM3"] = 0.5m });
        var owner = await PostAsync(admin, "/api/records/core.party", new JsonObject
        {
            ["name"] = $"Hacim maliki {source.Suffix}", ["taxNumber"] = Guid.NewGuid().ToString("N")[..10],
        });
        async Task<Guid> Lot(string no) => (await PostAsync(admin, "/api/records/warehouse.lot", new JsonObject
        {
            ["lotNo"] = $"{no}-{source.Suffix}", ["stockItemId"] = bulky.Id.ToString(), ["ownerPartyId"] = owner.Id.ToString(),
        })).Id;
        var first = await Lot("H1");
        var second = await Lot("H2");
        await PutAsync(admin, Locations, await GetRecordAsync(admin, target.A), new JsonObject { ["volumeCapacityM3"] = 5 });

        // Hedefteki bütün partiler toplanır: 3 m³ + 2,5 m³ sınırı aşar, 3 m³ + 2 m³ sınıra eşittir.
        await PostAsync(admin, Movements, Move("Receipt", first, to: target.A, quantity: 6));
        await RejectAsync(admin, Move("Receipt", second, to: target.A, quantity: 5), "hacim");
        await PostAsync(admin, Movements, Move("Receipt", second, to: target.A, quantity: 4));

        // Tesisler arası transferde kaynağın değil hedef tesisin ayarı geçerlidir.
        await PostAsync(admin, Movements, Move("Receipt", first, to: source.A, quantity: 2));
        var from = (await admin.GetFromJsonAsync<RecordResponse>($"{Facilities}/{source.Facility}"))!;
        await PutAsync(admin, Facilities, from, new JsonObject { ["enforceCapacity"] = false });
        await RejectAsync(admin, Move("Transfer", first, from: source.A, to: target.A, quantity: 1), "hacim");
        var to = (await admin.GetFromJsonAsync<RecordResponse>($"{Facilities}/{target.Facility}"))!;
        await PutAsync(admin, Facilities, to, new JsonObject { ["enforceCapacity"] = false });
        await PostAsync(admin, Movements, Move("Transfer", first, from: source.A, to: target.A, quantity: 1));

        // Kapasitesi tanımsız lokasyon: yüzde yok, stok varsa dolu.
        var plain = (await UsageAsync(admin, source.A)).Single();
        Assert.Equal(((decimal?)null, true), (plain.UsagePercent, plain.Occupied));
    }

    [Fact]
    public async Task Subtree_apply_leaves_other_facilities_alone_and_rejects_more_than_500_nodes()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var w = await WorldAsync(admin);
        var other = await WorldAsync(admin);
        await PostAsync(admin, "/api/records/warehouse.location-level", Level(w.Facility, 2, "kat"));
        var child = await PostAsync(admin, Locations, new JsonObject { ["facilityId"] = w.Facility.ToString(), ["parentId"] = w.A.ToString(), ["value"] = "1" });
        var url = $"/api/warehouse/locations/{w.A}/capacity";

        var root = await GetRecordAsync(admin, w.A);
        var applied = await admin.PutAsJsonAsync(url, new WarehouseCapacityApplyRequest(null, 100, null, root.Version));
        Assert.Equal(HttpStatusCode.OK, applied.StatusCode);
        Assert.Null((await GetRecordAsync(admin, other.A)).Values["weightCapacityKg"]);

        // Geçersiz tek değer üçünü birden reddeder.
        root = await GetRecordAsync(admin, w.A);
        var invalid = await admin.PutAsJsonAsync(url, new WarehouseCapacityApplyRequest(2, -1, null, root.Version));
        Assert.Contains("weightCapacityKg", (await ProblemAsync(invalid)).Errors.Keys);
        Assert.Null((await GetRecordAsync(admin, child.Id)).Values["palletCapacity"]);

        // Kök + var olan alt düğüm + 499 kopya = 501 düğüm.
        var count = await factory.ScalarAsync<int>(s.TenantId,
            """
            SELECT TOP 0 * INTO #n FROM [warehouse].[Locations];
            INSERT INTO #n SELECT l.* FROM [warehouse].[Locations] l
                CROSS JOIN (SELECT TOP (499) 1 AS [x] FROM sys.all_objects) AS copies WHERE l.[Id] = @child;
            UPDATE #n SET [Id] = NEWID();
            UPDATE #n SET [Value] = LEFT(CONVERT(nvarchar(36), [Id]), 8), [Code] = CONVERT(nvarchar(36), [Id]),
                [Path] = CONCAT(@rootPath, LOWER(CONVERT(nvarchar(36), [Id])), '/');
            INSERT INTO [warehouse].[Locations] SELECT * FROM #n;
            SELECT COUNT(*) FROM [warehouse].[Locations] WHERE [Path] LIKE CONCAT(@rootPath, '%');
            """,
            ("@child", child.Id), ("@rootPath", $"/{w.A}/"));
        Assert.Equal(501, count);
        var tooLarge = await admin.PutAsJsonAsync(url, new WarehouseCapacityApplyRequest(null, 50, null, root.Version));
        Assert.Contains("id", (await ProblemAsync(tooLarge)).Errors.Keys);
        Assert.Equal(100m, (await GetRecordAsync(admin, w.A)).Values["weightCapacityKg"]!.GetValue<decimal>());
    }

    [Fact]
    public async Task Parent_node_capacity_covers_only_its_own_stock_and_facility_percent_uses_leaves()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var w = await WorldAsync(admin);
        await PostAsync(admin, Movements, Move("Receipt", w.Lot, to: w.A, quantity: 40));
        await PostAsync(admin, "/api/records/warehouse.location-level", Level(w.Facility, 2, "kat"));
        var child = await PostAsync(admin, Locations, new JsonObject { ["facilityId"] = w.Facility.ToString(), ["parentId"] = w.A.ToString(), ["value"] = "1" });
        await PutAsync(admin, Locations, await GetRecordAsync(admin, w.A), new JsonObject { ["weightCapacityKg"] = 100 });
        await PutAsync(admin, Locations, await GetRecordAsync(admin, child.Id), new JsonObject { ["weightCapacityKg"] = 100 });
        await PostAsync(admin, Movements, Move("Receipt", w.Lot, to: child.Id, quantity: 10));

        var usage = await UsageAsync(admin, w.A, child.Id);
        Assert.Equal(80m, usage.Single(u => u.LocationId == w.A).UsagePercent);
        Assert.Equal(20m, usage.Single(u => u.LocationId == child.Id).UsagePercent);
        var dash = (await admin.GetFromJsonAsync<WarehouseDashboardDto>("/api/warehouse/dashboard"))!;
        Assert.Equal(20m, Assert.Single(dash.Occupancy!.ByFacility).UsagePercent);
    }

    [Fact]
    public async Task Another_tenants_locations_are_invisible_to_usage_apply_and_dashboard()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var w = await WorldAsync(adminA);
        await PutAsync(adminA, Locations, await GetRecordAsync(adminA, w.A), new JsonObject { ["weightCapacityKg"] = 100 });
        var version = (await GetRecordAsync(adminA, w.A)).Version;

        Assert.Empty(await UsageAsync(adminB, w.A, w.B));
        Assert.Equal(HttpStatusCode.NotFound,
            (await adminB.PutAsJsonAsync($"/api/warehouse/locations/{w.A}/capacity", new WarehouseCapacityApplyRequest(1, 1, 1, version))).StatusCode);
        Assert.Empty((await adminB.GetFromJsonAsync<WarehouseDashboardDto>("/api/warehouse/dashboard"))!.Occupancy!.ByFacility);
        Assert.Equal(version, (await GetRecordAsync(adminA, w.A)).Version);
    }

    [Fact]
    public async Task Usage_and_apply_need_their_permissions_and_a_writable_license()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var w = await WorldAsync(admin);
        var version = (await GetRecordAsync(admin, w.A)).Version;
        var url = $"/api/warehouse/locations/{w.A}/capacity";
        var request = new WarehouseCapacityApplyRequest(1, null, null, version);

        using var reader = await LoginAsync(s.LocationsReader);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.GetAsync($"{Usage}?ids={w.A}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync(url, request)).StatusCode);
        var location = await GetRecordAsync(admin, w.A);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{Locations}/{w.A}",
            new RecordWriteRequest(new JsonObject { ["palletCapacity"] = 1 }, location.Version))).StatusCode);
        var facility = (await admin.GetFromJsonAsync<RecordResponse>($"{Facilities}/{w.Facility}"))!;
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{Facilities}/{w.Facility}",
            new RecordWriteRequest(new JsonObject { ["enforceCapacity"] = false }, facility.Version))).StatusCode);

        // Lokasyon okuma izni olmadan hareket okuma izni de yetmez.
        await factory.CreateRoleAsync(s.TenantId, [MovementsRead], Scope.All, s.LocationsReader);
        using var movementsOnly = await LoginAsync(s.LocationsReader);
        Assert.Equal(HttpStatusCode.Forbidden, (await movementsOnly.GetAsync($"{Usage}?ids={w.A}")).StatusCode);
        using var anonymous = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"{Usage}?ids={w.A}")).StatusCode);

        await factory.SetEntitlementEndAsync(s.TenantId, "warehouse", DateTimeOffset.UtcNow.AddDays(-400));
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsJsonAsync(url, request)).StatusCode);
        // Salt okunur: okuma sürer, yalnız yazma reddedilir.
        Assert.Single(await UsageAsync(admin, w.A));
    }

    [Fact]
    public async Task Hidden_capacity_fields_and_unit_measures_are_not_revealed()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var w = await WorldAsync(admin);
        await PutAsync(admin, Locations, await GetRecordAsync(admin, w.A), new JsonObject { ["palletCapacity"] = 4, ["weightCapacityKg"] = 100 });
        await PostAsync(admin, Movements, Move("Receipt", w.Lot, to: w.A, quantity: 20));
        var version = (await GetRecordAsync(admin, w.A)).Version;

        // Depo bugün hassas alan bildirmiyor; kural boru hattının sahte alan yetkisiyle sınanır.
        await using (var host = HiddenHost("warehouse.location", "palletCapacity", "weightCapacityKg", "volumeCapacityM3"))
        {
            using var client = await LoginAsync(host, s.Admin);
            var usage = (await UsageAsync(client, w.A)).Single();
            Assert.Equal(((decimal?)null, (decimal?)null, (decimal?)null, true), (usage.PalletCapacity, usage.WeightCapacityKg, usage.UsagePercent, usage.Occupied));
            var dash = (await client.GetFromJsonAsync<WarehouseDashboardDto>("/api/warehouse/dashboard"))!;
            Assert.Null(Assert.Single(dash.Occupancy!.ByFacility).UsagePercent);
            var apply = await client.PutAsJsonAsync($"/api/warehouse/locations/{w.A}/capacity", new WarehouseCapacityApplyRequest(1, 1, 1, version));
            Assert.Equal(HttpStatusCode.Forbidden, apply.StatusCode);
        }

        await using (var host = HiddenHost("warehouse.stock-item", "unitWeightKg"))
        {
            using var client = await LoginAsync(host, s.Admin);
            var usage = (await UsageAsync(client, w.A)).Single();
            Assert.Equal((2m, (decimal?)null, (decimal?)null, true), (usage.PalletsUsed, usage.WeightUsedKg, usage.UsagePercent, usage.Occupied));
            var dash = (await client.GetFromJsonAsync<WarehouseDashboardDto>("/api/warehouse/dashboard"))!;
            Assert.Null(Assert.Single(dash.Occupancy!.ByFacility).UsagePercent);
        }

        // Stok kartı okuma izni olmayan kullanıcıya hiçbir ölçünün kullanımı dönmez.
        await factory.CreateRoleAsync(s.TenantId, [LocationsRead, MovementsRead, FacilitiesRead], Scope.All, s.LocationsReader);
        using var reader = await LoginAsync(s.LocationsReader);
        var seen = (await UsageAsync(reader, w.A)).Single();
        Assert.Equal(((decimal?)null, (decimal?)null, (decimal?)null, true), (seen.PalletsUsed, seen.WeightUsedKg, seen.UsagePercent, seen.Occupied));
        Assert.Equal(4m, seen.PalletCapacity);
        var readerDash = (await reader.GetFromJsonAsync<WarehouseDashboardDto>("/api/warehouse/dashboard"))!;
        Assert.Null(Assert.Single(readerDash.Occupancy!.ByFacility).UsagePercent);
    }

    private WebApplicationFactory<Program> HiddenHost(string entityKey, params string[] fields) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<IFieldAccessService>(_ => new HiddenFields(entityKey, fields))));

    private static async Task<HttpClient> LoginAsync(WebApplicationFactory<Program> host, ModulixUser user)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private sealed class HiddenFields(string entity, string[] fields) : IFieldAccessService
    {
        public Task<IReadOnlySet<string>> GetHiddenFieldsAsync(TenantContext tenant, string entityKey, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<string>>(entityKey == entity ? new HashSet<string>(fields) : new HashSet<string>());
    }

    private sealed record World(Guid Facility, Guid A, Guid B, Guid C, Guid Lot, Guid SecondLot, Guid PlainLot, string Suffix);

    private static JsonObject Level(Guid facility, int position, string key) => new()
    {
        ["facilityId"] = facility.ToString(), ["position"] = position, ["key"] = key, ["name"] = key,
        ["characterSet"] = "alphanumeric", ["minLength"] = 1, ["maxLength"] = 8,
    };

    /// <summary>Üç kök lokasyonlu bir tesis; ölçülü bir kart (2 kg, 10 birim/palet) için iki parti ve ölçüsüz kart için bir parti.</summary>
    private static async Task<World> WorldAsync(HttpClient admin)
    {
        var suffix = Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var facility = await PostAsync(admin, Facilities, new JsonObject { ["code"] = $"K{suffix}", ["name"] = "Kapasite tesisi" });
        await PostAsync(admin, "/api/records/warehouse.location-level", Level(facility.Id, 1, "goz"));
        async Task<Guid> Location(string value) =>
            (await PostAsync(admin, Locations, new JsonObject { ["facilityId"] = facility.Id.ToString(), ["value"] = value })).Id;
        var a = await Location("A1");
        var b = await Location("B1");
        var c = await Location("C1");

        var measured = await PostAsync(admin, Items, new JsonObject
        {
            ["code"] = $"OLCU-{suffix}", ["name"] = "Ölçülü", ["unitWeightKg"] = 2, ["unitsPerPallet"] = 10,
        });
        var plain = await PostAsync(admin, Items, new JsonObject { ["code"] = $"DUZ-{suffix}", ["name"] = "Ölçüsüz" });
        var owner = await PostAsync(admin, "/api/records/core.party", new JsonObject
        {
            ["name"] = $"Malik {suffix}", ["taxNumber"] = Guid.NewGuid().ToString("N")[..10],
        });
        async Task<Guid> Lot(string no, Guid item) => (await PostAsync(admin, "/api/records/warehouse.lot", new JsonObject
        {
            ["lotNo"] = $"{no}-{suffix}", ["stockItemId"] = item.ToString(), ["ownerPartyId"] = owner.Id.ToString(),
        })).Id;

        return new World(facility.Id, a, b, c, await Lot("L1", measured.Id), await Lot("L2", measured.Id), await Lot("L3", plain.Id), suffix);
    }

    private static JsonObject Move(string type, Guid lot, Guid? from = null, Guid? to = null, decimal? quantity = null)
    {
        var values = new JsonObject { ["typeKey"] = type, ["lotId"] = lot.ToString() };
        if (from is { } f) { values["fromLocationId"] = f.ToString(); }
        if (to is { } t) { values["toLocationId"] = t.ToString(); }
        if (quantity is { } q) { values["quantity"] = q; }
        return values;
    }

    private static async Task RejectAsync(HttpClient client, JsonObject movement, string measure)
    {
        var problem = await ProblemAsync(await client.PostAsJsonAsync(Movements, new RecordWriteRequest(movement)));
        Assert.Contains(problem.Errors["quantity"], m => m.Contains(measure, StringComparison.Ordinal));
    }

    private static async Task<ValidationProblemDetails> ProblemAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }

    private static async Task<List<WarehouseLocationUsageDto>> UsageAsync(HttpClient client, params Guid[] ids)
    {
        var response = await client.GetAsync($"{Usage}?{string.Join('&', ids.Select(i => $"ids={i}"))}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<List<WarehouseLocationUsageDto>>())!;
    }

    private static async Task<RecordResponse> GetRecordAsync(HttpClient client, Guid location) =>
        (await client.GetFromJsonAsync<RecordResponse>($"{Locations}/{location}"))!;

    private sealed record Setup(Guid TenantId, ModulixUser Admin, ModulixUser LocationsReader);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "warehouse", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, [LocationsRead], Scope.All, reader);
        return new Setup(tenant.Id, admin, reader);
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

    private static async Task<RecordResponse> PutAsync(HttpClient client, string url, RecordResponse record, JsonObject values)
    {
        var response = await client.PutAsJsonAsync($"{url}/{record.Id}", new RecordWriteRequest(values, record.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
