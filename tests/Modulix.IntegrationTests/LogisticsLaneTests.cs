using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0038 dilim 2a: güzergâh kaydı. Mutlu yol (müşteri ve taşıyıcı güzergâhı, şehir anahtarı normalleştirme, eşleşen taşıyıcılar),
/// doğrulama (çıkış=varış, taşıyıcı rolü, mükerrer etkin güzergâh, ülke kodu, eşleşme yalnızca müşteri güzergâhı için), tenant izolasyonu,
/// yetki (okuma ve yazma izinleri ayrı) ve eski sürümle güncelleme (409).
/// </summary>
public class LogisticsLaneTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Lanes = "/api/records/logistics.lane";
    private const string Parties = "/api/records/core.party";

    [Fact]
    public async Task Customer_lane_matches_carrier_lane_with_normalized_city_keys()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var customer = await PartyAsync(admin, "Müşteri A.Ş.", "musteri");
        var carrier = await PartyAsync(admin, "Kartal Nakliyat", "tasiyici");
        var other = await PartyAsync(admin, "Başka Taşıma", "tasiyici");

        var wanted = await PostAsync(admin, new JsonObject
        {
            ["partyId"] = customer.ToString(), ["role"] = "customer", ["originCity"] = "istanbul ", ["destinationCity"] = "Ankara",
        });
        var offered = await PostAsync(admin, new JsonObject
        {
            ["partyId"] = carrier.ToString(), ["role"] = "carrier", ["originCity"] = "İstanbul", ["destinationCity"] = "ankara", ["vehicleType"] = "Tır",
        });
        await PostAsync(admin, new JsonObject
        {
            ["partyId"] = other.ToString(), ["role"] = "carrier", ["originCity"] = "İzmir", ["destinationCity"] = "Ankara",
        });

        var matches = await ListAsync(admin, $"matchLaneId={wanted.Id}&pageSize=20");
        Assert.Equal([offered.Id], matches.Select(m => m.Id));
        Assert.Equal(["customer"], (await ListAsync(admin, "role=customer")).Select(l => l.Values["role"]!.GetValue<string>()));
        Assert.Equal(2, (await ListAsync(admin, "role=carrier")).Count);
        Assert.Single(await ListAsync(admin, "originCity=izmir"));
    }

    [Fact]
    public async Task Invalid_or_duplicate_lanes_are_rejected()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var customer = await PartyAsync(admin, "Müşteri A.Ş.", "musteri");
        var carrier = await PartyAsync(admin, "Hızlı Taşıma", "tasiyici");

        var same = await ValidationProblemAsync(await admin.PostAsJsonAsync(Lanes, new RecordWriteRequest(new JsonObject
        {
            ["partyId"] = customer.ToString(), ["role"] = "customer", ["originCity"] = "Bursa", ["destinationCity"] = " bursa",
        })));
        Assert.True(same.Errors.ContainsKey("destinationCity"));

        var notCarrier = await ValidationProblemAsync(await admin.PostAsJsonAsync(Lanes, new RecordWriteRequest(new JsonObject
        {
            ["partyId"] = customer.ToString(), ["role"] = "carrier", ["originCity"] = "Bursa", ["destinationCity"] = "Ankara",
        })));
        Assert.True(notCarrier.Errors.ContainsKey("partyId"));

        var country = await ValidationProblemAsync(await admin.PostAsJsonAsync(Lanes, new RecordWriteRequest(new JsonObject
        {
            ["partyId"] = customer.ToString(), ["role"] = "customer", ["originCity"] = "Bursa", ["originCountry"] = "QQ",
            ["destinationCity"] = "Ankara", ["destinationCountry"] = "QQ",
        })));
        Assert.True(country.Errors.ContainsKey("originCountry") || country.Errors.ContainsKey("destinationCountry"));

        var values = new JsonObject
        {
            ["partyId"] = carrier.ToString(), ["role"] = "carrier", ["originCity"] = "Bursa", ["destinationCity"] = "Ankara",
        };
        await PostAsync(admin, values);
        var duplicate = await ValidationProblemAsync(await admin.PostAsJsonAsync(Lanes, new RecordWriteRequest(new JsonObject
        {
            ["partyId"] = carrier.ToString(), ["role"] = "carrier", ["originCity"] = "BURSA ", ["destinationCity"] = "ankara",
        })));
        Assert.True(duplicate.Errors.ContainsKey("originCity"));

        // Mükerrer denetimi güncellemede de çalışır: başka güzergâhı aynı çifte çekmek ve pasif kopyayı yeniden etkinleştirmek reddedilir.
        var other = await PostAsync(admin, new JsonObject
        {
            ["partyId"] = carrier.ToString(), ["role"] = "carrier", ["originCity"] = "Bursa", ["destinationCity"] = "İzmir",
        });
        var moved = await ValidationProblemAsync(await admin.PutAsJsonAsync($"{Lanes}/{other.Id}",
            new RecordWriteRequest(new JsonObject { ["destinationCity"] = "ANKARA" }, other.Version)));
        Assert.True(moved.Errors.ContainsKey("originCity"));

        var passiveCopy = await PostAsync(admin, new JsonObject
        {
            ["partyId"] = carrier.ToString(), ["role"] = "carrier", ["originCity"] = "Bursa", ["destinationCity"] = "Ankara", ["isActive"] = false,
        });
        var reactivated = await ValidationProblemAsync(await admin.PutAsJsonAsync($"{Lanes}/{passiveCopy.Id}",
            new RecordWriteRequest(new JsonObject { ["isActive"] = true }, passiveCopy.Version)));
        Assert.True(reactivated.Errors.ContainsKey("originCity"));

        var carrierLane = (await ListAsync(admin, "role=carrier&destinationCity=ankara&isActive=true")).Single();
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await admin.GetAsync($"{Lanes}?matchLaneId={carrierLane.Id}")).StatusCode);
    }

    [Fact]
    public async Task Another_tenants_lanes_and_parties_stay_invisible()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var customerA = await PartyAsync(adminA, "A Müşteri", "musteri");
        var customerB = await PartyAsync(adminB, "B Müşteri", "musteri");
        var laneB = await PostAsync(adminB, new JsonObject
        {
            ["partyId"] = customerB.ToString(), ["role"] = "customer", ["originCity"] = "Adana", ["destinationCity"] = "Mersin",
        });

        Assert.Empty(await ListAsync(adminA, null));
        Assert.Equal(HttpStatusCode.NotFound, (await adminA.GetAsync($"{Lanes}/{laneB.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminA.PutAsJsonAsync($"{Lanes}/{laneB.Id}",
            new RecordWriteRequest(new JsonObject { ["notes"] = "x" }, laneB.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await adminA.GetAsync($"{Lanes}?matchLaneId={laneB.Id}")).StatusCode);

        var foreign = await ValidationProblemAsync(await adminA.PostAsJsonAsync(Lanes, new RecordWriteRequest(new JsonObject
        {
            ["partyId"] = customerB.ToString(), ["role"] = "customer", ["originCity"] = "Adana", ["destinationCity"] = "Mersin",
        })));
        Assert.True(foreign.Errors.ContainsKey("partyId"));
        Assert.NotEqual(customerA, customerB);
    }

    [Fact]
    public async Task Lane_permissions_are_separate_for_reading_and_writing()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var reader = await LoginAsync(s.Reader);
        using var noLanes = await LoginAsync(s.NoLanes);
        var customer = await PartyAsync(admin, "Yetki Müşteri", "musteri");
        var lane = await PostAsync(admin, new JsonObject
        {
            ["partyId"] = customer.ToString(), ["role"] = "customer", ["originCity"] = "Konya", ["destinationCity"] = "Kayseri",
        });

        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Lanes}/{lane.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PutAsJsonAsync($"{Lanes}/{lane.Id}",
            new RecordWriteRequest(new JsonObject { ["notes"] = "x" }, lane.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Lanes}/{lane.Id}?version={lane.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noLanes.GetAsync(Lanes)).StatusCode);
    }

    [Fact]
    public async Task Updating_with_a_stale_version_conflicts()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var customer = await PartyAsync(admin, "Sürüm Müşteri", "musteri");
        var lane = await PostAsync(admin, new JsonObject
        {
            ["partyId"] = customer.ToString(), ["role"] = "customer", ["originCity"] = "Sivas", ["destinationCity"] = "Van",
        });

        var first = await admin.PutAsJsonAsync($"{Lanes}/{lane.Id}", new RecordWriteRequest(new JsonObject { ["notes"] = "ilk" }, lane.Version));
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var stale = await admin.PutAsJsonAsync($"{Lanes}/{lane.Id}", new RecordWriteRequest(new JsonObject { ["notes"] = "eski" }, lane.Version));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
    }

    // --- yardımcılar ---

    private sealed record Setup(Guid TenantId, ModulixUser Admin, ModulixUser Reader, ModulixUser NoLanes);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true); // firmayı kayıt ucundan açmak için (firma yazma izni CRM ile gelir)
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var noLanes = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, [LanesRead], Scope.All, reader);
        await factory.CreateRoleAsync(tenant.Id, [DriversRead, DriversWrite], Scope.All, noLanes);
        return new Setup(tenant.Id, admin, reader, noLanes);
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

    private static async Task<IReadOnlyList<RecordResponse>> ListAsync(HttpClient client, string? query) =>
        (await client.GetFromJsonAsync<RecordPageResponse>(query is null ? Lanes : $"{Lanes}?{query}"))!.Items;

    private static async Task<RecordResponse> PostAsync(HttpClient client, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(Lanes, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
