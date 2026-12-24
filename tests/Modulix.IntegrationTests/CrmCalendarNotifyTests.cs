using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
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
using Modulix.Shared.Crm;
using static Modulix.Modules.Crm.CrmModule.Permissions;
using Jobs = Modulix.IntegrationTests.CrmCalendarSyncJobTests;
using Microsoft365Tests = Modulix.IntegrationTests.CrmCalendarSyncMicrosoftTests;

namespace Modulix.IntegrationTests;

/// <summary>
/// Takvim sağlayıcısından anlık bildirim (sahte sağlayıcılar, zamanlayıcı kapalı): abonelik kurma ve yenileme, herkese açık uç, bildirim işi,
/// tenant izolasyonu, yetki ve sırrın sızmaması.
/// </summary>
public sealed class CrmCalendarNotifyTests : IClassFixture<ModulixApiFactory>
{
    private const string SyncJob = "crm.calendar-sync";
    private const string NotifyJob = "crm.calendar-notify";
    private const string Sync = "/api/crm/calendar-sync";
    private const string InboundKey = "crm.calendar-sync.inbound.enabled";
    private const string PublicBaseUrl = "https://crm.example.test";

    private static readonly Jobs.FakeGoogle Google = new();
    private static readonly Microsoft365Tests.FakeMicrosoft Microsoft365 = new();

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;

