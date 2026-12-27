using System.Text.Json;
using System.Text.Json.Serialization;
using Modulix.Modules.Orders.Domain;
using Modulix.Shared.Orders;

namespace Modulix.Modules.Orders.Lifecycle;

/// <summary>
/// Depo çıkışı bildiriminin saf kuralları: <see cref="DeliveryNoticeRules"/> gibi tarihçenin gerekçe sütununda kompakt JSON olarak durur. Sınıra
/// sığmayan metinde sırayla kart adı, parti no, birim ve kart kodu kısaltılır. Ham JSON API yanıtına çıkmaz; sunucu tipli <see cref="StockIssueNoticeDto"/> döner.
/// </summary>
public static class StockIssueNoticeRules
{
    public static string Encode(StockIssueNoticeDto notice)
    {
        var stored = new Stored(
            notice.DeliveryId, notice.DeliveryNumber, notice.OrderLineId, notice.MovementId, notice.StockItemCode, notice.StockItemName, notice.Quantity,
            notice.UnitName, notice.LotNo, notice.Reversed);
        string json = JsonSerializer.Serialize(stored, DeliveryNoticeRules.Options);
        while (json.Length > SalesOrder.ReasonMaxLength)
        {
            int excess = json.Length - SalesOrder.ReasonMaxLength;
            if (stored.StockItemName is { Length: > 0 } name)
            {
                stored = stored with { StockItemName = DeliveryNoticeRules.Shorten(name, excess) };
            }
            else if (stored.LotNo is { Length: > 0 } lot)
            {
                stored = stored with { LotNo = DeliveryNoticeRules.Shorten(lot, excess) };
            }
            else if (stored.UnitName is { Length: > 0 } unit)
            {
                stored = stored with { UnitName = DeliveryNoticeRules.Shorten(unit, excess) };
            }
            else if (stored.StockItemCode is { Length: > 0 } code)
            {
                stored = stored with { StockItemCode = DeliveryNoticeRules.Shorten(code, excess) };
            }
            else
            {
                break;
            }

            json = JsonSerializer.Serialize(stored, DeliveryNoticeRules.Options);
        }

        return json;
    }

    /// <summary>Tarihçe gerekçesinden bildirim; biçim uymuyorsa boş.</summary>
    public static StockIssueNoticeDto? Decode(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Stored>(reason, DeliveryNoticeRules.Options) is { } s && s.MovementId != Guid.Empty
                ? new StockIssueNoticeDto(
                    s.DeliveryId, s.DeliveryNumber ?? string.Empty, s.OrderLineId, s.MovementId, s.StockItemCode ?? string.Empty, s.StockItemName ?? string.Empty,
                    s.Quantity, s.UnitName ?? string.Empty, s.LotNo ?? string.Empty, s.Reversed)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Stored(
        [property: JsonPropertyName("d")] Guid DeliveryId,
        [property: JsonPropertyName("n")] string? DeliveryNumber,
        [property: JsonPropertyName("l")] Guid OrderLineId,
        [property: JsonPropertyName("m")] Guid MovementId,
        [property: JsonPropertyName("c")] string? StockItemCode,
        [property: JsonPropertyName("s")] string? StockItemName,
        [property: JsonPropertyName("q")] decimal Quantity,
        [property: JsonPropertyName("u")] string? UnitName,
        [property: JsonPropertyName("lot")] string? LotNo,
        [property: JsonPropertyName("rv")] bool Reversed);
}
