using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Identity;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Hedef hiyerarşisi dilim A2: GET /api/crm/sales-targets/tree. Mutlu yol (firma/ekip/kullanıcı + gerçekleşen), silinmiş ekip, tenant izolasyonu,
/// yetki (iki izin birlikte), salt okunur lisansta okuma ve veri kapsamı dışındaki fırsatın gerçekleşene girmemesi.
/// </summary>
public class SalesTargetTreeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private static readonly string[] ManagerPermissions =
    [
        CompaniesRead, CompaniesWrite, OpportunitiesRead, OpportunitiesWrite, OpportunityAmountsRead, OpportunitiesChangeStage, OpportunitiesClose,
        SalesReportsRead, SalesTargetsRead, SalesTargetsManage,
    ];

    private sealed record Setup(Tenant Tenant, ModulixUser AdminUser, HttpClient Admin, Guid CompanyId);

    [Fact]
    public async Task Tree_shows_tenant_team_and_user_targets_with_actuals_from_the_record_pipeline()
    {
        var s = await SetUpAsync();
        var other = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [CompaniesRead], Scope.All, other);
        var team = await CreateTeamAsync(s, "Alfa", s.AdminUser, other);
        var anchor = await WinAsync(s.Admin, s.CompanyId, "Kazanıldı", 150m);
        var (start, end) = MonthRange(anchor);
        var open = await s.Admin.PostAsJsonAsync("/api/crm/opportunities",
            new SaveOpportunityRequest("Devam eden", s.CompanyId, Amount: 40m, ExpectedCloseDate: anchor));
        Assert.Equal(HttpStatusCode.Created, open.StatusCode);

        await PostTargetAsync(s.Admin, new SaveSalesTargetRequest("WonCount", "Tenant", null, null, start, end, 10m));
        await PostTargetAsync(s.Admin, new SaveSalesTargetRequest("WonCount", "Team", null, null, start, end, 6m, ScopeTeamId: team));
        await PostTargetAsync(s.Admin, new SaveSalesTargetRequest("WonCount", "User", s.AdminUser.Id, null, start, end, 4m));
        await PostTargetAsync(s.Admin, new SaveSalesTargetRequest("WonAmount", "Tenant", null, "TRY", start, end, 1_000m));

        var tree = await TreeAsync(s.Admin, anchor);

        Assert.Equal(("Tenant", false), (tree.Root.Kind, tree.PartialScope));
        var rootCount = Metric(tree.Root, "WonCount");
        Assert.Equal((10m, 6m, 1m), (rootCount.Target, rootCount.ChildTotal, rootCount.Actual));
        Assert.Equal("ChildrenShort", rootCount.Warning);
        Assert.Equal(150m, Metric(tree.Root, "WonAmount").Actual);
        Assert.Equal(40m, Metric(tree.Root, "WonAmount").ExpectedOpen);
        Assert.Equal(1m, rootCount.ExpectedOpen);

        var teamNode = Assert.Single(tree.Root.Children);
        Assert.Equal(("Team", team), (teamNode.Kind, teamNode.Id));
        var teamCount = Metric(teamNode, "WonCount");
        Assert.Equal((6m, 4m, 1m), (teamCount.Target, teamCount.ChildTotal, teamCount.Actual));
        var userNode = Assert.Single(teamNode.Children);
        Assert.Equal(s.AdminUser.Id, userNode.Id);
        Assert.Equal((4m, 1m), (Metric(userNode, "WonCount").Target, Metric(userNode, "WonCount").Actual));
        Assert.Equal(1m, Metric(userNode, "WonCount").ExpectedOpen);
    }

    [Fact]
    public async Task A_deleted_team_target_stays_in_the_tree_as_a_DeletedTeam_node()
    {
        var s = await SetUpAsync();
        var team = await CreateTeamAsync(s, "Geçici", s.AdminUser);
        var (start, end) = MonthRange(DateOnly.FromDateTime(DateTime.UtcNow));
        await PostTargetAsync(s.Admin, new SaveSalesTargetRequest("WonCount", "Team", null, null, start, end, 3m, ScopeTeamId: team));
        using (var scope = factory.OpenScope(s.Tenant.Id))
        {
            Assert.True(await scope.ServiceProvider.GetRequiredService<ITeamService>().DeleteAsync(team, CancellationToken.None));
        }

        var tree = await TreeAsync(s.Admin, DateOnly.FromDateTime(DateTime.UtcNow));

        var node = Assert.Single(tree.Root.Children);
        Assert.Equal(("DeletedTeam", team, null), (node.Kind, node.Id, node.Name));
        Assert.Equal(3m, Metric(node, "WonCount").Target);
    }

    [Fact]
    public async Task Another_tenants_targets_and_teams_never_appear_in_the_tree()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        var team = await CreateTeamAsync(a, "Yalnız A", a.AdminUser);
        var (start, end) = MonthRange(DateOnly.FromDateTime(DateTime.UtcNow));
        await PostTargetAsync(a.Admin, new SaveSalesTargetRequest("WonCount", "Team", null, null, start, end, 3m, ScopeTeamId: team));
        await WinAsync(a.Admin, a.CompanyId, "A kazandı", 10m);

        var tree = await TreeAsync(b.Admin, DateOnly.FromDateTime(DateTime.UtcNow));

        Assert.Empty(tree.Root.Children);
        Assert.Empty(tree.Root.Metrics);
        Assert.Empty(tree.UnavailableMetrics);
    }

    [Fact]
    public async Task Tree_needs_both_the_targets_and_the_sales_reports_permissions()
    {
        var s = await SetUpAsync();
        var onlyTargets = await UserAsync(s, [SalesTargetsRead], Scope.All);
        var onlyReports = await UserAsync(s, [SalesReportsRead], Scope.All);
        var both = await UserAsync(s, [SalesTargetsRead, SalesReportsRead], Scope.All);
        var none = await UserAsync(s, [CompaniesRead], Scope.All);

        Assert.Equal(HttpStatusCode.Forbidden, (await onlyTargets.GetAsync("/api/crm/sales-targets/tree")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await onlyReports.GetAsync("/api/crm/sales-targets/tree")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await none.GetAsync("/api/crm/sales-targets/tree")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await both.GetAsync("/api/crm/sales-targets/tree")).StatusCode);

        // Okuma izni hedefi yazdırmaz.
        var request = new SaveSalesTargetRequest("WonCount", "Tenant", null, null, new DateOnly(2033, 1, 1), new DateOnly(2033, 1, 31), 5m);
        Assert.Equal(HttpStatusCode.Forbidden, (await both.PostAsJsonAsync("/api/crm/sales-targets", request)).StatusCode);
    }

    [Fact]
    public async Task Invalid_period_kind_is_rejected_and_the_period_alias_is_accepted()
    {
        var s = await SetUpAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await s.Admin.GetAsync("/api/crm/sales-targets/tree?kind=Hafta")).StatusCode);
        var viaAlias = await s.Admin.GetFromJsonAsync<SalesTargetTreeDto>("/api/crm/sales-targets/tree?period=Quarter");
        Assert.Equal("Quarter", viaAlias!.PeriodKind);
    }

    [Fact]
    public async Task Tree_can_be_read_while_the_module_is_read_only_but_targets_cannot_be_written()
    {
        var s = await SetUpAsync();
        var (start, end) = MonthRange(DateOnly.FromDateTime(DateTime.UtcNow));
        await PostTargetAsync(s.Admin, new SaveSalesTargetRequest("WonCount", "Tenant", null, null, start, end, 5m));

        await factory.SetEntitlementEndAsync(s.Tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));

        var response = await s.Admin.GetAsync("/api/crm/sales-targets/tree");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(5m, Metric((await response.Content.ReadFromJsonAsync<SalesTargetTreeDto>())!.Root, "WonCount").Target);
        Assert.Equal(HttpStatusCode.Forbidden, (await s.Admin.PostAsJsonAsync(
            "/api/crm/sales-targets", new SaveSalesTargetRequest("WonCount", "Tenant", null, null, start.AddYears(1), end.AddYears(1), 5m))).StatusCode);
    }

    [Fact]
    public async Task An_opportunity_outside_the_data_scope_does_not_count_as_actual()
    {
        var s = await SetUpAsync();
        var anchor = await WinAsync(s.Admin, s.CompanyId, "Yöneticinin", 150m);
        var (start, end) = MonthRange(anchor);
        await PostTargetAsync(s.Admin, new SaveSalesTargetRequest("WonCount", "Tenant", null, null, start, end, 10m));
        var rep = await UserAsync(s, [CompaniesRead, OpportunitiesRead, SalesReportsRead, SalesTargetsRead], Scope.Own);

        var adminTree = await TreeAsync(s.Admin, anchor);
        var repTree = await TreeAsync(rep, anchor);

        Assert.Equal(1m, Metric(adminTree.Root, "WonCount").Actual);
        Assert.False(adminTree.PartialScope);
        Assert.Equal(0m, Metric(repTree.Root, "WonCount").Actual);
        Assert.True(repTree.PartialScope);
        Assert.Contains("PartialScope", repTree.Warnings);
    }

    [Fact]
    public async Task Amount_actuals_are_left_out_for_a_user_without_the_amount_permission()
    {
        var s = await SetUpAsync();
        var anchor = await WinAsync(s.Admin, s.CompanyId, "Tutarlı", 150m);
        var (start, end) = MonthRange(anchor);
        await PostTargetAsync(s.Admin, new SaveSalesTargetRequest("WonAmount", "Tenant", null, "TRY", start, end, 1_000m));
        var viewer = await UserAsync(s, [CompaniesRead, OpportunitiesRead, SalesReportsRead, SalesTargetsRead], Scope.All);

        var tree = await TreeAsync(viewer, anchor);

        Assert.False(tree.AmountsVisible);
        Assert.Contains("WonAmount", tree.UnavailableMetrics);
        var row = Metric(tree.Root, "WonAmount");
        Assert.Equal(1_000m, row.Target);
        Assert.Null(row.Actual);
    }

    // ---- Yardımcılar

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, ManagerPermissions, Scope.All, admin);
        var client = await LoginAsync(admin);
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Anka Ltd."));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return new Setup(tenant, admin, client, (await response.Content.ReadFromJsonAsync<CompanyDto>())!.Id);
    }

    private async Task<HttpClient> UserAsync(Setup s, IReadOnlyCollection<string> permissions, Scope scope)
    {
        var user = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, permissions, scope, user);
        return await LoginAsync(user);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private async Task<Guid> CreateTeamAsync(Setup s, string name, params ModulixUser[] users)
    {
        using var scope = factory.OpenScope(s.Tenant.Id);
        var teams = scope.ServiceProvider.GetRequiredService<ITeamService>();
        var team = await teams.CreateAsync(name, null, CancellationToken.None);
        var memberships = new List<Guid>();
        foreach (var user in users)
        {
            memberships.Add(await factory.GetMembershipIdAsync(user.Id, s.Tenant.Id));
        }

        Assert.NotNull(await teams.SetMembersAsync(team.Id, memberships, CancellationToken.None));
        return team.Id;
    }

    private static (DateOnly Start, DateOnly End) MonthRange(DateOnly anchor) =>
        (new DateOnly(anchor.Year, anchor.Month, 1), new DateOnly(anchor.Year, anchor.Month, 1).AddMonths(1).AddDays(-1));

    private static SalesTargetTreeMetricDto Metric(SalesTargetTreeNodeDto node, string metric) => Assert.Single(node.Metrics, m => m.Metric == metric);

    private static async Task PostTargetAsync(HttpClient client, SaveSalesTargetRequest request)
    {
        var response = await client.PostAsJsonAsync("/api/crm/sales-targets", request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    private static async Task<SalesTargetTreeDto> TreeAsync(HttpClient client, DateOnly anchor)
    {
        var response = await client.GetAsync($"/api/crm/sales-targets/tree?kind=Month&date={anchor:yyyy-MM-dd}");
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<SalesTargetTreeDto>())!;
    }

    /// <summary>Fırsat açar ve kazanıldı olarak kapatır; sunucunun kapanış günü (raporun dönem çapası) döner.</summary>
    private static async Task<DateOnly> WinAsync(HttpClient client, Guid companyId, string title, decimal amount)
    {
        var created = await client.PostAsJsonAsync("/api/crm/opportunities",
            new SaveOpportunityRequest(title, companyId, Amount: amount, ExpectedCloseDate: DateOnly.FromDateTime(DateTime.UtcNow)));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var opportunity = (await created.Content.ReadFromJsonAsync<OpportunityDto>())!;
        var won = await client.PostAsJsonAsync($"/api/crm/opportunities/{opportunity.Id}/win", new WinOpportunityRequestDto(opportunity.Version));
        Assert.Equal(HttpStatusCode.OK, won.StatusCode);
        return (await won.Content.ReadFromJsonAsync<OpportunityActionResultDto>())!.Opportunity.ActualCloseDate!.Value;
    }
}
