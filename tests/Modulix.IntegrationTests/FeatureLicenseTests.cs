using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Platform;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0062 dilim 2: modül bölümü lisansı. Planda olmayan bölüm firmada kapanır (menü, izin, 403), gerekçeli firma istisnası plan
/// dışlamasını ezer ve geri alınır, veri silinmez; tenant yalnızca oturumdan gelir, bir firmanın istisnası diğerini etkilemez.
/// </summary>
public class FeatureLicenseTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Quotes = "crm.quotes";

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private async Task<HttpClient> PlatformAsync(PlatformRole roles)
    {
        var user = await factory.CreateUserAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ModulixUser>>();
            var stored = (await users.FindByIdAsync(user.Id.ToString()))!;
            stored.IsPlatformAdministrator = true;
            stored.PlatformRoles = roles;
            Assert.True((await users.UpdateAsync(stored)).Succeeded);
        }

        return await LoginAsync(user);
    }

    private static string NewKey() => $"p-{Guid.NewGuid():N}"[..20];

    private async Task<(Guid TenantId, HttpClient Client)> LicensedTenantAsync(HttpClient platform, string[]? excluded)
    {
        var tenant = await factory.CreateTenantAsync();
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, QuotesRead, "core.settings.manage"], user);
        var plan = await platform.PostAsJsonAsync(
            "/api/platform/plans", new SavePlanRequest(NewKey(), "Plan", ["crm"], null, true, excluded));
        Assert.Equal(HttpStatusCode.Created, plan.StatusCode);
        var key = (await plan.Content.ReadFromJsonAsync<PlanDto>())!.Key;
        Assert.Equal(HttpStatusCode.NoContent, (await platform.PutAsJsonAsync(
            $"/api/platform/tenants/{tenant.Id}/plan", new AssignPlanRequest(key, "Satış"))).StatusCode);
        return (tenant.Id, await LoginAsync(user));
    }

    private static async Task<MyAccessResponse> AccessAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<MyAccessResponse>("/api/tenant/access"))!;

    [Fact]
    public async Task A_feature_missing_from_the_plan_closes_and_an_override_reopens_it_and_revoking_closes_it_again()
    {
        using var platform = await PlatformAsync(PlatformRole.Owner);
        var (tenantId, client) = await LicensedTenantAsync(platform, [Quotes]);
        using var _ = client;

        var access = await AccessAsync(client);
        Assert.Contains(Quotes, access.ClosedFeatures);
        Assert.DoesNotContain(QuotesRead, access.Permissions);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/crm/quotes")).StatusCode);
        Assert.DoesNotContain(Quotes, (await client.GetFromJsonAsync<List<ModuleFeatureDto>>("/api/tenant/features"))!.Select(f => f.Key));

        // Firma lisanssız bölümü tercihle açtıramaz da kapatamaz: tercih sessizce kabul edilir ama bölüm kapalı kalır.
        var overview = (await platform.GetFromJsonAsync<TenantFeatureLicenseResponse>($"/api/platform/tenants/{tenantId}/features"))!;
        Assert.False(overview.Features.Single(f => f.FeatureKey == Quotes).Licensed);

        // Gerekçeli istisna izin verir.
        var set = await platform.PutAsJsonAsync($"/api/platform/tenants/{tenantId}/features/{Quotes}", new SetFeatureLicenseRequest(true, "Pilot"));
        Assert.Equal(HttpStatusCode.NoContent, set.StatusCode);
        Assert.DoesNotContain(Quotes, (await AccessAsync(client)).ClosedFeatures);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/crm/quotes")).StatusCode);
        var licensed = (await platform.GetFromJsonAsync<TenantFeatureLicenseResponse>($"/api/platform/tenants/{tenantId}/features"))!.Features.Single(f => f.FeatureKey == Quotes);
        Assert.Equal((false, true, "Pilot", true), (licensed.PlanAllows, licensed.OverrideAllow, licensed.OverrideReason, licensed.Licensed));

        // Geri alınca yeniden kapanır; kayıt silinmez.
        Assert.Equal(HttpStatusCode.NoContent, (await platform.PostAsJsonAsync(
            $"/api/platform/tenants/{tenantId}/features/{Quotes}/revoke", new RevokeFeatureLicenseRequest("Pilot bitti"))).StatusCode);
        Assert.Contains(Quotes, (await AccessAsync(client)).ClosedFeatures);
        Assert.Equal(HttpStatusCode.Conflict, (await platform.PostAsJsonAsync(
            $"/api/platform/tenants/{tenantId}/features/{Quotes}/revoke", new RevokeFeatureLicenseRequest("Yine"))).StatusCode);
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.TenantFeatureOverrides.AsNoTracking().CountAsync(o => o.TenantId == tenantId && o.RevokedAt != null));

        // Denetim: platform kaydı ve gerekçe.
        var audit = await platform.GetFromJsonAsync<PlatformAuditPageResponse>($"/api/platform/audit?tenantId={tenantId}&pageSize=50");
        Assert.Contains(audit!.Items, i => i.Action == PlatformAuditActions.FeatureLicenseSet && i.Reason == "Pilot");
        Assert.Contains(audit.Items, i => i.Action == PlatformAuditActions.FeatureLicenseRevoked && i.Reason == "Pilot bitti");
    }

    [Fact]
    public async Task Without_any_plan_exclusion_nothing_is_closed_and_a_deny_override_closes_a_feature()
    {
        using var platform = await PlatformAsync(PlatformRole.Owner);
        var (tenantId, client) = await LicensedTenantAsync(platform, null);
        using var _ = client;
        Assert.Empty((await AccessAsync(client)).ClosedFeatures);

        Assert.Equal(HttpStatusCode.NoContent, (await platform.PutAsJsonAsync(
            $"/api/platform/tenants/{tenantId}/features/{Quotes}", new SetFeatureLicenseRequest(false, "Sözleşme"))).StatusCode);
        Assert.Contains(Quotes, (await AccessAsync(client)).ClosedFeatures);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/crm/quotes")).StatusCode);
    }

    [Fact]
    public async Task Invalid_input_is_rejected()
    {
        using var platform = await PlatformAsync(PlatformRole.Owner);
        var (tenantId, client) = await LicensedTenantAsync(platform, null);
        client.Dispose();

        var url = $"/api/platform/tenants/{tenantId}/features";
        Assert.Equal(HttpStatusCode.BadRequest, (await platform.PutAsJsonAsync($"{url}/crm.nope", new SetFeatureLicenseRequest(true, "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await platform.PutAsJsonAsync($"{url}/{Quotes}", new SetFeatureLicenseRequest(true, "  "))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await platform.PutAsJsonAsync($"{url}/{Quotes}", new SetFeatureLicenseRequest(true, new string('x', 501)))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await platform.PostAsJsonAsync($"{url}/{Quotes}/revoke", new RevokeFeatureLicenseRequest(""))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await platform.PutAsJsonAsync(
            $"/api/platform/tenants/{Guid.NewGuid()}/features/{Quotes}", new SetFeatureLicenseRequest(true, "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await platform.GetAsync($"/api/platform/tenants/{Guid.NewGuid()}/features")).StatusCode);

        // Plan: bilinmeyen anahtar 400.
        Assert.Equal(HttpStatusCode.BadRequest, (await platform.PostAsJsonAsync(
            "/api/platform/plans", new SavePlanRequest(NewKey(), "Plan", ["crm"], null, true, ["crm.nope"]))).StatusCode);
    }

    [Fact]
    public async Task An_override_of_one_tenant_does_not_affect_another_and_the_tenant_cannot_write_it()
    {
        using var platform = await PlatformAsync(PlatformRole.Owner);
        var (a, clientA) = await LicensedTenantAsync(platform, [Quotes]);
        var (b, clientB) = await LicensedTenantAsync(platform, [Quotes]);
        using var _a = clientA;
        using var _b = clientB;

        Assert.Equal(HttpStatusCode.NoContent, (await platform.PutAsJsonAsync(
            $"/api/platform/tenants/{a}/features/{Quotes}", new SetFeatureLicenseRequest(true, "Yalnız A"))).StatusCode);
        Assert.DoesNotContain(Quotes, (await AccessAsync(clientA)).ClosedFeatures);
        Assert.Contains(Quotes, (await AccessAsync(clientB)).ClosedFeatures);

        // Firma kullanıcısı platform ucunu kullanamaz.
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.PutAsJsonAsync(
            $"/api/platform/tenants/{b}/features/{Quotes}", new SetFeatureLicenseRequest(true, "Hile"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await clientB.GetAsync($"/api/platform/tenants/{a}/features")).StatusCode);

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(0, await db.TenantFeatureOverrides.AsNoTracking().CountAsync(o => o.TenantId == b));
    }

    [Fact]
    public async Task Roles_follow_the_access_table()
    {
        var tenant = await factory.CreateTenantAsync();
        using var support = await PlatformAsync(PlatformRole.Support);
        using var finance = await PlatformAsync(PlatformRole.Finance);
        var url = $"/api/platform/tenants/{tenant.Id}/features/{Quotes}";

        Assert.Equal(HttpStatusCode.OK, (await support.GetAsync($"/api/platform/tenants/{tenant.Id}/features")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PutAsJsonAsync(url, new SetFeatureLicenseRequest(false, "x"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await finance.PutAsJsonAsync(url, new SetFeatureLicenseRequest(false, "Finans"))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await support.PostAsJsonAsync($"{url}/revoke", new RevokeFeatureLicenseRequest("x"))).StatusCode);
    }
}
