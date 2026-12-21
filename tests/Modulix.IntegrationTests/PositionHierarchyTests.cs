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
/// Pozisyon hiyerarşisi okuma kapsamı (ADR-0071): derinlik 1/2, akran ve üst pozisyon görünmezliği, boş ve kapalı pozisyon köprüsü,
/// pozisyonsuz üye, yazma genişlemez, mod ayrımı (off/manager/position), platform tavanı, Erişimi denetle nedeni, destek üyeliği,
/// doğrulama, tenant izolasyonu (API + ham RLS) ve yetki.
/// </summary>
public class PositionHierarchyTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private static readonly string[] Access = [CompaniesRead, CompaniesWrite, CompaniesShare];

    [Fact]
    public async Task Upper_position_sees_lower_positions_down_to_the_depth_in_list_and_single_read()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "position", 1);
        using var top = await LoginAsync(env.Users["T"]);

        var names = await ListNamesAsync(top);
        Assert.Contains("T", names);
        Assert.Contains("M", names);
        Assert.DoesNotContain("L", names);
        Assert.DoesNotContain("D", names);
        Assert.Equal(HttpStatusCode.OK, (await top.GetAsync($"/api/crm/companies/{env.Companies["M"].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await top.GetAsync($"/api/crm/companies/{env.Companies["L"].Id}")).StatusCode);

        await SetModeAsync(env, "position", 2);
        names = await ListNamesAsync(top);
        Assert.Contains("L", names);
        Assert.DoesNotContain("D", names);
        Assert.Equal(HttpStatusCode.OK, (await top.GetAsync($"/api/crm/companies/{env.Companies["L"].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await top.GetAsync($"/api/crm/companies/{env.Companies["D"].Id}")).StatusCode);
    }

    [Fact]
    public async Task Peers_and_upper_positions_stay_invisible_and_positionless_member_sees_only_the_base_scope()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "position", 3);

        using var mid = await LoginAsync(env.Users["M"]);
        var names = await ListNamesAsync(mid);
        Assert.DoesNotContain("T", names);
        Assert.DoesNotContain("P", names);
        Assert.Contains("L", names);
        Assert.Contains("D", names);
        Assert.Equal(HttpStatusCode.NotFound, (await mid.GetAsync($"/api/crm/companies/{env.Companies["P"].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await mid.GetAsync($"/api/crm/companies/{env.Companies["T"].Id}")).StatusCode);

        using var none = await LoginAsync(env.Users["N"]);
        Assert.Equal(["N"], await ListNamesAsync(none));
    }

    [Fact]
    public async Task Empty_intermediate_position_counts_toward_the_depth()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "position", 1);
        using var admin = await LoginAsync(env.Admin);

        // M ve P (Mid pozisyonunun üyeleri) pozisyondan çıkarılır: Mid boş kalır ama ağaçta durur.
        await SetPositionAsync(admin, env.MembershipIds["M"], null, HttpStatusCode.NoContent);
        await SetPositionAsync(admin, env.MembershipIds["P"], null, HttpStatusCode.NoContent);

        using var top = await LoginAsync(env.Users["T"]);
        Assert.DoesNotContain("L", await ListNamesAsync(top));
        await SetModeAsync(env, "position", 2);
        Assert.Contains("L", await ListNamesAsync(top));
    }

    [Fact]
    public async Task Closed_position_remains_a_bridge_in_the_tree()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "position", 2);
        using var admin = await LoginAsync(env.Admin);
        var mid = env.Positions["Mid"];
        var close = await admin.PutAsJsonAsync($"/api/positions/{mid.Id}", new SavePositionRequest(mid.Name, mid.ParentPositionId, false, mid.Version));
        Assert.Equal(HttpStatusCode.OK, close.StatusCode);

        using var top = await LoginAsync(env.Users["T"]);
        var names = await ListNamesAsync(top);
        Assert.Contains("M", names);
        Assert.Contains("L", names);
    }

    [Fact]
    public async Task Position_hierarchy_never_widens_update_or_delete()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "position", 2);
        using var top = await LoginAsync(env.Users["T"]);
        var report = env.Companies["M"];

        // Okuma görünür; yazma ve silme temel okumayla kesiştiği için genişlemez.
        Assert.Equal(HttpStatusCode.OK, (await top.GetAsync($"/api/crm/companies/{report.Id}")).StatusCode);
        var put = await top.PutAsJsonAsync($"/api/crm/companies/{report.Id}", new SaveCompanyRequest("Ele geçir", Version: report.Version));
        Assert.Equal(HttpStatusCode.Forbidden, put.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await top.DeleteAsync($"/api/crm/companies/{report.Id}?version={report.Version}")).StatusCode);
        var reassign = await top.PutAsJsonAsync($"/api/crm/companies/{env.Companies["T"].Id}",
            new SaveCompanyRequest("Atama", OwnerId: env.Users["M"].Id, Version: env.Companies["T"].Version));
        Assert.False(reassign.IsSuccessStatusCode, reassign.StatusCode.ToString());
    }

    [Fact]
    public async Task Write_scope_all_with_read_scope_own_does_not_let_the_upper_position_write()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "position", 2);

        // Üst pozisyondaki üyeye yazma hücreleri Tümü verilmeye çalışılır; hücre okumadan geniş olamayacağı için kesişim okuma kapsamıdır.
        await factory.CreateRoleAsync(env.Tenant.Id, Access, Scope.Own, env.Users["T"]);
        using var top = await LoginAsync(env.Users["T"]);
        var report = env.Companies["L"];
        Assert.Equal(HttpStatusCode.OK, (await top.GetAsync($"/api/crm/companies/{report.Id}")).StatusCode);
        Assert.False((await top.PutAsJsonAsync($"/api/crm/companies/{report.Id}", new SaveCompanyRequest("X", Version: report.Version))).IsSuccessStatusCode);
        Assert.False((await top.DeleteAsync($"/api/crm/companies/{report.Id}?version={report.Version}")).IsSuccessStatusCode);
    }

    [Fact]
    public async Task Mode_off_and_manager_ignore_positions_and_position_mode_ignores_managers()
    {
        var env = await SetUpAsync();
        using var admin = await LoginAsync(env.Admin);
        using var top = await LoginAsync(env.Users["T"]);

        await SetModeAsync(env, "off", 3);
        Assert.Equal(["T"], await ListNamesAsync(top));

        // Yönetici modunda pozisyon ilişkisi etkisizdir; yönetici ilişkisi çalışır.
        Assert.Equal(HttpStatusCode.NoContent,
            (await admin.PutAsJsonAsync($"/api/users/{env.MembershipIds["N"]}/manager", new SetManagerRequest(env.MembershipIds["T"]))).StatusCode);
        await SetModeAsync(env, "manager", 3);
        var names = await ListNamesAsync(top);
        Assert.Contains("N", names);
        Assert.DoesNotContain("M", names);
        Assert.DoesNotContain("L", names);

        // Pozisyon modunda yönetici ilişkisi etkisizdir.
        await SetModeAsync(env, "position", 3);
        names = await ListNamesAsync(top);
        Assert.DoesNotContain("N", names);
        Assert.Contains("M", names);
        Assert.Contains("D", names);
    }

    [Fact]
    public async Task Platform_ceiling_own_removes_the_position_hierarchy()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "position", 2);
        using var platform = await LoginAsync(await CreatePlatformAdministratorAsync());
        using var top = await LoginAsync(env.Users["T"]);

        Assert.Equal(HttpStatusCode.OK, (await platform.PutAsJsonAsync($"/api/platform/tenants/{env.Tenant.Id}/scope-limits",
            new SetScopeLimitsRequest([new ScopeLimitDto(CrmEntityKeys.Company, SharedScope.Own)], "Tavan Own"))).StatusCode);
        Assert.Equal(["T"], await ListNamesAsync(top));

        Assert.Equal(HttpStatusCode.OK, (await platform.PutAsJsonAsync($"/api/platform/tenants/{env.Tenant.Id}/scope-limits",
            new SetScopeLimitsRequest([new ScopeLimitDto(CrmEntityKeys.Company, SharedScope.Team)], "Tavan Ekip"))).StatusCode);
        Assert.Contains("M", await ListNamesAsync(top));
    }

    [Fact]
    public async Task Access_check_explains_position_hierarchy_for_read_only()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "position", 1);
        using var admin = await LoginAsync(env.Admin);
        var report = env.Companies["M"];

        var dto = (await admin.GetFromJsonAsync<RecordAccessCheckDto>($"/api/crm/companies/{report.Id}/access-check?userId={env.Users["T"].Id}"))!;
        var read = dto.Rights.Single(r => r.Right == (int)RecordShareRightsDto.Read);
        Assert.True(read.Allowed);
        Assert.Equal(RecordAccessReasonDto.PositionHierarchy, read.Reason);
        foreach (var right in dto.Rights.Where(r => r.Right != (int)RecordShareRightsDto.Read))
        {
            Assert.False(right.Allowed, $"Hak {right.Right} izinli olmamalı");
        }

        var own = (await admin.GetFromJsonAsync<RecordAccessCheckDto>($"/api/crm/companies/{env.Companies["T"].Id}/access-check?userId={env.Users["T"].Id}"))!;
        Assert.Equal(RecordAccessReasonDto.OwnerScope, own.Rights.Single(r => r.Right == (int)RecordShareRightsDto.Read).Reason);

        await SetModeAsync(env, "off", 1);
        var off = (await admin.GetFromJsonAsync<RecordAccessCheckDto>($"/api/crm/companies/{report.Id}/access-check?userId={env.Users["T"].Id}"))!;
        Assert.False(off.Rights.Single(r => r.Right == (int)RecordShareRightsDto.Read).Allowed);
    }

    [Fact]
    public async Task Support_membership_is_not_a_subordinate_and_cannot_be_assigned_a_position()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "position", 1);
        using var top = await LoginAsync(env.Users["T"]);
        Assert.Contains("M", await ListNamesAsync(top));

        await SetMembershipStatusAsync(env.MembershipIds["M"], MembershipStatus.Support);
        Assert.DoesNotContain("M", await ListNamesAsync(top));

        // Destek üyeliğine yeni pozisyon atanamaz (422).
        using var admin = await LoginAsync(env.Admin);
        await SetPositionAsync(admin, env.MembershipIds["N"], null, HttpStatusCode.NoContent);
        await SetMembershipStatusAsync(env.MembershipIds["N"], MembershipStatus.Support);
        await SetPositionAsync(admin, env.MembershipIds["N"], env.Positions["Low"].Id, HttpStatusCode.UnprocessableEntity);
    }

    [Fact]
    public async Task Validation_rejects_cycles_self_parent_inactive_target_and_duplicate_names()
    {
        var env = await SetUpAsync();
        using var admin = await LoginAsync(env.Admin);
        var root = env.Positions["Top"];
        var deep = env.Positions["Deep"];

        // Kendisi üst olamaz; torun üst yapılırsa döngü.
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.PutAsJsonAsync($"/api/positions/{root.Id}", new SavePositionRequest(root.Name, root.Id, true, root.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.PutAsJsonAsync($"/api/positions/{root.Id}", new SavePositionRequest(root.Name, deep.Id, true, root.Version))).StatusCode);

        // Aynı üst altında aynı ad (kökler dahil) çakışır.
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PostAsJsonAsync("/api/positions", new SavePositionRequest(root.Name, null, true, 0))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PostAsJsonAsync("/api/positions", new SavePositionRequest(deep.Name, deep.ParentPositionId, true, 0))).StatusCode);

        // Kapalı pozisyona atama 422; alt pozisyonu ya da üyesi olan pozisyon silinemez (409).
        var closed = await CreatePositionAsync(admin, "Kapalı", null);
        Assert.Equal(HttpStatusCode.OK,
            (await admin.PutAsJsonAsync($"/api/positions/{closed.Id}", new SavePositionRequest(closed.Name, null, false, closed.Version))).StatusCode);
        await SetPositionAsync(admin, env.MembershipIds["N"], closed.Id, HttpStatusCode.UnprocessableEntity);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/positions/{root.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/positions/{closed.Id}")).StatusCode);
    }

    [Fact]
    public async Task Other_tenants_positions_are_invisible_and_cannot_be_assigned_and_raw_rls_hides_them()
    {
        var env = await SetUpAsync();
        await SetModeAsync(env, "position", 3);
        var other = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(other.Id, "crm", enabled: true);
        var foreignAdmin = await factory.CreateUserAsync(other);
        var foreignMember = await factory.CreateUserAsync(other);
        await factory.CreateRoleAsync(other.Id, [CoreModule.Permissions.ManageUsers, CoreModule.Permissions.ManageSettings], Scope.All, foreignAdmin);
        await factory.CreateRoleAsync(other.Id, Access, Scope.Own, foreignMember);
        Guid foreignMembership = await factory.GetMembershipIdAsync(foreignMember.Id, other.Id);
        using var foreignAdminClient = await LoginAsync(foreignAdmin);
        var foreignPosition = await CreatePositionAsync(foreignAdminClient, "Yabancı pozisyon", null);
        await SetPositionAsync(foreignAdminClient, foreignMembership, foreignPosition.Id, HttpStatusCode.NoContent);

        using var admin = await LoginAsync(env.Admin);
        var listed = (await admin.GetFromJsonAsync<List<PositionDto>>("/api/positions"))!;
        Assert.DoesNotContain(listed, p => p.Id == foreignPosition.Id);
        Assert.Equal(env.Positions.Count, listed.Count);

        // Başka tenant'ın pozisyonu/üyeliği atanamaz, güncellenemez, silinemez, üyeleri okunamaz.
        await SetPositionAsync(admin, env.MembershipIds["N"], foreignPosition.Id, HttpStatusCode.NotFound);
        await SetPositionAsync(admin, foreignMembership, env.Positions["Low"].Id, HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PutAsJsonAsync($"/api/positions/{foreignPosition.Id}", new SavePositionRequest("Ele", null, true, foreignPosition.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/positions/{foreignPosition.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/positions/{foreignPosition.Id}/members")).StatusCode);

        // B'nin pozisyon ilişkisi A'nın kapsamını etkilemez.
        await SetModeAsync(env, "position", 3);
        using var foreignMemberClient = await LoginAsync(foreignMember);
        var foreignCompany = await CreateCompanyAsync(foreignMemberClient, "Yabancı üye");
        using var top = await LoginAsync(env.Users["T"]);
        Assert.DoesNotContain("Yabancı üye", await ListNamesAsync(top));
        Assert.Equal(HttpStatusCode.NotFound, (await top.GetAsync($"/api/crm/companies/{foreignCompany.Id}")).StatusCode);

        // Ham RLS: A oturumunda B satırları yok, oturumsuz hiçbir satır yok.
        const string positionsOf = "SELECT COUNT(*) FROM core.Positions WHERE TenantId = @t";
        const string assignmentsOf = "SELECT COUNT(*) FROM core.MembershipPositions WHERE TenantId = @t";
        Assert.Equal(0, await factory.ScalarAsync<int>(env.Tenant.Id, positionsOf, ("@t", other.Id)));
        Assert.Equal(0, await factory.ScalarAsync<int>(env.Tenant.Id, assignmentsOf, ("@t", other.Id)));
        Assert.Equal(1, await factory.ScalarAsync<int>(other.Id, positionsOf, ("@t", other.Id)));
        Assert.Equal(1, await factory.ScalarAsync<int>(other.Id, assignmentsOf, ("@t", other.Id)));
        Assert.True(await factory.ScalarAsync<int>(env.Tenant.Id, positionsOf, ("@t", env.Tenant.Id)) > 0);
        Assert.Equal(0, await factory.ScalarAsync<int>(null, positionsOf, ("@t", other.Id)));
        Assert.Equal(0, await factory.ScalarAsync<int>(null, assignmentsOf, ("@t", env.Tenant.Id)));
    }

    [Fact]
    public async Task Without_manage_users_permission_position_endpoints_are_forbidden()
    {
        var env = await SetUpAsync();
        using var plain = await LoginAsync(env.Users["T"]);
        var low = env.Positions["Low"];

        Assert.Equal(HttpStatusCode.Forbidden, (await plain.GetAsync("/api/positions")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await plain.PostAsJsonAsync("/api/positions", new SavePositionRequest("Yeni", null, true, 0))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await plain.PutAsJsonAsync($"/api/positions/{low.Id}", new SavePositionRequest("Yeni", null, true, low.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await plain.DeleteAsync($"/api/positions/{low.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden,
            (await plain.PutAsJsonAsync($"/api/users/{env.MembershipIds["N"]}/position", new SetPositionRequest(low.Id))).StatusCode);
    }

    private sealed record Env(
        Tenant Tenant, ModulixUser Admin, Dictionary<string, ModulixUser> Users,
        Dictionary<string, Guid> MembershipIds, Dictionary<string, CompanyDto> Companies, Dictionary<string, PositionDto> Positions);

    // Ağaç: Top > Mid > Low > Deep. T=Top, M ve P (akran)=Mid, L=Low, D=Deep, N pozisyonsuz. Her kişi kendi adında firma açar (kapsam Own).
    private async Task<Env> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var users = new Dictionary<string, ModulixUser>();
        foreach (string key in new[] { "T", "M", "P", "L", "D", "N" })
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

        var positions = new Dictionary<string, PositionDto>();
        using (var adminClient = await LoginAsync(admin))
        {
            positions["Top"] = await CreatePositionAsync(adminClient, "Top", null);
            positions["Mid"] = await CreatePositionAsync(adminClient, "Mid", positions["Top"].Id);
            positions["Low"] = await CreatePositionAsync(adminClient, "Low", positions["Mid"].Id);
            positions["Deep"] = await CreatePositionAsync(adminClient, "Deep", positions["Low"].Id);
            foreach (var (user, position) in new[] { ("T", "Top"), ("M", "Mid"), ("P", "Mid"), ("L", "Low"), ("D", "Deep") })
            {
                await SetPositionAsync(adminClient, membershipIds[user], positions[position].Id, HttpStatusCode.NoContent);
            }
        }

        var companies = new Dictionary<string, CompanyDto>();
        foreach (var (key, user) in users)
        {
            using var client = await LoginAsync(user);
            companies[key] = await CreateCompanyAsync(client, key);
        }

        return new Env(tenant, admin, users, membershipIds, companies, positions);
    }

    private static async Task<PositionDto> CreatePositionAsync(HttpClient client, string name, Guid? parentId)
    {
        var response = await client.PostAsJsonAsync("/api/positions", new SavePositionRequest(name, parentId, true, 0));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PositionDto>())!;
    }

    private static async Task SetPositionAsync(HttpClient client, Guid membershipId, Guid? positionId, HttpStatusCode expected)
    {
        var response = await client.PutAsJsonAsync($"/api/users/{membershipId}/position", new SetPositionRequest(positionId));
        Assert.Equal(expected, response.StatusCode);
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
