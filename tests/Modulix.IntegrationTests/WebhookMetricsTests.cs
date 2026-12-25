using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Modulix.Api.Jobs;
using Modulix.Core.Webhooks;
using Modulix.Infrastructure.Persistence;
using Modulix.Infrastructure.Webhooks;
using Modulix.Modules.Crm;
using Modulix.Shared.Auth;
using Modulix.Shared.Webhooks;

namespace Modulix.IntegrationTests;

/// <summary>Webhook ölçümleri (ADR-0064): ad ve etiketler. Veritabanı gerektirmez.</summary>
public class WebhookMetricsTests
{
    [Fact]
    public void Instruments_carry_only_outcome_and_test_tags()
    {
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory factory = services.GetRequiredService<IMeterFactory>();
        WebhookMetrics metrics = new(factory, TimeProvider.System);
        List<(string Name, double Value, string Tags)> measured = [];
        using MeterListener listener = Listen(factory, (name, value, tags) => measured.Add((name, value, tags)));

        metrics.Attempted(WebhookDeliveryStatus.Succeeded, isTest: false);
        metrics.Attempted(WebhookDeliveryStatus.Pending, isTest: false);
        metrics.Attempted(WebhookDeliveryStatus.Failed, isTest: true);
        metrics.Attempted(WebhookDeliveryStatus.Cancelled, isTest: false);
        metrics.Sent(TimeSpan.FromMilliseconds(250), WebhookDeliveryStatus.Pending);
        metrics.AutoDisabled();
        metrics.Enqueued();

        Assert.Equal(
            [
                ("modulix.webhooks.deliveries.attempts", 1, "outcome=succeeded,test=False"),
                ("modulix.webhooks.deliveries.attempts", 1, "outcome=retry,test=False"),
                ("modulix.webhooks.deliveries.attempts", 1, "outcome=failed,test=True"),
                ("modulix.webhooks.deliveries.attempts", 1, "outcome=cancelled,test=False"),
                ("modulix.webhooks.delivery.duration", 0.25, "outcome=retry"),
                ("modulix.webhooks.endpoints.auto_disabled", 1, ""),
                ("modulix.webhooks.deliveries.enqueued", 1, ""),
            ],
            measured);
    }

    [Fact]
    public void A_failing_listener_does_not_reach_the_caller()
    {
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory factory = services.GetRequiredService<IMeterFactory>();
        WebhookMetrics metrics = new(factory, TimeProvider.System);
        using MeterListener listener = Listen(factory, (_, _, _) => throw new InvalidOperationException("dinleyici"));

        metrics.Attempted(WebhookDeliveryStatus.Succeeded, isTest: false);
        metrics.Sent(TimeSpan.FromSeconds(1), WebhookDeliveryStatus.Succeeded);
        metrics.AutoDisabled();
        metrics.Enqueued();
    }

