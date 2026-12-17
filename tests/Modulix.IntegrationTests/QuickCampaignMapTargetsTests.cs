using System.Net;
using System.Net.Http.Json;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Hızlı kampanya hedef eşleme (dilim 6b): segmentten gelen ortak kimlikler (core.party, core.person) CRM kimliğine çevrilir; mutlu yol,
/// doğrulama, kapsam, tenant izolasyonu ve yetki.
/// </summary>
public class QuickCampaignMapTargetsTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Url = "/api/crm/quick-campaigns/map-shared-targets";

    private static readonly string[] Permissions = [QuickCampaignsRun, CompaniesRead, CompaniesWrite, ContactsRead, ContactsWrite, LeadsRead, LeadsCreate];

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser User, HttpClient Client)> SetUpAsync(string[]? permissions = null, RecordScope scope = RecordScope.All, Core.Platform.Tenant? tenant = null)
    {
        tenant ??= await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions ?? Permissions, scope, user);
        HttpClient client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);
        return (tenant, user, client);
    }

    private static async Task<Guid> CompanyAsync(HttpClient client, string name, Guid? ownerId = null)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name, OwnerId: ownerId));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CompanyDto>())!.Id;
    }

    private Task<Guid> PartyOfAsync(Guid tenantId, Guid companyId) =>
        factory.ScalarAsync<Guid>(tenantId, "SELECT [PartyId] FROM [crm].[Companies] WHERE [Id] = @id", ("@id", companyId));

    private static async Task<HttpResponseMessage> MapAsync(HttpClient client, string type, IReadOnlyList<Guid> ids) =>
        await client.PostAsJsonAsync(Url, new MapSharedTargetsRequest(type, ids));

    private static async Task<MapSharedTargetsResult> OkAsync(HttpResponseMessage response)
    {
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<MapSharedTargetsResult>())!;
    }

    [Fact]
    public async Task Maps_company_party_contact_person_and_lead_ids_to_crm_ids()
    {
        var s = await SetUpAsync();
        Guid companyId = await CompanyAsync(s.Client, "Eşleme A.Ş.");
        Guid party = await PartyOfAsync(s.Tenant.Id, companyId);

        MapSharedTargetsResult company = await OkAsync(await MapAsync(s.Client, "company", [party]));
        Assert.Equal(0, company.Skipped);
        Assert.Equal((companyId, "Eşleme A.Ş."), (company.Targets.Single().Id, company.Targets.Single().Name));

        HttpResponseMessage contactResponse = await s.Client.PostAsJsonAsync("/api/crm/contacts", new SaveContactRequest("Ayşe", "Yılmaz"));
        Assert.Equal(HttpStatusCode.Created, contactResponse.StatusCode);
        Guid contactId = (await contactResponse.Content.ReadFromJsonAsync<ContactDto>())!.Id;
        Guid person = await factory.ScalarAsync<Guid>(s.Tenant.Id, "SELECT [PersonId] FROM [crm].[Contacts] WHERE [Id] = @id", ("@id", contactId));
        MapSharedTargetsResult contact = await OkAsync(await MapAsync(s.Client, "contact", [person]));
        Assert.Equal((contactId, "Ayşe Yılmaz"), (contact.Targets.Single().Id, contact.Targets.Single().Name));

        HttpResponseMessage leadResponse = await s.Client.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest("Aday konusu", FirstName: "Ali", LastName: "Veli"));
        Assert.True(leadResponse.StatusCode == HttpStatusCode.Created, await leadResponse.Content.ReadAsStringAsync());
        Guid leadId = (await leadResponse.Content.ReadFromJsonAsync<LeadDto>())!.Id;
        MapSharedTargetsResult lead = await OkAsync(await MapAsync(s.Client, "lead", [leadId]));
        Assert.Equal(leadId, lead.Targets.Single().Id);
    }

    [Fact]
    public async Task Unknown_ids_are_skipped_and_counted_and_validation_errors_are_422()
    {
        var s = await SetUpAsync();
        Guid companyId = await CompanyAsync(s.Client, "Eşleme B");
        Guid party = await PartyOfAsync(s.Tenant.Id, companyId);

        // CRM kimliği (ortak kimlik değil) ve rastgele kimlik eşleşmez.
        MapSharedTargetsResult result = await OkAsync(await MapAsync(s.Client, "company", [party, companyId, Guid.NewGuid()]));
        Assert.Single(result.Targets);
        Assert.Equal(2, result.Skipped);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await MapAsync(s.Client, "company", [])).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await MapAsync(s.Client, "nope", [party])).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await MapAsync(s.Client, "company", [.. Enumerable.Range(0, 201).Select(_ => Guid.NewGuid())])).StatusCode);
    }

    [Fact]
    public async Task Out_of_scope_records_are_skipped_and_counted()
    {
        var admin = await SetUpAsync();
        Guid mine = await CompanyAsync(admin.Client, "Benim", admin.User.Id);
        var own = await SetUpAsync(scope: RecordScope.Own, tenant: admin.Tenant);
        Guid theirs = await CompanyAsync(admin.Client, "Başkasının", admin.User.Id);
        Guid partyTheirs = await PartyOfAsync(admin.Tenant.Id, theirs);
        Guid partyMine = await PartyOfAsync(admin.Tenant.Id, mine);

        MapSharedTargetsResult result = await OkAsync(await MapAsync(own.Client, "company", [partyMine, partyTheirs]));
        Assert.Empty(result.Targets);
        Assert.Equal(2, result.Skipped);

        MapSharedTargetsResult all = await OkAsync(await MapAsync(admin.Client, "company", [partyMine, partyTheirs]));
        Assert.Equal(2, all.Targets.Count);
    }

    [Fact]
    public async Task Another_tenants_ids_do_not_map()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        Guid party = await PartyOfAsync(a.Tenant.Id, await CompanyAsync(a.Client, "A firması"));

        MapSharedTargetsResult result = await OkAsync(await MapAsync(b.Client, "company", [party]));
        Assert.Empty(result.Targets);
        Assert.Equal(1, result.Skipped);
    }

    [Fact]
    public async Task Mapping_needs_quick_campaign_run_permission()
    {
        var admin = await SetUpAsync();
        Guid party = await PartyOfAsync(admin.Tenant.Id, await CompanyAsync(admin.Client, "Yetki"));
        var noRun = await SetUpAsync([QuickCampaignsRead, CompaniesRead], tenant: admin.Tenant);

        Assert.Equal(HttpStatusCode.Forbidden, (await MapAsync(noRun.Client, "company", [party])).StatusCode);
    }
}
