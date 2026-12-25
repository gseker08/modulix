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
using Modulix.Infrastructure.Tenancy;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Settings;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>
/// CRM -> Google takvim tek yönlü eşitleme işi (sahte Google, zamanlayıcı kapalı): ekleme, güncelleme, silme, gizlilik, hata ve sınırlar,
/// tenant izolasyonu, yetki ve belirtecin sızmaması.
/// </summary>
public sealed class CrmCalendarSyncJobTests : IClassFixture<ModulixApiFactory>
{
    private const string Job = "crm.calendar-sync";
    private const string Sync = "/api/crm/calendar-sync";
    private const string SettingKey = "crm.calendar-sync.enabled";

    private static readonly FakeGoogle Google = new();

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public CrmCalendarSyncJobTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.SharedHost("calendar-sync-job", builder =>
        {
            builder.UseSetting("App:PublicUrl", "https://app.modulix.test");
            builder.UseSetting("CalendarSync:Google:ClientId", "test-client");
            builder.UseSetting("CalendarSync:Google:ClientSecret", "test-secret");
            builder.ConfigureTestServices(services =>
                services.AddHttpClient("crm.google-calendar").ConfigurePrimaryHttpMessageHandler(() => new ForwardingHandler(Google)));
        });
    }

    // ---- Mutlu yol ----

    [Fact]
    public async Task Inserts_patches_and_deletes_events_and_second_run_is_quiet()
    {
        var env = await StartAsync();
        DateTimeOffset start = DateTimeOffset.UtcNow.AddDays(2);
        ActivityDto meeting = await CreateAsync(env, "Açık toplantı", start, location: "Oda 1", notes: "gizli-not");
        ActivityDto secret = await CreateAsync(env, "Doktor", start.AddHours(2), location: "ozel-konum", isPrivate: true);
        ActivityDto allDay = await CreateAsync(env, "Fuar", start.AddHours(4));
        ActivityDto cancelled = await CreateAsync(env, "İptal olacak", start.AddHours(6));
        ActivityDto moved = await CreateAsync(env, "Devredilecek", start.AddHours(8));
        DateOnly day = DateOnly.FromDateTime(start.UtcDateTime);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [IsAllDay] = 1, [StartDate] = {day}, [EndDate] = {day.AddDays(1)} WHERE [Id] = {allDay.Id}");

        await RunAsync(env.Tenant.Id);

        Assert.Equal(5, env.Events.Count);
        JsonNode open = env.Event("Açık toplantı");
        Assert.Equal("Oda 1", open["location"]!.GetValue<string>());
        Assert.Equal("confirmed", open["status"]!.GetValue<string>());
        Assert.Equal(meeting.Id.ToString(), open["extendedProperties"]!["private"]!["modulixActivityId"]!.GetValue<string>());
        JsonNode busy = env.Event("Meşgul");
        Assert.Null(busy["location"]);
        Assert.Equal(day.AddDays(2).ToString("yyyy-MM-dd"), env.Event("Fuar")["end"]!["date"]!.GetValue<string>());
        string everything = string.Join('\n', env.Events.Values.Select(e => e.ToJsonString()));
        foreach (string hidden in new[] { "gizli-not", "ozel-konum", "Doktor" })
        {
            Assert.DoesNotContain(hidden, everything, StringComparison.Ordinal);
        }

        Assert.All(env.Requests.Where(r => r.Path.Contains("/events", StringComparison.Ordinal)), r => Assert.Contains("sendUpdates=none", r.Query, StringComparison.Ordinal));
        Assert.NotNull((await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncedAt);

        int quiet = env.Requests.Count;
        int refreshes = env.Refreshes;
        await RunAsync(env.Tenant.Id);
        Assert.Equal(quiet, env.Requests.Count);
        Assert.Equal(refreshes, env.Refreshes);

        // Konu değişti ve pencere dışına taşındı: yamalanır, silinmez.
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = {"Ertelendi"}, [StartAt] = {start.AddDays(400)}, [EndAt] = {start.AddDays(400).AddHours(1)} WHERE [Id] = {meeting.Id}");
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Status] = {"Cancelled"} WHERE [Id] = {cancelled.Id}");
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [OwnerId] = {Guid.NewGuid()} WHERE [Id] = {moved.Id}");
        await SqlAsync(env.Tenant.Id, $"DELETE FROM [crm].[Activities] WHERE [Id] = {secret.Id}");
        await RunAsync(env.Tenant.Id);

        Assert.Equal(["Ertelendi", "Fuar"], env.Events.Values.Select(e => e["summary"]!.GetValue<string>()).Order(StringComparer.Ordinal));
        Assert.Equal(2, await LinkCountAsync(env.Tenant.Id));
    }

    // ---- Hata ve sınırlar ----

    [Fact]
    public async Task Conflicting_insert_revives_the_event()
    {
        var env = await StartAsync();
        await CreateAsync(env, "Canlanacak", DateTimeOffset.UtcNow.AddDays(1));
        await RunAsync(env.Tenant.Id);
        await SqlAsync(env.Tenant.Id, $"DELETE FROM [crm].[CalendarEventLinks] WHERE [TenantId] = {env.Tenant.Id}");

        await RunAsync(env.Tenant.Id);

        Assert.Single(env.Events);
        Assert.Contains(env.Requests, r => r.Method == "PATCH");
        Assert.Equal(1, await LinkCountAsync(env.Tenant.Id));
    }

    [Theory]
    [InlineData("invalid_grant", "invalid-grant", true)]
    [InlineData("invalid_client", "token-refresh-failed", false)]
    public async Task Refresh_failures(string googleError, string code, bool reconnect)
    {
        var env = await StartAsync();
        await CreateAsync(env, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        Google.RefreshErrors[env.Code] = googleError;

        await RunAsync(env.Tenant.Id);

        var status = (await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!;
        Assert.Equal(reconnect, status.NeedsReconnect);
        Assert.Equal(code, status.LastSyncError);
        Assert.Equal(reconnect ? 0 : 1, await TokenCountAsync(env.Tenant.Id));
        Assert.Empty(env.Events);
    }

    [Fact]
    public async Task Unreadable_token_is_kept()
    {
        var env = await StartAsync();
        await CreateAsync(env, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[CalendarConnections] SET [ProtectedRefreshToken] = {"bozuk"} WHERE [TenantId] = {env.Tenant.Id}");

        await RunAsync(env.Tenant.Id);

        Assert.Equal("token-unreadable", (await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncError);
        Assert.Equal(1, await TokenCountAsync(env.Tenant.Id));
        Assert.Empty(env.Requests);
    }

    [Fact]
    public async Task Rate_limit_drops_only_that_connection_and_next_run_continues()
    {
        var env = await StartAsync();
        var other = await ConnectAsync(env.Tenant);
        await CreateAsync(env, "Sınırlı", DateTimeOffset.UtcNow.AddDays(1));
        await CreateAsync(other, "Diğer", DateTimeOffset.UtcNow.AddDays(1));
        Google.RateLimited[env.Code] = true;

        await RunAsync(env.Tenant.Id);

        Assert.Empty(env.Events);
        Assert.Single(other.Events);
        Assert.Equal("rate-limited", (await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncError);

        Google.RateLimited.TryRemove(env.Code, out _);
        await RunAsync(env.Tenant.Id);
        Assert.Single(env.Events);
        Assert.Null((await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncError);
    }

    [Fact]
    public async Task Calls_per_connection_are_limited()
    {
        var env = await StartAsync();
        for (int i = 0; i < 55; i++)
        {
            await CreateAsync(env, $"Aktivite {i}", DateTimeOffset.UtcNow.AddDays(1).AddHours(2 * i));
        }

        await RunAsync(env.Tenant.Id);
        // Yenileme çağrısı da sınıra sayılır.
        Assert.Equal(49, env.Requests.Count);
        // Yarıda kalan tur "eşitlendi" sayılmaz.
        Assert.Null((await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncedAt);

        await RunAsync(env.Tenant.Id);
        Assert.Equal(55, env.Events.Count);
        Assert.NotNull((await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncedAt);
    }

    [Fact]
    public async Task Rejected_patches_drop_only_their_phase_and_new_activities_are_still_added()
    {
        var env = await StartAsync();
        for (int i = 0; i < 7; i++)
        {
            await CreateAsync(env, $"Aktivite {i}", DateTimeOffset.UtcNow.AddDays(1).AddHours(2 * i));
        }

        await RunAsync(env.Tenant.Id);
        Assert.Equal(7, env.Events.Count);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = [Subject] + N' (yeni)' WHERE [TenantId] = {env.Tenant.Id}");
        await CreateAsync(env, "Sonradan eklenen", DateTimeOffset.UtcNow.AddDays(3));
        Google.RejectedPatches[env.Code] = true;

        await RunAsync(env.Tenant.Id);

        // Yama aşaması beşinci rette bırakılır, ekleme aşaması yine çalışır.
        Assert.Equal(5, env.Requests.Count(r => r.Method == "PATCH"));
        Assert.Equal(8, env.Events.Count);
        Assert.NotNull(env.Event("Sonradan eklenen"));
        Assert.Equal("event-rejected", (await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncError);

        Google.RejectedPatches.TryRemove(env.Code, out _);
        await RunAsync(env.Tenant.Id);
        Assert.Equal(7, env.Events.Values.Count(e => e["summary"]!.GetValue<string>().EndsWith(" (yeni)", StringComparison.Ordinal)));
        Assert.Null((await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncError);
    }

    [Fact]
    public async Task Activity_that_cannot_be_converted_is_skipped_and_the_others_are_synced()
    {
        var env = await StartAsync();
        ActivityDto broken = await CreateAsync(env, "Bozulacak", DateTimeOffset.UtcNow.AddDays(1));
        await RunAsync(env.Tenant.Id);
        // Bitişi olmayan bu başlangıç, varsayılan süre eklenince tarih sınırını aşar.
        DateTimeOffset limit = DateTimeOffset.MaxValue.AddMinutes(-1);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [StartAt] = {limit}, [EndAt] = NULL, [DueAt] = NULL WHERE [Id] = {broken.Id}");
        await CreateAsync(env, "Sağlam", DateTimeOffset.UtcNow.AddDays(2));

        await RunAsync(env.Tenant.Id);

        // Bağlı olay silinmez, diğer aktivite eklenir.
        Assert.Equal(2, env.Events.Count);
        Assert.Equal(2, await LinkCountAsync(env.Tenant.Id));
        Assert.Equal("event-rejected", (await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncError);
    }

    [Fact]
    public async Task Broken_connection_does_not_stop_the_others()
    {
        var first = await StartAsync();
        var broken = await ConnectAsync(first.Tenant);
        var last = await ConnectAsync(first.Tenant);
        Env[] order = [first, broken, last];
        for (int i = 0; i < order.Length; i++)
        {
            await CreateAsync(order[i], $"Toplantı {i}", DateTimeOffset.UtcNow.AddDays(1));
            DateTimeOffset attempt = DateTimeOffset.UtcNow.AddHours(i - order.Length);
            await SqlAsync(first.Tenant.Id, $"UPDATE [crm].[CalendarConnections] SET [LastSyncAttemptAt] = {attempt} WHERE [UserId] = {order[i].User.Id}");
        }

        Google.Broken[broken.Code] = true;

        await RunAsync(first.Tenant.Id);

        Assert.Single(first.Events);
        Assert.Empty(broken.Events);
        Assert.Single(last.Events);
        Assert.Equal(2, await LinkCountAsync(first.Tenant.Id));
        Assert.Null((await broken.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncedAt);
    }

    [Fact]
    public async Task Forbidden_drops_the_connection_with_its_own_code()
    {
        var env = await StartAsync();
        for (int i = 0; i < 3; i++)
        {
            await CreateAsync(env, $"Toplantı {i}", DateTimeOffset.UtcNow.AddDays(1).AddHours(2 * i));
        }

        Google.Forbidden[env.Code] = true;

        await RunAsync(env.Tenant.Id);

        Assert.Single(env.Requests);
        var status = (await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!;
        Assert.Equal("provider-forbidden", status.LastSyncError);
        Assert.Null(status.LastSyncedAt);
    }

    // ---- Tenant izolasyonu ----

    [Fact]
    public async Task Run_touches_only_its_own_tenant()
    {
        var a = await StartAsync();
        var b = await StartAsync();
        await CreateAsync(a, "A toplantısı", DateTimeOffset.UtcNow.AddDays(1));
        await CreateAsync(b, "B toplantısı", DateTimeOffset.UtcNow.AddDays(1));

        await RunAsync(a.Tenant.Id);

        Assert.Single(a.Events);
        Assert.Empty(b.Requests);
        Assert.Equal(0, await LinkCountAsync(b.Tenant.Id));
        Assert.Null((await b.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncedAt);
    }

    // ---- Yetki ----

    [Fact]
    public async Task Owner_without_permission_is_skipped_and_keeps_token()
    {
        var env = await StartAsync();
        await CreateAsync(env, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        await factory.CreateRoleAsync(env.Tenant.Id, [CompaniesRead], RecordScope.All, env.User);

        await RunAsync(env.Tenant.Id);

        Assert.Empty(env.Requests);
        Assert.Equal(0, env.Refreshes);
        Assert.Equal(1, await TokenCountAsync(env.Tenant.Id));
    }

    [Theory]
    [InlineData(MembershipStatus.Disabled)]
    [InlineData(MembershipStatus.Support)]
    public async Task Ended_membership_disconnects_and_removes_links(MembershipStatus membership)
    {
        var env = await StartAsync();
        await CreateAsync(env, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        await RunAsync(env.Tenant.Id);
        using (var scope = factory.OpenScope(env.Tenant.Id))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            await db.Memberships.Where(m => m.TenantId == env.Tenant.Id && m.UserId == env.User.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, membership));
        }

        int before = env.Requests.Count;
        await RunAsync(env.Tenant.Id);

        Assert.Equal(before, env.Requests.Count);
        Assert.Equal(0, await TokenCountAsync(env.Tenant.Id));
        Assert.Equal(0, await LinkCountAsync(env.Tenant.Id));
        Assert.Single(env.Events);
    }

    [Fact]
    public async Task Disabled_setting_or_read_only_license_makes_no_calls()
    {
        var disabled = await StartAsync();
        var readOnly = await StartAsync();
        await CreateAsync(disabled, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        await CreateAsync(readOnly, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        await SetEnabledAsync(disabled.Tenant, "false");
        await factory.SetEntitlementEndAsync(readOnly.Tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));

        await RunAsync(disabled.Tenant.Id);
        ModuleJobRun run = await host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(Job, readOnly.Tenant.Id, CancellationToken.None);

        Assert.Equal(ModuleJobRunStatus.ModuleNotAllowed, run.Status);
        Assert.Empty(disabled.Requests);
        Assert.Empty(readOnly.Requests);
        Assert.Equal(0, disabled.Refreshes);
        Assert.Equal(0, readOnly.Refreshes);
    }

    // ---- Güvenlik, kesme, silme ----

    [Fact]
    public async Task Tokens_do_not_leak_and_disconnect_and_tenant_delete_remove_links()
    {
        var env = await StartAsync();
        var other = await ConnectAsync(env.Tenant);
        await CreateAsync(env, "Toplantı", DateTimeOffset.UtcNow.AddDays(1));
        await CreateAsync(other, "Diğer", DateTimeOffset.UtcNow.AddDays(1));
        await RunAsync(env.Tenant.Id);

        Assert.Equal(HttpStatusCode.NoContent, (await env.Client.DeleteAsync(Sync)).StatusCode);
        Assert.Equal(1, await LinkCountAsync(env.Tenant.Id));
        Assert.Single(env.Events);

        Guid tenantId = env.Tenant.Id;
        using (var scope = factory.OpenScope(tenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            int leaks = await db.Database.SqlQuery<int>(
                $"SELECT COUNT(*) AS [Value] FROM [core].[AuditLog] WHERE [TenantId] = {tenantId} AND ([Changes] LIKE {"%access-%"} OR [Changes] LIKE {"%refresh-%"})").SingleAsync();
            Assert.Equal(0, leaks);
        }

        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            ITenantDataTransfer transfer = scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>();
            await transfer.ExportAsync(tenantId, directory, CancellationToken.None);
            foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
            {
                string content = await File.ReadAllTextAsync(file);
                Assert.DoesNotContain("access-", content, StringComparison.Ordinal);
                Assert.DoesNotContain("refresh-ok.", content, StringComparison.Ordinal);
            }

            TenantDeleteResult deleted = await transfer.DeleteAsync(tenantId, CancellationToken.None);
            Assert.Contains(deleted.Tables, t => t.Table == "CalendarEventLinks" && t.Rows == 1);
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

    private sealed record Env(Tenant Tenant, ModulixUser User, HttpClient Client, string Code)
    {
        public ConcurrentDictionary<string, JsonNode> Events => Google.EventsOf(Code);

        public IReadOnlyCollection<(string Method, string Path, string Query)> Requests => Google.RequestsOf(Code);

        public int Refreshes => Google.RefreshesOf(Code);

        public JsonNode Event(string summary) => Events.Values.Single(e => e["summary"]!.GetValue<string>() == summary);
    }

    private async Task<Env> StartAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await SetEnabledAsync(tenant, "true");
        return await ConnectAsync(tenant);
    }

    private async Task<Env> ConnectAsync(Tenant tenant)
    {
        var user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, ActivitiesRead, ActivitiesWrite], RecordScope.All, user);
        HttpClient client = await LoginAsync(user.Email!);
        var begin = await client.PostAsync("/api/crm/calendar-sync/connect/google", null);
        Assert.True(begin.StatusCode == HttpStatusCode.OK, await begin.Content.ReadAsStringAsync());
        var url = new Uri((await begin.Content.ReadFromJsonAsync<CalendarSyncConnectDto>())!.AuthorizationUrl);
        string code = $"ok.{Guid.NewGuid():N}";
        var complete = await client.PostAsJsonAsync(
            "/api/crm/calendar-sync/connect/google/complete",
            new CompleteCalendarSyncRequest(code, QueryHelpers.ParseQuery(url.Query)["state"].ToString()));
        Assert.True(complete.StatusCode == HttpStatusCode.OK, await complete.Content.ReadAsStringAsync());
        return new Env(tenant, user, client, code);
    }

    private Task<HttpClient> LoginAsync(string email) => LoginAsync(host, email);

    // Yardımcılar Microsoft sağlayıcısının testleriyle ortaktır.
    internal static async Task<HttpClient> LoginAsync(WebApplicationFactory<Program> server, string email)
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

    private Task SetEnabledAsync(Tenant tenant, string value) => SetEnabledAsync(factory, host, tenant, value);

    internal static async Task SetEnabledAsync(
        ModulixApiFactory factory, WebApplicationFactory<Program> server, Tenant tenant, string value, string key = SettingKey)
    {
        var admin = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, admin);
        using var client = await LoginAsync(server, admin.Email!);
        SettingDto setting = (await client.GetFromJsonAsync<SettingsResponse>("/api/settings"))!.Settings.Single(x => x.Key == key);
        var response = await client.PutAsJsonAsync("/api/settings", new SaveSettingsRequest(
            new Dictionary<string, SettingWriteDto> { [key] = new(value, setting.Version) }));
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    }

    private static Task<ActivityDto> CreateAsync(
        Env env, string subject, DateTimeOffset startAt, string? location = null, string? notes = null, bool isPrivate = false) =>
        CreateAsync(env.Client, env.User.Id, subject, startAt, location, notes, isPrivate);

    internal static async Task<ActivityDto> CreateAsync(
        HttpClient client, Guid ownerId, string subject, DateTimeOffset startAt, string? location = null, string? notes = null,
        bool isPrivate = false)
    {
        var response = await client.PostAsJsonAsync("/api/crm/activities", new SaveActivityRequest(
            subject, Type: ActivityType.Meeting, Notes: notes, OwnerId: ownerId, StartAt: startAt, EndAt: startAt.AddHours(1),
            TimeZone: "Europe/Istanbul", Location: location, IsPrivate: isPrivate));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<ActivityDto>())!;
    }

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

    private Task<int> LinkCountAsync(Guid tenantId) =>
        CountAsync(tenantId, $"SELECT COUNT(*) AS [Value] FROM [crm].[CalendarEventLinks] WHERE [TenantId] = {tenantId}");

    private Task<int> TokenCountAsync(Guid tenantId) =>
        CountAsync(tenantId, $"SELECT COUNT(*) AS [Value] FROM [crm].[CalendarConnections] WHERE [TenantId] = {tenantId} AND [ProtectedRefreshToken] IS NOT NULL");

    // Bağlantılar bağlanma kodundan ayırt edilir: belirteçler kodu taşır.
    internal sealed class FakeGoogle
    {
        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, JsonNode>> events = new();
        private readonly ConcurrentDictionary<string, ConcurrentQueue<(string Method, string Path, string Query)>> requests = new();

        public ConcurrentDictionary<string, string> RefreshErrors { get; } = new();

        public ConcurrentDictionary<string, bool> RateLimited { get; } = new();

        public ConcurrentDictionary<string, bool> Forbidden { get; } = new();

        /// <summary>Yama çağrısı kalıcı hatayla (400) döner.</summary>
        public ConcurrentDictionary<string, bool> RejectedPatches { get; } = new();

        /// <summary>Taşıma hatası sayılmayan bir istisna fırlatır.</summary>
        public ConcurrentDictionary<string, bool> Broken { get; } = new();

        /// <summary>Değişiklik listesi bu durumla döner.</summary>
        public ConcurrentDictionary<string, HttpStatusCode> ListErrors { get; } = new();

        private readonly ConcurrentDictionary<string, int> refreshes = new();

        public int RefreshesOf(string code) => refreshes.GetValueOrDefault(code);

        /// <summary>Anlık bildirim abonelik isteklerinin gövdeleri (yalnız dış adres ayarlıyken gelir).</summary>
        public ConcurrentDictionary<string, ConcurrentQueue<JsonNode>> Watches { get; } = new();

        /// <summary>Durdurulan kanalların istek gövdeleri.</summary>
        public ConcurrentDictionary<string, ConcurrentQueue<JsonNode>> Stops { get; } = new();

        /// <summary>Abonelik kurma bu durumla döner.</summary>
        public ConcurrentDictionary<string, HttpStatusCode> WatchErrors { get; } = new();

        public IReadOnlyList<JsonNode> WatchesOf(string code) => Watches.GetOrAdd(code, _ => new()).ToArray();

        public IReadOnlyList<JsonNode> StopsOf(string code) => Stops.GetOrAdd(code, _ => new()).ToArray();

        public ConcurrentDictionary<string, JsonNode> EventsOf(string code) => events.GetOrAdd(code, _ => new());

        public IReadOnlyCollection<(string Method, string Path, string Query)> RequestsOf(string code) => requests.GetOrAdd(code, _ => new());

        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, ConcurrentDictionary<string, JsonNode>>> calendars = new();

        /// <summary>Onay ekranında istenen kapsam: verilmişse belirteç yanıtı bunu döner.</summary>
        public ConcurrentDictionary<string, string> GrantedScopes { get; } = new();

        /// <summary>Gönderilen yama gövdeleri.</summary>
        public ConcurrentDictionary<string, ConcurrentQueue<string>> PatchBodies { get; } = new();

        /// <summary>Ayrı açılan takvimler ve olayları (birincil takvim <see cref="EventsOf"/> altındadır).</summary>
        public ConcurrentDictionary<string, ConcurrentDictionary<string, JsonNode>> CalendarsOf(string code) =>
            calendars.GetOrAdd(code, _ => new());

        /// <summary>Kullanıcının ayrı takvimde oluşturduğu olay.</summary>
        public string AddEvent(
            string code, string calendarId, string? title, DateTimeOffset start, DateTimeOffset? created = null, string? visibility = null,
            bool recurring = false)
        {
            string id = "kullanici" + Guid.NewGuid().ToString("N");
            var item = new JsonObject
            {
                ["status"] = "confirmed",
                ["start"] = new JsonObject { ["dateTime"] = start.ToString("O", System.Globalization.CultureInfo.InvariantCulture) },
                ["end"] = new JsonObject { ["dateTime"] = start.AddHours(1).ToString("O", System.Globalization.CultureInfo.InvariantCulture) },
                ["created"] = (created ?? DateTimeOffset.UtcNow).ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["updated"] = Stamp(),
            };
            if (title is not null)
            {
                item["summary"] = title;
            }

            if (visibility is not null)
            {
                item["visibility"] = visibility;
            }

            if (recurring)
            {
                item["recurringEventId"] = "seri";
            }

            CalendarsOf(code)[calendarId][id] = item;
            return id;
        }

        private long lastStamp;

        /// <summary>Olayı kullanıcı takvimde değiştirmiş gibi günceller; <c>updated</c> ilerler.</summary>
        public void Change(string code, string eventId, Action<JsonNode> change)
        {
            JsonNode current = EventsOf(code)[eventId];
            change(current);
            current["updated"] = Stamp();
        }

        /// <summary>Ayrı takvimdeki olayı kullanıcı değiştirmiş gibi günceller.</summary>
        public void ChangeIn(string code, string calendarId, string eventId, Action<JsonNode> change)
        {
            JsonNode current = CalendarsOf(code)[calendarId][eventId];
            change(current);
            current["updated"] = Stamp();
        }

        /// <summary>Kullanıcının takvimde silmesi: olay <c>cancelled</c> olarak listede görünür.</summary>
        public void Cancel(string code, string eventId) => Change(code, eventId, e => e["status"] = "cancelled");

        /// <summary>Sağlayıcının saati: her çağrıda ilerler.</summary>
        public string Stamp()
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
            if (uri.Host == "oauth2.googleapis.com")
            {
                var form = QueryHelpers.ParseQuery(body).ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
                if (form["grant_type"] == "authorization_code")
                {
                    string claims = WebEncoders.Base64UrlEncode(Encoding.UTF8.GetBytes("""{"email":"kisi@example.com"}"""));
                    return Json(new Dictionary<string, string?>
                    {
                        ["access_token"] = "access-" + form["code"],
                        ["refresh_token"] = "refresh-" + form["code"],
                        ["scope"] = GrantedScopes.GetValueOrDefault(form["code"], "openid email https://www.googleapis.com/auth/calendar.events"),
                        ["id_token"] = $"baslik.{claims}.imza",
                    });
                }

                // Yenilemeler ayrı sayılır: istek sayaçları yalnız takvim çağrılarıdır.
                string refreshed = form["refresh_token"]["refresh-".Length..];
                refreshes.AddOrUpdate(refreshed, 1, (_, count) => count + 1);
                return RefreshErrors.TryGetValue(refreshed, out string? error)
                    ? new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = JsonContent.Create(new Dictionary<string, string> { ["error"] = error }) }
                    : Json(new Dictionary<string, string?> { ["access_token"] = "access-" + refreshed });
            }

            string code = request.Headers.Authorization!.Parameter!["access-".Length..];
            requests.GetOrAdd(code, _ => new()).Enqueue((request.Method.Method, uri.AbsolutePath, uri.Query));
            if (RateLimited.ContainsKey(code))
            {
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            }

            if (Forbidden.ContainsKey(code))
            {
                return new HttpResponseMessage(HttpStatusCode.Forbidden)
                {
                    Content = JsonContent.Create(new { error = new { errors = new[] { new { reason = "insufficientPermissions" } } } }),
                };
            }

            if (Broken.ContainsKey(code))
            {
                throw new InvalidOperationException("Sahte beklenmeyen hata.");
            }

            if (uri.AbsolutePath == "/calendar/v3/channels/stop")
            {
                Stops.GetOrAdd(code, _ => new()).Enqueue(JsonNode.Parse(body)!);
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            // /calendar/v3/calendars[/{takvim}/events[/{olay}]]
            string[] parts = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

            // Abonelik yolu olay listesinin altındadır: ekleme dallarından önce ayrılır.
            if (request.Method == HttpMethod.Post && parts.Length == 6 && parts[4] == "events" && parts[5] == "watch")
            {
                if (WatchErrors.TryGetValue(code, out HttpStatusCode watchFailure))
                {
                    return new HttpResponseMessage(watchFailure);
                }

                JsonNode watch = JsonNode.Parse(body)!;
                Watches.GetOrAdd(code, _ => new()).Enqueue(watch);
                return Json(new
                {
                    resourceId = "kaynak-" + Guid.NewGuid().ToString("N"),
                    expiration = watch["expiration"]!.GetValue<long>().ToString(System.Globalization.CultureInfo.InvariantCulture),
                });
            }

            if (parts.Length == 3 && request.Method == HttpMethod.Post)
            {
                string opened = "cal-" + Guid.NewGuid().ToString("N");
                CalendarsOf(code)[opened] = new();
                return Json(new { id = opened });
            }

            bool separate = parts[3] != "primary";
            ConcurrentDictionary<string, JsonNode> mine;
            if (!separate)
            {
                mine = EventsOf(code);
            }
            else if (CalendarsOf(code).TryGetValue(Uri.UnescapeDataString(parts[3]), out ConcurrentDictionary<string, JsonNode>? other))
            {
                mine = other;
            }
            else
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            string last = uri.Segments[^1];
            // Gelen yön: değişen olayların listesi (yalnız kimlik, durum, zaman).
            if (request.Method == HttpMethod.Get && last == "events")
            {
                if (ListErrors.TryGetValue(code, out HttpStatusCode failure))
                {
                    return new HttpResponseMessage(failure);
                }

                DateTimeOffset since = DateTimeOffset.Parse(
                    QueryHelpers.ParseQuery(uri.Query)["updatedMin"].ToString(), System.Globalization.CultureInfo.InvariantCulture);
                var items = mine
                    .Where(e => e.Value["updated"] is { } updated
                        && DateTimeOffset.Parse(updated.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture) >= since)
                    .OrderBy(e => DateTimeOffset.Parse(e.Value["updated"]!.GetValue<string>(), System.Globalization.CultureInfo.InvariantCulture))
                    .Select(e =>
                    {
                        var item = new JsonObject
                        {
                            ["id"] = e.Key,
                            ["status"] = e.Value["status"]?.GetValue<string>(),
                            ["updated"] = e.Value["updated"]!.GetValue<string>(),
                        };
                        // Ayrı takvimin listesi oluşturulma, yineleme ve görünürlük de ister.
                        foreach (string field in separate ? new[] { "created", "recurrence", "recurringEventId", "visibility" } : [])
                        {
                            if (e.Value[field] is { } value)
                            {
                                item[field] = value.DeepClone();
                            }
                        }

                        return item;
                    })
                    .ToArray();
                return Json(new { items });
            }

            if (request.Method == HttpMethod.Post)
            {
                JsonNode created = JsonNode.Parse(body)!;
                string eventId = created["id"]!.GetValue<string>();
                created["updated"] = Stamp();
                return mine.TryAdd(eventId, created)
                    ? Json(new { id = eventId, updated = created["updated"]!.GetValue<string>() })
                    : new HttpResponseMessage(HttpStatusCode.Conflict);
            }

            if (request.Method == HttpMethod.Delete)
            {
                return new HttpResponseMessage(mine.TryRemove(last, out _) ? HttpStatusCode.NoContent : HttpStatusCode.Gone);
            }

            if (!mine.TryGetValue(last, out JsonNode? existing))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (request.Method == HttpMethod.Get)
            {
                JsonNode copy = existing.DeepClone();
                copy["id"] = last;
                return Json(copy);
            }

            PatchBodies.GetOrAdd(code, _ => new()).Enqueue(body);
            if (RejectedPatches.ContainsKey(code))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            JsonNode patched = JsonNode.Parse(body)!;
            if (separate)
            {
                // Yama yalnız gönderilen alanları değiştirir.
                JsonNode merged = existing.DeepClone();
                foreach (KeyValuePair<string, JsonNode?> field in patched.AsObject())
                {
                    merged[field.Key] = field.Value?.DeepClone();
                }

                patched = merged;
            }

            patched["updated"] = Stamp();
            mine[last] = patched;
            return Json(new { id = last, updated = patched["updated"]!.GetValue<string>() });
        }

        private static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    }

    internal sealed class ForwardingHandler(FakeGoogle google) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            google.HandleAsync(request);
    }
}
