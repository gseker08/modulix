using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Platform;

namespace Modulix.IntegrationTests;

/// <summary>
/// Gümrük hakkının veri adımı (<see cref="CustomsEntitlementSql.CopyFromWarehouse"/>): Depo hakkı olan firma aynı durumla Gümrük hakkını alır,
/// olmayan almaz; yeniden koşmak satır çoğaltmaz ve sonradan değiştirilen hakkı ezmez; Depo'lu plan Gümrük satırını alır ve plan eşitlemesi
/// hakkı kapatmaz. Modülün izni ve kaydı henüz olmadığı için yetki testi yoktur.
/// </summary>
public class CustomsEntitlementTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Snapshot =
        "SELECT CONCAT([IsEnabled], '|', [Source], '|', CONVERT(nvarchar(40), [ValidUntil], 127), '|', [Note]) " +
        "FROM [platform].[ModuleEntitlements] WHERE [TenantId] = @t AND [ModuleKey] = @m";

    [Fact]
    public async Task Warehouse_tenants_get_the_same_customs_entitlement_once()
    {
        var open = await factory.CreateTenantAsync();
        var closed = await factory.CreateTenantAsync();
        var without = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(open.Id, "warehouse", enabled: true);
        await factory.SetEntitlementEndAsync(open.Id, "warehouse", DateTimeOffset.UtcNow.AddDays(30));
        await factory.SetModuleAsync(closed.Id, "warehouse", enabled: true);
        await factory.SetModuleAsync(closed.Id, "warehouse", enabled: false);
        await factory.SetModuleAsync(without.Id, "crm", enabled: true);

        await RunAsync();

        Assert.Equal(await SnapshotAsync(open.Id, "warehouse"), await SnapshotAsync(open.Id, "customs"));
        Assert.Equal(await SnapshotAsync(closed.Id, "warehouse"), await SnapshotAsync(closed.Id, "customs"));
        Assert.Equal(0, await CountAsync(without.Id)); // başka firmanın hakkı bu firmaya yazılmaz

        // Sonradan kapatılan Gümrük hakkı yeniden koşuda açılmaz, satır çoğalmaz.
        await factory.SetModuleAsync(open.Id, "customs", enabled: false);
        await RunAsync();

        Assert.Equal(1, await CountAsync(open.Id));
        Assert.Equal(1, await CountAsync(closed.Id));
        Assert.StartsWith("0|", await SnapshotAsync(open.Id, "customs"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Warehouse_plans_get_customs_and_plan_sync_keeps_it()
    {
        var tenant = await factory.CreateTenantAsync();
        using var platform = await PlatformOwnerAsync();
        string key = $"depo-{Guid.NewGuid():N}"[..20];
        var created = await platform.PostAsJsonAsync("/api/platform/plans", new SavePlanRequest(key, "Depo planı", ["warehouse"]));
        Assert.True(created.IsSuccessStatusCode, await created.Content.ReadAsStringAsync());
        var assigned = await platform.PutAsJsonAsync($"/api/platform/tenants/{tenant.Id}/plan", new AssignPlanRequest(key, "Test"));
        Assert.True(assigned.IsSuccessStatusCode, await assigned.Content.ReadAsStringAsync());

        await RunAsync();
        await RunAsync();

        var plan = (await platform.GetFromJsonAsync<PlansResponse>("/api/platform/plans"))!.Plans.Single(p => p.Key == key);
        Assert.Equal(["customs", "warehouse"], plan.Modules.Order(StringComparer.Ordinal));

        // Modül kümesi değişince plan abonelerin haklarını eşitler; Gümrük hakkı açık kalır.
        var updated = await platform.PutAsJsonAsync($"/api/platform/plans/{plan.Id}", new SavePlanRequest(key, "Depo planı 2", [.. plan.Modules, "crm"], null, true));
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        Assert.StartsWith("1|" + (int)EntitlementSource.Plan + "|", await SnapshotAsync(tenant.Id, "customs"), StringComparison.Ordinal);
    }

    private async Task<HttpClient> PlatformOwnerAsync()
    {
        var user = await factory.CreateUserAsync();
        using (var scope = factory.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ModulixUser>>();
            var stored = (await users.FindByIdAsync(user.Id.ToString()))!;
            stored.IsPlatformAdministrator = true;
            stored.PlatformRoles = PlatformRole.Owner;
            Assert.True((await users.UpdateAsync(stored)).Succeeded);
        }

        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private Task RunAsync() => factory.ScalarAsync<int>(null, CustomsEntitlementSql.CopyFromWarehouse + "\nSELECT 1;");

    private Task<string?> SnapshotAsync(Guid tenantId, string moduleKey) =>
        factory.ScalarAsync<string>(null, Snapshot, ("@t", tenantId), ("@m", moduleKey));

    private Task<int> CountAsync(Guid tenantId) =>
        factory.ScalarAsync<int>(null, "SELECT COUNT(*) FROM [platform].[ModuleEntitlements] WHERE [TenantId] = @t AND [ModuleKey] = N'customs'", ("@t", tenantId));
}
