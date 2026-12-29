using System.Net;
using System.Net.Http.Json;
using Modulix.Core.Contracts.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Marketing;
using Modulix.Shared.Records;
using Modulix.Shared.Reporting;
using static Modulix.Modules.Marketing.MarketingModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Kampanya bütçesi ve gerçekleşen maliyet "marketing.financials.read" iznine bağlıdır: izinsiz okuyucuya tek kayıtta, listede, ham kayıt ucunda,
/// kampanya raporunda ve rapor kataloğunda gönderilmez; yazılamaz, süzülemez, sıralanamaz; ekranın boş gönderdiği değer kayıttakini silmez.
/// </summary>
public class CampaignFinancialsTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Campaigns = "/api/marketing/campaigns";

    [Fact]
    public async Task Budget_and_cost_are_hidden_everywhere_without_the_financial_permission_and_shown_with_it()
    {
        var (tenant, writer) = await SetUpAsync();
        var reader = await UserClientAsync(tenant, [CampaignsRead, ReportsRead, CoreRead]);
        var campaign = await CreateAsync(writer, "fin-1", budget: 5000m, cost: 1234m);

        // Tek kayıt: tutarlar gelmez, para birimi gelir.
        var one = (await reader.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaign.Id}"))!;
        Assert.Null(one.Budget);
        Assert.Null(one.ActualCost);
        Assert.Null(one.MiscCost);
        Assert.Null(one.ExpectedRevenue);
        Assert.Equal("EUR", one.CostCurrency);
        var raw = await reader.GetStringAsync($"/api/records/marketing.campaign/{campaign.Id}");
        Assert.DoesNotContain("5000", raw);
        Assert.DoesNotContain("1234", raw);

        // Liste.
        var list = (await reader.GetFromJsonAsync<PagedResult<CampaignDto>>(Campaigns))!;
        var item = Assert.Single(list.Items);
        Assert.Null(item.Budget);
        Assert.Null(item.ActualCost);

        // Rapor: satır gelir, bütçe ve maliyet (ve birim maliyet) gelmez.
        var report = (await reader.GetFromJsonAsync<CampaignReportDto>("/api/marketing/reports/campaigns"))!;
        var row = Assert.Single(report.Rows);
        Assert.Null(row.Budget);
        Assert.Null(row.ActualCost);
        Assert.Null(row.CostPerResponse);
        Assert.Null(row.CostPerLead);

        // Rapor kataloğu: hassas sütunlar yok.
        var catalog = (await reader.GetFromJsonAsync<ReportCatalogDto>("/api/reports/catalog"))!;
        Assert.DoesNotContain(catalog.Datasets.Single(d => d.Key == "marketing.campaigns").Columns, c => c.Field is "budget" or "actualCost" or "miscCost");

        // Süzme ve sıralama değeri sezdirir: reddedilir.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await reader.GetAsync("/api/records/marketing.campaign?budget=1")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await reader.GetAsync($"{Campaigns}?sort=-budget")).StatusCode);

        // İzinli kullanıcı değerleri görür.
        var full = (await writer.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaign.Id}"))!;
        Assert.Equal((5000m, 1234m), (full.Budget, full.ActualCost));
        Assert.Equal(1234m, Assert.Single((await writer.GetFromJsonAsync<CampaignReportDto>("/api/marketing/reports/campaigns"))!.Rows).ActualCost);
    }

    [Fact]
    public async Task A_save_without_amounts_keeps_them_and_giving_amounts_is_forbidden_without_the_permission()
    {
        var (tenant, writer) = await SetUpAsync();
        var editor = await UserClientAsync(tenant, [CampaignsRead, CampaignsWrite]);
        var campaign = await CreateAsync(writer, "fin-2", budget: 7000m, cost: 700m, revenue: 9500m);
        var seen = (await editor.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaign.Id}"))!;

        // Ekranın boş gönderdiği tutar kayıttakini silmez.
        var renamed = await editor.PutAsJsonAsync($"{Campaigns}/{campaign.Id}", Save(seen.Version, "fin-2", "Yeniden adlandı", null, null, "EUR"));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var after = (await writer.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaign.Id}"))!;
        Assert.Equal("Yeniden adlandı", after.Name);
        Assert.Equal((7000m, 700m), (after.Budget, after.ActualCost));
        Assert.Equal((700m, 9500m), (after.MiscCost, after.ExpectedRevenue));

        // Değer vermek yasaktır (güncelleme ve oluşturma).
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PutAsJsonAsync($"{Campaigns}/{campaign.Id}", Save(after.Version, "fin-2", "Yeniden adlandı", 1m, null, "EUR"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsJsonAsync(Campaigns, Save(0, "fin-3", "Yeni", null, 2m, "EUR"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PutAsJsonAsync($"{Campaigns}/{campaign.Id}", Save(after.Version, "fin-2", "Yeniden adlandı", null, null, "EUR", 3m))).StatusCode);
        Assert.Equal(9500m, (await writer.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaign.Id}"))!.ExpectedRevenue);
        Assert.Equal(HttpStatusCode.Created, (await editor.PostAsJsonAsync(Campaigns, Save(0, "fin-4", "Tutarsız", null, null, "EUR"))).StatusCode);
        Assert.Equal((7000m, 700m), ((await writer.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaign.Id}"))!.Budget, (await writer.GetFromJsonAsync<CampaignDto>($"{Campaigns}/{campaign.Id}"))!.ActualCost));
    }

    [Fact]
    public async Task Another_tenants_campaign_amounts_are_never_reachable()
    {
        var (tenantA, writerA) = await SetUpAsync();
        var (tenantB, writerB) = await SetUpAsync();
        var campaign = await CreateAsync(writerA, "fin-iso", budget: 9000m, cost: 10m);

        Assert.Equal(HttpStatusCode.NotFound, (await writerB.GetAsync($"{Campaigns}/{campaign.Id}")).StatusCode);
        var rowsB = (await writerB.GetFromJsonAsync<CampaignReportDto>("/api/marketing/reports/campaigns"))!.Rows;
        Assert.Empty(rowsB);
        Assert.NotEqual(tenantA.Id, tenantB.Id);
    }

    private static SaveCampaignRequest Save(long version, string code, string name, decimal? budget, decimal? cost, string currency, decimal? revenue = null) =>
        new(Version: version, Code: code, Name: name, Target: "Company", Channel: "Email", RecipientRule: "PrimaryContact", Budget: budget, MiscCost: cost, CostCurrency: currency, ExpectedRevenue: revenue);

    private static async Task<CampaignDto> CreateAsync(HttpClient client, string code, decimal budget, decimal cost, decimal? revenue = null)
    {
        var response = await client.PostAsJsonAsync(Campaigns, Save(0, code, $"Kampanya {code}", budget, cost, "EUR", revenue));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CampaignDto>())!;
    }

    private async Task<(Modulix.Core.Platform.Tenant Tenant, HttpClient Writer)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, Modulix.Modules.Crm.CrmModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, Modulix.Modules.Marketing.MarketingModule.ModuleKey, enabled: true);
        var writer = await UserClientAsync(tenant, [CampaignsRead, CampaignsWrite, FinancialsRead, ReportsRead, CoreRead]);
        return (tenant, writer);
    }

    private static readonly string CoreRead = Modulix.Core.Modules.CoreModule.Permissions.ReadReports;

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
