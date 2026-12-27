using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Users;
using static Modulix.Core.Modules.CoreModule.Permissions;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Ekip rolleri (ADR-0068): ekibe atanan rolün izni üyeye geçer; sistem rolü ve düzeyi ekibi içermeyen rol atanamaz (409); başka tenant'ın
/// ekibi 404; yetki yükseltme koruması rol atamada ve rollü ekibe üye eklemede; değişiklik ekibin denetim kaydına yazılır.
/// </summary>
public class TeamRoleTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    [Fact]
    public async Task Team_role_grants_permission_to_members_and_revokes_immediately()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var member = await LoginAsync(s.Member);
        var team = await CreateTeamAsync(admin, "Satış ekibi");
        var role = await CreateRoleAsync(admin, "Ekip okuyucu", [CompaniesRead], RoleAssignLevel.Team);

        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/crm/companies")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutRolesAsync(admin, team.Id, role.Id)).StatusCode);
        var listed = (await admin.GetFromJsonAsync<List<TeamRoleDto>>($"/api/teams/{team.Id}/roles"))!;
        Assert.Equal(role.Id, Assert.Single(listed).RoleId);
        Assert.Equal(role.Id, Assert.Single((await admin.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{team.Id}"))!.Roles!).Id);

        await SetMembersAsync(admin, team.Id, s.MemberMembershipId);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/crm/companies")).StatusCode);

        // Ekipten çıkarınca izin önbellek beklemeden kalkar.
        await SetMembersAsync(admin, team.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/crm/companies")).StatusCode);

        // Üye ekibe geri alınıp rol ekipten kaldırılınca da kalkar.
        await SetMembersAsync(admin, team.Id, s.MemberMembershipId);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/crm/companies")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutRolesAsync(admin, team.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/crm/companies")).StatusCode);
    }

    [Fact]
    public async Task Role_from_both_direct_and_team_is_counted_once()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var member = await LoginAsync(s.Member);
        var team = await CreateTeamAsync(admin, "Çift yol");
        var role = await CreateRoleAsync(admin, "Çift yollu", [CompaniesRead], RoleAssignLevel.UserAndTeam);

        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/memberships/{s.MemberMembershipId}/roles", new SetMembershipRolesRequest([role.Id]))).StatusCode);
        await PutRolesAsync(admin, team.Id, role.Id);
        await SetMembersAsync(admin, team.Id, s.MemberMembershipId);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/crm/companies")).StatusCode);

        // Ekipten gelen kalkınca doğrudan atama izni korur; ikisi de kalkınca izin gider.
        await SetMembersAsync(admin, team.Id);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/crm/companies")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/memberships/{s.MemberMembershipId}/roles", new SetMembershipRolesRequest([]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/crm/companies")).StatusCode);
    }

    [Fact]
    public async Task System_role_and_non_team_level_role_are_conflicts_and_unknown_team_is_not_found()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var team = await CreateTeamAsync(admin, "Doğrulama");
        var userOnly = await CreateRoleAsync(admin, "Yalnız kullanıcı", [CompaniesRead], RoleAssignLevel.User);
        var teamRole = await CreateRoleAsync(admin, "Ekip rolü", [CompaniesRead], RoleAssignLevel.Team);
        var system = (await admin.GetFromJsonAsync<List<RoleDto>>("/api/roles"))!.Single(r => r.IsSystem);

        Assert.Equal(HttpStatusCode.Conflict, (await PutRolesAsync(admin, team.Id, system.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await PutRolesAsync(admin, team.Id, userOnly.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await PutRolesAsync(admin, Guid.NewGuid(), teamRole.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/teams/{Guid.NewGuid()}/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutRolesAsync(admin, team.Id, Guid.NewGuid())).StatusCode);

        // Ekibe atanmış rolün düzeyi ekibi içermez hale getirilemez; atama kalkınca getirilebilir.
        Assert.Equal(HttpStatusCode.OK, (await PutRolesAsync(admin, team.Id, teamRole.Id)).StatusCode);
        var listed = (await admin.GetFromJsonAsync<List<RoleDto>>("/api/roles"))!.Single(r => r.Id == teamRole.Id);
        Assert.Equal(1, listed.TeamCount);
        Assert.Equal(HttpStatusCode.Conflict, (await UpdateLevelAsync(admin, teamRole, RoleAssignLevel.User)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UpdateLevelAsync(admin, teamRole, RoleAssignLevel.UserAndTeam)).StatusCode);
        await PutRolesAsync(admin, team.Id);
        Assert.Equal(HttpStatusCode.OK, (await UpdateLevelAsync(admin, teamRole, RoleAssignLevel.User)).StatusCode);
    }

    [Fact]
    public async Task Deleting_a_team_assigned_role_moves_the_assignment_to_the_target_role()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var team = await CreateTeamAsync(admin, "Taşıma");
        var old = await CreateRoleAsync(admin, "Eski ekip rolü", [CompaniesRead], RoleAssignLevel.Team);
        var target = await CreateRoleAsync(admin, "Yeni ekip rolü", [CompaniesRead], RoleAssignLevel.Team);
        await PutRolesAsync(admin, team.Id, old.Id);

        var deleted = await admin.DeleteAsync($"/api/roles/{old.Id}?moveTo={target.Id}");
        Assert.True(deleted.IsSuccessStatusCode, await deleted.Content.ReadAsStringAsync());
        Assert.Equal(target.Id, Assert.Single((await admin.GetFromJsonAsync<List<TeamRoleDto>>($"/api/teams/{team.Id}/roles"))!).RoleId);
    }

    [Fact]
    public async Task Other_tenants_team_and_role_cannot_be_used()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var teamA = await CreateTeamAsync(adminA, "A ekibi");
        var teamB = await CreateTeamAsync(adminB, "B ekibi");
        var roleA = await CreateRoleAsync(adminA, "A ekip rolü", [CompaniesRead], RoleAssignLevel.Team);
        var roleB = await CreateRoleAsync(adminB, "B ekip rolü", [CompaniesRead], RoleAssignLevel.Team);

        // B'nin ekibine A yönetici olarak dokunamaz; B'nin rolü A'nın ekibine atanamaz.
        Assert.Equal(HttpStatusCode.NotFound, (await PutRolesAsync(adminA, teamB.Id, roleA.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminA.GetAsync($"/api/teams/{teamB.Id}/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutRolesAsync(adminA, teamA.Id, roleB.Id)).StatusCode);
        Assert.Empty((await adminB.GetFromJsonAsync<List<TeamRoleDto>>($"/api/teams/{teamB.Id}/roles"))!);
    }

    [Fact]
    public async Task Without_manage_users_permission_team_roles_are_forbidden()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var member = await LoginAsync(s.Member);
        var team = await CreateTeamAsync(admin, "Yetkisiz");
        var role = await CreateRoleAsync(admin, "Yetkisiz rol", [CompaniesRead], RoleAssignLevel.Team);

        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync($"/api/teams/{team.Id}/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutRolesAsync(member, team.Id, role.Id)).StatusCode);
    }

    [Fact]
    public async Task Non_administrator_cannot_assign_a_role_with_permissions_they_lack_or_change_members_of_such_a_team()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var actor = await LoginAsync(s.Actor);
        var team = await CreateTeamAsync(admin, "Yükseltme");
        var wide = await CreateRoleAsync(admin, "Geniş ekip rolü", [CompaniesRead, CompaniesWrite], RoleAssignLevel.Team);

        // Atayanda olmayan izni taşıyan rol ekibe atanamaz.
        Assert.Equal(HttpStatusCode.Forbidden, (await PutRolesAsync(actor, team.Id, wide.Id)).StatusCode);

        // Yönetici atadıktan sonra da yönetici olmayan rollü ekibe üye ekleyemez ya da çıkaramaz.
        Assert.Equal(HttpStatusCode.OK, (await PutRolesAsync(admin, team.Id, wide.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await actor.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest([s.MemberMembershipId]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await actor.PutAsJsonAsync($"/api/users/{s.MemberMembershipId}/teams", new SetMembershipTeamsRequest([team.Id]))).StatusCode);
        await SetMembersAsync(admin, team.Id, s.MemberMembershipId);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await actor.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest([]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await actor.DeleteAsync($"/api/teams/{team.Id}")).StatusCode);

        // Rolsüz ekibe üye ekleme ve atayanın tamamen taşıdığı rolü atama serbesttir.
        var plain = await CreateTeamAsync(actor, "Rolsüz ekip");
        Assert.Equal(HttpStatusCode.OK,
            (await actor.PutAsJsonAsync($"/api/teams/{plain.Id}/members", new SetTeamMembersRequest([s.MemberMembershipId]))).StatusCode);
        var narrow = await CreateRoleAsync(admin, "Dar ekip rolü", [ManageUsers], RoleAssignLevel.Team);
        Assert.Equal(HttpStatusCode.OK, (await PutRolesAsync(actor, plain.Id, narrow.Id)).StatusCode);
    }

    [Fact]
    public async Task Team_role_change_is_written_to_the_teams_audit_record()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var team = await CreateTeamAsync(admin, "Denetim");
        var role = await CreateRoleAsync(admin, "Denetlenen rol", [CompaniesRead], RoleAssignLevel.Team);
        Assert.Equal(HttpStatusCode.OK, (await PutRolesAsync(admin, team.Id, role.Id)).StatusCode);

        using var scope = factory.OpenScope(s.Tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var entries = await db.AuditLog.AsNoTracking()
            .Where(a => a.EntityKey == CoreModule.AuditedEntityKeys.Team && a.RecordId == team.Id && a.Action == AuditAction.Updated)
            .ToListAsync();
        Assert.Contains(entries, a => a.Changes.Contains("Denetlenen rol", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Team_role_is_shown_as_inherited_from_the_team_and_is_not_a_direct_role()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var team = await CreateTeamAsync(admin, "Destek ekibi");
        var role = await CreateRoleAsync(admin, "Ekipten gelen", [CompaniesRead], RoleAssignLevel.Team);
        await PutRolesAsync(admin, team.Id, role.Id);
        await SetMembersAsync(admin, team.Id, s.MemberMembershipId);

        var card = (await admin.GetFromJsonAsync<UserDto>($"/api/users/{s.MemberMembershipId}"))!;
        Assert.Empty(card.Roles);
        Assert.False(card.IsAdministrator);
        var inherited = Assert.Single(card.InheritedRoles!);
        Assert.Equal((role.Id, UserRoleSourceKind.Team, "Destek ekibi"), (inherited.Id, inherited.Source, inherited.SourceName));

        var access = (await admin.GetFromJsonAsync<UserAccessDto>($"/api/users/{s.MemberMembershipId}/access"))!;
        var source = Assert.Single(access.Roles!);
        Assert.Equal((UserRoleSourceKind.Team, "Destek ekibi"), (source.Source, source.SourceName));
        Assert.Null(source.ViaBusinessUnit);
        var grant = Assert.Single(access.Permissions.Single(p => p.Key == CompaniesRead).GrantedBy);
        Assert.Equal(UserRoleSourceKind.Team, grant.Source);
        Assert.Null(grant.ViaBusinessUnit);
    }

    private static Task<HttpResponseMessage> PutRolesAsync(HttpClient client, Guid teamId, params Guid[] roleIds) =>
        client.PutAsJsonAsync($"/api/teams/{teamId}/roles", new SetTeamRolesRequest(roleIds));

    private static async Task SetMembersAsync(HttpClient client, Guid teamId, params Guid[] membershipIds) =>
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/teams/{teamId}/members", new SetTeamMembersRequest(membershipIds))).StatusCode);

    private static Task<HttpResponseMessage> UpdateLevelAsync(HttpClient client, RoleDto role, RoleAssignLevel level) =>
        client.PutAsJsonAsync($"/api/roles/{role.Id}", new SaveRoleRequest(role.Name, role.Permissions, role.Scope, level));

    private static async Task<TeamDto> CreateTeamAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/teams", new SaveTeamRequest(name, null));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TeamDto>())!;
    }

    private static async Task<RoleDto> CreateRoleAsync(HttpClient client, string name, string[] permissions, RoleAssignLevel level)
    {
        var response = await client.PostAsJsonAsync("/api/roles", new SaveRoleRequest(name, permissions, RecordScope.All, level));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RoleDto>())!;
    }

    // Yönetici, düz üye (izinsiz) ve yalnızca core.users.manage taşıyan yönetici olmayan kullanıcı.
    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var member = await factory.CreateUserAsync(tenant);
        var actor = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.CreateRoleAsync(tenant.Id, [ManageUsers], actor);
        return new Setup(tenant, admin, member, actor, await factory.GetMembershipIdAsync(member.Id, tenant.Id));
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private sealed record Setup(Core.Platform.Tenant Tenant, ModulixUser Admin, ModulixUser Member, ModulixUser Actor, Guid MemberMembershipId);
}
