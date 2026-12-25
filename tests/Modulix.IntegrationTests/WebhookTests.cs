using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modulix.Api.Jobs;
using Modulix.Api.Tenancy;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Modules;
using Modulix.Core.Webhooks;
using Modulix.Infrastructure.Events;
using Modulix.Infrastructure.Identity;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Webhooks;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Crm;
using Modulix.Shared.Webhooks;
using static Modulix.Modules.Crm.CrmModule.Permissions;

namespace Modulix.IntegrationTests;

/// <summary>Testlerde ağa çıkmayan taşıyıcı: istekleri kaydeder, sıradaki yanıt kodunu döndürür.</summary>
public sealed class RecordingWebhookTransport : IWebhookTransport
{
    public sealed record Sent(Uri Url, IReadOnlyDictionary<string, string> Headers, string Body);

    public ConcurrentQueue<Sent> Requests { get; } = new();

    public int StatusCode { get; set; } = 200;

    public RecordingWebhookTransport Reset()
    {
        Requests.Clear();
        StatusCode = 200;
        return this;
    }

    public Task<(int? StatusCode, string? Error)> PostAsync(Uri url, IReadOnlyDictionary<string, string> headers, string body, CancellationToken cancellationToken)
    {
        Requests.Enqueue(new Sent(url, headers, body));
        return Task.FromResult<(int?, string?)>((StatusCode, null));
    }
}

/// <summary>
/// ADR-0064 dilim 1: giden webhook. Uç nokta yönetimi (doğrulama, sır bir kez, denetim), iş olayından teslim satırı (tekrar teslimde tek satır),
/// imzalı gönderim ve yeniden deneme, iç ağ engeli, tenant izolasyonu ve yetki. Olay işleyicisi bütün tenant'ların olaylarını işlediği için
/// sınıf olay koleksiyonunda sırayla koşar.
/// </summary>
[Collection(EventTestCollection.Name)]
public sealed class WebhookTests : IClassFixture<ModulixApiFactory>
{
    private const string Api = "/api/webhooks";
    private const string Won = CrmModule.Events.OpportunityWon;

    private readonly ModulixApiFactory factory;
    private readonly WebApplicationFactory<Program> host;
    // Sunucu sınıf başına bir kez kurulur (SharedHost); sahte taşıyıcı bu yüzden sınıf düzeyindedir ve her testin başında sıfırlanır.
    private static readonly RecordingWebhookTransport SharedTransport = new();

    private readonly RecordingWebhookTransport transport = SharedTransport.Reset();
    private readonly List<Guid> tenantIds = [];

    private sealed record Setup(Guid TenantId, ModulixUser User, HttpClient Client);

