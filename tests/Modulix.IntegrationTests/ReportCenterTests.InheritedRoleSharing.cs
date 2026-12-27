using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Organization;
using Modulix.Core.Platform;
using Modulix.Core.Reporting;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Platform;
using Modulix.Shared.Access;
using Modulix.Shared.Reporting;
using Modulix.Shared.Users;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0054 dilim 4a eki: rolle paylaşım, rolü departmandan (alt departmanlara uygulanan dahil), ekipten ya da departman ekibinden alan
/// etkin üyeye de açılır. Mutlu yol, hata, tenant izolasyonu ve yetki.
/// </summary>
public partial class ReportCenterTests
{
    public enum RoleSource
    {
        Department,
        ParentDepartment,
        Team,
        DepartmentTeam,
    }

    private sealed record Member(HttpClient Client, Guid UserId, Guid MembershipId);

    private sealed record Departments(Guid RootId, Guid UnitId, Guid ChildId);

    [Theory]
    [InlineData(RoleSource.Department)]
    [InlineData(RoleSource.ParentDepartment)]
    [InlineData(RoleSource.Team)]
    [InlineData(RoleSource.DepartmentTeam)]
    public async Task A_report_and_dashboard_shared_to_a_role_reach_a_member_who_inherits_it_until_the_source_is_left(RoleSource source)
    {
        var s = await SetUpAsync();
        var units = await CreateDepartmentsAsync(s);
        var member = await MemberAsync(s, ViewerPermissions);
        var role = await InheritableRoleAsync(s, ViewerPermissions);
        var report = await SaveAsync(s.Admin, "Devralınan rol raporu", CountByStage);
        var reportUrl = $"{Reports}/{report.Summary.Id}";
        var dashboard = await CreateDashboardAsync(s.Admin, "Devralınan rol panosu", Number(report));
        var dashboardUrl = $"{Dashboards}/{dashboard.Summary.Id}";
        await ReadAsync<ReportDetailDto>(await ShareReportToAsync(s.Admin, report.Summary.Id, Group("role", role.Id)));
        await ReadAsync<DashboardDetailDto>(await ShareDashboardToAsync(s.Admin, dashboard.Summary.Id, Group("role", role.Id)));

        Assert.False(await CanSeeAsync(member.Client, reportUrl));
        Assert.False(await CanSeeAsync(member.Client, dashboardUrl));

        var teamId = Guid.Empty;
        switch (source)
        {
            case RoleSource.Department:
                await MoveToUnitAsync(s, member, units.UnitId);
                await SetDepartmentRoleAsync(s, units.UnitId, role.Id, inherit: false);
                break;
            case RoleSource.ParentDepartment:
                await MoveToUnitAsync(s, member, units.ChildId);
                await SetDepartmentRoleAsync(s, units.UnitId, role.Id, inherit: true);
                break;
            case RoleSource.Team:
                var team = await ReadAsync<Modulix.Shared.Users.TeamDetailDto>(
                    await s.Admin.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Rapor ekibi", null)), HttpStatusCode.Created);
                teamId = team.Id;
                await PutSuccessAsync(s.Admin, $"/api/teams/{teamId}/members", new SetTeamMembersRequest([member.MembershipId]));
                await PutSuccessAsync(s.Admin, $"/api/teams/{teamId}/roles", new SetTeamRolesRequest([role.Id]));
                break;
            default:
                await MoveToUnitAsync(s, member, units.UnitId);
                var unitTeam = (await ReadAsync<List<TeamDto>>(await s.Admin.GetAsync("/api/teams"))).Single(t => t.BusinessUnitId == units.UnitId);
                await PutSuccessAsync(s.Admin, $"/api/teams/{unitTeam.Id}/roles", new SetTeamRolesRequest([role.Id]));
                break;
        }

        Assert.True(await CanSeeAsync(member.Client, reportUrl));
        Assert.Contains((await ListAsync(member.Client, "shared")).Items, r => r.Id == report.Summary.Id);
        var run = await ReadAsync<ReportResultDto>(await member.Client.PostAsJsonAsync($"{reportUrl}/run", new RunReportRequest(null, null)));
        Assert.Equal("ok", run.Status);
        var seen = await ReadAsync<DashboardDetailDto>(await member.Client.GetAsync(dashboardUrl));
        Assert.Equal(dashboard.Summary.Id, Assert.Single(await DashboardsAsync(member.Client)).Id);
        Assert.Equal("ok", (await ReadAsync<ReportResultDto>(await WidgetDataAsync(member.Client, seen, 0))).Status);

        // Rol paylaşımda kaldıkça devralan üyenin varsayılan pano işareti de korunur.
        Assert.Equal(HttpStatusCode.OK, (await SetDefaultAsync(member.Client, dashboard.Summary.Id, true)).StatusCode);
        await ReadAsync<DashboardDetailDto>(await ShareDashboardToAsync(
            s.Admin, dashboard.Summary.Id, Group("role", role.Id), Group("businessUnit", units.ChildId)));
        Assert.True(Assert.Single(await DashboardsAsync(member.Client)).IsDefault);
        await ReadAsync<DashboardDetailDto>(await ShareDashboardToAsync(s.Admin, dashboard.Summary.Id, Group("role", role.Id)));
        Assert.True(Assert.Single(await DashboardsAsync(member.Client)).IsDefault);

        // Kaynaktan çıkan (departmandan taşınan ya da ekipten çıkarılan) üye bir sonraki istekte göremez.
        if (source == RoleSource.Team)
        {
            await PutSuccessAsync(s.Admin, $"/api/teams/{teamId}/members", new SetTeamMembersRequest([]));
        }
        else
        {
            await MoveToUnitAsync(s, member, units.RootId);
        }

        Assert.False(await CanSeeAsync(member.Client, reportUrl));
        Assert.False(await CanSeeAsync(member.Client, dashboardUrl));
        Assert.Empty(await DashboardsAsync(member.Client));
        Assert.Equal(HttpStatusCode.NotFound, (await member.Client.PostAsJsonAsync($"{reportUrl}/run", new RunReportRequest(null, null))).StatusCode);
    }

    [Fact]
    public async Task A_role_that_does_not_reach_sub_units_and_an_inherited_system_role_open_nothing()
    {
        var s = await SetUpAsync();
        var units = await CreateDepartmentsAsync(s);
        var inChild = await MemberAsync(s, ViewerPermissions);
        await MoveToUnitAsync(s, inChild, units.ChildId);
        var role = await InheritableRoleAsync(s, ViewerPermissions);
        await SetDepartmentRoleAsync(s, units.UnitId, role.Id, inherit: false);
        var report = await SaveAsync(s.Admin, "Alt departman raporu", CountByStage);
        var url = $"{Reports}/{report.Summary.Id}";
        await ReadAsync<ReportDetailDto>(await ShareReportToAsync(s.Admin, report.Summary.Id, Group("role", role.Id)));
        Assert.False(await CanSeeAsync(inChild.Client, url));

        // Sistem rolü departmana atanamaz; veride bulunsa bile devralınarak paylaşım açmaz.
        Guid systemId;
        using (var scope = factory.OpenScope(s.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            systemId = await db.Roles.Where(r => r.IsSystem).Select(r => r.Id).SingleAsync();
            db.BusinessUnitRoles.Add(new BusinessUnitRole(units.ChildId, systemId, false));
            await db.SaveChangesAsync();
        }

        await ReadAsync<ReportDetailDto>(await ShareReportToAsync(s.Admin, report.Summary.Id, Group("role", systemId)));
        Assert.False(await CanSeeAsync(inChild.Client, url));
    }

    [Fact]
    public async Task An_inherited_role_in_another_tenant_neither_reaches_nor_targets_this_tenants_report()
    {
        var s = await SetUpAsync();
        var other = await SetUpAsync();
        var role = await InheritableRoleAsync(s, ViewerPermissions);
        var report = await SaveAsync(s.Admin, "A firmasının raporu", CountByStage);
        await ReadAsync<ReportDetailDto>(await ShareReportToAsync(s.Admin, report.Summary.Id, Group("role", role.Id)));

        var otherUnits = await CreateDepartmentsAsync(other);
        var theirs = await MemberAsync(other, ViewerPermissions);
        var theirRole = await InheritableRoleAsync(other, ViewerPermissions);
        await MoveToUnitAsync(other, theirs, otherUnits.UnitId);
        await SetDepartmentRoleAsync(other, otherUnits.UnitId, theirRole.Id, inherit: true);

        Assert.False(await CanSeeAsync(theirs.Client, $"{Reports}/{report.Summary.Id}"));
        Assert.Empty((await ListAsync(theirs.Client, "shared")).Items);
        var theirReport = await SaveAsync(other.Admin, "B firmasının raporu", CountByStage);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await ShareReportToAsync(other.Admin, theirReport.Summary.Id, Group("role", role.Id))).StatusCode);
    }

