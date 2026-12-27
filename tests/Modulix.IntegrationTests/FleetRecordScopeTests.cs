using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Logistics;
using Modulix.Shared.Access;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Files;
using Modulix.Shared.Lookups;
using Modulix.Shared.Records;
using Modulix.Shared.Users;
using static Modulix.Modules.Fleet.FleetModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Filo kayıt kapsamı (ADR-0080): araç, bakım, araç belgesi, dosya ve not. Mutlu yol (Kendi/Ekip/Departman/Tümü, varsayılan sorumlu, devir),
/// hata/doğrulama (atama kapsamı, kapsam dışı araca bakım, plaka çakışması), tenant izolasyonu, yetki (kapsam dışı 404, okunup güncellenemeyen 403)
/// ve lojistik araç seçicisinin muafiyeti.
/// </summary>
public class FleetRecordScopeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Vehicles = "/api/records/fleet.vehicle";
    private const string Maintenances = "/api/records/fleet.maintenance";
    private const string Credentials = "/api/records/core.credential";
    private const string Notes = "/api/records/core.note";

    private static readonly string[] All = [VehiclesRead, VehiclesWrite, MaintenanceRead, MaintenanceWrite];

    [Fact]
    public async Task Own_scope_sees_and_touches_only_its_own_vehicles_and_their_children()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var theirs = await ChainAsync(manager, "34THR01");
        var mine = await ChainAsync(own, "34OWN01");
        var unowned = await PostAsync(manager, Vehicles, Vehicle("34NON01"));
        unowned = await PutAsync(manager, Vehicles, unowned, new JsonObject { ["ownerId"] = null });

        Assert.Equal(s.Own.Id, Owner(mine.Vehicle));
        Assert.Equal(s.Manager.Id, Owner(theirs.Vehicle));
        foreach (var (url, hidden, visible) in new[]
        {
            (Vehicles, theirs.Vehicle, mine.Vehicle), (Maintenances, theirs.Maintenance, mine.Maintenance),
            (Credentials, theirs.Credential, mine.Credential), (Notes, theirs.Note, mine.Note),
        })
        {
            string query = url == Notes ? $"{url}?parentEntityKey=fleet.vehicle&parentId={mine.Vehicle.Id}" : url;
            var page = await PageAsync(own, query);
            Assert.Equal(visible.Id, Assert.Single(page.Items).Id);
            Assert.Equal(1, page.TotalCount);
            Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{url}/{hidden.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{url}/{hidden.Id}/history")).StatusCode);
        }

        Assert.Equal(1, (await PageAsync(own, Vehicles + "?ownerId=me")).TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"{Vehicles}/{unowned.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await own.PutAsJsonAsync($"{Vehicles}/{theirs.Vehicle.Id}", new RecordWriteRequest(new JsonObject { ["notes"] = "x" }, theirs.Vehicle.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await UploadAsync(own, "fleet.vehicle", theirs.Vehicle.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"/api/files?entityKey=fleet.vehicle&recordId={theirs.Vehicle.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await UploadAsync(own, "fleet.vehicle", mine.Vehicle.Id)).StatusCode);

        // Kapsam dışı araca bakım ve belge "bulunamadı" alan hatasıdır.
        Assert.Contains("vehicleId", (await ValidationAsync(await own.PostAsJsonAsync(Maintenances, new RecordWriteRequest(Maintenance(theirs.Vehicle.Id))))).Errors.Keys);
        Assert.Contains("ownerId", (await ValidationAsync(await own.PostAsJsonAsync(Credentials, new RecordWriteRequest(Credential(theirs.Vehicle.Id))))).Errors.Keys);

        // Atama kapsamı dışındaki üyeye atama alan hatasıdır (bakım aracın sürümünü artırdığı için güncel hali okunur).
        mine = mine with { Vehicle = await GetAsync(own, $"{Vehicles}/{mine.Vehicle.Id}") };
        Assert.Contains("ownerId", (await ValidationAsync(await own.PutAsJsonAsync($"{Vehicles}/{mine.Vehicle.Id}",
            new RecordWriteRequest(new JsonObject { ["ownerId"] = s.Mate.Id.ToString() }, mine.Vehicle.Version)))).Errors.Keys);
        var values = Vehicle("34OWN02");
        values["ownerId"] = s.Mate.Id.ToString();
        Assert.Contains("ownerId", (await ValidationAsync(await own.PostAsJsonAsync(Vehicles, new RecordWriteRequest(values)))).Errors.Keys);

        // Plaka tekilliği kapsamsızdır; ileti sorumlu ya da kimlik sızdırmaz.
        var taken = await ValidationAsync(await own.PostAsJsonAsync(Vehicles, new RecordWriteRequest(Vehicle("34THR01"))));
        string message = string.Join(' ', taken.Errors["plate"]);
        Assert.DoesNotContain(theirs.Vehicle.Id.ToString(), message);
        Assert.DoesNotContain(s.Manager.Id.ToString(), message);

        // Tümü kapsamı değişmez.
        Assert.Equal(3, (await PageAsync(manager, Vehicles)).TotalCount);
        Assert.Equal(2, (await PageAsync(manager, Maintenances)).TotalCount);
        Assert.Equal(2, (await PageAsync(manager, Credentials)).TotalCount);
    }

    [Fact]
    public async Task Team_and_unit_scopes_add_their_members()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var admin = await LoginAsync(s.Admin);
        using var own = await LoginAsync(s.Own);
        using var mate = await LoginAsync(s.Mate);
        var mine = await ChainAsync(own, "34EKP01");
        var mates = await ChainAsync(mate, "34EKP02");
        var others = await ChainAsync(manager, "34EKP03");

        await factory.CreateRoleAsync(s.TenantId, All, Scope.Team, s.Own);
        await TeamAsync(admin, s.TenantId, s.Own, s.Mate);
        using var team = await LoginAsync(s.Own);
        Assert.Equal(new[] { mine.Vehicle.Id, mates.Vehicle.Id }.Order(), (await PageAsync(team, Vehicles)).Items.Select(i => i.Id).Order());
        Assert.Equal(2, (await PageAsync(team, Maintenances)).TotalCount);

        Guid unit = await HrDepartments.CreateAsync(admin, "Filo");
        await HrDepartments.MoveAsync(admin, factory, s.Outsider.Id, s.TenantId, unit);
        await HrDepartments.MoveAsync(admin, factory, s.Mate.Id, s.TenantId, unit);
        await factory.CreateRoleAsync(s.TenantId, All, Scope.Unit, s.Outsider);
        using var member = await LoginAsync(s.Outsider);
        Assert.Equal(mates.Vehicle.Id, Assert.Single((await PageAsync(member, Vehicles)).Items).Id);
        Assert.Equal(mates.Credential.Id, Assert.Single((await PageAsync(member, Credentials)).Items).Id);
        Assert.Equal(HttpStatusCode.NotFound, (await member.GetAsync($"{Vehicles}/{others.Vehicle.Id}")).StatusCode);

        Guid child = await HrDepartments.CreateAsync(admin, "Alt filo", unit);
        await HrDepartments.MoveAsync(admin, factory, s.Mate.Id, s.TenantId, child);
        await factory.CreateRoleAsync(s.TenantId, All, Scope.UnitAndBelow, s.Outsider);
        using var parent = await LoginAsync(s.Outsider);
        Assert.Equal(mates.Vehicle.Id, Assert.Single((await PageAsync(parent, Vehicles)).Items).Id);
    }

    [Fact]
    public async Task Read_without_update_scope_is_forbidden_to_write()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        var theirs = await ChainAsync(manager, "34OKU01");
        var role = await factory.CreateRoleAsync(s.TenantId, All, Scope.All, s.Own);
        using (var scope = factory.OpenScope(s.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.RoleScopeOperationOverrides.Add(new RoleScopeOperationOverride(role.Id, "fleet.vehicle", RecordScopeOperation.Update, Scope.Own));
            await db.SaveChangesAsync();
        }

        using var reader = await LoginAsync(s.Own);
        foreach (var (url, record) in new[] { (Vehicles, theirs.Vehicle), (Maintenances, theirs.Maintenance), (Credentials, theirs.Credential) })
        {
            Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync($"{url}/{record.Id}")).StatusCode);
            var update = await reader.PutAsJsonAsync($"{url}/{record.Id}", new RecordWriteRequest(new JsonObject(), record.Version));
            Assert.True(update.StatusCode == HttpStatusCode.Forbidden, $"{url}: {(int)update.StatusCode} {await update.Content.ReadAsStringAsync()}");
        }

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync($"{Maintenances}/{theirs.Maintenance.Id}?version={theirs.Maintenance.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Maintenances, new RecordWriteRequest(Maintenance(theirs.Vehicle.Id)))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsJsonAsync(Credentials, new RecordWriteRequest(Credential(theirs.Vehicle.Id)))).StatusCode);
        foreach (var (entity, id) in new[] { ("fleet.vehicle", theirs.Vehicle.Id), ("fleet.maintenance", theirs.Maintenance.Id), ("core.credential", theirs.Credential.Id) })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await UploadAsync(reader, entity, id)).StatusCode);
        }

        foreach (var (entity, id) in new[] { ("fleet.vehicle", theirs.Vehicle.Id), ("fleet.maintenance", theirs.Maintenance.Id) })
        {
            var note = await reader.PostAsJsonAsync(Notes, new RecordWriteRequest(Note(entity, id)));
            Assert.True(note.StatusCode == HttpStatusCode.Forbidden, $"{entity}: {(int)note.StatusCode} {await note.Content.ReadAsStringAsync()}");
        }

        // Araç okuma izni olmayan 403 alır.
        using var outsider = await LoginAsync(s.Outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(Vehicles)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync($"{Vehicles}/{theirs.Vehicle.Id}")).StatusCode);
    }

    [Fact]
    public async Task Timeline_and_handover_follow_the_owner()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var manager = await LoginAsync(s.Manager);
        using var mate = await LoginAsync(s.Mate);
        var created = await admin.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Servis {Guid.NewGuid():N}"[..20], null, null, null, null, null, null));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var company = (await created.Content.ReadFromJsonAsync<CompanyDto>())!;
        var theirs = await PostAsync(manager, Vehicles, Vehicle("34DEV01"));
        var mine = await PostAsync(mate, Vehicles, Vehicle("34DEV02"));
        var passive = Vehicle("34DEV03");
        passive["status"] = "passive";
        var retired = await PostAsync(mate, Vehicles, passive);
        foreach (var vehicle in new[] { theirs, mine })
        {
            var values = Maintenance(vehicle.Id);
            values["supplierPartyId"] = company.PartyId!.Value.ToString();
            await PostAsync(manager, Maintenances, values);
        }

        // Firma herkese açık kalsın diye yalnız araç okuma kapsamı daraltılır.
        var role = await factory.CreateRoleAsync(s.TenantId, [.. All, Modulix.Modules.Crm.CrmModule.Permissions.CompaniesRead], Scope.All, s.Mate);
        using (var scope = factory.OpenScope(s.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.RoleScopeOverrides.Add(new RoleScopeOverride(role.Id, "fleet.vehicle", Scope.Own));
            await db.SaveChangesAsync();
        }

        using var scoped = await LoginAsync(s.Mate);
        var timeline = (await scoped.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?sources=fleet.maintenance"));
        // Yalnız kendi aracının bakımı gelir.
        Assert.Equal("34DEV02", Assert.Single(timeline!.Items).Title);

        var types = (await admin.GetFromJsonAsync<List<RoleScopeTypeDto>>("/api/roles/scope-types"))!;
        Assert.Contains(types, t => t.EntityKey == "fleet.vehicle");
        Guid leaver = await factory.GetMembershipIdAsync(s.Mate.Id, s.TenantId);
        Guid receiver = await factory.GetMembershipIdAsync(s.Own.Id, s.TenantId);
        var owned = (await admin.GetFromJsonAsync<List<OwnedRecordsDto>>($"/api/users/{leaver}/owned-records"))!;
        Assert.Equal(1, owned.Single(o => o.Label == "araç").Count);

        var disabled = await admin.PostAsJsonAsync($"/api/users/{leaver}/disable", new DisableUserRequest(receiver));
        Assert.True(disabled.StatusCode == HttpStatusCode.NoContent, await disabled.Content.ReadAsStringAsync());
        Assert.Equal(s.Own.Id, Owner(await GetAsync(manager, $"{Vehicles}/{mine.Id}")));
        Assert.Equal(s.Mate.Id, Owner(await GetAsync(manager, $"{Vehicles}/{retired.Id}")));

        // Sorumlusu artık etkin olmayan araç, sorumlu değiştirilmeden güncellenebilir.
        var current = await GetAsync(manager, $"{Vehicles}/{retired.Id}");
        await PutAsync(manager, Vehicles, current, new JsonObject { ["ownerId"] = s.Mate.Id.ToString(), ["notes"] = "arşiv" });
    }

    [Fact]
    public async Task Another_tenant_reaches_nothing_and_cannot_be_made_owner()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var managerA = await LoginAsync(a.Manager);
        using var managerB = await LoginAsync(b.Manager);
        var chain = await ChainAsync(managerA, "34IZO01");

        foreach (var (url, record) in new[] { (Vehicles, chain.Vehicle), (Maintenances, chain.Maintenance), (Credentials, chain.Credential) })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await managerB.GetAsync($"{url}/{record.Id}")).StatusCode);
            Assert.Equal(0, (await PageAsync(managerB, url)).TotalCount);
        }

        var values = Vehicle("34IZO02");
        values["ownerId"] = a.Manager.Id.ToString();
        Assert.Contains("ownerId", (await ValidationAsync(await managerB.PostAsJsonAsync(Vehicles, new RecordWriteRequest(values)))).Errors.Keys);
        var own = await PostAsync(managerB, Vehicles, Vehicle("34IZO03"));
        Assert.Contains("ownerId", (await ValidationAsync(await managerB.PutAsJsonAsync($"{Vehicles}/{own.Id}",
            new RecordWriteRequest(new JsonObject { ["ownerId"] = a.Manager.Id.ToString() }, own.Version)))).Errors.Keys);
    }

    [Fact]
    public async Task Logistics_vehicle_pickers_ignore_the_owner_scope_only_for_writers_of_the_source()
    {
        var s = await SetUpAsync();
        await factory.SetModuleAsync(s.TenantId, "logistics", enabled: true);
        using var manager = await LoginAsync(s.Manager);
        var theirs = await PostAsync(manager, Vehicles, Vehicle("34SEC01"));
        await factory.CreateRoleAsync(s.TenantId, [VehiclesRead, LogisticsModule.Permissions.TripsRead, LogisticsModule.Permissions.TripsWrite], Scope.Own, s.Own);
        await factory.CreateRoleAsync(s.TenantId, [VehiclesRead, LogisticsModule.Permissions.TripsRead], Scope.Own, s.Mate);
        await factory.CreateRoleAsync(s.TenantId, [LogisticsModule.Permissions.TripsRead, LogisticsModule.Permissions.TripsWrite], Scope.All, s.Outsider);
        using var dispatcher = await LoginAsync(s.Own);
        using var reader = await LoginAsync(s.Mate);
        using var blind = await LoginAsync(s.Outsider);

        foreach (string key in new[] { LogisticsLookupDefinitions.TripVehicle, LogisticsLookupDefinitions.TripTrailer })
        {
            var item = Assert.Single(await SearchAsync(dispatcher, key));
            Assert.Equal("34SEC01", item.Label);
            Assert.Empty(await SearchAsync(reader, key));
            Assert.Equal("34SEC01", (await ResolveAsync(dispatcher, key, theirs.Id)).Label);
            var hidden = await ResolveAsync(reader, key, theirs.Id);
            Assert.True(hidden.Unavailable);
            Assert.Null(hidden.Label);
        }

        // Sürücü formunun seçicisi sürücü yazma izni ister.
        Assert.Empty(await SearchAsync(dispatcher, LogisticsLookupDefinitions.DriverVehicle));
        Assert.Equal(0, (await PageAsync(dispatcher, Vehicles)).TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await dispatcher.GetAsync($"{Vehicles}/{theirs.Id}")).StatusCode);
        // Araç okuma izni olmayan seçiciyle de filoyu göremez.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await blind.GetAsync($"/api/lookups/{LogisticsLookupDefinitions.TripVehicle}/search")).StatusCode);
    }

    [Fact]
    public async Task Another_tenants_vehicle_is_not_reachable_through_the_exempt_pickers()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        await factory.SetModuleAsync(a.TenantId, "logistics", enabled: true);
        await factory.SetModuleAsync(b.TenantId, "logistics", enabled: true);
        using var managerA = await LoginAsync(a.Manager);
        using var managerB = await LoginAsync(b.Manager);
        var foreign = await PostAsync(managerA, Vehicles, Vehicle("34YAB01"));
        await PostAsync(managerB, Vehicles, Vehicle("34YER01"));
        await factory.CreateRoleAsync(b.TenantId,
            [VehiclesRead, LogisticsModule.Permissions.TripsRead, LogisticsModule.Permissions.TripsWrite,
                LogisticsModule.Permissions.DriversRead, LogisticsModule.Permissions.DriversWrite], Scope.Own, b.Own);
        using var dispatcher = await LoginAsync(b.Own);

        foreach (string key in new[]
        {
            LogisticsLookupDefinitions.TripVehicle, LogisticsLookupDefinitions.TripTrailer, LogisticsLookupDefinitions.DriverVehicle,
        })
        {
            Assert.Equal("34YER01", Assert.Single(await SearchAsync(dispatcher, key)).Label);
            var resolved = await ResolveAsync(dispatcher, key, foreign.Id);
            Assert.True(resolved.Unavailable);
            Assert.Null(resolved.Label);
        }
    }

    [Fact]
    public async Task Driver_form_picker_lists_the_whole_fleet_for_a_narrow_scoped_driver_writer()
    {
        var s = await SetUpAsync();
        await factory.SetModuleAsync(s.TenantId, "logistics", enabled: true);
        using var manager = await LoginAsync(s.Manager);
        var first = await PostAsync(manager, Vehicles, Vehicle("34SUR01"));
        await PostAsync(manager, Vehicles, Vehicle("34SUR02"));
        await factory.CreateRoleAsync(s.TenantId,
            [VehiclesRead, VehiclesWrite, LogisticsModule.Permissions.DriversRead, LogisticsModule.Permissions.DriversWrite], Scope.Own, s.Own);
        using var writer = await LoginAsync(s.Own);
        await PostAsync(writer, Vehicles, Vehicle("34SUR03"));

        var items = await SearchAsync(writer, LogisticsLookupDefinitions.DriverVehicle);
        Assert.Equal(["34SUR01", "34SUR02", "34SUR03"], items.Select(i => i.Label!).Order());
        Assert.Equal("34SUR01", (await ResolveAsync(writer, LogisticsLookupDefinitions.DriverVehicle, first.Id)).Label);
        // Muafiyet yalnız seçicidedir; liste ve kayıt kapsamlı kalır.
        Assert.Equal(1, (await PageAsync(writer, Vehicles)).TotalCount);
        Assert.Equal(HttpStatusCode.NotFound, (await writer.GetAsync($"{Vehicles}/{first.Id}")).StatusCode);
    }

    [Fact]
    public async Task A_vehicle_chosen_outside_the_owner_scope_can_be_put_on_a_trip()
    {
        var s = await SetUpAsync();
        await factory.SetModuleAsync(s.TenantId, "logistics", enabled: true);
        using var manager = await LoginAsync(s.Manager);
        var values = Vehicle("34SFR09");
        values["kindKey"] = "Truck";
        var theirs = await PostAsync(manager, Vehicles, values);
        await factory.CreateRoleAsync(s.TenantId,
            [VehiclesRead, LogisticsModule.Permissions.TripsRead, LogisticsModule.Permissions.TripsWrite], Scope.Own, s.Own);
        using var dispatcher = await LoginAsync(s.Own);
        Assert.Equal(HttpStatusCode.NotFound, (await dispatcher.GetAsync($"{Vehicles}/{theirs.Id}")).StatusCode);

        var trip = await PostAsync(dispatcher, "/api/records/logistics.trip", new JsonObject
        {
            ["plannedStart"] = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["vehicleId"] = theirs.Id.ToString(),
        });
        Assert.Equal(theirs.Id.ToString(), trip.Values["vehicleId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Hidden_vehicle_children_cannot_be_changed_deleted_or_downloaded()
    {
        var s = await SetUpAsync();
        using var manager = await LoginAsync(s.Manager);
        using var own = await LoginAsync(s.Own);
        var theirs = await ChainAsync(manager, "34GIZ01");
        var uploaded = await UploadAsync(manager, "fleet.vehicle", theirs.Vehicle.Id);
        Assert.True(uploaded.StatusCode == HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync());
        var file = (await uploaded.Content.ReadFromJsonAsync<StoredFileDto>())!;

        foreach (var (url, record) in new[] { (Maintenances, theirs.Maintenance), (Credentials, theirs.Credential) })
        {
            var update = await own.PutAsJsonAsync($"{url}/{record.Id}", new RecordWriteRequest(new JsonObject(), record.Version));
            Assert.True(update.StatusCode == HttpStatusCode.NotFound, $"{url}: {(int)update.StatusCode} {await update.Content.ReadAsStringAsync()}");
            var delete = await own.DeleteAsync($"{url}/{record.Id}?version={record.Version}");
            Assert.True(delete.StatusCode == HttpStatusCode.NotFound, $"{url}: {(int)delete.StatusCode} {await delete.Content.ReadAsStringAsync()}");
            Assert.Equal(record.Version, (await GetAsync(manager, $"{url}/{record.Id}")).Version);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await own.GetAsync($"/api/files/{file.Id}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/files/{file.Id}/content")).StatusCode);
    }

    // --- yardımcılar ---

    private sealed record Setup(Guid TenantId, ModulixUser Admin, ModulixUser Manager, ModulixUser Own, ModulixUser Mate, ModulixUser Outsider);

    private sealed record Chain(RecordResponse Vehicle, RecordResponse Maintenance, RecordResponse Credential, RecordResponse Note);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "fleet", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var manager = await factory.CreateUserAsync(tenant);
        var own = await factory.CreateUserAsync(tenant);
        var mate = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.CreateRoleAsync(tenant.Id, All, Scope.All, manager);
        await factory.CreateRoleAsync(tenant.Id, All, Scope.Own, own, mate);
        return new Setup(tenant.Id, admin, manager, own, mate, outsider);
    }

    private async Task TeamAsync(HttpClient admin, Guid tenantId, params ModulixUser[] users)
    {
        var created = await admin.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Filo ekibi", null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var team = (await created.Content.ReadFromJsonAsync<TeamDetailDto>())!;
        var members = new List<Guid>();
        foreach (var user in users)
        {
            members.Add(await factory.GetMembershipIdAsync(user.Id, tenantId));
        }

        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest([.. members]))).StatusCode);
    }

    private static async Task<Chain> ChainAsync(HttpClient client, string plate)
    {
        var vehicle = await PostAsync(client, Vehicles, Vehicle(plate));
        var maintenance = await PostAsync(client, Maintenances, Maintenance(vehicle.Id));
        var credential = await PostAsync(client, Credentials, Credential(vehicle.Id));
        var note = await PostAsync(client, Notes, Note("fleet.vehicle", vehicle.Id));
        return new Chain(vehicle, maintenance, credential, note);
    }

    private static JsonObject Vehicle(string plate) => new() { ["plate"] = plate };

    private static JsonObject Maintenance(Guid vehicle) => new()
    {
        ["vehicleId"] = vehicle.ToString(), ["kindKey"] = "Periodic", ["performedOn"] = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
    };

    private static JsonObject Credential(Guid vehicle) => new()
    {
        ["ownerEntityKey"] = "fleet.vehicle", ["ownerId"] = vehicle.ToString(), ["typeKey"] = "Inspection",
    };

    private static JsonObject Note(string entity, Guid id) => new() { ["parentEntityKey"] = entity, ["parentId"] = id.ToString(), ["body"] = "Not" };

    private static Guid? Owner(RecordResponse record) => record.Values["ownerId"] is { } node ? Guid.Parse(node.GetValue<string>()) : null;

    private static Task<HttpResponseMessage> UploadAsync(HttpClient client, string entityKey, Guid recordId)
    {
        var file = new ByteArrayContent([.. Encoding.ASCII.GetBytes("%PDF-1.4\n" + Guid.NewGuid())]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        var form = new MultipartFormDataContent
        {
            { new StringContent(entityKey), "entityKey" },
            { new StringContent(recordId.ToString()), "recordId" },
            { file, "file", "belge.pdf" },
        };
        return client.PostAsync("/api/files", form);
    }

    private static async Task<IReadOnlyList<LookupItemDto>> SearchAsync(HttpClient client, string key) =>
        (await client.GetFromJsonAsync<LookupPageDto>($"/api/lookups/{key}/search?pageSize=50"))!.Items;

    private static async Task<LookupItemDto> ResolveAsync(HttpClient client, string key, Guid id)
    {
        var response = await client.PostAsJsonAsync($"/api/lookups/{key}/resolve", new ResolveLookupRequest([id]));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return Assert.Single((await response.Content.ReadFromJsonAsync<LookupResolveDto>())!.Items);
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

    private static async Task<RecordResponse> PutAsync(HttpClient client, string url, RecordResponse record, JsonObject values)
    {
        var response = await client.PutAsJsonAsync($"{url}/{record.Id}", new RecordWriteRequest(values, record.Version));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static async Task<ValidationProblemDetails> ValidationAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<ValidationProblemDetails>())!;
    }
}