    public CrmCalendarNotifyTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = Host("calendar-notify", PublicBaseUrl);
    }

    // ---- Abonelik kurma ve yenileme ----

    [Fact]
    public async Task Google_channel_is_created_once_with_a_hashed_secret()
    {
        Env env = await StartAsync("google");

        await RunAsync(env, SyncJob);

        JsonNode watch = Assert.Single(Google.WatchesOf(env.Code));
        Assert.Equal($"{PublicBaseUrl}/api/public/crm/calendar-notify/{env.Tenant.Id:N}/google", watch["address"]!.GetValue<string>());
        string token = watch["token"]!.GetValue<string>();
        Assert.Equal(43, token.Length);
        string channelId = watch["id"]!.GetValue<string>();
        Assert.True(Guid.TryParseExact(channelId, "N", out _));
        Assert.Equal(channelId, await ChannelTextAsync(env.Tenant.Id, "ChannelId"));
        string hash = await ChannelTextAsync(env.Tenant.Id, "SecretHash");
        Assert.NotEmpty(hash);
        Assert.NotEqual(token, hash);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token))), hash);

        await RunAsync(env, SyncJob);
        Assert.Single(Google.WatchesOf(env.Code));
        Assert.Equal(1, await ChannelCountAsync(env.Tenant.Id));
    }

    [Fact]
    public async Task Microsoft_subscription_is_created_once_for_the_default_calendar()
    {
        Env env = await StartAsync("microsoft");

        await RunAsync(env, SyncJob);

        JsonNode body = Assert.Single(SubscriptionPosts(env));
        Assert.Equal($"{PublicBaseUrl}/api/public/crm/calendar-notify/{env.Tenant.Id:N}/microsoft", body["notificationUrl"]!.GetValue<string>());
        Assert.Equal("me/events", body["resource"]!.GetValue<string>());
        string state = body["clientState"]!.GetValue<string>();
        Assert.Equal(43, state.Length);
        Assert.NotEqual(state, await ChannelTextAsync(env.Tenant.Id, "SecretHash"));

        await RunAsync(env, SyncJob);
        Assert.Single(SubscriptionPosts(env));
        Assert.Equal(1, await ChannelCountAsync(env.Tenant.Id));
    }

    [Fact]
    public async Task Expiring_google_channel_is_replaced_and_the_old_one_stopped()
    {
        Env env = await StartAsync("google");
        await RunAsync(env, SyncJob);
        string oldChannel = await ChannelTextAsync(env.Tenant.Id, "ChannelId");
        string oldResource = await ChannelTextAsync(env.Tenant.Id, "ExternalResourceId");
        await ExpireSoonAsync(env.Tenant.Id);

        await RunAsync(env, SyncJob);

        Assert.Equal(2, Google.WatchesOf(env.Code).Count);
        JsonNode stop = Assert.Single(Google.StopsOf(env.Code));
        Assert.Equal(oldChannel, stop["id"]!.GetValue<string>());
        Assert.Equal(oldResource, stop["resourceId"]!.GetValue<string>());
        Assert.NotEqual(oldChannel, await ChannelTextAsync(env.Tenant.Id, "ChannelId"));
        Assert.Equal(1, await ChannelCountAsync(env.Tenant.Id));
    }

    [Fact]
    public async Task Expiring_microsoft_subscription_is_patched_and_recreated_when_gone()
    {
        Env env = await StartAsync("microsoft");
        await RunAsync(env, SyncJob);
        string first = await ChannelTextAsync(env.Tenant.Id, "ExternalResourceId");
        await ExpireSoonAsync(env.Tenant.Id);

        await RunAsync(env, SyncJob);

        Assert.Single(SubscriptionPatches(env));
        Assert.Single(SubscriptionPosts(env));
        Assert.Equal(first, await ChannelTextAsync(env.Tenant.Id, "ExternalResourceId"));

        Microsoft365.SubscriptionGone[env.Code] = true;
        await ExpireSoonAsync(env.Tenant.Id);
        await RunAsync(env, SyncJob);

        Assert.Equal(2, SubscriptionPatches(env).Count);
        Assert.Equal(2, SubscriptionPosts(env).Count);
        Assert.NotEqual(first, await ChannelTextAsync(env.Tenant.Id, "ExternalResourceId"));
    }

    [Fact]
    public async Task Watch_failure_keeps_the_connection_healthy_and_is_retried_later()
    {
        Env env = await StartAsync("google");
        Google.WatchErrors[env.Code] = HttpStatusCode.InternalServerError;

        await RunAsync(env, SyncJob);

        CalendarSyncStatusDto status = (await env.Client.GetFromJsonAsync<CalendarSyncStatusDto>(Sync))!;
        Assert.Null(status.LastSyncError);
        Assert.NotNull(status.LastSyncedAt);
        Assert.Single(Google.EventsOf(env.Code));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid tenantId = env.Tenant.Id;
        DateTimeOffset low = now.AddHours(24);
        DateTimeOffset high = now.AddHours(26);
        Assert.Equal(1, await CountAsync(
            tenantId,
            $"SELECT COUNT(*) AS [Value] FROM [crm].[CalendarChannels] WHERE [TenantId] = {tenantId} AND [ExternalResourceId] IS NULL AND [SecretHash] IS NULL AND [ExpiresAt] BETWEEN {low} AND {high}"));

        // Yeniden deneme zamanı gelmeden çağrı yok.
        Google.WatchErrors.TryRemove(env.Code, out _);
        await RunAsync(env, SyncJob);
        Assert.Empty(Google.WatchesOf(env.Code));

        await ExpireSoonAsync(tenantId);
        await RunAsync(env, SyncJob);
        Assert.Single(Google.WatchesOf(env.Code));
        Assert.NotEmpty(await ChannelTextAsync(tenantId, "SecretHash"));
    }

    [Fact]
    public async Task Channel_is_removed_when_inbound_is_turned_off_or_connection_is_closed()
    {
        Env off = await StartAsync("google");
        Env closed = await StartAsync("google");
        await RunAsync(off, SyncJob);
        await RunAsync(closed, SyncJob);
        Assert.Equal(1, await ChannelCountAsync(off.Tenant.Id));
        Assert.Equal(1, await ChannelCountAsync(closed.Tenant.Id));

        await Jobs.SetEnabledAsync(factory, host, off.Tenant, "false", InboundKey);
        Assert.Equal(HttpStatusCode.NoContent, (await closed.Client.DeleteAsync(Sync)).StatusCode);
        // Bağlantı kesilince satır iş beklenmeden silinir.
        Assert.Equal(0, await ChannelCountAsync(closed.Tenant.Id));
        await RunAsync(off, SyncJob);
        await RunAsync(closed, SyncJob);

        Assert.Equal(0, await ChannelCountAsync(off.Tenant.Id));
        Assert.Equal(0, await ChannelCountAsync(closed.Tenant.Id));
    }

    [Theory]
    [InlineData("calendar-notify-no-address", "")]
    [InlineData("calendar-notify-http-address", "http://crm.example.test")]
    public async Task No_channel_without_a_usable_public_address(string key, string address)
    {
        WebApplicationFactory<Program> server = Host(key, address);
        Env google = await StartAsync("google", server);
        Env microsoft = await StartAsync("microsoft", server);

        await RunAsync(google, SyncJob);
        await RunAsync(microsoft, SyncJob);

        // Tur gerçekten çalıştı: olaylar yazıldı.
        Assert.Single(Google.EventsOf(google.Code));
        Assert.Single(Microsoft365.EventsOf(microsoft.Code));
        Assert.Empty(Google.WatchesOf(google.Code));
        Assert.Empty(SubscriptionPosts(microsoft));
        Assert.Equal(0, await ChannelCountAsync(google.Tenant.Id));
        Assert.Equal(0, await ChannelCountAsync(microsoft.Tenant.Id));
    }

    // ---- Herkese açık uç ve bildirim işi ----

    [Fact]
    public async Task Google_notification_marks_the_connection_and_the_job_reads_the_change()
    {
        Env env = await StartAsync("google");
        await RunAsync(env, SyncJob);
        string eventId = Assert.Single(Google.EventsOf(env.Code)).Key;
        Google.Change(env.Code, eventId, e => e["summary"] = "Takvimden değişti");
        await AgeAttemptsAsync(env.Tenant.Id);

        Assert.Equal(HttpStatusCode.Accepted, await NotifyGoogleAsync(env.Tenant.Id, env));
        Assert.Equal(1, await NotifiedCountAsync(env.Tenant.Id));
        await RunAsync(env, NotifyJob);

        Assert.Equal("Takvimden değişti", await SubjectAsync(env));
        Assert.Equal(0, await NotifiedCountAsync(env.Tenant.Id));
    }

    [Fact]
    public async Task Sync_state_message_is_accepted_without_marking()
    {
        Env env = await StartAsync("google");
        await RunAsync(env, SyncJob);

        Assert.Equal(HttpStatusCode.Accepted, await NotifyGoogleAsync(env.Tenant.Id, env, state: "sync"));
        Assert.Equal(0, await NotifiedCountAsync(env.Tenant.Id));

        // Aynı kanal ve sırla olağan bildirim işaretler.
        Assert.Equal(HttpStatusCode.Accepted, await NotifyGoogleAsync(env.Tenant.Id, env));
        Assert.Equal(1, await NotifiedCountAsync(env.Tenant.Id));
    }

    [Fact]
    public async Task Unknown_or_wrong_references_are_accepted_but_mark_nothing()
    {
        Env a = await StartAsync("google");
        Env b = await StartAsync("google");
        await RunAsync(a, SyncJob);
        await RunAsync(b, SyncJob);
        JsonNode watch = Assert.Single(Google.WatchesOf(b.Code));
        string channel = watch["id"]!.GetValue<string>();
        string secret = watch["token"]!.GetValue<string>();

        Assert.Equal(HttpStatusCode.Accepted, await PostGoogleAsync(b.Tenant.Id, channel, new string('x', 43)));
        Assert.Equal(HttpStatusCode.Accepted, await PostGoogleAsync(b.Tenant.Id, Guid.NewGuid().ToString("N"), secret));
        Assert.Equal(HttpStatusCode.Accepted, await PostGoogleAsync(Guid.NewGuid(), channel, secret));
        // A firmasının yolunda B'nin kanalı.
        Assert.Equal(HttpStatusCode.Accepted, await PostGoogleAsync(a.Tenant.Id, channel, secret));

        Assert.Equal(0, await NotifiedCountAsync(a.Tenant.Id));
        Assert.Equal(0, await NotifiedCountAsync(b.Tenant.Id));

        Assert.Equal(HttpStatusCode.Accepted, await PostGoogleAsync(b.Tenant.Id, channel, secret));
        Assert.Equal(1, await NotifiedCountAsync(b.Tenant.Id));
        Assert.Equal(0, await NotifiedCountAsync(a.Tenant.Id));
    }

    [Fact]
    public async Task Graph_validation_token_is_echoed_as_plain_text()
    {
        using HttpClient client = Anonymous(host);
        string url = $"/api/public/crm/calendar-notify/{Guid.NewGuid():N}/microsoft?validationToken=";

        HttpResponseMessage response = await client.PostAsync(url + Uri.EscapeDataString("abc<script>"), null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/plain", response.Content.Headers.ContentType!.MediaType);
        Assert.Equal("abc<script>", await response.Content.ReadAsStringAsync());
        Assert.Contains("nosniff", response.Headers.GetValues("X-Content-Type-Options"));
        Assert.True(response.Headers.CacheControl!.NoStore);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync(url + new string('a', 1025), null)).StatusCode);
    }

    [Fact]
    public async Task Graph_notification_needs_the_right_client_state_and_a_bounded_body()
    {
        Env env = await StartAsync("microsoft");
        await RunAsync(env, SyncJob);
        string state = Assert.Single(SubscriptionPosts(env))["clientState"]!.GetValue<string>();
        string subscription = await ChannelTextAsync(env.Tenant.Id, "ExternalResourceId");

        Assert.Equal(HttpStatusCode.Accepted, await PostGraphAsync(env.Tenant.Id, subscription, new string('x', 43)));
        Assert.Equal(0, await NotifiedCountAsync(env.Tenant.Id));

        using (HttpClient client = Anonymous(host))
        {
            var large = new StringContent(new string('a', 70_000), Encoding.UTF8, "application/json");
            HttpResponseMessage response = await client.PostAsync($"/api/public/crm/calendar-notify/{env.Tenant.Id:N}/microsoft", large);
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }

        Assert.Equal(HttpStatusCode.Accepted, await PostGraphAsync(env.Tenant.Id, subscription, state));
        Assert.Equal(1, await NotifiedCountAsync(env.Tenant.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Notification_is_ignored_when_the_module_is_closed_or_read_only(bool readOnly)
    {
        Env env = await StartAsync("google");
        await RunAsync(env, SyncJob);
        if (readOnly)
        {
            await factory.SetEntitlementEndAsync(env.Tenant.Id, CrmModule.ModuleKey, DateTimeOffset.UtcNow.AddDays(-400));
        }
        else
        {
            await factory.SetModuleAsync(env.Tenant.Id, CrmModule.ModuleKey, enabled: false);
        }

        Assert.Equal(HttpStatusCode.Accepted, await NotifyGoogleAsync(env.Tenant.Id, env));
        Assert.Equal(0, await NotifiedCountAsync(env.Tenant.Id));

        // Lisans geri gelince aynı kanal ve sır işaretler: yukarıdaki istek yalnız lisans yüzünden yok sayıldı.
        if (readOnly)
        {
            await factory.SetEntitlementEndAsync(env.Tenant.Id, CrmModule.ModuleKey, validUntil: null);
        }
        else
        {
            await factory.SetModuleAsync(env.Tenant.Id, CrmModule.ModuleKey, enabled: true);
        }

        Assert.Equal(HttpStatusCode.Accepted, await NotifyGoogleAsync(env.Tenant.Id, env));
        Assert.Equal(1, await NotifiedCountAsync(env.Tenant.Id));
    }

    [Fact]
    public async Task Graph_reference_of_another_tenant_marks_nothing()
    {
        Env a = await StartAsync("microsoft");
        Env b = await StartAsync("microsoft");
        await RunAsync(a, SyncJob);
        await RunAsync(b, SyncJob);
        string state = Assert.Single(SubscriptionPosts(b))["clientState"]!.GetValue<string>();
        string subscription = await ChannelTextAsync(b.Tenant.Id, "ExternalResourceId");

        Assert.Equal(HttpStatusCode.Accepted, await PostGraphAsync(a.Tenant.Id, subscription, state));
        Assert.Equal(0, await NotifiedCountAsync(a.Tenant.Id));
        Assert.Equal(0, await NotifiedCountAsync(b.Tenant.Id));

        Assert.Equal(HttpStatusCode.Accepted, await PostGraphAsync(b.Tenant.Id, subscription, state));
        Assert.Equal(1, await NotifiedCountAsync(b.Tenant.Id));
        Assert.Equal(0, await NotifiedCountAsync(a.Tenant.Id));
    }

    [Fact]
    public async Task Malformed_graph_body_is_accepted_without_marking()
    {
        Env env = await StartAsync("microsoft");
        await RunAsync(env, SyncJob);
        string state = Assert.Single(SubscriptionPosts(env))["clientState"]!.GetValue<string>();
        string subscription = await ChannelTextAsync(env.Tenant.Id, "ExternalResourceId");

        using (HttpClient client = Anonymous(host))
        {
            var broken = new StringContent("{\"value\": [", Encoding.UTF8, "application/json");
            HttpResponseMessage response = await client.PostAsync($"/api/public/crm/calendar-notify/{env.Tenant.Id:N}/microsoft", broken);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }

        Assert.Equal(0, await NotifiedCountAsync(env.Tenant.Id));
        Assert.Equal(HttpStatusCode.Accepted, await PostGraphAsync(env.Tenant.Id, subscription, state));
        Assert.Equal(1, await NotifiedCountAsync(env.Tenant.Id));
    }

    [Fact]
    public async Task Address_limit_applies_across_tenant_paths()
    {
        WebApplicationFactory<Program> limited = factory.SharedHost(
            "calendar-notify-ip-limited", builder => builder.UseSetting("CrmCalendarNotifyPublic:IpRateLimitPerMinute", "2"));
        using HttpClient client = Anonymous(limited);
        Task<HttpResponseMessage> Send(string provider) =>
            client.PostAsync($"/api/public/crm/calendar-notify/{Guid.NewGuid():N}/{provider}", null);

        Assert.Equal(HttpStatusCode.Accepted, (await Send("google")).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await Send("google")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await Send("google")).StatusCode);
        // Sayaç sağlayıcı başınadır.
        Assert.Equal(HttpStatusCode.Accepted, (await Send("microsoft")).StatusCode);
    }

    [Fact]
    public async Task Requests_above_the_rate_limit_are_rejected()
    {
        WebApplicationFactory<Program> limited = factory.SharedHost(
            "calendar-notify-limited", builder => builder.UseSetting("CrmCalendarNotifyPublic:RateLimitPerMinute", "2"));
        using HttpClient client = Anonymous(limited);
        string url = $"/api/public/crm/calendar-notify/{Guid.NewGuid():N}/google";

        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync(url, null)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await client.PostAsync(url, null)).StatusCode);
    }

    [Fact]
    public async Task Job_processes_only_notified_connections()
    {
        Env first = await StartAsync("google");
        Env second = await ConnectAsync(first.Tenant, "google", host);
        await RunAsync(first, SyncJob);
        await AgeAttemptsAsync(first.Tenant.Id);
        int calls = Google.RequestsOf(first.Code).Count;
        int otherCalls = Google.RequestsOf(second.Code).Count;
        int otherRefreshes = Google.RefreshesOf(second.Code);

        await NotifyGoogleAsync(first.Tenant.Id, first);
        await RunAsync(first, NotifyJob);

        Assert.True(Google.RequestsOf(first.Code).Count > calls);
        Assert.Equal(otherCalls, Google.RequestsOf(second.Code).Count);
        Assert.Equal(otherRefreshes, Google.RefreshesOf(second.Code));
    }

    [Fact]
    public async Task Recently_attempted_connection_waits_and_keeps_the_mark()
    {
        Env env = await StartAsync("google");
        await RunAsync(env, SyncJob);
        await NotifyGoogleAsync(env.Tenant.Id, env);
        int calls = Google.RequestsOf(env.Code).Count;

        await RunAsync(env, NotifyJob);

        Assert.Equal(calls, Google.RequestsOf(env.Code).Count);
        Assert.Equal(1, await NotifiedCountAsync(env.Tenant.Id));

        await AgeAttemptsAsync(env.Tenant.Id);
        await RunAsync(env, NotifyJob);
        Assert.True(Google.RequestsOf(env.Code).Count > calls);
        Assert.Equal(0, await NotifiedCountAsync(env.Tenant.Id));
    }

    // ---- Yetki ----

    [Fact]
    public async Task Notification_does_not_change_the_activity_without_write_permission()
    {
        Env env = await StartAsync("google");
        await RunAsync(env, SyncJob);
        string eventId = Assert.Single(Google.EventsOf(env.Code)).Key;
        await factory.CreateRoleAsync(env.Tenant.Id, [CompaniesRead, ActivitiesRead], RecordScope.All, env.User);
        Google.Change(env.Code, eventId, e => e["summary"] = "Yetkisiz değişiklik");
        await AgeAttemptsAsync(env.Tenant.Id);
        int calls = Google.RequestsOf(env.Code).Count;

        await NotifyGoogleAsync(env.Tenant.Id, env);
        await RunAsync(env, NotifyJob);

        Assert.True(Google.RequestsOf(env.Code).Count > calls);
        Assert.Equal("Görüşme", await SubjectAsync(env));
    }

    [Fact]
    public async Task Skipped_connection_without_read_permission_loses_the_mark()
    {
        Env env = await StartAsync("google");
        await RunAsync(env, SyncJob);
        await NotifyGoogleAsync(env.Tenant.Id, env);
        Assert.Equal(1, await NotifiedCountAsync(env.Tenant.Id));
        await factory.CreateRoleAsync(env.Tenant.Id, [CompaniesRead], RecordScope.All, env.User);
        await AgeAttemptsAsync(env.Tenant.Id);
        int calls = Google.RequestsOf(env.Code).Count;
        int refreshes = Google.RefreshesOf(env.Code);

        await RunAsync(env, NotifyJob);

        Assert.Equal(0, await NotifiedCountAsync(env.Tenant.Id));
        Assert.Equal(calls, Google.RequestsOf(env.Code).Count);
        Assert.Equal(refreshes, Google.RefreshesOf(env.Code));
    }

    // ---- Dışa aktarım ----

    [Fact]
    public async Task Export_does_not_contain_the_secret_hash()
    {
        Env env = await StartAsync("google");
        await RunAsync(env, SyncJob);
        string channelId = await ChannelTextAsync(env.Tenant.Id, "ChannelId");
        string hash = await ChannelTextAsync(env.Tenant.Id, "SecretHash");
        string token = Assert.Single(Google.WatchesOf(env.Code))["token"]!.GetValue<string>();

        string directory = Path.Combine(Path.GetTempPath(), "modulix-export-" + Guid.NewGuid().ToString("N"));
        try
        {
            using IServiceScope scope = factory.Services.CreateScope();
            await scope.ServiceProvider.GetRequiredService<ITenantDataTransfer>().ExportAsync(env.Tenant.Id, directory, CancellationToken.None);
            var contents = new List<string>();
            foreach (string file in Directory.EnumerateFiles(directory, "*.json"))
            {
                contents.Add(await File.ReadAllTextAsync(file));
            }

            Assert.Contains(contents, c => c.Contains(channelId, StringComparison.Ordinal));
            Assert.All(contents, c => Assert.DoesNotContain(hash, c, StringComparison.Ordinal));
            Assert.All(contents, c => Assert.DoesNotContain(token, c, StringComparison.Ordinal));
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

    private sealed record Env(Tenant Tenant, ModulixUser User, HttpClient Client, string Code, Guid ActivityId, WebApplicationFactory<Program> Server);

    private WebApplicationFactory<Program> Host(string key, string publicBaseUrl) => factory.SharedHost(key, builder =>
    {
        builder.UseSetting("App:PublicUrl", "https://app.modulix.test");
        builder.UseSetting("CalendarSync:PublicBaseUrl", publicBaseUrl);
        builder.UseSetting("CalendarSync:Google:ClientId", "test-client");
        builder.UseSetting("CalendarSync:Google:ClientSecret", "test-secret");
        builder.UseSetting("CalendarSync:Microsoft:ClientId", "ms-client");
        builder.UseSetting("CalendarSync:Microsoft:ClientSecret", "ms-secret");
        builder.UseSetting("Jobs:WorkerEnabled", "false");
        builder.ConfigureTestServices(services =>
        {
            services.AddHttpClient("crm.google-calendar").ConfigurePrimaryHttpMessageHandler(() => new Jobs.ForwardingHandler(Google));
            services.AddHttpClient("crm.microsoft-calendar")
                .ConfigurePrimaryHttpMessageHandler(() => new Microsoft365Tests.MicrosoftHandler(Microsoft365));
        });
    });

    /// <summary>Gelen yönü açık yeni firma, bağlı bir kullanıcı ve onun bir aktivitesi.</summary>
    private async Task<Env> StartAsync(string provider, WebApplicationFactory<Program>? server = null)
    {
        server ??= host;
        Tenant tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        await Jobs.SetEnabledAsync(factory, server, tenant, "true");
        await Jobs.SetEnabledAsync(factory, server, tenant, "true", InboundKey);
        return await ConnectAsync(tenant, provider, server);
    }

    private async Task<Env> ConnectAsync(Tenant tenant, string provider, WebApplicationFactory<Program> server)
    {
        ModulixUser user = await factory.CreateUserAsync(tenant);
        await factory.CreateRoleAsync(tenant.Id, [CompaniesRead, ActivitiesRead, ActivitiesWrite], RecordScope.All, user);
        HttpClient client = await Jobs.LoginAsync(server, user.Email!);
        HttpResponseMessage begin = await client.PostAsync($"{Sync}/connect/{provider}", null);
        Assert.True(begin.StatusCode == HttpStatusCode.OK, await begin.Content.ReadAsStringAsync());
        var url = new Uri((await begin.Content.ReadFromJsonAsync<CalendarSyncConnectDto>())!.AuthorizationUrl);
        string code = $"ok.{Guid.NewGuid():N}";
        HttpResponseMessage complete = await client.PostAsJsonAsync(
            $"{Sync}/connect/complete",
            new CompleteCalendarSyncRequest(code, QueryHelpers.ParseQuery(url.Query)["state"].ToString()));
        Assert.True(complete.StatusCode == HttpStatusCode.OK, await complete.Content.ReadAsStringAsync());
        ActivityDto activity = await Jobs.CreateAsync(client, user.Id, "Görüşme", DateTimeOffset.UtcNow.AddDays(2));
        return new Env(tenant, user, client, code, activity.Id, server);
    }

    private static async Task RunAsync(Env env, string job)
    {
        ModuleJobRun run = await env.Server.Services.GetRequiredService<ModuleJobRunner>()
            .RunTenantAsync(job, env.Tenant.Id, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
    }

    private static HttpClient Anonymous(WebApplicationFactory<Program> server) =>
        server.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });

    private async Task<HttpStatusCode> PostGoogleAsync(Guid tenantId, string channel, string token, string state = "exists")
    {
        using HttpClient client = Anonymous(host);
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/public/crm/calendar-notify/{tenantId:N}/google");
        request.Headers.Add("X-Goog-Channel-ID", channel);
        request.Headers.Add("X-Goog-Channel-Token", token);
        request.Headers.Add("X-Goog-Resource-State", state);
        return (await client.SendAsync(request)).StatusCode;
    }

    private Task<HttpStatusCode> NotifyGoogleAsync(Guid tenantId, Env env, string state = "exists")
    {
        JsonNode watch = Google.WatchesOf(env.Code)[^1];
        return PostGoogleAsync(tenantId, watch["id"]!.GetValue<string>(), watch["token"]!.GetValue<string>(), state);
    }

    private async Task<HttpStatusCode> PostGraphAsync(Guid tenantId, string subscription, string state)
    {
        using HttpClient client = Anonymous(host);
        var body = new { value = new[] { new { subscriptionId = subscription, clientState = state, changeType = "updated" } } };
        return (await client.PostAsJsonAsync($"/api/public/crm/calendar-notify/{tenantId:N}/microsoft", body)).StatusCode;
    }

    private static List<JsonNode> SubscriptionPosts(Env env) =>
        Microsoft365.RequestsOf(env.Code)
            .Where(r => r.Method == "POST" && r.Url.StartsWith("/v1.0/subscriptions", StringComparison.Ordinal))
            .Select(r => JsonNode.Parse(r.Body)!)
            .ToList();

    private static List<string> SubscriptionPatches(Env env) =>
        Microsoft365.RequestsOf(env.Code)
            .Where(r => r.Method == "PATCH" && r.Url.StartsWith("/v1.0/subscriptions/", StringComparison.Ordinal))
            .Select(r => r.Url)
            .ToList();

    private static async Task<string> SubjectAsync(Env env) =>
        (await env.Client.GetFromJsonAsync<ActivityDto>($"/api/crm/activities/{env.ActivityId}"))!.Subject;

    private async Task SqlAsync(Guid tenantId, FormattableString sql)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database.ExecuteSqlAsync(sql);
    }

    private async Task<T> ScalarAsync<T>(Guid tenantId, FormattableString sql)
    {
        using IServiceScope scope = factory.OpenScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database.SqlQuery<T>(sql).SingleAsync();
    }

    private Task<int> CountAsync(Guid tenantId, FormattableString sql) => ScalarAsync<int>(tenantId, sql);

    private Task<int> ChannelCountAsync(Guid tenantId) =>
        CountAsync(tenantId, $"SELECT COUNT(*) AS [Value] FROM [crm].[CalendarChannels] WHERE [TenantId] = {tenantId}");

    private Task<int> NotifiedCountAsync(Guid tenantId) =>
        CountAsync(tenantId, $"SELECT COUNT(*) AS [Value] FROM [crm].[CalendarConnections] WHERE [TenantId] = {tenantId} AND [NotifiedAt] IS NOT NULL");

    /// <summary>Firmanın tek kanalının metin sütunu.</summary>
    private Task<string> ChannelTextAsync(Guid tenantId, string column) => column switch
    {
        "ChannelId" => ScalarAsync<string>(tenantId, $"SELECT [ChannelId] AS [Value] FROM [crm].[CalendarChannels] WHERE [TenantId] = {tenantId}"),
        "SecretHash" => ScalarAsync<string>(tenantId, $"SELECT [SecretHash] AS [Value] FROM [crm].[CalendarChannels] WHERE [TenantId] = {tenantId}"),
        _ => ScalarAsync<string>(tenantId, $"SELECT [ExternalResourceId] AS [Value] FROM [crm].[CalendarChannels] WHERE [TenantId] = {tenantId}"),
    };

    private Task ExpireSoonAsync(Guid tenantId)
    {
        DateTimeOffset soon = DateTimeOffset.UtcNow.AddHours(1);
        return SqlAsync(tenantId, $"UPDATE [crm].[CalendarChannels] SET [ExpiresAt] = {soon} WHERE [TenantId] = {tenantId}");
    }

    /// <summary>Bildirim işinin 30 saniyelik korumasını aşmak için son deneme zamanı geriye alınır.</summary>
    private Task AgeAttemptsAsync(Guid tenantId)
    {
        DateTimeOffset earlier = DateTimeOffset.UtcNow.AddMinutes(-5);
        return SqlAsync(tenantId, $"UPDATE [crm].[CalendarConnections] SET [LastSyncAttemptAt] = {earlier} WHERE [TenantId] = {tenantId}");
    }
}
