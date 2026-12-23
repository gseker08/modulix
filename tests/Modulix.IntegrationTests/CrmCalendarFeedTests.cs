using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Takvim aboneliği (ICS): oturumlu bağlantı yönetimi ve herkese açık akış. Mutlu yol, kapsam (yalnız sorumlu olunan, iptal edilmemiş),
/// özel aktivite gizliliği, tek tip 404, yenileme/iptal, süre, pasif üye, ayar, tenant izolasyonu, yetki, özet saklama, hız sınırı ve lisans.
/// </summary>
public sealed class CrmCalendarFeedTests : IClassFixture<ModulixApiFactory>
{
    private const string Feed = "/api/crm/calendar-feed";
    private const string FeedRecords = "/api/records/crm.calendar-feed";
    private const string SettingKey = "crm.calendar-feed.enabled";

    private static readonly string[] Everything = [CompaniesRead, ActivitiesRead, ActivitiesWrite, ActivitiesAssign];

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public CrmCalendarFeedTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.SharedHost("public-url", builder => builder.UseSetting("App:PublicUrl", "https://app.modulix.test"));
    }

    // ---- 1, 4. Mutlu yol, kapsam, gizlilik, iptal ----

    [Fact]
    public async Task Feed_contains_only_own_active_activities_and_hides_private_details()
    {
        var (tenant, user, client) = await StartAsync();
        var (other, _) = await AddUserAsync(tenant);
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(1);

        await CreateAsync(client, "Satış toplantısı", user.Id, start, location: "Ankara ofis", notes: "GIZLI-NOT-METNI");
        await CreateAsync(client, "Başkasının toplantısı", other.Id, start);
        await CreateAsync(client, "Doktor randevusu", user.Id, start.AddHours(2), location: "ozel-konum", isPrivate: true);
        var cancelled = await CreateAsync(client, "İptal edilen toplantı", user.Id, start.AddHours(4));
        var cancelResponse = await client.PostAsJsonAsync($"/api/crm/activities/{cancelled.Id}/cancel", new ActivityReasonRequest(cancelled.Version, "Vazgeçildi"));
        Assert.Equal(HttpStatusCode.OK, cancelResponse.StatusCode);
        await CreateAsync(client, "Çok eski toplantı", user.Id, DateTimeOffset.UtcNow.AddDays(-90));

        var issued = await IssueAsync(client);
        using var anonymous = host.CreateClient();
        var response = await anonymous.GetAsync(PathOf(issued));
        string ics = await response.Content.ReadAsStringAsync();

        Assert.True(response.StatusCode == HttpStatusCode.OK, ics);
        Assert.Equal("text/calendar", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Contains("BEGIN:VCALENDAR", ics, StringComparison.Ordinal);
        Assert.Contains("Satış toplantısı", ics, StringComparison.Ordinal);
        Assert.Contains("Ankara ofis", ics, StringComparison.Ordinal);
        Assert.DoesNotContain("Başkasının toplantısı", ics, StringComparison.Ordinal);
        Assert.DoesNotContain("İptal edilen", ics, StringComparison.Ordinal);
        Assert.DoesNotContain("Çok eski", ics, StringComparison.Ordinal);
        Assert.DoesNotContain("GIZLI-NOT-METNI", ics, StringComparison.Ordinal);

        // Özel aktivite: konu ve konum yok, yalnız "Meşgul".
        Assert.DoesNotContain("Doktor randevusu", ics, StringComparison.Ordinal);
        Assert.DoesNotContain("ozel-konum", ics, StringComparison.Ordinal);
        Assert.Contains("Meşgul", ics, StringComparison.Ordinal);
    }

    // ---- 5. Tek tip 404 ----

    [Fact]
    public async Task Invalid_tokens_and_missing_extension_give_the_same_empty_404()
    {
        var (tenant, _, client) = await StartAsync();
        var issued = await IssueAsync(client);
        string token = TokenOf(issued);
        using var anonymous = host.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(PathOf(issued))).StatusCode);

        string[] paths =
        [
            $"/api/public/crm-calendar/{tenant.Id:N}/{RandomToken()}.ics",
            $"/api/public/crm-calendar/{tenant.Id:N}/kisa-bozuk!.ics",
            $"/api/public/crm-calendar/{tenant.Id:N}/{token}",
            $"/api/public/crm-calendar/{tenant.Id:N}/{token}.txt",
            $"/api/public/crm-calendar/{Guid.NewGuid():N}/{token}.ics",
            $"/api/public/crm-calendar/bozuk-tenant/{token}.ics",
        ];
        var bodies = new List<string>();
        foreach (string path in paths)
        {
            var response = await anonymous.GetAsync(path);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{path}: {(int)response.StatusCode}");
            bodies.Add(NormalizeBody(await response.Content.ReadAsStringAsync()));
        }

        // Geçersiz belirteç, bilinmeyen firma ve bozuk biçim aynı gövdeyi verir (ayırt edilemez).
        Assert.Single(bodies.Distinct());
    }

    // ---- 6. İptal ve yenileme ----

    [Fact]
    public async Task Revoke_and_renew_make_the_old_address_stop_working()
    {
        var (_, _, client) = await StartAsync();
        using var anonymous = host.CreateClient();

        var first = await IssueAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(PathOf(first))).StatusCode);
        var status = (await client.GetFromJsonAsync<CalendarFeedStatusDto>(Feed))!;
        Assert.True(status.Enabled);
        Assert.True(status.Active);
        Assert.NotNull(status.ExpiresAt);

        var second = await IssueAsync(client);
        Assert.NotEqual(PathOf(first), PathOf(second));
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(PathOf(first))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(PathOf(second))).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Feed)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(PathOf(second))).StatusCode);
        Assert.False((await client.GetFromJsonAsync<CalendarFeedStatusDto>(Feed))!.Active);

        // Etkin bağlantı yokken iptal zararsızdır.
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Feed)).StatusCode);
    }

    // ---- 7, 8. Süre ve pasif üye ----

    [Fact]
    public async Task Expired_feed_and_disabled_member_give_404()
    {
        var (tenant, _, client) = await StartAsync();
        var (member, memberClient) = await AddUserAsync(tenant);
        using var anonymous = host.CreateClient();

        var expiring = await IssueAsync(client);
        var memberFeed = await IssueAsync(memberClient);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(PathOf(memberFeed))).StatusCode);

        await factory.DisableMembershipAsync(member.Id, tenant.Id);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(PathOf(memberFeed))).StatusCode);

        Guid tenantId = tenant.Id;
        using (var scope = factory.OpenScope(tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            DateTimeOffset past = DateTimeOffset.UtcNow.AddDays(-1);
            int rows = await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [crm].[CalendarFeeds] SET [ExpiresAt] = {past} WHERE [TenantId] = {tenantId}");
            Assert.True(rows >= 1);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(PathOf(expiring))).StatusCode);
        Assert.False((await client.GetFromJsonAsync<CalendarFeedStatusDto>(Feed))!.Active);
    }

    [Fact]
    public async Task Revoked_read_permission_stops_the_feed_until_it_is_granted_again()
    {
        var (tenant, user, client) = await StartAsync();
        using var anonymous = host.CreateClient();
        var issued = await IssueAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(PathOf(issued))).StatusCode);

        // Üyelik etkin kalır; yalnız aktivite okuma izni geri alınır.
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead], RecordScope.All, user);
        var denied = await anonymous.GetAsync(PathOf(issued));
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        var unknown = await anonymous.GetAsync($"/api/public/crm-calendar/{tenant.Id:N}/{RandomToken()}.ics");
        Assert.Equal(NormalizeBody(await unknown.Content.ReadAsStringAsync()), NormalizeBody(await denied.Content.ReadAsStringAsync()));

        await factory.CreateRoleAsync(tenant.Id, Everything, RecordScope.All, user);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(PathOf(issued))).StatusCode);
    }

    // ---- 9. Ayar kapalı ----

    [Fact]
    public async Task Disabled_setting_blocks_issue_and_public_feed_and_is_reported_in_status()
    {
        var (tenant, _, client) = await StartAsync();
        using var anonymous = host.CreateClient();
        var issued = await IssueAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(PathOf(issued))).StatusCode);

        var adminUser = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, adminUser);
        using var admin = await LoginAsync(adminUser.Email!);
        await SetSettingAsync(admin, SettingKey, "false");
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync(PathOf(issued))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(Feed, null)).StatusCode);
        Assert.False((await client.GetFromJsonAsync<CalendarFeedStatusDto>(Feed))!.Enabled);

        await SetSettingAsync(admin, SettingKey, "true");
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(PathOf(issued))).StatusCode);
        Assert.True((await client.GetFromJsonAsync<CalendarFeedStatusDto>(Feed))!.Enabled);
        Assert.NotEqual(Guid.Empty, tenant.Id);
    }

    // ---- 10. Tenant izolasyonu ----

    [Fact]
    public async Task Another_tenant_cannot_use_or_see_the_feed()
    {
        var (tenantA, _, clientA) = await StartAsync();
        var (tenantB, _, clientB) = await StartAsync();
        using var anonymous = host.CreateClient();
        var issued = await IssueAsync(clientA);
        string token = TokenOf(issued);

        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(PathOf(issued))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync($"/api/public/crm-calendar/{tenantB.Id:N}/{token}.ics")).StatusCode);

        var statusB = (await clientB.GetFromJsonAsync<CalendarFeedStatusDto>(Feed))!;
        Assert.False(statusB.Active);
        Assert.Null(statusB.ExpiresAt);

        // B'nin iptali A'nın bağlantısını etkilemez.
        Assert.Equal(HttpStatusCode.NoContent, (await clientB.DeleteAsync(Feed)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(PathOf(issued))).StatusCode);
        Assert.NotEqual(tenantA.Id, tenantB.Id);
    }

    // ---- 11. Yetki ----

    [Fact]
    public async Task Permission_is_required_and_generic_record_endpoint_is_closed()
    {
        var (tenant, user, client) = await StartAsync();
        var (_, noRead) = await AddUserAsync(tenant, [CompaniesRead]);
        var (_, reader) = await AddUserAsync(tenant);
        await IssueAsync(client);

        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.PostAsync(Feed, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.GetAsync(Feed)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.DeleteAsync(Feed)).StatusCode);

        // Genel kayıt ucundan oluşturma, güncelleme ve silme kapalıdır.
        var create = await client.PostAsJsonAsync(FeedRecords, new RecordWriteRequest(new JsonObject()));
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);

        var listResponse = await client.GetAsync(FeedRecords);
        string list = await listResponse.Content.ReadAsStringAsync();
        Assert.True(listResponse.StatusCode == HttpStatusCode.OK, list);
        Assert.DoesNotContain("tokenHash", list, StringComparison.OrdinalIgnoreCase);
        var item = JsonNode.Parse(list)!["items"]!.AsArray().Single()!;
        Guid id = Guid.Parse(item["id"]!.GetValue<string>());
        long version = item["version"]!.GetValue<long>();
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{FeedRecords}/{id}?version={version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{FeedRecords}/{id}", new RecordWriteRequest(new JsonObject(), version))).StatusCode);

        // Başka kullanıcının satırı listelenmez ve bağlantısı etkilenmez.
        var otherList = await reader.GetAsync(FeedRecords);
        string otherBody = await otherList.Content.ReadAsStringAsync();
        Assert.True(otherList.StatusCode == HttpStatusCode.OK, otherBody);
        Assert.Empty(JsonNode.Parse(otherBody)!["items"]!.AsArray());
        Assert.NotEqual(Guid.Empty, user.Id);
        Assert.True((await client.GetFromJsonAsync<CalendarFeedStatusDto>(Feed))!.Active);
    }

    // ---- 12. Özet saklama ----

    [Fact]
    public async Task Only_a_hash_of_the_token_is_stored()
    {
        var (tenant, _, client) = await StartAsync();
        var issued = await IssueAsync(client);
        string token = TokenOf(issued);

        Guid tenantId = tenant.Id;
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        string hash = await db.Database.SqlQuery<string>(
            $"SELECT TOP 1 [TokenHash] AS [Value] FROM [crm].[CalendarFeeds] WHERE [TenantId] = {tenantId} AND [RevokedAt] IS NULL").SingleAsync();
        Assert.Equal(64, hash.Trim().Length);
        Assert.NotEqual(token, hash.Trim());
        Assert.DoesNotContain(token, hash, StringComparison.Ordinal);

        int leaks = await db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS [Value] FROM [core].[AuditLog] WHERE [TenantId] = {tenantId} AND [Changes] LIKE {"%" + token + "%"}").SingleAsync();
        Assert.Equal(0, leaks);
    }

    // ---- 13. Hız sınırı ----

    [Fact]
    public async Task Public_feed_is_rate_limited()
    {
        using var limited = factory.WithWebHostBuilder(builder => builder.UseSetting("CrmCalendarPublic:RateLimitPerMinute", "2"));
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        using var client = limited.CreateClient();

        var statuses = new List<HttpStatusCode>();
        for (int i = 0; i < 4; i++)
        {
            statuses.Add((await client.GetAsync($"/api/public/crm-calendar/{tenant.Id:N}/{RandomToken()}.ics")).StatusCode);
        }

        Assert.Equal(2, statuses.Count(x => x == HttpStatusCode.NotFound));
        Assert.Equal(2, statuses.Count(x => x == HttpStatusCode.TooManyRequests));
    }

    // ---- 14. Salt okunur lisans ----

    [Fact]
    public async Task Read_only_license_keeps_the_feed_but_blocks_issuing()
    {
        var (tenant, _, client) = await StartAsync();
        using var anonymous = host.CreateClient();
        var issued = await IssueAsync(client);

        await factory.SetEntitlementEndAsync(tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(Feed, null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync(PathOf(issued))).StatusCode);
    }

    // ---- yardımcılar ----

    private async Task<(Tenant Tenant, ModulixUser User, HttpClient Client)> StartAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, Everything, RecordScope.All, user);
        return (tenant, user, await LoginAsync(user.Email!));
    }

    private async Task<(ModulixUser User, HttpClient Client)> AddUserAsync(Tenant tenant, string[]? permissions = null)
    {
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions ?? Everything, RecordScope.All, user);
        return (user, await LoginAsync(user.Email!));
    }

    private async Task<HttpClient> LoginAsync(string email)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private static async Task<ActivityDto> CreateAsync(
        HttpClient client, string subject, Guid ownerId, DateTimeOffset startAt, string? location = null, string? notes = null, bool isPrivate = false)
    {
        var response = await client.PostAsJsonAsync("/api/crm/activities", new SaveActivityRequest(
            subject, Type: ActivityType.Meeting, Notes: notes, OwnerId: ownerId, StartAt: startAt, EndAt: startAt.AddHours(1),
            TimeZone: "Europe/Istanbul", Location: location, IsPrivate: isPrivate));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ActivityDto>())!;
    }

    private static async Task<CalendarFeedIssuedDto> IssueAsync(HttpClient client)
    {
        var response = await client.PostAsync(Feed, null);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<CalendarFeedIssuedDto>())!;
    }

    // Adresin host kısmı atılır; yol + sorgu test istemcisinden çağrılır.
    private static string PathOf(CalendarFeedIssuedDto issued)
    {
        var uri = new Uri(issued.Url);
        return uri.PathAndQuery;
    }

    private static string TokenOf(CalendarFeedIssuedDto issued)
    {
        string file = PathOf(issued).Split('/')[^1];
        return file[..^".ics".Length];
    }

    // İzleme kimliği gibi istek başına değişen alanlar karşılaştırmadan çıkarılır.
    private static string NormalizeBody(string body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return string.Empty;
        }

        var node = JsonNode.Parse(body)!.AsObject();
        node.Remove("traceId");
        return node.ToJsonString();
    }

    private static string RandomToken() =>
        Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task SetSettingAsync(HttpClient client, string key, string value)
    {
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }
}
