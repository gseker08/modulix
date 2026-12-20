using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Platform;
using Modulix.Shared.Settings;
using Modulix.Shared.Users;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;
using SharedScope = Modulix.Shared.Access.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Yönetici hiyerarşisi okuma kapsamı (ADR-0070): derinlik 1/2 (liste + tekil okuma), kapalıyken eski sonuç, yazma/silme genişlemez
/// (rol yazma=Tümü + okuma=Kendi dahil), platform tavanı Own hiyerarşiyi keser, paylaşımla birleşim, tenant izolasyonu, yetki,
/// Erişimi denetle nedeni "hierarchy" ve destek üyeliğinin ast sayılmaması.
/// </summary>
public class ManagerHierarchyTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private static readonly string[] Access = [CompaniesRead, CompaniesWrite, CompaniesShare];

    [Fact]
    public async Task Manager_sees_reports_down_to_the_configured_depth_in_list_and_single_read()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "manager", 1);
        using var manager = await LoginAsync(env.Manager);

        // Derinlik 1: yalnızca doğrudan ast (ve kendisi).
        var names = await ListNamesAsync(manager);
        Assert.Contains("M", names);
        Assert.Contains("R1", names);
        Assert.DoesNotContain("R2", names);
        Assert.DoesNotContain("R3", names);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/crm/companies/{env.Companies["R1"].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/crm/companies/{env.Companies["R2"].Id}")).StatusCode);

        // Derinlik 2: bir seviye daha; ama R3 ve yönetici zincirinin üstü hâlâ görünmez.
        await SetModeAsync(env, "manager", 2);
        names = await ListNamesAsync(manager);
        Assert.Contains("R2", names);
        Assert.DoesNotContain("R3", names);
        Assert.DoesNotContain("O", names);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/crm/companies/{env.Companies["R2"].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/crm/companies/{env.Companies["R3"].Id}")).StatusCode);

        // Hiyerarşi tek yönlüdür: ast yöneticisinin kaydını görmez.
        using var report = await LoginAsync(env.Report1);
        Assert.DoesNotContain("M", await ListNamesAsync(report));
    }

    [Fact]
    public async Task Mode_off_keeps_todays_result()
    {
        var env = await SetUpAsync();
        using var manager = await LoginAsync(env.Manager);

        Assert.Equal(["M"], await ListNamesAsync(manager));
        await SetModeAsync(env, "manager", 3);
        Assert.Contains("R3", await ListNamesAsync(manager));
        await SetModeAsync(env, "off", 3);
        Assert.Equal(["M"], await ListNamesAsync(manager));
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/crm/companies/{env.Companies["R1"].Id}")).StatusCode);
    }

    [Fact]
    public async Task Hierarchy_never_widens_update_delete_or_assign()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "manager", 2);
        using var manager = await LoginAsync(env.Manager);
        var report = env.Companies["R1"];

        // Okuma görünür ama yazma kümesi hiyerarşiyi içermez (rol hücresi okumadan geniş olamayacağı için "yazma=Tümü + okuma=Ekip"
        // rolü kurulamaz; kesişim temel okumayla yapıldığından yine de sızıntı yoktur).
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync($"/api/crm/companies/{report.Id}")).StatusCode);
        var reassign = await manager.PutAsJsonAsync($"/api/crm/companies/{env.Companies["M"].Id}",
            new SaveCompanyRequest("Atama", OwnerId: env.Report1.Id, Version: env.Companies["M"].Version));
        Assert.False(reassign.IsSuccessStatusCode, reassign.StatusCode.ToString());
        var put = await manager.PutAsJsonAsync($"/api/crm/companies/{report.Id}", new SaveCompanyRequest("Ele geçir", Version: report.Version));
        Assert.False(put.IsSuccessStatusCode, put.StatusCode.ToString());
        Assert.False((await manager.DeleteAsync($"/api/crm/companies/{report.Id}?version={report.Version}")).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Platform_ceiling_own_removes_the_hierarchy_and_a_wider_ceiling_keeps_it()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "manager", 2);
        using var platform = await LoginAsync(await CreatePlatformAdministratorAsync());
        using var manager = await LoginAsync(env.Manager);

        Assert.Equal(HttpStatusCode.OK, (await platform.PutAsJsonAsync($"/api/platform/tenants/{env.Tenant.Id}/scope-limits",
            new SetScopeLimitsRequest([new ScopeLimitDto(CrmEntityKeys.Company, SharedScope.Own)], "Tavan Own"))).StatusCode);
        Assert.Equal(["M"], await ListNamesAsync(manager));

        Assert.Equal(HttpStatusCode.OK, (await platform.PutAsJsonAsync($"/api/platform/tenants/{env.Tenant.Id}/scope-limits",
            new SetScopeLimitsRequest([new ScopeLimitDto(CrmEntityKeys.Company, SharedScope.Team)], "Tavan Ekip"))).StatusCode);
        Assert.Contains("R1", await ListNamesAsync(manager));
    }

    [Fact]
    public async Task Hierarchy_unions_with_shares()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "manager", 1);
        using var outsider = await LoginAsync(env.Outsider);
        var shared = env.Companies["O"];
        var put = await outsider.PutAsJsonAsync($"/api/crm/companies/{shared.Id}/shares",
            new SaveRecordShareRequest(RecordShareTargetKindDto.User, env.Manager.Id, RecordShareRightsDto.Read));
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        using var manager = await LoginAsync(env.Manager);
        var names = await ListNamesAsync(manager);
        Assert.Contains("O", names);
        Assert.Contains("R1", names);
        Assert.Contains("M", names);
    }

    [Fact]
    public async Task Other_tenants_assignments_do_not_affect_this_tenant_and_ids_of_another_tenant_are_rejected()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "manager", 3);
        var other = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(other.Id, "crm", enabled: true);
        var foreignAdmin = await factory.CreateUserAsync(other);
        var foreignManager = await factory.CreateUserAsync(other);
        var foreignReport = await factory.CreateUserAsync(other);
        await factory.CreateRoleAsync(other.Id, [CoreModule.Permissions.ManageUsers, CoreModule.Permissions.ManageSettings], Scope.All, foreignAdmin);
        await factory.CreateRoleAsync(other.Id, Access, Scope.Own, foreignManager, foreignReport);
        using var foreignAdminClient = await LoginAsync(foreignAdmin);
        await SetSettingAsync(foreignAdminClient, CoreModule.SettingKeys.HierarchyMode, "manager");
        Guid fm = await factory.GetMembershipIdAsync(foreignManager.Id, other.Id);
        Guid fr = await factory.GetMembershipIdAsync(foreignReport.Id, other.Id);
        Assert.Equal(HttpStatusCode.NoContent,
            (await foreignAdminClient.PutAsJsonAsync($"/api/users/{fr}/manager", new SetManagerRequest(fm))).StatusCode);
        using var foreignReportClient = await LoginAsync(foreignReport);
        var foreignCompany = await CreateCompanyAsync(foreignReportClient, "Yabancı ast");

        // B tenant'ının yönetici satırı A'nın kapsamını etkilemez: A'nın yöneticisi B'nin kaydını göremez.
        using var manager = await LoginAsync(env.Manager);
        Assert.DoesNotContain("Yabancı ast", await ListNamesAsync(manager));
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/crm/companies/{foreignCompany.Id}")).StatusCode);

        // A tenant'ının yöneticisi B'nin üyeliğini yönetici olarak atayamaz (bulunamadı / doğrulama).
        using var admin = await LoginAsync(env.Admin);
        var cross = await admin.PutAsJsonAsync($"/api/users/{env.MembershipIds["R1"]}/manager", new SetManagerRequest(fm));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, cross.StatusCode);

        // B'nin yöneticisi de B'de ast kaydını görür (kendi tenant'ında çalışır).
        using var foreignManagerClient = await LoginAsync(foreignManager);
        Assert.Contains("Yabancı ast", await ListNamesAsync(foreignManagerClient));
    }

    [Fact]
    public async Task Without_company_read_permission_hierarchy_gives_no_visibility()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "manager", 3);
        var noRead = await factory.CreateUserAsync(env.Tenant);
        await factory.CreateRoleAsync(env.Tenant.Id, [ContactsRead], Scope.Own, noRead);
        Guid noReadMembership = await factory.GetMembershipIdAsync(noRead.Id, env.Tenant.Id);
        using var admin = await LoginAsync(env.Admin);
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsJsonAsync($"/api/users/{env.MembershipIds["R1"]}/manager", new SetManagerRequest(noReadMembership))).StatusCode);

        using var client = await LoginAsync(noRead);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/crm/companies")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/crm/companies/{env.Companies["R1"].Id}")).StatusCode);
    }

    [Fact]
    public async Task Access_check_explains_hierarchy_for_read_only()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "manager", 1);
        using var admin = await LoginAsync(env.Admin);
        var report = env.Companies["R1"];

        var dto = (await admin.GetFromJsonAsync<RecordAccessCheckDto>($"/api/crm/companies/{report.Id}/access-check?userId={env.Manager.Id}"))!;
        var read = dto.Rights.Single(r => r.Right == RecordShareRightsDto.Read);
        Assert.True(read.Allowed);
        Assert.Equal(RecordAccessReasonDto.Hierarchy, read.Reason);
        var update = dto.Rights.Single(r => r.Right == RecordShareRightsDto.Update);
        Assert.False(update.Allowed);

        // Kendi kaydı hâlâ "sahip kapsamı".
        var own = (await admin.GetFromJsonAsync<RecordAccessCheckDto>($"/api/crm/companies/{env.Companies["M"].Id}/access-check?userId={env.Manager.Id}"))!;
        Assert.Equal(RecordAccessReasonDto.OwnerScope, own.Rights.Single(r => r.Right == RecordShareRightsDto.Read).Reason);

        // Mod kapalıyken neden yok.
        await SetModeAsync(env, "off", 1);
        var off = (await admin.GetFromJsonAsync<RecordAccessCheckDto>($"/api/crm/companies/{report.Id}/access-check?userId={env.Manager.Id}"))!;
        Assert.False(off.Rights.Single(r => r.Right == RecordShareRightsDto.Read).Allowed);
    }

    [Fact]
    public async Task Support_membership_is_not_counted_as_a_report_but_disabled_one_still_is()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "manager", 1);
        using var manager = await LoginAsync(env.Manager);
        Assert.Contains("R1", await ListNamesAsync(manager));

        await SetMembershipStatusAsync(env.MembershipIds["R1"], MembershipStatus.Support);
        Assert.DoesNotContain("R1", await ListNamesAsync(manager));

        await SetMembershipStatusAsync(env.MembershipIds["R1"], MembershipStatus.Disabled);
        Assert.Contains("R1", await ListNamesAsync(manager));
    }

    private sealed record Env(
        Tenant Tenant, ModulixUser Admin, ModulixUser Manager, ModulixUser Report1, ModulixUser Outsider,
        Dictionary<string, Guid> MembershipIds, Dictionary<string, CompanyDto> Companies);

    // Zincir: M <- R1 <- R2 <- R3; O hiyerarşi dışı. Her kişi kendi adında bir firma açar (kapsam Own).
    private async Task<Env> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var users = new Dictionary<string, ModulixUser>();
        foreach (string key in new[] { "M", "R1", "R2", "R3", "O" })
        {
            users[key] = await factory.CreateUserAsync(tenant);
            await factory.CreateRoleAsync(tenant.Id, Access, Scope.Own, users[key]);
        }

        await factory.CreateRoleAsync(
            tenant.Id, [CoreModule.Permissions.ManageUsers, CoreModule.Permissions.ManageSettings, CoreModule.Permissions.CheckAccess, CompaniesRead],
            Scope.All, admin);

        var membershipIds = new Dictionary<string, Guid>();
        foreach (var (key, user) in users)
        {
            membershipIds[key] = await factory.GetMembershipIdAsync(user.Id, tenant.Id);
        }

        using var adminClient = await LoginAsync(admin);
        foreach (var (child, parent) in new[] { ("R1", "M"), ("R2", "R1"), ("R3", "R2") })
        {
            var response = await adminClient.PutAsJsonAsync($"/api/users/{membershipIds[child]}/manager", new SetManagerRequest(membershipIds[parent]));
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        var companies = new Dictionary<string, CompanyDto>();
        foreach (var (key, user) in users)
        {
            using var client = await LoginAsync(user);
            companies[key] = await CreateCompanyAsync(client, key);
        }

        return new Env(tenant, admin, users["M"], users["R1"], users["O"], membershipIds, companies);
    }

    private async Task SetModeAsync(Env env, string mode, int depth)
    {
        using var admin = await LoginAsync(env.Admin);
        await SetSettingAsync(admin, CoreModule.SettingKeys.HierarchyMode, mode);
        await SetSettingAsync(admin, CoreModule.SettingKeys.HierarchyDepth, depth.ToString());
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task SetMembershipStatusAsync(Guid membershipId, MembershipStatus status)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.Memberships.Where(m => m.Id == membershipId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, status)));
    }

    private static async Task<List<string>> ListNamesAsync(HttpClient client)
    {
        var page = await client.GetFromJsonAsync<CrmPage<CompanyDto>>("/api/crm/companies?pageSize=200");
        return [.. page!.Items.Select(c => c.Name).Order()];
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
