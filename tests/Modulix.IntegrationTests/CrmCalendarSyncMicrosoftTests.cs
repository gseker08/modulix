using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Api.Jobs;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Platform;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Modules.Crm;
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Jobs = Modulix.IntegrationTests.CrmCalendarSyncJobTests;

namespace Modulix.IntegrationTests;

/// <summary>
/// CRM -> Outlook takvim eşitleme (sahte Microsoft, zamanlayıcı kapalı): bağlanma, ekleme/yama/silme, kopyasız ekleme, dönen belirteç,
/// hata sonuçları, sağlayıcılar arası kurallar, tenant izolasyonu, yetki ve belirtecin sızmaması.
/// </summary>
public sealed class CrmCalendarSyncMicrosoftTests : IClassFixture<ModulixApiFactory>
{
    private const string Job = "crm.calendar-sync";
    private const string Sync = "/api/crm/calendar-sync";
    private const string Prefer = "IdType=\"ImmutableId\"";

    private static readonly FakeMicrosoft Microsoft365 = new();
    private static readonly Jobs.FakeGoogle Google = new();

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public CrmCalendarSyncMicrosoftTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.SharedHost("calendar-sync-microsoft", builder =>
        {
            builder.UseSetting("App:PublicUrl", "https://app.modulix.test");
            builder.UseSetting("CalendarSync:Google:ClientId", "test-client");
            builder.UseSetting("CalendarSync:Google:ClientSecret", "test-secret");
            builder.UseSetting("CalendarSync:Microsoft:ClientId", "ms-client");
            builder.UseSetting("CalendarSync:Microsoft:ClientSecret", "ms-secret");
            builder.ConfigureTestServices(services =>
            {
                services.AddHttpClient("crm.google-calendar").ConfigurePrimaryHttpMessageHandler(() => new Jobs.ForwardingHandler(Google));
                services.AddHttpClient("crm.microsoft-calendar").ConfigurePrimaryHttpMessageHandler(() => new MicrosoftHandler(Microsoft365));
            });
        });
    }

    // ---- Mutlu yol ----

    [Fact]
    public async Task Connect_reports_microsoft_provider()
    {
        var env = await StartAsync();

        CalendarSyncStatusDto status = await StatusAsync(env.Client);

        Assert.True(status.Connected);
        Assert.Equal("microsoft", status.Provider);
        Assert.Equal("kisi@example.com", status.AccountEmail);
        Assert.Equal(["google", "microsoft"], status.Providers!.Where(p => p.Configured).Select(p => p.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Inserts_patches_and_deletes_events_and_second_run_is_quiet()
    {
        var env = await StartAsync();
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(2);
        ActivityDto meeting = await CreateAsync(env, "Açık toplantı", start);
        ActivityDto secret = await CreateAsync(env, "Doktor", start.AddHours(2), isPrivate: true);
        ActivityDto allDay = await CreateAsync(env, "Fuar", start.AddHours(4));
        ActivityDto cancelled = await CreateAsync(env, "İptal olacak", start.AddHours(6));
        DateOnly day = DateOnly.FromDateTime(start.UtcDateTime);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [IsAllDay] = 1, [StartDate] = {day}, [EndDate] = {day.AddDays(1)} WHERE [Id] = {allDay.Id}");

        await RunAsync(env.Tenant.Id);

        Assert.Equal(4, env.Events.Count);
        Assert.Equal(4, env.Count("GET"));
        Assert.Equal(4, env.Count("POST"));
        Assert.All(env.Requests, r => Assert.Equal(Prefer, r.Prefer));
        Assert.All(env.Requests.Where(r => r.Method == "POST"), r =>
        {
            JsonNode body = JsonNode.Parse(r.Body)!;
            Assert.False(string.IsNullOrEmpty(body["transactionId"]!.GetValue<string>()));
            Assert.Equal(body["transactionId"]!.GetValue<string>(), body["singleValueExtendedProperties"]![0]!["value"]!.GetValue<string>());
        });
        JsonNode busy = env.Event("Meşgul");
        Assert.Equal("private", busy["sensitivity"]!.GetValue<string>());
        JsonNode fair = env.Event("Fuar");
        Assert.True(fair["isAllDay"]!.GetValue<bool>());
        Assert.Equal($"{day:yyyy-MM-dd}T00:00:00", fair["start"]!["dateTime"]!.GetValue<string>());
        Assert.Equal($"{day.AddDays(2):yyyy-MM-dd}T00:00:00", fair["end"]!["dateTime"]!.GetValue<string>());
        Assert.DoesNotContain("Doktor", string.Join('\n', env.Requests.Select(r => r.Body)), StringComparison.Ordinal);

        int quiet = env.Requests.Count;
        int refreshes = env.RefreshTokens.Count;
        await RunAsync(env.Tenant.Id);
        Assert.Equal(quiet, env.Requests.Count);
        Assert.Equal(refreshes, env.RefreshTokens.Count);

        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = {"Ertelendi"} WHERE [Id] = {meeting.Id}");
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Status] = {"Cancelled"} WHERE [Id] = {cancelled.Id}");
        await SqlAsync(env.Tenant.Id, $"DELETE FROM [crm].[Activities] WHERE [Id] = {secret.Id}");
        await RunAsync(env.Tenant.Id);

        Assert.Equal(["Ertelendi", "Fuar"], env.Events.Values.Select(e => e["subject"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.Equal(1, env.Count("PATCH"));
        Assert.Equal(2, env.Count("DELETE"));
        Assert.All(env.Requests, r => Assert.Equal(Prefer, r.Prefer));
        Assert.Equal(2, await LinkCountAsync(env.Tenant.Id));
    }

    // ---- Dönen yenileme belirteci ----

    [Fact]
    public async Task Rotated_refresh_token_is_stored_and_used_next_time()
    {
        var env = await StartAsync();
        ActivityDto meeting = await CreateAsync(env, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        await RunAsync(env.Tenant.Id);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = {"Yeni"} WHERE [Id] = {meeting.Id}");

        await RunAsync(env.Tenant.Id);

        Assert.Equal([$"ms-refresh-{env.Code}~0", $"ms-refresh-{env.Code}~1"], env.RefreshTokens);
    }

    [Fact]
    public async Task Idle_connection_is_refreshed_without_event_calls()
    {
        var env = await StartAsync();
        DateTimeOffset old = DateTimeOffset.UtcNow.AddDays(-8);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[CalendarConnections] SET [ConnectedAt] = {old} WHERE [TenantId] = {env.Tenant.Id}");

        await RunAsync(env.Tenant.Id);
        await RunAsync(env.Tenant.Id);

        Assert.Single(env.RefreshTokens);
        Assert.Empty(env.Requests);
    }

    // ---- Kopyasız ekleme ----

    [Fact]
    public async Task Lost_link_finds_the_event_and_patches_it()
    {
        var env = await StartAsync();
        await CreateAsync(env, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        await RunAsync(env.Tenant.Id);
        await DeleteLinksAsync(env.Tenant.Id);

        await RunAsync(env.Tenant.Id);

        Assert.Single(env.Events);
        Assert.Equal(1, env.Count("POST"));
        Assert.Equal(1, env.Count("PATCH"));
        Assert.Equal(1, await LinkCountAsync(env.Tenant.Id));
    }

    [Fact]
    public async Task Failed_search_does_not_insert()
    {
        var env = await StartAsync();
        await CreateAsync(env, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        Microsoft365.GraphErrors[env.Code] = ("GET", HttpStatusCode.InternalServerError);

        await RunAsync(env.Tenant.Id);

        Assert.Equal(0, env.Count("POST"));
        Assert.Empty(env.Events);
        Assert.Equal("provider-unavailable", (await StatusAsync(env.Client)).LastSyncError);
    }

    [Theory]
    [InlineData(true, 1, 1)]
    [InlineData(false, 2, 0)]
    public async Task Conflicting_insert_is_resolved(bool eventExists, int posts, int patches)
    {
        var env = await StartAsync();
        await CreateAsync(env, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        Microsoft365.ConflictOnce[env.Code] = eventExists;

        await RunAsync(env.Tenant.Id);

        Assert.Single(env.Events);
        Assert.Equal(2, env.Count("GET"));
        Assert.Equal(posts, env.Count("POST"));
        Assert.Equal(patches, env.Count("PATCH"));
        Assert.Equal(1, await LinkCountAsync(env.Tenant.Id));
        if (!eventExists)
        {
            // İkinci ekleme anahtarsızdır.
            Assert.Null(JsonNode.Parse(env.Requests.Last(r => r.Method == "POST").Body)!["transactionId"]);
        }
    }

    // ---- Hata sonuçları ----

    [Theory]
    [InlineData("invalid_grant", "invalid-grant", true)]
    [InlineData("interaction_required", "invalid-grant", true)]
    [InlineData("invalid_client", "token-refresh-failed", false)]
    public async Task Refresh_failures(string error, string code, bool reconnect)
    {
        var env = await StartAsync();
        await CreateAsync(env, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        Microsoft365.RefreshErrors[env.Code] = error;

        await RunAsync(env.Tenant.Id);

        CalendarSyncStatusDto status = await StatusAsync(env.Client);
        Assert.Equal(reconnect, status.NeedsReconnect);
        Assert.Equal(code, status.LastSyncError);
        Assert.Equal(reconnect ? 0 : 1, await TokenCountAsync(env.Tenant.Id));
        Assert.Empty(env.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests, "rate-limited")]
    [InlineData(HttpStatusCode.Forbidden, "provider-forbidden")]
    public async Task Graph_errors_drop_the_connection_for_the_run(HttpStatusCode graphStatus, string code)
    {
        var env = await StartAsync();
        await CreateAsync(env, "Bir", DateTimeOffset.UtcNow.AddDays(1));
        await CreateAsync(env, "İki", DateTimeOffset.UtcNow.AddDays(2));
        Microsoft365.GraphErrors[env.Code] = (null, graphStatus);

        await RunAsync(env.Tenant.Id);

        Assert.Single(env.Requests);
        CalendarSyncStatusDto status = await StatusAsync(env.Client);
        Assert.Equal(code, status.LastSyncError);
        Assert.Null(status.LastSyncedAt);
    }

    // ---- Sağlayıcılar arası kurallar ----

    [Fact]
    public async Task Common_complete_accepts_google_state()
    {
        var (_, _, client) = await AddMemberAsync(await CreateTenantAsync());
        string state = await BeginAsync(client, "google");

        var complete = await CompleteAsync(client, "/connect/complete", $"ok.{Guid.NewGuid():N}", state);

        Assert.True(complete.StatusCode == HttpStatusCode.OK, await complete.Content.ReadAsStringAsync());
        Assert.Equal("google", (await StatusAsync(client)).Provider);
    }

    [Fact]
    public async Task Google_complete_rejects_microsoft_state()
    {
        var (_, _, client) = await AddMemberAsync(await CreateTenantAsync());
        string state = await BeginAsync(client, "microsoft");
        string code = $"ok.{Guid.NewGuid():N}";

        var rejected = await CompleteAsync(client, "/connect/google/complete", code, state);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(client, "/connect/complete", code, state)).StatusCode);
    }

    [Fact]
    public async Task Connected_google_blocks_microsoft()
    {
        var (_, _, client) = await AddMemberAsync(await CreateTenantAsync());
        string state = await BeginAsync(client, "google");
        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(client, "/connect/complete", $"ok.{Guid.NewGuid():N}", state)).StatusCode);

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"{Sync}/connect/microsoft", null)).StatusCode);
    }

    [Fact]
    public async Task Unconfigured_provider_is_rejected()
    {
        WebApplicationFactory<Program> googleOnly = factory.SharedHost("calendar-sync-google-only", builder =>
        {
            builder.UseSetting("App:PublicUrl", "https://app.modulix.test");
            builder.UseSetting("CalendarSync:Google:ClientId", "test-client");
            builder.UseSetting("CalendarSync:Google:ClientSecret", "test-secret");
        });
        Tenant tenant = await CreateTenantAsync();
        var (user, _, _) = await AddMemberAsync(tenant);
        HttpClient client = await Jobs.LoginAsync(googleOnly, user.Email!);

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync($"{Sync}/connect/microsoft", null)).StatusCode);
        CalendarSyncStatusDto status = await StatusAsync(client);
        Assert.False(status.Providers!.Single(p => p.Key == "microsoft").Configured);
    }

    // ---- Tenant izolasyonu ----

    [Fact]
    public async Task Connection_and_job_stay_inside_their_tenant()
    {
        var a = await StartAsync();
        var (_, _, b) = await AddMemberAsync(await CreateTenantAsync());
        await CreateAsync(a, "A toplantısı", DateTimeOffset.UtcNow.AddDays(1));
        Assert.False((await StatusAsync(b)).Connected);

        var other = await StartAsync();
        await RunAsync(other.Tenant.Id);

        Assert.Empty(a.Requests);
        Assert.Empty(a.RefreshTokens);
        Assert.Equal(0, await LinkCountAsync(other.Tenant.Id));
    }

    // ---- Yetki ----

    [Fact]
    public async Task Without_activity_permission_everything_is_forbidden()
    {
        var (_, _, client) = await AddMemberAsync(await CreateTenantAsync(), [CompaniesRead]);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Sync)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{Sync}/connect/microsoft", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await CompleteAsync(client, "/connect/complete", "kod", "durum")).StatusCode);
    }

    // ---- Güvenlik ----

    [Fact]
    public async Task Tokens_do_not_appear_in_responses_or_audit()
    {
        var env = await StartAsync();
        await CreateAsync(env, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        await RunAsync(env.Tenant.Id);

        string status = await env.Client.GetStringAsync(Sync);

        Assert.DoesNotContain("ms-access-", status, StringComparison.Ordinal);
        Assert.DoesNotContain("ms-refresh-", status, StringComparison.Ordinal);
        Guid tenantId = env.Tenant.Id;
        Assert.Equal(0, await CountAsync(
            tenantId,
            $"SELECT COUNT(*) AS [Value] FROM [core].[AuditLog] WHERE [TenantId] = {tenantId} AND ([Changes] LIKE {"%ms-access-%"} OR [Changes] LIKE {"%ms-refresh-%"})"));

        // Korunan (şifreli) değer de denetim kaydına girmemeli.
        using var scope = factory.OpenScope(tenantId);
        ModulixDbContext db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        string? stored = await db.Database
            .SqlQuery<string?>($"SELECT TOP 1 [ProtectedRefreshToken] AS [Value] FROM [crm].[CalendarConnections] WHERE [TenantId] = {tenantId}")
            .SingleAsync();
        Assert.False(string.IsNullOrEmpty(stored));
        Assert.DoesNotContain("ms-refresh-", stored, StringComparison.Ordinal);
        string pattern = "%" + stored + "%";
        Assert.Equal(0, await db.Database
            .SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM [core].[AuditLog] WHERE [TenantId] = {tenantId} AND [Changes] LIKE {pattern}")
            .SingleAsync());
    }

    // ---- yardımcılar ----

    private sealed record Env(Tenant Tenant, ModulixUser User, HttpClient Client, string Code)
    {
        public ConcurrentDictionary<string, JsonNode> Events => Microsoft365.EventsOf(Code);

        public IReadOnlyList<GraphRequest> Requests => Microsoft365.RequestsOf(Code).ToList();

        public IReadOnlyList<string> RefreshTokens => Microsoft365.RefreshTokensOf(Code).ToList();

        public int Count(string method) => Requests.Count(r => r.Method == method);

        public JsonNode Event(string subject) => Events.Values.Single(e => e["subject"]!.GetValue<string>() == subject);
    }

    internal sealed record GraphRequest(string Method, string Body, string? Prefer, string Url);

    private async Task<Tenant> CreateTenantAsync()
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await Jobs.SetEnabledAsync(factory, host, tenant, "true");
        return tenant;
    }

    private async Task<(ModulixUser User, Tenant Tenant, HttpClient Client)> AddMemberAsync(Tenant tenant, string[]? permissions = null)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, permissions ?? [CompaniesRead, ActivitiesRead, ActivitiesWrite], RecordScope.All, user);
        return (user, tenant, await Jobs.LoginAsync(host, user.Email!));
    }

    private async Task<Env> StartAsync()
    {
        var (user, tenant, client) = await AddMemberAsync(await CreateTenantAsync());
        string state = await BeginAsync(client, "microsoft");
        string code = $"ok.{Guid.NewGuid():N}";
        var complete = await CompleteAsync(client, "/connect/complete", code, state);
        string response = await complete.Content.ReadAsStringAsync();
        Assert.True(complete.StatusCode == HttpStatusCode.OK, response);
        Assert.DoesNotContain("ms-refresh-", response, StringComparison.Ordinal);
        return new Env(tenant, user, client, code);
    }

    private static async Task<string> BeginAsync(HttpClient client, string provider)
    {
        var begin = await client.PostAsync($"{Sync}/connect/{provider}", null);
        Assert.True(begin.StatusCode == HttpStatusCode.OK, await begin.Content.ReadAsStringAsync());
        var url = new Uri((await begin.Content.ReadFromJsonAsync<CalendarSyncConnectDto>())!.AuthorizationUrl);
        return QueryHelpers.ParseQuery(url.Query)["state"].ToString();
    }

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient client, string path, string code, string state) =>
        client.PostAsJsonAsync(Sync + path, new CompleteCalendarSyncRequest(code, state));

    private static async Task<CalendarSyncStatusDto> StatusAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!;

    private static Task<ActivityDto> CreateAsync(Env env, string subject, DateTimeOffset startAt, bool isPrivate = false) =>
        Jobs.CreateAsync(env.Client, env.User.Id, subject, startAt, isPrivate: isPrivate);

    private async Task RunAsync(Guid tenantId)
    {
        ModuleJobRun run = await host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(Job, tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
    }

    private async Task SqlAsync(Guid tenantId, FormattableString sql)
    {
        using var scope = factory.OpenScope(tenantId);
        await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database.ExecuteSqlAsync(sql);
    }

    private async Task<int> CountAsync(Guid tenantId, FormattableString sql)
    {
        using var scope = factory.OpenScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database.SqlQuery<int>(sql).SingleAsync();
    }

    private Task DeleteLinksAsync(Guid tenantId) =>
        SqlAsync(tenantId, $"DELETE FROM [crm].[CalendarEventLinks] WHERE [TenantId] = {tenantId}");

    private Task<int> LinkCountAsync(Guid tenantId) =>
        CountAsync(tenantId, $"SELECT COUNT(*) AS [Value] FROM [crm].[CalendarEventLinks] WHERE [TenantId] = {tenantId}");

    private Task<int> TokenCountAsync(Guid tenantId) =>
        CountAsync(tenantId, $"SELECT COUNT(*) AS [Value] FROM [crm].[CalendarConnections] WHERE [TenantId] = {tenantId} AND [ProtectedRefreshToken] IS NOT NULL");

    // Bağlantılar bağlanma kodundan ayırt edilir: erişim belirteci "ms-access-<kod>", yenileme belirteci "ms-refresh-<kod>~<sıra>".
    internal sealed class FakeMicrosoft
    {
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, JsonNode>> events = new();
        private readonly ConcurrentDictionary<string, ConcurrentQueue<GraphRequest>> requests = new();
        private readonly ConcurrentDictionary<string, ConcurrentQueue<string>> refreshTokens = new();

        public ConcurrentDictionary<string, string> RefreshErrors { get; } = new();

        /// <summary>Abonelik yenileme (PATCH) 404 döner.</summary>
        public ConcurrentDictionary<string, bool> SubscriptionGone { get; } = new();

        /// <summary>Verilen yöntemdeki (boşsa her) Graph çağrısı bu durumla döner.</summary>
        public ConcurrentDictionary<string, (string? Method, HttpStatusCode Status)> GraphErrors { get; } = new();

        /// <summary>İlk ekleme 409 döner; değer doğruysa olay yine de oluşmuştur.</summary>
        public ConcurrentDictionary<string, bool> ConflictOnce { get; } = new();

        /// <summary>Eklenen olayın kimliği (farklı tenant'larda aynı kimlik sınaması için).</summary>
        public ConcurrentDictionary<string, string> FixedEventIds { get; } = new();

        /// <summary>Değişiklik listesinin sonraki sayfa adresi.</summary>
        public ConcurrentDictionary<string, string> NextLinks { get; } = new();

        public ConcurrentDictionary<string, JsonNode> EventsOf(string code) => events.GetOrAdd(code, _ => new());

        public ConcurrentQueue<GraphRequest> RequestsOf(string code) => requests.GetOrAdd(code, _ => new());

        public ConcurrentQueue<string> RefreshTokensOf(string code) => refreshTokens.GetOrAdd(code, _ => new());

        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, ConcurrentDictionary<string, JsonNode>>> calendars = new();

        /// <summary>İlk takvim açma ad çakışmasıyla (409) döner.</summary>
        public ConcurrentDictionary<string, bool> CalendarConflictOnce { get; } = new();

        /// <summary>Ayrı açılan takvimler ve olayları (birincil takvim <see cref="EventsOf"/> altındadır).</summary>
        public ConcurrentDictionary<string, ConcurrentDictionary<string, JsonNode>> CalendarsOf(string code) =>
            calendars.GetOrAdd(code, _ => new());

        /// <summary>Kullanıcının ayrı takvimde oluşturduğu olay; tüm günde <paramref name="start"/> gece yarısıdır.</summary>
        public string AddEvent(string code, string calendarId, string title, DateTime start, bool allDay = false)
        {
            string id = "kullanici-" + Guid.NewGuid().ToString("N");
            DateTime end = allDay ? start.AddDays(1) : start.AddHours(1);
            CalendarsOf(code)[calendarId][id] = new JsonObject
            {
                ["subject"] = title,
                ["start"] = Time(start),
                ["end"] = Time(end),
                ["isAllDay"] = allDay,
                ["sensitivity"] = "normal",
                ["type"] = "singleInstance",
                ["createdDateTime"] = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["lastModifiedDateTime"] = Stamp(),
            };
            return id;
        }

        private static JsonObject Time(DateTime utc) => new()
        {
            ["dateTime"] = utc.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture),
            ["timeZone"] = "UTC",
        };

        private long lastStamp;

        /// <summary>Olayı kullanıcı takvimde değiştirmiş gibi günceller; <c>lastModifiedDateTime</c> ilerler.</summary>
        public void Change(string code, string eventId, Action<JsonNode> change)
        {
            JsonNode current = EventsOf(code)[eventId];
            change(current);
            current["lastModifiedDateTime"] = Stamp();
        }

        private string Stamp()
        {
            long previous;
            long next;
            do
            {
                previous = Interlocked.Read(ref lastStamp);
                next = Math.Max(DateTime.UtcNow.Ticks, previous + 1);
            }
            while (Interlocked.CompareExchange(ref lastStamp, next, previous) != previous);

            return new DateTime(next, DateTimeKind.Utc).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        }

        public async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request)
        {
            string body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync();
            Uri uri = request.RequestUri!;
            if (uri.Host == "login.microsoftonline.com")
            {
                return Token(QueryHelpers.ParseQuery(body).ToDictionary(pair => pair.Key, pair => pair.Value.ToString()));
            }

            string code = request.Headers.Authorization!.Parameter!["ms-access-".Length..];
            string method = request.Method.Method;
            string? prefer = request.Headers.TryGetValues("Prefer", out IEnumerable<string>? values) ? string.Join(',', values) : null;
            RequestsOf(code).Enqueue(new GraphRequest(method, body, prefer, Uri.UnescapeDataString(uri.PathAndQuery)));
            if (GraphErrors.TryGetValue(code, out var error) && (error.Method is null || error.Method == method))
            {
                return new HttpResponseMessage(error.Status);
            }

            // Anlık bildirim abonelikleri (yalnız dış adres ayarlıyken gelir).
            if (uri.AbsolutePath == "/v1.0/subscriptions" && request.Method == HttpMethod.Post)
            {
                string expires = JsonNode.Parse(body)!["expirationDateTime"]!.GetValue<string>();
                return Json(new { id = "abonelik-" + Guid.NewGuid().ToString("N"), expirationDateTime = expires });
            }

            if (uri.AbsolutePath.StartsWith("/v1.0/subscriptions/", StringComparison.Ordinal))
            {
                return SubscriptionGone.ContainsKey(code)
                    ? new HttpResponseMessage(HttpStatusCode.NotFound)
                    : Json(new { id = uri.Segments[^1] });
            }

            if (uri.AbsolutePath == "/v1.0/me/calendars" && request.Method == HttpMethod.Post)
            {
                if (CalendarConflictOnce.TryRemove(code, out _))
                {
                    return new HttpResponseMessage(HttpStatusCode.Conflict);
                }

                string opened = "cal-" + Guid.NewGuid().ToString("N");
                CalendarsOf(code)[opened] = new();
                return Json(new { id = opened });
            }

            if (uri.AbsolutePath.StartsWith("/v1.0/me/calendars/", StringComparison.Ordinal))
            {
                if (!CalendarsOf(code).TryGetValue(uri.Segments[^2].TrimEnd('/'), out ConcurrentDictionary<string, JsonNode>? listed))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                DateTimeOffset from = DateTimeOffset.Parse(
                    QueryHelpers.ParseQuery(uri.Query)["$filter"].ToString()["lastModifiedDateTime ge ".Length..],
                    System.Globalization.CultureInfo.InvariantCulture);
                var recent = listed
                    .Where(e => DateTimeOffset.Parse(e.Value["lastModifiedDateTime"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture) >= from)
                    .Select(e => new
                    {
                        id = e.Key,
                        lastModifiedDateTime = e.Value["lastModifiedDateTime"]!.GetValue<string>(),
                        createdDateTime = e.Value["createdDateTime"]!.GetValue<string>(),
                        type = e.Value["type"]!.GetValue<string>(),
                        sensitivity = e.Value["sensitivity"]!.GetValue<string>(),
                    })
                    .ToArray();
                return Json(new { value = recent });
            }

            ConcurrentDictionary<string, JsonNode> mine = EventsOf(code);
            // Tekil olay her takvimde /me/events/{id} ile erişilir.
            bool separate = false;
            foreach (ConcurrentDictionary<string, JsonNode> calendar in CalendarsOf(code).Values)
            {
                if (calendar.ContainsKey(uri.Segments[^1]))
                {
                    mine = calendar;
                    separate = true;
                }
            }

            // Gelen yön: tek olay ve değişenlerin listesi; kopya araması (uzantı süzgeci) bunlardan ayrıdır.
            if (request.Method == HttpMethod.Get && uri.Segments[^1] != "events")
            {
                if (!mine.TryGetValue(uri.Segments[^1], out JsonNode? single))
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                JsonNode copy = single.DeepClone();
                copy["id"] = uri.Segments[^1];
                copy["type"] = "singleInstance";
                copy["isCancelled"] = false;
                return Json(copy);
            }

            if (request.Method == HttpMethod.Get
                && QueryHelpers.ParseQuery(uri.Query)["$filter"].ToString().StartsWith("lastModifiedDateTime ge ", StringComparison.Ordinal))
            {
                DateTimeOffset since = DateTimeOffset.Parse(
                    QueryHelpers.ParseQuery(uri.Query)["$filter"].ToString()["lastModifiedDateTime ge ".Length..],
                    System.Globalization.CultureInfo.InvariantCulture);
                var changed = mine
                    .Where(e => e.Value["lastModifiedDateTime"] is { } modified
                        && DateTimeOffset.Parse(modified.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture) >= since)
                    .Select(e => new { id = e.Key, lastModifiedDateTime = e.Value["lastModifiedDateTime"]!.GetValue<string>() })
                    .ToArray();
                return NextLinks.TryGetValue(code, out string? next)
                    ? Json(new Dictionary<string, object> { ["value"] = changed, ["@odata.nextLink"] = next })
                    : Json(new { value = changed });
            }

            if (request.Method == HttpMethod.Get)
            {
                string filter = QueryHelpers.ParseQuery(uri.Query)["$filter"].ToString();
                var found = mine
                    .Where(e => filter.Contains(
                        $"ep/value eq '{e.Value["singleValueExtendedProperties"]![0]!["value"]!.GetValue<string>()}'", StringComparison.Ordinal))
                    .Select(e => new { id = e.Key })
                    .ToArray();
                return Json(new { value = found });
            }

            string id = uri.Segments[^1];
            if (request.Method == HttpMethod.Post)
            {
                string created = FixedEventIds.TryGetValue(code, out string? fixedId) ? fixedId : "evt-" + Guid.NewGuid().ToString("N");
                if (ConflictOnce.TryRemove(code, out bool exists))
                {
                    if (exists)
                    {
                        mine[created] = JsonNode.Parse(body)!;
                    }

                    return new HttpResponseMessage(HttpStatusCode.Conflict);
                }

                JsonNode added = JsonNode.Parse(body)!;
                added["lastModifiedDateTime"] = Stamp();
                mine[created] = added;
                return Json(new { id = created, lastModifiedDateTime = added["lastModifiedDateTime"]!.GetValue<string>() });
            }

            if (!mine.ContainsKey(id))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (request.Method == HttpMethod.Delete)
            {
                mine.TryRemove(id, out _);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            JsonNode patched = JsonNode.Parse(body)!;
            if (separate)
            {
                // Yama yalnız gönderilen alanları değiştirir.
                JsonNode merged = mine[id].DeepClone();
                foreach (KeyValuePair<string, JsonNode?> field in patched.AsObject())
                {
                    merged[field.Key] = field.Value?.DeepClone();
                }

                patched = merged;
            }

            patched["lastModifiedDateTime"] = Stamp();
            mine[id] = patched;
            return Json(new { id, lastModifiedDateTime = patched["lastModifiedDateTime"]!.GetValue<string>() });
        }

        private HttpResponseMessage Token(Dictionary<string, string> form)
        {
            if (form["grant_type"] == "authorization_code")
            {
                string claims = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("""{"email":"kisi@example.com"}"""));
                return Json(new Dictionary<string, string?>
                {
                    ["access_token"] = "ms-access-" + form["code"],
                    ["refresh_token"] = $"ms-refresh-{form["code"]}~0",
                    ["scope"] = "openid email https://graph.microsoft.com/Calendars.ReadWrite",
                    ["id_token"] = $"baslik.{claims}.imza",
                });
            }

            string[] parts = form["refresh_token"]["ms-refresh-".Length..].Split('~');
            RefreshTokensOf(parts[0]).Enqueue(form["refresh_token"]);
            if (RefreshErrors.TryGetValue(parts[0], out string? error))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new Dictionary<string, string> { ["error"] = error }) };
            }

            return Json(new Dictionary<string, string?>
            {
                ["access_token"] = "ms-access-" + parts[0],
                ["refresh_token"] = $"ms-refresh-{parts[0]}~{int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture) + 1}",
            });
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }

    internal sealed class MicrosoftHandler(FakeMicrosoft microsoft) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            microsoft.HandleAsync(request);
    }
}
