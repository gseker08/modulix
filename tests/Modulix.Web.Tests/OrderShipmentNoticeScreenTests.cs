namespace Modulix.Web.Tests;

/// <summary>
/// Sipariş teslimat ekranındaki sevkiyat teslim bildirimi: kart yalnız bildirim varken çizilir, teslim formu teslim alan ve tarihi bildirimden ön
/// doldurur (başarısız sonuçta doldurmaz) ve ekran Lojistik'ten bildirim istemez. Bileşen test altyapısı olmadığı için kural kaynak metinden denetlenir.
/// </summary>
public class OrderShipmentNoticeScreenTests
{
    private const string Page = "src/Modulix.Web/Pages/Orders/OrderFulfillment.razor";

    private static string Source()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, Page)))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);
        return File.ReadAllText(Path.Combine(directory!.FullName, Page)).ReplaceLineEndings("\n");
    }

    private static string Between(string source, string start, string end)
    {
        int from = source.IndexOf(start, StringComparison.Ordinal);
        Assert.True(from >= 0, start);
        int to = source.IndexOf(end, from, StringComparison.Ordinal);
        Assert.True(to > from, end);
        return source[from..to];
    }

    [Fact]
    public void The_notice_card_is_drawn_from_the_delivery_and_asks_for_confirmation_only_while_planned()
    {
        string card = Between(Source(), "@if (d.ShipmentNotice is { } notice)", "<ul>");

        Assert.Contains("OrderLabels.ShipmentNotice(notice)", card);
        Assert.Contains("CrmLabels.Time(notice.ReceivedAt)", card);
        string confirm = Between(card, "@if (d.Status == \"Planned\" && notice.Outcome != \"failed\")", "</div>\n                                }");
        Assert.Contains("orders.notice.confirm", confirm);
        Assert.Contains("@if (NeedsQuantityCheck(notice))", confirm);
        Assert.Contains("orders.notice.check-quantities", confirm);
        Assert.Contains("notice.Outcome == \"partial\" || notice.Damaged || notice.Shortage", Source());
    }

    [Fact]
    public void The_deliver_form_is_prefilled_from_a_successful_notice_only()
    {
        string choose = Between(Source(), "private void ChooseDelivery(", "private static bool NeedsQuantityCheck(");

        string prefill = Between(choose, "if (action == \"deliver\" && d.ShipmentNotice is { } notice && notice.Outcome != \"failed\")", "\n        }");
        Assert.Contains("receiver = notice.ReceivedBy ?? string.Empty;", prefill);
        Assert.Contains("actualDate = DateOnly.FromDateTime(notice.ReceivedAt.UtcDateTime);", prefill);
        // Varsayılanlar ön dolumdan önce sıfırlanır: önceki formun değeri sızmaz. Miktar planlanandan gelir.
        Assert.True(choose.IndexOf("receiver = string.Empty;", StringComparison.Ordinal) < choose.IndexOf("receiver = notice.ReceivedBy", StringComparison.Ordinal));
        Assert.Contains("quantities[l.OrderLineId] = l.Planned;", choose);
    }
}