    [Fact]
    public void Backlog_gauges_report_the_total_count_and_the_oldest_age_without_tags()
    {
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory factory = services.GetRequiredService<IMeterFactory>();
        ManualTime time = new();
        WebhookMetrics metrics = new(factory, time);
        List<(string Name, double Value, string Tags)> measured = [];
        using MeterListener listener = Listen(factory, (name, value, tags) => measured.Add((name, value, tags)));
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();

        (double Count, double Age) Read()
        {
            measured.Clear();
            listener.RecordObservableInstruments();
            Assert.All(measured, m => Assert.Equal("", m.Tags));
            return (Assert.Single(measured, m => m.Name == "modulix.webhooks.deliveries.pending").Value,
                Assert.Single(measured, m => m.Name == "modulix.webhooks.deliveries.pending.age").Value);
        }

        Assert.Equal((0d, 0d), Read());

        metrics.ReportBacklog(first, 2, time.Now.AddSeconds(-30));
        metrics.ReportBacklog(second, 3, time.Now.AddSeconds(-90));
        Assert.Equal((5d, 90d), Read());

        // Teslim işi durmuşken de yaş büyür.
        time.Now = time.Now.AddSeconds(10);
        Assert.Equal((5d, 100d), Read());

        metrics.ReportBacklog(second, 0, null);
        Assert.Equal((2d, 40d), Read());

        // Bir saat yenilenmeyen bildirim düşer.
        time.Now = time.Now.AddHours(1);
        Assert.Equal((0d, 0d), Read());
    }

    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    // Yalnızca bu testin fabrikasından çıkan ölçer dinlenir (paralel çalışan sunucu testleri karışmaz).
    private static MeterListener Listen(IMeterFactory factory, Action<string, double, string> onMeasurement)
    {
        MeterListener listener = new()
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.Meter.Name == WebhookMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, factory))
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => onMeasurement(instrument.Name, value, Describe(tags)));
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => onMeasurement(instrument.Name, value, Describe(tags)));
        listener.Start();
        return listener;
    }

    private static string Describe(ReadOnlySpan<KeyValuePair<string, object?>> tags) =>
        string.Join(",", tags.ToArray().Select(t => $"{t.Key}={t.Value}"));
}

/// <summary>
/// Bekleyen teslim ölçerleri (ADR-0064): teslim işi her tenant'ı kendi bağlamında ölçer, ölçerler toplamı ve en büyük yaşı verir.
/// </summary>
public sealed class WebhookBacklogMetricsTests(ModulixApiFactory factory) : IClassFixture<ModulixApiFactory>
{
    private readonly RecordingWebhookTransport transport = new();

