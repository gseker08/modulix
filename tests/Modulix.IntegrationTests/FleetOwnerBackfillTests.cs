using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using static Modulix.Modules.Fleet.FleetModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// FleetRecordOwner veri adımı (<see cref="FleetOwnerBackfillSql.AllTenants"/>): sorumlu "oluşturuldu" denetim kaydındaki kullanıcıdır; başka
/// tenant'ın denetim satırı, sistem, üye olmayan ve destek üyesi sorumlu yazmaz; devre dışı kalan yazılır; sürüm değişmez ve yeniden koşmak bir
/// şey değiştirmez.
/// </summary>
public class FleetOwnerBackfillTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Vehicles = "/api/records/fleet.vehicle";

    [Fact]
    public async Task Owners_come_from_the_creation_audit_of_the_same_tenant()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var creator = await LoginAsync(a.Creator);
        using var otherCreator = await LoginAsync(b.Creator);
        Guid created = (await PostAsync(creator, "34GER01")).Id;
        Guid other = (await PostAsync(otherCreator, "34GER01")).Id;

        Guid disabled = await InsertAsync(a.TenantId, "34D");
        await AuditAsync(a.TenantId, disabled, a.Disabled.Id, minutesAgo: 10);
        await AuditAsync(a.TenantId, disabled, a.Creator.Id, minutesAgo: 1); // ilk oluşturma satırı geçerlidir
        Guid support = await InsertAsync(a.TenantId, "34S");
        await AuditAsync(a.TenantId, support, a.Support.Id);
        Guid system = await InsertAsync(a.TenantId, "34Y");
        await AuditAsync(a.TenantId, system, Guid.Empty);
        Guid stranger = await InsertAsync(a.TenantId, "34U");
        await AuditAsync(a.TenantId, stranger, b.Creator.Id);
        Guid foreign = await InsertAsync(a.TenantId, "34F");
        await AuditAsync(b.TenantId, foreign, a.Creator.Id);
        Guid unknown = await InsertAsync(a.TenantId, "34N");

        await factory.DisableMembershipAsync(a.Disabled.Id, a.TenantId);
        await factory.ScalarAsync<int>(null, "UPDATE [platform].[Memberships] SET [Status] = 4 WHERE [TenantId] = @t AND [UserId] = @u; SELECT 1;",
            ("@t", a.TenantId), ("@u", a.Support.Id));
        await factory.ScalarAsync<int>(a.TenantId, "UPDATE [fleet].[Vehicles] SET [OwnerId] = NULL; SELECT 1;");
        await factory.ScalarAsync<int>(b.TenantId, "UPDATE [fleet].[Vehicles] SET [OwnerId] = NULL; SELECT 1;");
        const string versions = "SELECT CAST(SUM([Version]) AS int) FROM [fleet].[Vehicles]";
        int before = await factory.ScalarAsync<int>(a.TenantId, versions);

        await RunAsync();

        Assert.Equal(a.Creator.Id, await OwnerAsync(a.TenantId, created));
        Assert.Equal(a.Disabled.Id, await OwnerAsync(a.TenantId, disabled));
        foreach (Guid id in new[] { support, system, stranger, foreign, unknown })
        {
            Assert.Null(await OwnerAsync(a.TenantId, id));
        }

        Assert.Equal(b.Creator.Id, await OwnerAsync(b.TenantId, other)); // her tenant kendi denetim kaydından dolar
        Assert.Equal(before, await factory.ScalarAsync<int>(a.TenantId, versions));

        // Sonradan değiştirilmiş sorumlu yeniden koşuda ezilmez.
        await factory.ScalarAsync<int>(a.TenantId, "UPDATE [fleet].[Vehicles] SET [OwnerId] = @u WHERE [Id] = @id; SELECT 1;",
            ("@u", a.Disabled.Id), ("@id", created));

        await RunAsync();

        Assert.Equal(a.Disabled.Id, await OwnerAsync(a.TenantId, created));
        Assert.Null(await OwnerAsync(a.TenantId, unknown));
        Assert.Equal(before, await factory.ScalarAsync<int>(a.TenantId, versions));
    }

    // --- yardımcılar ---

    private sealed record Setup(Guid TenantId, ModulixUser Creator, ModulixUser Disabled, ModulixUser Support);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "fleet", enabled: true);
        var creator = await factory.CreateUserAsync(tenant);
        var disabled = await factory.CreateUserAsync(tenant);
        var support = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [VehiclesRead, VehiclesWrite], Scope.All, creator, disabled, support);
        return new Setup(tenant.Id, creator, disabled, support);
    }

    private Task RunAsync() => factory.ScalarAsync<int>(null, FleetOwnerBackfillSql.AllTenants + "\nSELECT 1;");

    private async Task<Guid> InsertAsync(Guid tenantId, string plate)
    {
        Guid id = Guid.NewGuid();
        await factory.ScalarAsync<int>(tenantId,
            "INSERT INTO [fleet].[Vehicles] ([Id],[TenantId],[Plate],[KindKey],[Ownership],[Status],[CreatedAt],[UpdatedAt],[Version]) " +
            "VALUES (@id, @t, @p, N'Truck', 'owned', 'active', SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1); SELECT 1;",
            ("@id", id), ("@t", tenantId), ("@p", plate));
        return id;
    }

    private Task AuditAsync(Guid tenantId, Guid recordId, Guid userId, int minutesAgo = 5) =>
        factory.ScalarAsync<int>(tenantId,
            "INSERT INTO [core].[AuditLog] ([Id],[TenantId],[UserId],[EntityKey],[RecordId],[Action],[Changes],[Source],[OccurredAt]) " +
            "VALUES (NEWID(), @t, @u, N'fleet.vehicle', @r, 1, N'{}', 1, DATEADD(minute, -@m, SYSDATETIMEOFFSET())); SELECT 1;",
            ("@t", tenantId), ("@u", userId), ("@r", recordId), ("@m", minutesAgo));

    private async Task<Guid?> OwnerAsync(Guid tenantId, Guid id) =>
        await factory.ScalarAsync<string>(tenantId, "SELECT CONVERT(nvarchar(36), [OwnerId]) FROM [fleet].[Vehicles] WHERE [Id] = @id", ("@id", id)) is { } text
            ? Guid.Parse(text)
            : null;

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> PostAsync(HttpClient client, string plate)
    {
        var response = await client.PostAsJsonAsync(Vehicles, new RecordWriteRequest(new JsonObject { ["plate"] = plate }));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
