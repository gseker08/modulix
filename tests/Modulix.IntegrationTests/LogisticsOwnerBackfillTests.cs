using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Records;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// LogisticsRecordOwner veri adımı (<see cref="LogisticsOwnerBackfillSql.AllTenants"/>): sorumlu "oluşturuldu" denetim kaydındaki kullanıcıdır,
/// sevkiyat talebin sorumlusunu alır; başka tenant'ın denetim satırı, sistem, üye olmayan ve destek üyesi sorumlu yazmaz; devre dışı kalan yazılır;
/// sürüm değişmez ve yeniden koşmak bir şey değiştirmez.
/// </summary>
public class LogisticsOwnerBackfillTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Requests = "/api/records/logistics.transport-request";
    private const string Trips = "/api/records/logistics.trip";
    private const string Parties = "/api/records/core.party";

    [Fact]
    public async Task Owners_come_from_the_creation_audit_of_the_same_tenant()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var creator = await LoginAsync(a.Creator);

        using var approver = await LoginAsync(a.Disabled);
        using var supportClient = await LoginAsync(a.Support);
        using var otherCreator = await LoginAsync(b.Creator);

        // Onaylayan başka biridir: sevkiyat onaylayanın değil talebi oluşturanın sorumluluğunu alır.
        var request = await PostAsync(creator, Requests, Request(a.CustomerId));
        await ApproveAsync(approver, request);

        // Talebin sorumlusu bulunamıyorsa (destek üyesi oluşturdu) sevkiyatı başkası açmış olsa da boş kalır.
        var ownerless = await PostAsync(supportClient, Requests, Request(a.CustomerId));
        await ApproveAsync(creator, ownerless);

        var otherTrip = await PostAsync(otherCreator, Trips, new JsonObject { ["plannedStart"] = Tomorrow });
        var trip = await PostAsync(creator, Trips, new JsonObject { ["plannedStart"] = Tomorrow });

        // Denetim kaydı olmayan seferler (eski kayıt): her birine ayrı bir "oluşturuldu" satırı yazılır.
        Guid disabled = await CopyTripAsync(a.TenantId, trip.Id, "D-1");
        await AuditAsync(a.TenantId, disabled, a.Disabled.Id, minutesAgo: 10);
        await AuditAsync(a.TenantId, disabled, a.Creator.Id, minutesAgo: 1); // ilk oluşturma satırı geçerlidir
        Guid support = await CopyTripAsync(a.TenantId, trip.Id, "S-1");
        await AuditAsync(a.TenantId, support, a.Support.Id);
        Guid system = await CopyTripAsync(a.TenantId, trip.Id, "Y-1");
        await AuditAsync(a.TenantId, system, Guid.Empty);
        Guid stranger = await CopyTripAsync(a.TenantId, trip.Id, "U-1");
        await AuditAsync(a.TenantId, stranger, b.Creator.Id);
        Guid foreign = await CopyTripAsync(a.TenantId, trip.Id, "F-1");
        await AuditAsync(b.TenantId, foreign, a.Creator.Id);
        Guid unknown = await CopyTripAsync(a.TenantId, trip.Id, "N-1");

        await factory.DisableMembershipAsync(a.Disabled.Id, a.TenantId);
        await factory.ScalarAsync<int>(null, "UPDATE [platform].[Memberships] SET [Status] = 4 WHERE [TenantId] = @t AND [UserId] = @u; SELECT 1;",
            ("@t", a.TenantId), ("@u", a.Support.Id));
        foreach (string table in new[] { "TransportRequests", "Shipments", "Trips" })
        {
            await factory.ScalarAsync<int>(a.TenantId, $"UPDATE [logistics].[{table}] SET [OwnerId] = NULL; SELECT 1;");
            await factory.ScalarAsync<int>(b.TenantId, $"UPDATE [logistics].[{table}] SET [OwnerId] = NULL; SELECT 1;");
        }

        const string versions = "SELECT CAST(SUM([Version]) AS int) FROM (SELECT [Version] FROM [logistics].[TransportRequests] " +
            "UNION ALL SELECT [Version] FROM [logistics].[Shipments] UNION ALL SELECT [Version] FROM [logistics].[Trips]) AS v";
        int before = await factory.ScalarAsync<int>(a.TenantId, versions);

        await RunAsync();

        Assert.Equal(a.Creator.Id, await OwnerAsync(a.TenantId, "TransportRequests", request.Id));
        Assert.Equal(a.Creator.Id, await ShipmentOwnerAsync(a.TenantId, request.Id));
        Assert.Equal(a.Creator.Id, await OwnerAsync(a.TenantId, "Trips", trip.Id));
        Assert.Equal(a.Disabled.Id, await OwnerAsync(a.TenantId, "Trips", disabled));
        foreach (Guid id in new[] { support, system, stranger, foreign, unknown })
        {
            Assert.Null(await OwnerAsync(a.TenantId, "Trips", id));
        }

        Assert.Null(await OwnerAsync(a.TenantId, "TransportRequests", ownerless.Id));
        Assert.Null(await ShipmentOwnerAsync(a.TenantId, ownerless.Id));
        Assert.Equal(b.Creator.Id, await OwnerAsync(b.TenantId, "Trips", otherTrip.Id)); // her tenant kendi denetim kaydından dolar
        Assert.Equal(before, await factory.ScalarAsync<int>(a.TenantId, versions));

        // Sonradan değiştirilmiş sorumlu yeniden koşuda ezilmez.
        await factory.ScalarAsync<int>(a.TenantId, "UPDATE [logistics].[Trips] SET [OwnerId] = @u WHERE [Id] = @id; SELECT 1;",
            ("@u", a.Disabled.Id), ("@id", trip.Id));
        const string owners = "SELECT STRING_AGG(CONVERT(nvarchar(max), CONCAT([Id], ':', [OwnerId])), ',') WITHIN GROUP (ORDER BY [Id]) FROM (" +
            "SELECT [Id], [OwnerId] FROM [logistics].[TransportRequests] UNION ALL SELECT [Id], [OwnerId] FROM [logistics].[Shipments] " +
            "UNION ALL SELECT [Id], [OwnerId] FROM [logistics].[Trips]) AS o";
        string? afterChange = await factory.ScalarAsync<string>(a.TenantId, owners);

        await RunAsync();

        Assert.Equal(a.Disabled.Id, await OwnerAsync(a.TenantId, "Trips", trip.Id));
        Assert.Equal(afterChange, await factory.ScalarAsync<string>(a.TenantId, owners));
        Assert.Null(await OwnerAsync(a.TenantId, "Trips", unknown));
        Assert.Equal(before, await factory.ScalarAsync<int>(a.TenantId, versions));
    }

    // --- yardımcılar ---

    private sealed record Setup(Guid TenantId, Guid CustomerId, ModulixUser Creator, ModulixUser Disabled, ModulixUser Support);

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var creator = await factory.CreateUserAsync(tenant);
        var disabled = await factory.CreateUserAsync(tenant);
        var support = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.CreateRoleAsync(
            tenant.Id, [RequestsRead, RequestsWrite, RequestsApprove, ShipmentsRead, ShipmentsWrite, TripsRead, TripsWrite], Scope.All, creator, disabled, support);

        using var adminClient = await LoginAsync(admin);
        var customer = await PostAsync(adminClient, Parties, new JsonObject { ["name"] = $"Müşteri {Guid.NewGuid():N}"[..20], ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        return new Setup(tenant.Id, customer.Id, creator, disabled, support);
    }

    private static async Task ApproveAsync(HttpClient client, RecordResponse request)
    {
        var response = await client.PostAsJsonAsync($"/api/logistics/requests/{request.Id}/actions",
            new Modulix.Shared.Logistics.RunLogisticsActionRequest("approve", request.Version, null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private Task RunAsync() => factory.ScalarAsync<int>(null, LogisticsOwnerBackfillSql.AllTenants + "\nSELECT 1;");

    private async Task<Guid> CopyTripAsync(Guid tenantId, Guid sourceId, string number)
    {
        Guid id = Guid.NewGuid();
        await factory.ScalarAsync<int>(tenantId, """
            DECLARE @cols nvarchar(max) = (SELECT STRING_AGG(CAST(QUOTENAME(name) AS nvarchar(max)), N',') FROM sys.columns
                WHERE object_id = OBJECT_ID(N'[logistics].[Trips]') AND name NOT IN (N'Id', N'Number') AND is_computed = 0 AND system_type_id <> 189);
            DECLARE @sql nvarchar(max) = N'INSERT INTO [logistics].[Trips] ([Id],[Number],' + @cols + N') SELECT @newId, @number,' + @cols
                + N' FROM [logistics].[Trips] WHERE [Id] = @srcId AND [TenantId] = @tenant';
            EXEC sys.sp_executesql @sql, N'@newId uniqueidentifier, @number varchar(30), @srcId uniqueidentifier, @tenant uniqueidentifier',
                @newId = @newId, @number = @number, @srcId = @srcId, @tenant = @tenant;
            SELECT 1;
            """, ("@newId", id), ("@number", number), ("@srcId", sourceId), ("@tenant", tenantId));
        return id;
    }

    private Task AuditAsync(Guid tenantId, Guid recordId, Guid userId, int minutesAgo = 5) =>
        factory.ScalarAsync<int>(tenantId,
            "INSERT INTO [core].[AuditLog] ([Id],[TenantId],[UserId],[EntityKey],[RecordId],[Action],[Changes],[Source],[OccurredAt]) " +
            "VALUES (NEWID(), @t, @u, N'logistics.trip', @r, 1, N'{}', 1, DATEADD(minute, -@m, SYSDATETIMEOFFSET())); SELECT 1;",
            ("@t", tenantId), ("@u", userId), ("@r", recordId), ("@m", minutesAgo));

    private Task<Guid?> OwnerAsync(Guid tenantId, string table, Guid id) =>
        ReadGuidAsync(tenantId, $"SELECT CONVERT(nvarchar(36), [OwnerId]) FROM [logistics].[{table}] WHERE [Id] = @id", id);

    private Task<Guid?> ShipmentOwnerAsync(Guid tenantId, Guid requestId) =>
        ReadGuidAsync(tenantId, "SELECT CONVERT(nvarchar(36), [OwnerId]) FROM [logistics].[Shipments] WHERE [RequestId] = @id", requestId);

    private async Task<Guid?> ReadGuidAsync(Guid tenantId, string sql, Guid id) =>
        await factory.ScalarAsync<string>(tenantId, sql, ("@id", id)) is { } text ? Guid.Parse(text) : null;

    private static string Tomorrow => DateTime.UtcNow.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static JsonObject Request(Guid customer) => new()
    {
        ["customerPartyId"] = customer.ToString(), ["pickupCity"] = "Ankara", ["deliveryCity"] = "İzmir", ["pickupDate"] = Tomorrow, ["cargoDescription"] = "24 palet",
    };

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = factory.CreateBrowserClient();
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<RecordResponse> PostAsync(HttpClient client, string url, JsonObject values)
    {
        var response = await client.PostAsJsonAsync(url, new RecordWriteRequest(values));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }
}
