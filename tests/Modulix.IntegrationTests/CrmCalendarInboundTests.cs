using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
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
using Ms = Modulix.IntegrationTests.CrmCalendarSyncMicrosoftTests;

namespace Modulix.IntegrationTests;

/// <summary>
/// Takvimden CRM'e gelen yön (sahte Google ve Microsoft, zamanlayıcı kapalı): güncelleme, yankı, çakışma, tamamlanmış ve özel aktivite, yetki,
/// dış silme, ayar, tenant izolasyonu ve yabancı olaylar.
/// </summary>
public sealed class CrmCalendarInboundTests : IClassFixture<ModulixApiFactory>
{
    private const string Job = "crm.calendar-sync";
    private const string Sync = "/api/crm/calendar-sync";
    private const string InboundKey = "crm.calendar-sync.inbound.enabled";

    private static readonly Jobs.FakeGoogle Google = new();
    private static readonly Ms.FakeMicrosoft Microsoft365 = new();

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public CrmCalendarInboundTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.SharedHost("calendar-sync-inbound", builder =>
        {
            builder.UseSetting("App:PublicUrl", "https://app.modulix.test");
            builder.UseSetting("CalendarSync:Google:ClientId", "test-client");
            builder.UseSetting("CalendarSync:Google:ClientSecret", "test-secret");
            builder.UseSetting("CalendarSync:Microsoft:ClientId", "ms-client");
            builder.UseSetting("CalendarSync:Microsoft:ClientSecret", "ms-secret");
            builder.ConfigureTestServices(services =>
            {
                services.AddHttpClient("crm.google-calendar").ConfigurePrimaryHttpMessageHandler(() => new Jobs.ForwardingHandler(Google));
                services.AddHttpClient("crm.microsoft-calendar").ConfigurePrimaryHttpMessageHandler(() => new Ms.MicrosoftHandler(Microsoft365));
            });
        });
    }

    // ---- Mutlu yol ----

    [Fact]
    public async Task Calendar_change_updates_the_activity_as_the_owner_and_then_stays_quiet()
    {
        var env = await StartAsync();
        ActivityDto meeting = await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        string eventId = env.Events.Keys.Single();
        DateTimeOffset start = WholeHour(3);
        Google.Change(env.Code, eventId, e => Move(e, "Takvimden yeni konu", start));
        int patches = env.Count("PATCH");

        await RunAsync(env.Tenant.Id);

        ActivityDto updated = await ReadAsync(env, meeting.Id);
        Assert.Equal("Takvimden yeni konu", updated.Subject);
        Assert.Equal(start, updated.StartAt);
        Assert.True(env.Count("PATCH") - patches <= 1);
        Guid tenantId = env.Tenant.Id;
        Assert.True(await CountAsync(
            tenantId,
            $"SELECT COUNT(*) AS [Value] FROM [core].[AuditLog] WHERE [TenantId] = {tenantId} AND [RecordId] = {meeting.Id} AND [UserId] = {env.User.Id} AND [Changes] LIKE {"%Takvimden yeni konu%"}") > 0);
        Assert.Equal(1, await CursorCountAsync(tenantId));

        int writes = env.Count("PATCH") + env.Count("POST");
        int reads = env.SingleReads;
        await RunAsync(env.Tenant.Id);
        Assert.Equal(writes, env.Count("PATCH") + env.Count("POST"));
        Assert.Equal(reads, env.SingleReads);
    }

    [Fact]
    public async Task Own_writes_are_listed_but_not_read_back()
    {
        var env = await StartAsync();
        ActivityDto meeting = await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        long version = (await ReadAsync(env, meeting.Id)).Version;

        await RunAsync(env.Tenant.Id);

        Assert.True(env.ListCalls > 0);
        Assert.Equal(0, env.SingleReads);
        Assert.Equal(0, env.Count("PATCH"));
        Assert.Equal(version, (await ReadAsync(env, meeting.Id)).Version);
    }

    // ---- Çakışma ve ret ----

    [Fact]
    public async Task Newer_crm_change_wins_and_event_is_patched_back()
    {
        var env = await StartAsync();
        ActivityDto meeting = await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        string eventId = env.Events.Keys.Single();
        Google.Change(env.Code, eventId, e => e["summary"] = "Takvim konusu");
        DateTimeOffset later = DateTimeOffset.UtcNow.AddMinutes(1);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = {"CRM konusu"}, [UpdatedAt] = {later} WHERE [Id] = {meeting.Id}");

        await RunAsync(env.Tenant.Id);

        Assert.Equal("CRM konusu", (await ReadAsync(env, meeting.Id)).Subject);
        Assert.Equal("CRM konusu", env.Events[eventId]["summary"]!.GetValue<string>());
    }

    [Fact]
    public async Task Newer_calendar_change_wins_when_both_sides_changed()
    {
        var env = await StartAsync();
        ActivityDto meeting = await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        string eventId = env.Events.Keys.Single();
        DateTimeOffset earlier = DateTimeOffset.UtcNow;
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = {"CRM konusu"}, [UpdatedAt] = {earlier} WHERE [Id] = {meeting.Id}");
        Google.Change(env.Code, eventId, e => e["summary"] = "Takvim konusu");

        await RunAsync(env.Tenant.Id);

        Assert.Equal("Takvim konusu", (await ReadAsync(env, meeting.Id)).Subject);
        Assert.Equal("Takvim konusu", env.Events[eventId]["summary"]!.GetValue<string>());
    }

    [Fact]
    public async Task Touching_a_field_outside_the_sync_does_not_overwrite_a_pending_crm_change()
    {
        var env = await StartAsync();
        ActivityDto meeting = await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        string eventId = env.Events.Keys.Single();
        DateTimeOffset earlier = DateTimeOffset.UtcNow;
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = {"CRM konusu"}, [UpdatedAt] = {earlier} WHERE [Id] = {meeting.Id}");
        Google.Change(env.Code, eventId, e => e["description"] = "Yalnız açıklama");

        await RunAsync(env.Tenant.Id);

        Assert.Equal(1, env.SingleReads);
        Assert.Equal("CRM konusu", (await ReadAsync(env, meeting.Id)).Subject);
        Assert.Equal("CRM konusu", env.Events[eventId]["summary"]!.GetValue<string>());
    }

    [Fact]
    public async Task Completed_activity_is_not_changed_and_event_is_restored()
    {
        var env = await StartAsync();
        ActivityDto meeting = await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        string eventId = env.Events.Keys.Single();
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Status] = {"Completed"} WHERE [Id] = {meeting.Id}");
        Google.Change(env.Code, eventId, e => e["summary"] = "Takvim konusu");

        await RunAsync(env.Tenant.Id);

        Assert.Equal("Toplantı", (await ReadAsync(env, meeting.Id)).Subject);
        Assert.Equal("Toplantı", env.Events[eventId]["summary"]!.GetValue<string>());
    }

    [Fact]
    public async Task Private_activity_takes_the_time_but_not_title_or_location()
    {
        var env = await StartAsync();
        ActivityDto secret = await CreateAsync(env, "Doktor", location: "ozel-konum", isPrivate: true);
        await RunAsync(env.Tenant.Id);
        string eventId = env.Events.Keys.Single();
        DateTimeOffset start = WholeHour(4);
        Google.Change(env.Code, eventId, e =>
        {
            Move(e, "Takvim konusu", start);
            e["location"] = "Takvim konumu";
        });

        await RunAsync(env.Tenant.Id);

        ActivityDto updated = await ReadAsync(env, secret.Id);
        Assert.Equal("Doktor", updated.Subject);
        Assert.Equal("ozel-konum", updated.Location);
        Assert.Equal(start, updated.StartAt);
        Assert.Equal("Meşgul", env.Events[eventId]["summary"]!.GetValue<string>());
        Assert.Null(env.Events[eventId]["location"]);
    }

    // ---- Yetki ----

    [Fact]
    public async Task Owner_without_write_permission_keeps_the_activity()
    {
        var env = await StartAsync();
        ActivityDto meeting = await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        string eventId = env.Events.Keys.Single();
        await factory.CreateRoleAsync(env.Tenant.Id, [CompaniesRead, ActivitiesRead], RecordScope.All, env.User);
        Google.Change(env.Code, eventId, e => e["summary"] = "Takvim konusu");

        await RunAsync(env.Tenant.Id);

        Assert.Equal("Toplantı", (await ReadAsync(env, meeting.Id)).Subject);
        Assert.Equal("Toplantı", env.Events[eventId]["summary"]!.GetValue<string>());
    }

    [Fact]
    public async Task Owner_who_is_no_longer_an_active_member_keeps_the_activity()
    {
        var env = await StartAsync();
        ActivityDto meeting = await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        Google.Change(env.Code, env.Events.Keys.Single(), e => e["summary"] = "Takvim konusu");
        using (var scope = factory.OpenScope(env.Tenant.Id))
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Memberships
                .Where(m => m.TenantId == env.Tenant.Id && m.UserId == env.User.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(m => m.Status, MembershipStatus.Support));
        }

        await RunAsync(env.Tenant.Id);

        Assert.Equal(0, env.SingleReads);
        Guid tenantId = env.Tenant.Id;
        Assert.Equal(1, await CountAsync(
            tenantId,
            $"SELECT COUNT(*) AS [Value] FROM [crm].[Activities] WHERE [TenantId] = {tenantId} AND [Id] = {meeting.Id} AND [Subject] = {"Toplantı"}"));
    }

    [Fact]
    public async Task Reassigned_activity_ignores_the_old_owners_calendar()
    {
        var env = await StartAsync();
        ActivityDto meeting = await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        ModulixUser other = await factory.CreateUserAsync(env.Tenant);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [OwnerId] = {other.Id} WHERE [Id] = {meeting.Id}");
        Google.Change(env.Code, env.Events.Keys.Single(), e => e["summary"] = "Takvim konusu");

        await RunAsync(env.Tenant.Id);

        Assert.Equal(0, env.SingleReads);
        Guid tenantId = env.Tenant.Id;
        Assert.Equal(1, await CountAsync(
            tenantId,
            $"SELECT COUNT(*) AS [Value] FROM [crm].[Activities] WHERE [TenantId] = {tenantId} AND [Id] = {meeting.Id} AND [Subject] = {"Toplantı"}"));
    }

    // ---- Okuma hatası ----

    [Fact]
    public async Task List_failure_holds_patches_and_cursor_and_is_visible()
    {
        var env = await StartAsync();
        ActivityDto meeting = await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        string eventId = env.Events.Keys.Single();
        DateTimeOffset cursor = await CursorAsync(env.Tenant.Id);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = {"CRM konusu"} WHERE [Id] = {meeting.Id}");
        Google.ListErrors[env.Code] = HttpStatusCode.InternalServerError;

        await RunAsync(env.Tenant.Id);

        Assert.Equal(0, env.Count("PATCH"));
        Assert.Equal(cursor, await CursorAsync(env.Tenant.Id));
        Assert.Equal("inbound-read-failed", (await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncError);

        Google.ListErrors.TryRemove(env.Code, out _);
        await RunAsync(env.Tenant.Id);

        Assert.Equal("CRM konusu", env.Events[eventId]["summary"]!.GetValue<string>());
        Assert.Null((await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncError);
    }

    [Fact]
    public async Task Expired_cursor_is_reset()
    {
        var env = await StartAsync();
        await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        Assert.Equal(1, await CursorCountAsync(env.Tenant.Id));
        Google.ListErrors[env.Code] = HttpStatusCode.Gone;

        await RunAsync(env.Tenant.Id);

        Assert.Equal(0, await CursorCountAsync(env.Tenant.Id));
    }

    // ---- Dış silme ----

    [Fact]
    public async Task Deleted_event_detaches_and_returns_only_after_the_activity_changes()
    {
        var env = await StartAsync();
        ActivityDto meeting = await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        string eventId = env.Events.Keys.Single();
        Google.Cancel(env.Code, eventId);

        await RunAsync(env.Tenant.Id);
        await RunAsync(env.Tenant.Id);

        Assert.Equal("Toplantı", (await ReadAsync(env, meeting.Id)).Subject);
        Assert.Equal("cancelled", env.Events[eventId]["status"]!.GetValue<string>());
        Assert.Equal(1, env.Count("POST"));
        Assert.Equal(0, env.Count("PATCH"));
        Guid tenantId = env.Tenant.Id;
        Assert.Equal(1, await CountAsync(
            tenantId, $"SELECT COUNT(*) AS [Value] FROM [crm].[CalendarEventLinks] WHERE [TenantId] = {tenantId} AND [DetachedAt] IS NOT NULL"));

        await SqlAsync(tenantId, $"UPDATE [crm].[Activities] SET [Subject] = {"Yeniden"} WHERE [Id] = {meeting.Id}");
        // İlk tur bağı bırakır, ikincisi yeniden ekler.
        await RunAsync(tenantId);
        await RunAsync(tenantId);

        Assert.Equal("confirmed", env.Events[eventId]["status"]!.GetValue<string>());
        Assert.Equal("Yeniden", env.Events[eventId]["summary"]!.GetValue<string>());
    }

    // ---- Ayar ----

    [Fact]
    public async Task Disabled_setting_does_not_read_the_calendar()
    {
        var env = await StartAsync(inbound: false);
        ActivityDto meeting = await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        Google.Change(env.Code, env.Events.Keys.Single(), e => e["summary"] = "Takvim konusu");

        await RunAsync(env.Tenant.Id);

        Assert.Equal(0, env.ListCalls);
        Assert.Equal(0, env.SingleReads);
        Assert.Equal("Toplantı", (await ReadAsync(env, meeting.Id)).Subject);
        Assert.Equal(0, await CursorCountAsync(env.Tenant.Id));
        Assert.False((await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.Inbound);
    }

    // ---- Tenant izolasyonu ----

    [Fact]
    public async Task Change_stays_inside_its_tenant_even_with_the_same_event_id()
    {
        var a = await StartMicrosoftAsync(fixedEventId: "ortak-olay");
        var b = await StartMicrosoftAsync(fixedEventId: "ortak-olay");
        ActivityDto first = await CreateAsync(a, "A toplantısı");
        ActivityDto second = await CreateAsync(b, "B toplantısı");
        await RunAsync(a.Tenant.Id);
        await RunAsync(b.Tenant.Id);
        Microsoft365.Change(a.Code, "ortak-olay", e => e["subject"] = "A takvimden");
        Microsoft365.Change(b.Code, "ortak-olay", e => e["subject"] = "B takvimden");
        int others = Microsoft365.RequestsOf(b.Code).Count;

        await RunAsync(a.Tenant.Id);

        Assert.Equal("A takvimden", (await ReadAsync(a, first.Id)).Subject);
        Assert.Equal("B toplantısı", (await ReadAsync(b, second.Id)).Subject);
        Assert.Equal(others, Microsoft365.RequestsOf(b.Code).Count);

        await RunAsync(b.Tenant.Id);

        Assert.Equal("A takvimden", (await ReadAsync(a, first.Id)).Subject);
        Assert.Equal("B takvimden", (await ReadAsync(b, second.Id)).Subject);
    }

    // ---- Yabancı olay ----

    [Fact]
    public async Task Events_not_written_by_modulix_are_never_read()
    {
        var env = await StartAsync();
        await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        env.Events["yabanci"] = new JsonObject { ["status"] = "confirmed", ["summary"] = "Kişisel", ["updated"] = Google.Stamp() };

        await RunAsync(env.Tenant.Id);

        Assert.True(env.ListCalls > 0);
        Assert.Equal(0, env.SingleReads);
    }

    // ---- Microsoft ----

    [Fact]
    public async Task Microsoft_changes_return_including_the_right_all_day_date()
    {
        var env = await StartMicrosoftAsync();
        ActivityDto meeting = await Jobs.CreateAsync(env.Client, env.User.Id, "Toplantı", DateTimeOffset.UtcNow.AddDays(2));
        ActivityDto fair = await Jobs.CreateAsync(env.Client, env.User.Id, "Fuar", DateTimeOffset.UtcNow.AddDays(3));
        DateOnly day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5));
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [IsAllDay] = 1, [StartDate] = {day}, [EndDate] = {day} WHERE [Id] = {fair.Id}");
        await RunAsync(env.Tenant.Id);
        ConcurrentDictionary<string, JsonNode> events = Microsoft365.EventsOf(env.Code);
        string timedId = events.Single(e => e.Value["subject"]!.GetValue<string>() == "Toplantı").Key;
        string allDayId = events.Single(e => e.Value["subject"]!.GetValue<string>() == "Fuar").Key;
        DateTimeOffset start = WholeHour(4);
        Microsoft365.Change(env.Code, timedId, e =>
        {
            e["start"] = GraphTime(start.UtcDateTime);
            e["end"] = GraphTime(start.UtcDateTime.AddHours(1));
        });
        // UTC+3'te gece yarısı UTC'de önceki günün 21.00'idir.
        DateOnly target = day.AddDays(2);
        DateTime midnight = target.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-3);
        Microsoft365.Change(env.Code, allDayId, e =>
        {
            e["start"] = GraphTime(midnight);
            e["end"] = GraphTime(midnight.AddDays(1));
        });

        await RunAsync(env.Tenant.Id);

        Assert.Equal(start, (await ReadAsync(env.Client, meeting.Id)).StartAt);
        ActivityDto moved = await ReadAsync(env.Client, fair.Id);
        Assert.True(moved.IsAllDay);
        Assert.Equal(target, moved.StartDate);
        List<Ms.GraphRequest> requests = Microsoft365.RequestsOf(env.Code).ToList();
        Assert.All(requests, r => Assert.Contains("IdType=\"ImmutableId\"", r.Prefer, StringComparison.Ordinal));
        List<Ms.GraphRequest> singles = requests
            .Where(r => r.Method == "GET" && r.Url.Contains("/me/events/", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, singles.Count);
        Assert.All(singles, r => Assert.Contains("outlook.timezone=\"UTC\"", r.Prefer, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Microsoft_own_writes_are_not_read_back()
    {
        var env = await StartMicrosoftAsync();
        await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);

        await RunAsync(env.Tenant.Id);

        List<Ms.GraphRequest> requests = Microsoft365.RequestsOf(env.Code).ToList();
        Assert.Contains(requests, r => r.Url.Contains("lastModifiedDateTime ge", StringComparison.Ordinal));
        Assert.DoesNotContain(requests, r => r.Method == "GET" && r.Url.Contains("/me/events/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Microsoft_next_page_outside_graph_is_not_followed()
    {
        var env = await StartMicrosoftAsync();
        await CreateAsync(env, "Toplantı");
        await RunAsync(env.Tenant.Id);
        Microsoft365.NextLinks[env.Code] = "https://kotu.example/calinan-sayfa";

        await RunAsync(env.Tenant.Id);

        Assert.DoesNotContain(Microsoft365.RequestsOf(env.Code), r => r.Url.Contains("calinan-sayfa", StringComparison.Ordinal));
        Assert.Equal("inbound-read-failed", (await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!.LastSyncError);
    }

    // ---- yardımcılar ----

    private sealed record Env(Tenant Tenant, ModulixUser User, HttpClient Client, string Code)
    {
        public ConcurrentDictionary<string, JsonNode> Events => Google.EventsOf(Code);

        public IReadOnlyCollection<(string Method, string Path, string Query)> Requests => Google.RequestsOf(Code);

        public int ListCalls => Requests.Count(r => r.Method == "GET" && r.Path.EndsWith("/events", StringComparison.Ordinal));

        public int SingleReads => Requests.Count(r => r.Method == "GET" && r.Path.Contains("/events/", StringComparison.Ordinal));

        public int Count(string method) => Requests.Count(r => r.Method == method);
    }

    private Task<Env> StartAsync(bool inbound = true) => ConnectAsync("google", inbound);

    private async Task<Env> StartMicrosoftAsync(string? fixedEventId = null)
    {
        Env env = await ConnectAsync("microsoft", inbound: true);
        if (fixedEventId is not null)
        {
            Microsoft365.FixedEventIds[env.Code] = fixedEventId;
        }

        return env;
    }

    private async Task<Env> ConnectAsync(string provider, bool inbound)
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await Jobs.SetEnabledAsync(factory, host, tenant, "true");
        if (inbound)
        {
            await Jobs.SetEnabledAsync(factory, host, tenant, "true", InboundKey);
        }

        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, ActivitiesRead, ActivitiesWrite], RecordScope.All, user);
        HttpClient client = await Jobs.LoginAsync(host, user.Email!);
        var begin = await client.PostAsync($"{Sync}/connect/{provider}", null);
        Assert.True(begin.StatusCode == HttpStatusCode.OK, await begin.Content.ReadAsStringAsync());
        var url = new Uri((await begin.Content.ReadFromJsonAsync<CalendarSyncConnectDto>())!.AuthorizationUrl);
        string code = $"ok.{Guid.NewGuid():N}";
        var complete = await client.PostAsJsonAsync(
            $"{Sync}/connect/complete", new CompleteCalendarSyncRequest(code, QueryHelpers.ParseQuery(url.Query)["state"].ToString()));
        Assert.True(complete.StatusCode == HttpStatusCode.OK, await complete.Content.ReadAsStringAsync());
        return new Env(tenant, user, client, code);
    }

    private static Task<ActivityDto> CreateAsync(Env env, string subject, string? location = null, bool isPrivate = false) =>
        Jobs.CreateAsync(env.Client, env.User.Id, subject, DateTimeOffset.UtcNow.AddDays(2), location, isPrivate: isPrivate);

    private static DateTimeOffset WholeHour(int days)
    {
        DateTime date = DateTime.UtcNow.Date.AddDays(days).AddHours(9);
        return new DateTimeOffset(date, TimeSpan.Zero);
    }

    private static void Move(JsonNode item, string summary, DateTimeOffset start)
    {
        item["summary"] = summary;
        item["start"] = new JsonObject { ["dateTime"] = start.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) };
        item["end"] = new JsonObject { ["dateTime"] = start.UtcDateTime.AddHours(1).ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) };
    }

    private static JsonObject GraphTime(DateTime utc) => new()
    {
        ["dateTime"] = utc.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture),
        ["timeZone"] = "UTC",
    };

    private static Task<ActivityDto> ReadAsync(Env env, Guid id) => ReadAsync(env.Client, id);

    private static async Task<ActivityDto> ReadAsync(HttpClient client, Guid id) =>
        (await client.GetFromJsonAsync<ActivityDto>($"/api/crm/activities/{id}"))!;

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

    private async Task<DateTimeOffset> CursorAsync(Guid tenantId)
    {
        using var scope = factory.OpenScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database
            .SqlQuery<DateTimeOffset>(
                $"SELECT [InboundCursorAt] AS [Value] FROM [crm].[CalendarConnections] WHERE [TenantId] = {tenantId}")
            .SingleAsync();
    }

    private Task<int> CursorCountAsync(Guid tenantId) =>
        CountAsync(tenantId, $"SELECT COUNT(*) AS [Value] FROM [crm].[CalendarConnections] WHERE [TenantId] = {tenantId} AND [InboundCursorAt] IS NOT NULL");
}
