using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Infrastructure.Identity;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Platform;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;
using SharedScope = Modulix.Shared.Access.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0030 eki: rol API'si işlem başına erişim düzeyi hücrelerini okur ve yazar (<c>operationScopes</c>). Null değiştirmez, boş liste siler;
/// hücre okuma düzeyinden geniş olamaz (400), sistem rolünde ve platform tavanını aşarken 409; yetki yükseltme koruması, tenant izolasyonu,
/// yönetici muafiyeti, önbellek ve denetim kaydı.
/// </summary>
public class RoleOperationScopeTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Company = "crm.company";
    private static readonly string[] Access = [CompaniesRead, CompaniesWrite, ContactsRead, ContactsWrite];

    [Fact]
    public async Task Cell_written_with_put_is_read_back_and_changes_record_behavior()
    {
        var setup = await SetUpAsync();
        var role = await CreateRoleAsync(setup.AdminClient, SharedScope.All);
        await AssignAsync(setup.Tenant, setup.Rep, role.Id);
        using var rep = await LoginAsync(setup.Rep);
        var other = await CreateCompanyAsync(setup.AdminClient, "Başkasının");

        // Hücre yokken başkasının kaydı güncellenir.
        Assert.Equal(HttpStatusCode.OK,
            (await rep.PutAsJsonAsync($"/api/crm/companies/{other.Id}", new SaveCompanyRequest("Güncel", Version: other.Version))).StatusCode);

        var saved = await PutCellsAsync(setup.AdminClient, role, [Cell("update", SharedScope.Own)]);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var cell = Assert.Single((await saved.Content.ReadFromJsonAsync<RoleDto>())!.OperationScopes!);
        Assert.Equal((Company, "update", SharedScope.Own), (cell.EntityKey, cell.Operation, cell.Scope));

        var listed = (await setup.AdminClient.GetFromJsonAsync<List<RoleDto>>("/api/roles"))!.Single(r => r.Id == role.Id);
        Assert.Single(listed.OperationScopes!);

        var current = (await rep.GetFromJsonAsync<CompanyDto>($"/api/crm/companies/{other.Id}"))!;
        Assert.Equal(HttpStatusCode.Forbidden,
            (await rep.PutAsJsonAsync($"/api/crm/companies/{other.Id}", new SaveCompanyRequest("Ele geçir", Version: current.Version))).StatusCode);
    }

    [Fact]
    public async Task Null_keeps_cells_and_empty_list_removes_them()
    {
        var setup = await SetUpAsync();
        var role = await CreateRoleAsync(setup.AdminClient, SharedScope.All, [Cell("update", SharedScope.Own), Cell("delete", SharedScope.Team)]);
        Assert.Equal(2, role.OperationScopes!.Count);

        var kept = await setup.AdminClient.PutAsJsonAsync($"/api/roles/{role.Id}",
            new SaveRoleRequest(role.Name + "-2", Access, null, null, null, null, null));
        Assert.Equal(HttpStatusCode.OK, kept.StatusCode);
        Assert.Equal(2, (await kept.Content.ReadFromJsonAsync<RoleDto>())!.OperationScopes!.Count);

        // Tek hücreyi güncelle, öteki silinir (fark yazılır).
        var changed = await PutCellsAsync(setup.AdminClient, role, [Cell("update", SharedScope.Team)]);
        var only = Assert.Single((await changed.Content.ReadFromJsonAsync<RoleDto>())!.OperationScopes!);
        Assert.Equal(("update", SharedScope.Team), (only.Operation, only.Scope));

        var cleared = await PutCellsAsync(setup.AdminClient, role, []);
        Assert.Empty((await cleared.Content.ReadFromJsonAsync<RoleDto>())!.OperationScopes!);
        Assert.Equal(0, await factory.ScalarAsync<int>(setup.Tenant.Id, "SELECT COUNT(*) FROM [core].[RoleScopeOperationOverrides] WHERE [RoleId] = @r", ("@r", role.Id)));
    }

    [Fact]
    public async Task Invalid_cells_are_rejected()
    {
        var setup = await SetUpAsync();
        var role = await CreateRoleAsync(setup.AdminClient, SharedScope.Own);

        // Bilinmeyen / okuma işlemi, bilinmeyen kapsam, bilinmeyen tür, alt kayıt türü, biçimsiz anahtar.
        foreach (var cells in new RoleOperationScopeDto[][]
        {
            [Cell("frobnicate", SharedScope.Own)],
            [Cell("read", SharedScope.Own)],
            [Cell("update", (SharedScope)99)],
            [new RoleOperationScopeDto("crm.nothing", "update", SharedScope.Own)],
            [new RoleOperationScopeDto("crm.company-contact", "update", SharedScope.Own)],
            [new RoleOperationScopeDto("company", "update", SharedScope.Own)],
            [Cell("update", SharedScope.Own), Cell("update", SharedScope.Own)],
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await PutCellsAsync(setup.AdminClient, role, cells)).StatusCode);
        }

        // Okuma düzeyinden geniş hücre: rol kapsamı "yalnızca kendi" iken tüm kayıtlar; ekip rolünde departman (karşılaştırılamaz).
        Assert.Equal(HttpStatusCode.BadRequest, (await PutCellsAsync(setup.AdminClient, role, [Cell("update", SharedScope.All)])).StatusCode);
        var team = await CreateRoleAsync(setup.AdminClient, SharedScope.Team);
        Assert.Equal(HttpStatusCode.BadRequest, (await PutCellsAsync(setup.AdminClient, team, [Cell("update", SharedScope.Unit)])).StatusCode);

        // Oluştururken de aynı doğrulama; hiçbir şey yazılmaz.
        var created = await setup.AdminClient.PostAsJsonAsync("/api/roles", Request(SharedScope.Own, [Cell("delete", SharedScope.All)]));
        Assert.Equal(HttpStatusCode.BadRequest, created.StatusCode);
        Assert.Equal(0, await factory.ScalarAsync<int>(setup.Tenant.Id, "SELECT COUNT(*) FROM [core].[RoleScopeOperationOverrides] WHERE [RoleId] = @r", ("@r", role.Id)));
    }

    [Fact]
    public async Task Narrowing_read_below_an_existing_cell_is_rejected_unless_the_cell_is_fixed_too()
    {
        var setup = await SetUpAsync();
        var role = await CreateRoleAsync(setup.AdminClient, SharedScope.All, [Cell("update", SharedScope.Team)]);

        // Rol kapsamı daralıyor, hücre (null = değişmez) okumayı aşar hale geliyor.
        var narrowed = await setup.AdminClient.PutAsJsonAsync($"/api/roles/{role.Id}",
            new SaveRoleRequest(role.Name, Access, SharedScope.Own, null, null, null, null));
        Assert.Equal(HttpStatusCode.BadRequest, narrowed.StatusCode);

        // Tür istisnası daraltıyor.
        var overridden = await setup.AdminClient.PutAsJsonAsync($"/api/roles/{role.Id}",
            new SaveRoleRequest(role.Name, Access, null, null, null, new Dictionary<string, SharedScope> { [Company] = SharedScope.Own }, null));
        Assert.Equal(HttpStatusCode.BadRequest, overridden.StatusCode);

        // Aynı istekte hücre de düzeltilirse geçer.
        var fixedToo = await setup.AdminClient.PutAsJsonAsync($"/api/roles/{role.Id}",
            new SaveRoleRequest(role.Name, Access, SharedScope.Own, null, null, null, [Cell("update", SharedScope.Own)]));
        Assert.Equal(HttpStatusCode.OK, fixedToo.StatusCode);
    }

    [Fact]
    public async Task System_role_cannot_hold_cells()
    {
        var setup = await SetUpAsync();
        var system = (await setup.AdminClient.GetFromJsonAsync<List<RoleDto>>("/api/roles"))!.Single(r => r.IsSystem);
        var response = await setup.AdminClient.PutAsJsonAsync($"/api/roles/{system.Id}",
            new SaveRoleRequest(system.Name, [], null, null, null, null, [Cell("update", SharedScope.Own)]));
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
    }

    [Fact]
    public async Task Cell_cannot_exceed_the_platform_limit()
    {
        var setup = await SetUpAsync();
        var role = await CreateRoleAsync(setup.AdminClient, SharedScope.All);
        using var platform = await LoginAsync(await CreatePlatformAdministratorAsync());
        Assert.Equal(HttpStatusCode.OK, (await platform.PutAsJsonAsync($"/api/platform/tenants/{setup.Tenant.Id}/scope-limits",
            new SetScopeLimitsRequest([new ScopeLimitDto(Company, SharedScope.Own)]))).StatusCode);

        // Okuma düzeyi (All) sonradan inen tavanın üstünde kalmış olsa da hücre tavanı aşamaz.
        Assert.Equal(HttpStatusCode.Conflict, (await PutCellsAsync(setup.AdminClient, role, [Cell("update", SharedScope.Team)])).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await PutCellsAsync(setup.AdminClient, role, [Cell("update", SharedScope.Own)])).StatusCode);
    }

    [Fact]
    public async Task Role_without_manage_permission_gets_forbidden()
    {
        var setup = await SetUpAsync();
        var role = await CreateRoleAsync(setup.AdminClient, SharedScope.All);
        await AssignAsync(setup.Tenant, setup.Rep, role.Id);
        using var rep = await LoginAsync(setup.Rep);

        var response = await PutCellsAsync(rep, role, [Cell("update", SharedScope.Own)]);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rep.PostAsJsonAsync("/api/roles", Request(SharedScope.Own, [Cell("update", SharedScope.Own)]))).StatusCode);
    }

    [Fact]
    public async Task Role_manager_cannot_grant_or_remove_cells_wider_than_their_own_scope()
    {
        var setup = await SetUpAsync();
        var manager = await factory.CreateUserAsync(setup.Tenant);
        await factory.CreateRoleAsync(setup.Tenant.Id, [CoreAccess.ManageRoles, .. Access], Scope.Own, manager);
        using var managerClient = await LoginAsync(manager);

        // Kendi düzeyinde (Own) hücre verebilir.
        var own = await managerClient.PostAsJsonAsync("/api/roles", Request(SharedScope.Own, [Cell("update", SharedScope.Own)]));
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);

        // Daha geniş hücre okuma düzeyi de geniş olmak zorunda; kapsam yükseltme zaten reddedilir.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await managerClient.PostAsJsonAsync("/api/roles", Request(SharedScope.Team, [Cell("update", SharedScope.Team)]))).StatusCode);

        // Yönetici geniş bir hücre koymuş; yönetici olmayan kişi onu ne değiştirebilir ne kaldırabilir.
        var wide = await CreateRoleAsync(setup.AdminClient, SharedScope.All, [Cell("update", SharedScope.Team)]);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutCellsAsync(managerClient, wide, [])).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutCellsAsync(managerClient, wide, [Cell("update", SharedScope.Own)])).StatusCode);
        Assert.Single((await setup.AdminClient.GetFromJsonAsync<List<RoleDto>>("/api/roles"))!.Single(r => r.Id == wide.Id).OperationScopes!);

        // Dar hücreyi silmek güncelleme düzeyini okuma düzeyine (Tümü) genişletir: kapsamı "kendi" olan rol yöneticisi yapamaz.
        var narrow = await CreateRoleAsync(setup.AdminClient, SharedScope.All, [Cell("update", SharedScope.Own)]);
        Assert.Equal(HttpStatusCode.Forbidden, (await PutCellsAsync(managerClient, narrow, [])).StatusCode);
        Assert.Single((await setup.AdminClient.GetFromJsonAsync<List<RoleDto>>("/api/roles"))!.Single(r => r.Id == narrow.Id).OperationScopes!);
        // Yönetici kaldırabilir.
        Assert.Equal(HttpStatusCode.OK, (await PutCellsAsync(setup.AdminClient, narrow, [])).StatusCode);

        // Aynı kural tür istisnasında: dar istisnayı silmek türü rolün genel kapsamına (Tümü) döndürür.
        var created = await setup.AdminClient.PostAsJsonAsync("/api/roles", new SaveRoleRequest(
            $"Rol {Guid.NewGuid():N}"[..20], Access, SharedScope.All, null, null, new Dictionary<string, SharedScope> { [Company] = SharedScope.Own }));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var overridden = (await created.Content.ReadFromJsonAsync<RoleDto>())!;
        Assert.Equal(HttpStatusCode.Forbidden, (await managerClient.PutAsJsonAsync($"/api/roles/{overridden.Id}",
            new SaveRoleRequest(overridden.Name, overridden.Permissions, null, null, null, new Dictionary<string, SharedScope>()))).StatusCode);
    }

    [Fact]
    public async Task Cells_cannot_be_written_to_another_tenants_role()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        var roleB = await CreateRoleAsync(b.AdminClient, SharedScope.All);

        Assert.Equal(HttpStatusCode.NotFound, (await PutCellsAsync(a.AdminClient, roleB, [Cell("update", SharedScope.Own)])).StatusCode);
        Assert.Empty((await b.AdminClient.GetFromJsonAsync<List<RoleDto>>("/api/roles"))!.Single(r => r.Id == roleB.Id).OperationScopes!);
    }

    [Fact]
    public async Task Administrator_with_a_celled_role_still_updates_everything()
    {
        var setup = await SetUpAsync();
        var role = await CreateRoleAsync(setup.AdminClient, SharedScope.All, [Cell("update", SharedScope.Own), Cell("delete", SharedScope.Own)]);
        var admin2 = await factory.CreateUserAsync(setup.Tenant);
        using (var scope = factory.OpenScope(setup.Tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(
                await factory.GetMembershipIdAsync(admin2.Id, setup.Tenant.Id), [system.Id, role.Id], CancellationToken.None));
        }

        using var client = await LoginAsync(admin2);
        var other = await CreateCompanyAsync(setup.AdminClient, "Başkasının");
        var update = await client.PutAsJsonAsync($"/api/crm/companies/{other.Id}", new SaveCompanyRequest("Güncel", Version: other.Version));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        var updated = (await update.Content.ReadFromJsonAsync<CompanyDto>())!;
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/api/crm/companies/{other.Id}?version={updated.Version}")).StatusCode);
    }

    [Fact]
    public async Task Changing_a_cell_through_the_api_applies_on_the_next_request()
    {
        var setup = await SetUpAsync();
        var role = await CreateRoleAsync(setup.AdminClient, SharedScope.All, [Cell("update", SharedScope.Own)]);
        await AssignAsync(setup.Tenant, setup.Rep, role.Id);
        using var rep = await LoginAsync(setup.Rep);
        var other = await CreateCompanyAsync(setup.AdminClient, "Başkasının");

        Assert.Equal(HttpStatusCode.Forbidden,
            (await rep.PutAsJsonAsync($"/api/crm/companies/{other.Id}", new SaveCompanyRequest("Önce", Version: other.Version))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await PutCellsAsync(setup.AdminClient, role, [])).StatusCode);
        Assert.Equal(HttpStatusCode.OK,
            (await rep.PutAsJsonAsync($"/api/crm/companies/{other.Id}", new SaveCompanyRequest("Sonra", Version: other.Version))).StatusCode);

        var updated = (await rep.GetFromJsonAsync<CompanyDto>($"/api/crm/companies/{other.Id}"))!;
        Assert.Equal(HttpStatusCode.OK, (await PutCellsAsync(setup.AdminClient, role, [Cell("update", SharedScope.Own)])).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await rep.PutAsJsonAsync($"/api/crm/companies/{other.Id}", new SaveCompanyRequest("Yine", Version: updated.Version))).StatusCode);
    }

    [Fact]
    public async Task Cells_appear_in_the_role_audit_record()
    {
        var setup = await SetUpAsync();
        var role = await CreateRoleAsync(setup.AdminClient, SharedScope.All);
        Assert.Equal(HttpStatusCode.OK, (await PutCellsAsync(setup.AdminClient, role, [Cell("delete", SharedScope.Team)])).StatusCode);

        var audit = await setup.AdminClient.GetStringAsync("/api/audit?entityKey=core.role");
        Assert.Contains("operationScopes", audit);
        Assert.Contains("crm.company / Delete", audit);
    }

    private static RoleOperationScopeDto Cell(string operation, SharedScope scope) => new(Company, operation, scope);

    private static SaveRoleRequest Request(SharedScope scope, RoleOperationScopeDto[]? cells = null) =>
        new($"Rol {Guid.NewGuid():N}"[..20], Access, scope, null, null, null, cells);

    private static async Task<RoleDto> CreateRoleAsync(HttpClient client, SharedScope scope, RoleOperationScopeDto[]? cells = null)
    {
        var response = await client.PostAsJsonAsync("/api/roles", Request(scope, cells));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<RoleDto>())!;
    }

    private static Task<HttpResponseMessage> PutCellsAsync(HttpClient client, RoleDto role, RoleOperationScopeDto[] cells) =>
        client.PutAsJsonAsync($"/api/roles/{role.Id}", new SaveRoleRequest(role.Name, role.Permissions, null, null, null, null, cells));

    private async Task AssignAsync(Core.Platform.Tenant tenant, ModulixUser user, Guid roleId)
    {
        using var scope = factory.OpenScope(tenant.Id);
        var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
        Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(user.Id, tenant.Id), [roleId], CancellationToken.None));
    }

    private async Task<(Core.Platform.Tenant Tenant, ModulixUser Rep, HttpClient AdminClient)> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var rep = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        return (tenant, rep, await LoginAsync(admin));
    }

    private static async Task<CompanyDto> CreateCompanyAsync(HttpClient client, string name)
    {
        var response = await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest(name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<CompanyDto>())!;
    }

    private async Task<ModulixUser> CreatePlatformAdministratorAsync()
    {
        var user = await factory.CreateUserAsync();
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ModulixUser>>();
        var stored = (await users.FindByIdAsync(user.Id.ToString()))!;
        stored.IsPlatformAdministrator = true;
        Assert.True((await users.UpdateAsync(stored)).Succeeded);
        return user;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
