using System.Globalization;
using System.Text.Json.Nodes;

namespace Modulix.Core.Templates.Documents;

/// <summary>
/// Kayıt değerlerinin belgedeki biçimi (ADR-0066 dilim d4): tarih gün.ay.yıl, sayı ve para Türkiye biçimi. Para biriminde simge değil kod
/// basılır (PDF yazı tipinde bütün simgeler yoktur). Çözülemeyen değer boş metindir; ham anahtar basılmaz.
/// </summary>
public static class DocumentValueFormatter
{
    private static readonly NumberFormatInfo Turkish = new() { NumberGroupSeparator = ".", NumberDecimalSeparator = "," };

    public static string Number(JsonNode? node) =>
        Decimal(node) is { } value ? value.ToString("#,0.####", Turkish) : string.Empty;

    /// <summary>Tutar ve para birimi kodu (ör. "1.234,50 TRY"); tutar yoksa boş.</summary>
    public static string Money(JsonNode? amount, JsonNode? currency)
    {
        if (Decimal(amount) is not { } value)
        {
            return string.Empty;
        }

        string text = value.ToString("#,0.00", Turkish);
        return Text(currency) is { Length: > 0 } code ? $"{text} {code.ToUpperInvariant()}" : text;
    }

    public static string Date(JsonNode? node) => Text(node) is { } value ? TemplateFiller.FormatDate(value) : string.Empty;

    /// <summary>UTC anı firmanın saat diliminde: gün.ay.yıl saat:dakika.</summary>
    public static string DateTime(JsonNode? node, TimeZoneInfo zone) =>
        DateTimeOffset.TryParse(Text(node), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset moment)
            ? TimeZoneInfo.ConvertTime(moment, zone).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture)
            : string.Empty;

    /// <summary>Metin değeri; metin değilse null.</summary>
    public static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static decimal? Decimal(JsonNode? node)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue(out decimal number))
        {
            return number;
        }

        if (value.TryGetValue(out long whole))
        {
            return whole;
        }

        if (value.TryGetValue(out int small))
        {
            return small;
        }

        if (value.TryGetValue(out double real))
        {
            return (decimal)real;
        }

        return decimal.TryParse(Text(node), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsed) ? parsed : null;
    }
}
