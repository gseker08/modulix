using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Platform;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using CrmPermissions = Modulix.Modules.Crm.CrmModule.Permissions;
using FleetPermissions = Modulix.Modules.Fleet.FleetModule.Permissions;
using HrPermissions = Modulix.Modules.Hr.HrModule.Permissions;
using LogisticsPermissions = Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;
using WarehousePermissions = Modulix.Modules.Warehouse.WarehouseModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// <c>GET /api/records/{tür}/allowed</c>: güncelleme ve silme bayrakları gerçek PUT/DELETE kararıyla tutarlıdır (tam ve dar kapsam, sürücü),
/// okunamayan ve olmayan kayıt aynı yanıtı alır, izinsiz okuma 403, salt okunur lisansta bayraklar kapalıdır.
/// </summary>
public class RecordAllowedActionsTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Targets = "crm.sales-target";
    private const string Declarations = "warehouse.customs-declaration";
    private const string Lines = "warehouse.customs-declaration-line";
    private const string Vehicles = "fleet.vehicle";
    private const string Trips = "logistics.trip";
    private const string Stops = "logistics.trip-stop";
    private const string Requests = "logistics.transport-request";
    private const string Shipments = "logistics.shipment";
    private const string Employees = "hr.employee";

    private static readonly DateOnly Start = new(2033, 1, 1);
    private static readonly DateOnly End = new(2033, 1, 31);

    [Fact]
    public async Task Sales_target_flags_match_the_write_decision_for_full_and_narrow_scopes()
    {
        var tenant = await TenantAsync("crm");
        string[] permissions = [CrmPermissions.SalesTargetsRead, CrmPermissions.SalesTargetsManage];
        var admin = await ClientAsync(tenant, permissions, Scope.All);
        var meUser = await factory.CreateUserAsync(tenant);
        var mateUser = await factory.CreateUserAsync(tenant);
        Guid team = await CreateTeamAsync(tenant.Id, meUser, mateUser);
        Guid company = await TargetAsync(admin, "Tenant", null, null);
        Guid mine = await TargetAsync(admin, "User", meUser.Id, null);
        Guid mates = await TargetAsync(admin, "User", mateUser.Id, null);
        Guid teams = await TargetAsync(admin, "Team", null, team);
        var rep = await ClientAsync(tenant, permissions, Scope.Own, meUser);

        var flags = await AllowedAsync(rep, Targets, company, mine, mates, teams);

        // Başkasının hedefi okunmaz: yanıtta yoktur. Şirket ve üyelikle görülen ekip hedefi okunur ama yazılamaz.
        Assert.Equal(new[] { company, mine, teams }.Order(), flags.Keys.Order());
        AssertFlags(flags[company], false, false);
        AssertFlags(flags[teams], false, false);
        AssertFlags(flags[mine], true, true);
        foreach (Guid id in new[] { company, teams, mine })
        {
            await AssertConsistentAsync(rep, Targets, flags[id]);
        }

        var all = await AllowedAsync(admin, Targets, company, mates, teams);
        Assert.All(all.Values, f => AssertFlags(f, true, true));
        await AssertConsistentAsync(admin, Targets, all[company]);
    }

    [Fact]
    public async Task Declaration_and_line_flags_are_closed_for_a_readable_record_of_somebody_else()
    {
        var tenant = await TenantAsync("warehouse", "crm");
        string[] permissions = [WarehousePermissions.DeclarationsRead, WarehousePermissions.DeclarationsWrite];
        var manager = await ClientAsync(tenant,
            [.. permissions, CrmPermissions.CompaniesRead, CrmPermissions.CompaniesWrite], Scope.All);
        var party = await PostAsync(manager, "core.party", new JsonObject
        {
            ["name"] = "Bayrak ithalatçısı", ["taxNumber"] = Guid.NewGuid().ToString("N")[..10], ["relationshipRoles"] = new JsonArray("ithalatci-malik"),
        });
        var theirs = await PostAsync(manager, Declarations, Declaration("ALW-1", party.Id));
        var theirLine = await PostAsync(manager, Lines, Line(theirs.Id));

        // Okuma "Tümü", güncelleme ve silme "Kendi".
        var meUser = await factory.CreateUserAsync(tenant);
        var me = await ClientAsync(tenant, permissions, Scope.All, meUser, async (db, roleId) =>
        {
            foreach (var operation in new[] { Core.Contracts.Authorization.RecordScopeOperation.Update, Core.Contracts.Authorization.RecordScopeOperation.Delete })
            {
                db.RoleScopeOperationOverrides.Add(new RoleScopeOperationOverride(roleId, Declarations, operation, Scope.Own));
            }

            await db.SaveChangesAsync();
        });
        var mine = await PostAsync(me, Declarations, Declaration("ALW-2", party.Id));

        var flags = await AllowedAsync(me, Declarations, theirs.Id, mine.Id);
        AssertFlags(flags[theirs.Id], false, false);
        AssertFlags(flags[mine.Id], true, true);
        var lineFlags = await AllowedAsync(me, Lines, theirLine.Id);
        AssertFlags(lineFlags[theirLine.Id], false, false);

        await AssertConsistentAsync(me, Lines, lineFlags[theirLine.Id]);
        await AssertConsistentAsync(me, Declarations, flags[theirs.Id]);
        await AssertConsistentAsync(me, Declarations, flags[mine.Id]);
    }

    [Fact]
    public async Task A_driver_reads_the_vehicle_and_the_trip_but_gets_closed_flags()
    {
        var tenant = await TenantAsync("fleet", "logistics");
        string[] fleet = [FleetPermissions.VehiclesRead, FleetPermissions.VehiclesWrite];
        string[] trips = [LogisticsPermissions.TripsRead, LogisticsPermissions.TripsWrite];
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        var adminClient = await LoginAsync(admin);
        var manager = await ClientAsync(tenant, [.. fleet, .. trips], Scope.All);
        var driverUser = await factory.CreateUserAsync(tenant);
        var driver = await ClientAsync(tenant, [.. fleet, .. trips], Scope.Own, driverUser);

        var vehicle = await PostAsync(manager, Vehicles, new JsonObject { ["plate"] = "34ALW01", ["kindKey"] = "Truck" });
        var person = await PostAsync(adminClient, "core.person", new JsonObject { ["firstName"] = "Deneme", ["lastName"] = "Sürücü" });
        var card = await PostAsync(adminClient, "logistics.driver", new JsonObject
        {
            ["personId"] = person.Id.ToString(), ["userId"] = driverUser.Id.ToString(), ["defaultVehicleId"] = vehicle.Id.ToString(),
        });
        var trip = await PostAsync(manager, Trips, new JsonObject
        {
            ["plannedStart"] = DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["vehicleId"] = vehicle.Id.ToString(), ["driverId"] = card.Id.ToString(),
        });

        var vehicleFlags = await AllowedAsync(driver, Vehicles, vehicle.Id);
        AssertFlags(vehicleFlags[vehicle.Id], false, false);
        var tripFlags = await AllowedAsync(driver, Trips, trip.Id);
        AssertFlags(tripFlags[trip.Id], false, false);
        await AssertConsistentAsync(driver, Vehicles, vehicleFlags[vehicle.Id]);
        await AssertConsistentAsync(driver, Trips, tripFlags[trip.Id]);

        var own = await AllowedAsync(manager, Vehicles, vehicle.Id);
        AssertFlags(own[vehicle.Id], true, true);
        await AssertConsistentAsync(manager, Vehicles, own[vehicle.Id]);
    }

    [Fact]
    public async Task Another_tenants_record_and_a_missing_record_answer_the_same_and_invalid_requests_are_rejected()
    {
        var tenantA = await TenantAsync("fleet");
        var tenantB = await TenantAsync("fleet");
        string[] fleet = [FleetPermissions.VehiclesRead, FleetPermissions.VehiclesWrite];
        var a = await ClientAsync(tenantA, fleet, Scope.All);
        var b = await ClientAsync(tenantB, fleet, Scope.All);
        var vehicle = await PostAsync(a, Vehicles, new JsonObject { ["plate"] = "34ALW02", ["kindKey"] = "Truck" });

        string other = await b.GetStringAsync($"/api/records/{Vehicles}/allowed?ids={vehicle.Id}");
        string missing = await b.GetStringAsync($"/api/records/{Vehicles}/allowed?ids={Guid.NewGuid()}");
        Assert.Equal(missing, other);
        Assert.Equal("[]", other);

        // Tekrarlanan parametre ve virgülle ayrılmış liste aynı kabul edilir; yinelenen kimlik bir kez döner.
        Assert.Single((await a.GetFromJsonAsync<List<RecordAllowedDto>>($"/api/records/{Vehicles}/allowed?ids={vehicle.Id},{vehicle.Id}&ids={vehicle.Id}"))!);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await a.GetAsync($"/api/records/{Vehicles}/allowed?ids=abc")).StatusCode);
        string many = string.Join(',', Enumerable.Range(0, 101).Select(_ => Guid.NewGuid()));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await a.GetAsync($"/api/records/{Vehicles}/allowed?ids={many}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/api/records/fleet.bilinmeyen/allowed?ids={vehicle.Id}")).StatusCode);

        var noRead = await ClientAsync(tenantA, [FleetPermissions.MaintenanceRead], Scope.All);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.GetAsync($"/api/records/{Vehicles}/allowed?ids={vehicle.Id}")).StatusCode);

        // Yalnız okuma izni: kayıt görünür, bayraklar kapalı.
        var reader = await ClientAsync(tenantA, [FleetPermissions.VehiclesRead], Scope.All);
        var flags = await AllowedAsync(reader, Vehicles, vehicle.Id);
        AssertFlags(flags[vehicle.Id], false, false);
        await AssertConsistentAsync(reader, Vehicles, flags[vehicle.Id]);
    }

    [Fact]
    public async Task A_read_only_license_closes_the_flags()
    {
        var tenant = await TenantAsync("fleet");
        var client = await ClientAsync(tenant, [FleetPermissions.VehiclesRead, FleetPermissions.VehiclesWrite], Scope.All);
        var vehicle = await PostAsync(client, Vehicles, new JsonObject { ["plate"] = "34ALW03", ["kindKey"] = "Truck" });
        AssertFlags((await AllowedAsync(client, Vehicles, vehicle.Id))[vehicle.Id], true, true);

        await factory.SetEntitlementEndAsync(tenant.Id, "fleet", DateTimeOffset.UtcNow.AddDays(-20));

        var flags = await AllowedAsync(client, Vehicles, vehicle.Id);
        AssertFlags(flags[vehicle.Id], false, false);
        await AssertConsistentAsync(client, Vehicles, flags[vehicle.Id]);
    }

    [Fact]
    public async Task Cargo_trip_and_stop_flags_match_the_write_decision_for_full_narrow_and_driver()
    {
        var tenant = await TenantAsync("logistics", "crm");
        string[] permissions =
        [
            LogisticsPermissions.RequestsRead, LogisticsPermissions.RequestsWrite, LogisticsPermissions.RequestsApprove,
            LogisticsPermissions.ShipmentsRead, LogisticsPermissions.ShipmentsWrite, LogisticsPermissions.TripsRead, LogisticsPermissions.TripsWrite,
        ];
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        var adminClient = await LoginAsync(admin);
        var manager = await ClientAsync(tenant, permissions, Scope.All);
        var driverUser = await factory.CreateUserAsync(tenant);
        var driver = await ClientAsync(tenant, permissions, Scope.Own, driverUser);

        // Okuma "Tümü", güncelleme ve silme "Kendi".
        var narrow = await ClientAsync(tenant, permissions, Scope.All, configure: async (db, roleId) =>
        {
            foreach (string entity in new[] { Requests, Shipments, Trips })
            {
                db.RoleScopeOperationOverrides.Add(new RoleScopeOperationOverride(roleId, entity, Core.Contracts.Authorization.RecordScopeOperation.Update, Scope.Own));
                db.RoleScopeOperationOverrides.Add(new RoleScopeOperationOverride(roleId, entity, Core.Contracts.Authorization.RecordScopeOperation.Delete, Scope.Own));
            }

            await db.SaveChangesAsync();
        });

        var customer = await PostAsync(adminClient, "core.party", new JsonObject { ["name"] = "Bayrak müşterisi", ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        var person = await PostAsync(adminClient, "core.person", new JsonObject { ["firstName"] = "Deneme", ["lastName"] = "Sürücü" });
        var card = await PostAsync(adminClient, "logistics.driver", new JsonObject { ["personId"] = person.Id.ToString(), ["userId"] = driverUser.Id.ToString() });
        string day = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var request = await PostAsync(manager, Requests, new JsonObject
        {
            ["customerPartyId"] = customer.Id.ToString(), ["pickupCity"] = "Ankara", ["deliveryCity"] = "İzmir", ["pickupDate"] = day, ["cargoDescription"] = "24 palet",
        });
        var approved = await manager.PostAsJsonAsync($"/api/logistics/requests/{request.Id}/actions", new RunLogisticsActionRequest("approve", request.Version, null));
        Assert.True(approved.IsSuccessStatusCode, await approved.Content.ReadAsStringAsync());
        Guid shipment = Guid.Parse((await approved.Content.ReadFromJsonAsync<RecordResponse>())!.Values["shipmentId"]!.GetValue<string>());
        var trip = await PostAsync(manager, Trips, new JsonObject { ["plannedStart"] = day, ["driverId"] = card.Id.ToString() });
        var assigned = await manager.PostAsJsonAsync($"/api/logistics/trips/{trip.Id}/shipments", new AssignShipmentRequest(shipment));
        Assert.True(assigned.IsSuccessStatusCode, await assigned.Content.ReadAsStringAsync());
        var stop = await PostAsync(manager, Stops, new JsonObject { ["tripId"] = trip.Id.ToString(), ["stopType"] = "border", ["city"] = "Kapıkule" });

        var targets = new (string Entity, Guid Id)[] { (Trips, trip.Id), (Shipments, shipment), (Requests, request.Id), (Stops, stop.Id) };
        foreach (var (entity, id) in targets)
        {
            var closed = (await AllowedAsync(narrow, entity, id))[id];
            AssertFlags(closed, false, false);
            await AssertConsistentAsync(narrow, entity, closed);
        }

        // Sürücü seferi ve sevkiyatı okur, değiştiremez; durağa varış ve not yazar, durağı silemez.
        foreach (var (entity, id) in new[] { (Trips, trip.Id), (Shipments, shipment) })
        {
            var closed = (await AllowedAsync(driver, entity, id))[id];
            AssertFlags(closed, false, false);
            await AssertConsistentAsync(driver, entity, closed);
        }

        var driverStop = (await AllowedAsync(driver, Stops, stop.Id))[stop.Id];
        AssertFlags(driverStop, true, false);
        await AssertConsistentAsync(driver, Stops, driverStop);

        var full = (await AllowedAsync(manager, Trips, trip.Id))[trip.Id];
        AssertFlags(full, true, true);
        var fullShipment = (await AllowedAsync(manager, Shipments, shipment))[shipment];
        AssertFlags(fullShipment, true, true);
        await AssertConsistentAsync(manager, Trips, full);
        await AssertConsistentAsync(manager, Shipments, fullShipment);
    }

    [Fact]
    public async Task Employee_flags_match_the_write_decision_for_full_and_narrow_scopes()
    {
        var tenant = await TenantAsync("hr");
        string[] permissions = [HrPermissions.EmployeesRead, HrPermissions.EmployeesWrite];
        var admin = await ClientAsync(tenant, permissions, Scope.All);
        var bossUser = await factory.CreateUserAsync(tenant);
        var staffUser = await factory.CreateUserAsync(tenant);
        var otherUser = await factory.CreateUserAsync(tenant);

        async Task<Guid> CardAsync(Guid? user, Guid? boss)
        {
            // Kişi kaydı çalışan yazma izniyle açılır.
            var person = await PostAsync(admin, "core.person", new JsonObject { ["firstName"] = "Bayrak", ["lastName"] = Guid.NewGuid().ToString("N")[..8] });
            return (await PostAsync(admin, Employees, new JsonObject
            {
                ["personId"] = person.Id.ToString(), ["hireDate"] = "2026-01-05", ["userId"] = user?.ToString(), ["managerEmployeeId"] = boss?.ToString(),
            })).Id;
        }

        Guid mine = await CardAsync(bossUser.Id, null);
        Guid report = await CardAsync(staffUser.Id, mine);
        Guid other = await CardAsync(otherUser.Id, null);
        var boss = await ClientAsync(tenant, permissions, Scope.Own, bossUser);

        var flags = await AllowedAsync(boss, Employees, mine, report, other);

        // Dar kapsamda yalnız kendi kartı okunur; başkasının kartı yanıtta yoktur ve yazma 404 döner
        // (karttaki yönetici alanı tek başına okuma vermez).
        Assert.Equal(new[] { mine }, flags.Keys);
        AssertFlags(flags[mine], true, true);
        await AssertConsistentAsync(boss, Employees, flags[mine]);
        Assert.Equal(HttpStatusCode.NotFound,
            (await boss.PutAsJsonAsync($"/api/records/{Employees}/{report}", new RecordWriteRequest(new JsonObject(), 1))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await boss.PutAsJsonAsync($"/api/records/{Employees}/{other}", new RecordWriteRequest(new JsonObject(), 1))).StatusCode);

        var full = await AllowedAsync(admin, Employees, mine, report, other);
        Assert.All(full.Values, f => AssertFlags(f, true, true));
        await AssertConsistentAsync(admin, Employees, full[other]);
    }

    private static void AssertFlags(RecordAllowedDto flags, bool update, bool delete) =>
        Assert.Equal((update, delete), (flags.CanUpdate, flags.CanDelete));

    /// <summary>Bayrak kapalıysa yazma 403; açıksa 403/404 dışında bir yanıt (başarı ya da iş kuralı). Silme son denenir.</summary>
    private static async Task AssertConsistentAsync(HttpClient client, string entityKey, RecordAllowedDto flags)
    {
        string url = $"/api/records/{entityKey}/{flags.Id}";
        var record = (await client.GetFromJsonAsync<RecordResponse>(url))!;
        var put = await client.PutAsJsonAsync(url, new RecordWriteRequest(new JsonObject(), record.Version));
        await AssertDecisionAsync(put, flags.CanUpdate);
        long version = (await client.GetFromJsonAsync<RecordResponse>(url))!.Version;
        await AssertDecisionAsync(await client.DeleteAsync($"{url}?version={version}"), flags.CanDelete);
    }

    private static async Task AssertDecisionAsync(HttpResponseMessage response, bool allowed)
    {
        string detail = $"{response.RequestMessage!.Method} {response.RequestMessage.RequestUri}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}";
        if (allowed)
        {
            Assert.False(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, detail);
        }
        else
        {
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, detail);
        }
    }

    private static async Task<Dictionary<Guid, RecordAllowedDto>> AllowedAsync(HttpClient client, string entityKey, params Guid[] ids)
    {
        var response = await client.GetAsync($"/api/records/{entityKey}/allowed?ids={string.Join(',', ids)}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<List<RecordAllowedDto>>())!.ToDictionary(a => a.Id);
    }

    private async Task<Tenant> TenantAsync(params string[] modules)
    {
        var tenant = await factory.CreateTenantAsync();
        foreach (string module in modules)
        {
            await factory.SetModuleAsync(tenant.Id, module, enabled: true);
        }

        return tenant;
    }

    private async Task<HttpClient> ClientAsync(
        Tenant tenant, string[] permissions, Scope scope, ModulixUser? user = null,
        Func<Infrastructure.Persistence.ModulixDbContext, Guid, Task>? configure = null)
    {
        user ??= await factory.CreateUserAsync(tenant);
        var role = await factory.CreateRoleAsync(tenant.Id, permissions, scope, user);
        if (configure is not null)
        {
            using var services = factory.OpenScope(tenant.Id);
            await configure(services.ServiceProvider.GetRequiredService<Infrastructure.Persistence.ModulixDbContext>(), role.Id);
        }

        return await LoginAsync(user);
    }

    private async Task<Guid> CreateTeamAsync(Guid tenantId, params ModulixUser[] users)
    {
        using var scope = factory.OpenScope(tenantId);
        var teams = scope.ServiceProvider.GetRequiredService<ITeamService>();
        var team = await teams.CreateAsync("Bayrak ekibi", null, CancellationToken.None);
        var memberships = new List<Guid>();
        foreach (var user in users)
        {
            memberships.Add(await factory.GetMembershipIdAsync(user.Id, tenantId));
        }

        await teams.SetMembersAsync(team.Id, memberships, CancellationToken.None);
        return team.Id;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<Guid> TargetAsync(HttpClient client, string scopeType, Guid? user, Guid? team)
    {
        var response = await client.PostAsJsonAsync("/api/crm/sales-targets",
            new SaveSalesTargetRequest("WonAmount", scopeType, user, "TRY", Start, End, 100m, ScopeTeamId: team));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SalesTargetDto>())!.Id;
    }

    private static async Task<RecordResponse> PostAsync(HttpClient client, string entityKey, JsonObject values)
    {
        var response = await client.PostAsJsonAsync($"/api/records/{entityKey}", new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{entityKey}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

    private static JsonObject Declaration(string number, Guid importer) => new()
    {
        ["registrationNo"] = number, ["registrationDate"] = "2026-03-10", ["importerPartyId"] = importer.ToString(),
    };

    private static JsonObject Line(Guid declarationId) => new()
    {
        ["declarationId"] = declarationId.ToString(), ["lineNo"] = 1, ["gtip"] = "0902.30.00", ["description"] = "Siyah çay",
        ["containerTypeKey"] = "Pallet", ["containerCount"] = 1, ["grossKg"] = 100, ["netKg"] = 90,
        ["originCountryKey"] = "CN", ["quantity"] = 10, ["unitKey"] = "Kilogram",
    };
}
