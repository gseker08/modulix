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
}
