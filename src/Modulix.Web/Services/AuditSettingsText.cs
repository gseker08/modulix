using System.Globalization;

namespace Modulix.Web.Services;

/// <summary>
/// Denetim ayarları ekranının (ADR-0075) metinleri ve okuma denetimi değerinin (virgülle ayrılmış kayıt türü anahtarları) ayrıştırılıp
/// birleştirilmesi.
/// </summary>
public static class AuditSettingsText
{
    public const string Yes = "true";
    public const string No = "false";

    private const string ViewedSuffix = ".audit.viewed";

    public static string ViewedKey(string moduleKey) => moduleKey + ViewedSuffix;

    public static HashSet<string> Parse(string? value) =>
        (value ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Kaydedilecek değer: ekranda gösterilen türlerden seçilenler (ekrandaki sırayla). Ekranda görünmeyen (katalogdan kalkmış) kayıtlı
    /// anahtar geri gönderilmez: okumada zaten yok sayılır, sunucu yazarken ayıklar.
    /// </summary>
    public static string Merge(IReadOnlyList<string> shown, IReadOnlySet<string> selected) =>
        string.Join(',', shown.Where(selected.Contains));

    /// <summary>Ekrandaki seçim kayıtlı değerden farklı mı; yalnız sıra farkı değişiklik sayılmaz.</summary>
    public static bool IsChanged(string? saved, IReadOnlyList<string> shown, IReadOnlySet<string> selected)
    {
        var stored = Parse(saved);
        return shown.Any(k => stored.Contains(k) != selected.Contains(k));
    }

    public static string Retention(int months) =>
        string.Format(CultureInfo.InvariantCulture, Texts.GetOr("admin.audit.settings.months", "{0} ay"), months);

    public static string SensitiveFields(int count) =>
        count == 0 ? "—" : string.Format(CultureInfo.InvariantCulture, Texts.GetOr("admin.audit.settings.fieldCount", "{0} alan"), count);
}
