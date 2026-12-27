using Modulix.Modules.Orders.Domain;
using Modulix.Modules.Orders.Lifecycle;
using Modulix.Shared.Orders;

namespace Modulix.Modules.Orders.Tests;

/// <summary>Depo çıkışı bildiriminin tarihçe gerekçesine yazımı ve okunması.</summary>
public class StockIssueNoticeRulesTests
{
    private static StockIssueNoticeDto Notice(string code = "SNC-1", string name = "Çelik şasi", string lot = "L1") => new(
        Guid.NewGuid(), "TS-2026-000001", Guid.NewGuid(), Guid.NewGuid(), code, name, 1.5m, "Adet", lot, true);

    [Fact]
    public void A_notice_round_trips_with_turkish_characters()
    {
        StockIssueNoticeDto notice = Notice();

        string json = StockIssueNoticeRules.Encode(notice);

        Assert.Contains("Çelik şasi", json);
        Assert.Equal(notice, StockIssueNoticeRules.Decode(json));
    }

    [Theory]
    [InlineData("ş")]
    [InlineData("\"")]
    [InlineData("📦")]
    public void Long_texts_are_shortened_to_the_column_limit_and_ids_are_kept(string filler)
    {
        string text = string.Concat(Enumerable.Repeat(filler, 200));
        StockIssueNoticeDto notice = Notice(text, text, text);

        string json = StockIssueNoticeRules.Encode(notice);

        Assert.True(json.Length <= SalesOrder.ReasonMaxLength);
        StockIssueNoticeDto decoded = StockIssueNoticeRules.Decode(json)!;
        Assert.Equal((notice.DeliveryId, notice.MovementId, notice.OrderLineId, notice.Quantity), (decoded.DeliveryId, decoded.MovementId, decoded.OrderLineId, decoded.Quantity));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("elle yazılmış gerekçe")]
    [InlineData("{}")]
    public void Text_that_is_not_a_notice_is_ignored(string? reason) => Assert.Null(StockIssueNoticeRules.Decode(reason));
}
