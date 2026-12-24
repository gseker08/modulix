using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Tenancy;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;
using Modulix.Shared.Settings;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// Takvim eşitleme bağlantısı (sahte Google): bağlan/durum/kes, OAuth durumu (bozuk, süresi geçmiş, yeniden kullanılan, başkasının), eksik izin,
/// ayar ve yapılandırma, tenant izolasyonu, yetki ve belirtecin sızmaması.
/// </summary>
public sealed class CrmCalendarSyncTests : IClassFixture<ModulixApiFactory>
{
    private const string Sync = "/api/crm/calendar-sync";
    private const string Connect = "/api/crm/calendar-sync/connect/google";
    private const string Complete = "/api/crm/calendar-sync/connect/google/complete";
    private const string Records = "/api/records/crm.calendar-connection";
    private const string SettingKey = "crm.calendar-sync.enabled";
    private const string PublicAddress = "https://app.modulix.test";

    private static readonly FakeGoogle Google = new();

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public CrmCalendarSyncTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.SharedHost("calendar-sync", builder =>
        {
            builder.UseSetting("App:PublicUrl", PublicAddress);
            builder.UseSetting("CalendarSync:Google:ClientId", "test-client");
            builder.UseSetting("CalendarSync:Google:ClientSecret", "test-secret");
            builder.ConfigureTestServices(services =>
                services.AddHttpClient("crm.google-calendar").ConfigurePrimaryHttpMessageHandler(() => new ForwardingHandler(Google)));
        });
    }

    // ---- Mutlu yol ----

    [Fact]
    public async Task Connect_status_disconnect_and_reconnect()
    {
        var (tenant, _, client) = await StartAsync();

        var before = (await client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!;
        Assert.True(before.Enabled);
        Assert.True(before.Configured);
        Assert.False(before.Connected);

        var (url, state) = await BeginAsync(client);
        var query = QueryHelpers.ParseQuery(url.Query);
        Assert.Equal("accounts.google.com", url.Host);
        Assert.Equal($"{PublicAddress}/crm/takvim-esitleme/donus", query["redirect_uri"].ToString());
        Assert.Equal("https://www.googleapis.com/auth/calendar.events openid email", query["scope"].ToString());
        Assert.Equal("offline", query["access_type"].ToString());
        Assert.Equal("consent", query["prompt"].ToString());
        Assert.Equal("S256", query["code_challenge_method"].ToString());

        string code = NewCode("ok");
        var response = await CompleteAsync(client, code, state);
        string body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        Assert.DoesNotContain("refresh-" + code, body, StringComparison.Ordinal);

        // PKCE: belirteç isteğindeki doğrulayıcı, adresteki özetle eşleşir.
        string verifier = Google.Exchanges[code]["code_verifier"];
        Assert.Equal(query["code_challenge"].ToString(), WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));

        var connected = (await client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!;
        Assert.True(connected.Connected);
        Assert.Equal("google", connected.Provider);
        Assert.Equal("kisi@example.com", connected.AccountEmail);
        Assert.False(connected.NeedsReconnect);

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Sync)).StatusCode);
        Assert.False((await client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.Connected);
        // Google'da izin geri alınmaz; belirteç Modulix'ten silinir.
        Assert.Empty(Google.Revoked);
        Assert.Equal(0, await StoredTokenCountAsync(tenant.Id));
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Sync)).StatusCode);

        await ConnectAsync(client);
        Assert.True((await client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.Connected);
    }

    // ---- Hata ve doğrulama ----

    [Fact]
    public async Task Broken_expired_and_reused_states_are_rejected()
    {
        var (tenant, user, client) = await StartAsync();

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CompleteAsync(client, NewCode("ok"), "bozuk-durum")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CompleteAsync(client, NewCode("ok"), null)).StatusCode);

        Guid membershipId;
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            membershipId = await db.Memberships.Where(m => m.TenantId == tenant.Id && m.UserId == user.Id).Select(m => m.Id).SingleAsync();
        }

        var protector = host.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("Modulix.Crm.CalendarSync.State.v1");
        string StateExpiringAt(DateTimeOffset expiresAt) => protector.Protect(JsonSerializer.Serialize(new
        {
            TenantId = tenant.Id, UserId = user.Id, MembershipId = membershipId, Provider = "google", Nonce = Guid.NewGuid(),
            ExpiresAt = expiresAt, CodeVerifier = "dogrulayici",
        }));

        var expired = await CompleteAsync(client, NewCode("ok"), StateExpiringAt(DateTimeOffset.UtcNow.AddMinutes(-1)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, expired.StatusCode);

        string state = StateExpiringAt(DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(client, NewCode("ok"), state)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Sync)).StatusCode);

        string replay = NewCode("ok");
        Assert.Equal(HttpStatusCode.Conflict, (await CompleteAsync(client, replay, state)).StatusCode);
        Assert.False(Google.Exchanges.ContainsKey(replay));
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("noscope")]
    [InlineData("norefresh")]
    public async Task Rejected_or_incomplete_consent_creates_no_connection(string kind)
    {
        var (_, _, client) = await StartAsync();
        var (_, state) = await BeginAsync(client);
        string code = NewCode(kind);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CompleteAsync(client, code, state)).StatusCode);

        Assert.False((await client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.Connected);
        Assert.Empty(Google.Revoked);
    }

    [Fact]
    public async Task Second_active_connection_is_rejected()
    {
        var (_, _, client) = await StartAsync();
        var (_, first) = await BeginAsync(client);
        var (_, second) = await BeginAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(client, NewCode("ok"), first)).StatusCode);

        string loser = NewCode("ok");
        Assert.Equal(HttpStatusCode.Conflict, (await CompleteAsync(client, loser, second)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(Connect, null)).StatusCode);
        Assert.False(Google.Exchanges.ContainsKey(loser));
    }

    [Fact]
    public async Task Disabled_setting_blocks_connecting_but_not_status_or_disconnect()
    {
        var (tenant, _, client) = await StartAsync();
        await ConnectAsync(client);
        var (_, other) = await AddUserAsync(tenant);
        var (_, pending) = await BeginAsync(other);

        await SetEnabledAsync(tenant, "false");

        Assert.Equal(HttpStatusCode.Conflict, (await other.PostAsync(Connect, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await CompleteAsync(other, NewCode("ok"), pending)).StatusCode);
        var status = (await client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!;
        Assert.False(status.Enabled);
        Assert.True(status.Connected);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Sync)).StatusCode);
    }

    [Fact]
    public async Task Missing_configuration_blocks_connecting()
    {
        var plain = factory.SharedHost("calendar-sync-unconfigured", builder => builder.UseSetting("App:PublicUrl", PublicAddress));
        var (tenant, user, _) = await StartAsync();
        using var client = await LoginAsync(user.Email!, plain);

        var status = (await client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!;
        Assert.False(status.Configured);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync(Connect, null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Sync)).StatusCode);
        Assert.NotEqual(Guid.Empty, tenant.Id);
    }

    // ---- Tenant izolasyonu ----

    [Fact]
    public async Task State_and_connection_do_not_cross_users_or_tenants()
    {
        var (tenantA, _, clientA) = await StartAsync();
        var (_, _, clientB) = await StartAsync();
        var (_, colleague) = await AddUserAsync(tenantA);
        var (_, state) = await BeginAsync(clientA);

        string code = NewCode("ok");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CompleteAsync(clientB, code, state)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CompleteAsync(colleague, code, state)).StatusCode);
        Assert.False(Google.Exchanges.ContainsKey(code));

        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(clientA, code, state)).StatusCode);
        foreach (HttpClient stranger in new[] { clientB, colleague })
        {
            Assert.False((await stranger.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.Connected);
            Assert.Equal(HttpStatusCode.NoContent, (await stranger.DeleteAsync(Sync)).StatusCode);
            var list = JsonNode.Parse(await stranger.GetStringAsync(Records))!;
            Assert.Empty(list["items"]!.AsArray());
        }

        Assert.True((await clientA.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.Connected);
    }

    [Fact]
    public async Task State_is_rejected_when_same_user_switches_tenant()
    {
        var tenantA = await factory.CreateTenantAsync();
        var tenantB = await factory.CreateTenantAsync();
        var user = await factory.CreateUserAsync(tenantA, tenantB);
        foreach (Tenant tenant in new[] { tenantA, tenantB })
        {
            await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
            await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, ActivitiesRead], RecordScope.All, user);
            await SetEnabledAsync(tenant, "true");
        }

        using var client = await LoginAsync(user.Email!, host);
        await SelectTenantAsync(client, tenantA);
        var (_, state) = await BeginAsync(client);

        await SelectTenantAsync(client, tenantB);
        string code = NewCode("ok");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CompleteAsync(client, code, state)).StatusCode);
        Assert.False(Google.Exchanges.ContainsKey(code));
        Assert.False((await client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.Connected);

        await SelectTenantAsync(client, tenantA);
        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(client, code, state)).StatusCode);
    }

    // ---- Yetki ----

    [Fact]
    public async Task Permission_is_required_and_generic_record_endpoint_is_closed()
    {
        var (tenant, _, client) = await StartAsync();
        var (_, noRead) = await AddUserAsync(tenant, [CompaniesRead]);
        await ConnectAsync(client);

        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.GetAsync(Sync)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.PostAsync(Connect, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CompleteAsync(noRead, NewCode("ok"), "x")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await noRead.DeleteAsync(Sync)).StatusCode);

        var create = await client.PostAsJsonAsync(Records, new RecordWriteRequest(new JsonObject()));
        Assert.Equal(HttpStatusCode.Conflict, create.StatusCode);
        var item = JsonNode.Parse(await client.GetStringAsync(Records))!["items"]!.AsArray().Single()!;
        Guid id = Guid.Parse(item["id"]!.GetValue<string>());
        long version = item["version"]!.GetValue<long>();
        Assert.Equal(HttpStatusCode.Conflict, (await client.DeleteAsync($"{Records}/{id}?version={version}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PutAsJsonAsync($"{Records}/{id}", new RecordWriteRequest(new JsonObject(), version))).StatusCode);
    }

    [Fact]
    public async Task Support_membership_cannot_connect()
    {
        var (tenant, user, client) = await StartAsync();
        var (_, state) = await BeginAsync(client);

        // Geçerli destek erişimi: istek firma bağlamını kurar, reddi bağlantı servisindeki etkin üye denetimi verir.
        using (var scope = factory.OpenScope(tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Guid membershipId = await db.Memberships.Where(m => m.TenantId == tenant.Id && m.UserId == user.Id).Select(m => m.Id).SingleAsync();
            await db.Memberships.Where(m => m.Id == membershipId)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
            db.SupportAccessGrants.Add(new SupportAccessGrant(tenant.Id, user.Id, membershipId, "Test", DateTimeOffset.UtcNow, 30));
            await db.SaveChangesAsync();
        }

        string code = NewCode("ok");
        foreach (HttpResponseMessage response in new[] { await client.PostAsync(Connect, null), await CompleteAsync(client, code, state) })
        {
            string body = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, $"{(int)response.StatusCode} {body}");
            Assert.Contains("Takvim hesabını yalnızca firmanın etkin üyeleri bağlayabilir.",
                JsonNode.Parse(body)!.ToJsonString(new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }),
                StringComparison.Ordinal);
        }

        Assert.False(Google.Exchanges.ContainsKey(code));
    }

    [Fact]
    public async Task Read_only_license_blocks_connecting()
    {
        var (tenant, _, client) = await StartAsync();
        await factory.SetEntitlementEndAsync(tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(Connect, null)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(Sync)).StatusCode);
    }

    // ---- Sızma, dışa aktarma ve silme ----

    [Fact]
    public async Task Token_is_encrypted_and_never_leaves_and_tenant_delete_removes_it()
    {
        var (tenant, _, client) = await StartAsync();
        var (_, state) = await BeginAsync(client);
        string code = NewCode("ok");
        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(client, code, state)).StatusCode);
        string token = "refresh-" + code;

        Assert.DoesNotContain(token, await client.GetStringAsync(Sync), StringComparison.Ordinal);
        string records = await client.GetStringAsync(Records);
        Assert.DoesNotContain(token, records, StringComparison.Ordinal);
        Assert.DoesNotContain("nonce", records, StringComparison.OrdinalIgnoreCase);

        Guid tenantId = tenant.Id;
        using (var scope = factory.OpenScope(tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            string stored = await db.Database.SqlQuery<string>(
                $"SELECT [ProtectedRefreshToken] AS [Value] FROM [crm].[CalendarConnections] WHERE [TenantId] = {tenantId}").SingleAsync();
            Assert.DoesNotContain(token, stored, StringComparison.Ordinal);
            int leaks = await db.Database.SqlQuery<int>(
                $"SELECT COUNT(*) AS [Value] FROM [core].[AuditLog] WHERE [TenantId] = {tenantId} AND ([Changes] LIKE {"%" + token + "%"} OR [Changes] LIKE {"%" + stored + "%"})").SingleAsync();
            Assert.Equal(0, leaks);
        }

        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(Sync)).StatusCode);
        Assert.Equal(0, await StoredTokenCountAsync(tenantId));
        using (var scope = factory.OpenScope(tenantId))
        {
            // Bağlama ve kesme denetim kaydına yazılır; neden, aynı işlemdeki olayda taşınır.
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            int audits = await db.Database.SqlQuery<int>(
                $"SELECT COUNT(*) AS [Value] FROM [core].[AuditLog] WHERE [TenantId] = {tenantId} AND [EntityKey] = {"crm.calendar-connection"}").SingleAsync();
            Assert.Equal(2, audits);
            List<string> reasons = await db.Database.SqlQuery<string>(
                $"SELECT [Reason] AS [Value] FROM [platform].[OutboxMessages] WHERE [TenantId] = {tenantId} AND [EntityKey] = {"crm.calendar-connection"}").ToListAsync();
            Assert.Equal(["crm.calendar-sync.connected", "crm.calendar-sync.disconnected"], reasons.Order(StringComparer.Ordinal));
        }

        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            await transfer.ExportAsync(tenantId, directory, CancellationToken.None);
            string exported = await File.ReadAllTextAsync(Path.Combine(directory, "crm.CalendarConnections.json"));
            Assert.Contains("kisi@example.com", exported, StringComparison.Ordinal);
            Assert.DoesNotContain("ProtectedRefreshToken", exported, StringComparison.Ordinal);
            Assert.DoesNotContain("ConnectNonce", exported, StringComparison.Ordinal);

            TenantDeleteResult deleted = await transfer.DeleteAsync(tenantId, CancellationToken.None);
            Assert.Contains(deleted.Tables, t => t.Table == "CalendarConnections" && t.Rows == 1);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    // ---- yardımcılar ----

    private async Task<(Tenant Tenant, ModulixUser User, HttpClient Client)> StartAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        var (user, client) = await AddUserAsync(tenant);
        await SetEnabledAsync(tenant, "true");
        return (tenant, user, client);
    }

    private async Task<(ModulixUser User, HttpClient Client)> AddUserAsync(Tenant tenant, string[]? permissions = null)
    {
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions ?? [CompaniesRead, ActivitiesRead], RecordScope.All, user);
        return (user, await LoginAsync(user.Email!, host));
    }

    private static async Task<HttpClient> LoginAsync(string email, WebApplicationFactory<Program> server)
    {
        var client = server.CreateClient(new WebApplicationFactoryClientOptions
        {
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = true,
            AllowAutoRedirect = false,
        });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(email, ModulixApiFactory.Password))).StatusCode);
        return client;
    }

    private static async Task SelectTenantAsync(HttpClient client, Tenant tenant)
    {
        var response = await client.PostAsJsonAsync("/api/auth/active-tenant", new SelectTenantRequest(tenant.Id));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private async Task<int> StoredTokenCountAsync(Guid tenantId)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        return await db.Database.SqlQuery<int>(
            $"SELECT COUNT(*) AS [Value] FROM [crm].[CalendarConnections] WHERE [TenantId] = {tenantId} AND [ProtectedRefreshToken] IS NOT NULL")
            .SingleAsync();
    }

    private async Task SetEnabledAsync(Tenant tenant, string value)
    {
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        using var client = await LoginAsync(admin.Email!, host);
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == SettingKey);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [SettingKey] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static async Task<(Uri Url, string State)> BeginAsync(HttpClient client)
    {
        var response = await client.PostAsync(Connect, null);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        var url = new Uri((await response.Content.ReadFromJsonAsync<CalendarSyncConnectDto>())!.AuthorizationUrl);
        return (url, QueryHelpers.ParseQuery(url.Query)["state"].ToString());
    }

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient client, string code, string? state) =>
        client.PostAsJsonAsync(Complete, new CompleteCalendarSyncRequest(code, state));

    private static async Task ConnectAsync(HttpClient client)
    {
        var (_, state) = await BeginAsync(client);
        var response = await CompleteAsync(client, NewCode("ok"), state);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    // Sahte Google'ın davranışı kodun ön ekinden belirlenir; belirteçler kodu taşır, testler birbirine karışmaz.
    private static string NewCode(string kind) => $"{kind}.{Guid.NewGuid():N}";

    private sealed class FakeGoogle
    {
        public ConcurrentDictionary<string, Dictionary<string, string>> Exchanges { get; } = new();

        public ConcurrentBag<string> Revoked { get; } = [];

        public async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request)
        {
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync())
                .ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
            if (request.RequestUri!.AbsolutePath == "/revoke")
            {
                Revoked.Add(form["token"]);
                return new HttpResponseMessage(HttpStatusCode.OK);
            }

            string code = form["code"];
            Exchanges[code] = form;
            if (code.StartsWith("denied.", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            string claims = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("""{"email":"kisi@example.com"}"""));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new Dictionary<string, string?>
                {
                    ["access_token"] = "access-" + code,
                    ["refresh_token"] = code.StartsWith("norefresh.", StringComparison.Ordinal) ? null : "refresh-" + code,
                    ["scope"] = code.StartsWith("noscope.", StringComparison.Ordinal)
                        ? "openid email"
                        : "openid email https://www.googleapis.com/auth/calendar.events",
                    ["id_token"] = $"baslik.{claims}.imza",
                }),
            };
        }
    }

    private sealed class ForwardingHandler(FakeGoogle google) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            google.HandleAsync(request);
    }
}
