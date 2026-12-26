using Modulix.Modules.Orders.Domain;
using Modulix.Modules.Orders.Lifecycle;
using Modulix.Shared.Orders;

namespace Modulix.Modules.Orders.Tests;

/// <summary>Sevkiyat teslim bildiriminin tarihçe biçimi: gidiş dönüş, sütun sınırı ve teslimat başına son bildirim.</summary>
public class DeliveryNoticeRulesTests
{
    private static ShipmentNoticeDto Notice(string? receivedBy = "Ali Yılmaz", string? reason = null) => new(
        Guid.NewGuid(), Guid.NewGuid(), "TS-2026-000001", "delivered", new DateTimeOffset(2026, 12, 26, 10, 30, 0, TimeSpan.Zero), receivedBy, true, false, reason);

    [Fact]
    public void A_notice_round_trips_and_keeps_turkish_characters()
    {
        ShipmentNoticeDto notice = Notice("Şükrü Çağlar İğde");

        string json = DeliveryNoticeRules.Encode(notice);

        Assert.Contains("Şükrü Çağlar İğde", json);
        Assert.Equal(notice, DeliveryNoticeRules.Decode(json));
    }

    [Theory]
    [InlineData('x')]
    [InlineData('"')]
    [InlineData('\n')]
    public void Long_texts_are_shortened_until_the_reason_column_fits(char filler)
    {
        ShipmentNoticeDto notice = Notice(new string(filler, 200), new string(filler, 500));

        string json = DeliveryNoticeRules.Encode(notice);

        Assert.True(json.Length <= SalesOrder.ReasonMaxLength, $"{json.Length}");
        ShipmentNoticeDto decoded = DeliveryNoticeRules.Decode(json)!;
        Assert.Equal((notice.DeliveryId, notice.ProofId, notice.Outcome), (decoded.DeliveryId, decoded.ProofId, decoded.Outcome));
    }

    [Fact]
    public void Surrogate_pairs_are_not_split()
    {
        string json = DeliveryNoticeRules.Encode(Notice(null, string.Concat(Enumerable.Repeat("📦", 200))));

        Assert.True(json.Length <= SalesOrder.ReasonMaxLength);
        string reason = DeliveryNoticeRules.Decode(json)!.FailureReason!;
        Assert.False(char.IsHighSurrogate(reason.TrimEnd('…')[^1]));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("TS-1: teslim alan Ali")]
    [InlineData("{}")]
    public void Text_that_is_not_a_notice_is_ignored(string? reason) => Assert.Null(DeliveryNoticeRules.Decode(reason));

    [Fact]
    public void The_latest_notice_of_each_delivery_wins()
    {
        ShipmentNoticeDto first = Notice();
        ShipmentNoticeDto second = first with { ProofId = Guid.NewGuid(), Outcome = "partial", ReceivedAt = first.ReceivedAt.AddHours(1) };

        var latest = DeliveryNoticeRules.LatestByDelivery([DeliveryNoticeRules.Encode(second), DeliveryNoticeRules.Encode(first), "bozuk"]);

        Assert.Equal(second, Assert.Single(latest).Value);
    }
}
