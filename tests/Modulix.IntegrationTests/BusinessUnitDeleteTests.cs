using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Records;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Access;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using Modulix.Shared.Users;
using static Modulix.Core.Modules.CoreModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;
using SharedScope = Modulix.Shared.Access.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// ADR-0026 eki: departman silme (DELETE /api/business-units/{id}). Yalnızca kapalı, boş, kök olmayan departman silinir; kök, açık, alt
/// departmanlı, üyeli, rol atamalı ve bir modülde kullanılan departman 409; görünmeyen (başka tenant) 404; silme denetime yazılır.
/// </summary>
public class BusinessUnitDeleteTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    [Fact]
    public async Task Closed_empty_unit_is_deleted_and_audited()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var unit = await CreateClosedAsync(admin, s.Root.Id, "Silinecek");

        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/business-units/{unit.Id}")).StatusCode);
        Assert.DoesNotContain((await admin.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!, u => u.Id == unit.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/business-units/{unit.Id}")).StatusCode);

        using var scope = factory.OpenScope(s.Tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.True(await db.AuditLog.AsNoTracking().AnyAsync(a =>
            a.EntityKey == CoreModule.AuditedEntityKeys.BusinessUnit && a.RecordId == unit.Id && a.Action == AuditAction.Deleted));
    }

    [Fact]
    public async Task Root_open_parent_member_and_role_assigned_units_are_conflicts()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);

        // Kök ve açık departman.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/business-units/{s.Root.Id}")).StatusCode);
        var open = (await CreateAsync(admin, s.Root.Id, "Açık")).Unit;
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/business-units/{open.Id}")).StatusCode);

        // Kapalı alt departmanı olan.
        var parent = await CreateAsync(admin, s.Root.Id, "Üst");
        await CreateClosedAsync(admin, parent.Unit.Id, "Kapalı alt");
        await CloseAsync(admin, parent.Unit.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/business-units/{parent.Unit.Id}")).StatusCode);

        // Üyesi olan: departman kapatıldıktan sonra üye veritabanından taşınır.
        var withMember = await CreateClosedAsync(admin, s.Root.Id, "Üyeli");
        await AddMemberAsync(s.Tenant.Id, withMember.Id, await factory.GetMembershipIdAsync(s.Outsider.Id, s.Tenant.Id));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/business-units/{withMember.Id}")).StatusCode);

        // Rol atamalı.
        var role = await admin.PostAsJsonAsync("/api/roles", new SaveRoleRequest("Dep rolü", [ManageUsers], SharedScope.Own, RoleAssignLevel.Both));
        var roleId = (await role.Content.ReadFromJsonAsync<RoleDto>())!.Id;
        var withRole = (await CreateAsync(admin, s.Root.Id, "Rollü")).Unit;
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync(
            $"/api/business-units/{withRole.Id}/roles", new SetBusinessUnitRolesRequest([new BusinessUnitRoleItem(roleId, false)]))).StatusCode);
        await CloseAsync(admin, withRole.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/business-units/{withRole.Id}")).StatusCode);
    }

    [Fact]
    public async Task Unit_used_by_a_module_is_a_conflict()
    {
        var s = await SetUpAsync();
        await factory.SetModuleAsync(s.Tenant.Id, "hr", enabled: true);
        using var admin = await LoginAsync(s.Admin);
        var unit = (await CreateAsync(admin, s.Root.Id, "İK kullanır")).Unit;

        var person = await admin.PostAsJsonAsync("/api/records/core.person", new JsonObject { ["firstName"] = "Ayşe", ["lastName"] = "Kaya" }.ToRequest());
        Assert.Equal(HttpStatusCode.Created, person.StatusCode);
        var personId = (await person.Content.ReadFromJsonAsync<RecordResponse>())!.Id;
        var employee = await admin.PostAsJsonAsync("/api/records/hr.employee", new JsonObject
        {
            ["personId"] = personId.ToString(),
            ["hireDate"] = "2020-01-01",
            ["businessUnitId"] = unit.Id.ToString(),
        }.ToRequest());
        Assert.True(employee.StatusCode == HttpStatusCode.Created, await employee.Content.ReadAsStringAsync());

        await CloseAsync(admin, unit.Id);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/business-units/{unit.Id}")).StatusCode);
    }

    [Fact]
    public async Task Other_tenants_unit_is_not_found_and_unauthorized_member_is_forbidden()
    {
        var s = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(s.Admin);
        using var adminB = await LoginAsync(b.Admin);
        var foreign = await CreateClosedAsync(adminB, b.Root.Id, "B departmanı");

        Assert.Equal(HttpStatusCode.NotFound, (await adminA.DeleteAsync($"/api/business-units/{foreign.Id}")).StatusCode);
        Assert.Contains((await adminB.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!, u => u.Id == foreign.Id);

        var own = await CreateClosedAsync(adminA, s.Root.Id, "Yetkisiz silinemez");
        using var outsider = await LoginAsync(s.Outsider);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.DeleteAsync($"/api/business-units/{own.Id}")).StatusCode);
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        var admin = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        using var client = await LoginAsync(admin);
        var root = (await client.GetFromJsonAsync<List<BusinessUnitDto>>("/api/business-units"))!.Single(u => u.ParentId is null);
        return new Setup(tenant, admin, outsider, root);
    }

    // Kullanıcının tek departman üyeliği doğrudan kapalı departmana taşınır (API kapalı departmana atamayı reddeder).
    private async Task AddMemberAsync(Guid tenantId, Guid unitId, Guid membershipId)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE core.BusinessUnitMembers SET BusinessUnitId = {unitId} WHERE MembershipId = {membershipId} AND TenantId = {tenantId}");
    }

    private static async Task CloseAsync(HttpClient client, Guid unitId) =>
        Assert.Equal(HttpStatusCode.OK, (await client.PutAsJsonAsync($"/api/business-units/{unitId}/active", new SetBusinessUnitActiveRequest(false))).StatusCode);

    private static async Task<BusinessUnitDto> CreateClosedAsync(HttpClient client, Guid parentId, string name)
    {
        var unit = (await CreateAsync(client, parentId, name)).Unit;
        await CloseAsync(client, unit.Id);
        return unit;
    }

    private static async Task<BusinessUnitDetailDto> CreateAsync(HttpClient client, Guid parentId, string name)
    {
        var response = await client.PostAsJsonAsync("/api/business-units", new CreateBusinessUnitRequest(parentId, name, null, BusinessUnitKindLabels.Dealer));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<BusinessUnitDetailDto>())!;
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private sealed record Setup(Core.Platform.Tenant Tenant, ModulixUser Admin, ModulixUser Outsider, BusinessUnitDto Root);
}

internal static class BusinessUnitDeleteTestExtensions
{
    public static RecordWriteRequest ToRequest(this JsonObject values) => new(values, null);
}
