using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Authorization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Shared.Auth;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Logistics.LogisticsModule.Permissions;
using Scope = Modulix.Core.Contracts.Authorization.RecordScope;

namespace Modulix.IntegrationTests;

/// <summary>
/// Müşteri takip sayfası: bağlantı üretme/iptal (oturumlu) ve herkese açık görünüm. Mutlu yol (beyaz liste yanıtı), tek tip 404
/// (bozuk, bilinmeyen, iptal, yenilenmiş, kapalı ayar, 30 gün sonrası), tenant izolasyonu, yetki ve lisans, denetim kaydı,
/// genel kayıt ucunun reddi ve hız sınırı.
/// </summary>
public class ShipmentTrackingTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private const string Requests = "/api/records/logistics.transport-request";
    private const string Shipments = "/api/records/logistics.shipment";
    private const string Links = "/api/records/logistics.tracking-link";
    private const string Parties = "/api/records/core.party";

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task Issued_link_shows_a_whitelisted_view_to_an_anonymous_client()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var shipment = await ApprovedShipmentAsync(admin, s.CustomerId);

        var issued = await IssueAsync(admin, shipment.Id);
        Assert.False(string.IsNullOrWhiteSpace(issued.Token));
        Assert.Contains(issued.Token, issued.Path);
        Assert.Contains(s.Tenant.Slug, issued.Path);

        var status = await admin.GetFromJsonAsync<TrackingLinkStatusDto>($"/api/logistics/shipments/{shipment.Id}/tracking-link");
        Assert.True(status!.Active);
        Assert.True(status.Enabled);

        using var anonymous = factory.CreateClient();
        var response = await ViewAsync(anonymous, s.Tenant.Slug, issued.Token);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);

        string[] keys = [.. JsonNode.Parse(body)!.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal)];
        Assert.Equal(new[] { "deliveredAt", "destination", "origin", "plannedDelivery", "plannedPickup", "status", "steps" }, keys);
        Assert.Equal("pending", JsonNode.Parse(body)!["status"]!.GetValue<string>());
        foreach (string forbidden in new[] { "freight", "amount", "tenantId", shipment.Id.ToString(), shipment.Id.ToString("N"), "plate", "driver" })
        {
            Assert.DoesNotContain(forbidden, body, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task Every_rejection_is_the_same_404()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var anonymous = factory.CreateClient();
        var rejections = new List<(string Case, HttpStatusCode Status, string Body)>();

        async Task Reject(string name, string? token)
        {
            var response = await ViewAsync(anonymous, s.Tenant.Slug, token);
            rejections.Add((name, response.StatusCode, await response.Content.ReadAsStringAsync()));
        }

        await Reject("null", null);
        await Reject("bozuk", "kisa/bozuk token!");
        await Reject("rastgele", RandomToken());

        var revoked = await ApprovedShipmentAsync(admin, s.CustomerId);
        var revokedToken = (await IssueAsync(admin, revoked.Id)).Token;
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/logistics/shipments/{revoked.Id}/tracking-link")).StatusCode);
        await Reject("iptal", revokedToken);
        Assert.False((await admin.GetFromJsonAsync<TrackingLinkStatusDto>($"/api/logistics/shipments/{revoked.Id}/tracking-link"))!.Active);

        var renewed = await ApprovedShipmentAsync(admin, s.CustomerId);
        var oldToken = (await IssueAsync(admin, renewed.Id)).Token;
        var newToken = (await IssueAsync(admin, renewed.Id)).Token;
        Assert.NotEqual(oldToken, newToken);
        await Reject("yenilenmiş eski", oldToken);
        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, s.Tenant.Slug, newToken)).StatusCode);

        // Kapalı ayar: üretme 409, mevcut belirteç 404; ayar açılınca yeniden 200.
        await SetSettingAsync(admin, "logistics.tracking.enabled", "false");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"/api/logistics/shipments/{renewed.Id}/tracking-link", null)).StatusCode);
        await Reject("ayar kapalı", newToken);
        await SetSettingAsync(admin, "logistics.tracking.enabled", "true");
        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, s.Tenant.Slug, newToken)).StatusCode);

        // Teslimden 29 gün sonra açık, 31 gün sonra kapalı.
        var delivered = await InTransitAsync(admin, s.CustomerId);
        var deliveredToken = (await IssueAsync(admin, delivered.Id)).Token;
        await DeliverAsync(admin, delivered);
        var open = await ViewAsync(anonymous, s.Tenant.Slug, deliveredToken);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        Assert.Equal("delivered", JsonNode.Parse(await open.Content.ReadAsStringAsync())!["status"]!.GetValue<string>());
        await SetClosedAtAsync(s.Tenant.Id, delivered.Id, DateTimeOffset.UtcNow.AddDays(-29));
        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, s.Tenant.Slug, deliveredToken)).StatusCode);
        await SetClosedAtAsync(s.Tenant.Id, delivered.Id, DateTimeOffset.UtcNow.AddDays(-31));
        await Reject("31 gün sonra", deliveredToken);

        Assert.Equal(7, rejections.Count);
        foreach (var rejection in rejections)
        {
            Assert.True(rejection.Status == HttpStatusCode.NotFound, $"{rejection.Case}: {(int)rejection.Status}");
        }

        Assert.Single(rejections.Select(r => NormalizeBody(r.Body)).Distinct());
    }

    [Fact]
    public async Task Another_tenant_cannot_use_or_manage_the_link()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        using var adminA = await LoginAsync(a.Admin);
        using var adminB = await LoginAsync(b.Admin);
        using var anonymous = factory.CreateClient();
        var shipment = await ApprovedShipmentAsync(adminA, a.CustomerId);
        var token = (await IssueAsync(adminA, shipment.Id)).Token;

        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, a.Tenant.Slug, token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ViewAsync(anonymous, b.Tenant.Slug, token)).StatusCode);

        string url = $"/api/logistics/shipments/{shipment.Id}/tracking-link";
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.PostAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await adminB.GetAsync(url)).StatusCode);

        // A'nın bağlantısı B'nin istekleriyle etkilenmedi.
        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, a.Tenant.Slug, token)).StatusCode);
    }

    [Fact]
    public async Task Permissions_and_read_only_license_are_enforced()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var reader = await LoginAsync(s.Reader);
        using var outsider = await LoginAsync(s.Outsider);
        using var anonymous = factory.CreateClient();
        var shipment = await ApprovedShipmentAsync(admin, s.CustomerId);
        string url = $"/api/logistics/shipments/{shipment.Id}/tracking-link";
        var token = (await IssueAsync(admin, shipment.Id)).Token;

        Assert.Equal(HttpStatusCode.Forbidden, (await reader.PostAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reader.DeleteAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await reader.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, s.Tenant.Slug, token)).StatusCode);

        // Salt okunur lisans: üretme 403, mevcut belirteçle okuma sürer.
        await factory.SetEntitlementEndAsync(s.Tenant.Id, "logistics", DateTimeOffset.UtcNow.AddDays(-400));
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PostAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, s.Tenant.Slug, token)).StatusCode);
    }

    [Fact]
    public async Task Issue_and_revoke_are_audited_without_the_token_or_its_hash()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var shipment = await ApprovedShipmentAsync(admin, s.CustomerId);
        var token = (await IssueAsync(admin, shipment.Id)).Token;
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/logistics/shipments/{shipment.Id}/tracking-link")).StatusCode);

        var response = await admin.GetAsync("/api/audit?entityKey=logistics.tracking-link");
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        var page = JsonSerializer.Deserialize<Modulix.Shared.Audit.AuditPageResponse>(body, new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new System.Text.Json.Serialization.JsonStringEnumConverter() } });
        Assert.True(page!.TotalCount >= 2, body);
        Assert.DoesNotContain(token, body);
        Assert.DoesNotContain(Hash(token), body);
        Assert.DoesNotContain("tokenHash", body, StringComparison.OrdinalIgnoreCase);

        // Veritabanındaki denetim kayıtları da ham belirteci ve özetini taşımaz.
        using var scope = factory.OpenScope(s.Tenant.Id);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Guid tenantId = s.Tenant.Id;
        string hash = Hash(token);
        int leaks = await db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS [Value] FROM [core].[AuditLog] WHERE [TenantId] = {tenantId} AND ([Changes] LIKE {"%" + token + "%"} OR [Changes] LIKE {"%" + hash + "%"})").SingleAsync();
        Assert.Equal(0, leaks);
    }

    [Fact]
    public async Task Generic_record_endpoint_cannot_create_or_delete_links_and_hides_the_hash()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        var shipment = await ApprovedShipmentAsync(admin, s.CustomerId);
        var token = (await IssueAsync(admin, shipment.Id)).Token;

        var create = await admin.PostAsJsonAsync(Links, new RecordWriteRequest(new JsonObject { ["shipmentId"] = shipment.Id.ToString() }));
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);

        var listResponse = await admin.GetAsync($"{Links}?shipmentId={shipment.Id}");
        string list = await listResponse.Content.ReadAsStringAsync();
        Assert.True(listResponse.StatusCode == HttpStatusCode.OK, list);
        Assert.DoesNotContain("tokenHash", list, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Hash(token), list);
        Assert.DoesNotContain(token, list);

        var items = JsonNode.Parse(list)!["items"]!.AsArray();
        var link = items.Single()!;
        Guid linkId = Guid.Parse(link["id"]!.GetValue<string>());
        long version = link["version"]!.GetValue<long>();
        var delete = await admin.DeleteAsync($"{Links}/{linkId}?version={version}");
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);

        var update = await admin.PutAsJsonAsync($"{Links}/{linkId}", new RecordWriteRequest(new JsonObject(), version));
        Assert.Equal(HttpStatusCode.Conflict, update.StatusCode);

        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, s.Tenant.Slug, token)).StatusCode);
    }

    [Fact]
    public async Task Public_view_is_rate_limited()
    {
        using var limited = factory.WithWebHostBuilder(builder => builder.UseSetting("LogisticsTrackingPublic:RateLimitPerMinute", "2"));
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        using var client = limited.CreateClient();

        var statuses = new List<HttpStatusCode>();
        for (int i = 0; i < 4; i++)
        {
            statuses.Add((await ViewAsync(client, tenant.Slug, RandomToken())).StatusCode);
        }

        Assert.Equal(2, statuses.Count(x => x == HttpStatusCode.NotFound));
        Assert.Equal(2, statuses.Count(x => x == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task Disabled_logistics_module_gives_the_same_404()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var anonymous = factory.CreateClient();
        var shipment = await ApprovedShipmentAsync(admin, s.CustomerId);
        var token = (await IssueAsync(admin, shipment.Id)).Token;
        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, s.Tenant.Slug, token)).StatusCode);

        var reference = await ViewAsync(anonymous, s.Tenant.Slug, RandomToken());
        await factory.SetModuleAsync(s.Tenant.Id, "logistics", enabled: false);
        var response = await ViewAsync(anonymous, s.Tenant.Slug, token);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(NormalizeBody(await reference.Content.ReadAsStringAsync()), NormalizeBody(await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task Cancelled_shipment_stays_visible_for_30_days_after_the_cancellation()
    {
        var s = await SetUpAsync();
        using var admin = await LoginAsync(s.Admin);
        using var anonymous = factory.CreateClient();
        var shipment = await ApprovedShipmentAsync(admin, s.CustomerId);
        var token = (await IssueAsync(admin, shipment.Id)).Token;

        var cancel = await admin.PostAsJsonAsync($"/api/logistics/shipments/{shipment.Id}/actions",
            new RunLogisticsActionRequest("cancel", shipment.Version, "Müşteri vazgeçti"));
        Assert.True(cancel.IsSuccessStatusCode, await cancel.Content.ReadAsStringAsync());

        var open = await ViewAsync(anonymous, s.Tenant.Slug, token);
        Assert.Equal(HttpStatusCode.OK, open.StatusCode);
        Assert.Equal("cancelled", JsonNode.Parse(await open.Content.ReadAsStringAsync())!["status"]!.GetValue<string>());

        // Teslim kanıtı yok: kapanış anı sevkiyatın son güncellenme zamanıdır.
        DateTimeOffset old = DateTimeOffset.UtcNow.AddDays(-31);
        Guid tenantId = s.Tenant.Id;
        using (var scope = factory.OpenScope(tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            int rows = await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE [logistics].[Shipments] SET [UpdatedAt] = {old} WHERE [Id] = {shipment.Id} AND [TenantId] = {tenantId}");
            Assert.Equal(1, rows);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await ViewAsync(anonymous, s.Tenant.Slug, token)).StatusCode);
    }

    [Fact]
    public async Task User_of_another_company_cannot_manage_the_link()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var company = await factory.CreateCompanyAsync(tenant.Id, "Ana Şirket", isDefault: true);
        var second = await factory.CreateCompanyAsync(tenant.Id, "İkinci Şirket");
        var admin = await factory.CreateUserAsync(tenant);
        var userA = await factory.CreateUserAsync(tenant);
        var userB = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(userA.Id, tenant.Id), company.Id);
        await factory.AssignCompanyAsync(tenant.Id, await factory.GetMembershipIdAsync(userB.Id, tenant.Id), second.Id);
        string[] permissions = [RequestsRead, RequestsWrite, RequestsApprove, ShipmentsRead, ShipmentsWrite];
        await factory.CreateRoleAsync(tenant.Id, permissions, Scope.All, userA, userB);

        using var adminClient = await LoginAsync(admin);
        var customer = await PostAsync(adminClient, Parties, new JsonObject { ["name"] = $"Müşteri {Guid.NewGuid():N}"[..20], ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        using var a = await LoginAsync(userA);
        using var b = await LoginAsync(userB);
        var shipment = await ApprovedShipmentAsync(a, customer.Id);
        var token = (await IssueAsync(a, shipment.Id)).Token;
        using var anonymous = factory.CreateClient();

        string url = $"/api/logistics/shipments/{shipment.Id}/tracking-link";
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.PostAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.DeleteAsync(url)).StatusCode);

        // A'nın bağlantısı etkilenmedi.
        Assert.True((await a.GetFromJsonAsync<TrackingLinkStatusDto>(url))!.Active);
        Assert.Equal(HttpStatusCode.OK, (await ViewAsync(anonymous, tenant.Slug, token)).StatusCode);
    }

    [Fact]
    public async Task Oversized_public_body_is_rejected_with_413()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        using var anonymous = factory.CreateClient();

        var response = await ViewAsync(anonymous, tenant.Slug, new string('a', 5 * 1024));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
    }

    // --- yardımcılar ---

    private sealed record Setup(Tenant Tenant, Guid CustomerId, ModulixUser Admin, ModulixUser Reader, ModulixUser Outsider)
    {
        public Guid TenantId => Tenant.Id;
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, "logistics", enabled: true);
        await factory.SetModuleAsync(tenant.Id, "crm", enabled: true);
        var admin = await factory.CreateUserAsync(tenant);
        var reader = await factory.CreateUserAsync(tenant);
        var outsider = await factory.CreateUserAsync(tenant);
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var roles = scope.ServiceProvider.GetRequiredService<IRoleService>();
            var system = await roles.EnsureSystemRoleAsync(CancellationToken.None);
            Assert.True(await roles.SetMembershipRolesAsync(await factory.GetMembershipIdAsync(admin.Id, tenant.Id), [system.Id], CancellationToken.None));
        }

        await factory.CreateRoleAsync(tenant.Id, [ShipmentsRead], Scope.All, reader);
        await factory.CreateRoleAsync(tenant.Id, [DriversRead, DriversWrite], Scope.All, outsider);

        using var adminClient = await LoginAsync(admin);
        var customer = await PostAsync(adminClient, Parties, new JsonObject { ["name"] = $"Müşteri {Guid.NewGuid():N}"[..20], ["taxNumber"] = Guid.NewGuid().ToString("N")[..10] });
        return new Setup(tenant, customer.Id, admin, reader, outsider);
    }

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string RandomToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    // İzleme kimliği gibi istek başına değişen alanlar karşılaştırmadan çıkarılır.
    private static string NormalizeBody(string body)
    {
        var node = JsonNode.Parse(body)!.AsObject();
        node.Remove("traceId");
        return node.ToJsonString();
    }

    private static Task<HttpResponseMessage> ViewAsync(HttpClient client, string slug, string? token) =>
        client.PostAsJsonAsync($"/api/public/logistics-tracking/{slug}/view", new TrackingViewRequest(token));

    private static async Task<TrackingLinkIssuedDto> IssueAsync(HttpClient admin, Guid shipmentId)
    {
        var response = await admin.PostAsync($"/api/logistics/shipments/{shipmentId}/tracking-link", null);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<TrackingLinkIssuedDto>())!;
    }

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    // Kapanış anı: son teslim kanıtının zamanı; kanıtı doğrudan veritabanında geriye çekeriz.
    private async Task SetClosedAtAsync(Guid tenantId, Guid shipmentId, DateTimeOffset closedAt)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        int rows = await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE [logistics].[DeliveryProofs] SET [ReceivedAt] = {closedAt} WHERE [ShipmentId] = {shipmentId} AND [TenantId] = {tenantId}");
        Assert.True(rows >= 1);
    }

    private static async Task<RecordResponse> ApprovedShipmentAsync(HttpClient manager, Guid customerId)
    {
        var request = await PostAsync(manager, Requests, new JsonObject
        {
            ["customerPartyId"] = customerId.ToString(),
            ["pickupCity"] = "Ankara",
            ["deliveryCity"] = "İzmir",
            ["pickupDate"] = Iso(Today.AddDays(1)),
            ["cargoDescription"] = "24 palet gıda",
            ["weightKg"] = 12_000,
        });
        var approved = await ActAsync(manager, "requests", request, "approve");
        var shipment = await manager.GetFromJsonAsync<RecordResponse>($"{Shipments}/{approved.Values["shipmentId"]!.GetValue<string>()}");
        return shipment!;
    }

    private static async Task<RecordResponse> InTransitAsync(HttpClient manager, Guid customerId)
    {
        var shipment = await ApprovedShipmentAsync(manager, customerId);
        var trip = await PostAsync(manager, "/api/records/logistics.trip", new JsonObject { ["plannedStart"] = Iso(Today.AddDays(1)) });
        var assigned = await manager.PostAsJsonAsync($"/api/logistics/trips/{trip.Id}/shipments", new AssignShipmentRequest(shipment.Id));
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        shipment = (await assigned.Content.ReadFromJsonAsync<RecordResponse>())!;
        return await ActAsync(manager, "shipments", await ActAsync(manager, "shipments", shipment, "startLoading"), "depart");
    }

    private static async Task DeliverAsync(HttpClient client, RecordResponse shipment)
    {
        var request = new RecordDeliveryRequest(shipment.Version, "delivered", "Ali Yılmaz", false, false, null, null);
        var response = await client.PostAsJsonAsync($"/api/logistics/shipments/{shipment.Id}/delivery", request);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
    }

    private static async Task<RecordResponse> ActAsync(HttpClient client, string kind, RecordResponse record, string action)
    {
        var response = await client.PostAsJsonAsync($"/api/logistics/{kind}/{record.Id}/actions", new RunLogisticsActionRequest(action, record.Version, null));
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{action}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<RecordResponse>())!;
    }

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
