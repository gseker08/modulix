using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Logistics.Domain;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using Modulix.Shared.Users;
using static Modulix.Modules.Fleet.FleetModule.Permissions;
using LogisticsPermissions = Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Sürücünün kendi aracı (ADR-0080 D4): mutlu yol (varsayılan araç, açık seferin çekici ve dorsesi, ekip lideri), sınır (sefer kapanınca ve
/// varsayılan araç kalkınca düşer, Lojistik kapalıyken yok), tenant izolasyonu ve yetki (sürücü hiçbir şey yazamaz).
/// </summary>
public class FleetDriverAccessTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Vehicles = "/api/records/fleet.vehicle";
    private const string Maintenances = "/api/records/fleet.maintenance";
    private const string Credentials = "/api/records/core.credential";
    private const string Notes = "/api/records/core.note";
    private const string Drivers = "/api/records/logistics.driver";
    private const string Trips = "/api/records/logistics.trip";

    private static readonly string[] All = [VehiclesRead, VehiclesWrite, MaintenanceRead, MaintenanceWrite];

    [Fact]
    public async Task A_linked_driver_reads_the_default_vehicle_and_the_open_trip_tractor_and_trailer()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        var usual = await ChainAsync(manager, "34SRC01", "Truck");
        var tractor = await ChainAsync(manager, "34SRC02", "Tractor");
        var trailer = await ChainAsync(manager, "34SRC03", "SemiTrailer");
        var other = await ChainAsync(manager, "34SRC04", "Truck");
        using var driver = await LoginAsync(s.Driver);
        Assert.Equal(0, (await PageAsync(driver, Vehicles)).TotalCount);

        var card = await DriverCardAsync(s, "Ali", s.Driver.Id, usual.Vehicle.Id);
        await TripAsync(manager, tractor.Vehicle.Id, trailer.Vehicle.Id, card.Id);

        Guid[] driven = [usual.Vehicle.Id, tractor.Vehicle.Id, trailer.Vehicle.Id];
        Assert.Equal(driven.Order(), (await PageAsync(driver, Vehicles)).Items.Select(i => i.Id).Order());
        Assert.Equal(3, (await PageAsync(driver, Maintenances)).TotalCount);
        Assert.Equal(3, (await PageAsync(driver, Credentials)).TotalCount);
        foreach (var chain in new[] { usual, tractor, trailer })
        {
            foreach (string url in new[]
            {
                $"{Vehicles}/{chain.Vehicle.Id}", $"{Maintenances}/{chain.Maintenance.Id}", $"{Credentials}/{chain.Credential.Id}",
                $"{Notes}?parentEntityKey=fleet.vehicle&parentId={chain.Vehicle.Id}",
                $"/api/files?entityKey=fleet.vehicle&recordId={chain.Vehicle.Id}",
            })
            {
                Assert.Equal(HttpStatusCode.OK, (await driver.GetAsync(url)).StatusCode);
            }
        }

        // "Benim araçlarım" yalnız sorumlusu olunanlardır; sürülen araç sayılmaz.
        Assert.Equal(0, (await PageAsync(driver, Vehicles + "?ownerId=me")).TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await driver.GetAsync($"{Vehicles}/{other.Vehicle.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await driver.GetAsync($"{Maintenances}/{other.Maintenance.Id}")).StatusCode);

        // Ekip lideri üyesinin sürdüğü aracı görür.
        using var admin = await LoginAsync(s.Admin);
        await factory.CreateRoleAsync(s.TenantId, All, Scope.Team, s.Lead);
        await TeamAsync(admin, s.TenantId, s.Lead, s.Driver);
        using var lead = await LoginAsync(s.Lead);
        Assert.Equal(driven.Order(), (await PageAsync(lead, Vehicles)).Items.Select(i => i.Id).Order());
        Assert.Equal(HttpStatusCode.Forbidden, (await lead.PutAsJsonAsync($"{Vehicles}/{usual.Vehicle.Id}",
            new RecordWriteRequest(new JsonObject { ["notes"] = "x" }, (await GetAsync(manager, $"{Vehicles}/{usual.Vehicle.Id}")).Version))).StatusCode);
    }

    [Fact]
    public async Task Visibility_ends_with_the_trip_the_default_vehicle_and_the_logistics_module()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        var usual = await PostAsync(manager, Vehicles, Vehicle("34DUS01", "Truck"));
        var cancelled = await PostAsync(manager, Vehicles, Vehicle("34DUS02", "Truck"));
        var completed = await PostAsync(manager, Vehicles, Vehicle("34DUS03", "Truck"));
        var card = await DriverCardAsync(s, "Veli", s.Driver.Id, usual.Id);
        var first = await TripAsync(manager, cancelled.Id, null, card.Id);
        var second = await TripAsync(manager, completed.Id, null, card.Id);
        using var driver = await LoginAsync(s.Driver);
        Assert.Equal(3, (await PageAsync(driver, Vehicles)).TotalCount);

        var response = await manager.PostAsJsonAsync($"/api/logistics/trips/{first.Id}/actions",
            new { action = "cancel", version = first.Version, reason = "Sefer iptal" });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        using (var scope = factory.OpenScope(s.TenantId))
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Set<Trip>().Where(t => t.Id == second.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(t => t.Status, Trip.Statuses.Completed));
        }

        Assert.Equal(usual.Id, Assert.Single((await PageAsync(driver, Vehicles)).Items).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await driver.GetAsync($"{Vehicles}/{completed.Id}")).StatusCode);

        // Lojistik kapalıyken sürücü erişimi yoktur, hata da yoktur.
        await factory.SetModuleAsync(s.TenantId, "logistics", enabled: false);
        using var without = await LoginAsync(s.Driver);
        Assert.Equal(0, (await PageAsync(without, Vehicles)).TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await without.GetAsync($"{Vehicles}/{usual.Id}")).StatusCode);

        await factory.SetModuleAsync(s.TenantId, "logistics", enabled: true);
        using var admin = await LoginAsync(s.Admin);
        var current = await GetAsync(admin, $"{Drivers}/{card.Id}");
        var removed = await admin.PutAsJsonAsync($"{Drivers}/{card.Id}",
            new RecordWriteRequest(new JsonObject { ["defaultVehicleId"] = null }, current.Version));
        Assert.True(removed.IsSuccessStatusCode, await removed.Content.ReadAsStringAsync());
        using var after = await LoginAsync(s.Driver);
        Assert.Equal(0, (await PageAsync(after, Vehicles)).TotalCount);
    }

    [Fact]
    public async Task A_driver_link_in_another_tenant_does_not_open_a_vehicle()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var managerA = await LoginAsync(a.Manager);
        var vehicle = await PostAsync(managerA, Vehicles, Vehicle("34KRC01", "Truck"));
        var card = await DriverCardAsync(b, "Can", null, null);

        // B'nin sürücü kartı veritabanında A'nın kullanıcısına ve aracına bağlanır; A tarafında görünmemeli.
        using (var scope = factory.OpenScope(b.TenantId))
        {
            int updated = await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Set<Driver>().Where(d => d.Id == card.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(d => d.UserId, (Guid?)a.Driver.Id).SetProperty(d => d.DefaultVehicleId, (Guid?)vehicle.Id));
            Assert.Equal(1, updated);
        }

        using var driver = await LoginAsync(a.Driver);
        Assert.Equal(0, (await PageAsync(driver, Vehicles)).TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await driver.GetAsync($"{Vehicles}/{vehicle.Id}")).StatusCode);
    }

    [Fact]
    public async Task A_driver_cannot_write_the_driven_vehicle_or_anything_on_it()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        var chain = await ChainAsync(manager, "34YAZ01", "Truck");
        await DriverCardAsync(s, "Efe", s.Driver.Id, chain.Vehicle.Id);
        using var driver = await LoginAsync(s.Driver);
        var vehicle = await GetAsync(driver, $"{Vehicles}/{chain.Vehicle.Id}");

        foreach (var values in new[] { new JsonObject { ["notes"] = "x" }, new JsonObject { ["ownerId"] = s.Driver.Id.ToString() } })
        {
            var update = await driver.PutAsJsonAsync($"{Vehicles}/{vehicle.Id}", new RecordWriteRequest(values, vehicle.Version));
            Assert.Equal(HttpStatusCode.Forbidden, update.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await driver.DeleteAsync($"{Vehicles}/{vehicle.Id}?version={vehicle.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.PutAsJsonAsync($"{Maintenances}/{chain.Maintenance.Id}",
            new RecordWriteRequest(new JsonObject { ["description"] = "x" }, chain.Maintenance.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await driver.DeleteAsync($"{Maintenances}/{chain.Maintenance.Id}?version={chain.Maintenance.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await driver.PostAsJsonAsync(Maintenances, new RecordWriteRequest(Maintenance(vehicle.Id)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await driver.PostAsJsonAsync(Credentials, new RecordWriteRequest(Credential(vehicle.Id)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(driver, vehicle.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await driver.PostAsJsonAsync(Notes, new RecordWriteRequest(Note(vehicle.Id)))).StatusCode);
        Assert.Equal(vehicle.Version, (await GetAsync(manager, $"{Vehicles}/{vehicle.Id}")).Version);

        // Araç okuma izni olmayan sürücü, aracı sürse de okuyamaz.
        await DriverCardAsync(s, "Ece", s.Outsider.Id, chain.Vehicle.Id);
        using var outsider = await LoginAsync(s.Outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(Vehicles)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync($"{Vehicles}/{vehicle.Id}")).StatusCode);
    }

    [Fact]
    public async Task Driving_an_owned_vehicle_does_not_widen_who_it_can_be_assigned_to()
    {
        var s = await SetUpAsync();
        using var driver = await LoginAsync(s.Driver);
        var mine = await PostAsync(driver, Vehicles, Vehicle("34ATA01", "Truck"));
        await DriverCardAsync(s, "Oya", s.Driver.Id, mine.Id);

        var response = await driver.PutAsJsonAsync($"{Vehicles}/{mine.Id}",
            new RecordWriteRequest(new JsonObject { ["ownerId"] = s.Lead.Id.ToString() }, mine.Version));

        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, await response.Content.ReadAsStringAsync());
        Assert.Contains("ownerId", (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!.Errors.Keys);
    }

    [Fact]
    public async Task A_driver_link_does_not_widen_the_delete_scope()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        var theirs = await PostAsync(manager, Vehicles, Vehicle("34SIL01", "Truck"));
        var role = await factory.CreateRoleAsync(s.TenantId, All, Scope.All, s.Lead);
        using (var scope = factory.OpenScope(s.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.RoleScopeOperationOverrides.Add(new RoleScopeOperationOverride(role.Id, "fleet.vehicle", RecordScopeOperation.Delete, Scope.Own));
            await db.SaveChangesAsync();
        }

        await DriverCardAsync(s, "Sil", s.Lead.Id, theirs.Id);
        using var driver = await LoginAsync(s.Lead);
        var mine = await PostAsync(driver, Vehicles, Vehicle("34SIL02", "Truck"));

        Assert.Equal(HttpStatusCode.Forbidden, (await driver.DeleteAsync($"{Vehicles}/{theirs.Id}?version={theirs.Version}")).StatusCode);
        // Kendi aracında kapsam engeli yoktur; araç zaten silinmez, pasife alınır (K12).
        Assert.Equal(HttpStatusCode.Conflict, (await driver.DeleteAsync($"{Vehicles}/{mine.Id}?version={mine.Version}")).StatusCode);
    }

    [Fact]
    public async Task A_co_driver_reads_the_trip_vehicle()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        var vehicle = await PostAsync(manager, Vehicles, Vehicle("34YRD01", "Truck"));
        var main = await DriverCardAsync(s, "Ana", null, null);
        var co = await DriverCardAsync(s, "Yardımcı", s.Driver.Id, null);
        await PostAsync(manager, Trips, new JsonObject
        {
            ["plannedStart"] = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["vehicleId"] = vehicle.Id.ToString(), ["driverId"] = main.Id.ToString(), ["coDriverId"] = co.Id.ToString(),
        });
        using var driver = await LoginAsync(s.Driver);

        Assert.Equal(vehicle.Id, Assert.Single((await PageAsync(driver, Vehicles)).Items).Id);
    }

    [Fact]
    public async Task A_trip_of_an_inaccessible_company_does_not_open_its_vehicle()
    {
        var s = await SetUpAsync();
        var first = await factory.CreateCompanyAsync(s.TenantId, "Ana Şirket", isDefault: true);
        var second = await factory.CreateCompanyAsync(s.TenantId, "İkinci Şirket");
        await factory.AssignCompanyAsync(s.TenantId, await factory.GetMembershipIdAsync(s.Driver.Id, s.TenantId), first.Id);
        using var admin = await LoginAsync(s.Admin);
        var visible = await PostAsync(admin, Vehicles, Vehicle("34SRK01", "Truck"));
        var hidden = await PostAsync(admin, Vehicles, Vehicle("34SRK02", "Truck"));
        var card = await DriverCardAsync(s, "Şirket", s.Driver.Id, null);
        foreach (var (vehicle, company) in new[] { (visible.Id, first.Id), (hidden.Id, second.Id) })
        {
            await PostAsync(admin, Trips, new JsonObject
            {
                ["plannedStart"] = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                ["vehicleId"] = vehicle.ToString(), ["driverId"] = card.Id.ToString(), ["companyId"] = company.ToString(),
            });
        }

        using var driver = await LoginAsync(s.Driver);
        Assert.Equal(visible.Id, Assert.Single((await PageAsync(driver, Vehicles)).Items).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await driver.GetAsync($"{Vehicles}/{hidden.Id}")).StatusCode);
    }

    // --- yardımcılar ---

    private sealed record Setup(Guid TenantId, ModulixUser Admin, ModulixUser Manager, ModulixUser Driver, ModulixUser Lead, ModulixUser Outsider);

    private sealed record Chain(RecordResponse Vehicle, RecordResponse Maintenance, RecordResponse Credential);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "fleet", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var manager = await factory.CreateUserAsync(tenant);
        var driver = await factory.CreateUserAsync(tenant);
        var lead = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.CreateRoleAsync(tenant.Id,
            [.. All, LogisticsPermissions.TripsRead, LogisticsPermissions.TripsWrite], Scope.All, manager);
        await factory.CreateRoleAsync(tenant.Id, All, Scope.Own, driver);
        return new Setup(tenant.Id, admin, manager, driver, lead, outsider);
    }

    private async Task<RecordResponse> DriverCardAsync(Setup s, string name, Guid? user, Guid? vehicle)
    {
        using var admin = await LoginAsync(s.Admin);
        var person = await PostAsync(admin, "/api/records/core.person", new JsonObject { ["firstName"] = name, ["lastName"] = "Sürücü" });
        var values = new JsonObject { ["personId"] = person.Id.ToString() };
        if (user is { } id)
        {
            values["userId"] = id.ToString();
        }

        if (vehicle is { } target)
        {
            values["defaultVehicleId"] = target.ToString();
        }

        return await PostAsync(admin, Drivers, values);
    }

    private static Task<RecordResponse> TripAsync(HttpClient client, Guid vehicle, Guid? trailer, Guid driver)
    {
        var values = new JsonObject
        {
            ["plannedStart"] = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["vehicleId"] = vehicle.ToString(), ["driverId"] = driver.ToString(),
        };
        if (trailer is { } id)
        {
            values["trailerId"] = id.ToString();
        }

        return PostAsync(client, Trips, values);
    }

    private async Task TeamAsync(HttpClient admin, Guid tenantId, params ModulixUser[] users)
    {
        var created = await admin.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Sürücü ekibi", null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var team = (await created.Content.ReadFromJsonAsync<TeamDetailDto>())!;
        var members = new List<Guid>();
        foreach (var user in users)
        {
            members.Add(await factory.GetMembershipIdAsync(user.Id, tenantId));
        }

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest([.. members]))).StatusCode);
    }

    private static async Task<Chain> ChainAsync(HttpClient client, string plate, string kind)
    {
        var vehicle = await PostAsync(client, Vehicles, Vehicle(plate, kind));
        var maintenance = await PostAsync(client, Maintenances, Maintenance(vehicle.Id));
        var credential = await PostAsync(client, Credentials, Credential(vehicle.Id));
        return new Chain(vehicle, maintenance, credential);
    }

    private static JsonObject Vehicle(string plate, string kind) => new() { ["plate"] = plate, ["kindKey"] = kind };

    private static JsonObject Maintenance(Guid vehicle) => new()
    {
        ["vehicleId"] = vehicle.ToString(), ["kindKey"] = "Periodic", ["performedOn"] = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    private static JsonObject Credential(Guid vehicle) => new()
    {
        ["ownerEntityKey"] = "fleet.vehicle", ["ownerId"] = vehicle.ToString(), ["typeKey"] = "Inspection",
    };

    private static JsonObject Note(Guid vehicle) => new() { ["parentEntityKey"] = "fleet.vehicle", ["parentId"] = vehicle.ToString(), ["body"] = "Not" };

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, Guid vehicle)
    {
        var file = new ByteArrayContent([.. Encoding.ASCII.GetBytes("%PDF-1.4\n" + Guid.NewGuid())]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        var form = new MultipartFormDataContent
        {
            { new StringContent("fleet.vehicle"), "entityKey" },
            { new StringContent(vehicle.ToString()), "recordId" },
            { file, "file", "belge.pdf" },
        };
        return client.PostAsync("/api/files", form);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordPageResponse> PageAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordPageResponse>())!;
    }

    private static async Task<RecordResponse> GetAsync(HttpClient client, string url) => (await client.GetFromJsonAsync<RecordResponse>(url))!;

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
