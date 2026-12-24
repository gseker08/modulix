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
/// Modulix takviminden aktivite oluşturma (sahte Google ve Microsoft, zamanlayıcı kapalı): takvimin açılması, içeri alma, iki yönlü izleme,
/// süzme, sınır, yetki, ek kapsam, kayıp takvim, yeniden bağlanma, ayar ve tenant izolasyonu.
/// </summary>
public sealed class CrmCalendarModulixTests : IClassFixture<ModulixApiFactory>
{
    private const string Job = "crm.calendar-sync";
    private const string Sync = "/api/crm/calendar-sync";
    private const string InboundKey = "crm.calendar-sync.inbound.enabled";
    private const string CreateKey = "crm.calendar-sync.inbound.create.enabled";
    private const string EventsScope = "openid email https://www.googleapis.com/auth/calendar.events";
    private const string AppScope = "calendar.app.created";

    private static readonly Jobs.FakeGoogle Google = new();
    private static readonly Ms.FakeMicrosoft Microsoft365 = new();

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public CrmCalendarModulixTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.SharedHost("calendar-sync-modulix", builder =>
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
    public async Task New_google_event_becomes_an_activity_of_the_owner_exactly_once()
    {
        var env = await StartAsync();
        await RunAsync(env.Tenant.Id);
        string calendarId = env.CalendarId;
        DateTimeOffset start = WholeHour(3);
        Google.AddEvent(env.Code, calendarId, "Takvimden toplantı", start);

        await RunAsync(env.Tenant.Id);

        ActivityDto activity = await ReadAsync(env, await SingleActivityIdAsync(env.Tenant.Id));
        Assert.Equal("Takvimden toplantı", activity.Subject);
        Assert.Equal(start, activity.StartAt);
        Assert.Equal(env.User.Id, activity.OwnerId);
        Assert.Equal("Meeting", activity.Type);
        Guid tenantId = env.Tenant.Id;
        Assert.True(await CountAsync(
            tenantId,
            $"SELECT COUNT(*) AS [Value] FROM [core].[AuditLog] WHERE [TenantId] = {tenantId} AND [RecordId] = {activity.Id} AND [UserId] = {env.User.Id}") > 0);
        Assert.Equal(0, env.Count("PATCH"));

        await RunAsync(env.Tenant.Id);

        Assert.Equal(1, await ActivityCountAsync(env.Tenant.Id));
        Assert.Equal(0, env.Count("PATCH"));
        Assert.Equal(1, env.CalendarPosts);
    }

    [Fact]
    public async Task Microsoft_name_clash_retries_with_a_suffix_and_all_day_event_is_imported()
    {
        var env = await ConnectAsync("microsoft");
        Microsoft365.CalendarConflictOnce[env.Code] = true;
        await RunAsync(env.Tenant.Id);
        var opened = Microsoft365.RequestsOf(env.Code).Where(r => r.Method == "POST").ToArray();
        Assert.Equal(2, opened.Length);
        Assert.Contains("Modulix (", opened[1].Body, StringComparison.Ordinal);
        string calendarId = Microsoft365.CalendarsOf(env.Code).Keys.Single();
        DateOnly day = DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5));
        Microsoft365.AddEvent(env.Code, calendarId, "Fuar", day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc), allDay: true);

        await RunAsync(env.Tenant.Id);

        ActivityDto activity = await ReadAsync(env, await SingleActivityIdAsync(env.Tenant.Id));
        Assert.Equal("Fuar", activity.Subject);
        Assert.True(activity.IsAllDay);
        Assert.Equal(day, activity.StartDate);
        Assert.DoesNotContain(Microsoft365.RequestsOf(env.Code), r => r.Method == "PATCH");
    }

    [Fact]
    public async Task Later_changes_flow_both_ways_on_the_modulix_calendar()
    {
        var env = await StartAsync();
        await RunAsync(env.Tenant.Id);
        string eventId = Google.AddEvent(env.Code, env.CalendarId, "Toplantı", WholeHour(3));
        await RunAsync(env.Tenant.Id);
        Guid id = await SingleActivityIdAsync(env.Tenant.Id);
        DateTimeOffset moved = WholeHour(6);
        Google.ChangeIn(env.Code, env.CalendarId, eventId, e =>
        {
            e["start"] = new JsonObject { ["dateTime"] = moved.ToString("O", System.Globalization.CultureInfo.InvariantCulture) };
            e["end"] = new JsonObject { ["dateTime"] = moved.AddHours(1).ToString("O", System.Globalization.CultureInfo.InvariantCulture) };
        });

        await RunAsync(env.Tenant.Id);

        Assert.Equal(moved, (await ReadAsync(env, id)).StartAt);

        DateTimeOffset later = DateTimeOffset.UtcNow.AddMinutes(1);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = {"CRM konusu"}, [UpdatedAt] = {later} WHERE [Id] = {id}");
        await RunAsync(env.Tenant.Id);

        Assert.Equal("CRM konusu", env.ModulixEvents[eventId]["summary"]!.GetValue<string>());
        var patch = env.Requests.Last(r => r.Method == "PATCH");
        Assert.Contains($"/calendars/{env.CalendarId}/events/{eventId}", patch.Path, StringComparison.Ordinal);
        // Yama yalnız Modulix'in alanlarını gönderir.
        JsonObject body = JsonNode.Parse(Google.PatchBodies[env.Code].Last())!.AsObject();
        Assert.True(body.ContainsKey("summary"));
        Assert.False(body.ContainsKey("description"));
        Assert.False(body.ContainsKey("reminders"));
        Assert.False(body.ContainsKey("attendees"));

        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Status] = {"Cancelled"} WHERE [Id] = {id}");
        await RunAsync(env.Tenant.Id);

        Assert.Empty(env.ModulixEvents);
        Assert.Contains($"/calendars/{env.CalendarId}/events/{eventId}", env.Requests.Last(r => r.Method == "DELETE").Path, StringComparison.Ordinal);
    }

    // ---- İçeri alınmayanlar ve metin ----

    [Fact]
    public async Task Private_recurring_and_old_events_are_not_imported()
    {
        var env = await StartAsync();
        await RunAsync(env.Tenant.Id);
        string calendarId = env.CalendarId;
        Google.AddEvent(env.Code, calendarId, "Özel", WholeHour(3), visibility: "private");
        Google.AddEvent(env.Code, calendarId, "Gizli", WholeHour(3), visibility: "confidential");
        Google.AddEvent(env.Code, calendarId, "Seri", WholeHour(3), recurring: true);
        Google.AddEvent(env.Code, calendarId, "Eski", WholeHour(3), created: DateTimeOffset.UtcNow.AddHours(-2));
        Google.AddEvent(env.Code, calendarId, "Yeni", WholeHour(3));

        await RunAsync(env.Tenant.Id);

        Assert.Equal("Yeni", (await ReadAsync(env, await SingleActivityIdAsync(env.Tenant.Id))).Subject);
        Assert.Equal(1, env.SingleReads);
    }

    [Fact]
    public async Task Untitled_event_takes_the_dictionary_text_and_long_title_is_cut()
    {
        var env = await StartAsync();
        await RunAsync(env.Tenant.Id);
        string longTitle = new('a', 1000);
        Google.AddEvent(env.Code, env.CalendarId, null, WholeHour(3));
        Google.AddEvent(env.Code, env.CalendarId, longTitle, WholeHour(4));

        await RunAsync(env.Tenant.Id);

        Guid tenantId = env.Tenant.Id;
        Assert.Equal(2, await ActivityCountAsync(tenantId));
        Assert.Equal(1, await CountAsync(
            tenantId, $"SELECT COUNT(*) AS [Value] FROM [crm].[Activities] WHERE [TenantId] = {tenantId} AND [Subject] = {"(Başlıksız)"}"));
        Assert.Equal(1, await CountAsync(
            tenantId,
            $"SELECT COUNT(*) AS [Value] FROM [crm].[Activities] WHERE [TenantId] = {tenantId} AND [Subject] LIKE {"aaaa%"} AND LEN([Subject]) < {1000}"));
    }

    // ---- Sınır ve yetki ----

    [Fact]
    public async Task At_most_ten_events_are_imported_per_run_and_the_rest_follow()
    {
        var env = await StartAsync();
        await RunAsync(env.Tenant.Id);
        for (int i = 0; i < 12; i++)
        {
            Google.AddEvent(env.Code, env.CalendarId, $"Olay {i}", WholeHour(3).AddHours(i));
        }

        await RunAsync(env.Tenant.Id);

        Assert.Equal(10, await ActivityCountAsync(env.Tenant.Id));
        Assert.Equal("inbound-backlog", (await StatusAsync(env)).LastSyncError);

        await RunAsync(env.Tenant.Id);

        Guid tenantId = env.Tenant.Id;
        Assert.Equal(12, await ActivityCountAsync(tenantId));
        Assert.Equal(12, await CountAsync(
            tenantId, $"SELECT COUNT(DISTINCT [Subject]) AS [Value] FROM [crm].[Activities] WHERE [TenantId] = {tenantId}"));
    }

    [Fact]
    public async Task Owner_without_write_permission_gets_no_activity_or_link()
    {
        var env = await StartAsync();
        await RunAsync(env.Tenant.Id);
        Google.AddEvent(env.Code, env.CalendarId, "İlk", WholeHour(3));
        await RunAsync(env.Tenant.Id);
        await factory.CreateRoleAsync(env.Tenant.Id, [CompaniesRead, ActivitiesRead], RecordScope.All, env.User);
        Google.AddEvent(env.Code, env.CalendarId, "Toplantı", WholeHour(4));
        int listings = env.ModulixListings;

        await RunAsync(env.Tenant.Id);

        Guid tenantId = env.Tenant.Id;
        // Takvim listelendi (tur çalıştı) ama yeni olay tek tek okunmadı.
        Assert.True(env.ModulixListings > listings);
        Assert.Equal(1, env.SingleReads);
        Assert.Equal(1, await ActivityCountAsync(tenantId));
        Assert.Equal(1, await CountAsync(tenantId, $"SELECT COUNT(*) AS [Value] FROM [crm].[CalendarEventLinks] WHERE [TenantId] = {tenantId}"));
    }

    // ---- Ek kapsam, kayıp takvim, yeniden bağlanma, ayar ----

    [Fact]
    public async Task Google_connection_without_the_extra_scope_asks_to_reconnect()
    {
        var env = await ConnectAsync("google", create: false, grantRequested: false);
        Assert.DoesNotContain(AppScope, env.RequestedScope, StringComparison.Ordinal);
        await Jobs.SetEnabledAsync(factory, host, env.Tenant, "true", CreateKey);
        await Jobs.CreateAsync(env.Client, env.User.Id, "CRM toplantısı", DateTimeOffset.UtcNow.AddDays(2));

        await RunAsync(env.Tenant.Id);

        Assert.Equal(0, env.CalendarPosts);
        Assert.Single(env.Events);
        Assert.True((await StatusAsync(env)).NeedsExtraPermission);

        Assert.Equal(HttpStatusCode.NoContent, (await env.Client.DeleteAsync(Sync)).StatusCode);
        Assert.Contains(AppScope, await RequestedScopeAsync(env.Client, "google"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Deleted_modulix_calendar_is_reported_and_not_recreated()
    {
        var env = await StartAsync();
        await RunAsync(env.Tenant.Id);
        string calendarId = env.CalendarId;
        Google.AddEvent(env.Code, calendarId, "İçeri alınan", WholeHour(3));
        await RunAsync(env.Tenant.Id);
        Guid imported = await SingleActivityIdAsync(env.Tenant.Id);
        ActivityDto own = await Jobs.CreateAsync(env.Client, env.User.Id, "CRM toplantısı", DateTimeOffset.UtcNow.AddDays(2));
        await RunAsync(env.Tenant.Id);
        Assert.True(Google.CalendarsOf(env.Code).TryRemove(calendarId, out _));
        DateTimeOffset later = DateTimeOffset.UtcNow.AddMinutes(1);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = {"Yeni konu"}, [UpdatedAt] = {later} WHERE [Id] IN ({own.Id}, {imported})");

        await RunAsync(env.Tenant.Id);
        await RunAsync(env.Tenant.Id);

        CalendarSyncStatusDto status = await StatusAsync(env);
        Assert.True(status.ModulixCalendarMissing);
        Assert.Equal("modulix-calendar-missing", status.LastSyncError);
        Assert.Equal(1, env.CalendarPosts);
        // Birincil takvimin yaması sürer; içeri alınan olay birincile kopyalanmaz.
        Assert.Single(env.Events);
        Assert.Equal("Yeni konu", env.Events.Values.Single()["summary"]!.GetValue<string>());
    }

    [Fact]
    public async Task Reconnect_keeps_the_calendar_and_does_not_import_old_events_again()
    {
        var env = await StartAsync();
        await RunAsync(env.Tenant.Id);
        string calendarId = env.CalendarId;
        string eventId = Google.AddEvent(env.Code, calendarId, "Toplantı", WholeHour(3));
        await RunAsync(env.Tenant.Id);
        Assert.Equal(1, await ActivityCountAsync(env.Tenant.Id));
        // Olay yeni bağlantıdan epey önce oluşmuş sayılır.
        env.ModulixEvents[eventId]["created"] = DateTimeOffset.UtcNow.AddHours(-2).ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(HttpStatusCode.NoContent, (await env.Client.DeleteAsync(Sync)).StatusCode);
        await CompleteAsync(env.Client, "google", env.Code, grantRequested: true);
        Google.AddEvent(env.Code, calendarId, "Sonraki", WholeHour(4));

        await RunAsync(env.Tenant.Id);
        await RunAsync(env.Tenant.Id);

        Assert.Equal(1, env.CalendarPosts);
        Assert.Equal(2, await ActivityCountAsync(env.Tenant.Id));
        // İçeri alınmış aktiviteler yeniden bağlanınca birincil takvime kopyalanmaz: bağları yeni bağlantıya taşınır.
        Assert.Empty(env.Events);
    }

    [Fact]
    public async Task Disabled_create_setting_opens_and_reads_no_calendar()
    {
        var env = await ConnectAsync("google", create: false);
        await Jobs.CreateAsync(env.Client, env.User.Id, "CRM toplantısı", DateTimeOffset.UtcNow.AddDays(2));

        await RunAsync(env.Tenant.Id);
        await RunAsync(env.Tenant.Id);

        Assert.DoesNotContain(AppScope, env.RequestedScope, StringComparison.Ordinal);
        Assert.Single(env.Events);
        Assert.Equal(0, env.CalendarPosts);
        Assert.All(env.Requests, r => Assert.Contains("/calendars/primary/", r.Path, StringComparison.Ordinal));
        CalendarSyncStatusDto status = await StatusAsync(env);
        Assert.False(status.CreatesFromCalendar);
        Assert.False(status.NeedsExtraPermission);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Reconnect_without_setting_or_extra_scope_does_not_copy_imported_events(bool create, bool grantRequested)
    {
        var env = await StartAsync();
        await RunAsync(env.Tenant.Id);
        string eventId = Google.AddEvent(env.Code, env.CalendarId, "İçeri alınan", WholeHour(3));
        await RunAsync(env.Tenant.Id);
        Assert.Equal(1, await ActivityCountAsync(env.Tenant.Id));
        Assert.Equal(HttpStatusCode.NoContent, (await env.Client.DeleteAsync(Sync)).StatusCode);
        await Jobs.SetEnabledAsync(factory, host, env.Tenant, create ? "true" : "false", CreateKey);
        await CompleteAsync(env.Client, "google", env.Code, grantRequested);
        await Jobs.CreateAsync(env.Client, env.User.Id, "CRM toplantısı", DateTimeOffset.UtcNow.AddDays(2));

        await RunAsync(env.Tenant.Id);
        await RunAsync(env.Tenant.Id);

        // Birincil takvime yalnız CRM aktivitesi yazılır; içeri alınanın bağı yeni bağlantıdadır.
        Assert.Equal("CRM toplantısı", Assert.Single(env.Events).Value["summary"]!.GetValue<string>());
        Assert.True(env.ModulixEvents.ContainsKey(eventId));
        Guid tenantId = env.Tenant.Id;
        Assert.Equal(1, await CountAsync(
            tenantId,
            $"SELECT COUNT(*) AS [Value] FROM [crm].[CalendarEventLinks] AS l JOIN [crm].[CalendarConnections] AS c ON c.[Id] = l.[ConnectionId] WHERE l.[TenantId] = {tenantId} AND l.[ExternalEventId] = {eventId} AND c.[RevokedAt] IS NULL"));
    }

    // ---- Gizlilik, birikme ve kayıp takvim ----

    [Fact]
    public async Task Imported_event_made_private_is_not_written_to_crm()
    {
        var env = await StartAsync();
        await RunAsync(env.Tenant.Id);
        string eventId = Google.AddEvent(env.Code, env.CalendarId, "Toplantı", WholeHour(3));
        await RunAsync(env.Tenant.Id);
        Guid id = await SingleActivityIdAsync(env.Tenant.Id);
        int reads = env.SingleReads;
        Google.ChangeIn(env.Code, env.CalendarId, eventId, e =>
        {
            e["visibility"] = "private";
            e["summary"] = "Doktor randevusu";
        });

        await RunAsync(env.Tenant.Id);

        Assert.True(env.SingleReads > reads);
        Assert.Equal("Toplantı", (await ReadAsync(env, id)).Subject);
        Assert.Equal("Doktor randevusu", env.ModulixEvents[eventId]["summary"]!.GetValue<string>());
    }

    [Fact]
    public async Task Microsoft_patch_of_an_imported_event_keeps_sensitivity_and_show_as()
    {
        var env = await ConnectAsync("microsoft");
        await RunAsync(env.Tenant.Id);
        string calendarId = Microsoft365.CalendarsOf(env.Code).Keys.Single();
        Microsoft365.AddEvent(env.Code, calendarId, "Toplantı", WholeHour(3).UtcDateTime);
        await RunAsync(env.Tenant.Id);
        Guid imported = await SingleActivityIdAsync(env.Tenant.Id);
        ActivityDto own = await Jobs.CreateAsync(env.Client, env.User.Id, "CRM toplantısı", DateTimeOffset.UtcNow.AddDays(2));
        await RunAsync(env.Tenant.Id);
        DateTimeOffset later = DateTimeOffset.UtcNow.AddMinutes(1);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = {"İçeri yeni"}, [UpdatedAt] = {later} WHERE [Id] = {imported}");
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = {"Birincil yeni"}, [UpdatedAt] = {later} WHERE [Id] = {own.Id}");

        await RunAsync(env.Tenant.Id);

        var patches = Microsoft365.RequestsOf(env.Code).Where(r => r.Method == "PATCH").Select(r => JsonNode.Parse(r.Body)!.AsObject()).ToList();
        JsonObject modulix = patches.Single(p => p["subject"]!.GetValue<string>() == "İçeri yeni");
        Assert.False(modulix.ContainsKey("sensitivity"));
        Assert.False(modulix.ContainsKey("showAs"));
        JsonObject primary = patches.Single(p => p["subject"]!.GetValue<string>() == "Birincil yeni");
        Assert.True(primary.ContainsKey("sensitivity"));
        Assert.True(primary.ContainsKey("showAs"));
    }

    [Fact]
    public async Task New_event_backlog_does_not_hold_primary_patches()
    {
        var env = await StartAsync();
        await RunAsync(env.Tenant.Id);
        ActivityDto own = await Jobs.CreateAsync(env.Client, env.User.Id, "CRM toplantısı", DateTimeOffset.UtcNow.AddDays(2));
        await RunAsync(env.Tenant.Id);
        for (int i = 0; i < 12; i++)
        {
            Google.AddEvent(env.Code, env.CalendarId, $"Olay {i}", WholeHour(3).AddHours(i));
        }

        DateTimeOffset later = DateTimeOffset.UtcNow.AddMinutes(1);
        await SqlAsync(env.Tenant.Id, $"UPDATE [crm].[Activities] SET [Subject] = {"Yeni konu"}, [UpdatedAt] = {later} WHERE [Id] = {own.Id}");

        await RunAsync(env.Tenant.Id);

        Assert.Equal(11, await ActivityCountAsync(env.Tenant.Id));
        Assert.Equal("Yeni konu", env.Events.Values.Single()["summary"]!.GetValue<string>());
        Assert.Equal("inbound-backlog", (await StatusAsync(env)).LastSyncError);
    }

    [Fact]
    public async Task Deleted_microsoft_modulix_calendar_is_reported()
    {
        var env = await ConnectAsync("microsoft");
        await RunAsync(env.Tenant.Id);
        Assert.False((await StatusAsync(env)).ModulixCalendarMissing);
        Assert.True(Microsoft365.CalendarsOf(env.Code).TryRemove(Microsoft365.CalendarsOf(env.Code).Keys.Single(), out _));

        await RunAsync(env.Tenant.Id);

        CalendarSyncStatusDto status = await StatusAsync(env);
        Assert.True(status.ModulixCalendarMissing);
        Assert.Equal("modulix-calendar-missing", status.LastSyncError);
        Assert.Empty(Microsoft365.CalendarsOf(env.Code));
    }

    // ---- Tenant izolasyonu ----

    [Fact]
    public async Task Import_stays_inside_its_tenant_and_calendar_is_not_shared()
    {
        var a = await StartAsync();
        await RunAsync(a.Tenant.Id);
        Google.AddEvent(a.Code, a.CalendarId, "A toplantısı", WholeHour(3));
        // İki tenant'ta da hesap e-postası aynıdır.
        var b = await StartAsync();
        int before = a.Requests.Count;

        await RunAsync(b.Tenant.Id);

        Assert.Equal(before, a.Requests.Count);
        Assert.Equal(1, b.CalendarPosts);
        Assert.NotEqual(a.CalendarId, b.CalendarId);
        Assert.Equal(0, await ActivityCountAsync(b.Tenant.Id));

        await RunAsync(a.Tenant.Id);

        Assert.Equal(1, await ActivityCountAsync(a.Tenant.Id));
        Assert.Equal(0, await ActivityCountAsync(b.Tenant.Id));
    }

    // ---- Yardımcılar ----

    private sealed record Env(Tenant Tenant, ModulixUser User, HttpClient Client, string Code, string RequestedScope)
    {
        public ConcurrentDictionary<string, JsonNode> Events => Google.EventsOf(Code);

        public string CalendarId => Google.CalendarsOf(Code).Keys.Single();

        public ConcurrentDictionary<string, JsonNode> ModulixEvents => Google.CalendarsOf(Code)[CalendarId];

        public IReadOnlyCollection<(string Method, string Path, string Query)> Requests => Google.RequestsOf(Code);

        public int CalendarPosts => Requests.Count(r => r.Method == "POST" && r.Path.EndsWith("/calendar/v3/calendars", StringComparison.Ordinal));

        public int SingleReads => Requests.Count(r => r.Method == "GET" && r.Path.Contains("/events/", StringComparison.Ordinal));

        public int ModulixListings => Requests.Count(
            r => r.Method == "GET" && r.Path.EndsWith($"/calendars/{CalendarId}/events", StringComparison.Ordinal));

        public int Count(string method) => Requests.Count(r => r.Method == method);
    }

    private Task<Env> StartAsync() => ConnectAsync("google");

    private async Task<Env> ConnectAsync(string provider, bool create = true, bool grantRequested = true)
    {
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await Jobs.SetEnabledAsync(factory, host, tenant, "true");
        await Jobs.SetEnabledAsync(factory, host, tenant, "true", InboundKey);
        if (create)
        {
            await Jobs.SetEnabledAsync(factory, host, tenant, "true", CreateKey);
        }

        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, ActivitiesRead, ActivitiesWrite], RecordScope.All, user);
        HttpClient client = await Jobs.LoginAsync(host, user.Email!);
        string code = $"ok.{Guid.NewGuid():N}";
        string scope = await CompleteAsync(client, provider, code, grantRequested);
        return new Env(tenant, user, client, code, scope);
    }

    private static async Task<Uri> BeginAsync(HttpClient client, string provider)
    {
        var begin = await client.PostAsync($"{Sync}/connect/{provider}", null);
        Assert.True(begin.StatusCode == HttpStatusCode.OK, await begin.Content.ReadAsStringAsync());
        return new Uri((await begin.Content.ReadFromJsonAsync<CalendarSyncConnectDto>())!.AuthorizationUrl);
    }

    private static async Task<string> RequestedScopeAsync(HttpClient client, string provider) =>
        QueryHelpers.ParseQuery((await BeginAsync(client, provider)).Query)["scope"].ToString();

    // Bağlantıyı tamamlar; istenen kapsamı döner.
    private static async Task<string> CompleteAsync(HttpClient client, string provider, string code, bool grantRequested)
    {
        Uri url = await BeginAsync(client, provider);
        var query = QueryHelpers.ParseQuery(url.Query);
        string scope = query["scope"].ToString();
        if (provider == "google")
        {
            Google.GrantedScopes[code] = grantRequested ? scope : EventsScope;
        }

        var complete = await client.PostAsJsonAsync(
            $"{Sync}/connect/complete", new CompleteCalendarSyncRequest(code, query["state"].ToString()));
        Assert.True(complete.StatusCode == HttpStatusCode.OK, await complete.Content.ReadAsStringAsync());
        return scope;
    }

    private static DateTimeOffset WholeHour(int days) => new(DateTime.UtcNow.Date.AddDays(days).AddHours(9), TimeSpan.Zero);

    private static async Task<ActivityDto> ReadAsync(Env env, Guid id) =>
        (await env.Client.GetFromJsonAsync<ActivityDto>($"/api/crm/activities/{id}"))!;

    private static async Task<CalendarSyncStatusDto> StatusAsync(Env env) =>
        (await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!;

    private async Task RunAsync(Guid tenantId)
    {
        ModuleJobRun run = await host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(Job, tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
    }

    private Task<int> ActivityCountAsync(Guid tenantId) =>
        CountAsync(tenantId, $"SELECT COUNT(*) AS [Value] FROM [crm].[Activities] WHERE [TenantId] = {tenantId}");

    private async Task<Guid> SingleActivityIdAsync(Guid tenantId)
    {
        using var scope = factory.OpenScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database
            .SqlQuery<Guid>($"SELECT [Id] AS [Value] FROM [crm].[Activities] WHERE [TenantId] = {tenantId}")
            .SingleAsync();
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
}
