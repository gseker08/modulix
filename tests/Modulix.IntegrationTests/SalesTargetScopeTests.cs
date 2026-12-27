using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Reporting;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Satış hedefinin kayıt kapsamı (ADR-0081): liste, tek kayıt, revizyon, dışa aktarma, rapor veri kümesi, ağaç, genel görünüm ve analiz aynı süzgeçten
/// geçer; yazma kuralı okumadan dardır; hedef paylaşılamaz; çakışma doğrulaması kapsamsızdır; tenant izolasyonu.
/// </summary>
public class SalesTargetScopeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Targets = "/api/crm/sales-targets";

    private static readonly string[] Permissions =
    [
        CompaniesRead, CompaniesWrite, OpportunitiesRead, OpportunitiesWrite, OpportunityAmountsRead, SalesReportsRead, SalesTargetsRead,
        SalesTargetsManage, CoreModule.Permissions.ReadReports, CoreModule.Permissions.ExportReports,
    ];

    private static readonly DateOnly Start = new(2033, 1, 1);
    private static readonly DateOnly End = new(2033, 1, 31);

    private sealed record Setup(Tenant Tenant, HttpClient Admin, ModulixUser Me, ModulixUser Mate, Guid MyTeam, Guid MateTeam, Guid EmptyTeam);

    // Kullanıcı tutarları ayırt edici: kapsam dışı olanın hiçbir yanıtta geçmemesi aranır.
    private sealed record Seeded(SalesTargetDto Company, SalesTargetDto Mine, SalesTargetDto Mates, SalesTargetDto MyTeam, SalesTargetDto MateTeam, SalesTargetDto Empty);

    [Fact]
    public async Task Own_scope_reads_the_company_target_the_own_target_and_the_team_target_of_a_team_it_belongs_to()
    {
        var s = await SetUpAsync();
        var t = await SeedAsync(s);
        var rep = await ClientAsync(s, s.Me, Permissions, Scope.Own);

        var listed = await rep.GetFromJsonAsync<CrmPage<SalesTargetDto>>(Targets);
        Assert.Equal(new[] { t.Company.Id, t.Mine.Id, t.MyTeam.Id }.Order(), listed!.Items.Select(x => x.Id).Order());
        Assert.Equal(3, listed.TotalCount);

        foreach (var visible in new[] { t.Company, t.Mine, t.MyTeam })
        {
            Assert.Equal(HttpStatusCode.OK, (await rep.GetAsync($"{Targets}/{visible.Id}")).StatusCode);
        }

        foreach (var hidden in new[] { t.Mates, t.MateTeam, t.Empty })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await rep.GetAsync($"{Targets}/{hidden.Id}")).StatusCode);
        }
    }

    [Fact]
    public async Task Team_scope_reads_the_team_mates_target_and_all_scope_reads_everything()
    {
        var s = await SetUpAsync();
        var t = await SeedAsync(s);

        var lead = await ClientAsync(s, s.Me, Permissions, Scope.Team);
        var listed = await lead.GetFromJsonAsync<CrmPage<SalesTargetDto>>(Targets);
        // Ekip arkadaşının kullanıcı hedefi ve bütün üyeleri kapsanan "yalnız arkadaş" ekibinin hedefi de görünür; üyesiz ekip yalnız Tümü.
        Assert.Equal(new[] { t.Company.Id, t.Mine.Id, t.Mates.Id, t.MyTeam.Id, t.MateTeam.Id }.Order(), listed!.Items.Select(x => x.Id).Order());

        var all = await s.Admin.GetFromJsonAsync<CrmPage<SalesTargetDto>>(Targets);
        Assert.Equal(6, all!.TotalCount);
    }

    [Fact]
    public async Task Revisions_report_datasets_and_export_follow_the_target_scope()
    {
        var s = await SetUpAsync();
        var t = await SeedAsync(s);
        await ReviseAsync(s.Admin, t.Mine, 111m, "kendi gerekçesi");
        await ReviseAsync(s.Admin, t.Mates, 222m, "gizli gerekçe");
        var rep = await ClientAsync(s, s.Me, Permissions, Scope.Own);

        var revisions = await RunAsync(rep, new ReportSpecDto { Dataset = "crm.sales-target-revisions", Columns = ["reason"] });
        Assert.Equal("kendi gerekçesi", Assert.Single(revisions.Rows).Cells[0].ToString());

        var rows = await RunAsync(rep, new ReportSpecDto { Dataset = "crm.sales-targets", Columns = ["value"] });
        Assert.Equal(3, rows.Rows.Count);

        var created = await rep.PostAsJsonAsync("/api/reports/exports",
            new ExportReportRequest(new() { Dataset = "crm.sales-targets", Columns = ["scopeType", "value"] }, "Hedefler"));
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var export = (await created.Content.ReadFromJsonAsync<ReportExportDto>())!;
        var csv = await rep.GetStringAsync($"/api/reports/exports/{export.Id}/download");
        Assert.Contains("111", csv);
        Assert.Contains("1000", csv);
        Assert.DoesNotContain("222", csv);
        Assert.DoesNotContain("400", csv);
    }

    [Fact]
    public async Task Tree_overview_and_analytics_leave_hidden_targets_out()
    {
        var s = await SetUpAsync();
        await SeedAsync(s);
        var rep = await ClientAsync(s, s.Me, Permissions, Scope.Own);

        var tree = await rep.GetFromJsonAsync<SalesTargetTreeDto>($"{Targets}/tree?kind=Month&date=2033-01-15");
        Assert.True(tree!.PartialScope);
        Assert.Equal(1000m, tree.Root.Metrics.Single(m => m.Metric == "WonAmount").Target);
        Assert.Equal(300m, Assert.Single(tree.Root.Children).Metrics.Single(m => m.Metric == "WonAmount").Target);
        Assert.Equal(100m, Assert.Single(tree.Root.Children[0].Children).Metrics.Single(m => m.Metric == "WonAmount").Target);

        // Fırsat ve hedef kapsamı aynı (kendi): kendi hedefi gerçekleşenle kıyaslanır.
        var overview = await rep.GetFromJsonAsync<SalesOverviewDto>("/api/crm/sales/overview?kind=Month&date=2033-01-15");
        Assert.Equal(("UserSum", 100m), (overview!.AmountTarget!.Source, overview.AmountTarget.Value));

        // Fırsatlarda "tümü", hedefte "kendi": analizde başkasının hedefi boş kalır.
        await CreateOpportunityAsync(s.Admin, s.Me.Id, 10m);
        await CreateOpportunityAsync(s.Admin, s.Mate.Id, 20m);
        var mixed = await ClientAsync(s, s.Me, Permissions, Scope.Own, new() { ["crm.opportunity"] = Scope.All });
        var team = await mixed.GetFromJsonAsync<AnalyticsDto<List<TeamPerformanceRowDto>>>("/api/crm/sales/analytics/team?kind=Month&date=2033-01-15");
        Assert.Equal(100m, team!.Data.Single(r => r.Performance.OwnerId == s.Me.Id).Target);
        Assert.Null(team.Data.Single(r => r.Performance.OwnerId == s.Mate.Id).Target);
    }

    [Fact]
    public async Task Overview_does_not_compare_a_partial_target_sum_with_the_whole_realized_amount()
    {
        var s = await SetUpAsync();
        await PostAsync(s.Admin, new SaveSalesTargetRequest("WonAmount", "User", s.Me.Id, "TRY", Start, End, 100m));
        await PostAsync(s.Admin, new SaveSalesTargetRequest("WonAmount", "User", s.Mate.Id, "TRY", Start, End, 200m));
        var mixed = await ClientAsync(s, s.Me, Permissions, Scope.Own, new() { ["crm.opportunity"] = Scope.All });

        var overview = await mixed.GetFromJsonAsync<SalesOverviewDto>("/api/crm/sales/overview?kind=Month&date=2033-01-15");

        Assert.Equal("None", overview!.AmountTarget!.Source);
        Assert.Null(overview.AmountTarget.Value);
    }

    [Fact]
    public async Task Writing_needs_full_coverage_and_the_company_target_needs_all_scope()
    {
        var s = await SetUpAsync();
        var t = await SeedAsync(s);
        var rep = await ClientAsync(s, s.Me, Permissions, Scope.Own);

        // Şirket hedefi ve üyelikle görülen ekip hedefi okunur ama yazılamaz.
        foreach (var readOnly in new[] { t.Company, t.MyTeam })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await rep.PutAsJsonAsync($"{Targets}/{readOnly.Id}", Change(readOnly, 999m))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await DeleteAsync(rep, readOnly)).StatusCode);
        }

        // Görünmeyen hedef "bulunamadı"dır.
        Assert.Equal(HttpStatusCode.NotFound, (await rep.PutAsJsonAsync($"{Targets}/{t.Mates.Id}", Change(t.Mates, 999m))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await DeleteAsync(rep, t.Mates)).StatusCode);

        // Kendi hedefi yazılır.
        Assert.Equal(HttpStatusCode.OK, (await rep.PutAsJsonAsync($"{Targets}/{t.Mine.Id}", Change(t.Mine, 150m))).StatusCode);

        // Kapsam dışı kullanıcıya, kısmen kapsanan ekibe ve firmaya hedef açılamaz.
        foreach (var request in new[]
        {
            new SaveSalesTargetRequest("WonCount", "User", s.Mate.Id, null, Start, End, 5m),
            new SaveSalesTargetRequest("WonCount", "Team", null, null, Start, End, 5m, ScopeTeamId: s.MyTeam),
            new SaveSalesTargetRequest("WonCount", "Tenant", null, null, Start, End, 5m),
        })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await rep.PostAsJsonAsync(Targets, request)).StatusCode);
        }

        await PostAsync(rep, new SaveSalesTargetRequest("WonCount", "User", s.Me.Id, null, Start, End, 5m));
        Assert.Equal(7, (await s.Admin.GetFromJsonAsync<CrmPage<SalesTargetDto>>(Targets))!.TotalCount);

        // Bütün üyeleri kapsayan "ekip" kapsamı ekip hedefini yazar; firma hedefini yine yazamaz.
        var lead = await ClientAsync(s, s.Me, Permissions, Scope.Team);
        Assert.Equal(HttpStatusCode.OK, (await lead.PutAsJsonAsync($"{Targets}/{t.MyTeam.Id}", Change(t.MyTeam, 350m))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await lead.PutAsJsonAsync($"{Targets}/{t.Company.Id}", Change(t.Company, 999m))).StatusCode);
    }

    [Fact]
    public async Task A_type_specific_scope_exception_applies_and_targets_cannot_be_shared()
    {
        var s = await SetUpAsync();
        var t = await SeedAsync(s);
        var widened = await ClientAsync(s, s.Me, Permissions, Scope.Own, new() { ["crm.sales-target"] = Scope.All });

        Assert.Equal(6, (await widened.GetFromJsonAsync<CrmPage<SalesTargetDto>>(Targets))!.TotalCount);
        Assert.Equal(HttpStatusCode.OK, (await widened.PutAsJsonAsync($"{Targets}/{t.Company.Id}", Change(t.Company, 1_001m))).StatusCode);

        using var scope = factory.OpenScope(s.Tenant.Id);
        var shareable = scope.ServiceProvider.GetServices<Modulix.Core.Contracts.Records.IRecordStore>()
            .Where(x => x.EntityKey is "crm.sales-target" or "crm.sales-target-revision").ToList();
        Assert.Equal(2, shareable.Count);
        Assert.All(shareable, x => Assert.False(x.SupportsSharing));
        Assert.Equal(HttpStatusCode.NotFound, (await s.Admin.GetAsync($"{Targets}/{t.Company.Id}/shares")).StatusCode);

        // Paylaşım servisi doğrudan sorulur: uç eşlenmemiş olsa bile tür paylaşılamaz kalmalı.
        Guid membership = await factory.GetMembershipIdAsync(s.Me.Id, s.Tenant.Id);
        using var asMe = factory.OpenScope(s.Tenant.Id, (s.Me.Id, membership));
        Modulix.Core.Contracts.Records.IRecordShareService shares =
            asMe.ServiceProvider.GetRequiredService<Modulix.Core.Contracts.Records.IRecordShareService>();
        var shared = await shares.SetAsync(
            "crm.sales-target", t.Company.Id, Modulix.Core.Contracts.Records.RecordShareTargetKind.User, s.Mate.Id,
            Modulix.Core.Contracts.Records.RecordShareRights.Read, CancellationToken.None);
        Assert.False(shared.IsSuccess);
        Assert.Equal(Modulix.Core.Contracts.Records.RecordErrorCode.ValidationFailed, shared.Error!.Code);
    }

    [Fact]
    public async Task Overlap_is_rejected_even_when_the_existing_target_is_hidden()
    {
        var s = await SetUpAsync();
        await SeedAsync(s);
        var rep = await ClientAsync(s, s.Me, Permissions, Scope.Own);

        var response = await rep.PostAsJsonAsync(Targets, new SaveSalesTargetRequest("WonAmount", "User", s.Mate.Id, "TRY", Start, End, 5m));

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains("periodStart", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Another_tenants_targets_are_never_visible_or_writable()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        var t = await SeedAsync(a);
        var foreignRep = await ClientAsync(b, b.Me, Permissions, Scope.Team);

        Assert.Empty((await foreignRep.GetFromJsonAsync<CrmPage<SalesTargetDto>>(Targets))!.Items);
        Assert.Equal(HttpStatusCode.NotFound, (await foreignRep.GetAsync($"{Targets}/{t.Company.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await foreignRep.PutAsJsonAsync($"{Targets}/{t.Company.Id}", Change(t.Company, 1m))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Admin.GetAsync($"{Targets}/{t.Mine.Id}")).StatusCode);
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, Permissions, Scope.All, admin);
        var me = await factory.CreateUserAsync(tenant);
        var mate = await factory.CreateUserAsync(tenant);
        var myTeam = await CreateTeamAsync(tenant.Id, "Benim", me, mate);
        var mateTeam = await CreateTeamAsync(tenant.Id, "Arkadaş", mate);
        var emptyTeam = await CreateTeamAsync(tenant.Id, "Boş");
        return new Setup(tenant, await LoginAsync(admin), me, mate, myTeam, mateTeam, emptyTeam);
    }

    private static async Task<Seeded> SeedAsync(Setup s)
    {
        Task<SalesTargetDto> Add(string scopeType, Guid? user, Guid? team, decimal value) =>
            PostAsync(s.Admin, new SaveSalesTargetRequest("WonAmount", scopeType, user, "TRY", Start, End, value, ScopeTeamId: team));

        return new Seeded(
            await Add("Tenant", null, null, 1_000m),
            await Add("User", s.Me.Id, null, 100m),
            await Add("User", s.Mate.Id, null, 200m),
            await Add("Team", null, s.MyTeam, 300m),
            await Add("Team", null, s.MateTeam, 400m),
            await Add("Team", null, s.EmptyTeam, 500m));
    }

    private async Task<HttpClient> ClientAsync(Setup s, ModulixUser user, string[] permissions, Scope recordScope, Dictionary<string, Scope>? overrides = null)
    {
        using (var scope = factory.OpenScope(s.Tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var role = await roles.CreateAsync($"Rol {Guid.NewGuid():N}"[..20], permissions, CancellationToken.None, scope: recordScope, scopeOverrides: overrides);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(user.Id, s.Tenant.Id), [role.Id], CancellationToken.None));
        }

        return await LoginAsync(user);
    }

    private async Task<Guid> CreateTeamAsync(Guid tenantId, string name, params ModulixUser[] users)
    {
        using var scope = factory.OpenScope(tenantId);
        var teams = scope.ServiceProvider.GetRequiredService<ITeamService>();
        var team = await teams.CreateAsync(name, null, CancellationToken.None);
        var memberships = new List<Guid>();
        foreach (var user in users)
        {
            memberships.Add(await factory.GetMembershipIdAsync(user.Id, tenantId));
        }

        Assert.NotNull(await teams.SetMembersAsync(team.Id, memberships, CancellationToken.None));
        return team.Id;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static SaveSalesTargetRequest Change(SalesTargetDto t, decimal value) =>
        new(t.Metric, t.ScopeType, t.ScopeUserId, t.Currency, t.PeriodStart, t.PeriodEnd, value, ChangeReason: "güncelleme", Version: t.Version,
            ScopeTeamId: t.ScopeTeamId);

    private static async Task ReviseAsync(HttpClient client, SalesTargetDto target, decimal value, string reason)
    {
        var response = await client.PutAsJsonAsync($"{Targets}/{target.Id}", Change(target, value) with { ChangeReason = reason });
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient client, SalesTargetDto target) =>
        client.DeleteAsync($"{Targets}/{target.Id}?version={target.Version}");

    private static async Task<SalesTargetDto> PostAsync(HttpClient client, SaveSalesTargetRequest request)
    {
        var response = await client.PostAsJsonAsync(Targets, request);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<SalesTargetDto>())!;
    }

    private static async Task CreateOpportunityAsync(HttpClient admin, Guid ownerId, decimal amount)
    {
        var company = await admin.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Firma {Guid.NewGuid():N}"));
        Assert.True(company.IsSuccessStatusCode, await company.Content.ReadAsStringAsync());
        var companyId = (await company.Content.ReadFromJsonAsync<CompanyDto>())!.Id;
        var response = await admin.PostAsJsonAsync("/api/crm/opportunities",
            new SaveOpportunityRequest("Açık", companyId, Amount: amount, ExpectedCloseDate: new DateOnly(2033, 1, 15), OwnerId: ownerId));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<ReportResultDto> RunAsync(HttpClient client, ReportSpecDto spec)
    {
        var response = await client.PostAsJsonAsync("/api/reports/run", new RunReportRequest(spec, null));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ReportResultDto>())!;
    }
}
