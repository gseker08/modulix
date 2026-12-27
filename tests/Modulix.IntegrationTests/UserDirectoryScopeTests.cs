using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Users;
using static Modulix.Core.Modules.CoreModule.Permissions;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using SharedScope = Modulix.Shared.Access.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0026: kullanıcı dizini kapsamlıdır. <c>core.users.manage</c> tenant geneli bir izindir ama yönetici olmayan işlemi yapan
/// yalnızca kendi kapsamındaki departmanların kullanıcılarını listeler, görür ve yönetir; başka bayinin kullanıcısı (kart, erişim,
/// sahip olunan kayıtlar, devre dışı bırakma, şifre sıfırlama, rol ve şirket görevleri, ekip üyeliği, kayıt devri) başka tenant'ınki
/// gibi "bulunamadı" döner. Tüm kayıtlar kapsamındaki yönetici ve platform/sistem bağlamı etkilenmez.
/// </summary>
public class UserDirectoryScopeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    [Fact]
    public async Task The_user_list_contains_only_users_of_the_managers_scope()
    {
        var t = await SetUpAsync();

        using var unitManager = await LoginAsync(t.UnitManager);
        var own = (await unitManager.GetFromJsonAsync<UserPageResponse>("/api/users?pageSize=100"))!;
        Assert.Equal(
            new[] { t.A2.Id, t.TreeManager.Id, t.UnitManager.Id }.Order(),
            own.Items.Select(u => u.UserId).Order());
        Assert.Equal(3, own.TotalCount);

        // "Departman ve altı": alt departmanın kullanıcısı da gelir, diğer bayi ve merkez gelmez.
        using var treeManager = await LoginAsync(t.TreeManager);
        var tree = (await treeManager.GetFromJsonAsync<UserPageResponse>("/api/users?pageSize=100"))!;
        Assert.Equal(
            new[] { t.A1Sub.Id, t.A2.Id, t.TreeManager.Id, t.UnitManager.Id }.Order(),
            tree.Items.Select(u => u.UserId).Order());

        // Arama da kapsamın dışına çıkmaz.
        Assert.Equal(0, (await unitManager.GetFromJsonAsync<UserPageResponse>($"/api/users?search={Uri.EscapeDataString(t.B1.Email!)}"))!.TotalCount);

        // Yönetici hepsini görür (kendisi, iki yönetici, a2, a1sub, b1).
        using var admin = await LoginAsync(t.Admin);
        Assert.Equal(6, (await admin.GetFromJsonAsync<UserPageResponse>("/api/users?pageSize=100"))!.TotalCount);
    }

    [Fact]
    public async Task Operations_on_another_dealers_user_are_not_found_and_change_nothing()
    {
        var t = await SetUpAsync();
        using var manager = await LoginAsync(t.UnitManager);
        using var admin = await LoginAsync(t.Admin);
        var b1 = await factory.GetMembershipIdAsync(t.B1.Id, t.Tenant.Id);
        var a2 = await factory.GetMembershipIdAsync(t.A2.Id, t.Tenant.Id);

        // Okuma uçları.
        foreach (var path in new[] { "", "/access", "/owned-records", "/business-unit", "/teams" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/users/{b1}{path}")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/memberships/{b1}/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/memberships/{b1}/companies")).StatusCode);

        // Değiştiren uçlar.
        foreach (var action in new[] { "disable", "enable", "password-reset", "close-sessions", "unlock" })
        {
            Assert.Equal(HttpStatusCode.NotFound, (await manager.PostAsync($"/api/users/{b1}/{action}", null)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await manager.PostAsJsonAsync($"/api/users/{b1}/transfer-records", new TransferRecordsRequest(a2))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.PutAsJsonAsync($"/api/memberships/{b1}/roles", new SetMembershipRolesRequest([]))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.PutAsJsonAsync($"/api/memberships/{b1}/companies", new SetMembershipCompaniesRequest([]))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.PutAsJsonAsync($"/api/users/{b1}/teams", new SetMembershipTeamsRequest([]))).StatusCode);

        // Hiçbiri etki etmedi: kullanıcı etkin ve yeri aynı.
        var card = (await admin.GetFromJsonAsync<UserDto>($"/api/users/{b1}"))!;
        Assert.Equal(UserStatus.Active, card.Status);
        Assert.Equal("Bayi B", card.BusinessUnitName);

        // Kendi kapsamındaki kullanıcıda aynı uçlar çalışır.
        foreach (var path in new[] { "", "/access", "/owned-records", "/business-unit", "/teams" })
        {
            Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/users/{a2}{path}")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/memberships/{a2}/roles")).StatusCode);
    }

    [Fact]
    public async Task Records_cannot_be_handed_over_to_a_user_outside_the_scope()
    {
        var t = await SetUpAsync();
        using var manager = await LoginAsync(t.UnitManager);
        var a2 = await factory.GetMembershipIdAsync(t.A2.Id, t.Tenant.Id);
        var b1 = await factory.GetMembershipIdAsync(t.B1.Id, t.Tenant.Id);

        var toOutsider = await manager.PostAsJsonAsync($"/api/users/{a2}/transfer-records", new TransferRecordsRequest(b1));
        Assert.Equal(HttpStatusCode.BadRequest, toOutsider.StatusCode);
        Assert.Contains("transferToMembershipId", await toOutsider.Content.ReadAsStringAsync());

        var disableWithHandover = await manager.PostAsJsonAsync($"/api/users/{a2}/disable", new DisableUserRequest(b1));
        Assert.Equal(HttpStatusCode.BadRequest, disableWithHandover.StatusCode);
        using var admin = await LoginAsync(t.Admin);
        Assert.Equal(UserStatus.Active, (await admin.GetFromJsonAsync<UserDto>($"/api/users/{a2}"))!.Status);
    }

    [Fact]
    public async Task Team_membership_of_users_outside_the_scope_cannot_be_changed()
    {
        var t = await SetUpAsync();
        using var manager = await LoginAsync(t.UnitManager);
        using var admin = await LoginAsync(t.Admin);
        var a2 = await factory.GetMembershipIdAsync(t.A2.Id, t.Tenant.Id);
        var b1 = await factory.GetMembershipIdAsync(t.B1.Id, t.Tenant.Id);

        var created = await manager.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Bayi ekibi", null));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var team = (await created.Content.ReadFromJsonAsync<TeamDetailDto>())!;

        // Kapsamındaki kullanıcıyı ekleyebilir, kapsam dışındakini ekleyemez.
        Assert.Equal(HttpStatusCode.OK, (await manager.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest([a2]))).StatusCode);
        var addOutsider = await manager.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest([a2, b1]));
        Assert.Equal(HttpStatusCode.BadRequest, addOutsider.StatusCode);
        Assert.Contains("membershipIds", await addOutsider.Content.ReadAsStringAsync());

        // Yönetici ekibe kapsam dışı bir kullanıcı eklerse ekip yönetici olmayan için yoktur: onu listeden çıkarıp kaydedemez.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest([a2, b1]))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest([a2]))).StatusCode);
        Assert.Equal(2, (await admin.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{team.Id}"))!.Members.Count);
    }

    [Fact]
    public async Task Tenants_are_isolated_and_the_unrestricted_admin_keeps_full_access()
    {
        var t = await SetUpAsync();
        var other = await factory.CreateTenantAsync();
        var otherAdmin = await factory.CreateUserAsync(other);
        await factory.MakeAdministratorAsync(other.Id, otherAdmin);
        using var otherClient = await LoginAsync(otherAdmin);
        var a2 = await factory.GetMembershipIdAsync(t.A2.Id, t.Tenant.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await otherClient.GetAsync($"/api/users/{a2}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherClient.GetAsync($"/api/memberships/{a2}/roles")).StatusCode);

        // Tüm kayıtlar kapsamındaki yönetici başka bayinin kullanıcısını görür ve yönetebilir.
        using var admin = await LoginAsync(t.Admin);
        var b1 = await factory.GetMembershipIdAsync(t.B1.Id, t.Tenant.Id);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/users/{b1}/access")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/memberships/{b1}/roles")).StatusCode);

        // Yetkisiz kullanıcı listeyi göremez.
        var plain = await factory.CreateUserAsync(t.Tenant);
        using var plainClient = await LoginAsync(plain);
        Assert.Equal(HttpStatusCode.Forbidden, (await plainClient.GetAsync("/api/users")).StatusCode);
    }

    [Fact]
    public async Task The_unrestricted_admin_lists_fills_and_deletes_any_team()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);
        var self = await factory.GetMembershipIdAsync(t.Admin.Id, t.Tenant.Id);
        var b1 = await factory.GetMembershipIdAsync(t.B1.Id, t.Tenant.Id);
        var team = await CreateTeamAsync(admin, "Merkez ekibi");

        await SetMembersAsync(admin, team, self, b1);
        Assert.Contains((await admin.GetFromJsonAsync<List<TeamDto>>("/api/teams"))!, x => x.Id == team);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/users/{self}/teams", new SetMembershipTeamsRequest([]))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/users/{self}/teams", new SetMembershipTeamsRequest([team]))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/teams/{team}")).StatusCode);
    }

    [Fact]
    public async Task A_restricted_manager_cannot_add_himself_to_a_team_but_can_leave_it()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);
        using var manager = await LoginAsync(t.UnitManager);
        var self = await factory.GetMembershipIdAsync(t.UnitManager.Id, t.Tenant.Id);
        var a2 = await factory.GetMembershipIdAsync(t.A2.Id, t.Tenant.Id);
        var team = await CreateTeamAsync(admin, "Bayi ekibi");
        await SetMembersAsync(admin, team, a2);

        // Ekip yönetilebilir olsa da iki uçtan da kendini ekleyemez.
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PutAsJsonAsync($"/api/teams/{team}/members", new SetTeamMembersRequest([a2, self]))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.PutAsJsonAsync($"/api/users/{self}/teams", new SetMembershipTeamsRequest([team]))).StatusCode);
        Assert.Single((await admin.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{team}"))!.Members);

        // Yönetici eklediyse iki uçtan da kendini çıkarabilir.
        await SetMembersAsync(admin, team, a2, self);
        Assert.Equal(HttpStatusCode.OK, (await manager.PutAsJsonAsync($"/api/teams/{team}/members", new SetTeamMembersRequest([a2]))).StatusCode);
        await SetMembersAsync(admin, team, a2, self);
        Assert.Equal(HttpStatusCode.NoContent, (await manager.PutAsJsonAsync($"/api/users/{self}/teams", new SetMembershipTeamsRequest([]))).StatusCode);
        Assert.Single((await admin.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{team}"))!.Members);
    }

    [Fact]
    public async Task A_team_with_members_outside_the_scope_is_invisible_to_a_restricted_manager()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);
        using var manager = await LoginAsync(t.UnitManager);
        var a2 = await factory.GetMembershipIdAsync(t.A2.Id, t.Tenant.Id);
        var b1 = await factory.GetMembershipIdAsync(t.B1.Id, t.Tenant.Id);
        var hidden = await CreateTeamAsync(admin, "Karma ekip");
        await SetMembersAsync(admin, hidden, a2, b1);
        var own = await CreateTeamAsync(manager, "Kendi ekibim");
        await SetMembersAsync(manager, own, a2);

        var listed = (await manager.GetFromJsonAsync<List<TeamDto>>("/api/teams"))!;
        Assert.Contains(listed, x => x.Id == own);
        Assert.DoesNotContain(listed, x => x.Id == hidden);
        var csv = await manager.GetStringAsync("/api/teams/export");
        Assert.Contains("Kendi ekibim", csv);
        Assert.DoesNotContain("Karma ekip", csv);

        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/teams/{hidden}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/teams/{hidden}/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.PutAsJsonAsync($"/api/teams/{hidden}/roles", new SetTeamRolesRequest([]))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.PutAsJsonAsync($"/api/teams/{hidden}", new SaveTeamRequest("Yeni ad", null))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.DeleteAsync($"/api/teams/{hidden}")).StatusCode);
        Assert.Equal("Karma ekip", (await admin.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{hidden}"))!.Name);

        // Kapsamındaki üyenin kartında bütün ekipleri görünür.
        var memberTeams = (await manager.GetFromJsonAsync<List<TeamDto>>($"/api/users/{a2}/teams"))!;
        Assert.Contains(memberTeams, x => x.Id == hidden);

        // Kendi departmanının ekibini yönetir.
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/teams/{own}/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.PutAsJsonAsync($"/api/teams/{own}", new SaveTeamRequest("Kendi ekibim 2", null))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await manager.DeleteAsync($"/api/teams/{own}")).StatusCode);
    }

    [Fact]
    public async Task A_restricted_manager_cannot_add_users_to_an_unmanageable_team_but_can_remove_them()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);
        using var manager = await LoginAsync(t.UnitManager);
        var a2 = await factory.GetMembershipIdAsync(t.A2.Id, t.Tenant.Id);
        var b1 = await factory.GetMembershipIdAsync(t.B1.Id, t.Tenant.Id);
        var hidden = await CreateTeamAsync(admin, "Karma ekip");
        await SetMembersAsync(admin, hidden, b1);

        var add = await manager.PutAsJsonAsync($"/api/users/{a2}/teams", new SetMembershipTeamsRequest([hidden]));
        Assert.Equal(HttpStatusCode.BadRequest, add.StatusCode);
        Assert.Contains("teamIds", await add.Content.ReadAsStringAsync());
        Assert.Single((await admin.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{hidden}"))!.Members);

        // Zaten üye olunan ekip istekte kalınca korunur.
        await SetMembersAsync(admin, hidden, a2, b1);
        var own = await CreateTeamAsync(manager, "Kendi ekibim");
        Assert.Equal(HttpStatusCode.NoContent, (await manager.PutAsJsonAsync($"/api/users/{a2}/teams", new SetMembershipTeamsRequest([hidden, own]))).StatusCode);
        Assert.Equal(2, (await admin.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{hidden}"))!.Members.Count);

        Assert.Equal(HttpStatusCode.NoContent, (await manager.PutAsJsonAsync($"/api/users/{a2}/teams", new SetMembershipTeamsRequest([own]))).StatusCode);
        Assert.Single((await admin.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{hidden}"))!.Members);
    }

    [Fact]
    public async Task A_team_with_a_member_without_a_department_is_invisible_to_a_restricted_manager()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);
        using var manager = await LoginAsync(t.UnitManager);
        var a2 = await factory.GetMembershipIdAsync(t.A2.Id, t.Tenant.Id);
        var team = await CreateTeamAsync(admin, "Departmansız üyeli ekip");
        await SetMembersAsync(admin, team, a2);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/teams/{team}")).StatusCode);

        // Gerçek akışlar her üyeliği bir departmana bağlar; departmansız durum doğrudan veritabanında kurulur.
        using (var scope = factory.OpenScope(t.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Equal(1, await db.BusinessUnitMembers.Where(m => m.MembershipId == a2).ExecuteDeleteAsync());
        }

        Assert.DoesNotContain((await manager.GetFromJsonAsync<List<TeamDto>>("/api/teams"))!, x => x.Id == team);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/teams/{team}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.DeleteAsync($"/api/teams/{team}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/api/teams/{team}")).StatusCode);
    }

    [Fact]
    public async Task Department_teams_and_sub_department_members_follow_the_managers_scope()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);
        using var unitManager = await LoginAsync(t.UnitManager);
        using var treeManager = await LoginAsync(t.TreeManager);
        var a1Sub = await factory.GetMembershipIdAsync(t.A1Sub.Id, t.Tenant.Id);
        var units = (await admin.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!;
        var teams = (await admin.GetFromJsonAsync<List<TeamDto>>("/api/teams"))!;
        Guid DepartmentTeam(string unit) => teams.Single(x => x.BusinessUnitId == units.Single(u => u.Name == unit).Id).Id;

        Assert.Equal(HttpStatusCode.OK, (await unitManager.GetAsync($"/api/teams/{DepartmentTeam("Bayi A")}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await unitManager.GetAsync($"/api/teams/{DepartmentTeam("Bayi B")}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await unitManager.DeleteAsync($"/api/teams/{DepartmentTeam("Bayi B")}")).StatusCode);

        // Kapsamındaki kullanıcıyı başka departmanın varsayılan ekibine ekleyemez.
        var a2 = await factory.GetMembershipIdAsync(t.A2.Id, t.Tenant.Id);
        var otherDepartmentTeam = DepartmentTeam("Bayi B");
        var add = await unitManager.PutAsJsonAsync($"/api/users/{a2}/teams", new SetMembershipTeamsRequest([otherDepartmentTeam]));
        Assert.Equal(HttpStatusCode.BadRequest, add.StatusCode);
        Assert.Contains("teamIds", await add.Content.ReadAsStringAsync());
        Assert.DoesNotContain(
            (await admin.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{otherDepartmentTeam}"))!.Members,
            m => m.MembershipId == a2);

        // Alt departman üyeli ekibi "departman ve altı" yöneticisi yönetir, yalnızca departman yöneticisi görmez.
        var team = await CreateTeamAsync(admin, "Alt bayi ekibi");
        await SetMembersAsync(admin, team, a1Sub);
        Assert.Equal(HttpStatusCode.NotFound, (await unitManager.GetAsync($"/api/teams/{team}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await treeManager.PutAsJsonAsync($"/api/teams/{team}", new SaveTeamRequest("Alt bayi", null))).StatusCode);
    }

    [Fact]
    public async Task Another_tenants_team_is_not_found_and_team_endpoints_require_the_permission()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);
        var team = await CreateTeamAsync(admin, "Bizim ekip");

        var other = await factory.CreateTenantAsync();
        var otherAdmin = await factory.CreateUserAsync(other);
        await factory.MakeAdministratorAsync(other.Id, otherAdmin);
        using var otherClient = await LoginAsync(otherAdmin);
        Assert.Equal(HttpStatusCode.NotFound, (await otherClient.GetAsync($"/api/teams/{team}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherClient.GetAsync($"/api/teams/{team}/roles")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await otherClient.DeleteAsync($"/api/teams/{team}")).StatusCode);

        using var plain = await LoginAsync(await factory.CreateUserAsync(t.Tenant));
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.GetAsync("/api/teams")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.PutAsJsonAsync($"/api/teams/{team}/members", new SetTeamMembersRequest([]))).StatusCode);
    }

    private static async Task<Guid> CreateTeamAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/teams", new SaveTeamRequest(name, null));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<TeamDetailDto>())!.Id;
    }

    private static async Task SetMembersAsync(HttpClient client, Guid teamId, params Guid[] membershipIds)
    {
        var response = await client.PutAsJsonAsync($"/api/teams/{teamId}/members", new SetTeamMembersRequest(membershipIds));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_restricted_manager_does_not_see_the_names_of_departments_outside_the_scope_in_inherited_roles()
    {
        var t = await SetUpAsync();
        using var admin = await LoginAsync(t.Admin);
        using var manager = await LoginAsync(t.UnitManager);
        var a2 = await factory.GetMembershipIdAsync(t.A2.Id, t.Tenant.Id);
        var units = (await admin.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!;
        var root = units.Single(u => u.ParentId is null);
        var other = units.Single(u => u.Name == "Bayi B");

        async Task<Guid> RoleAsync(string name, string[] permissions)
        {
            var response = await admin.PostAsJsonAsync("/api/roles", new SaveRoleRequest(name, permissions, SharedScope.Own, RoleAssignLevel.All));
            return (await response.Content.ReadFromJsonAsync<RoleDto>())!.Id;
        }

        var fromRoot = await RoleAsync("Merkezden gelen", [ManageCompanies]);
        var fromOtherTeam = await RoleAsync("Başka ekipten gelen", []);
        var fromManualTeam = await RoleAsync("Elle ekipten gelen", []);
        Assert.True((await admin.PutAsJsonAsync(
            $"/api/business-units/{root.Id}/roles", new SetBusinessUnitRolesRequest([new(fromRoot, true)]))).IsSuccessStatusCode);
        var departmentTeam = (await admin.GetFromJsonAsync<List<TeamDto>>("/api/teams"))!.Single(x => x.BusinessUnitId == other.Id);
        // Departman ekibinin üyeleri elle değiştirilemez; uyumsuz üyelik (eksik eşitleme) doğrudan veritabanında kurulur.
        using (var scope = factory.OpenScope(t.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.TeamMembers.Add(new TeamMember(departmentTeam.Id, a2));
            await db.SaveChangesAsync();
        }

        Assert.True((await admin.PutAsJsonAsync($"/api/teams/{departmentTeam.Id}/roles", new SetTeamRolesRequest([fromOtherTeam]))).IsSuccessStatusCode);
        var manual = await CreateTeamAsync(admin, "Proje ekibi");
        await SetMembersAsync(admin, manual, a2);
        Assert.True((await admin.PutAsJsonAsync($"/api/teams/{manual}/roles", new SetTeamRolesRequest([fromManualTeam]))).IsSuccessStatusCode);

        static void AssertMasked(UserDto user, Guid rootRole, Guid otherRole, Guid manualRole)
        {
            Assert.Null(user.InheritedRoles!.Single(r => r.Id == rootRole).SourceName);
            Assert.Null(user.InheritedRoles!.Single(r => r.Id == otherRole).SourceName);
            Assert.Equal("Proje ekibi", user.InheritedRoles!.Single(r => r.Id == manualRole).SourceName);
        }

        AssertMasked((await manager.GetFromJsonAsync<UserDto>($"/api/users/{a2}"))!, fromRoot, fromOtherTeam, fromManualTeam);
        AssertMasked(
            (await manager.GetFromJsonAsync<UserPageResponse>("/api/users?pageSize=100"))!.Items.Single(u => u.MembershipId == a2),
            fromRoot, fromOtherTeam, fromManualTeam);

        var access = (await manager.GetFromJsonAsync<UserAccessDto>($"/api/users/{a2}/access"))!;
        var rootSource = access.Roles!.Single(r => r.Id == fromRoot);
        Assert.Equal((UserRoleSourceKind.Department, null, null), (rootSource.Source, rootSource.SourceName, rootSource.ViaBusinessUnit));
        Assert.Null(access.Roles!.Single(r => r.Id == fromOtherTeam).SourceName);
        Assert.All(
            access.Permissions.SelectMany(p => p.GrantedBy).Where(r => r.Id == fromRoot),
            r => Assert.Equal((null, null), (r.SourceName, r.ViaBusinessUnit)));

        var csv = await manager.GetStringAsync("/api/users/export");
        Assert.Contains("Merkezden gelen (Başka departman)", csv);
        Assert.Contains("Başka ekipten gelen (Başka departman)", csv);
        Assert.DoesNotContain("Bayi B", csv);
        Assert.DoesNotContain($"Departman: {root.Name}", csv);

        // Kısıtlanmayan yönetici adları görür; maske önbellekte kalmaz.
        var full = (await admin.GetFromJsonAsync<UserDto>($"/api/users/{a2}"))!;
        Assert.Equal(root.Name, full.InheritedRoles!.Single(r => r.Id == fromRoot).SourceName);
        Assert.Equal("Bayi B", full.InheritedRoles!.Single(r => r.Id == fromOtherTeam).SourceName);

        // Yetkisiz kullanıcı göremez; başka tenant için kayıt yoktur.
        using var plain = await LoginAsync(await factory.CreateUserAsync(t.Tenant));
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.GetAsync($"/api/users/{a2}")).StatusCode);
        var otherTenant = await factory.CreateTenantAsync();
        var otherAdmin = await factory.CreateUserAsync(otherTenant);
        await factory.MakeAdministratorAsync(otherTenant.Id, otherAdmin);
        using var otherClient = await LoginAsync(otherAdmin);
        Assert.Equal(HttpStatusCode.NotFound, (await otherClient.GetAsync($"/api/users/{a2}/access")).StatusCode);
    }

    private sealed record Setup(
        Core.Platform.Tenant Tenant,
        ModulixUser Admin,
        ModulixUser UnitManager,
        ModulixUser TreeManager,
        ModulixUser A2,
        ModulixUser A1Sub,
        ModulixUser B1);

    // Bayi A: iki yönetici (yalnızca departman / departman ve altı) ve a2. Alt departman: a1sub. Bayi B: b1. Kök: yönetici.
    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        var unitManager = await factory.CreateUserAsync(tenant);
        var treeManager = await factory.CreateUserAsync(tenant);
        var a2 = await factory.CreateUserAsync(tenant);
        var a1Sub = await factory.CreateUserAsync(tenant);
        var b1 = await factory.CreateUserAsync(tenant);

        using var client = await LoginAsync(admin);
        var root = (await client.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!.Single(u => u.ParentId is null);
        var unitA = await CreateUnitAsync(client, root.Id, "Bayi A");
        var unitA1 = await CreateUnitAsync(client, unitA.Id, "Bayi A Alt");
        var unitB = await CreateUnitAsync(client, root.Id, "Bayi B");
        foreach (var (user, unit) in new[] { (unitManager, unitA), (treeManager, unitA), (a2, unitA), (a1Sub, unitA1), (b1, unitB) })
        {
            Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsJsonAsync(
                $"/api/users/{await factory.GetMembershipIdAsync(user.Id, tenant.Id)}/business-unit",
                new SetMembershipBusinessUnitRequest(unit.Id))).StatusCode);
        }

        string[] permissions = [ManageUsers, ManageCompanies, CompaniesRead];
        var unitRole = await CreateRoleAsync(client, "Dep yöneticisi", permissions, SharedScope.Unit);
        var treeRole = await CreateRoleAsync(client, "Ağaç yöneticisi", permissions, SharedScope.UnitAndBelow);
        await SetRolesAsync(client, unitManager, tenant, unitRole.Id);
        await SetRolesAsync(client, treeManager, tenant, treeRole.Id);
        return new Setup(tenant, admin, unitManager, treeManager, a2, a1Sub, b1);
    }

    private static async Task<RoleDto> CreateRoleAsync(HttpClient client, string name, string[] permissions, SharedScope scope)
    {
        var response = await client.PostAsJsonAsync("/api/roles", new SaveRoleRequest(name, permissions, scope, RoleAssignLevel.User));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RoleDto>())!;
    }

    private async Task SetRolesAsync(HttpClient admin, ModulixUser user, Core.Platform.Tenant tenant, Guid roleId)
    {
        var response = await admin.PutAsJsonAsync(
            $"/api/memberships/{await factory.GetMembershipIdAsync(user.Id, tenant.Id)}/roles", new SetMembershipRolesRequest([roleId]));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<BusinessUnitDto> CreateUnitAsync(HttpClient client, Guid parentId, string name)
    {
        var response = await client.PostAsJsonAsync(
            "/api/business-units", new CreateBusinessUnitRequest(parentId, name, null, BusinessUnitKindLabels.Dealer));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BusinessUnitDetailDto>())!.Unit;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
