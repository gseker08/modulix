using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Fleet;
using Modulix.Shared.Records;
using Modulix.Shared.Warehouse;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Müşteri zaman çizelgesinin Depo ve Filo kaynakları (ADR-0053, dilim 2g ve 2h): firmanın ithalatçı olduğu beyannameler, malik olduğu partiler ve
/// servis firması olduğu bakım kayıtları CRM kayıtlarıyla aynı akışta görünür. Mutlu yol (satır, sıralama, kaynak süzgeci, sayfalama), başka
/// firmanın kaydı gelmez ve geçersiz süzgeç reddedilir, tenant izolasyonu, izin ve modül kapalıyken kaynak yok.
/// </summary>
public class CustomerTimelineWarehouseFleetTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string DeclarationSource = "warehouse.customs-declarations";
    private const string LotSource = "warehouse.lots";
    private const string MaintenanceSource = "fleet.maintenance";
    private const string Parties = "/api/records/core.party";
    private const string Declarations = "/api/records/" + WarehouseAccess.CustomsDeclarationEntityKey;
    private const string Lots = "/api/records/" + WarehouseAccess.LotEntityKey;
    private const string Maintenance = "/api/records/" + FleetAccess.MaintenanceEntityKey;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Timeline_includes_declarations_lots_and_maintenance_newest_first_with_source_filter_and_paging()
    {
        var (_, admin, _) = await TenantWithAdminAsync();
        using var client = await LoginAsync(admin);
        var company = await CreateCompanyAsync(client, "Depo Müşterisi A.Ş.", "ithalatci-malik");
        Guid party = company.PartyId!.Value;

        var declaration = await PostAsync(client, Declarations, new JsonObject
        {
            ["registrationNo"] = "BEY-TL-1", ["registrationDate"] = Iso(Today), ["importerPartyId"] = party.ToString(),
        });
        var item = await PostAsync(client, "/api/records/warehouse.stock-item", new JsonObject { ["code"] = "URUN-TL", ["name"] = "Ürün" });
        var lot = await PostAsync(client, Lots, new JsonObject { ["lotNo"] = "LOT-TL-1", ["stockItemId"] = item.Id.ToString(), ["ownerPartyId"] = party.ToString() });
        var vehicle = await PostAsync(client, "/api/records/" + FleetAccess.VehicleEntityKey, new JsonObject { ["plate"] = "34TLX01" });
        var maintenance = await PostAsync(client, Maintenance, new JsonObject
        {
            ["vehicleId"] = vehicle.Id.ToString(), ["kindKey"] = "Periodic", ["performedOn"] = Iso(Today), ["supplierPartyId"] = party.ToString(),
            ["cost"] = 1500, ["currency"] = "TRY",
        });

        // Başka firmanın kayıtları çizelgeye girmez.
        var other = await CreateCompanyAsync(client, "Başka Ltd.", "ithalatci-malik");
        await PostAsync(client, Declarations, new JsonObject
        {
            ["registrationNo"] = "BEY-TL-OTHER", ["registrationDate"] = Iso(Today), ["importerPartyId"] = other.PartyId!.Value.ToString(),
        });

        var timeline = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Contains(DeclarationSource, timeline.Sources);
        Assert.Contains(LotSource, timeline.Sources);
        Assert.Contains(MaintenanceSource, timeline.Sources);
        Assert.Equal([maintenance.Id, lot.Id, declaration.Id], timeline.Items.Select(i => i.RecordId));
        Assert.Equal("34TLX01", timeline.Items[0].Title);
        Assert.Equal("Periodic", timeline.Items[0].Type);
        Assert.Equal("LOT-TL-1", timeline.Items[1].Title);
        Assert.Equal("BEY-TL-1", timeline.Items[2].Title);
        Assert.Equal("Draft", timeline.Items[2].Status);
        Assert.NotNull(timeline.Items[2].Type);

        // Açık iş bildirilmez: özet şeridinde bu kaynaklar yok.
        var summary = (await client.GetFromJsonAsync<CustomerTimelineSummaryDto>($"/api/crm/companies/{company.Id}/timeline/summary"))!;
        Assert.DoesNotContain(summary.Open, o => o.Source is DeclarationSource or LotSource or MaintenanceSource);

        // Kaynak süzgeci ve imleçli sayfalama.
        var onlyLots = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?sources={LotSource}"))!;
        Assert.Equal(lot.Id, Assert.Single(onlyLots.Items).RecordId);
        var first = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?take=1"))!;
        var before = Uri.EscapeDataString(first.NextBefore!.Value.ToString("O", CultureInfo.InvariantCulture));
        var second = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?take=1&before={before}"))!;
        Assert.Equal(lot.Id, Assert.Single(second.Items).RecordId);
    }

    [Fact]
    public async Task Timeline_is_empty_for_a_company_without_records_and_rejects_invalid_filters()
    {
        var (_, admin, _) = await TenantWithAdminAsync();
        using var client = await LoginAsync(admin);
        var company = await CreateCompanyAsync(client, "Kayıtsız A.Ş.");

        var timeline = (await client.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Contains(DeclarationSource, timeline.Sources);
        Assert.Contains(LotSource, timeline.Sources);
        Assert.Contains(MaintenanceSource, timeline.Sources);
        Assert.Empty(timeline.Items);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/crm/companies/{company.Id}/timeline?sources=warehouse.nope")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync($"{Declarations}?createdBefore=not-a-time")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync($"{Lots}?createdBefore=not-a-time")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.GetAsync($"{Maintenance}?createdBefore=not-a-time")).StatusCode);
    }

    [Fact]
    public async Task Timeline_never_shows_another_tenants_records()
    {
        var (_, adminA, _) = await TenantWithAdminAsync();
        var (_, adminB, _) = await TenantWithAdminAsync();
        using var clientA = await LoginAsync(adminA);
        using var clientB = await LoginAsync(adminB);
        var companyA = await CreateCompanyAsync(clientA, "A Tenant A.Ş.", "ithalatci-malik");
        await PostAsync(clientA, Declarations, new JsonObject
        {
            ["registrationNo"] = "BEY-ISO-1", ["registrationDate"] = Iso(Today), ["importerPartyId"] = companyA.PartyId!.Value.ToString(),
        });
        var companyB = await CreateCompanyAsync(clientB, "B Tenant A.Ş.");

        Assert.Equal(HttpStatusCode.NotFound, (await clientB.GetAsync($"/api/crm/companies/{companyA.Id}/timeline")).StatusCode);
        var own = (await clientB.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{companyB.Id}/timeline"))!;
        Assert.Contains(DeclarationSource, own.Sources);
        Assert.Empty(own.Items);

        // Depo ve Filo süzgeçleri de başka tenant'ın firmasına uzanmaz.
        var vehicleA = await PostAsync(clientA, "/api/records/" + FleetAccess.VehicleEntityKey, new JsonObject { ["plate"] = "34ISO01" });
        await PostAsync(clientA, Maintenance, new JsonObject
        {
            ["vehicleId"] = vehicleA.Id.ToString(), ["kindKey"] = "Periodic", ["performedOn"] = Iso(Today), ["supplierPartyId"] = companyA.PartyId!.Value.ToString(),
        });
        Assert.Contains(MaintenanceSource, own.Sources);
        Assert.Empty((await clientB.GetFromJsonAsync<RecordPageResponse>($"{Declarations}?importerPartyId={companyA.PartyId}"))!.Items);
        Assert.Empty((await clientB.GetFromJsonAsync<RecordPageResponse>($"{Maintenance}?supplierPartyId={companyA.PartyId}"))!.Items);
    }

    [Fact]
    public async Task Timeline_warehouse_and_fleet_sources_follow_permission_and_closed_module()
    {
        var (tenant, admin, operatingId) = await TenantWithAdminAsync();
        using var adminClient = await LoginAsync(admin);
        var company = await CreateCompanyAsync(adminClient, "Yetki A.Ş.", "ithalatci-malik");
        var declaration = await PostAsync(adminClient, Declarations, new JsonObject
        {
            ["registrationNo"] = "BEY-YTK-1", ["registrationDate"] = Iso(Today), ["importerPartyId"] = company.PartyId!.Value.ToString(),
        });

        var vehicle = await PostAsync(adminClient, "/api/records/" + FleetAccess.VehicleEntityKey, new JsonObject { ["plate"] = "34YTK01" });
        var maintenance = await PostAsync(adminClient, Maintenance, new JsonObject
        {
            ["vehicleId"] = vehicle.Id.ToString(), ["kindKey"] = "Periodic", ["performedOn"] = Iso(Today), ["supplierPartyId"] = company.PartyId!.Value.ToString(),
        });

        // Depo ve Filo izni yok: kaynaklar da satırlar da yok.
        var crmOnly = await factory.CreateUserAsync(tenant);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(crmOnly.Id, tenant.Id), operatingId);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead], Scope.All, crmOnly);
        using var crmOnlyClient = await LoginAsync(crmOnly);
        var without = (await crmOnlyClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.DoesNotContain(without.Sources, s => s.StartsWith("warehouse.", StringComparison.Ordinal) || s.StartsWith("fleet.", StringComparison.Ordinal));
        Assert.Empty(without.Items);

        // Yalnız beyanname okuma izni: yalnız o kaynak.
        var reader = await factory.CreateUserAsync(tenant);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(reader.Id, tenant.Id), operatingId);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, WarehouseAccess.DeclarationsRead], Scope.All, reader);
        using var readerClient = await LoginAsync(reader);
        var visible = (await readerClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Equal([DeclarationSource], visible.Sources.Where(s => s.StartsWith("warehouse.", StringComparison.Ordinal) || s.StartsWith("fleet.", StringComparison.Ordinal)));
        Assert.Equal([declaration.Id], visible.Items.Select(i => i.RecordId));

        // Yalnız bakım okuma izni (araç izni yok): bakım satırı gelir ama araç plakası gösterilmez.
        var mechanic = await factory.CreateUserAsync(tenant);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(mechanic.Id, tenant.Id), operatingId);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, FleetAccess.MaintenanceRead], Scope.All, mechanic);
        using var mechanicClient = await LoginAsync(mechanic);
        var maintenanceOnly = (await mechanicClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.Equal([MaintenanceSource], maintenanceOnly.Sources.Where(s => s.StartsWith("warehouse.", StringComparison.Ordinal) || s.StartsWith("fleet.", StringComparison.Ordinal)));
        var row = Assert.Single(maintenanceOnly.Items);
        Assert.Equal(maintenance.Id, row.RecordId);
        Assert.Equal(string.Empty, row.Title);

        // Araç izni olan yönetici plakayı görür.
        var full = (await adminClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline?sources={MaintenanceSource}"))!;
        Assert.Equal("34YTK01", Assert.Single(full.Items).Title);

        // Filo modülü kapalıyken bakım kaynağı ve satırı kaybolur.
        await factory.SetModuleAsync(tenant.Id, FleetAccess.ModuleKey, enabled: false);
        var fleetClosed = (await adminClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.DoesNotContain(MaintenanceSource, fleetClosed.Sources);
        Assert.DoesNotContain(fleetClosed.Items, i => i.EntityKey.StartsWith("fleet.", StringComparison.Ordinal));
        await factory.SetModuleAsync(tenant.Id, FleetAccess.ModuleKey, enabled: true);

        // Modül kapalıyken kaynak ve satır kaybolur.
        await factory.SetModuleAsync(tenant.Id, WarehouseAccess.ModuleKey, enabled: false);
        var closed = (await adminClient.GetFromJsonAsync<CustomerTimelineDto>($"/api/crm/companies/{company.Id}/timeline"))!;
        Assert.DoesNotContain(closed.Sources, s => s.StartsWith("warehouse.", StringComparison.Ordinal));
        Assert.DoesNotContain(closed.Items, i => i.EntityKey.StartsWith("warehouse.", StringComparison.Ordinal));
        Assert.Contains(MaintenanceSource, closed.Sources);
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Admin, Guid OperatingCompanyId)> TenantWithAdminAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        await factory.SetModuleAsync(tenant.Id, WarehouseAccess.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, FleetAccess.ModuleKey, enabled: true);
        var operating = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return (tenant, admin, operating.Id);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    // Firma ortak taraf kaydıyla açılır; verilen ilişki rolleri taraf kaydına yazılır (beyanname ithalatçısı rol ister).
    private static async Task<CompanyDto> CreateCompanyAsync(HttpClient client, string name, params string[] roles)
    {
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var company = (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
        Assert.NotNull(company.PartyId);
        if (roles.Length > 0)
        {
            var party = (await client.GetFromJsonAsync<RecordResponse>($"{Parties}/{company.PartyId}"))!;
            JsonObject values = (JsonObject)party.Values.DeepClone();
            values["relationshipRoles"] = new JsonArray([.. roles.Select(r => (JsonNode?)JsonValue.Create(r))]);
            var update = await client.PutAsJsonAsync($"{Parties}/{party.Id}", new RecordWriteRequest(values, party.Version));
            Assert.True(update.StatusCode == HttpStatusCode.OK, await update.Content.ReadAsStringAsync());
        }

        return company;
    }

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
