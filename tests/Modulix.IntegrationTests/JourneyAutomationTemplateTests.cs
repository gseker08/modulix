using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Modules;
using Modulix.Modules.Crm;
using Modulix.Modules.Marketing;
using Modulix.Modules.Marketing.Journeys;
using Modulix.Shared.Auth;
using Modulix.Shared.Automation;

namespace Modulix.IntegrationTests;

/// <summary>
/// Yolculuğa bağlı şablon kullanımı (ADR-0027, ADR-0056): koşula yolculuk kimliği eklenir, kural yalnızca taslak açılır. Gerçek veritabanı ve
/// Row-Level Security altında.
/// </summary>
public class JourneyAutomationTemplateTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string JourneyField = "marketing.journey-enrollment.journeyId";

    private static readonly string UseWelcome = $"/api/automation/templates/{JourneyAutomationTemplates.Welcome}/use";

    [Fact]
    public async Task Using_a_journey_template_with_a_binding_opens_an_unpublished_draft_bound_to_the_journey()
    {
        var (client, _) = await AdminAsync();
        var journeyId = Guid.NewGuid().ToString();

        var response = await client.PostAsJsonAsync(UseWelcome, new UseAutomationTemplateRequest("Bahar: Karşılama", new(JourneyField, journeyId)));

        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        var detail = (await response.Content.ReadFromJsonAsync<AutomationRuleDetailDto>())!;
        Assert.Equal("Draft", detail.Rule.Status);
        Assert.Null(detail.Published);
        Assert.Equal("Bahar: Karşılama", detail.Draft!.Name);
        var condition = detail.Draft.Definition.GetProperty("condition");
        Assert.Equal(JourneyField, condition.GetProperty("field").GetString());
        Assert.Equal(journeyId, condition.GetProperty("values")[0].GetString());
    }

    [Fact]
    public async Task A_missing_or_empty_body_copies_the_template_unchanged()
    {
        var (client, _) = await AdminAsync();

        foreach (var content in new HttpContent?[] { null, JsonContent.Create<object?>(null), JsonContent.Create(new { }) })
        {
            var response = await client.PostAsync(UseWelcome, content);

            Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
            var detail = (await response.Content.ReadFromJsonAsync<AutomationRuleDetailDto>())!;
            Assert.True(!detail.Draft!.Definition.TryGetProperty("condition", out var condition) || condition.ValueKind == JsonValueKind.Null);
        }
    }

    [Fact]
    public async Task An_unknown_binding_field_is_rejected_and_creates_nothing()
    {
        var (client, _) = await AdminAsync();

        var response = await client.PostAsJsonAsync(
            UseWelcome, new UseAutomationTemplateRequest(Binding: new("marketing.journey-enrollment.yok", "a")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, (await client.GetFromJsonAsync<AutomationRulePageDto>("/api/automation/rules"))!.TotalCount);
    }

    [Fact]
    public async Task Using_needs_manage_permission()
    {
        var tenant = await TenantAsync();
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CoreModule.Permissions.ReadAutomation, MarketingModule.Permissions.JourneysRead], RecordScope.All, user);
        var client = await LoginAsync(user.Email!);

        var response = await client.PostAsJsonAsync(UseWelcome, new UseAutomationTemplateRequest(Binding: new(JourneyField, Guid.NewGuid().ToString())));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task A_bound_rule_is_not_visible_to_another_tenant()
    {
        var (first, _) = await AdminAsync();
        var (second, _) = await AdminAsync();

        var response = await first.PostAsJsonAsync(UseWelcome, new UseAutomationTemplateRequest(Binding: new(JourneyField, Guid.NewGuid().ToString())));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var rule = (await response.Content.ReadFromJsonAsync<AutomationRuleDetailDto>())!;

        Assert.Equal(HttpStatusCode.NotFound, (await second.GetAsync($"/api/automation/rules/{rule.Rule.Id}")).StatusCode);
        Assert.Equal(0, (await second.GetFromJsonAsync<AutomationRulePageDto>("/api/automation/rules"))!.TotalCount);
    }

    private async Task<Modulix.Core.Platform.Tenant> TenantAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await factory.SetModuleAsync(tenant.Id, MarketingModule.ModuleKey, enabled: true);
        return tenant;
    }

    private async Task<(HttpClient Client, Guid TenantId)> AdminAsync()
    {
        var tenant = await TenantAsync();
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        return (await LoginAsync(admin.Email!), tenant.Id);
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
