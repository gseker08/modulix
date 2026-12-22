using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Modules;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Tenancy;
using Modulix.Shared.Auth;
using Modulix.Shared.Users;

namespace Modulix.IntegrationTests;

/// <summary>
/// Pozisyon yönetimi ve ataması (ADR-0071): yetki yükseltme koruması (K7), pozisyon CRUD, sürüm çakışması, 2000 sınırı,
/// eşzamanlı taşımada döngü oluşmaması, denetim kaydı, tenant-export ve tenant-delete (self-FK).
/// </summary>
public class PositionAssignmentTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private sealed record Env(
        Tenant Tenant, ModulixUser Admin, ModulixUser Delegate, Guid DelegateId, Guid AdminId,
        Guid X, Guid Y, Guid OtherAdminId, Dictionary<string, PositionDto> Positions);

    [Fact]
    public async Task Non_administrator_cannot_elevate_through_assignment_but_may_assign_a_third_party_elsewhere()
    {
        var env = await SetUpAsync();
        using var client = await LoginAsync(env.Delegate);

        // Kendi pozisyonunu değiştirmek ve kendi pozisyonuna ya da altına üye koymak yükseltmedir.
        Assert.Equal(HttpStatusCode.Forbidden, await SetAsync(client, env.DelegateId, env.Positions["Other"].Id));
        Assert.Equal(HttpStatusCode.Forbidden, await SetAsync(client, env.X, env.Positions["Child"].Id));
        Assert.Equal(HttpStatusCode.Forbidden, await SetAsync(client, env.X, env.Positions["Grand"].Id));
        Assert.Null(await PositionOfAsync(env, env.X));

        // Üçüncü kişiye, kendi zincirinin altında olmayan pozisyona atama serbesttir (ADR-0071 kabul edilen risk).
        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(client, env.X, env.Positions["Other"].Id));
        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(client, env.Y, env.Positions["Root"].Id));

        // Yönetici rollü üyenin pozisyonunu yalnızca yönetici değiştirir.
        Assert.Equal(HttpStatusCode.Forbidden, await SetAsync(client, env.OtherAdminId, env.Positions["Other"].Id));
        using var admin = await LoginAsync(env.Admin);
        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(admin, env.OtherAdminId, env.Positions["Other"].Id));

        // Yönetici kendi pozisyonunu ve zincirini serbestçe değiştirebilir.
        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(admin, env.AdminId, env.Positions["Root"].Id));
        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(admin, env.X, env.Positions["Grand"].Id));
        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(admin, env.DelegateId, env.Positions["Other"].Id));
    }

    [Fact]
    public async Task Non_administrator_cannot_move_own_subtree_or_attach_under_own_descendants_but_administrator_can()
    {
        var env = await SetUpAsync();
        using var client = await LoginAsync(env.Delegate);
        var root = env.Positions["Root"];
        var child = env.Positions["Child"];
        var grand = env.Positions["Grand"];
        var other = env.Positions["Other"];

        // Kendi pozisyonunu (ya da atasını) taşımak, kendi zincirini başkasının altına/üstüne koymaktır.
        Assert.Equal(HttpStatusCode.Forbidden, (await MoveAsync(client, child, other.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await MoveAsync(client, child, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await MoveAsync(client, root, other.Id)).StatusCode);

        // Hedef üstün atası kendi pozisyonuysa (kendi alt ağacının altına koymak) reddedilir.
        Assert.Equal(HttpStatusCode.Forbidden, (await MoveAsync(client, other, grand.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await MoveAsync(client, other, child.Id)).StatusCode);

        // Zincir dışı taşıma serbesttir.
        Assert.Equal(HttpStatusCode.OK, (await MoveAsync(client, other, root.Id)).StatusCode);

        // Yönetici aynı taşımaları yapabilir.
        using var admin = await LoginAsync(env.Admin);
        var current = (await admin.GetFromJsonAsync<List<PositionDto>>("/api/positions"))!.ToDictionary(p => p.Id);
        Assert.Equal(HttpStatusCode.OK, (await MoveAsync(admin, current[other.Id], grand.Id)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await MoveAsync(admin, current[child.Id], null)).StatusCode);
    }

    [Fact]
    public async Task Position_crud_happy_path_with_version_conflict_and_delete_rules()
    {
        var env = await SetUpAsync();
        using var admin = await LoginAsync(env.Admin);

        var created = await CreateAsync(admin, "Yeni", null);
        Assert.Equal(1, created.Version);
        Assert.True(created.IsActive);

        // Yeniden adlandır.
        var renamed = await admin.PutAsJsonAsync($"/api/positions/{created.Id}", new SavePositionRequest("Yeni ad", null, true, created.Version));
        Assert.Equal(HttpStatusCode.OK, renamed.StatusCode);
        var afterRename = (await renamed.Content.ReadFromJsonAsync<PositionDto>())!;
        Assert.Equal("Yeni ad", afterRename.Name);
        Assert.True(afterRename.Version > created.Version);

        // Eski sürümle yazma 409.
        var stale = await admin.PutAsJsonAsync($"/api/positions/{created.Id}", new SavePositionRequest("Bayat", null, true, created.Version));
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);

        // Taşı, kapat.
        var moved = await MoveAsync(admin, afterRename, env.Positions["Root"].Id);
        Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
        var afterMove = (await moved.Content.ReadFromJsonAsync<PositionDto>())!;
        Assert.Equal(env.Positions["Root"].Id, afterMove.ParentPositionId);
        var closed = await admin.PutAsJsonAsync($"/api/positions/{created.Id}",
            new SavePositionRequest(afterMove.Name, afterMove.ParentPositionId, false, afterMove.Version));
        Assert.Equal(HttpStatusCode.OK, closed.StatusCode);
        Assert.False((await closed.Content.ReadFromJsonAsync<PositionDto>())!.IsActive);

        // Kapalı pozisyona atama 422.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, await SetAsync(admin, env.X, created.Id));

        // Aynı üst altında aynı ad 409; boş ad ve kendisi/döngü 422.
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PostAsJsonAsync("/api/positions", new SavePositionRequest("Child", env.Positions["Root"].Id, true, 0))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.PostAsJsonAsync("/api/positions", new SavePositionRequest("  ", null, true, 0))).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await MoveAsync(admin, env.Positions["Root"], env.Positions["Grand"].Id)).StatusCode);

        // Alt pozisyonu ya da üyesi olan silinemez (409); boş yaprak silinir.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/positions/{env.Positions["Root"].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(admin, env.X, env.Positions["Other"].Id));
        Assert.Equal(HttpStatusCode.Conflict, (await admin.DeleteAsync($"/api/positions/{env.Positions["Other"].Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/positions/{created.Id}")).StatusCode);
        var listed = (await admin.GetFromJsonAsync<List<PositionDto>>("/api/positions"))!;
        Assert.DoesNotContain(listed, p => p.Id == created.Id);
    }

    [Fact]
    public async Task Position_limit_of_2000_rejects_the_next_position()
    {
        var env = await SetUpAsync();
        int existing = env.Positions.Count;

        // 2000'e kadar ham SQL ile toplu eklenir (API ile 2000 istek çok yavaş olurdu).
        await factory.ScalarAsync<int>(
            env.Tenant.Id,
            """
            INSERT INTO core.Positions (Id, TenantId, ParentPositionId, Name, IsActive, Version, CreatedAt)
            SELECT TOP (@n) NEWID(), @t, NULL, N'Toplu ' + CONVERT(nvarchar(20), ROW_NUMBER() OVER (ORDER BY (SELECT 1))), 1, 1, SYSDATETIMEOFFSET()
            FROM sys.all_objects a CROSS JOIN sys.all_objects b;
            SELECT 1;
            """,
            ("@n", 2000 - existing), ("@t", env.Tenant.Id));
        Assert.Equal(2000, await factory.ScalarAsync<int>(env.Tenant.Id, "SELECT COUNT(*) FROM core.Positions WHERE TenantId = @t", ("@t", env.Tenant.Id)));

        using var admin = await LoginAsync(env.Admin);
        Assert.Equal(HttpStatusCode.UnprocessableEntity,
            (await admin.PostAsJsonAsync("/api/positions", new SavePositionRequest("Fazla", null, true, 0))).StatusCode);
    }

    [Fact]
    public async Task Concurrent_crossing_moves_never_create_a_cycle_and_never_return_server_error()
    {
        for (int round = 0; round < 3; round++)
        {
            var env = await SetUpAsync();
            using var first = await LoginAsync(env.Admin);
            using var second = await LoginAsync(env.Admin);
            var a = await CreateAsync(first, "A" + round, null);
            var b = await CreateAsync(first, "B" + round, null);

            var results = await Task.WhenAll(MoveAsync(first, a, b.Id), MoveAsync(second, b, a.Id));

            Assert.All(results, r => Assert.True((int)r.StatusCode < 500, r.StatusCode.ToString()));
            Assert.True(results.Count(r => r.StatusCode == HttpStatusCode.OK) <= 1, string.Join(",", results.Select(r => r.StatusCode)));
            Assert.Contains(results, r => r.StatusCode is HttpStatusCode.UnprocessableEntity or HttpStatusCode.Conflict);

            var listed = (await first.GetFromJsonAsync<List<PositionDto>>("/api/positions"))!.ToDictionary(p => p.Id);
            Assert.False(listed[a.Id].ParentPositionId == b.Id && listed[b.Id].ParentPositionId == a.Id);
        }
    }

    [Fact]
    public async Task Position_creation_and_assignment_are_audited()
    {
        var env = await SetUpAsync();
        using var admin = await LoginAsync(env.Admin);
        var created = await CreateAsync(admin, "Denetimli", null);
        Assert.Equal(HttpStatusCode.NoContent, await SetAsync(admin, env.X, created.Id));

        using var scope = factory.OpenScope(env.Tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Guid positionId = created.Id;
        Guid membershipId = env.X;
        Assert.True(await db.AuditLog.CountAsync(a => a.EntityKey == "core.position" && a.RecordId == positionId) >= 1, "Pozisyon oluşturma denetim kaydında olmalı.");
        Assert.True(await db.AuditLog.CountAsync(a => a.EntityKey == "core.membership" && a.RecordId == membershipId) >= 1, "Pozisyon ataması denetim kaydında olmalı.");
    }

    [Fact]
    public async Task Tenant_export_includes_position_tables_and_tenant_delete_removes_them_despite_the_self_reference()
    {
        var env = await SetUpAsync();
        var other = await SetUpAsync();
        using (var admin = await LoginAsync(env.Admin))
        {
            Assert.Equal(HttpStatusCode.NoContent, await SetAsync(admin, env.X, env.Positions["Grand"].Id));
        }

        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            TenantExportResult export = await transfer.ExportAsync(env.Tenant.Id, directory, CancellationToken.None);

            Assert.Contains(export.Tables, t => t is { Schema: "core", Table: "Positions", Rows: 4 });
            Assert.Contains(export.Tables, t => t is { Schema: "core", Table: "MembershipPositions" } && t.Rows >= 1);
            string json = await File.ReadAllTextAsync(Path.Combine(directory, "core.Positions.json"));
            Assert.Contains(env.Positions["Grand"].Id.ToString(), json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(other.Positions["Grand"].Id.ToString(), json, StringComparison.OrdinalIgnoreCase);

            TenantDeleteResult deleted = await transfer.DeleteAsync(env.Tenant.Id, CancellationToken.None);

            Assert.Contains(deleted.Tables, t => t is { Schema: "core", Table: "Positions", Rows: 4 });
            Assert.Equal(0, await CountAsync(env.Tenant.Id, "Positions"));
            Assert.Equal(0, await CountAsync(env.Tenant.Id, "MembershipPositions"));
            Assert.Equal(4, await CountAsync(other.Tenant.Id, "Positions"));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    private Task<int> CountAsync(Guid tenantId, string table) =>
        factory.ScalarAsync<int>(tenantId, $"SELECT COUNT(*) FROM core.[{table}] WHERE TenantId = @t", ("@t", tenantId));

    // Yönetici (sistem rolü), ManageUsers sahibi ama yönetici olmayan temsilci, ikinci yönetici, X ve Y.
    // Ağaç: Root > Child > Grand; Other ayrı kök. Temsilci Child'dadır.
    private async Task<Env> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        var otherAdmin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, otherAdmin);
        var delegateUser = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CoreModule.Permissions.ManageUsers], delegateUser);
        var x = await factory.CreateUserAsync(tenant);
        var y = await factory.CreateUserAsync(tenant);

        var positions = new Dictionary<string, PositionDto>();
        using (var adminClient = await LoginAsync(admin))
        {
            positions["Root"] = await CreateAsync(adminClient, "Root", null);
            positions["Child"] = await CreateAsync(adminClient, "Child", positions["Root"].Id);
            positions["Grand"] = await CreateAsync(adminClient, "Grand", positions["Child"].Id);
            positions["Other"] = await CreateAsync(adminClient, "Other", null);
            Guid delegateId0 = await factory.GetMembershipIdAsync(delegateUser.Id, tenant.Id);
            Assert.Equal(HttpStatusCode.NoContent, await SetAsync(adminClient, delegateId0, positions["Child"].Id));
        }

        return new Env(
            tenant, admin, delegateUser,
            await factory.GetMembershipIdAsync(delegateUser.Id, tenant.Id),
            await factory.GetMembershipIdAsync(admin.Id, tenant.Id),
            await factory.GetMembershipIdAsync(x.Id, tenant.Id),
            await factory.GetMembershipIdAsync(y.Id, tenant.Id),
            await factory.GetMembershipIdAsync(otherAdmin.Id, tenant.Id),
            positions);
    }

    private static async Task<PositionDto> CreateAsync(HttpClient client, string name, Guid? parentId)
    {
        var response = await client.PostAsJsonAsync("/api/positions", new SavePositionRequest(name, parentId, true, 0));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PositionDto>())!;
    }

    private static Task<HttpResponseMessage> MoveAsync(HttpClient client, PositionDto position, Guid? newParent) =>
        client.PutAsJsonAsync($"/api/positions/{position.Id}", new SavePositionRequest(position.Name, newParent, position.IsActive, position.Version));

    private static async Task<HttpStatusCode> SetAsync(HttpClient client, Guid membershipId, Guid? positionId) =>
        (await client.PutAsJsonAsync($"/api/users/{membershipId}/position", new SetPositionRequest(positionId))).StatusCode;

    private Task<Guid?> PositionOfAsync(Env env, Guid membershipId) =>
        factory.ScalarAsync<Guid?>(env.Tenant.Id,
            "SELECT PositionId FROM core.MembershipPositions WHERE TenantId = @t AND MembershipId = @m",
            ("@t", env.Tenant.Id), ("@m", membershipId));

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }
}
