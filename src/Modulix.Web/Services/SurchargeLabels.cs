using System.Text.Json.Nodes;

namespace Modulix.Web.Services;

/// <summary>Ek ücret kuralı ekranının etiketleri ve metin dönüşümleri (Türkçe ad kaynak metindir, ADR-0034) (ADR-0018 devamı, dilim 2d); anahtarlar sunucudaki kural sözlüğüdür.</summary>
public static class SurchargeLabels
{
    public const string KindGroup = "crm.surcharge-kind";
    public const string PresentationGroup = "crm.surcharge-presentation";
    public const string OperatorGroup = "crm.surcharge-operator";

    // Türkçe ad kaynak metindir; etkin dilin sözlüğünde `{grup}.{anahtar küçük harf}` yoksa o gösterilir. Özellik olarak tanımlıdır:
    // metinler sınıf yüklenirken değil, her okunuşta çözülür (sözlük sonradan yüklenir).
    public static IReadOnlyList<(string Key, string Label)> Kinds => Translate(KindGroup, KindSource);

    public static IReadOnlyList<(string Key, string Label)> Presentations => Translate(PresentationGroup, PresentationSource);

    public static IReadOnlyList<(string Key, string Label)> Operators => Translate(OperatorGroup, OperatorSource);

    private static readonly (string Key, string Label)[] KindSource =
    [
        ("Fixed", "Sabit tutar"),
        ("Percent", "Yüzde"),
        ("Minimum", "Asgari bedel"),
        ("Duration", "Süreye bağlı"),
    ];

    private static readonly (string Key, string Label)[] PresentationSource =
    [
        ("SeparateLine", "Ayrı satır"),
        ("IncludedInGroup", "Grubun içinde"),
        ("BreakdownOnly", "Yalnızca dökümde"),
    ];

    private static readonly (string Key, string Label)[] OperatorSource =
    [
        ("Equals", "eşittir"),
        ("NotEquals", "eşit değildir"),
        ("GreaterThan", "büyüktür"),
        ("GreaterOrEqual", "büyük veya eşittir"),
        ("LessThan", "küçüktür"),
        ("LessOrEqual", "küçük veya eşittir"),
    ];

    public static string Kind(string key) => Find(Kinds, key);

    public static string Presentation(string key) => Find(Presentations, key);

    public static string Operator(string key) => Find(Operators, key);

    /// <summary>Kuralın ne hesapladığını tek satırda özetler (liste sütunu).</summary>
    private static IReadOnlyList<(string Key, string Label)> Translate(string group, (string Key, string Label)[] source) =>
        [.. source.Select(x => (x.Key, CrmText.Of(group, x.Key, x.Label)))];

    public static string Summary(string kind, string currency, decimal? amount, decimal? percent, string? group, string? baseKey, string? durationKey, decimal freeUnits) => kind switch
    {
        "Fixed" => Format("fixed", "{0} sabit", Money(amount, currency)),
        "Percent" => Format("percent", "%{0} × {1}", Number(percent), baseKey ?? "?"),
        "Minimum" => Format("minimum", "{0} grubu en az {1}", group ?? "?", Money(amount, currency)),
        "Duration" => Format("duration", "{0} süresi, ilk {1} birim ücretsiz, sonrası {2}", durationKey ?? "?", Number(freeUnits),
            amount is not null ? Money(amount, currency) : Format("percent", "%{0} × {1}", Number(percent), baseKey ?? "?")),
        _ => kind,
    };

    // Özet cümleleri `crm.surcharge.summary.*` anahtarlarındadır; sözlük yüklenmemişken Türkçe kaynak metin kullanılır.
    private static string Format(string name, string source, params object[] args) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, Texts.GetOr($"crm.surcharge.summary.{name}", source), args);

    public static string Money(decimal? value, string currency) => $"{Number(value)} {currency}";

    public static string Number(decimal? value) => (value ?? 0m).ToString("0.##", System.Globalization.CultureInfo.GetCultureInfo("tr-TR"));

    /// <summary>"a, b" metnini kararlı sırayla anahtar listesine çevirir; boş girdi boş dizi verir.</summary>
    public static JsonArray ParseKeys(string? text) =>
        [.. (text ?? string.Empty).Split([',', ';', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal).Select(k => (JsonNode)JsonValue.Create(k)!)];

    public static string JoinKeys(JsonArray? keys) =>
        keys is null ? string.Empty : string.Join(", ", keys.Select(k => k?.GetValue<string>()).Where(k => !string.IsNullOrEmpty(k)));

    private static string Find(IReadOnlyList<(string Key, string Label)> items, string key) =>
        items.FirstOrDefault(i => i.Key == key).Label ?? key;
}
