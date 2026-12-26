using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Modulix.Modules.Orders.Domain;
using Modulix.Shared.Orders;

namespace Modulix.Modules.Orders.Lifecycle;

/// <summary>
/// Sevkiyat teslim bildiriminin saf kuralları: bildirim sipariş tarihçesinin gerekçe sütununda kompakt JSON olarak durur (yeni sütun yok). Sınıra
/// sığmayan metinde önce neden, sonra teslim alan kısaltılır. Ham JSON API yanıtına çıkmaz; sunucu tipli <see cref="ShipmentNoticeDto"/> döner.
/// </summary>
public static class DeliveryNoticeRules
{
    // Türkçe karakterler kaçışlanmadan yazılır (sütun sınırı dardır); metin HTML'e doğrudan basılmaz.
    internal static readonly JsonSerializerOptions Options = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Encode(ShipmentNoticeDto notice)
    {
        var stored = new Stored(
            notice.DeliveryId, notice.ProofId, notice.DeliveryNumber, notice.Outcome, notice.ReceivedAt, notice.ReceivedBy, notice.Damaged, notice.Shortage, notice.FailureReason);
        string json = JsonSerializer.Serialize(stored, Options);
        while (json.Length > SalesOrder.ReasonMaxLength)
        {
            int excess = json.Length - SalesOrder.ReasonMaxLength;
            if (stored.FailureReason is { Length: > 0 } reason)
            {
                stored = stored with { FailureReason = Shorten(reason, excess) };
            }
            else if (stored.ReceivedBy is { Length: > 0 } receiver)
            {
                stored = stored with { ReceivedBy = Shorten(receiver, excess) };
            }
            else
            {
                break;
            }

            json = JsonSerializer.Serialize(stored, Options);
        }

        return json;
    }

    /// <summary>Tarihçe gerekçesinden bildirim; biçim uymuyorsa boş.</summary>
    public static ShipmentNoticeDto? Decode(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Stored>(reason, Options) is { Outcome: not null } s && s.DeliveryId != Guid.Empty
                ? new ShipmentNoticeDto(s.DeliveryId, s.ProofId, s.DeliveryNumber ?? string.Empty, s.Outcome, s.ReceivedAt, s.ReceivedBy, s.Damaged, s.Shortage, s.FailureReason)
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Teslimat başına en son alınan bildirim.</summary>
    public static Dictionary<Guid, ShipmentNoticeDto> LatestByDelivery(IEnumerable<string?> reasons) =>
        reasons.Select(Decode).OfType<ShipmentNoticeDto>()
            .GroupBy(n => n.DeliveryId)
            .ToDictionary(g => g.Key, g => g.OrderBy(n => n.ReceivedAt).Last());

    // Kaçışlanan karakterler birden çok yer tuttuğu için döngü sığana dek küçük adımlarla yinelenir; vekil çifti ortadan bölünmez.
    internal static string Shorten(string text, int excess)
    {
        string body = text.TrimEnd('…');
        int length = body.Length - Math.Clamp(excess, 1, Math.Max(1, body.Length / 8));
        if (length > 0 && char.IsHighSurrogate(body[length - 1]))
        {
            length--;
        }

        return length <= 0 ? string.Empty : body[..length] + "…";
    }

    private sealed record Stored(
        [property: JsonPropertyName("d")] Guid DeliveryId,
        [property: JsonPropertyName("p")] Guid ProofId,
        [property: JsonPropertyName("n")] string? DeliveryNumber,
        [property: JsonPropertyName("o")] string Outcome,
        [property: JsonPropertyName("at")] DateTimeOffset ReceivedAt,
        [property: JsonPropertyName("by")] string? ReceivedBy,
        [property: JsonPropertyName("dm")] bool Damaged,
        [property: JsonPropertyName("sh")] bool Shortage,
        [property: JsonPropertyName("r")] string? FailureReason);
}
