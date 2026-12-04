using System.Net;
using System.Net.Http.Json;
using Modulix.Modules.Contracts;
using Modulix.Modules.Crm;
using Modulix.Modules.Marketing;
using Modulix.Modules.Orders;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Customization;
using Modulix.Shared.Marketing;
using Modulix.Shared.Settings;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0062 dilim 3a: kapalı bölümün türüne referans veren alan form düzeninden ve yazma yolundan süzülür; tekliften sipariş/sözleşme
/// oluşturma Teklifler bölümü kapalıyken 403 verir. Tercih tenant'a özeldir.
/// </summary>
public class FeatureFieldTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Key = "crm.features.disabled";

    private static readonly string[] Permissions =
    [
        CompaniesRead, CompaniesWrite, ContactsRead, OpportunitiesRead, OpportunitiesWrite, QuotesRead, ActivitiesRead, ActivitiesWrite,
        "core.settings.manage", "core.customization.manage",
        OrdersModule.Permissions.OrdersRead, OrdersModule.Permissions.OrdersCreate, OrdersModule.Permissions.FinancialsRead,
        ContractsModule.Permissions.ContractsRead, ContractsModule.Permissions.ContractsWrite, ContractsModule.Permissions.FinancialsRead,
        MarketingModule.Permissions.SegmentsRead, MarketingModule.Permissions.SegmentsWrite,
        MarketingModule.Permissions.CampaignsRead, MarketingModule.Permissions.CampaignsWrite,
    ];

    [Fact]
    public async Task Form_layouts_drop_the_field_of_a_closed_section_and_restore_it_when_reopened()
    {
        using var client = await ClientAsync(Permissions);
        Assert.Contains("opportunityId", (await FieldsAsync(client, "crm.quote")));
        Assert.Contains("opportunityId", (await FieldsAsync(client, "crm.activity")));

        await SetAsync(client, "crm.opportunities");
        Assert.DoesNotContain("opportunityId", await FieldsAsync(client, "crm.quote"));
        Assert.DoesNotContain("opportunityId", await FieldsAsync(client, "crm.activity"));
        Assert.Contains("title", await FieldsAsync(client, "crm.quote"));

        // Firma düzeni kaydedilse de (süzülmüş görünümden) alan geri gelmez; bölüm açılınca yerleşimi korunmuş döner.
        var layout = (await client.GetFromJsonAsync<List<FormLayoutDto>>("/api/form-layouts"))!.Single(l => l.EntityKey == "crm.quote");
        var save = await client.PutAsJsonAsync("/api/customization/form-layouts/crm.quote", new SaveFormLayoutRequest(
            layout.Tabs, layout.Sections, [.. layout.Fields.Select(f => new SaveFormFieldRequest(f.Key, f.Section, f.Span, f.Required, f.Visible))], layout.Version));
        Assert.True(save.IsSuccessStatusCode, await save.Content.ReadAsStringAsync());
        Assert.DoesNotContain("opportunityId", await FieldsAsync(client, "crm.quote"));

        await SetAsync(client);
        Assert.Contains("opportunityId", await FieldsAsync(client, "crm.quote"));
    }

    [Fact]
    public async Task Writing_a_closed_reference_is_ignored_without_an_error()
    {
        using var client = await ClientAsync(Permissions);
        await SetAsync(client, "crm.opportunities");
        var response = await client.PostAsJsonAsync("/api/crm/activities", new SaveActivityRequest(
            "Arama", ActivityType.Call, DateTimeOffset.UtcNow.AddHours(1), OpportunityId: Guid.NewGuid()));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        Assert.Null((await response.Content.ReadFromJsonAsync<ActivityDto>())!.OpportunityId);
    }

    [Fact]
    public async Task One_tenants_closed_section_does_not_filter_another_tenants_form()
    {
        using var closer = await ClientAsync(Permissions);
        using var other = await ClientAsync(Permissions);
        await SetAsync(closer, "crm.opportunities");
        Assert.DoesNotContain("opportunityId", await FieldsAsync(closer, "crm.activity"));
        Assert.Contains("opportunityId", await FieldsAsync(other, "crm.activity"));
    }

    [Fact]
    public async Task Creating_from_a_quote_is_forbidden_while_quotes_are_closed_and_needs_permissions()
    {
        using var client = await ClientAsync(Permissions);
        var id = Guid.NewGuid();

        // Açıkken kaynak teklifi bulamaz (404); kapalıyken kaynağa bakılmadan 403.
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/orders/from-quote/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/contracts/from-quote/{id}")).StatusCode);

        await SetAsync(client, "crm.quotes");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/orders/from-quote/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/contracts/from-quote/{id}")).StatusCode);

        // Yetkisiz kullanıcı zaten 403 alır.
        using var member = await ClientAsync([QuotesRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync($"/api/orders/from-quote/{id}")).StatusCode);
    }

    [Fact]
    public async Task Segments_and_campaigns_cannot_target_a_closed_lead_section_and_other_tenants_are_unaffected()
    {
        using var client = await ClientAsync(Permissions);
        using var other = await ClientAsync(Permissions);
        await SetAsync(client, CrmModule.Features.Leads);

        var segment = await client.PostAsJsonAsync("/api/marketing/segments", new SaveSegmentRequest(Code: "adaylar", Name: "Adaylar", Target: "Lead", Kind: "Static"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, segment.StatusCode);
        Assert.Contains("target", await segment.Content.ReadAsStringAsync());

        var campaign = await client.PostAsJsonAsync("/api/marketing/campaigns", new SaveCampaignRequest(
            Code: "aday-kampanya", Name: "Aday kampanyası", Target: "Lead", Channel: "Email", RecipientRule: "PrimaryContact"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, campaign.StatusCode);
        var body = await campaign.Content.ReadAsStringAsync(); Assert.True(body.Contains("target"), body);

        // Çekirdek hedef türü açıktır; başka firmada bölüm açıkken aynı istek başarılı olur.
        var company = await client.PostAsJsonAsync("/api/marketing/segments", new SaveSegmentRequest(Code: "firmalar", Name: "Firmalar", Target: "Company", Kind: "Static"));
        Assert.True(company.StatusCode == HttpStatusCode.Created, await company.Content.ReadAsStringAsync());
        var open = await other.PostAsJsonAsync("/api/marketing/segments", new SaveSegmentRequest(Code: "adaylar", Name: "Adaylar", Target: "Lead", Kind: "Static"));
        Assert.True(open.StatusCode == HttpStatusCode.Created, await open.Content.ReadAsStringAsync());

        // Yetkisiz kullanıcı segment oluşturamaz.
        using var member = await ClientAsync([QuotesRead]);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PostAsJsonAsync("/api/marketing/segments", new SaveSegmentRequest(Code: "x1", Name: "X", Target: "Company", Kind: "Static"))).StatusCode);
    }

    private static async Task<List<string>> FieldsAsync(HttpClient client, string entityKey) =>
        [.. (await client.GetFromJsonAsync<List<FormLayoutDto>>("/api/form-layouts"))!.Single(l => l.EntityKey == entityKey).Fields.Select(f => f.Key)];

    private static async Task SetAsync(HttpClient client, params string[] closed)
    {
        var setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(s => s.Key == Key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [Key] = new(string.Join(',', closed), setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<HttpClient> ClientAsync(string[] permissions)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, OrdersModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, ContractsModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, MarketingModule.ModuleKey, enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions, user);
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
