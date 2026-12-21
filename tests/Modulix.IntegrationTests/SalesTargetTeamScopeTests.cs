using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Core.Teams;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Hedef hiyerarşisi dilim A1: hedef kapsamı Tenant | Team | User, yeni ölçütler (tutar ve adet), ekip doğrulaması, çakışma, tenant izolasyonu, yetki ve
/// ekip kapsamının tahmine kapalı olması.
/// </summary>
public class SalesTargetTeamScopeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private static readonly string[] ManagerPermissions =
        [CompaniesRead, OpportunitiesRead, SalesReportsRead, SalesTargetsRead, SalesTargetsManage, ForecastsRead, ForecastsWrite];

    private static readonly DateOnly Start = new(2033, 1, 1);
    private static readonly DateOnly End = new(2033, 3, 31);

    [Fact]
    public async Task Team_target_happy_path_and_tenant_user_team_targets_coexist_in_the_same_period()
    {
        var (admin, tenant, adminId) = await SetUpAsync();
        var tenantId = tenant.Id;
        var team = await CreateTeamAsync(tenantId, "Alfa");

        var teamTarget = await PostAsync(admin, new SaveSalesTargetRequest("WonAmount", "Team", null, "TRY", Start, End, 400m, ScopeTeamId: team));
        await PostAsync(admin, new SaveSalesTargetRequest("WonAmount", "Tenant", null, "TRY", Start, End, 1_000m));
        await PostAsync(admin, new SaveSalesTargetRequest("WonAmount", "User", adminId, "TRY", Start, End, 100m));

        Assert.Equal(("Team", team), (teamTarget.ScopeType, teamTarget.ScopeTeamId));
        Assert.Null(teamTarget.ScopeUserId);

        var listed = await admin.GetFromJsonAsync<CrmPage<SalesTargetDto>>($"/api/crm/sales-targets?scopeTeamId={team}");
        Assert.Equal(teamTarget.Id, Assert.Single(listed!.Items).Id);
    }

    [Theory]
    [InlineData("OpenPipelineAmount", "TRY", 500.5)]
    [InlineData("CreatedLeadCount", null, 40)]
    [InlineData("ConvertedLeadCount", null, 10)]
    [InlineData("ActivityCount", null, 120)]
    public async Task New_metrics_are_accepted_with_the_right_currency_shape(string metric, string? currency, double value)
    {
        var (admin, tenant, _) = await SetUpAsync();
        var tenantId = tenant.Id;
        var team = await CreateTeamAsync(tenantId, "Beta");

        var created = await PostAsync(admin, new SaveSalesTargetRequest(metric, "Team", null, currency, Start, End, (decimal)value, ScopeTeamId: team));
        Assert.Equal(metric, created.Metric);
    }

    [Fact]
    public async Task Team_target_validation_rejects_wrong_scope_shape_currency_count_and_overlap()
    {
        var (admin, tenant, adminId) = await SetUpAsync();
        var tenantId = tenant.Id;
        var team = await CreateTeamAsync(tenantId, "Gama");

        // Ekip hedefinde ekip zorunlu, kullanıcı verilmez; ekip yalnız ekip hedefinde verilir.
        await ExpectInvalidAsync(admin, new SaveSalesTargetRequest("WonAmount", "Team", null, "TRY", Start, End, 5m), "scopeTeamId");
        await ExpectInvalidAsync(admin, new SaveSalesTargetRequest("WonAmount", "Team", adminId, "TRY", Start, End, 5m, ScopeTeamId: team), "scopeUserId");
        await ExpectInvalidAsync(admin, new SaveSalesTargetRequest("WonAmount", "Tenant", null, "TRY", Start, End, 5m, ScopeTeamId: team), "scopeTeamId");
        await ExpectInvalidAsync(admin, new SaveSalesTargetRequest("WonAmount", "User", adminId, "TRY", Start, End, 5m, ScopeTeamId: team), "scopeTeamId");

        // Olmayan ekip.
        await ExpectInvalidAsync(admin, new SaveSalesTargetRequest("WonAmount", "Team", null, "TRY", Start, End, 5m, ScopeTeamId: Guid.NewGuid()), "scopeTeamId");

        // Para birimi: tutar ölçütünde zorunlu, adet ölçütünde olmaz; adet tam sayı.
        await ExpectInvalidAsync(admin, new SaveSalesTargetRequest("OpenPipelineAmount", "Team", null, null, Start, End, 5m, ScopeTeamId: team), "currency");
        await ExpectInvalidAsync(admin, new SaveSalesTargetRequest("ActivityCount", "Team", null, "TRY", Start, End, 5m, ScopeTeamId: team), "currency");
        await ExpectInvalidAsync(admin, new SaveSalesTargetRequest("CreatedLeadCount", "Team", null, null, Start, End, 2.5m, ScopeTeamId: team), "value");
        await ExpectInvalidAsync(admin, new SaveSalesTargetRequest("Bilinmeyen", "Team", null, null, Start, End, 5m, ScopeTeamId: team), "metric");

        // Çakışma: aynı ekip, ölçüt ve para biriminde dönem çakışamaz; başka ekip ya da ölçüt çakışmaz.
        var other = await CreateTeamAsync(tenantId, "Delta");
        await PostAsync(admin, new SaveSalesTargetRequest("ActivityCount", "Team", null, null, Start, End, 5m, ScopeTeamId: team));
        await ExpectInvalidAsync(admin, new SaveSalesTargetRequest("ActivityCount", "Team", null, null, End, End.AddMonths(1), 5m, ScopeTeamId: team), "periodStart");
        await PostAsync(admin, new SaveSalesTargetRequest("ActivityCount", "Team", null, null, Start, End, 5m, ScopeTeamId: other));
        await PostAsync(admin, new SaveSalesTargetRequest("CreatedLeadCount", "Team", null, null, Start, End, 5m, ScopeTeamId: team));

        // Ekip kimliği sonradan değişmez.
        var created = await PostAsync(admin, new SaveSalesTargetRequest("WonCount", "Team", null, null, Start, End, 5m, ScopeTeamId: team));
        var moved = await admin.PutAsJsonAsync($"/api/crm/sales-targets/{created.Id}",
            new SaveSalesTargetRequest("WonCount", "Team", null, null, Start, End, 5m, ScopeTeamId: other, Version: created.Version));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, moved.StatusCode);
    }

    [Fact]
    public async Task Another_tenants_team_is_rejected_and_targets_are_isolated_between_tenants()
    {
        var (adminA, tA, _) = await SetUpAsync();
        var (adminB, tB, _) = await SetUpAsync();
        var (tenantA, tenantB) = (tA.Id, tB.Id);
        var teamA = await CreateTeamAsync(tenantA, "A ekibi");
        var teamB = await CreateTeamAsync(tenantB, "B ekibi");

        await ExpectInvalidAsync(adminB, new SaveSalesTargetRequest("WonAmount", "Team", null, "TRY", Start, End, 5m, ScopeTeamId: teamA), "scopeTeamId");
        var created = await PostAsync(adminA, new SaveSalesTargetRequest("WonAmount", "Team", null, "TRY", Start, End, 5m, ScopeTeamId: teamA));
        await PostAsync(adminB, new SaveSalesTargetRequest("WonAmount", "Team", null, "TRY", Start, End, 5m, ScopeTeamId: teamB));

        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync($"/api/crm/sales-targets/{created.Id}")).StatusCode);
        var listed = await adminB.GetFromJsonAsync<CrmPage<SalesTargetDto>>("/api/crm/sales-targets");
        Assert.DoesNotContain(listed!.Items, t => t.ScopeTeamId == teamA);
    }

    [Fact]
    public async Task Team_target_management_needs_the_manage_permission_and_forecasts_reject_team_scope()
    {
        var (admin, tenant, _) = await SetUpAsync();
        var tenantId = tenant.Id;
        var team = await CreateTeamAsync(tenantId, "Epsilon");
        var readOnlyUser = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenantId, [SalesTargetsRead], Scope.All, readOnlyUser);
        var readOnly = await LoginAsync(readOnlyUser);

        var request = new SaveSalesTargetRequest("WonAmount", "Team", null, "TRY", Start, End, 5m, ScopeTeamId: team);
        Assert.Equal(HttpStatusCode.Forbidden, (await readOnly.PostAsJsonAsync("/api/crm/sales-targets", request)).StatusCode);
        var created = await PostAsync(admin, request);
        Assert.Equal(HttpStatusCode.OK, (await readOnly.GetAsync($"/api/crm/sales-targets/{created.Id}")).StatusCode);

        // Ekip kapsamı tahmine açılmaz.
        var forecast = await admin.PostAsJsonAsync("/api/crm/sales/forecasts", new CreateForecastRequestDto("Month", new DateOnly(2033, 2, 1), "Team", null, null));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, forecast.StatusCode);
    }

    private async Task<(HttpClient Admin, Tenant Tenant, Guid AdminId)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, ManagerPermissions, Scope.All, admin);
        return (await LoginAsync(admin), tenant, admin.Id);
    }

    private async Task<Guid> CreateTeamAsync(Guid tenantId, string name)
    {
        using var scope = factory.OpenScope(tenantId);
        return (await scope.ServiceProvider.GetRequiredService<ITeamService>().CreateAsync(name, null, CancellationToken.None)).Id;
    }

    private async Task<HttpClient> LoginAsync(Modulix.Infrastructure.Identity.ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<SalesTargetDto> PostAsync(HttpClient client, SaveSalesTargetRequest request)
    {
        var response = await client.PostAsJsonAsync("/api/crm/sales-targets", request);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SalesTargetDto>())!;
    }

    private static async Task ExpectInvalidAsync(HttpClient client, SaveSalesTargetRequest request, string field)
    {
        var response = await client.PostAsJsonAsync("/api/crm/sales-targets", request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(field, await response.Content.ReadAsStringAsync());
    }
}
