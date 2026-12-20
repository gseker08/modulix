using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Settings;
using Modulix.Shared.Users;

namespace Modulix.IntegrationTests;

/// <summary>
/// Doğrudan yönetici ataması (ADR-0070): mutlu yol, doğrulama (kendi, döngü, destek/başka tenant/etkin olmayan üyelik),
/// yetki (izin ve yetki yükseltme koruması), tenant izolasyonu, denetim kaydı, derinlik ayarı sınırı ve eşzamanlı çapraz atama.
/// </summary>
public class ManagerAssignmentTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private sealed record Env(Tenant Tenant, ModulixUser Admin, Dictionary<string, ModulixUser> Users, Dictionary<string, Guid> Ids);

    [Fact]
    public async Task Assign_list_reports_show_name_and_clear()
    {
        var env = await SetUpAsync();
        using var admin = await LoginAsync(env.Admin);

        Assert.Equal(HttpStatusCode.NoContent, (await SetManagerAsync(admin, env.Ids["B"], env.Ids["A"])).StatusCode);

        var reports = (await admin.GetFromJsonAsync<List<ManagerReportDto>>($"/api/users/{env.Ids["A"]}/reports"))!;
        Assert.Equal([env.Ids["B"]], reports.Select(r => r.MembershipId).ToArray());

        var user = (await admin.GetFromJsonAsync<UserDto>($"/api/users/{env.Ids["B"]}"))!;
        Assert.Equal(env.Ids["A"], user.ManagerMembershipId);
        Assert.False(string.IsNullOrEmpty(user.ManagerName));

        Assert.Equal(HttpStatusCode.NoContent, (await SetManagerAsync(admin, env.Ids["B"], null)).StatusCode);
        Assert.Null((await admin.GetFromJsonAsync<UserDto>($"/api/users/{env.Ids["B"]}"))!.ManagerMembershipId);
        Assert.Empty((await admin.GetFromJsonAsync<List<ManagerReportDto>>($"/api/users/{env.Ids["A"]}/reports"))!);
    }

    [Fact]
    public async Task Self_cycle_and_ineligible_memberships_are_rejected()
    {
        var env = await SetUpAsync();
        using var admin = await LoginAsync(env.Admin);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SetManagerAsync(admin, env.Ids["A"], env.Ids["A"])).StatusCode);

        // A-B-A ve uzun zincir döngüsü: B'nin yöneticisi A, C'nin yöneticisi B iken A'nın yöneticisi C olamaz.
        Assert.Equal(HttpStatusCode.NoContent, (await SetManagerAsync(admin, env.Ids["B"], env.Ids["A"])).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SetManagerAsync(admin, env.Ids["A"], env.Ids["B"])).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SetManagerAsync(admin, env.Ids["C"], env.Ids["B"])).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SetManagerAsync(admin, env.Ids["A"], env.Ids["C"])).StatusCode);

        // Destek üyeliği yönetici olamaz; ast da olamaz (404).
        await SetStatusAsync(env.Ids["D"], MembershipStatus.Support);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SetManagerAsync(admin, env.Ids["E"], env.Ids["D"])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await SetManagerAsync(admin, env.Ids["D"], env.Ids["E"])).StatusCode);

        // Etkin olmayan (Invited, Disabled) yönetici ya da ast reddedilir.
        await SetStatusAsync(env.Ids["E"], MembershipStatus.Invited);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SetManagerAsync(admin, env.Ids["F"], env.Ids["E"])).StatusCode);
        await SetStatusAsync(env.Ids["E"], MembershipStatus.Disabled);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SetManagerAsync(admin, env.Ids["F"], env.Ids["E"])).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SetManagerAsync(admin, env.Ids["E"], env.Ids["F"])).StatusCode);
    }

    [Fact]
    public async Task Membership_of_another_tenant_is_not_found_or_unprocessable()
    {
        var env = await SetUpAsync();
        var foreign = await SetUpAsync();
        using var admin = await LoginAsync(env.Admin);

        Assert.Equal(HttpStatusCode.NotFound, (await SetManagerAsync(admin, foreign.Ids["A"], env.Ids["B"])).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await SetManagerAsync(admin, env.Ids["B"], foreign.Ids["A"])).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/users/{foreign.Ids["A"]}/reports")).StatusCode);
    }

    [Fact]
    public async Task Other_tenant_assignments_are_invisible()
    {
        var env = await SetUpAsync();
        var foreign = await SetUpAsync();
        using var foreignAdmin = await LoginAsync(foreign.Admin);
        Assert.Equal(HttpStatusCode.NoContent, (await SetManagerAsync(foreignAdmin, foreign.Ids["B"], foreign.Ids["A"])).StatusCode);

        using var admin = await LoginAsync(env.Admin);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/users/{foreign.Ids["B"]}")).StatusCode);
        Assert.Empty((await admin.GetFromJsonAsync<List<ManagerReportDto>>($"/api/users/{env.Ids["A"]}/reports"))!);
        var page = (await admin.GetFromJsonAsync<UserPageResponse>("/api/users?pageSize=200"))!;
        Assert.DoesNotContain(page.Items, u => u.ManagerMembershipId is not null);
    }

    [Fact]
    public async Task Without_manage_users_permission_assignment_is_forbidden()
    {
        var env = await SetUpAsync();
        var outsider = await factory.CreateUserAsync(env.Tenant);
        await factory.CreateRoleAsync(env.Tenant.Id, [CoreModule.Permissions.ManageSettings], outsider);
        using var client = await LoginAsync(outsider);

        Assert.Equal(HttpStatusCode.Forbidden, (await SetManagerAsync(client, env.Ids["B"], env.Ids["A"])).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync($"/api/users/{env.Ids["A"]}/reports")).StatusCode);
    }

    [Fact]
    public async Task Non_administrator_cannot_put_themselves_or_their_chain_above_someone_but_administrator_can()
    {
        var env = await SetUpAsync();
        var delegateUser = await factory.CreateUserAsync(env.Tenant);
        await factory.CreateRoleAsync(env.Tenant.Id, [CoreModule.Permissions.ManageUsers], delegateUser);
        Guid delegateId = await factory.GetMembershipIdAsync(delegateUser.Id, env.Tenant.Id);
        using var client = await LoginAsync(delegateUser);

        // Kendini yönetici yapmak yetki yükseltmedir.
        Assert.Equal(HttpStatusCode.Forbidden, (await SetManagerAsync(client, env.Ids["B"], delegateId)).StatusCode);

        // Altındaki zinciri yönetici yapmak da öyle: D'nin yöneticisi delegate ise D'yi B'nin yöneticisi yapmak delegate'i zincire koyar.
        using var admin = await LoginAsync(env.Admin);
        Assert.Equal(HttpStatusCode.NoContent, (await SetManagerAsync(admin, env.Ids["D"], delegateId)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SetManagerAsync(client, env.Ids["B"], env.Ids["D"])).StatusCode);
        Assert.Null((await admin.GetFromJsonAsync<UserDto>($"/api/users/{env.Ids["B"]}"))!.ManagerMembershipId);

        // Üçüncü kişiye atama serbesttir (ADR-0070 risk notu).
        Assert.Equal(HttpStatusCode.NoContent, (await SetManagerAsync(client, env.Ids["B"], env.Ids["C"])).StatusCode);

        // Yönetici (sistem rolü) kendini yönetici yapabilir.
        Assert.Equal(HttpStatusCode.NoContent, (await SetManagerAsync(admin, env.Ids["F"], env.Ids["AdminMembership"])).StatusCode);
    }

    [Fact]
    public async Task Assignment_and_removal_are_audited()
    {
        var env = await SetUpAsync();
        using var admin = await LoginAsync(env.Admin);
        Assert.Equal(HttpStatusCode.NoContent, (await SetManagerAsync(admin, env.Ids["B"], env.Ids["A"])).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SetManagerAsync(admin, env.Ids["B"], null)).StatusCode);

        using var scope = factory.OpenScope(env.Tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Guid id = env.Ids["B"];
        int entries = await db.AuditLog.CountAsync(a => a.EntityKey == "core.membership" && a.RecordId == id);
        Assert.True(entries >= 2, $"Atama ve kaldırma denetim kaydında olmalı ({entries}).");
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    public async Task Depth_setting_outside_one_to_hundred_is_rejected(string value)
    {
        var env = await SetUpAsync();
        using var admin = await LoginAsync(env.Admin);
        var current = (await admin.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == CoreModule.SettingKeys.HierarchyDepth);

        var response = await admin.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [CoreModule.SettingKeys.HierarchyDepth] = new(value, current.Version) }));

        Assert.False(response.IsSuccessStatusCode, response.StatusCode.ToString());
        Assert.True((int)response.StatusCode < 500, response.StatusCode.ToString());
    }

    [Fact]
    public async Task Concurrent_crossing_assignments_never_both_succeed_and_never_return_server_error()
    {
        for (int round = 0; round < 3; round++)
        {
            var env = await SetUpAsync();
            using var first = await LoginAsync(env.Admin);
            using var second = await LoginAsync(env.Admin);

            var results = await Task.WhenAll(
                SetManagerAsync(first, env.Ids["A"], env.Ids["B"]),
                SetManagerAsync(second, env.Ids["B"], env.Ids["A"]));

            Assert.All(results, r => Assert.True((int)r.StatusCode < 500, r.StatusCode.ToString()));
            Assert.True(results.Count(r => r.StatusCode == HttpStatusCode.NoContent) <= 1,
                string.Join(",", results.Select(r => r.StatusCode)));

            // Veride döngü yok: en az biri yönetici değil.
            var a = (await first.GetFromJsonAsync<UserDto>($"/api/users/{env.Ids["A"]}"))!;
            var b = (await first.GetFromJsonAsync<UserDto>($"/api/users/{env.Ids["B"]}"))!;
            Assert.False(a.ManagerMembershipId == env.Ids["B"] && b.ManagerMembershipId == env.Ids["A"]);
        }
    }

    // Yönetici (sistem rolü) + A..F etkin üyelikler.
    private async Task<Env> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        var users = new Dictionary<string, ModulixUser>();
        var ids = new Dictionary<string, Guid>();
        foreach (string key in new[] { "A", "B", "C", "D", "E", "F" })
        {
            users[key] = await factory.CreateUserAsync(tenant);
            ids[key] = await factory.GetMembershipIdAsync(users[key].Id, tenant.Id);
        }

        ids["AdminMembership"] = await factory.GetMembershipIdAsync(admin.Id, tenant.Id);
        return new Env(tenant, admin, users, ids);
    }

    private static Task<HttpResponseMessage> SetManagerAsync(HttpClient client, Guid membershipId, Guid? managerId) =>
        client.PutAsJsonAsync($"/api/users/{membershipId}/manager", new SetManagerRequest(managerId));

    private async Task SetStatusAsync(Guid membershipId, MembershipStatus status)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Equal(1, await db.Memberships.Where(m => m.Id == membershipId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, status)));
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
