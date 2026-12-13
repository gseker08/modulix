using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Users;
using static Modulix.Core.Modules.CoreModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// "Yönetici yap" (POST /api/users/{id}/make-administrator): rol eklenir, mevcut roller korunur, gerekçe denetime yazılır; zaten yönetici
/// ise değişiklik yok; gerekçe sınırı, etkin olmayan üyelik, yönetici olmayan işlemci, tenant izolasyonu ve yetki.
/// </summary>
public class MakeAdministratorTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Reason = "Yeni departman sorumlusu";

    [Fact]
    public async Task Adds_the_administrator_role_keeps_existing_roles_and_audits_the_reason()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);

        var response = await MakeAsync(admin, s.TargetMembership, Reason);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<MakeAdministratorResponse>())!.Changed);

        var user = (await admin.GetFromJsonAsync<UserDto>($"/api/users/{s.TargetMembership}"))!;
        Assert.Equal(2, user.Roles.Count);
        Assert.Contains(user.Roles, r => r.Name == s.OtherRoleName);

        using var scope = factory.OpenScope(s.Tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var entry = await db.AuditLog.AsNoTracking().SingleAsync(a =>
            a.EntityKey == CoreModule.AuditedEntityKeys.Membership && a.RecordId == s.TargetMembership
            && a.Action == AuditAction.Updated && a.Changes.Contains("adminGrantReason"));
        Assert.Contains(Reason, System.Text.RegularExpressions.Regex.Unescape(entry.Changes));
    }

    [Fact]
    public async Task Already_administrator_changes_nothing()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        Assert.Equal(HttpStatusCode.OK, (await MakeAsync(admin, s.TargetMembership, null)).StatusCode);
        var audit = await AuditCountAsync(s.Tenant.Id);

        var again = await MakeAsync(admin, s.TargetMembership, Reason);
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.False((await again.Content.ReadFromJsonAsync<MakeAdministratorResponse>())!.Changed);
        Assert.Equal(audit, await AuditCountAsync(s.Tenant.Id));
    }

    [Fact]
    public async Task Too_long_reason_and_disabled_membership_are_rejected_without_changes()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var audit = await AuditCountAsync(s.Tenant.Id);

        Assert.Equal(HttpStatusCode.BadRequest, (await MakeAsync(admin, s.TargetMembership, new string('a', 501))).StatusCode);

        await factory.DisableMembershipAsync(s.Disabled.Id, s.Tenant.Id);
        var disabledMembership = await factory.GetMembershipIdAsync(s.Disabled.Id, s.Tenant.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await MakeAsync(admin, disabledMembership, Reason)).StatusCode);

        Assert.Single((await admin.GetFromJsonAsync<UserDto>($"/api/users/{s.TargetMembership}"))!.Roles);
        Assert.Equal(audit, await AuditCountAsync(s.Tenant.Id));
    }

    [Fact]
    public async Task Other_tenants_membership_is_not_found()
    {
        var s = await SetUpAsync();
        var other = await factory.CreateTenantAsync();
        var foreign = await factory.CreateUserAsync(other);
        using var admin = await LoginAsync(s.Admin);

        Assert.Equal(HttpStatusCode.NotFound, (await MakeAsync(admin, await factory.GetMembershipIdAsync(foreign.Id, other.Id), Reason)).StatusCode);
    }

    [Fact]
    public async Task Only_administrators_may_do_it_and_members_without_permission_are_forbidden()
    {
        var s = await SetUpAsync();

        // ManageUsers izni var ama yönetici değil: yönetici rolü veremez.
        using var manager = await LoginAsync(s.Manager);
        Assert.Equal(HttpStatusCode.Forbidden, (await MakeAsync(manager, s.TargetMembership, Reason)).StatusCode);

        using var outsider = await LoginAsync(s.Outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await MakeAsync(outsider, s.TargetMembership, Reason)).StatusCode);

        using var admin = await LoginAsync(s.Admin);
        Assert.Single((await admin.GetFromJsonAsync<UserDto>($"/api/users/{s.TargetMembership}"))!.Roles);
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        var admin = await factory.CreateUserAsync(tenant);
        var target = await factory.CreateUserAsync(tenant);
        var disabled = await factory.CreateUserAsync(tenant);
        var manager = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        var other = await factory.CreateRoleAsync(tenant.Id, [ManageUsers], Scope.All, manager);
        var targetRole = await factory.CreateRoleAsync(tenant.Id, [ManageUsers], Scope.Own, target);
        return new Setup(tenant, admin, target, disabled, manager, outsider, await factory.GetMembershipIdAsync(target.Id, tenant.Id), targetRole.Name);
    }

    private static Task<HttpResponseMessage> MakeAsync(HttpClient client, Guid membershipId, string? reason) =>
        client.PostAsJsonAsync($"/api/users/{membershipId}/make-administrator", new MakeAdministratorRequest(reason));

    private async Task<int> AuditCountAsync(Guid tenantId)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.AuditLog.AsNoTracking().CountAsync(a => a.EntityKey == CoreModule.AuditedEntityKeys.Membership);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private sealed record Setup(
        Core.Platform.Tenant Tenant, ModulixUser Admin, ModulixUser Target, ModulixUser Disabled, ModulixUser Manager, ModulixUser Outsider,
        Guid TargetMembership, string OtherRoleName);
}
