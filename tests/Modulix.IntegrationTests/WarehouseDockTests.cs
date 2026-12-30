using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using static Modulix.Modules.Warehouse.WarehouseModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Rampa tanımı: mutlu yol (oluşturma, süzme, arama, güncelleme, silme, tesis silme engeli), doğrulama (kod biçimi ve tesis içi
/// benzersizlik, tesisin değişmezliği), tenant izolasyonu ve yetki. Randevuya bağlı engeller randevu testleriyle sınanır.
/// </summary>
public class WarehouseDockTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Facilities = "/api/records/warehouse.facility";
    private const string Docks = "/api/records/warehouse.dock";

    [Fact]
    public async Task Dock_is_created_listed_updated_and_deleted_and_the_facility_cannot_be_removed_while_it_has_docks()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var facility = await PostAsync(admin, Facilities, new JsonObject { ["code"] = "dep", ["name"] = "Genel Depo" });

        var dock = await PostAsync(admin, Docks, new JsonObject { ["facilityId"] = facility.Id.ToString(), ["code"] = "r-01", ["name"] = "Ön rampa" });
        Assert.Equal("R-01", dock.Values["code"]!.GetValue<string>());

        var filtered = (await admin.GetFromJsonAsync<RecordPageResponse>($"{Docks}?facilityId={facility.Id}&sort=-code"))!;
        Assert.Equal([dock.Id], filtered.Items.Select(i => i.Id));
        var searched = (await admin.GetFromJsonAsync<RecordPageResponse>($"{Docks}?search=rampa"))!;
        Assert.Contains(searched.Items, i => i.Id == dock.Id);

        var update = await admin.PutAsJsonAsync($"{Docks}/{dock.Id}",
            new RecordWriteRequest(new JsonObject { ["name"] = "Arka rampa", ["isActive"] = false }, dock.Version));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var updated = (await update.Content.ReadFromJsonAsync<RecordResponse>())!;
        Assert.Equal("Arka rampa", updated.Values["name"]!.GetValue<string>());
        var passive = (await admin.GetFromJsonAsync<RecordPageResponse>($"{Docks}?isActive=false"))!;
        Assert.Contains(passive.Items, i => i.Id == dock.Id);

        // Rampası olan tesis silinemez; rampa silinince tesis silinir.
        var blocked = await admin.DeleteAsync($"{Facilities}/{facility.Id}?version={facility.Version}");
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Docks}/{dock.Id}?version={updated.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"{Facilities}/{facility.Id}?version={facility.Version}")).StatusCode);
    }

    [Fact]
    public async Task Dock_code_is_validated_and_unique_within_the_facility_and_the_facility_is_fixed()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var first = await PostAsync(admin, Facilities, new JsonObject { ["code"] = "BIR", ["name"] = "Birinci" });
        var second = await PostAsync(admin, Facilities, new JsonObject { ["code"] = "IKI", ["name"] = "İkinci" });
        var dock = await PostAsync(admin, Docks, new JsonObject { ["facilityId"] = first.Id.ToString(), ["code"] = "R_1", ["name"] = "Rampa 1" });

        var format = await ValidationProblemAsync(await admin.PostAsJsonAsync(Docks, new RecordWriteRequest(new JsonObject
        {
            ["facilityId"] = first.Id.ToString(), ["code"] = "R 2", ["name"] = "Boşluklu",
        })));
        Assert.Equal(["Kod yalnızca harf, rakam, tire ve alt çizgi içerebilir."], format.Errors["code"]);

        var duplicate = await ValidationProblemAsync(await admin.PostAsJsonAsync(Docks, new RecordWriteRequest(new JsonObject
        {
            ["facilityId"] = first.Id.ToString(), ["code"] = "r_1", ["name"] = "Çift",
        })));
        Assert.Equal(["Bu kod tesisteki başka bir rampada kullanılıyor."], duplicate.Errors["code"]);
        await PostAsync(admin, Docks, new JsonObject { ["facilityId"] = second.Id.ToString(), ["code"] = "R_1", ["name"] = "Başka tesiste" });

        var moved = await ValidationProblemAsync(await admin.PutAsJsonAsync($"{Docks}/{dock.Id}",
            new RecordWriteRequest(new JsonObject { ["facilityId"] = second.Id.ToString() }, dock.Version)));
        Assert.Equal(["Oluşturulduktan sonra değiştirilemez."], moved.Errors["facilityId"]);

        var missing = await ValidationProblemAsync(await admin.PostAsJsonAsync(Docks, new RecordWriteRequest(new JsonObject { ["code"] = "X" })));
        Assert.True(missing.Errors.ContainsKey("facilityId"));
        Assert.True(missing.Errors.ContainsKey("name"));
    }

    [Fact]
    public async Task Tenants_cannot_see_or_use_each_others_docks()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var facilityA = await PostAsync(adminA, Facilities, new JsonObject { ["code"] = "ORT", ["name"] = "A tesisi" });
        var dockA = await PostAsync(adminA, Docks, new JsonObject { ["facilityId"] = facilityA.Id.ToString(), ["code"] = "R1", ["name"] = "A rampası" });

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"{Docks}/{dockA.Id}")).StatusCode);
        var listB = (await adminB.GetFromJsonAsync<RecordPageResponse>($"{Docks}?search=rampa"))!;
        Assert.DoesNotContain(listB.Items, i => i.Id == dockA.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PutAsJsonAsync($"{Docks}/{dockA.Id}",
            new RecordWriteRequest(new JsonObject { ["name"] = "Sızıntı" }, dockA.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.DeleteAsync($"{Docks}/{dockA.Id}?version={dockA.Version}")).StatusCode);

        // B, A'nın tesisine rampa ekleyemez; varlığı da belli edilmez.
        var foreign = await ValidationProblemAsync(await adminB.PostAsJsonAsync(Docks, new RecordWriteRequest(new JsonObject
        {
            ["facilityId"] = facilityA.Id.ToString(), ["code"] = "R2", ["name"] = "Sızıntı",
        })));
        Assert.Equal(["Tesis bulunamadı."], foreign.Errors["facilityId"]);
    }

    [Fact]
    public async Task Docks_need_their_own_permission()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var reader = await LoginAsync(s.Reader);
        using var writer = await LoginAsync(s.Writer);
        using var facilityOnly = await LoginAsync(s.FacilityOnly);
        var facility = await PostAsync(admin, Facilities, new JsonObject { ["code"] = "YET", ["name"] = "Yetki" });
        var dock = await PostAsync(admin, Docks, new JsonObject { ["facilityId"] = facility.Id.ToString(), ["code"] = "R1", ["name"] = "Yetki rampası" });

        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{Docks}/{dock.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Docks, new RecordWriteRequest(new JsonObject
        {
            ["facilityId"] = facility.Id.ToString(), ["code"] = "R2", ["name"] = "Okuyucu",
        }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Docks}/{dock.Id}?version={dock.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await writer.PostAsJsonAsync(Docks, new RecordWriteRequest(new JsonObject
        {
            ["facilityId"] = facility.Id.ToString(), ["code"] = "W1", ["name"] = "Yazıcı",
        }))).StatusCode);

        // Tesis izni rampa izni vermez.
        Assert.Equal(HttpStatusCode.Forbidden, (await facilityOnly.GetAsync(Docks)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await facilityOnly.GetAsync(Facilities)).StatusCode);
    }

    private async Task<(ModulixUser Admin, ModulixUser Reader, ModulixUser Writer, ModulixUser FacilityOnly)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "warehouse", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var writer = await factory.CreateUserAsync(tenant);
        var facilityOnly = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, [DocksRead], Scope.All, reader);
        await factory.CreateRoleAsync(tenant.Id, [DocksRead, DocksWrite, FacilitiesRead], Scope.All, writer);
        await factory.CreateRoleAsync(tenant.Id, [FacilitiesRead, FacilitiesWrite], Scope.All, facilityOnly);
        return (admin, reader, writer, facilityOnly);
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

    private static async Task<ValidationProblemDetails> ValidationProblemAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
