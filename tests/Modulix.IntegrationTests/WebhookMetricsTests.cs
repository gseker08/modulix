using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Webhooks;
using Modulix.Infrastructure.Webhooks;

namespace Modulix.IntegrationTests;

/// <summary>Webhook ölçümleri (ADR-0064): ad ve etiketler. Veritabanı gerektirmez.</summary>
public class WebhookMetricsTests
{
    [Fact]
    public void Instruments_carry_only_outcome_and_test_tags()
    {
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory factory = services.GetRequiredService<IMeterFactory>();
        WebhookMetrics metrics = new(factory);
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
        WebhookMetrics metrics = new(factory);
        using MeterListener listener = Listen(factory, (_, _, _) => throw new InvalidOperationException("dinleyici"));

        metrics.Attempted(WebhookDeliveryStatus.Succeeded, isTest: false);
        metrics.Sent(TimeSpan.FromSeconds(1), WebhookDeliveryStatus.Succeeded);
        metrics.AutoDisabled();
        metrics.Enqueued();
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
