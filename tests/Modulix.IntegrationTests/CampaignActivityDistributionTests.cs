using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Modules;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Crm;
using Modulix.Modules.Marketing;
using Modulix.Shared.Auth;
using Modulix.Shared.Communication;
using Modulix.Shared.Crm;
using Modulix.Shared.Marketing;
using Modulix.Shared.Records;
using static Modulix.Modules.Marketing.MarketingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Kampanya etkinliğini dağıtma (dilim 6b): dondurulmuş hedef kitlenin her uygun hedefi için CRM aktivitesi. Mutlu yol, idempotency, doğrulama,
/// tenant izolasyonu ve yetki.
/// </summary>
public class CampaignActivityDistributionTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Campaigns = "/api/marketing/campaigns";
    private const string Activities = "/api/marketing/campaign-activities";

    private static readonly string[] Crm =
        [CrmModule.Permissions.CompaniesRead, CrmModule.Permissions.CompaniesWrite, CrmModule.Permissions.ContactsRead, CrmModule.Permissions.ContactsWrite];

    private static readonly string[] CrmActivities = [CrmModule.Permissions.ActivitiesRead, CrmModule.Permissions.ActivitiesWrite];

    private static readonly string[] Manager =
    [
        SegmentsRead, SegmentsWrite, SegmentsPublish, RecipientsRead, CampaignsRead, CampaignsWrite, CampaignsAudience,
        CampaignActivitiesRead, CampaignActivitiesWrite,
    ];

    private sealed record World(Core.Platform.Tenant Tenant, HttpClient Client, CampaignDto Campaign, CampaignActivityDto Activity, IReadOnlyList<Guid> CompanyIds);

    [Fact]
    public async Task Distribute_creates_one_call_activity_per_eligible_target_linked_to_the_crm_company_and_is_idempotent()
    {
        var w = await WorldAsync(3);

        var first = await DistributeAsync(w.Client, w.Activity.Id);
        Assert.True(first.Created == 3, string.Join(";", first.Errors));

        Assert.Equal(3, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities] WHERE [Type] = 'Call' AND [Subject] LIKE 'Kampanya:%'"));
        Assert.Equal(3, await factory.ScalarAsync<int>(w.Tenant.Id,
            "SELECT COUNT(*) FROM [crm].[ActivityLinks] WHERE [EntityKey] = 'crm.company' AND [RecordId] IN (SELECT [Id] FROM [crm].[Companies])"));

        var after = (await w.Client.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{w.Activity.Id}"))!;
        Assert.NotNull(after.DistributedAt);
        Assert.Equal(3, after.DistributedCount);

        // Tekrar çağrı yeni aktivite açmaz.
        var second = await DistributeAsync(w.Client, w.Activity.Id);
        Assert.Equal((0, 3), (second.Created, second.AlreadyExisted));
        Assert.Equal(3, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities] WHERE [Subject] LIKE 'Kampanya:%'"));
    }

    [Fact]
    public async Task Distribute_is_rejected_without_snapshot_for_archived_campaign_and_closed_activity_and_writes_nothing()
    {
        var tenant = await TenantAsync();
        var client = await UserClientAsync(tenant, [.. Manager, .. Crm, .. CrmActivities]);
        var campaign = await CampaignAsync(client, "dag-ns", null);
        var activity = await ActivityAsync(client, campaign.Id, "PhoneRound");

        // Dondurulmuş kitle yok.
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"{Activities}/{activity.Id}/distribute", null)).StatusCode);

        // Kapanmış etkinlik.
        var done = await client.PutAsJsonAsync($"{Activities}/{activity.Id}", Save(activity.Version, campaign.Id, "Telefon", status: "Done"));
        Assert.Equal(HttpStatusCode.OK, done.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"{Activities}/{activity.Id}/distribute", null)).StatusCode);

        // Arşivli kampanya.
        var open = await ActivityAsync(client, campaign.Id, "Mail");
        var archived = await client.PostAsJsonAsync($"{Campaigns}/{campaign.Id}/archive", new SegmentActionRequest(campaign.Version));
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"{Activities}/{open.Id}/distribute", null)).StatusCode);

        Assert.Equal(0, await factory.ScalarAsync<int>(tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"{Activities}/{Guid.NewGuid()}/distribute", null)).StatusCode);
    }

    [Theory]
    [InlineData("Suspended")]
    [InlineData("Completed")]
    [InlineData("Cancelled")]
    public async Task Distribute_is_rejected_for_a_closed_campaign_and_works_after_reopening(string status)
    {
        var w = await WorldAsync(2);
        await SetStatusAsync(w.Client, w.Campaign.Id, status);

        Assert.Equal(HttpStatusCode.Conflict, (await w.Client.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
        Assert.Null((await w.Client.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{w.Activity.Id}"))!.DistributedAt);

        await SetStatusAsync(w.Client, w.Campaign.Id, "Launched");
        Assert.Equal(2, (await DistributeAsync(w.Client, w.Activity.Id)).Created);
    }

    [Fact]
    public async Task Distribute_rejects_more_than_200_targets_and_creates_no_activity()
    {
        var w = await WorldAsync(2);
        // Dondurulmuş kitleyi 201 uygun hedefe şişir (sınırı denemek için gövde doğrudan yazılır).
        var rows = string.Join(',', Enumerable.Range(0, 201).Select(_ => $"{{\"t\":\"{Guid.NewGuid()}\",\"s\":\"E\"}}"));
        Assert.Equal(1, await factory.ScalarAsync<int>(w.Tenant.Id,
            "UPDATE [marketing].[AudienceSnapshots] SET [Recipients] = @r; SELECT @@ROWCOUNT", ("@r", $"[{rows}]")));

        var response = await w.Client.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null);
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
    }

    [Fact]
    public async Task Another_tenant_cannot_distribute_the_activity()
    {
        var w = await WorldAsync(1);
        var other = await TenantAsync();
        var client = await UserClientAsync(other, [.. Manager, .. Crm]);

        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
        Assert.Equal(0, await factory.ScalarAsync<int>(other.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
    }

    [Fact]
    public async Task Distribute_needs_write_and_recipients_read_and_activity_scope_and_system_fields_are_read_only()
    {
        var w = await WorldAsync(2);

        var reader = await UserClientAsync(w.Tenant, [CampaignsRead, CampaignActivitiesRead, RecipientsRead, .. Crm]);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);

        var noRecipients = await UserClientAsync(w.Tenant, [CampaignsRead, CampaignActivitiesRead, CampaignActivitiesWrite, .. Crm]);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRecipients.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));

        // Yalnızca kendi kayıtları kapsamındaki kullanıcı başkasının etkinliğini göremez, dağıtamaz.
        var own = await UserClientAsync(w.Tenant, [.. Manager, .. Crm], RecordScope.Own);
        Assert.NotEqual(HttpStatusCode.OK, (await own.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));

        // Aktivite kayıt boru hattından açılır: CRM aktivite yazma izni olmayan kullanıcıda hiçbir aktivite açılmaz (hedef başına hata), etkinlik işaretlenmez.
        var noCrmWrite = await UserClientAsync(w.Tenant, [.. Manager, .. Crm]);
        var denied = await DistributeAsync(noCrmWrite, w.Activity.Id);
        Assert.Equal((0, 2), (denied.Created, denied.Failed));
        Assert.Equal(0, await factory.ScalarAsync<int>(w.Tenant.Id, "SELECT COUNT(*) FROM [crm].[Activities]"));
        Assert.Null((await w.Client.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{w.Activity.Id}"))!.DistributedAt);

        Assert.Equal(HttpStatusCode.OK, (await w.Client.PostAsync($"{Activities}/{w.Activity.Id}/distribute", null)).StatusCode);

        // DistributedAt istemciden yazılamaz.
        var current = (await w.Client.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{w.Activity.Id}"))!;
        var forged = DateTimeOffset.UtcNow.AddYears(-3);
        var put = await w.Client.PutAsJsonAsync($"{Activities}/{w.Activity.Id}", new
        {
            version = current.Version, campaignId = w.Campaign.Id, subject = current.Subject, distributedAt = forged, distributedCount = 99,
        });
        var after = (await w.Client.GetFromJsonAsync<CampaignActivityDto>($"{Activities}/{w.Activity.Id}"))!;
        Assert.Equal(current.DistributedAt, after.DistributedAt);
        Assert.Equal(2, after.DistributedCount);
        Assert.True(put.StatusCode is HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity);
    }

    // ---- Yardımcılar ----

    private static async Task SetStatusAsync(HttpClient client, Guid campaignId, string status)
    {
        var current = (await client.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaignId}"))!;
        var response = await client.PostAsJsonAsync($"{Campaigns}/{campaignId}/status", new CampaignStatusRequest(current.Version, status));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private async Task<DistributeResult> DistributeAsync(HttpClient client, Guid activityId)
    {
        var response = await client.PostAsync($"{Activities}/{activityId}/distribute", null);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<DistributeResult>())!;
    }

    private async Task<World> WorldAsync(int companies)
    {
        var tenant = await TenantAsync();
        var client = await UserClientAsync(tenant, [.. Manager, .. Crm, .. CrmActivities, .. new[] { CoreModule.Permissions.ReadCommunication, CoreModule.Permissions.ManageCommunication }]);
        var ids = new List<Guid>();
        for (var i = 0; i < companies; i++)
        {
            var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Dağıtım {i}", Industry: "Tekstil ve hazır giyim"));
            Assert.Equal(HttpStatusCode.Created, response.StatusCode);
            var company = (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
            ids.Add(company.Id);

            var contactResponse = await client.PostAsJsonAsync("/api/crm/contacts", new SaveContactRequest($"Kişi{i}", "Soyad"));
            var contact = (await contactResponse.Content.ReadFromJsonAsync<ContactDto>())!;
            await OkAsync(client, "/api/crm/company-contacts", new SaveCompanyContactRequest(company.Id, contact.Id, IsPrimary: true));
            await OkAsync(client, "/api/crm/person-contact-points", new SavePersonContactPointRequest(contact.Id, $"kisi{i}@dag.test", "Email"));
            var consent = new SaveConsentRequest("Email", $"kisi{i}@dag.test", "Marketing", "Granted", "manual", "test-kaniti", null, null, null);
            Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync("/api/communication/preferences", consent)).StatusCode);
        }

        var segmentResponse = await client.PostAsJsonAsync("/api/marketing/segments", new SaveSegmentRequest(
            Code: "dag", Name: "Dağıtım", Target: "Company", Kind: "Dynamic",
            Draft: new JsonObject { ["field"] = "crm.company.industry", ["operator"] = "eq", ["values"] = new JsonArray("Tekstil ve hazır giyim") }.ToJsonString()));
        Assert.Equal(HttpStatusCode.Created, segmentResponse.StatusCode);
        var segment = (await segmentResponse.Content.ReadFromJsonAsync<SegmentDto>())!;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync($"/api/marketing/segments/{segment.Id}/publish", new SegmentActionRequest())).StatusCode);

        var campaign = await CampaignAsync(client, "dag-1", segment.Id);
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsync($"{Campaigns}/{campaign.Id}/audience/snapshot", null)).StatusCode);
        var activity = await ActivityAsync(client, campaign.Id, "PhoneRound");
        return new World(tenant, client, campaign, activity, ids);
    }

    private static async Task OkAsync(HttpClient client, string url, object body)
    {
        var response = await client.PostAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode, $"{url}: {response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<CampaignDto> CampaignAsync(HttpClient client, string code, Guid? segmentId)
    {
        var response = await client.PostAsJsonAsync(Campaigns, new SaveCampaignRequest(
            Code: code, Name: $"Kampanya {code}", Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var campaign = (await response.Content.ReadFromJsonAsync<CampaignDto>())!;
        if (segmentId is { } id)
        {
            var entry = await client.PostAsJsonAsync("/api/marketing/campaign-audience", new SaveCampaignAudienceEntryRequest(CampaignId: campaign.Id, Mode: "Include", SegmentId: id));
            Assert.Equal(HttpStatusCode.Created, entry.StatusCode);
        }

        return campaign;
    }

    private static SaveCampaignActivityRequest Save(long version, Guid campaignId, string subject, string? type = null, string? status = null) =>
        new(Version: version, CampaignId: campaignId, Subject: subject, Type: type, Status: status);

    private static async Task<CampaignActivityDto> ActivityAsync(HttpClient client, Guid campaignId, string type)
    {
        var response = await client.PostAsJsonAsync(Activities, Save(0, campaignId, "Telefon", type));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CampaignActivityDto>())!;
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
