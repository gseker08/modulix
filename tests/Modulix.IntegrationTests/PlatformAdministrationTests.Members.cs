using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Platform;
using Modulix.Shared.Users;

namespace Modulix.IntegrationTests;

/// <summary>
/// Platform firma sayfası "Kullanıcılar": GET /api/platform/tenants/{id}/members salt okunurdur, firmanın kapsamında okunur,
/// destek üyeliğini göstermez ve her firmada kişinin o firmadaki rolünü/durumunu verir.
/// </summary>
public partial class PlatformAdministrationTests
{
    private async Task SetPhoneAsync(ModulixUser user, string phone)
    {
        using var scope = factory.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ModulixUser>>();
        var stored = (await users.FindByIdAsync(user.Id.ToString()))!;
        stored.PhoneNumber = phone;
        Assert.True((await users.UpdateAsync(stored)).Succeeded);
    }

    [Fact]
    public async Task Members_list_shows_users_with_roles_phone_and_administrator_flag_but_not_support_access()
    {
        var tenant = await factory.CreateTenantAsync();
        var admin = await factory.CreateUserAsync(tenant);
        var worker = await factory.CreateUserAsync(tenant);
        var disabled = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        var role = await factory.CreateRoleAsync(tenant.Id, ["crm.companies.read"], worker);
        await factory.DisableMembershipAsync(disabled.Id, tenant.Id);
        await SetPhoneAsync(admin, "+90 532 000 00 00");

        // Destek üyeliği listede yoktur.
        var supportUser = await factory.CreateUserAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            db.Memberships.Add(Membership.CreateSupport(tenant.Id, supportUser.Id));
            await db.SaveChangesAsync();
        }

        using var client = await LoginAsync(await CreatePlatformAdministratorAsync());
        var list = (await client.GetFromJsonAsync<PlatformTenantMembersDto>($"/api/platform/tenants/{tenant.Id}/members"))!;

        Assert.Equal(3, list.Total);
        Assert.False(list.Truncated);
        Assert.DoesNotContain(list.Items, m => m.Email == supportUser.Email);

        var adminRow = Assert.Single(list.Items, m => m.Email == admin.Email);
        Assert.True(adminRow.IsAdministrator);
        Assert.Equal("+90 532 000 00 00", adminRow.Phone);
        Assert.Equal(UserStatus.Active, adminRow.Status);

        var workerRow = Assert.Single(list.Items, m => m.Email == worker.Email);
        Assert.False(workerRow.IsAdministrator);
        Assert.Null(workerRow.Phone);
        Assert.Equal([role.Name], workerRow.Roles);

        Assert.Equal(UserStatus.Disabled, Assert.Single(list.Items, m => m.Email == disabled.Email).Status);
    }

    [Fact]
    public async Task Members_list_of_an_unknown_company_is_not_found()
    {
        using var client = await LoginAsync(await CreatePlatformAdministratorAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/platform/tenants/{Guid.NewGuid()}/members")).StatusCode);
    }

    [Fact]
    public async Task Members_list_is_isolated_per_company_and_shows_a_shared_person_with_each_companys_own_role_and_status()
    {
        var a = await factory.CreateTenantAsync();
        var b = await factory.CreateTenantAsync();
        var onlyA = await factory.CreateUserAsync(a);
        var onlyB = await factory.CreateUserAsync(b);
        var shared = await factory.CreateUserAsync(a, b);
        await factory.MakeAdministratorAsync(a.Id, shared);
        var roleB = await factory.CreateRoleAsync(b.Id, ["crm.companies.read"], shared);
        await factory.DisableMembershipAsync(shared.Id, b.Id);

        using var client = await LoginAsync(await CreatePlatformAdministratorAsync());
        var listA = (await client.GetFromJsonAsync<PlatformTenantMembersDto>($"/api/platform/tenants/{a.Id}/members"))!;
        var listB = (await client.GetFromJsonAsync<PlatformTenantMembersDto>($"/api/platform/tenants/{b.Id}/members"))!;

        Assert.DoesNotContain(listA.Items, m => m.Email == onlyB.Email);
        Assert.DoesNotContain(listB.Items, m => m.Email == onlyA.Email);

        var sharedA = Assert.Single(listA.Items, m => m.Email == shared.Email);
        Assert.True(sharedA.IsAdministrator);
        Assert.Equal(UserStatus.Active, sharedA.Status);

        var sharedB = Assert.Single(listB.Items, m => m.Email == shared.Email);
        Assert.False(sharedB.IsAdministrator);
        Assert.Equal(UserStatus.Disabled, sharedB.Status);
        Assert.Equal([roleB.Name], sharedB.Roles);
        Assert.NotEqual(sharedA.MembershipId, sharedB.MembershipId);
    }

    [Fact]
    public async Task Members_list_requires_a_platform_account_and_every_platform_role_can_read_it()
    {
        var tenant = await factory.CreateTenantAsync();
        var tenantAdmin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, tenantAdmin);

        using var anonymous = factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync($"/api/platform/tenants/{tenant.Id}/members")).StatusCode);

        using var tenantClient = await LoginAsync(tenantAdmin);
        Assert.Equal(HttpStatusCode.Forbidden, (await tenantClient.GetAsync($"/api/platform/tenants/{tenant.Id}/members")).StatusCode);

        foreach (PlatformRole role in new[] { PlatformRole.Support, PlatformRole.Operations, PlatformRole.Finance })
        {
            using var client = await LoginAsync(await CreatePlatformMemberAsync(role));
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/platform/tenants/{tenant.Id}/members")).StatusCode);
        }
    }
}
