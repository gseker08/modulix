using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Core.Teams;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Users;
using static Modulix.Core.Modules.CoreModule.Permissions;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Departmanın varsayılan ekibi (ADR-0068): departman oluşunca ekip, üyelik ve departman değişikliği ekibi izler, ad ve silme departmandan
/// gelir, elle değiştirilemez (409), atanan rol izin verir, kayıt kapsamını (Team) genişletmez, geri doldurma idempotenttir.
/// </summary>
public class DefaultTeamTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private static readonly string[] CompanyAccess = [CompaniesRead, CompaniesWrite];

    [Fact]
    public async Task Department_creation_creates_default_team_and_invited_member_joins_it()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var unit = await CreateUnitAsync(admin, s.RootId, "Satış Departmanı");

        Assert.NotNull(unit.DefaultTeamId);
        var team = (await admin.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{unit.DefaultTeamId}"))!;
        Assert.Equal("Satış Departmanı", team.Name);
        Assert.Equal(unit.Unit.Id, team.BusinessUnitId);
        Assert.True(team.IsDepartmentDefault);

        // Davetle gelen üye departman seçilince o departmanın ekibine girer.
        var invite = await admin.PostAsJsonAsync("/api/users/invitations", new InviteUserRequest($"dt{Guid.NewGuid():N}@example.com", "Davetli Kişi", null, unit.Unit.Id));
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var invited = (await invite.Content.ReadFromJsonAsync<InviteUserResponse>())!;
        team = (await admin.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{team.Id}"))!;
        Assert.Contains(team.Members, m => m.MembershipId == invited.User.MembershipId);

        // Kök departmanın ekibi üyeliği olan mevcut kullanıcıyı da içerir.
        var rootTeam = (await admin.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{s.RootTeamId}"))!;
        Assert.Contains(rootTeam.Members, m => m.MembershipId == s.MemberMembershipId);
    }

    [Fact]
    public async Task Moving_member_changes_default_team_and_rename_and_delete_follow_department()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var unit = await CreateUnitAsync(admin, s.RootId, "Eski Ad");
        var teamId = unit.DefaultTeamId!.Value;

        await MoveAsync(admin, s.MemberMembershipId, unit.Unit.Id);
        Assert.Contains((await GetTeamAsync(admin, teamId)).Members, m => m.MembershipId == s.MemberMembershipId);
        Assert.DoesNotContain((await GetTeamAsync(admin, s.RootTeamId)).Members, m => m.MembershipId == s.MemberMembershipId);

        // Departman değişince eski ekipten çıkar, yenisine girer.
        await MoveAsync(admin, s.MemberMembershipId, s.RootId);
        Assert.DoesNotContain((await GetTeamAsync(admin, teamId)).Members, m => m.MembershipId == s.MemberMembershipId);
        Assert.Contains((await GetTeamAsync(admin, s.RootTeamId)).Members, m => m.MembershipId == s.MemberMembershipId);

        // Yeniden adlandırma ekip adına yansır.
        var rename = await admin.PutAsJsonAsync($"/api/business-units/{unit.Unit.Id}", new UpdateBusinessUnitRequest("Yeni Ad", null, BusinessUnitKindLabels.Dealer));
        Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
        Assert.Equal("Yeni Ad", (await GetTeamAsync(admin, teamId)).Name);

        // Silinince ekip de gider (departman önce kapatılır).
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/business-units/{unit.Unit.Id}/active", new SetBusinessUnitActiveRequest(false))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/business-units/{unit.Unit.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/teams/{teamId}")).StatusCode);
    }

    [Fact]
    public async Task Default_team_cannot_be_edited_by_hand()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var unit = await CreateUnitAsync(admin, s.RootId, "Elle Değişmez");
        var teamId = unit.DefaultTeamId!.Value;

        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"/api/teams/{teamId}/members", new SetTeamMembersRequest([s.MemberMembershipId]))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/teams/{teamId}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"/api/teams/{teamId}", new SaveTeamRequest("Başka ad", null))).StatusCode);

        // Açıklama değişebilir; kullanıcı ekip listesi çağrıları varsayılan ekibe dokunmaz, birincil seçilemez.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/teams/{teamId}", new SaveTeamRequest("Elle Değişmez", "Açıklama"))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/users/{s.MemberMembershipId}/teams", new SetMembershipTeamsRequest([teamId]))).StatusCode);
        Assert.DoesNotContain((await GetTeamAsync(admin, teamId)).Members, m => m.MembershipId == s.MemberMembershipId);
        await MoveAsync(admin, s.MemberMembershipId, unit.Unit.Id);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsJsonAsync($"/api/users/{s.MemberMembershipId}/teams", new SetMembershipTeamsRequest([]))).StatusCode);
        Assert.Contains((await GetTeamAsync(admin, teamId)).Members, m => m.MembershipId == s.MemberMembershipId);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsJsonAsync($"/api/users/{s.MemberMembershipId}/teams/primary", new SetPrimaryTeamRequest(teamId))).StatusCode);
    }

    [Fact]
    public async Task A_team_update_without_name_is_a_validation_error_and_permission_is_checked_first()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var member = await LoginAsync(s.Member);
        var unit = await CreateUnitAsync(admin, s.RootId, "Adsız Güncelleme");
        var manual = await admin.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Elle Ekip", null));
        var manualId = (await manual.Content.ReadFromJsonAsync<TeamDetailDto>())!.Id;

        foreach (var teamId in new[] { manualId, unit.DefaultTeamId!.Value })
        {
            foreach (var body in new[] { "{}", """{"name":null}""" })
            {
                using var content = new StringContent(body, Encoding.UTF8, "application/json");
                var response = await admin.PutAsync($"/api/teams/{teamId}", content);
                Assert.True(response.StatusCode == HttpStatusCode.BadRequest, $"{teamId == manualId} {body} => {(int)response.StatusCode}");
            }
        }

        using var empty = new StringContent("{}", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.Forbidden, (await member.PutAsync($"/api/teams/{manualId}", empty)).StatusCode);
    }

    [Fact]
    public async Task Team_name_conflict_gets_department_suffix()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var manual = await admin.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Lojistik", null));
        Assert.Equal(HttpStatusCode.Created, manual.StatusCode);

        var unit = await CreateUnitAsync(admin, s.RootId, "Lojistik");
        Assert.Equal("Lojistik (Departman)", (await GetTeamAsync(admin, unit.DefaultTeamId!.Value)).Name);
    }

    [Fact]
    public async Task Role_assigned_to_default_team_grants_permission_and_blocks_department_delete()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var member = await LoginAsync(s.Member);
        var unit = await CreateUnitAsync(admin, s.RootId, "Rollü Departman");
        var teamId = unit.DefaultTeamId!.Value;
        var role = await CreateRoleAsync(admin, "Departman okuyucu", [CompaniesRead], RoleAssignLevel.Team);

        await MoveAsync(admin, s.MemberMembershipId, unit.Unit.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await member.GetAsync("/api/crm/companies")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/teams/{teamId}/roles", new SetTeamRolesRequest([role.Id]))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/crm/companies")).StatusCode);

        // Rol atanmış varsayılan ekipli departman silinemez (üye de taşınmış olsa).
        await MoveAsync(admin, s.MemberMembershipId, s.RootId);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/business-units/{unit.Unit.Id}")).StatusCode);

        // Kapalı departmanın ekibine yeni rol eklenemez; kaldırmak mümkündür.
        var other = await CreateRoleAsync(admin, "Diğer ekip rolü", [CompaniesRead], RoleAssignLevel.Team);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/business-units/{unit.Unit.Id}/active", new SetBusinessUnitActiveRequest(false))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsJsonAsync($"/api/teams/{teamId}/roles", new SetTeamRolesRequest([role.Id, other.Id]))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/teams/{teamId}/roles", new SetTeamRolesRequest([]))).StatusCode);
    }

    [Fact]
    public async Task Default_team_does_not_widen_team_record_scope()
    {
        var s = await SetUpAsync();
        var lead = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, CompanyAccess, Scope.Team, lead);
        await factory.CreateRoleAsync(s.Tenant.Id, CompanyAccess, Scope.Own, s.Member);
        using var leadClient = await LoginAsync(lead);
        using var memberClient = await LoginAsync(s.Member);
        var created = await memberClient.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest("Departman arkadaşı firması"));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        // İkisi de kök departmanın varsayılan ekibinde ama elle ekip yok: Team kapsamı kaydı göstermez.
        Assert.Equal(0, (await leadClient.GetFromJsonAsync<CrmPage<CompanyDto>>("/api/crm/companies"))!.TotalCount);

        // Elle kurulan ortak ekip kapsamı genişletir (kontrol).
        using var admin = await LoginAsync(s.Admin);
        var team = (await (await admin.PostAsJsonAsync("/api/teams", new SaveTeamRequest("Elle ekip", null))).Content.ReadFromJsonAsync<TeamDetailDto>())!;
        var ids = new[] { await factory.GetMembershipIdAsync(lead.Id, s.Tenant.Id), s.MemberMembershipId };
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/teams/{team.Id}/members", new SetTeamMembersRequest(ids))).StatusCode);
        Assert.Equal(1, (await leadClient.GetFromJsonAsync<CrmPage<CompanyDto>>("/api/crm/companies"))!.TotalCount);
    }

    [Fact]
    public async Task Backfill_completes_missing_teams_and_memberships_and_is_idempotent()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var unit = await CreateUnitAsync(admin, s.RootId, "Eksiltilecek");
        await MoveAsync(admin, s.MemberMembershipId, unit.Unit.Id);

        // Eski sürümden kalmış duruma getir: bir ekibi ve kök ekibin bir üyeliğini veritabanından sil.
        using (var scope = factory.OpenScope(s.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.TeamMembers.Where(tm => tm.TeamId == s.RootTeamId && tm.MembershipId == s.AdminMembershipId).ExecuteDeleteAsync();
            await db.TeamMembers.Where(tm => tm.TeamId == unit.DefaultTeamId).ExecuteDeleteAsync();
            await db.Teams.Where(t => t.Id == unit.DefaultTeamId).ExecuteDeleteAsync();
        }

        int first;
        int second;
        using (var scope = factory.OpenScope(s.Tenant.Id))
        {
            var sync = scope.ServiceProvider.GetRequiredService<IDefaultTeamSync>();
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            first = await sync.BackfillAsync(CancellationToken.None);
            await db.SaveChangesAsync();
        }

        using (var scope = factory.OpenScope(s.Tenant.Id))
        {
            var sync = scope.ServiceProvider.GetRequiredService<IDefaultTeamSync>();
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            second = await sync.BackfillAsync(CancellationToken.None);
            await db.SaveChangesAsync();
        }

        Assert.Equal(3, first);
        Assert.Equal(0, second);
        var restored = (await admin.GetFromJsonAsync<BusinessUnitDetailDto>($"/api/business-units/{unit.Unit.Id}"))!;
        Assert.NotNull(restored.DefaultTeamId);
        Assert.Contains((await GetTeamAsync(admin, restored.DefaultTeamId!.Value)).Members, m => m.MembershipId == s.MemberMembershipId);
        Assert.Contains((await GetTeamAsync(admin, s.RootTeamId)).Members, m => m.MembershipId == s.AdminMembershipId);
    }

    [Fact]
    public async Task Default_teams_are_isolated_per_tenant_and_require_permission()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var memberA = await LoginAsync(a.Member);

        // B'nin varsayılan ekibi A için yoktur; ekipler listesi yalnız kendi tenant'ının ekiplerini içerir.
        Assert.Equal(HttpStatusCode.NotFound, (await adminA.GetAsync($"/api/teams/{b.RootTeamId}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminA.GetAsync($"/api/business-units/{b.RootId}")).StatusCode);
        Assert.DoesNotContain((await adminA.GetFromJsonAsync<List<TeamDto>>("/api/teams"))!, t => t.Id == b.RootTeamId);

        // Yetkisiz kullanıcı ekipleri göremez ve varsayılan ekibi değiştiremez.
        Assert.Equal(HttpStatusCode.Forbidden, (await memberA.GetAsync("/api/teams")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await memberA.PutAsJsonAsync($"/api/teams/{a.RootTeamId}/members", new SetTeamMembersRequest([]))).StatusCode);
    }

    [Fact]
    public async Task Non_administrator_cannot_move_or_invite_into_a_department_whose_team_grants_permissions_they_lack()
    {
        var s = await SetUpAsync();
        var actorUser = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [CoreAccess.ManageUsers], actorUser);
        using var admin = await LoginAsync(s.Admin);
        using var actor = await LoginAsync(actorUser);

        var strong = await CreateUnitAsync(admin, s.RootId, "Güçlü departman");
        var plain = await CreateUnitAsync(admin, s.RootId, "Rolsüz departman");
        var wide = await CreateRoleAsync(admin, "Geniş departman ekibi rolü", CompanyAccess, RoleAssignLevel.Team);
        Assert.Equal(HttpStatusCode.OK,
            (await admin.PutAsJsonAsync($"/api/teams/{strong.DefaultTeamId}/roles", new SetTeamRolesRequest([wide.Id]))).StatusCode);

        // Taşıma ve davet, departman ekibinin rollerini verir: atayanda olmayan izin bu yoldan da verilemez.
        var moved = await actor.PutAsJsonAsync($"/api/users/{s.MemberMembershipId}/business-unit", new SetMembershipBusinessUnitRequest(strong.Unit.Id));
        Assert.True(moved.StatusCode == HttpStatusCode.Forbidden, await moved.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await actor.PostAsJsonAsync("/api/users/invitations",
                new InviteUserRequest($"davet-{Guid.NewGuid():N}@test.modulix", "Davetli", [], strong.Unit.Id))).StatusCode);

        // Rolsüz departmana taşıma ve davet serbesttir.
        var allowed = await actor.PutAsJsonAsync(
            $"/api/users/{s.MemberMembershipId}/business-unit", new SetMembershipBusinessUnitRequest(plain.Unit.Id, "Yeniden görevlendirme", MoveRecordsWithUser: true));
        Assert.True(allowed.IsSuccessStatusCode, await allowed.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Created,
            (await actor.PostAsJsonAsync("/api/users/invitations",
                new InviteUserRequest($"davet-{Guid.NewGuid():N}@test.modulix", "Davetli", [], plain.Unit.Id))).StatusCode);

        // Yönetici taşıdıktan sonra üyeyi o departmandan çıkarmak da (rolü geri almak) aynı kurala bağlıdır.
        await MoveAsync(admin, s.MemberMembershipId, strong.Unit.Id);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await actor.PutAsJsonAsync($"/api/users/{s.MemberMembershipId}/business-unit", new SetMembershipBusinessUnitRequest(plain.Unit.Id))).StatusCode);
    }

    [Fact]
    public async Task Non_administrator_cannot_move_or_invite_into_a_department_whose_roles_grant_permissions_they_lack()
    {
        var s = await SetUpAsync();
        var actorUser = await factory.CreateUserAsync(s.Tenant);
        await factory.CreateRoleAsync(s.Tenant.Id, [CoreAccess.ManageUsers], actorUser);
        using var admin = await LoginAsync(s.Admin);
        using var actor = await LoginAsync(actorUser);

        // Üst departmana "alt departmanlara da uygula" ile atanan rol iki alt departmana da gelir; biri ayrıca kendi rolünü taşır.
        var parent = await CreateUnitAsync(admin, s.RootId, "Bölge");
        var strong = await CreateUnitAsync(admin, parent.Unit.Id, "Güçlü şube");
        var sibling = await CreateUnitAsync(admin, parent.Unit.Id, "Kardeş şube");
        var inherited = await CreateRoleAsync(admin, "Bölge rolü", CompanyAccess, RoleAssignLevel.Unit);
        var own = await CreateRoleAsync(admin, "Şube rolü", [CompaniesRead], RoleAssignLevel.Unit);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync(
            $"/api/business-units/{parent.Unit.Id}/roles", new SetBusinessUnitRolesRequest([new BusinessUnitRoleItem(inherited.Id, true)]))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync(
            $"/api/business-units/{strong.Unit.Id}/roles", new SetBusinessUnitRolesRequest([new BusinessUnitRoleItem(own.Id, false)]))).StatusCode);

        // Departman rolleri (devralınan dahil) taşıma ve davetle verilir: atayanda olmayan izin bu yoldan verilemez.
        var moved = await actor.PutAsJsonAsync(
            $"/api/users/{s.MemberMembershipId}/business-unit", new SetMembershipBusinessUnitRequest(sibling.Unit.Id, "Görev değişikliği", MoveRecordsWithUser: true));
        Assert.True(moved.StatusCode == HttpStatusCode.Forbidden, await moved.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await actor.PostAsJsonAsync("/api/users/invitations",
                new InviteUserRequest($"davet-{Guid.NewGuid():N}@test.modulix", "Davetli", [], strong.Unit.Id))).StatusCode);

        // Yönetici üyeyi kardeş şubeye aldıktan sonra: güçlü şubeye taşımak yeni bir rol (Şube rolü) verir, yine reddedilir.
        await MoveAsync(admin, s.MemberMembershipId, sibling.Unit.Id);
        var toStrong = await actor.PutAsJsonAsync(
            $"/api/users/{s.MemberMembershipId}/business-unit", new SetMembershipBusinessUnitRequest(strong.Unit.Id, "Görev değişikliği", MoveRecordsWithUser: true));
        Assert.True(toStrong.StatusCode == HttpStatusCode.Forbidden, await toStrong.Content.ReadAsStringAsync());

        // Aynı rolleri taşıyan iki departman arasında taşıma rol değiştirmez; denetime takılmaz.
        var twin = await CreateUnitAsync(admin, parent.Unit.Id, "İkiz şube");
        var same = await actor.PutAsJsonAsync(
            $"/api/users/{s.MemberMembershipId}/business-unit", new SetMembershipBusinessUnitRequest(twin.Unit.Id, "Görev değişikliği", MoveRecordsWithUser: true));
        Assert.True(same.IsSuccessStatusCode, await same.Content.ReadAsStringAsync());
    }

    private static async Task<TeamDetailDto> GetTeamAsync(HttpClient client, Guid teamId) =>
        (await client.GetFromJsonAsync<TeamDetailDto>($"/api/teams/{teamId}"))!;

    private static async Task<BusinessUnitDetailDto> CreateUnitAsync(HttpClient client, Guid parentId, string name)
    {
        var response = await client.PostAsJsonAsync("/api/business-units", new CreateBusinessUnitRequest(parentId, name, null, BusinessUnitKindLabels.Dealer));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BusinessUnitDetailDto>())!;
    }

    private static async Task MoveAsync(HttpClient client, Guid membershipId, Guid unitId)
    {
        var response = await client.PutAsJsonAsync($"/api/users/{membershipId}/business-unit", new SetMembershipBusinessUnitRequest(unitId));
        Assert.True(response.StatusCode == HttpStatusCode.NoContent || response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task<RoleDto> CreateRoleAsync(HttpClient client, string name, string[] permissions, RoleAssignLevel level)
    {
        var response = await client.PostAsJsonAsync("/api/roles", new SaveRoleRequest(name, permissions, RecordScope.All, level));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RoleDto>())!;
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var member = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);

        using var scope = factory.OpenScope(tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var root = await db.BusinessUnits.AsNoTracking().SingleAsync(u => u.ParentId == null);
        var rootTeam = await db.Teams.AsNoTracking().SingleAsync(t => t.BusinessUnitId == root.Id);
        return new Setup(
            tenant, admin, member, await factory.GetMembershipIdAsync(admin.Id, tenant.Id), await factory.GetMembershipIdAsync(member.Id, tenant.Id),
            root.Id, rootTeam.Id);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private sealed record Setup(
        Core.Platform.Tenant Tenant, ModulixUser Admin, ModulixUser Member, Guid AdminMembershipId, Guid MemberMembershipId, Guid RootId, Guid RootTeamId);
}