    [Fact]
    public async Task The_dispatch_job_reports_what_is_still_pending_across_tenants()
    {
        var host = factory.SharedHost("webhook-backlog", builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IWebhookTransport>(transport))));
        var (firstTenant, firstEndpoint) = await EndpointAsync(host);
        var (secondTenant, secondEndpoint) = await EndpointAsync(host);
        var now = DateTimeOffset.UtcNow;
        await AddAsync(firstTenant, firstEndpoint, now.AddMinutes(-10), dueAt: now.AddDays(1));
        await AddAsync(secondTenant, secondEndpoint, now.AddMinutes(-5), dueAt: now.AddDays(1));
        await AddAsync(secondTenant, secondEndpoint, now.AddMinutes(-20), dueAt: now.AddMinutes(-1));

        // Aynı turda gönderilen teslim henüz kaydedilmemiş olsa da bekleyen sayılmaz.
        await DispatchAsync(host, firstTenant);
        await DispatchAsync(host, secondTenant);
        var (count, age) = Read(host);
        Assert.Equal(2, count);
        Assert.InRange(age, 600, 900);

        // Başarısız gönderim yeniden denenecektir: bekleyen kalır ve ilk açılışından beri yaşlanır.
        transport.StatusCode = 500;
        await AddAsync(secondTenant, secondEndpoint, now.AddMinutes(-30), dueAt: now.AddMinutes(-1));
        await DispatchAsync(host, secondTenant);
        (count, age) = Read(host);
        Assert.Equal(3, count);
        Assert.InRange(age, 1800, 2100);

        // Teslimler bitince o tenant ölçümden düşer.
        transport.StatusCode = 200;
        using (var scope = factory.OpenScope(secondTenant))
        {
            await scope.ServiceProvider.GetRequiredService<ModulixDbContext>().WebhookDeliveries
                .ExecuteUpdateAsync(u => u.SetProperty(d => d.NextAttemptAt, now.AddMinutes(-1)));
        }

        await DispatchAsync(host, secondTenant);
        (count, age) = Read(host);
        Assert.Equal(1, count);
        Assert.InRange(age, 600, 900);
    }

    [Fact]
    public async Task Deliveries_beyond_the_batch_are_counted_as_pending_when_the_turn_has_more_work()
    {
        RecordingWebhookTransport batchTransport = new();
        var host = factory.SharedHost("webhook-backlog-batch", builder => builder.ConfigureTestServices(services =>
            services.Replace(ServiceDescriptor.Singleton<IWebhookTransport>(batchTransport))));
        var (tenant, endpoint) = await EndpointAsync(host);
        var now = DateTimeOffset.UtcNow;

        // Varsayılan parti 20: 23 zamanı gelmiş teslimden 3'ü bu turda alınmaz (hasMore). En eski bekleyen 80 dakikalık.
        for (var i = 0; i < 23; i++)
        {
            await AddAsync(tenant, endpoint, now.AddMinutes(-(100 - i)), dueAt: now.AddMinutes(-(100 - i)));
        }

        await DispatchAsync(host, tenant);
        var (count, age) = Read(host);
        Assert.Equal(3, count);
        Assert.InRange(age, 4800, 5100);

        // Kalanlar sonraki turda gönderilince ölçüm sıfırlanır.
        await DispatchAsync(host, tenant);
        (count, age) = Read(host);
        Assert.Equal(0, count);
        Assert.Equal(0, age);
    }

    private async Task<(Guid TenantId, Guid EndpointId)> EndpointAsync(WebApplicationFactory<Program> host)
    {
        var tenant = await factory.CreateTenantAsync();
        await factory.SetModuleAsync(tenant.Id, CrmModule.ModuleKey, enabled: true);
        var user = await factory.CreateUserAsync(tenant);
        await factory.MakeAdministratorAsync(tenant.Id, user);
        using var client = host.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = true, AllowAutoRedirect = false });
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/auth/login", new LoginRequest(user.Email!, ModulixApiFactory.Password))).StatusCode);
        var response = await client.PostAsJsonAsync("/api/webhooks",
            new SaveWebhookEndpointRequest("Uç nokta", "https://a.example.com/h", [CrmModule.Events.OpportunityWon], true));
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (tenant.Id, (await response.Content.ReadFromJsonAsync<WebhookEndpointCreatedDto>())!.Endpoint.Id);
    }

    // Deneme teslimi: olayın modül denetimine bakılmadan gönderilir.
    private async Task AddAsync(Guid tenantId, Guid endpointId, DateTimeOffset createdAt, DateTimeOffset dueAt)
    {
        using var scope = factory.OpenScope(tenantId);
        var db = scope.ServiceProvider.GetRequiredService<ModulixDbContext>();
        var delivery = WebhookDelivery.Create(endpointId, Guid.CreateVersion7(), CrmModule.Events.OpportunityWon, 1, "{}", isTest: true, createdAt);
        db.WebhookDeliveries.Add(delivery);
        await db.SaveChangesAsync();
        await db.WebhookDeliveries.Where(d => d.Id == delivery.Id).ExecuteUpdateAsync(u => u.SetProperty(d => d.NextAttemptAt, dueAt));
    }

    private static async Task DispatchAsync(WebApplicationFactory<Program> host, Guid tenantId)
    {
        var run = await host.Services.GetRequiredService<ModuleJobRunner>().RunTenantAsync(WebhookDispatchJob.JobKey, tenantId, CancellationToken.None);
        Assert.Equal(ModuleJobRunStatus.Completed, run.Status);
    }

    private static (long Count, double Age) Read(WebApplicationFactory<Program> host)
    {
        IMeterFactory meters = host.Services.GetRequiredService<IMeterFactory>();
        long count = -1;
        double age = -1;
        using MeterListener listener = new()
        {
            InstrumentPublished = (instrument, l) =>
            {
                if (instrument.IsObservable && instrument.Meter.Name == WebhookMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, meters))
                {
                    l.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>((_, value, _, _) => count = value);
        listener.SetMeasurementEventCallback<double>((_, value, _, _) => age = value);
        listener.Start();
        listener.RecordObservableInstruments();
        return (count, age);
    }
}
