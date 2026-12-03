using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Jobs;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Infrastructure.Events;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Modules.Marketing;
using Modulix.Shared.Access;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Marketing;
using Modulix.Shared.Settings;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0062 dilim 1: firma yöneticisi CRM bölümlerini kapatır. Kapalı bölüm menüden/izinlerden düşer, kayıt boru hattı ve lookup 403 döner,
/// veri silinmez, yeniden açınca geri gelir; tercih tenant'a özeldir, yazma core.settings.manage ister ve denetim kaydına yazılır.
/// </summary>
public class CrmFeatureToggleTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Key = "crm.features.disabled";

    private static readonly string[] SalesPermissions =
    [
        CompaniesRead, CompaniesWrite, ContactsRead, ContactsWrite, OpportunitiesRead, OpportunitiesWrite, OpportunityAmountsRead,
        LeadsRead, LeadsCreate, LeadsUpdate, LeadsQualify, LeadsConvert, QuotesRead, ActivitiesRead, ActivitiesWrite,
        "core.settings.manage", "core.audit.read",
    ];

    [Fact]
    public async Task Closing_and_reopening_a_feature_hides_and_restores_it_without_deleting_data()
    {
        using var client = await ClientAsync(SalesPermissions);
        var lead = await CreateLeadAsync(client);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/crm/leads")).StatusCode);

        await SetAsync(client, "crm.leads");

        // Sunucu kapalı bölümü reddeder: izin rolde olsa bile.
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/crm/leads")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/crm/leads/{lead.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest("Kapalıyken", CompanyName: "X"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/lookups/crm.lead.company/search")).StatusCode);

        // Oturum: bölüm kapalı, izinler düşmüş; diğer bölümler ve çekirdek sürer.
        var access = (await client.GetFromJsonAsync<MyAccessResponse>("/api/tenant/access"))!;
        Assert.Contains("crm.leads", access.ClosedFeatures);
        Assert.DoesNotContain(LeadsRead, access.Permissions);
        Assert.Contains(OpportunitiesRead, access.Permissions);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/crm/companies")).StatusCode);
        Assert.DoesNotContain("crm.lead.company", (await client.GetFromJsonAsync<List<System.Text.Json.JsonElement>>("/api/lookups"))!
            .Select(l => l.GetProperty("key").GetString()));

        var features = (await client.GetFromJsonAsync<List<ModuleFeatureDto>>("/api/tenant/features"))!;
        Assert.True(features.Single(f => f.Key == "crm.leads").Closed);
        Assert.False(features.Single(f => f.Key == "crm.quotes").Closed);

        // Yeniden açınca veri yerinde.
        await SetAsync(client);
        var again = (await client.GetFromJsonAsync<LeadDto>($"/api/crm/leads/{lead.Id}"))!;
        Assert.Equal(lead.Subject, again.Subject);
    }

    [Fact]
    public async Task Without_a_preference_nothing_is_closed_and_a_broken_value_closes_nothing()
    {
        using var client = await ClientAsync(SalesPermissions);
        Assert.Empty((await client.GetFromJsonAsync<MyAccessResponse>("/api/tenant/access"))!.ClosedFeatures);

        // Elle bozulmuş değer (bilinmeyen anahtar) doğrulamadan geçemez; kayıtlı bozuk değer de hiçbir bölümü kapatmaz.
        var setting = await SettingAsync(client);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [Key] = new("crm.nope", setting.Version) }));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<MyAccessResponse>("/api/tenant/access"))!.ClosedFeatures);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/crm/leads")).StatusCode);
    }

    [Fact]
    public async Task A_stale_version_is_a_conflict()
    {
        using var client = await ClientAsync(SalesPermissions);
        var setting = await SettingAsync(client);
        await SetAsync(client, "crm.quotes");
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [Key] = new("crm.leads", setting.Version) }));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task One_tenants_choice_does_not_affect_another()
    {
        using var closer = await ClientAsync(SalesPermissions);
        using var other = await ClientAsync(SalesPermissions);
        await SetAsync(closer, "crm.leads", "crm.quotes");

        Assert.Equal(HttpStatusCode.Forbidden, (await closer.GetAsync("/api/crm/leads")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await other.GetAsync("/api/crm/leads")).StatusCode);
        Assert.Empty((await other.GetFromJsonAsync<MyAccessResponse>("/api/tenant/access"))!.ClosedFeatures);
    }

    [Fact]
    public async Task Writing_the_preference_needs_the_settings_permission()
    {
        using var admin = await ClientAsync(SalesPermissions);
        var setting = await SettingAsync(admin);
        using var member = await ClientAsync([LeadsRead, LeadsCreate]);
        var memberSetting = await SettingAsync(member);
        var response = await member.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [Key] = new("crm.leads", memberSetting.Version) }));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/crm/leads")).StatusCode);
        Assert.NotNull(setting);
    }

    [Fact]
    public async Task Changing_the_preference_is_audited()
    {
        using var client = await ClientAsync(SalesPermissions);
        await SetAsync(client, "crm.opportunities");
        var audit = (await client.GetFromJsonAsync<AuditPageResponse>("/api/audit?entityKey=core.tenant-setting"))!;
        Assert.Contains(audit.Items, e => e.EntityKey == "core.tenant-setting");
    }

    [Fact]
    public async Task Lead_conversion_skips_the_opportunity_when_opportunities_are_closed()
    {
        using var client = await ClientAsync(SalesPermissions);
        await SetAsync(client, "crm.opportunities");
        var lead = await CreateLeadAsync(client);
        var qualified = await client.PostAsJsonAsync($"/api/crm/leads/{lead.Id}/qualify", new QualifyLeadRequest(lead.Version));
        Assert.True(qualified.IsSuccessStatusCode, await qualified.Content.ReadAsStringAsync());
        var current = (await qualified.Content.ReadFromJsonAsync<LeadDto>())!;

        var response = await client.PostAsJsonAsync($"/api/crm/leads/{lead.Id}/convert", new ConvertLeadRequest(current.Version, CreateCompany: true, CreateContact: true));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var result = (await response.Content.ReadFromJsonAsync<ConvertLeadResultDto>())!;
        Assert.Equal(Guid.Empty, result.OpportunityId);
        Assert.Null(result.Lead.ConvertedOpportunityId);
        Assert.NotEqual(Guid.Empty, result.CompanyId);
    }

    [Fact]
    public async Task System_subscribers_and_jobs_skip_closed_features_without_failed_deliveries()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, SalesPermissions, user);
        using var client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);

        var lead = await CreateLeadAsync(client);
        var created = await client.PostAsJsonAsync("/api/crm/activities", new SaveActivityRequest(
            "Arama", ActivityType.Call, DateTimeOffset.UtcNow.AddHours(1), LeadId: lead.Id));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var activity = (await created.Content.ReadFromJsonAsync<ActivityDto>())!;

        await SetAsync(client, "crm.leads", "crm.opportunities", "crm.quotes");
        var done = await client.PostAsJsonAsync($"/api/crm/activities/{activity.Id}/complete", new CompleteActivityRequest(activity.Version, "Reached"));
        Assert.True(done.IsSuccessStatusCode, await done.Content.ReadAsStringAsync());

        var runner = factory.Services.GetRequiredService<ModuleJobRunner>();
        foreach (var key in new[] { "crm.lead-scoring", "crm.quote-expiry" })
        {
            Assert.Equal(ModuleJobRunStatus.Completed, (await runner.RunTenantAsync(key, tenant.Id, CancellationToken.None)).Status);
        }

        for (var i = 0; i < 10; i++)
        {
            using var scope = factory.Services.CreateScope();
            scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current = new TenantContext(tenant.Id, Guid.Empty, Guid.Empty);
            var round = await scope.ServiceProvider.GetRequiredService<EventDispatcher>().RunOnceAsync(CancellationToken.None);
            if (round.Dispatched == 0 && round.Delivered == 0)
            {
                break;
            }
        }

        using var check = factory.Services.CreateScope();
        check.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current = new TenantContext(tenant.Id, Guid.Empty, Guid.Empty);
        var failed = await check.ServiceProvider.GetRequiredService<ModulixDbContext>().EventDeliveries.AsNoTracking()
            .Where(d => d.Status == EventDeliveryStatus.Failed).ToListAsync();
        Assert.True(failed.Count == 0, string.Join("; ", failed.Select(d => $"{d.Subscription}: {d.LastError}")));
    }

    [Fact]
    public async Task Segment_fields_of_closed_features_are_unavailable_and_cannot_be_used()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, MarketingModule.ModuleKey, enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id,
            [.. SalesPermissions, MarketingModule.Permissions.SegmentsRead, MarketingModule.Permissions.SegmentsWrite], user);
        using var client = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);

        var open = (await client.GetFromJsonAsync<SegmentFieldsResponse>("/api/marketing/segment-fields?target=Lead"))!;
        Assert.Contains(open.Fields, f => f.Key == "crm.lead.city");

        await SetAsync(client, "crm.leads", "crm.opportunities");
        var leads = (await client.GetFromJsonAsync<SegmentFieldsResponse>("/api/marketing/segment-fields?target=Lead"))!;
        Assert.DoesNotContain(leads.Fields, f => f.Key == "crm.lead.city");
        Assert.Contains(leads.Unavailable, u => u.Key == "crm.lead.city");
        var companies = (await client.GetFromJsonAsync<SegmentFieldsResponse>("/api/marketing/segment-fields?target=Company"))!;
        Assert.Contains(companies.Unavailable, u => u.Key == "crm.company.openOpportunity");

        var condition = new JsonObject { ["field"] = "crm.lead.city", ["operator"] = "eq", ["values"] = new JsonArray("Bursa") };
        var preview = await client.PostAsJsonAsync("/api/marketing/segments/preview", new PreviewSegmentRequest("Lead", condition));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, preview.StatusCode);
    }

    private static async Task<LeadDto> CreateLeadAsync(HttpClient client)
    {
        var response = await client.PostAsJsonAsync("/api/crm/leads", new SaveLeadRequest(
            $"Talep {Guid.NewGuid():N}"[..16], FirstName: "Ali", LastName: "Veli", CompanyName: "Bölüm Ltd", Email: "ali@bolum.test",
            NeedDescription: "İhtiyaç", EstimatedBudget: 1000m, Source: "Referral"));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<LeadDto>())!;
    }

    private static async Task<SettingDto> SettingAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(s => s.Key == Key);

    private static async Task SetAsync(HttpClient client, params string[] closed)
    {
        var setting = await SettingAsync(client);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [Key] = new(string.Join(',', closed), setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> ClientAsync(string[] permissions)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, user);
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
