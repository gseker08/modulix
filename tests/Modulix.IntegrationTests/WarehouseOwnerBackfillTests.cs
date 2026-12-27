using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using static Modulix.Modules.Warehouse.WarehouseModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// WarehouseRecordOwner veri adımı (<see cref="WarehouseOwnerBackfillSql.AllTenants"/>): sorumlu "oluşturuldu" denetim kaydındaki kullanıcıdır;
/// başka tenant'ın denetim satırı, sistem, üye olmayan ve destek üyesi sorumlu yazmaz; devre dışı kalan yazılır; sürüm değişmez ve yeniden koşmak
/// bir şey değiştirmez.
/// </summary>
public class WarehouseOwnerBackfillTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Declarations = "/api/records/warehouse.customs-declaration";

    [Fact]
    public async Task Owners_come_from_the_creation_audit_of_the_same_tenant()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var creator = await LoginAsync(a.Creator);
        using var otherCreator = await LoginAsync(b.Creator);
        Guid importer = await PartyAsync(creator);
        Guid otherImporter = await PartyAsync(otherCreator);
        Guid created = await DeclareAsync(creator, "GER-1", importer);
        Guid other = await DeclareAsync(otherCreator, "GER-1", otherImporter);

        Guid disabled = await InsertAsync(a.TenantId, "D-1", importer);
        await AuditAsync(a.TenantId, disabled, a.Disabled.Id, minutesAgo: 10);
        await AuditAsync(a.TenantId, disabled, a.Creator.Id, minutesAgo: 1); // ilk oluşturma satırı geçerlidir
        Guid support = await InsertAsync(a.TenantId, "S-1", importer);
        await AuditAsync(a.TenantId, support, a.Support.Id);
        Guid system = await InsertAsync(a.TenantId, "Y-1", importer);
        await AuditAsync(a.TenantId, system, Guid.Empty);
        Guid stranger = await InsertAsync(a.TenantId, "U-1", importer);
        await AuditAsync(a.TenantId, stranger, b.Creator.Id);
        Guid foreign = await InsertAsync(a.TenantId, "F-1", importer);
        await AuditAsync(b.TenantId, foreign, a.Creator.Id);
        Guid unknown = await InsertAsync(a.TenantId, "N-1", importer);

        await factory.DisableMembershipAsync(a.Disabled.Id, a.TenantId);
        await factory.ScalarAsync<int>(null, "UPDATE [platform].[Memberships] SET [Status] = 4 WHERE [TenantId] = @t AND [UserId] = @u; SELECT 1;",
            ("@t", a.TenantId), ("@u", a.Support.Id));
        await factory.ScalarAsync<int>(a.TenantId, "UPDATE [warehouse].[CustomsDeclarations] SET [OwnerId] = NULL; SELECT 1;");
        await factory.ScalarAsync<int>(b.TenantId, "UPDATE [warehouse].[CustomsDeclarations] SET [OwnerId] = NULL; SELECT 1;");
        const string versions = "SELECT CAST(SUM([Version]) AS int) FROM [warehouse].[CustomsDeclarations]";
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
        await factory.ScalarAsync<int>(a.TenantId, "UPDATE [warehouse].[CustomsDeclarations] SET [OwnerId] = @u WHERE [Id] = @id; SELECT 1;",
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
        await factory.SetModuleAsync(tenant.Id, "warehouse", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var creator = await factory.CreateUserAsync(tenant);
        var disabled = await factory.CreateUserAsync(tenant);
        var support = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, creator);
        await factory.CreateRoleAsync(tenant.Id, [DeclarationsRead], Scope.All, disabled, support);
        return new Setup(tenant.Id, creator, disabled, support);
    }

    private Task RunAsync() => factory.ScalarAsync<int>(null, WarehouseOwnerBackfillSql.AllTenants + "\nSELECT 1;");

    private async Task<Guid> InsertAsync(Guid tenantId, string number, Guid importer)
    {
        Guid id = Guid.NewGuid();
        await factory.ScalarAsync<int>(tenantId,
            "INSERT INTO [warehouse].[CustomsDeclarations] " +
            "([Id],[TenantId],[RegistrationNo],[RegistrationDate],[RegimeKey],[StatusKey],[ImporterPartyId],[CreatedAt],[UpdatedAt],[Version]) " +
            "VALUES (@id, @t, @n, '2026-01-01', N'R7100', N'Draft', @i, SYSDATETIMEOFFSET(), SYSDATETIMEOFFSET(), 1); SELECT 1;",
            ("@id", id), ("@t", tenantId), ("@n", number), ("@i", importer));
        return id;
    }

    private Task AuditAsync(Guid tenantId, Guid recordId, Guid userId, int minutesAgo = 5) =>
        factory.ScalarAsync<int>(tenantId,
            "INSERT INTO [core].[AuditLog] ([Id],[TenantId],[UserId],[EntityKey],[RecordId],[Action],[Changes],[Source],[OccurredAt]) " +
            "VALUES (NEWID(), @t, @u, N'warehouse.customs-declaration', @r, 1, N'{}', 1, DATEADD(minute, -@m, SYSDATETIMEOFFSET())); SELECT 1;",
            ("@t", tenantId), ("@u", userId), ("@r", recordId), ("@m", minutesAgo));

    private async Task<Guid?> OwnerAsync(Guid tenantId, Guid id) =>
        await factory.ScalarAsync<string>(tenantId, "SELECT CONVERT(nvarchar(36), [OwnerId]) FROM [warehouse].[CustomsDeclarations] WHERE [Id] = @id", ("@id", id)) is { } text
            ? Guid.Parse(text)
            : null;

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<Guid> PartyAsync(HttpClient client) =>
        await PostAsync(client, "/api/records/core.party", new JsonObject
        {
            ["name"] = "Geri doldurma ithalatçısı", ["taxNumber"] = Guid.NewGuid().ToString("N")[..10], ["relationshipRoles"] = new JsonArray("ithalatci-malik"),
        });

    private static Task<Guid> DeclareAsync(HttpClient client, string number, Guid importer) =>
        PostAsync(client, Declarations, new JsonObject
        {
            ["registrationNo"] = number, ["registrationDate"] = "2026-01-01", ["importerPartyId"] = importer.ToString(),
        });

    private static async Task<Guid> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!.Id;
    }
}
