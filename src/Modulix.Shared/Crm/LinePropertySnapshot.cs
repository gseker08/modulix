using System.Text.Encodings.Web;
using System.Text.Json;

namespace Modulix.Shared.Crm;

/// <summary>Teklif satırı özelliğinin anlık kopyası (teklif belgesi, kabul edilen teklif, sipariş ve sözleşme satırı).</summary>
public sealed record LinePropertyCopyDto(string Key, string Name, string DataType, string? Value, string? OptionLabel);

/// <summary>
/// Satır özellik kopyalarının JSON metin (sipariş/sözleşme satırı sütunu) dönüşümü ve gösterim kuralı. Boş değerli özellik kopyaya girmez,
/// yinelenen anahtarda ilki alınır, en çok <see cref="MaxCount"/> öğe saklanır; bozuk JSON boş liste sayılır (ekranı/aktarımı çökertmez).
/// </summary>
public static class LinePropertySnapshot
{
    public const int MaxCount = 50;

    /// <summary>Sütun için güvenli üst sınır (50 öğe x 2000 karakter, en kötü JSON kaçışıyla 6 kat); kayıt deposu bu uzunluğu doğrular.</summary>
    public const int MaxJsonLength = 800_000;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Boş değerlileri ve yinelenenleri ayıklar; sıra korunur.</summary>
    public static IReadOnlyList<LinePropertyCopyDto> Normalize(IEnumerable<LinePropertyCopyDto>? items)
    {
        if (items is null)
        {
            return [];
        }

        List<LinePropertyCopyDto> result = [];
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (LinePropertyCopyDto item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.Key) || string.IsNullOrWhiteSpace(item.Value) || !seen.Add(item.Key))
            {
                continue;
            }

            result.Add(item);
            if (result.Count >= MaxCount)
            {
                break;
            }
        }

        return result;
    }

    /// <summary>Kopyaları JSON metne çevirir; saklanacak öğe yoksa null (sütun boş kalır).</summary>
    public static string? Serialize(IEnumerable<LinePropertyCopyDto>? items)
    {
        IReadOnlyList<LinePropertyCopyDto> normalized = Normalize(items);
        return normalized.Count == 0 ? null : JsonSerializer.Serialize(normalized, Options);
    }

    /// <summary>JSON metni güvenle okur; boş, bozuk ya da beklenmeyen biçim boş liste verir.</summary>
    public static IReadOnlyList<LinePropertyCopyDto> Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            List<LinePropertyCopyDto>? items = JsonSerializer.Deserialize<List<LinePropertyCopyDto>>(json, Options);
            return Normalize(items);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return [];
        }
    }

    /// <summary>Gösterilecek değer: Choice için seçenek etiketi, YesNo için Evet/Hayır metni, diğerleri için değerin kendisi.</summary>
    public static string DisplayValue(string dataType, string? value, string? optionLabel, string yes, string no)
    {
        if (string.Equals(dataType, "Choice", StringComparison.OrdinalIgnoreCase))
        {
            return !string.IsNullOrWhiteSpace(optionLabel) ? optionLabel : value ?? string.Empty;
        }

        if (string.Equals(dataType, "YesNo", StringComparison.OrdinalIgnoreCase))
        {
            return string.Equals(value?.Trim(), "true", StringComparison.OrdinalIgnoreCase) || value?.Trim() == "1" ? yes : no;
        }

        return value ?? string.Empty;
    }
}