    public WebhookTests(ModulixApiFactory factory)
    {
        this.factory = factory;
        host = factory.SharedHost("webhook", builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IWebhookTransport>(SharedTransport))));
    }

    [Fact]
    public async Task A_won_opportunity_is_sent_once_signed_without_hidden_amounts()
    {
        var setup = await SetUpAsync();
        var created = await ReadAsync<WebhookEndpointCreatedDto>(
            await setup.Client.PostAsJsonAsync(Api, new SaveWebhookEndpointRequest("ERP", "https://erp.example.com/hooks", [Won], true)), HttpStatusCode.Created);
        Assert.StartsWith("whsec_", created.Secret);
        string listed = await setup.Client.GetStringAsync(Api);
        Assert.DoesNotContain(created.Secret, listed);
        Assert.DoesNotContain("whsec_", listed);

        var opp = await WinOpportunityAsync(setup.Client);
        await DrainAsync();

        // Olayla aynı işlemde tek teslim satırı; olay yeniden teslim edilse ikinci satır açılmaz.
        await ReplayEventDeliveriesAsync(setup.TenantId);
        await DrainAsync();
        var delivery = Assert.Single(await DeliveriesAsync(setup.TenantId));
        Assert.Equal(WebhookDeliveryStatus.Pending, delivery.Status);

        Assert.Equal(1, await DispatchAsync(setup.TenantId));
        var sent = Assert.Single(transport.Requests, r => r.Headers["webhook-id"] == delivery.EventId.ToString());
        Assert.Equal("https://erp.example.com/hooks", sent.Url.ToString());
        long timestamp = long.Parse(sent.Headers["webhook-timestamp"], System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(WebhookRules.Sign(created.Secret, sent.Headers["webhook-id"], timestamp, sent.Body), sent.Headers["webhook-signature"]);

        var body = JsonNode.Parse(sent.Body)!.AsObject();
        Assert.Equal(Won, (string?)body["type"]);
        Assert.Equal(opp.Id.ToString(), (string?)body["data"]!["recordId"]);
        Assert.Null(body["data"]!["fields"]!["wonAmount"]);
        Assert.Contains("wonAmount", body["data"]!["hiddenFields"]!.AsArray().Select(n => (string?)n));

        var history = await ReadAsync<List<WebhookDeliveryDto>>(await setup.Client.GetAsync($"{Api}/{created.Endpoint.Id}/deliveries"), HttpStatusCode.OK);
        Assert.Equal(("Succeeded", 1, 200), (Assert.Single(history).Status, history[0].Attempts, history[0].LastStatusCode!.Value));
        Assert.Equal(0, await DispatchAsync(setup.TenantId));

        using var scope = TenantScope(setup.TenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var audit = Assert.Single(await db.AuditLog.Where(a => a.EntityKey == CoreModule.AuditedEntityKeys.Webhook).ToListAsync());
        Assert.DoesNotContain("whsec_", audit.Changes);
        Assert.DoesNotContain(created.Secret, (await db.WebhookEndpoints.SingleAsync()).ProtectedSecret);
    }

    [Fact]
    public async Task A_failing_receiver_is_retried_later_and_a_disabled_endpoint_gets_nothing_new()
    {
        var setup = await SetUpAsync();
        var created = await CreateAsync(setup.Client, "https://down.example.com/h", [Won]);
        await WinOpportunityAsync(setup.Client);
        await DrainAsync();

        transport.StatusCode = 503;
        try
        {
            Assert.Equal(1, await DispatchAsync(setup.TenantId));
        }
        finally
        {
            transport.StatusCode = 200;
        }

        var delivery = Assert.Single(await DeliveriesAsync(setup.TenantId));
        Assert.Equal((WebhookDeliveryStatus.Pending, 1, 503, "HTTP 503"), (delivery.Status, delivery.Attempts, delivery.LastStatusCode, delivery.LastError));
        Assert.True(delivery.NextAttemptAt > DateTimeOffset.UtcNow.AddSeconds(30));
        Assert.Equal(0, await DispatchAsync(setup.TenantId)); // zamanı gelmedi

        // Uç nokta kapatılınca yeni olay satır açmaz; bekleyen teslim zamanı gelince gönderilmeden kapanır.
        await ReadAsync<WebhookEndpointDto>(await setup.Client.PutAsJsonAsync($"{Api}/{created.Id}",
            new SaveWebhookEndpointRequest("Kapalı", created.Url, [Won], false, created.Version)), HttpStatusCode.OK);
        await WinOpportunityAsync(setup.Client);
        await DrainAsync();
        Assert.Single(await DeliveriesAsync(setup.TenantId));
        await MakeDueAsync(setup.TenantId);
        Assert.Equal(0, await DispatchAsync(setup.TenantId));
        Assert.Equal(WebhookDeliveryStatus.Cancelled, Assert.Single(await DeliveriesAsync(setup.TenantId)).Status);
    }

    [Fact]
    public async Task Invalid_input_internal_addresses_limits_and_stale_versions_are_rejected()
    {
        var setup = await SetUpAsync();
        await Expect422Async(setup.Client, new SaveWebhookEndpointRequest("", "https://a.example.com/h", [Won], true), "name");
        await Expect422Async(setup.Client, new SaveWebhookEndpointRequest("A", "http://a.example.com/h", [Won], true), "url");
        await Expect422Async(setup.Client, new SaveWebhookEndpointRequest("A", "https://169.254.169.254/latest", [Won], true), "url");
        await Expect422Async(setup.Client, new SaveWebhookEndpointRequest("A", "https://localhost/h", [Won], true), "url");
        await Expect422Async(setup.Client, new SaveWebhookEndpointRequest("A", "https://a.example.com/h", [], true), "eventTypes");
        await Expect422Async(setup.Client, new SaveWebhookEndpointRequest("A", "https://a.example.com/h", ["crm.opportunity.updated"], true), "eventTypes");

        var first = await CreateAsync(setup.Client, "https://a.example.com/0", [Won]);
        for (int i = 1; i < WebhookRules.MaxEndpointsPerTenant; i++)
        {
            await CreateAsync(setup.Client, $"https://a.example.com/{i}", [Won]);
        }

        await Expect422Async(setup.Client, new SaveWebhookEndpointRequest("Fazla", "https://a.example.com/x", [Won], true), null);

        var updated = await ReadAsync<WebhookEndpointDto>(await setup.Client.PutAsJsonAsync($"{Api}/{first.Id}",
            new SaveWebhookEndpointRequest("Yeni ad", first.Url, [Won], true, first.Version)), HttpStatusCode.OK);
        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.PutAsJsonAsync($"{Api}/{first.Id}",
            new SaveWebhookEndpointRequest("Eski", first.Url, [Won], true, first.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.DeleteAsync($"{Api}/{first.Id}?version={first.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await setup.Client.DeleteAsync($"{Api}/{first.Id}?version={updated.Version}")).StatusCode);

        // Test gönderimi tek denemedir ve geçmişe "test" olarak yazılır.
        var second = (await ReadAsync<List<WebhookEndpointDto>>(await setup.Client.GetAsync(Api), HttpStatusCode.OK))[0];
        var test = await ReadAsync<WebhookDeliveryDto>(await setup.Client.PostAsync($"{Api}/{second.Id}/test", null), HttpStatusCode.OK);
        Assert.Equal(("Succeeded", true, WebhookRules.TestEventType), (test.Status, test.IsTest, test.EventType));
    }

    [Fact]
    public async Task The_real_transport_refuses_to_connect_to_internal_addresses()
    {
        // Kayıttaki doğrulamayı aşan adres (ör. DNS sonradan iç adrese döner) bağlantı anında engellenir.
        var real = factory.Services.GetRequiredService<IWebhookTransport>();
        var (status, error) = await real.PostAsync(new Uri("https://127.0.0.1:8443/h"), new Dictionary<string, string>(), "{}", CancellationToken.None);

        Assert.Null(status);
        Assert.Contains("yerel", error);
    }

    [Fact]
    public async Task Another_tenant_cannot_see_change_or_receive_the_endpoints()
    {
        var a = await SetUpAsync();
        var b = await SetUpAsync();
        var endpoint = await CreateAsync(a.Client, "https://a.example.com/h", [Won]);
        await CreateAsync(b.Client, "https://b.example.com/h", [Won]);

        Assert.Single(await ReadAsync<List<WebhookEndpointDto>>(await b.Client.GetAsync(Api), HttpStatusCode.OK), e => e.Url == "https://b.example.com/h");
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PutAsJsonAsync($"{Api}/{endpoint.Id}",
            new SaveWebhookEndpointRequest("X", endpoint.Url, [Won], true, endpoint.Version))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.DeleteAsync($"{Api}/{endpoint.Id}?version={endpoint.Version}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.PostAsync($"{Api}/{endpoint.Id}/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await b.Client.GetAsync($"{Api}/{endpoint.Id}/deliveries")).StatusCode);

        // A'nın olayı B'nin uç noktasına teslim satırı açmaz.
        await WinOpportunityAsync(a.Client);
        await DrainAsync();
        Assert.Single(await DeliveriesAsync(a.TenantId));
        Assert.Empty(await DeliveriesAsync(b.TenantId));
    }

    [Fact]
    public async Task Users_without_the_webhook_permission_cannot_manage_webhooks()
    {
        var setup = await SetUpAsync();
        var endpoint = await CreateAsync(setup.Client, "https://a.example.com/h", [Won]);
        var user = await factory.CreateUserAsync(await TenantAsync(setup.TenantId));
        await factory.CreateRoleAsync(setup.TenantId, [CoreModule.Permissions.ManageSettings, OpportunitiesRead], user);
        using var client = await LoginAsync(user);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(Api)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(Api, new SaveWebhookEndpointRequest("A", "https://a.example.com/x", [Won], true))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"{Api}/{endpoint.Id}/test", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.DeleteAsync($"{Api}/{endpoint.Id}?version={endpoint.Version}")).StatusCode);

        using var anonymous = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Api)).StatusCode);
    }

    [Fact]
    public async Task Events_of_a_disabled_module_are_not_offered_and_pending_ones_are_cancelled()
    {
        var setup = await SetUpAsync();
        Assert.Contains(await ReadAsync<List<WebhookEventOptionDto>>(await setup.Client.GetAsync($"{Api}/events"), HttpStatusCode.OK), o => o.EventType == Won);
        await CreateAsync(setup.Client, "https://a.example.com/h", [Won]);
        await WinOpportunityAsync(setup.Client);
        await DrainAsync();

        await SetModuleAsync(setup.TenantId, CrmModule.ModuleKey, enabled: false);
        Assert.DoesNotContain(await ReadAsync<List<WebhookEventOptionDto>>(await setup.Client.GetAsync($"{Api}/events"), HttpStatusCode.OK), o => o.ModuleKey == CrmModule.ModuleKey);
        int before = transport.Requests.Count;
        await DispatchAsync(setup.TenantId);
        Assert.Equal(WebhookDeliveryStatus.Cancelled, Assert.Single(await DeliveriesAsync(setup.TenantId)).Status);
        Assert.Equal(before, transport.Requests.Count);
    }

    [Fact]
    public async Task A_rotated_secret_is_shown_once_and_deliveries_carry_both_signatures_during_the_overlap()
    {
        var setup = await SetUpAsync();
        var created = await ReadAsync<WebhookEndpointCreatedDto>(
            await setup.Client.PostAsJsonAsync(Api, new SaveWebhookEndpointRequest("ERP", "https://rotate.example.com/h", [Won], true)), HttpStatusCode.Created);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await setup.Client.PostAsync($"{Api}/{created.Endpoint.Id}/rotate-secret", null)).StatusCode);
        var rotated = await ReadAsync<WebhookEndpointCreatedDto>(
            await setup.Client.PostAsync($"{Api}/{created.Endpoint.Id}/rotate-secret?version={created.Endpoint.Version}", null), HttpStatusCode.OK);
        Assert.StartsWith("whsec_", rotated.Secret);
        Assert.NotEqual(created.Secret, rotated.Secret);
        Assert.NotNull(rotated.Endpoint.PreviousSecretExpiresAt);
        Assert.Equal(HttpStatusCode.Conflict, (await setup.Client.PostAsync($"{Api}/{created.Endpoint.Id}/rotate-secret?version={created.Endpoint.Version}", null)).StatusCode);
        Assert.DoesNotContain("whsec_", await setup.Client.GetStringAsync(Api));

        await WinOpportunityAsync(setup.Client);
        await DrainAsync();
        Assert.Equal(1, await DispatchAsync(setup.TenantId));
        var sent = Assert.Single(transport.Requests, r => r.Url.Host == "rotate.example.com");
        long timestamp = long.Parse(sent.Headers["webhook-timestamp"], System.Globalization.CultureInfo.InvariantCulture);
        string[] signatures = sent.Headers["webhook-signature"].Split(' ');
        Assert.Equal(
            [WebhookRules.Sign(rotated.Secret, sent.Headers["webhook-id"], timestamp, sent.Body), WebhookRules.Sign(created.Secret, sent.Headers["webhook-id"], timestamp, sent.Body)],
            signatures);

        using var scope = TenantScope(setup.TenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var audits = await db.AuditLog.Where(a => a.EntityKey == CoreModule.AuditedEntityKeys.Webhook).ToListAsync();
        Assert.Equal(2, audits.Count);
        Assert.All(audits, a => Assert.DoesNotContain("whsec_", a.Changes));
    }

    [Fact]
    public async Task A_failed_delivery_can_be_resent_but_not_by_another_tenant_or_without_permission()
    {
        var setup = await SetUpAsync();
        var other = await SetUpAsync();
        var endpoint = await CreateAsync(setup.Client, "https://resend.example.com/h", [Won]);
        await WinOpportunityAsync(setup.Client);
        await DrainAsync();
        var delivery = Assert.Single(await DeliveriesAsync(setup.TenantId));
        string resend = $"{Api}/{endpoint.Id}/deliveries/{delivery.Id}/resend";

        // Bekleyen teslim yeniden gönderilemez; başarısız olan gönderilir.
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await setup.Client.PostAsync(resend, null)).StatusCode);
        using (var scope = TenantScope(setup.TenantId))
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().WebhookDeliveries
                .ExecuteUpdateAsync(u => u.SetProperty(d => d.Status, WebhookDeliveryStatus.Failed).SetProperty(d => d.NextAttemptAt, (DateTimeOffset?)null));
        }

        Assert.Equal(HttpStatusCode.NotFound, (await other.Client.PostAsync(resend, null)).StatusCode);
        var reader = await factory.CreateUserAsync(await TenantAsync(setup.TenantId));
        await factory.CreateRoleAsync(setup.TenantId, [CoreModule.Permissions.ManageSettings], reader);
        using (var readerClient = await LoginAsync(reader))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsync(resend, null)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await readerClient.PostAsync($"{Api}/{endpoint.Id}/rotate-secret?version={endpoint.Version}", null)).StatusCode);
        }

        var queued = await ReadAsync<WebhookDeliveryDto>(await setup.Client.PostAsync(resend, null), HttpStatusCode.OK);
        Assert.Equal(("Pending", 0), (queued.Status, queued.Attempts));
        Assert.Equal(1, await DispatchAsync(setup.TenantId));
        var sent = Assert.Single(transport.Requests, r => r.Url.Host == "resend.example.com");
        Assert.Equal(delivery.EventId.ToString(), sent.Headers["webhook-id"]);
        Assert.Equal(WebhookDeliveryStatus.Succeeded, Assert.Single(await DeliveriesAsync(setup.TenantId)).Status);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await setup.Client.PostAsync(resend, null)).StatusCode);
    }

    [Fact]
    public async Task Repeated_failures_disable_the_endpoint_with_an_audit_entry_and_old_deliveries_are_purged()
    {
        var setup = await SetUpAsync();
        var endpoint = await CreateAsync(setup.Client, "https://broken.example.com/h", [Won]);
        await WinOpportunityAsync(setup.Client);
        await DrainAsync();
        using (var scope = TenantScope(setup.TenantId))
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().WebhookEndpoints
                .ExecuteUpdateAsync(u => u.SetProperty(e => e.ConsecutiveFailures, WebhookRules.AutoDisableAfterFailures - 1));
        }

        transport.StatusCode = 500;
        try
        {
            Assert.Equal(1, await DispatchAsync(setup.TenantId));
        }
        finally
        {
            transport.StatusCode = 200;
        }

        var listed = Assert.Single(await ReadAsync<List<WebhookEndpointDto>>(await setup.Client.GetAsync(Api), HttpStatusCode.OK));
        Assert.False(listed.IsEnabled);
        Assert.NotNull(listed.AutoDisabledAt);
        using (var scope = TenantScope(setup.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            Assert.Contains(await db.AuditLog.Where(a => a.EntityKey == CoreModule.AuditedEntityKeys.Webhook && a.RecordId == endpoint.Id).ToListAsync(),
                a => a.Changes.Contains("reason"));
        }

        // Kapalı uç noktaya yeni olay satır açmaz; yeniden etkinleştirince işaret kalkar.
        await WinOpportunityAsync(setup.Client);
        await DrainAsync();
        Assert.Single(await DeliveriesAsync(setup.TenantId));
        var enabled = await ReadAsync<WebhookEndpointDto>(await setup.Client.PutAsJsonAsync($"{Api}/{endpoint.Id}",
            new SaveWebhookEndpointRequest(listed.Name, listed.Url, [Won], true, listed.Version)), HttpStatusCode.OK);
        Assert.Null(enabled.AutoDisabledAt);

        // Saklama: 8 günlük başarılı ve 31 günlük başarısız teslim silinir, 8 günlük başarısız kalır.
        using (var scope = TenantScope(setup.TenantId))
        {
            var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var oldDone = WebhookDelivery.Create(endpoint.Id, Guid.NewGuid(), Won, 1, "{}", false, now.AddDays(-8));
            oldDone.RecordAttempt(200, null, now.AddDays(-8), 1);
            var oldFailed = WebhookDelivery.Create(endpoint.Id, Guid.NewGuid(), Won, 1, "{}", false, now.AddDays(-31));
            oldFailed.RecordAttempt(500, null, now.AddDays(-31), 1);
            var recentFailed = WebhookDelivery.Create(endpoint.Id, Guid.NewGuid(), Won, 1, "{}", false, now.AddDays(-8));
            recentFailed.RecordAttempt(500, null, now.AddDays(-8), 1);
            db.WebhookDeliveries.AddRange(oldDone, oldFailed, recentFailed);
            await db.SaveChangesAsync();
            await DispatchAsync(setup.TenantId);
            var left = await db.WebhookDeliveries.AsNoTracking().Select(d => d.Id).ToListAsync();
            Assert.DoesNotContain(oldDone.Id, left);
            Assert.DoesNotContain(oldFailed.Id, left);
            Assert.Contains(recentFailed.Id, left);
        }
    }

    [Fact]
    public async Task An_endpoint_receives_only_its_selected_fields_and_invalid_selections_are_rejected()
    {
        var setup = await SetUpAsync();
        Dictionary<string, IReadOnlyList<string>> Fields(params string[] fields) => new() { [Won] = fields };

        await Expect422Async(setup.Client, new SaveWebhookEndpointRequest("ERP", "https://fields.example.com/h", [Won], true, 0, Fields("stage", "yok")), "fieldSelection");
        await Expect422Async(setup.Client, new SaveWebhookEndpointRequest("ERP", "https://fields.example.com/h", [Won], true, 0, Fields()), "fieldSelection");

        var options = await ReadAsync<List<WebhookEventOptionDto>>(await setup.Client.GetAsync($"{Api}/events"), HttpStatusCode.OK);
        Assert.Contains("stage", options.Single(o => o.EventType == Won).Fields!);

        var narrow = (await ReadAsync<WebhookEndpointCreatedDto>(await setup.Client.PostAsJsonAsync(Api,
            new SaveWebhookEndpointRequest("Dar", "https://fields.example.com/dar", [Won], true, 0, Fields("stage", "ownerId"))), HttpStatusCode.Created)).Endpoint;
        Assert.Equal(["ownerId", "stage"], narrow.FieldSelection![Won]);
        // Seçilmeyen olayın seçimi saklanmaz; bütün alanları seçmek seçim yok demektir.
        var wide = (await ReadAsync<WebhookEndpointCreatedDto>(await setup.Client.PostAsJsonAsync(Api,
            new SaveWebhookEndpointRequest("Geniş", "https://fields.example.com/genis", [Won], true, 0,
                new Dictionary<string, IReadOnlyList<string>> { [Won] = [.. options.Single(o => o.EventType == Won).Fields!], ["crm.lead.converted"] = ["ownerId"] })), HttpStatusCode.Created)).Endpoint;
        Assert.Empty(wide.FieldSelection!);

        await WinOpportunityAsync(setup.Client);
        await DrainAsync();
        Assert.Equal(2, await DispatchAsync(setup.TenantId));
        JsonObject Data(string path) => JsonNode.Parse(transport.Requests.Single(r => r.Url.ToString() == "https://fields.example.com/" + path).Body)!["data"]!.AsObject();
        Assert.All(Data("dar")["fields"]!.AsObject().Select(p => p.Key), f => Assert.Contains(f, new[] { "stage", "ownerId" }));
        Assert.NotNull(Data("dar")["fields"]!["stage"]);
        Assert.Empty(Data("dar")["hiddenFields"]!.AsArray());
        Assert.NotNull(Data("genis")["fields"]!["companyId"]);
        Assert.Contains("wonAmount", Data("genis")["hiddenFields"]!.AsArray().Select(n => (string?)n));

        using var scope = TenantScope(setup.TenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        Assert.Contains(await db.AuditLog.Where(a => a.EntityKey == CoreModule.AuditedEntityKeys.Webhook && a.RecordId == narrow.Id).ToListAsync(),
            a => a.Changes.Contains("fieldSelection"));
    }

    [Fact]
    public async Task A_real_delivery_counts_one_enqueue_one_successful_attempt_and_one_duration_with_only_outcome_and_test_tags()
    {
        var setup = await SetUpAsync();
        using var measured = Measure();
        var created = await CreateAsync(setup.Client, "https://metrics.example.com/gercek", [Won]);
        await WinOpportunityAsync(setup.Client);
        await DrainAsync();
        Assert.Single(await DeliveriesAsync(setup.TenantId));

        Assert.Equal(1, await DispatchAsync(setup.TenantId));

        Assert.Equal(1d, measured.Named(EnqueuedName).Sum(m => m.Value));
        var attempt = Assert.Single(measured.Named(AttemptsName));
        Assert.Equal(1d, attempt.Value);
        Assert.Equal("succeeded", attempt.Tags["outcome"]);
        Assert.Equal(false, attempt.Tags["test"]);
        var duration = Assert.Single(measured.Named(DurationName));
        Assert.Equal(new[] { "outcome" }, duration.Tags.Keys);
        Assert.Equal("succeeded", duration.Tags["outcome"]);
        AssertNoIdentifyingTags(measured, created.Url, setup.TenantId, created.Id);
    }

    [Fact]
    public async Task A_test_delivery_is_counted_as_a_test_attempt_and_never_as_enqueued()
    {
        var setup = await SetUpAsync();
        using var measured = Measure();
        var created = await CreateAsync(setup.Client, "https://metrics.example.com/test", [Won]);

        Assert.Equal(HttpStatusCode.OK, (await setup.Client.PostAsync($"{Api}/{created.Id}/test", null)).StatusCode);

        Assert.Empty(measured.Named(EnqueuedName));
        var attempt = Assert.Single(measured.Named(AttemptsName));
        Assert.Equal("succeeded", attempt.Tags["outcome"]);
        Assert.Equal(true, attempt.Tags["test"]);
        Assert.Single(measured.Named(DurationName));
        AssertNoIdentifyingTags(measured, created.Url, setup.TenantId, created.Id);
    }

    [Fact]
    public async Task A_pending_delivery_of_a_disabled_endpoint_is_counted_as_cancelled_and_has_no_duration()
    {
        var setup = await SetUpAsync();
        using var measured = Measure();
        var created = await CreateAsync(setup.Client, "https://metrics.example.com/kapali", [Won]);
        await WinOpportunityAsync(setup.Client);
        await DrainAsync();
        Assert.Single(await DeliveriesAsync(setup.TenantId));

        await ReadAsync<WebhookEndpointDto>(await setup.Client.PutAsJsonAsync($"{Api}/{created.Id}",
            new SaveWebhookEndpointRequest("Kapalı", created.Url, [Won], false, created.Version)), HttpStatusCode.OK);
        await MakeDueAsync(setup.TenantId);
        Assert.Equal(0, await DispatchAsync(setup.TenantId));

        Assert.Equal(WebhookDeliveryStatus.Cancelled, Assert.Single(await DeliveriesAsync(setup.TenantId)).Status);
        var cancelled = Assert.Single(measured.Named(AttemptsName));
        Assert.Equal("cancelled", cancelled.Tags["outcome"]);
        Assert.Equal(false, cancelled.Tags["test"]);
        Assert.Empty(measured.Named(DurationName));
        AssertNoIdentifyingTags(measured, created.Url, setup.TenantId, created.Id);
    }

    [Fact]
    public async Task A_failed_attempt_that_will_be_retried_is_counted_as_retry_and_timed()
    {
        var setup = await SetUpAsync();
        using var measured = Measure();
        var created = await CreateAsync(setup.Client, "https://metrics.example.com/yeniden", [Won]);
        await WinOpportunityAsync(setup.Client);
        await DrainAsync();

        transport.StatusCode = 503;
        try
        {
            Assert.Equal(1, await DispatchAsync(setup.TenantId));
        }
        finally
        {
            transport.StatusCode = 200;
        }

        Assert.Equal(WebhookDeliveryStatus.Pending, Assert.Single(await DeliveriesAsync(setup.TenantId)).Status);
        var attempt = Assert.Single(measured.Named(AttemptsName));
        Assert.Equal("retry", attempt.Tags["outcome"]);
        Assert.Equal(false, attempt.Tags["test"]);
        Assert.Equal("retry", Assert.Single(measured.Named(DurationName)).Tags["outcome"]);
        AssertNoIdentifyingTags(measured, created.Url, setup.TenantId, created.Id);
    }

    private const string EnqueuedName = "modulix.webhooks.deliveries.enqueued";
    private const string AttemptsName = "modulix.webhooks.deliveries.attempts";
    private const string DurationName = "modulix.webhooks.delivery.duration";

    private WebhookMeasurements Measure() => new(host.Services.GetRequiredService<IMeterFactory>());

    // Etiketler yalnızca outcome ve test olabilir; değerlerde adres, kiracı ya da uç nokta kimliği geçmez.
    private static void AssertNoIdentifyingTags(WebhookMeasurements measured, string url, Guid tenantId, Guid endpointId)
    {
        foreach (var m in measured.All)
        {
            Assert.All(m.Tags.Keys, key => Assert.Contains(key, new[] { "outcome", "test" }));
            string values = string.Join(",", m.Tags.Values);
            Assert.DoesNotContain(url, values);
            Assert.DoesNotContain(tenantId.ToString(), values);
            Assert.DoesNotContain(endpointId.ToString(), values);
        }
    }

    private sealed record Measurement(string Name, double Value, IReadOnlyDictionary<string, object?> Tags);

    /// <summary>Yalnızca bu sunucunun ölçer fabrikasından çıkan "Modulix.Webhooks" ölçerleri dinlenir (testler birbirini etkilemez).</summary>
    private sealed class WebhookMeasurements : IDisposable
    {
        private readonly MeterListener listener = new();
        private readonly ConcurrentQueue<Measurement> items = new();

        public WebhookMeasurements(IMeterFactory factory)
        {
            listener.InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == WebhookMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, factory))
                {
                    l.EnableMeasurementEvents(instrument);
                }
            };
            listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => items.Enqueue(new Measurement(instrument.Name, value, Tags(tags))));
            listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => items.Enqueue(new Measurement(instrument.Name, value, Tags(tags))));
            listener.Start();
        }

        public IReadOnlyList<Measurement> All => [.. items];

        public IReadOnlyList<Measurement> Named(string name) => [.. items.Where(m => m.Name == name)];

        public void Dispose() => listener.Dispose();

        private static IReadOnlyDictionary<string, object?> Tags(ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
            tags.ToArray().ToDictionary(t => t.Key, t => t.Value);
    }

    private async Task<Setup> SetUpAsync()
    {
        var tenant = await factory.CreateTenantAsync();
        tenantIds.Add(tenant.Id);
        await SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, user);
        return new Setup(tenant.Id, user, await LoginAsync(user));
    }

    private async Task<Modulix.Core.Platform.Tenant> TenantAsync(Guid tenantId)
    {
        using var scope = host.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Tenants.SingleAsync(t => t.Id == tenantId);
    }

    private async Task SetModuleAsync(Guid tenantId, string moduleKey, bool enabled)
    {
        using var scope = host.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<IModuleEntitlements>().SetEnabledAsync(tenantId, moduleKey, enabled, CancellationToken.None);
    }

    private async Task<HttpClient> LoginAsync(ModulixUser user)
    {
        var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
        var response = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<WebhookEndpointDto> CreateAsync(HttpClient client, string url, string[] events) =>
        (await ReadAsync<WebhookEndpointCreatedDto>(await client.PostAsJsonAsync(Api, new SaveWebhookEndpointRequest("Uç nokta", url, events, true)), HttpStatusCode.Created)).Endpoint;

    private static async Task Expect422Async(HttpClient client, SaveWebhookEndpointRequest request, string? field)
    {
        var response = await client.PostAsJsonAsync(Api, request);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        if (field is not null)
        {
            Assert.Equal(field, (string?)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["field"]);
        }
    }

    private static async Task<OpportunityDto> WinOpportunityAsync(HttpClient client)
    {
        var company = await ReadAsync<CompanyDto>(await client.PostAsJsonAsync("/api/crm/companies", new SaveCompanyRequest($"Firma {Guid.NewGuid():N}"[..14])), HttpStatusCode.Created);
        var opp = await ReadAsync<OpportunityDto>(await client.PostAsJsonAsync("/api/crm/opportunities", new SaveOpportunityRequest("Webhook fırsatı", company.Id)), HttpStatusCode.Created);
        await ReadAsync<OpportunityActionResultDto>(await client.PostAsJsonAsync($"/api/crm/opportunities/{opp.Id}/win",
            new WinOpportunityRequestDto(opp.Version, WonAmount: 1_000m, WonCurrency: "TRY")), HttpStatusCode.OK);
        return opp;
    }

    private IServiceScope TenantScope(Guid tenantId)
    {
        var scope = host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<HttpTenantContextAccessor>().Current = new TenantContext(tenantId, Guid.Empty, Guid.Empty);
        return scope;
    }

    private async Task DrainAsync()
    {
        for (var i = 0; i < 50; i++)
        {
            var work = 0;
            foreach (var id in tenantIds.Distinct())
            {
                using var scope = TenantScope(id);
                var round = await scope.ServiceProvider.GetRequiredService<EventDispatcher>().RunOnceAsync(CancellationToken.None);
                work += round.Dispatched + round.Delivered;
            }

            if (work == 0)
            {
                return;
            }
        }
    }

    private async Task ReplayEventDeliveriesAsync(Guid tenantId)
    {
        using var scope = TenantScope(tenantId);
        await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().Database
            .ExecuteSqlRawAsync("DELETE FROM platform.EventDeliveries; UPDATE platform.OutboxMessages SET DispatchedAt = NULL");
    }

    private async Task<int> DispatchAsync(Guid tenantId)
    {
        var run = await host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(WebhookDispatchJob.JobKey, tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
        return run.Result?.Details is int sent ? sent : 0;
    }

    private async Task MakeDueAsync(Guid tenantId)
    {
        using var scope = TenantScope(tenantId);
        await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().WebhookDeliveries
            .ExecuteUpdateAsync(u => u.SetProperty(d => d.NextAttemptAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
    }

    private async Task<List<WebhookDelivery>> DeliveriesAsync(Guid tenantId)
    {
        using var scope = TenantScope(tenantId);
        return await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().WebhookDeliveries.AsNoTracking().OrderBy(d => d.CreatedAt).ToListAsync();
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.True(response.StatusCode == expected, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }
}
