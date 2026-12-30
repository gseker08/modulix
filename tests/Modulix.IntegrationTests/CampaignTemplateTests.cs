using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Crm;
using Modulix.Modules.Marketing;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Marketing;
using Modulix.Shared.Reporting;
using static Modulix.Modules.Marketing.MarketingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Şablon kampanya: işaretleme ve kaldırma, liste süzgeci, şablonda reddedilen işlemler, işaretleme koşulları, tenant izolasyonu ve yetki.
/// </summary>
public class CampaignTemplateTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Campaigns = "/api/marketing/campaigns";
    private const string Blocked = "Şablon kampanyada bu işlem yapılamaz.";

    private static readonly string[] AllPermissions = 
        [.. Constants(typeof(MarketingModule.Permissions)), .. Constants(typeof(CrmModule.Permissions)), "core.reports.read"];

    [Fact]
    public async Task Campaign_is_marked_listed_by_filter_edited_and_unmarked()
    {
        var (client, _) = await ManagerAsync();
        var campaign = await CampaignAsync(client, "sablon");
        await CampaignAsync(client, "normal");

        var template = await MarkedAsync(client, campaign);
        Assert.True(template.IsTemplate);
        Assert.Equal(["normal"], await CodesAsync(client, string.Empty));
        Assert.Equal(["normal"], await CodesAsync(client, "?template=false"));
        Assert.Equal(["sablon"], await CodesAsync(client, "?template=true"));
        Assert.True((await GetAsync(client, template.Id)).IsTemplate);

        // Şablon düzenlenir; genel PUT işareti değiştirmez.
        var saved = await client.PutAsJsonAsync($"{Campaigns}/{template.Id}", new
        {
            version = template.Version, code = template.Code, name = "Yeni ad", target = template.Target, channel = template.Channel,
            recipientRule = template.RecipientRule,
        });
        await OkAsync(saved);
        template = await GetAsync(client, template.Id);
        Assert.Equal(("Yeni ad", true), (template.Name, template.IsTemplate));

        var response = await MarkAsync(client, template, false);
        await OkAsync(response);
        Assert.Equal(["normal", "sablon"], await CodesAsync(client, string.Empty));
    }

    [Fact]
    public async Task Audience_run_test_send_distribution_response_and_crm_link_are_rejected_on_a_template()
    {
        var (client, _) = await ManagerAsync();
        var company = await CreatedAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Kaya Lojistik"));
        var campaign = await CampaignAsync(client, "kapali");
        var activity = await CreatedAsync<CampaignActivityDto>(client, "/api/marketing/campaign-activities",
            new SaveCampaignActivityRequest(CampaignId: campaign.Id, Subject: "Arama"));
        var template = await MarkedAsync(client, campaign);
        var content = await CreatedAsync<CampaignContentDto>(client, "/api/marketing/campaign-contents",
            new SaveCampaignContentRequest(CampaignId: template.Id, Subject: "Konu", Body: "Merhaba"));

        var draft = await CreatedAsync<SegmentDto>(client, "/api/marketing/segments", new SaveSegmentRequest(
            Code: "kaya", Name: "Kaya", Target: "Company", Kind: "Dynamic",
            Draft: """{"field":"crm.company.name","operator":"eq","values":["Kaya Lojistik"]}"""));
        await OkAsync(await client.PostAsJsonAsync($"/api/marketing/segments/{draft.Id}/publish", new SegmentActionRequest()));
        await CreatedAsync<CampaignAudienceEntryDto>(client, "/api/marketing/campaign-audience",
            new SaveCampaignAudienceEntryRequest(CampaignId: template.Id, Mode: "Include", SegmentId: draft.Id));
        await BlockedAsync(await client.PostAsync($"{Campaigns}/{template.Id}/audience/snapshot", null));
        await BlockedAsync(await client.PostAsJsonAsync("/api/marketing/campaign-runs", new SaveCampaignRunRequest(CampaignId: template.Id)));
        await BlockedAsync(await client.PostAsync($"/api/marketing/campaign-contents/{content.Id}/test-send", null));
        await BlockedAsync(await client.PostAsJsonAsync($"/api/marketing/campaign-activities/{activity.Id}/distribute/preview", new { }));
        await BlockedAsync(await client.PostAsJsonAsync("/api/marketing/campaign-responses", Response(template.Id, company.PartyId!.Value)));

        var lead = await client.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest("Konu", LastName: "Demir", CampaignId: template.Id));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, lead.StatusCode);
        var opportunity = await client.PostAsJsonAsync("/api/crm/opportunities", new SaveOpportunityRequest("Fırsat", company.Id, CampaignId: template.Id));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, opportunity.StatusCode);
    }

    [Fact]
    public async Task Campaign_with_history_or_archived_cannot_be_made_a_template()
    {
        var (client, _) = await ManagerAsync();
        var company = await CreatedAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Kaya Lojistik"));

        var withRun = await CampaignAsync(client, "calismali");
        await CreatedAsync<CampaignRunDto>(client, "/api/marketing/campaign-runs", new SaveCampaignRunRequest(CampaignId: withRun.Id));
        var withResponse = await CampaignAsync(client, "yanitli");
        var response = await client.PostAsJsonAsync("/api/marketing/campaign-responses", Response(withResponse.Id, company.PartyId!.Value));
        await OkAsync(response);
        var withLead = await CampaignAsync(client, "adayli");
        await CreatedAsync<LeadDto>(client, "/api/crm/leads", new SaveLeadRequest("Konu", LastName: "Demir", CampaignId: withLead.Id));
        var withOpportunity = await CampaignAsync(client, "firsatli");
        await CreatedAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest("Fırsat", company.Id, CampaignId: withOpportunity.Id));

        foreach (var campaign in new[] { withRun, withResponse, withLead, withOpportunity })
        {
            var current = await GetAsync(client, campaign.Id);
            var rejected = await MarkAsync(client, current, true);
            Assert.True(rejected.StatusCode == HttpStatusCode.Conflict, $"{campaign.Code}: {rejected.StatusCode}");
            Assert.False((await GetAsync(client, campaign.Id)).IsTemplate);
        }

        var archived = await CampaignAsync(client, "arsivli");
        await OkAsync(await client.PostAsJsonAsync($"{Campaigns}/{archived.Id}/archive", new SegmentActionRequest(archived.Version)));
        Assert.Equal(HttpStatusCode.Conflict, (await MarkAsync(client, await GetAsync(client, archived.Id), true)).StatusCode);
    }

    [Fact]
    public async Task Another_tenant_and_users_without_write_permission_cannot_mark_templates()
    {
        var (a, tenant) = await ManagerAsync();
        var (b, _) = await ManagerAsync();
        var campaign = await CampaignAsync(a, "izole");

        Assert.Equal(HttpStatusCode.NotFound, (await MarkAsync(b, campaign, true)).StatusCode);

        var reader = await UserClientAsync(tenant, [CampaignsRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await MarkAsync(reader, campaign, true)).StatusCode);
        Assert.False((await GetAsync(a, campaign.Id)).IsTemplate);

        await MarkedAsync(a, campaign);
        Assert.Empty(await CodesAsync(b, "?template=true"));
    }

    [Fact]
    public async Task Own_scoped_writer_cannot_mark_another_users_campaign_or_learn_about_its_links()
    {
        var (manager, tenant) = await ManagerAsync();
        var linked = await CampaignAsync(manager, "bagli");
        await CreatedAsync<LeadDto>(manager, "/api/crm/leads", new SaveLeadRequest("Konu", LastName: "Demir", CampaignId: linked.Id));
        var unlinked = await CampaignAsync(manager, "bagsiz");
        var scoped = await OwnCampaignClientAsync(tenant);

        var first = await MarkAsync(scoped, linked, true);
        var second = await MarkAsync(scoped, unlinked, true);

        Assert.True(first.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound, first.StatusCode.ToString());
        Assert.Equal(first.StatusCode, second.StatusCode);
        Assert.False((await GetAsync(manager, unlinked.Id)).IsTemplate);
        await MarkedAsync(scoped, await CampaignAsync(scoped, "kendi"));
    }

    [Fact]
    public async Task Reports_do_not_count_templates()
    {
        var (client, _) = await ManagerAsync();
        var campaign = await CampaignAsync(client, "rapor-sablon");
        await CreatedAsync<CampaignActivityDto>(client, "/api/marketing/campaign-activities",
            new SaveCampaignActivityRequest(CampaignId: campaign.Id, Subject: "Arama"));
        await CampaignAsync(client, "rapor-normal");
        await MarkedAsync(client, campaign);

        Assert.Single((await client.GetFromJsonAsync<CampaignReportDto>("/api/marketing/reports/campaigns"))!.Rows);
        var campaigns = await OrgSetup.RunAsync(client, new ReportSpecDto { Dataset = "marketing.campaigns", Columns = ["code"] });
        Assert.Single(campaigns.Rows);
        var activities = await OrgSetup.RunAsync(client, new ReportSpecDto { Dataset = "marketing.campaign-activities", Columns = ["subject"] });
        Assert.Empty(activities.Rows);
    }

    [Fact]
    public async Task Template_is_absent_from_the_crm_lookup_and_cannot_be_distributed_or_copied_across_tenants()
    {
        var (a, _) = await ManagerAsync();
        var (b, _) = await ManagerAsync();
        var campaign = await CampaignAsync(a, "secici-sablon");
        await CampaignAsync(a, "secici-normal");
        var activity = await CreatedAsync<CampaignActivityDto>(a, "/api/marketing/campaign-activities",
            new SaveCampaignActivityRequest(CampaignId: campaign.Id, Subject: "Arama"));
        await MarkedAsync(a, campaign);

        foreach (var key in new[] { CrmLookupDefinitions.LeadCampaign, CrmLookupDefinitions.OpportunityCampaign })
        {
            var page = (await a.GetFromJsonAsync<Modulix.Shared.Lookups.LookupPageDto>($"/api/lookups/{key}/search?q=secici"))!;
            Assert.Equal("Kampanya secici-normal", Assert.Single(page.Items).Label);
        }

        await BlockedAsync(await a.PostAsJsonAsync($"/api/marketing/campaign-activities/{activity.Id}/distribute", new { }));
        var stolen = await b.PostAsJsonAsync($"{Campaigns}/{campaign.Id}/copy", new CopyCampaignRequest("Kopya", "calinti"));
        Assert.Equal(HttpStatusCode.NotFound, stolen.StatusCode);
    }

    [Fact]
    public async Task Crm_link_blocks_marking_even_when_the_crm_module_is_disabled()
    {
        var (client, tenant) = await ManagerAsync();
        var company = await CreatedAsync<CompanyDto>(client, "/api/crm/companies", new SaveCompanyRequest("Kaya Lojistik"));
        var campaign = await CampaignAsync(client, "kapali-crm");
        await CreatedAsync<OpportunityDto>(client, "/api/crm/opportunities", new SaveOpportunityRequest("Fırsat", company.Id, CampaignId: campaign.Id));
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: false);

        var rejected = await MarkAsync(client, await GetAsync(client, campaign.Id), true);

        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        Assert.False((await GetAsync(client, campaign.Id)).IsTemplate);
    }

    [Fact]
    public async Task Row_written_without_the_template_column_is_a_normal_campaign()
    {
        var (client, tenant) = await ManagerAsync();
        var campaign = await CampaignAsync(client, "yeni-surum");

        // Sütunu bilmeyen (eski sürüm ya da migration öncesi) yazma: IsTemplate verilmeden satır eklenir.
        await factory.ScalarAsync<int>(tenant.Id,
            "DECLARE @cols nvarchar(max) = (SELECT STRING_AGG(CAST(QUOTENAME(name) AS nvarchar(max)), N',') FROM sys.columns "
            + "WHERE object_id = OBJECT_ID(N'marketing.Campaigns') AND name NOT IN (N'Id', N'Code', N'IsTemplate') AND is_computed = 0 AND generated_always_type = 0 AND system_type_id <> 189); "
            + "DECLARE @sql nvarchar(max) = N'INSERT INTO marketing.Campaigns (Id, Code, ' + @cols + N') SELECT NEWID(), N''eski-surum'', ' + @cols + N' FROM marketing.Campaigns WHERE Id = @id'; "
            + "EXEC sp_executesql @sql, N'@id uniqueidentifier', @id = @c; SELECT 1;",
            ("@c", campaign.Id));

        Assert.Equal(["eski-surum", "yeni-surum"], await CodesAsync(client, "?template=false"));
        Assert.Empty(await CodesAsync(client, "?template=true"));
    }

    // ---- Yardımcılar ----

    private sealed record Page<T>(List<T> Items, int TotalCount);

    private static IEnumerable<string> Constants(Type type) =>
        type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!);

    private static RegisterCampaignResponseRequest Response(Guid campaignId, Guid companyId) =>
        new(null, "Interested", Channel: "Email", CampaignId: campaignId, ResponderKind: "Company", ResponderId: companyId);

    private static async Task<List<string>> CodesAsync(HttpClient client, string query) =>
        [.. (await client.GetFromJsonAsync<Page<CampaignDto>>($"{Campaigns}{query}"))!.Items.Select(c => c.Code).Order(StringComparer.Ordinal)];

    private static async Task<CampaignDto> GetAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{id}"))!;

    private static Task<HttpResponseMessage> MarkAsync(HttpClient client, CampaignDto campaign, bool isTemplate) =>
        client.PostAsJsonAsync($"{Campaigns}/{campaign.Id}/template", new CampaignTemplateRequest(campaign.Version, isTemplate));

    private static async Task<CampaignDto> MarkedAsync(HttpClient client, CampaignDto campaign)
    {
        var response = await MarkAsync(client, campaign, true);
        await OkAsync(response);
        return (await response.Content.ReadFromJsonAsync<CampaignDto>())!;
    }

    private static async Task BlockedAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>();
        Assert.True(response.StatusCode == HttpStatusCode.Conflict,
            $"{response.RequestMessage!.RequestUri}: {response.StatusCode} {body.GetRawText()}");
        Assert.Equal(Blocked, (body.TryGetProperty("detail", out var detail) ? detail : body.GetProperty("title")).GetString());
    }

    private static async Task OkAsync(HttpResponseMessage response) =>
        Assert.True(response.IsSuccessStatusCode, $"{response.RequestMessage!.RequestUri}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");

    private static async Task<T> CreatedAsync<T>(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.StatusCode == HttpStatusCode.Created, $"{url}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private static Task<CampaignDto> CampaignAsync(HttpClient client, string code) =>
        CreatedAsync<CampaignDto>(client, Campaigns,
            new SaveCampaignRequest(Code: code, Name: $"Kampanya {code}", Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact"));

    private async Task<(HttpClient Client, Modulix.Core.Platform.Tenant Tenant)> ManagerAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, MarketingModule.ModuleKey, enabled: true);
        return (await UserClientAsync(tenant, AllPermissions), tenant);
    }

    private async Task<HttpClient> UserClientAsync(Modulix.Core.Platform.Tenant tenant, string[] permissions)
    {
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, RecordScope.All, user);
        return await LoginAsync(user);
    }

    /// <summary>Bütün izinler; kampanya veri kapsamı yalnız kendi kayıtları.</summary>
    private async Task<HttpClient> OwnCampaignClientAsync(Modulix.Core.Platform.Tenant tenant)
    {
        var user = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var role = await roles.CreateAsync("Kendi kampanyası", AllPermissions, CancellationToken.None,
                scopeOverrides: new Dictionary<string, RecordScope> { [MarketingModule.Entities.Campaign] = RecordScope.Own });
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(user.Id, tenant.Id), [role.Id], CancellationToken.None));
        }

        return await LoginAsync(user);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
