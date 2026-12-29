using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Audit;
using Modulix.Shared.Auth;
using Modulix.Shared.Marketing;
using Modulix.Shared.Records;
using static Modulix.Modules.Marketing.MarketingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>Kampanya kartı alanları, durum geçişleri ve hesaplanan toplam maliyet: mutlu yol, doğrulama, tenant izolasyonu ve yetki.</summary>
public class CampaignStatusTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Campaigns = "/api/marketing/campaigns";
    private const string Activities = "/api/marketing/campaign-activities";

    [Fact]
    public async Task New_fields_are_saved_returned_and_filtered()
    {
        var (_, client) = await SetUpAsync();
        var plain = await CreateAsync(client, Request("kart-0"));
        Assert.Equal(("Other", "Proposed", null), (plain.Type, plain.Status, plain.ActualCost));

        var full = await CreateAsync(client, Request("kart-1") with
        {
            Type = "Event", Offer = "Ücretsiz keşif", Message = "Hemen arayın", PromotionCode = "KIS26", ActualStartsOn = new DateOnly(2026, 1, 1),
            ActualEndsOn = new DateOnly(2026, 2, 1), ExpectedResponsePercent = 100, MiscCost = 250.50m, ExpectedRevenue = 9000m,
        });
        var read = (await client.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{full.Id}"))!;
        Assert.Equal(("Event", "Ücretsiz keşif", "Hemen arayın", "KIS26"), (read.Type, read.Offer, read.Message, read.PromotionCode));
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 2, 1), 100), (read.ActualStartsOn!.Value, read.ActualEndsOn!.Value, read.ExpectedResponsePercent!.Value));
        Assert.Equal((250.50m, 9000m, 250.50m), (read.MiscCost, read.ExpectedRevenue, read.ActualCost));

        Assert.Equal("kart-1", Assert.Single((await ListAsync(client, "?type=Event")).Items).Code);
        Assert.Equal(["kart-1", "kart-0"], (await ListAsync(client, "?sort=type")).Items.Select(c => c.Code));
        Assert.Equal(2, (await ListAsync(client, "?status=Draft")).TotalCount);
        Assert.Equal(2, (await ListAsync(client, "?status=Proposed")).TotalCount);

        // Eski istemcinin gönderdiği kaldırılmış alanlar (amaç, gerçekleşen maliyet) yok sayılır; tür korunur.
        var body = new JsonObject
        {
            ["version"] = read.Version, ["code"] = "kart-1", ["name"] = "Eski istemci", ["target"] = "Company", ["channel"] = "Email",
            ["recipientRule"] = "PrimaryContact", ["purpose"] = "x", ["actualCost"] = 1,
        };
        var old = await client.PutAsJsonAsync($"{Campaigns}/{full.Id}", body);
        Assert.Equal(HttpStatusCode.OK, old.StatusCode);
        Assert.Equal("Event", (await old.Content.ReadFromJsonAsync<CampaignDto>())!.Type);
    }

    [Fact]
    public async Task New_fields_are_audited_with_turkish_labels_and_amounts_stay_hidden_without_the_financial_permission()
    {
        var (tenant, client) = await SetUpAsync();
        var campaign = await CreateAsync(client, Request("denetim") with
        {
            Type = "Event", Offer = "Teklif metni", Message = "Mesaj", PromotionCode = "KOD", ActualStartsOn = new DateOnly(2026, 1, 1),
            ActualEndsOn = new DateOnly(2026, 2, 1), ExpectedResponsePercent = 12, MiscCost = 4321m, ExpectedRevenue = 8765m,
        });
        string history = $"/api/records/marketing.campaign/{campaign.Id}/history";

        var changes = (await client.GetFromJsonAsync<AuditPageResponse>(history))!.Items.SelectMany(e => e.Changes).ToDictionary(c => c.Field, c => c.Label);
        var expected = new Dictionary<string, string>
        {
            ["type"] = "Kampanya türü", ["offer"] = "Teklif", ["message"] = "Mesaj", ["promotionCode"] = "Promosyon kodu",
            ["miscCost"] = "Çeşitli maliyet", ["expectedRevenue"] = "Tahmini gelir", ["actualCost"] = "Toplam maliyet",
        };
        Assert.All(expected, e => Assert.Equal(e.Value, changes.GetValueOrDefault(e.Key)));
        Assert.All(["actualStartsOn", "actualEndsOn", "expectedResponsePercent"], f => Assert.NotEqual(f, changes.GetValueOrDefault(f, f)));

        var reader = await UserClientAsync(tenant, [CampaignsRead]);
        string hidden = await reader.GetStringAsync(history);
        Assert.DoesNotContain("4321", hidden);
        Assert.DoesNotContain("8765", hidden);
    }

    [Fact]
    public async Task Invalid_values_are_field_errors()
    {
        var (_, client) = await SetUpAsync();
        SaveCampaignRequest[] bad =
        [
            Request("h") with { ExpectedResponsePercent = -1 },
            Request("h") with { ExpectedResponsePercent = 101 },
            Request("h") with { MiscCost = -1m },
            Request("h") with { ExpectedRevenue = -1m },
            Request("h") with { Offer = new string('a', 2001) },
            Request("h") with { Message = new string('a', 257) },
            Request("h") with { PromotionCode = new string('a', 129) },
            Request("h") with { Type = "Yok" },
            Request("h") with { ActualStartsOn = new DateOnly(2026, 2, 1), ActualEndsOn = new DateOnly(2026, 1, 1) },
        ];
        foreach (var request in bad)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await client.PostAsJsonAsync(Campaigns, request)).StatusCode);
        }

        var campaign = await CreateAsync(client, Request("h-1"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SetStatusAsync(client, campaign, "Archived")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SetStatusAsync(client, campaign, "Yok")).StatusCode);
    }

    [Fact]
    public async Task Open_statuses_change_freely_and_the_archived_campaign_is_locked()
    {
        var (_, client) = await SetUpAsync();
        var campaign = await CreateAsync(client, Request("durum"));

        foreach (string status in new[] { "Launched", "Cancelled", "ReadyToLaunch", "Completed", "Suspended" })
        {
            var response = await SetStatusAsync(client, campaign, status);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            campaign = (await response.Content.ReadFromJsonAsync<CampaignDto>())!;
            Assert.Equal(status, campaign.Status);
        }

        // Eski sürüm çakışmadır.
        Assert.Equal(HttpStatusCode.Conflict, (await SetStatusAsync(client, campaign with { Version = campaign.Version - 1 }, "Launched")).StatusCode);

        // Genel güncelleme durumu değiştiremez.
        var generic = await client.PutAsJsonAsync($"/api/records/marketing.campaign/{campaign.Id}",
            new { version = campaign.Version, values = new { status = "Archived" } });
        Assert.NotEqual("Archived", (await client.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaign.Id}"))!.Status);
        Assert.NotEqual(HttpStatusCode.InternalServerError, generic.StatusCode);
        campaign = (await client.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaign.Id}"))!;

        var archived = (await (await client.PostAsJsonAsync($"{Campaigns}/{campaign.Id}/archive", new { version = campaign.Version })).Content.ReadFromJsonAsync<CampaignDto>())!;
        Assert.Equal("Archived", archived.Status);
        Assert.Equal(HttpStatusCode.Conflict, (await SetStatusAsync(client, archived, "Launched")).StatusCode);
        var restored = (await (await client.PostAsJsonAsync($"{Campaigns}/{campaign.Id}/restore", new { version = archived.Version })).Content.ReadFromJsonAsync<CampaignDto>())!;
        Assert.Equal("Proposed", restored.Status);
    }

    [Fact]
    public async Task Total_cost_is_activity_costs_plus_miscellaneous_cost()
    {
        var (_, client) = await SetUpAsync();
        var campaign = await CreateAsync(client, Request("toplam"));
        foreach (var (cost, status) in new (decimal?, string)[] { (100m, "Done"), (40.25m, "Cancelled"), (null, "Proposed") })
        {
            var activity = await client.PostAsJsonAsync(Activities,
                new SaveCampaignActivityRequest(CampaignId: campaign.Id, Subject: "e", ActualCost: cost, Status: status));
            Assert.Equal(HttpStatusCode.Created, activity.StatusCode);
        }

        Assert.Equal(140.25m, (await client.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaign.Id}"))!.ActualCost);
        var updated = await client.PutAsJsonAsync($"{Campaigns}/{campaign.Id}", Request("toplam") with { Version = campaign.Version, MiscCost = 10m });
        Assert.Equal(150.25m, (await updated.Content.ReadFromJsonAsync<CampaignDto>())!.ActualCost);
        Assert.Equal(150.25m, Assert.Single((await ListAsync(client, string.Empty)).Items).ActualCost);
        var report = (await client.GetFromJsonAsync<CampaignReportDto>("/api/marketing/reports/campaigns"))!;
        Assert.Equal(150.25m, Assert.Single(report.Rows).ActualCost);
    }

    [Fact]
    public async Task Status_change_needs_write_permission_and_stays_inside_the_tenant()
    {
        var (tenant, client) = await SetUpAsync();
        var (_, other) = await SetUpAsync();
        var campaign = await CreateAsync(client, Request("yetki"));
        var reader = await UserClientAsync(tenant, [CampaignsRead, CampaignsAudience]);

        Assert.Equal(HttpStatusCode.Forbidden, (await SetStatusAsync(reader, campaign, "Launched")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SetStatusAsync(other, campaign, "Launched")).StatusCode);
        Assert.Equal("Proposed", (await client.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaign.Id}"))!.Status);
    }

    private static Task<HttpResponseMessage> SetStatusAsync(HttpClient client, CampaignDto campaign, string status) =>
        client.PostAsJsonAsync($"{Campaigns}/{campaign.Id}/status", new CampaignStatusRequest(campaign.Version, status));

    private static SaveCampaignRequest Request(string code) =>
        new(Code: code, Name: $"Kampanya {code}", Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact", CostCurrency: "TRY");

    private static async Task<CampaignDto> CreateAsync(HttpClient client, SaveCampaignRequest request)
    {
        var response = await client.PostAsJsonAsync(Campaigns, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CampaignDto>())!;
    }

    private static async Task<PagedResult<CampaignDto>> ListAsync(HttpClient client, string query) =>
        (await client.GetFromJsonAsync<PagedResult<CampaignDto>>(Campaigns + query))!;

    private async Task<(Modulix.Core.Platform.Tenant Tenant, HttpClient Client)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, Modulix.Modules.Crm.CrmModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, Modulix.Modules.Marketing.MarketingModule.ModuleKey, enabled: true);
        var client = await UserClientAsync(tenant,
            [CampaignsRead, CampaignsWrite, CampaignsAudience, FinancialsRead, ReportsRead, CampaignActivitiesRead, CampaignActivitiesWrite]);
        return (tenant, client);
    }
    private async Task<HttpClient> UserClientAsync(Modulix.Core.Platform.Tenant tenant, string[] permissions)
    {
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, RecordScope.All, user);
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
