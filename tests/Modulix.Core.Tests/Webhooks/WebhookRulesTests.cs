using System.Net;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Webhooks;

namespace Modulix.Core.Tests.Webhooks;

/// <summary>ADR-0064: giden webhook adres doğrulaması, iç ağ engeli (SSRF), Standard Webhooks imzası, gövde ve yeniden deneme.</summary>
public sealed class WebhookRulesTests
{
    [Theory]
    [InlineData("https://hooks.example.com/modulix")]
    [InlineData("https://hooks.example.com:8443/a?b=c")]
    [InlineData("https://8.8.8.8/hook")]
    public void A_public_https_address_is_accepted(string url) => Assert.Null(WebhookRules.ValidateUrl(url));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://hooks.example.com/a")]
    [InlineData("ftp://hooks.example.com/a")]
    [InlineData("https://user:pass@hooks.example.com/a")]
    [InlineData("https://hooks.example.com/a#x")]
    [InlineData("https://hooks.example.com:22/a")]
    [InlineData("https://localhost/a")]
    [InlineData("https://api.localhost/a")]
    [InlineData("https://db.internal/a")]
    [InlineData("https://printer.local/a")]
    [InlineData("https://intranet/a")]
    [InlineData("https://127.0.0.1/a")]
    [InlineData("https://10.1.2.3/a")]
    [InlineData("https://169.254.169.254/latest/meta-data")]
    [InlineData("https://192.168.1.1/a")]
    [InlineData("https://[::1]/a")]
    [InlineData("https://[::ffff:127.0.0.1]/a")]
    [InlineData("https://[fd00::1]/a")]
    [InlineData("https://relative")]
    [InlineData("/relative/path")]
    public void Invalid_or_internal_addresses_are_rejected(string? url) => Assert.NotNull(WebhookRules.ValidateUrl(url));

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("10.0.0.1")]
    [InlineData("100.64.0.1")]
    [InlineData("127.0.0.53")]
    [InlineData("169.254.169.254")]
    [InlineData("172.16.0.1")]
    [InlineData("172.31.255.255")]
    [InlineData("192.168.0.1")]
    [InlineData("198.18.0.1")]
    [InlineData("224.0.0.1")]
    [InlineData("255.255.255.255")]
    [InlineData("::")]
    [InlineData("::1")]
    [InlineData("fe80::1")]
    [InlineData("fc00::1")]
    [InlineData("ff02::1")]
    [InlineData("::ffff:10.0.0.1")]
    [InlineData("::ffff:169.254.169.254")]
    [InlineData("64:ff9b::a00:1")]
    [InlineData("2002:a00:1::1")]
    [InlineData("2001:db8::1")]
    [InlineData("2001:0:4136:e378:8000:63bf:3fff:fdd2")]
    [InlineData("64:ff9b:1::a00:1")]
    [InlineData("192.88.99.1")]
    public void Private_and_reserved_addresses_are_blocked(string address) => Assert.True(WebhookRules.IsBlocked(IPAddress.Parse(address)));

    [Theory]
    [InlineData("8.8.8.8")]
    [InlineData("172.32.0.1")]
    [InlineData("100.128.0.1")]
    [InlineData("2606:4700:4700::1111")]
    [InlineData("::ffff:8.8.8.8")]
    public void Public_addresses_are_allowed(string address) => Assert.False(WebhookRules.IsBlocked(IPAddress.Parse(address)));

    [Fact]
    public void Signature_matches_the_standard_webhooks_reference_vector()
    {
        // Standard Webhooks belirtimindeki örnek (svix/webhooks kitaplıklarının test vektörü).
        string signature = WebhookRules.Sign("whsec_MfKQ9r8GKYqrTwjUPD8ILPZIo2LaLaSw", "msg_p5jXN8AQM9LWM0D4loKWxJek", 1614265330, "{\"test\": 2432232314}");

        Assert.Equal("v1,g0hM9SsE+OTPJTGt/tmIKtSyZlE3uFJELVlNIOLJ1OE=", signature);
    }

    [Fact]
    public void A_changed_body_changes_the_signature_and_secrets_are_random()
    {
        string secret = WebhookRules.NewSecret();

        Assert.StartsWith("whsec_", secret);
        Assert.Equal(32, Convert.FromBase64String(secret["whsec_".Length..]).Length);
        Assert.NotEqual(secret, WebhookRules.NewSecret());
        Assert.NotEqual(WebhookRules.Sign(secret, "id", 1, "{\"a\":1}"), WebhookRules.Sign(secret, "id", 1, "{\"a\":2}"));
    }

    [Fact]
    public void Body_carries_the_event_and_only_the_given_fields()
    {
        Guid eventId = Guid.NewGuid();
        Guid recordId = Guid.NewGuid();
        EventEnvelope envelope = new(
            eventId, Guid.NewGuid(), "crm.opportunity.won", 1, "crm.opportunity", recordId, 4, Guid.NewGuid(), ExecutionSource.Api, null, null, 0,
            new JsonObject { ["stage"] = "Won" }, new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero))
        {
            HiddenFields = ["wonAmount"],
        };

        JsonObject body = JsonNode.Parse(WebhookRules.BuildBody(envelope))!.AsObject();

        Assert.Equal("crm.opportunity.won", (string?)body["type"]);
        Assert.Equal(eventId.ToString(), (string?)body["id"]);
        Assert.Equal(recordId.ToString(), (string?)body["data"]!["recordId"]);
        Assert.Equal(4, (long?)body["data"]!["recordVersion"]);
        Assert.Equal("Won", (string?)body["data"]!["fields"]!["stage"]);
        Assert.Null(body["data"]!["fields"]!["wonAmount"]);
        Assert.Equal("wonAmount", (string?)body["data"]!["hiddenFields"]![0]);
    }

    [Fact]
    public void Failed_attempts_back_off_and_end_as_failed()
    {
        DateTimeOffset now = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
        WebhookDelivery delivery = WebhookDelivery.Create(Guid.NewGuid(), Guid.NewGuid(), "crm.lead.converted", 1, "{}", isTest: false, now);

        delivery.RecordAttempt(500, null, now, WebhookRules.MaxAttempts);
        Assert.Equal(WebhookDeliveryStatus.Pending, delivery.Status);
        Assert.Equal(now + TimeSpan.FromMinutes(1), delivery.NextAttemptAt);
        Assert.Equal("HTTP 500", delivery.LastError);

        for (int i = 1; i < WebhookRules.MaxAttempts; i++)
        {
            delivery.RecordAttempt(null, "Zaman aşımı.", now, WebhookRules.MaxAttempts);
        }

        Assert.Equal(WebhookDeliveryStatus.Failed, delivery.Status);
        Assert.Equal(WebhookRules.MaxAttempts, delivery.Attempts);
        Assert.Null(delivery.NextAttemptAt);
    }

    [Fact]
    public void A_2xx_answer_succeeds_and_a_redirect_does_not()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        WebhookDelivery ok = WebhookDelivery.Create(Guid.NewGuid(), Guid.NewGuid(), "x.y.z", 1, "{}", isTest: false, now);
        WebhookDelivery redirect = WebhookDelivery.Create(Guid.NewGuid(), Guid.NewGuid(), "x.y.z", 1, "{}", isTest: false, now);

        ok.RecordAttempt(204, null, now, WebhookRules.MaxAttempts);
        redirect.RecordAttempt(302, "HTTP 302 (yönlendirme izlenmez)", now, WebhookRules.MaxAttempts);

        Assert.Equal(WebhookDeliveryStatus.Succeeded, ok.Status);
        Assert.Equal(WebhookDeliveryStatus.Pending, redirect.Status);
        Assert.Equal(1, redirect.Attempts);
    }

    [Fact]
    public void A_rotated_secret_signs_with_both_secrets_until_the_overlap_ends()
    {
        DateTimeOffset now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        WebhookEndpoint endpoint = WebhookEndpoint.Create("ERP", "https://erp.example.com/h", ["crm.opportunity.won"], true, "eski", Guid.NewGuid(), now);

        Assert.Null(endpoint.ActivePreviousSecret(now));
        endpoint.RotateSecret("yeni", Guid.NewGuid(), now);

        Assert.Equal(("yeni", 2L), (endpoint.ProtectedSecret, endpoint.Version));
        Assert.Equal("eski", endpoint.ActivePreviousSecret(now + WebhookRules.SecretOverlap - TimeSpan.FromSeconds(1)));
        Assert.Null(endpoint.ActivePreviousSecret(now + WebhookRules.SecretOverlap));

        string a = WebhookRules.NewSecret();
        string b = WebhookRules.NewSecret();
        Assert.Equal($"{WebhookRules.Sign(a, "id", 5, "{}")} {WebhookRules.Sign(b, "id", 5, "{}")}", WebhookRules.Sign([a, b], "id", 5, "{}"));
    }

    [Fact]
    public void Repeated_failures_disable_the_endpoint_and_enabling_it_again_clears_the_counter()
    {
        DateTimeOffset now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        Guid user = Guid.NewGuid();
        WebhookEndpoint endpoint = WebhookEndpoint.Create("ERP", "https://erp.example.com/h", ["crm.opportunity.won"], true, "s", user, now);

        for (int i = 1; i < WebhookRules.AutoDisableAfterFailures; i++)
        {
            Assert.False(endpoint.RecordResult(false, now));
        }

        // Başarı sayacı sıfırlar: sınır yeniden baştan sayılır.
        Assert.False(endpoint.RecordResult(true, now));
        Assert.Equal(0, endpoint.ConsecutiveFailures);
        for (int i = 1; i < WebhookRules.AutoDisableAfterFailures; i++)
        {
            Assert.False(endpoint.RecordResult(false, now));
        }

        Assert.True(endpoint.RecordResult(false, now));
        Assert.False(endpoint.IsEnabled);
        Assert.Equal(now, endpoint.AutoDisabledAt);
        Assert.False(endpoint.RecordResult(false, now)); // zaten kapalı: ikinci kez bildirilmez

        endpoint.Update("ERP", endpoint.Url, endpoint.EventTypeList, true, user, now);
        Assert.True(endpoint.IsEnabled);
        Assert.Equal((0, null), (endpoint.ConsecutiveFailures, endpoint.AutoDisabledAt));
    }

    [Fact]
    public void Only_failed_or_cancelled_deliveries_can_be_requeued()
    {
        DateTimeOffset now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        WebhookDelivery pending = WebhookDelivery.Create(Guid.NewGuid(), Guid.NewGuid(), "x.y.z", 1, "{}", isTest: false, now);
        WebhookDelivery failed = WebhookDelivery.Create(Guid.NewGuid(), Guid.NewGuid(), "x.y.z", 1, "{}", isTest: false, now);
        WebhookDelivery done = WebhookDelivery.Create(Guid.NewGuid(), Guid.NewGuid(), "x.y.z", 1, "{}", isTest: false, now);
        failed.RecordAttempt(500, null, now, maxAttempts: 1);
        done.RecordAttempt(200, null, now, maxAttempts: 1);

        Assert.False(pending.Requeue(now));
        Assert.False(done.Requeue(now));
        Assert.True(failed.Requeue(now.AddHours(1)));
        Assert.Equal((WebhookDeliveryStatus.Pending, 0, now.AddHours(1)), (failed.Status, failed.Attempts, failed.NextAttemptAt));
    }

    [Fact]
    public void Field_selection_limits_the_body_and_does_not_name_unselected_hidden_fields()
    {
        EventEnvelope envelope = new(
            Guid.NewGuid(), Guid.NewGuid(), "crm.opportunity.won", 1, "crm.opportunity", Guid.NewGuid(), 4, Guid.NewGuid(), ExecutionSource.Api, null, null, 0,
            new JsonObject { ["stage"] = "Won", ["ownerId"] = "u1", ["companyId"] = "c1" }, new DateTimeOffset(2026, 12, 6, 10, 0, 0, TimeSpan.Zero))
        {
            HiddenFields = ["wonAmount", "wonCurrency"],
        };

        JsonObject data = JsonNode.Parse(WebhookRules.BuildBody(envelope, ["stage", "wonAmount"]))!["data"]!.AsObject();
        Assert.Equal(["stage"], data["fields"]!.AsObject().Select(p => p.Key));
        Assert.Equal(["wonAmount"], data["hiddenFields"]!.AsArray().Select(n => (string?)n));

        // Seçim yoksa bütün alanlar gider.
        JsonObject all = JsonNode.Parse(WebhookRules.BuildBody(envelope, null))!["data"]!.AsObject();
        Assert.Equal(3, all["fields"]!.AsObject().Count);
    }

    [Fact]
    public void Field_selection_is_stored_sorted_and_read_back_per_event()
    {
        DateTimeOffset now = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);
        Dictionary<string, IReadOnlyList<string>> selection = new() { ["b.c.d"] = ["z", "a", "a"], ["a.b.c"] = ["k"] };
        WebhookEndpoint endpoint = WebhookEndpoint.Create("ERP", "https://erp.example.com/h", ["a.b.c", "b.c.d", "c.d.e"], true, "s", Guid.NewGuid(), now, selection);

        Assert.Equal("{\"a.b.c\":[\"k\"],\"b.c.d\":[\"a\",\"z\"]}", endpoint.FieldSelection);
        Assert.Equal(["a", "z"], endpoint.SelectedFields("b.c.d"));
        Assert.Null(endpoint.SelectedFields("c.d.e"));

        endpoint.Update("ERP", endpoint.Url, endpoint.EventTypeList, true, Guid.NewGuid(), now);
        Assert.Null(endpoint.FieldSelection);
        Assert.Null(WebhookRules.SerializeFieldSelection(new Dictionary<string, IReadOnlyList<string>>()));

        // Okunamayan değer seçim yok sayılır, hata fırlatmaz.
        Assert.Empty(WebhookRules.ParseFieldSelection("{bozuk"));
        Assert.Empty(WebhookRules.ParseFieldSelection("[1]"));
        Assert.Equal(["a"], WebhookRules.ParseFieldSelection("{\"x.y.z\":[\"a\",1,null]}")["x.y.z"]);
    }
}
