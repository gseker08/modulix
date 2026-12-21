using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0038 dilim 3: güzergâh tarifesi ve marj önizlemesi. Mutlu yol (marj, ardışık dönem, geçmiş gün, nedenler, pasif taşıyıcı),
/// doğrulama (tutar, tarih, para birimi, birim, çakışma, silme engeli), tenant izolasyonu, yetki (tutar hassas alandır; marj üç izin ister),
/// eşzamanlı çakışan yazım ve denetim kaydında tutarın gizlenmesi.
/// </summary>
public class LogisticsLaneRateTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Lanes = "/api/records/logistics.lane";
    private const string Rates = "/api/records/logistics.lane-rate";
    private const string Parties = "/api/records/core.party";

    [Fact]
    public async Task Margin_is_computed_from_sale_and_matching_cost_rates()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (customerLane, carrierLane, carrierParty) = await LanePairAsync(admin, "Ankara", "Konya");

        var sale = await RateAsync(admin, customerLane, "2030-01-01", "2030-12-31", 1000m);
        var saleNext = await RateAsync(admin, customerLane, "2031-01-01", null, 1100m); // ardışık dönem çakışmaz
        var cost = await RateAsync(admin, carrierLane, "2030-01-01", null, 800m);

        var margin = await MarginAsync(admin, customerLane, "2030-06-15");
        Assert.Equal(sale.Id, margin.CustomerRate!.Id);
        Assert.Equal(1000m, margin.CustomerRate.Amount);
        var row = margin.Rows.Single();
        Assert.Equal(cost.Id, row.CarrierRate!.Id);
        Assert.Equal(carrierParty, row.CarrierPartyId);
        Assert.Equal(200.00m, row.Margin);
        Assert.Equal(20.00m, row.MarginPercent);
        Assert.Null(row.Reason);

        // Geçmiş gün: tarife yok.
        var past = await MarginAsync(admin, customerLane, "2029-06-15");
        Assert.Null(past.CustomerRate);
        Assert.Equal(LaneMarginReasons.NoSale, past.Rows.Single().Reason);

        // 01.01: yeni dönem.
        var next = await MarginAsync(admin, customerLane, "2031-01-01");
        Assert.Equal(saleNext.Id, next.CustomerRate!.Id);
        Assert.Equal(300m, next.Rows.Single().Margin);

        // Tarifesi olmayan ikinci taşıyıcı "no-cost" ve sonda.
        var other = await PartyAsync(admin, "Tarifesiz Taşıma", "tasiyici");
        await LaneAsync(admin, other, "carrier", "Ankara", "Konya");
        var two = await MarginAsync(admin, customerLane, "2030-06-15");
        Assert.Equal(2, two.Rows.Count);
        Assert.Equal(carrierLane, two.Rows[0].CarrierLaneId);
        Assert.Equal(LaneMarginReasons.NoCost, two.Rows[1].Reason);
        Assert.Null(two.Rows[1].Margin);
    }

    [Fact]
    public async Task Margin_reports_currency_and_unit_mismatch_and_drops_passive_carrier_lanes()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (customerLane, carrierLane, _) = await LanePairAsync(admin, "Bursa", "Sivas");
        await RateAsync(admin, customerLane, "2030-01-01", null, 1000m);

        var usd = await RateAsync(admin, carrierLane, "2030-01-01", "2030-06-30", 50m, "USD");
        Assert.Equal(LaneMarginReasons.CurrencyMismatch, (await MarginAsync(admin, customerLane, "2030-03-01")).Rows.Single().Reason);

        await RateAsync(admin, carrierLane, "2030-07-01", null, 40m, "TRY", "ton");
        Assert.Equal(LaneMarginReasons.UnitMismatch, (await MarginAsync(admin, customerLane, "2030-08-01")).Rows.Single().Reason);
        Assert.NotEqual(Guid.Empty, usd.Id);

        // Pasif taşıyıcı güzergâhı önizlemeden düşer.
        var lane = await GetAsync(admin, Lanes, carrierLane);
        var put = await admin.PutAsJsonAsync($"{Lanes}/{carrierLane}", new RecordWriteRequest(new JsonObject { ["isActive"] = false }, lane.Version));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var after = await MarginAsync(admin, customerLane, "2030-03-01");
        Assert.Empty(after.Rows);
        Assert.Equal(0, after.TotalCandidates);
    }

    [Fact]
    public async Task Invalid_rates_and_overlaps_are_rejected()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (customerLane, _, _) = await LanePairAsync(admin, "Adana", "Mersin");

        foreach (var (amount, field) in new (JsonNode, string)[] { (0m, "amount"), (-5m, "amount"), (1.234m, "amount") })
        {
            var bad = await ValidationProblemAsync(await PostRawAsync(admin, RateValues(customerLane, "2030-01-01", null, 0m, amount: amount)));
            Assert.True(bad.Errors.ContainsKey(field), $"{amount}");
        }

        var order = await ValidationProblemAsync(await PostRawAsync(admin, RateValues(customerLane, "2030-05-01", "2030-04-01", 10m)));
        Assert.True(order.Errors.ContainsKey("validTo"));
        var currency = await ValidationProblemAsync(await PostRawAsync(admin, RateValues(customerLane, "2030-01-01", null, 10m, "T1Y")));
        Assert.True(currency.Errors.ContainsKey("currency"));
        var unit = await ValidationProblemAsync(await PostRawAsync(admin, RateValues(customerLane, "2030-01-01", null, 10m, "TRY", "kg")));
        Assert.True(unit.Errors.ContainsKey("unit"));

        // Çakışma: yanıt çakışan aralığın tarihini söyler, mevcut tutarı söylemez.
        var existing = await RateAsync(admin, customerLane, "2030-01-01", "2030-06-30", 7431.29m);
        var overlap = await PostRawAsync(admin, RateValues(customerLane, "2030-06-01", "2030-09-30", 10m));
        var body = await overlap.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, overlap.StatusCode);
        Assert.Contains("2030-01-01", body);
        // Tam tutar aranır: yanıttaki rastgele izleme kimliğinde "7431" tesadüfen geçebilir.
        Assert.DoesNotContain("7431.29", body);
        Assert.DoesNotContain("7431,29", body);

        // Pasif tarife çakışmaz; pasifi etkine almak çakışırsa reddedilir.
        var passive = await RateAsync(admin, customerLane, "2030-03-01", "2030-04-30", 20m, active: false);
        var reactivate = await ValidationProblemAsync(await admin.PutAsJsonAsync($"{Rates}/{passive.Id}",
            new RecordWriteRequest(new JsonObject { ["isActive"] = true }, passive.Version)));
        Assert.NotEmpty(reactivate.Errors);

        // laneId güncellemede değişmez.
        var (otherLane, _, _) = await LanePairAsync(admin, "Hatay", "Mardin");
        var fresh = await GetAsync(admin, Rates, existing.Id);
        await admin.PutAsJsonAsync($"{Rates}/{existing.Id}", new RecordWriteRequest(new JsonObject { ["laneId"] = otherLane.ToString(), ["notes"] = "n" }, fresh.Version));
        Assert.Equal(customerLane.ToString(), (await GetAsync(admin, Rates, existing.Id)).Values["laneId"]!.GetValue<string>());

        // Tarifeli güzergâh silinemez (409); tarifeler silinince silinir.
        var lane = await GetAsync(admin, Lanes, customerLane);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"{Lanes}/{customerLane}?version={lane.Version}")).StatusCode);
        foreach (var id in (await ListAsync(admin, Rates, $"laneId={customerLane}&pageSize=50")).Select(r => r.Id))
        {
            var r = await GetAsync(admin, Rates, id);
            Assert.True((await admin.DeleteAsync($"{Rates}/{id}?version={r.Version}")).IsSuccessStatusCode);
        }

        lane = await GetAsync(admin, Lanes, customerLane);
        Assert.True((await admin.DeleteAsync($"{Lanes}/{customerLane}?version={lane.Version}")).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Margin_rejects_carrier_lanes_and_bad_dates()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var (customerLane, carrierLane, _) = await LanePairAsync(admin, "Rize", "Trabzon");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.GetAsync($"/api/logistics/lanes/{carrierLane}/margin")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.GetAsync($"/api/logistics/lanes/{customerLane}/margin?onDate=15.06.2030")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/logistics/lanes/{Guid.NewGuid()}/margin")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/logistics/lanes/{customerLane}/margin")).StatusCode);
    }

    [Fact]
    public async Task Another_tenants_rates_and_margin_stay_invisible()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var (laneA, _, _) = await LanePairAsync(adminA, "Edirne", "Kars");
        var (laneB, _, _) = await LanePairAsync(adminB, "Edirne", "Kars");
        var rateA = await RateAsync(adminA, laneA, "2030-01-01", null, 500m);

        var foreign = await PostRawAsync(adminB, RateValues(laneA, "2030-01-01", null, 10m));
        Assert.False(foreign.IsSuccessStatusCode);
        Assert.Empty(await ListAsync(adminB, Rates, null));
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Rates}/{rateA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/logistics/lanes/{laneA}/margin")).StatusCode);

        // Aynı aralık iki tenant'ta bağımsız yazılır.
        var rateB = await RateAsync(adminB, laneB, "2030-01-01", null, 600m);
        Assert.NotEqual(rateA.Id, rateB.Id);
        Assert.Single(await ListAsync(adminA, Rates, null));
    }

    [Fact]
    public async Task Rate_and_margin_permissions_and_sensitive_amount()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var rateReader = await LoginAsync(s.RateReader);
        using var rateWriter = await LoginAsync(s.RateWriter);
        using var freightOnly = await LoginAsync(s.FreightOnly);
        using var nobody = await LoginAsync(s.Nobody);
        var (customerLane, _, _) = await LanePairAsync(admin, "Muğla", "Aydın");
        var rate = await RateAsync(admin, customerLane, "2030-01-01", null, 7431.29m);

        Assert.Equal(HttpStatusCode.Forbidden, (await nobody.GetAsync(Rates)).StatusCode);

        // rates.read: kayıt görünür ama tutar ve para birimi yoktur; yazamaz; marj 403.
        var seen = await GetAsync(rateReader, Rates, rate.Id);
        Assert.False(seen.Values.ContainsKey("amount"));
        Assert.False(seen.Values.ContainsKey("currency"));
        Assert.Equal(HttpStatusCode.Forbidden, (await rateReader.PutAsJsonAsync($"{Rates}/{rate.Id}",
            new RecordWriteRequest(new JsonObject { ["notes"] = "x" }, seen.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rateReader.PostAsJsonAsync(Rates, new RecordWriteRequest(RateValues(customerLane, "2031-01-01", null, 1m)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rateReader.GetAsync($"/api/logistics/lanes/{customerLane}/margin")).StatusCode);

        // freight.read + lanes.read, rates.read yok: marj ve liste 403.
        Assert.Equal(HttpStatusCode.Forbidden, (await freightOnly.GetAsync($"/api/logistics/lanes/{customerLane}/margin")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await freightOnly.GetAsync(Rates)).StatusCode);

        // rates.write var, freight.read yok: tarife açamaz (tutar hassas alan).
        var create = await rateWriter.PostAsJsonAsync(Rates, new RecordWriteRequest(RateValues(customerLane, "2031-01-01", null, 1m)));
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);

        // Ama mevcut tarifenin validTo/notes alanını günceller; tutar değişmez.
        var current = await GetAsync(rateWriter, Rates, rate.Id);
        var update = await rateWriter.PutAsJsonAsync($"{Rates}/{rate.Id}",
            new RecordWriteRequest(new JsonObject { ["validTo"] = "2030-12-31", ["notes"] = "kapandı" }, current.Version));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var final = await GetAsync(admin, Rates, rate.Id);
        Assert.Equal("2030-12-31", final.Values["validTo"]!.GetValue<string>());
        Assert.Equal("kapandı", final.Values["notes"]!.GetValue<string>());
        Assert.Equal(7431.29m, final.Values["amount"]!.GetValue<decimal>());

        // Denetim kaydı: freight.read'siz kullanıcı geçmişte tutarı görmez.
        var history = await (await rateReader.GetAsync($"{Rates}/{rate.Id}/history")).Content.ReadAsStringAsync();
        Assert.DoesNotContain("7431.29", history);
        Assert.DoesNotContain("7431,29", history);
        var adminHistory = (await admin.GetFromJsonAsync<Modulix.Shared.Audit.AuditPageResponse>($"{Rates}/{rate.Id}/history"))!;
        Assert.NotEmpty(adminHistory.Items);
    }

    [Fact]
    public async Task Concurrent_overlapping_rates_never_leave_an_overlapping_pair()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);

        for (int i = 0; i < 5; i++)
        {
            var (customerLane, _, _) = await LanePairAsync(admin, $"Şehir{i}", $"Hedef{i}");
            var results = await Task.WhenAll(
                PostRawAsync(admin, RateValues(customerLane, "2030-01-01", "2030-12-31", 100m)),
                PostRawAsync(admin, RateValues(customerLane, "2030-06-01", "2031-06-30", 200m)));

            Assert.True(results.Count(r => r.StatusCode == HttpStatusCode.Created) <= 1,
                string.Join(",", results.Select(r => (int)r.StatusCode)));
            Assert.All(results.Where(r => r.StatusCode != HttpStatusCode.Created),
                r => Assert.True(r.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity, $"{(int)r.StatusCode}"));

            var active = await ListAsync(admin, Rates, $"laneId={customerLane}&isActive=true&pageSize=50");
            Assert.True(active.Count <= 1);
        }
    }

    // --- yardımcılar ---

    private sealed record Setup(
        Guid TenantId, ModulixUser Admin, ModulixUser RateReader, ModulixUser RateWriter, ModulixUser FreightOnly, ModulixUser Nobody);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var rateReader = await factory.CreateUserAsync(tenant);
        var rateWriter = await factory.CreateUserAsync(tenant);
        var freightOnly = await factory.CreateUserAsync(tenant);
        var nobody = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, [RatesRead, LanesRead], Scope.All, rateReader);
        await factory.CreateRoleAsync(tenant.Id, [RatesRead, RatesWrite, LanesRead], Scope.All, rateWriter);
        await factory.CreateRoleAsync(tenant.Id, [LanesRead, FreightRead], Scope.All, freightOnly);
        await factory.CreateRoleAsync(tenant.Id, [DriversRead, DriversWrite], Scope.All, nobody);
        return new Setup(tenant.Id, admin, rateReader, rateWriter, freightOnly, nobody);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        HttpClient client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<Guid> PartyAsync(HttpClient client, string name, params string[] roles)
    {
        var response = await client.PostAsJsonAsync(Parties, new RecordWriteRequest(new JsonObject
        {
            ["name"] = name,
            ["taxNumber"] = Guid.NewGuid().ToString("N")[..10],
            ["relationshipRoles"] = new JsonArray([.. roles.Select(r => (JsonNode?)JsonValue.Create(r))]),
        }));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!.Id;
    }

    private static async Task<Guid> LaneAsync(HttpClient client, Guid party, string role, string from, string to)
    {
        var response = await client.PostAsJsonAsync(Lanes, new RecordWriteRequest(new JsonObject
        {
            ["partyId"] = party.ToString(), ["role"] = role, ["originCity"] = from, ["destinationCity"] = to,
        }));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!.Id;
    }

    /// <summary>Aynı şehir çiftinde bir müşteri ve bir taşıyıcı güzergâhı açar.</summary>
    private static async Task<(Guid Customer, Guid Carrier, Guid CarrierParty)> LanePairAsync(HttpClient client, string from, string to)
    {
        var customer = await PartyAsync(client, $"Müşteri {Guid.NewGuid():N}"[..14], "musteri");
        var carrier = await PartyAsync(client, $"Taşıyıcı {Guid.NewGuid():N}"[..14], "tasiyici");
        return (await LaneAsync(client, customer, "customer", from, to), await LaneAsync(client, carrier, "carrier", from, to), carrier);
    }

    private static JsonObject RateValues(Guid lane, string from, string? to, decimal amount, string currency = "TRY", string unit = "trip", JsonNode? amountNode = null, bool active = true) =>
        new()
        {
            ["laneId"] = lane.ToString(), ["validFrom"] = from, ["validTo"] = to, ["currency"] = currency, ["unit"] = unit,
            ["amount"] = amountNode ?? amount, ["isActive"] = active,
        };

    private static JsonObject RateValues(Guid lane, string from, string? to, decimal unused, JsonNode amount) =>
        RateValues(lane, from, to, unused, amountNode: amount);

    private static Task<HttpResponseMessage> PostRawAsync(HttpClient client, JsonObject values) =>
        client.PostAsJsonAsync(Rates, new RecordWriteRequest(values));

    private static async Task<RecordResponse> RateAsync(HttpClient client, Guid lane, string from, string? to, decimal amount, string currency = "TRY", string unit = "trip", bool active = true)
    {
        var response = await PostRawAsync(client, RateValues(lane, from, to, amount, currency, unit, null, active));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<LaneMarginDto> MarginAsync(HttpClient client, Guid lane, string onDate)
    {
        var response = await client.GetAsync($"/api/logistics/lanes/{lane}/margin?onDate={onDate}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<LaneMarginDto>())!;
    }

    private static async Task<RecordResponse> GetAsync(HttpClient client, string path, Guid id)
    {
        var response = await client.GetAsync($"{path}/{id}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<IReadOnlyList<RecordResponse>> ListAsync(HttpClient client, string path, string? query) =>
        (await client.GetFromJsonAsync<RecordPageResponse>(query is null ? path : $"{path}?{query}"))!.Items;

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
