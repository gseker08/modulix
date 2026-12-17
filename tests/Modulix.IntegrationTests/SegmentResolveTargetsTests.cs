using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Crm;
using Modulix.Modules.Marketing;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Marketing;
using Modulix.Shared.Records;
using static Modulix.Modules.Marketing.MarketingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Segment hedeflerini hızlı kampanya için çözme ve CRM kimliğine eşleme (dilim 6b): mutlu yol, sınır, kapsam, tenant izolasyonu, yetki.
/// </summary>
public class SegmentResolveTargetsTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Map = "/api/crm/quick-campaigns/map-shared-targets";

    private static readonly string[] Crm =
        [CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.CompaniesWrite, CrmModule.Permissions.ContactsRead, CrmModule.Permissions.ContactsWrite,
         CrmModule.Permissions.LeadsRead, CrmModule.Permissions.LeadsCreate, CrmModule.Permissions.QuickCampaignsRun];

    private static readonly string[] Marketing = [SegmentsRead, SegmentsWrite, SegmentsPublish, RecipientsRead];

    [Fact]
    public async Task Resolve_returns_the_shared_ids_and_map_turns_them_into_crm_ids_with_names()
    {
        var tenant = await TenantAsync();
        var client = await UserClientAsync(tenant, [.. Marketing, .. Crm]);
        var companies = new List<CompanyDto> { await CompanyAsync(client, "Çözüm A"), await CompanyAsync(client, "Çözüm B") };
        var segment = await SegmentAsync(client, "coz-1");

        var response = await client.PostAsync($"/api/marketing/segments/{segment.Id}/resolve-targets", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var resolved = (await response.Content.ReadFromJsonAsync<ResolveTargetsResult>())!;
        Assert.Equal(("company", false, 200), (resolved.Target, resolved.TooMany, resolved.Limit));
        Assert.Equal(2, resolved.Targets.Count);

        var mapped = await client.PostAsJsonAsync(Map, new MapSharedTargetsRequest("company", resolved.Targets));
        Assert.Equal(HttpStatusCode.OK, mapped.StatusCode);
        var result = (await mapped.Content.ReadFromJsonAsync<MapSharedTargetsResult>())!;
        Assert.Equal(0, result.Skipped);
        Assert.Equal(companies.Select(c => c.Id).Order(), result.Targets.Select(t => t.Id).Order());
        Assert.Equal(["Çözüm A", "Çözüm B"], result.Targets.Select(t => t.Name).Order());
    }

    [Fact]
    public async Task Map_handles_contacts_and_leads_skips_unknown_ids_and_rejects_bad_input()
    {
        var tenant = await TenantAsync();
        var client = await UserClientAsync(tenant, [.. Marketing, .. Crm]);
        var contactResponse = await client.PostAsJsonAsync("/api/crm/contacts", new SaveContactRequest("Ayşe", "Demir"));
        var contact = (await contactResponse.Content.ReadFromJsonAsync<ContactDto>())!;
        Assert.NotNull(contact.PersonId);

        var mapped = (await (await client.PostAsJsonAsync(Map, new MapSharedTargetsRequest("contact", [contact.PersonId!.Value, Guid.NewGuid()]))).Content
            .ReadFromJsonAsync<MapSharedTargetsResult>())!;
        Assert.Equal(contact.Id, Assert.Single(mapped.Targets).Id);
        Assert.Equal(("Ayşe Demir", 1), (mapped.Targets[0].Name, mapped.Skipped));

        var leadResponse = await client.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest("Aday 1", FirstName: "Ali", LastName: "Veli"));
        Assert.True(leadResponse.IsSuccessStatusCode, await leadResponse.Content.ReadAsStringAsync());
        var lead = (await leadResponse.Content.ReadFromJsonAsync<LeadDto>())!;
        var leadMapped = (await (await client.PostAsJsonAsync(Map, new MapSharedTargetsRequest("lead", [lead.Id]))).Content.ReadFromJsonAsync<MapSharedTargetsResult>())!;
        Assert.Equal(lead.Id, Assert.Single(leadMapped.Targets).Id);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Map, new MapSharedTargetsRequest("company", Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToList()))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Map, new MapSharedTargetsRequest("company", []))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Map, new MapSharedTargetsRequest("bilinmez", [Guid.NewGuid()]))).StatusCode);
    }

    [Fact]
    public async Task Resolve_reports_too_many_instead_of_returning_the_list()
    {
        var tenant = await TenantAsync();
        var client = await UserClientAsync(tenant, [.. Marketing, .. Crm]);
        // Sınırın üstünde üye: statik üyeliği doğrudan yazarak şişir (201 firma kaydı açmadan).
        var created = await client.PostAsJsonAsync("/api/marketing/segments", new SaveSegmentRequest(Code: "coz-st", Name: "Statik", Target: "Company", Kind: "Static"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var statik = (await created.Content.ReadFromJsonAsync<SegmentDto>())!;
        Assert.Equal(201, await factory.ScalarAsync<int>(tenant.Id,
            "INSERT INTO [marketing].[SegmentMembers] ([Id],[SegmentId],[TargetId],[Kind],[TenantId],[CreatedAt],[UpdatedAt],[Version]) "
            + "SELECT TOP (201) NEWID(), @s, NEWID(), 'Include', @t, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1 FROM sys.all_objects; SELECT @@ROWCOUNT",
            ("@t", tenant.Id), ("@s", statik.Id)));
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/marketing/segments/{statik.Id}/publish", new SegmentActionRequest())).StatusCode);

        var response = await client.PostAsync($"/api/marketing/segments/{statik.Id}/resolve-targets", null);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        var result = (await response.Content.ReadFromJsonAsync<ResolveTargetsResult>())!;
        Assert.True(result.TooMany);
        Assert.Empty(result.Targets);
    }

    [Fact]
    public async Task Other_tenants_segment_and_ids_are_invisible()
    {
        var a = await TenantAsync();
        var clientA = await UserClientAsync(a, [.. Marketing, .. Crm]);
        var company = await CompanyAsync(clientA, "A Firması");
        var segment = await SegmentAsync(clientA, "coz-iso");
        var resolved = (await (await clientA.PostAsync($"/api/marketing/segments/{segment.Id}/resolve-targets", null)).Content.ReadFromJsonAsync<ResolveTargetsResult>())!;

        var b = await TenantAsync();
        var clientB = await UserClientAsync(b, [.. Marketing, .. Crm]);
        Assert.Equal(HttpStatusCode.NotFound, (await clientB.PostAsync($"/api/marketing/segments/{segment.Id}/resolve-targets", null)).StatusCode);
        var mapped = (await (await clientB.PostAsJsonAsync(Map, new MapSharedTargetsRequest("company", resolved.Targets))).Content.ReadFromJsonAsync<MapSharedTargetsResult>())!;
        Assert.Empty(mapped.Targets);
        Assert.Equal(resolved.Targets.Count, mapped.Skipped);
        Assert.NotEqual(Guid.Empty, company.Id);
    }

    [Fact]
    public async Task Permissions_and_record_scope_are_enforced()
    {
        var tenant = await TenantAsync();
        var manager = await UserClientAsync(tenant, [.. Marketing, .. Crm]);
        var company = await CompanyAsync(manager, "Kapsam Firması");
        var segment = await SegmentAsync(manager, "coz-yetki");

        var noSegments = await UserClientAsync(tenant, [RecipientsRead, .. Crm]);
        Assert.Equal(HttpStatusCode.Forbidden, (await noSegments.PostAsync($"/api/marketing/segments/{segment.Id}/resolve-targets", null)).StatusCode);

        var noCrmRead = await UserClientAsync(tenant, [SegmentsRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await noCrmRead.PostAsync($"/api/marketing/segments/{segment.Id}/resolve-targets", null)).StatusCode);

        var noRun = await UserClientAsync(tenant, [CrmModule.Permissions.CompaniesRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRun.PostAsJsonAsync(Map, new MapSharedTargetsRequest("company", [company.PartyId ?? Guid.NewGuid()]))).StatusCode);

        // Yalnızca kendi kayıtlarını görebilen kullanıcı başkasının firmasını eşleyemez: atlanır.
        var own = await UserClientAsync(tenant, [CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.QuickCampaignsRun], RecordScope.Own);
        var result = (await (await own.PostAsJsonAsync(Map, new MapSharedTargetsRequest("company", [company.PartyId!.Value]))).Content.ReadFromJsonAsync<MapSharedTargetsResult>())!;
        Assert.Empty(result.Targets);
        Assert.Equal(1, result.Skipped);
    }

    // ---- Yardımcılar ----

    private static async Task<CompanyDto> CompanyAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name, Industry: "Tekstil ve hazır giyim"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
    }

    private static async Task<SegmentDto> SegmentAsync(HttpClient client, string code)
    {
        var created = await client.PostAsJsonAsync("/api/marketing/segments", new SaveSegmentRequest(
            Code: code, Name: $"Segment {code}", Target: "Company", Kind: "Dynamic",
            Draft: new JsonObject { ["field"] = "crm.company.industry", ["operator"] = "eq", ["values"] = new JsonArray("Tekstil ve hazır giyim") }.ToJsonString()));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var segment = (await created.Content.ReadFromJsonAsync<SegmentDto>())!;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/marketing/segments/{segment.Id}/publish", new SegmentActionRequest())).StatusCode);
        return segment;
    }

    private async Task<Core.Platform.Tenant> TenantAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, MarketingModule.ModuleKey, enabled: true);
        return tenant;
    }

    private async Task<HttpClient> UserClientAsync(Core.Platform.Tenant tenant, string[] permissions, RecordScope scope = RecordScope.All)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, scope, user);
        var client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);
        return client;
    }
}