    [Fact]
    public async Task Inherited_role_sharing_needs_the_read_permission_and_gives_no_edit_right()
    {
        var s = await SetUpAsync();
        var units = await CreateDepartmentsAsync(s);
        var report = await SaveAsync(s.Admin, "Salt görme", CountByStage);
        var url = $"{Reports}/{report.Summary.Id}";
        var dashboard = await CreateDashboardAsync(s.Admin, "Salt görme panosu", Number(report));
        var dashboardUrl = $"{Dashboards}/{dashboard.Summary.Id}";

        // Devralınan rolde rapor okuma izni yoksa paylaşım tek başına erişim vermez.
        var noRead = await MemberAsync(s, DataRead);
        var dataOnly = await InheritableRoleAsync(s, DataRead);
        await MoveToUnitAsync(s, noRead, units.ChildId);
        await SetDepartmentRoleAsync(s, units.UnitId, dataOnly.Id, inherit: true);
        await ReadAsync<ReportDetailDto>(await ShareReportToAsync(s.Admin, report.Summary.Id, Group("role", dataOnly.Id)));
        await ReadAsync<DashboardDetailDto>(await ShareDashboardToAsync(s.Admin, dashboard.Summary.Id, Group("role", dataOnly.Id)));
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.Client.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.Client.GetAsync(dashboardUrl)).StatusCode);

        // Yönetme ve paylaşma izni olan devralan üye de sahibi olmadığı raporu ve panoyu değiştiremez.
        var editor = await MemberAsync(s, [.. ViewerPermissions, CoreModule.Permissions.ManageReports, CoreModule.Permissions.ShareReports]);
        await MoveToUnitAsync(s, editor, units.ChildId);
        await ReadAsync<ReportDetailDto>(await ShareReportToAsync(s.Admin, report.Summary.Id, Group("role", dataOnly.Id)));
        Assert.True(await CanSeeAsync(editor.Client, url));
        Assert.True(await CanSeeAsync(editor.Client, dashboardUrl));
        Assert.Equal(HttpStatusCode.Forbidden, (await ShareReportToAsync(editor.Client, report.Summary.Id, Group("role", dataOnly.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ShareDashboardToAsync(editor.Client, dashboard.Summary.Id, Group("role", dataOnly.Id))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.Client.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.Client.DeleteAsync(dashboardUrl)).StatusCode);
    }

    [Theory]
    [InlineData(MembershipStatus.Support)]
    [InlineData(MembershipStatus.Disabled)]
    public async Task Support_and_inactive_memberships_get_no_share_from_an_inherited_role(MembershipStatus status)
    {
        var s = await SetUpAsync();
        var units = await CreateDepartmentsAsync(s);
        var member = await MemberAsync(s, ViewerPermissions);
        var direct = await MemberAsync(s, ViewerPermissions);
        var role = await InheritableRoleAsync(s, ViewerPermissions);
        await MoveToUnitAsync(s, member, units.UnitId);
        await SetDepartmentRoleAsync(s, units.UnitId, role.Id, inherit: false);
        var report = await SaveAsync(s.Admin, "Üyelik durumu", CountByStage);
        await ReadAsync<ReportDetailDto>(await ShareReportToAsync(s.Admin, report.Summary.Id, Group("role", role.Id)));
        Assert.NotNull(await GetAsMemberAsync(s, member, report.Summary.Id));
        using (var scope = factory.OpenScope(s.TenantId))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            Assert.True(await roles.SetMembershipRolesAsync(direct.MembershipId, [role.Id], CancellationToken.None));
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.Id == member.MembershipId || m.Id == direct.MembershipId)
                .ExecuteUpdateAsync(m => m.SetProperty(x => x.Status, status));
        }

        // Oturum yolundan bağımsız olarak görünürlük kuralının kendisi: devralınan rol açmaz, doğrudan atama eskisi gibi açar.
        Assert.Null(await GetAsMemberAsync(s, member, report.Summary.Id));
        Assert.NotNull(await GetAsMemberAsync(s, direct, report.Summary.Id));
    }

    private async Task<Modulix.Core.Reporting.ReportDetail?> GetAsMemberAsync(Setup s, Member member, Guid reportId)
    {
        using var outer = factory.Services.CreateScope();
        await using var scope = outer.ServiceProvider.GetRequiredService<ITenantScopeFactory>()
            .Create(new TenantContext(s.TenantId, member.UserId, member.MembershipId));
        return await scope.ServiceProvider.GetRequiredService<IReportCenter>().GetAsync(reportId, CancellationToken.None);
    }

    /// <summary>Departmana ve ekibe de atanabilen, üyesiz rol.</summary>
    private async Task<RoleSummary> InheritableRoleAsync(Setup s, IReadOnlyCollection<string> permissions)
    {
        using var scope = factory.OpenScope(s.TenantId);
        var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
        return await roles.CreateAsync(
            $"Rol {Guid.NewGuid():N}"[..20], permissions, CancellationToken.None,
            assignLevel: Modulix.Core.Contracts.Authorization.RoleAssignLevel.All);
    }

    private async Task<Member> MemberAsync(Setup s, IReadOnlyCollection<string> permissions)
    {
        var user = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.TenantId, permissions, Scope.All, user);
        return new Member(await LoginAsync(user), user.Id, await factory.GetMembershipIdAsync(user.Id, s.TenantId));
    }

    private async Task<Departments> CreateDepartmentsAsync(Setup s)
    {
        using var scope = factory.OpenScope(s.TenantId);
        var units = scope.ServiceProvider.GetRequiredService<IBusinessUnitService>();
        var root = (await units.ListAsync(CancellationToken.None)).Single(u => u.ParentId is null);
        var unit = await units.CreateAsync(root.Id, "Satış Departmanı", null, BusinessUnitKinds.Other, CancellationToken.None);
        var child = await units.CreateAsync(unit!.Unit.Id, "Saha Satış", null, BusinessUnitKinds.Other, CancellationToken.None);
        return new Departments(root.Id, unit.Unit.Id, child!.Unit.Id);
    }

    private static async Task MoveToUnitAsync(Setup s, Member member, Guid unitId)
    {
        var response = await s.Admin.PutAsJsonAsync($"/api/users/{member.MembershipId}/business-unit", new SetMembershipBusinessUnitRequest(unitId));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
    }

    private static Task SetDepartmentRoleAsync(Setup s, Guid unitId, Guid roleId, bool inherit) =>
        PutSuccessAsync(s.Admin, $"/api/business-units/{unitId}/roles", new SetBusinessUnitRolesRequest([new BusinessUnitRoleItem(roleId, inherit)]));

    private static async Task PutSuccessAsync<T>(HttpClient client, string url, T body)
    {
        var response = await client.PutAsJsonAsync(url, body);
        Assert.True(response.IsSuccessStatusCode, $"{url}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }
}
