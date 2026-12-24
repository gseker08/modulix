using System.Text.RegularExpressions;

namespace Modulix.Core.Templates.Documents;

/// <summary>Belge şablonu kuralları (ADR-0066 dilim d4): alanlar, sınırlar, gövde temizliği ve kopya adı.</summary>
public static partial class DocumentTemplateRules
{
    public const int MaxTemplatesPerTenant = 500;

    public const string DocumentDate = "belge.tarih";
    public const string DocumentPreparedBy = "belge.hazirlayan";
    public const string CompanyName = "sirket.ad";

    /// <summary>Kalem alanı öneki: metninde <c>{{satir.alan}}</c> bulunan tablo satırı her kalem için yinelenir (<see cref="DocumentLineRows"/>).</summary>
    public const string LinePrefix = "satir.";

    /// <summary>Kayıt türünden bağımsız alanlar.</summary>
    public static IReadOnlyList<string> CommonFields { get; } = [DocumentDate, DocumentPreparedBy, CompanyName];

    public static bool IsValidMargin(int marginMm) => marginMm is >= DocumentTemplate.MinMarginMm and <= DocumentTemplate.MaxMarginMm;

    /// <summary>Metinlerde kayıt alanı (<c>alan.*</c>), kalem alanı (<c>satir.*</c>) ya da ortak alan olmayan ilk işaret; yoksa null.</summary>
    public static string? FirstUnknownField(IReadOnlySet<string> fieldNames, IReadOnlySet<string> lineFieldNames, params string?[] texts) =>
        texts.SelectMany(TemplateRules.Placeholders).FirstOrDefault(p =>
            !CommonFields.Contains(p, StringComparer.Ordinal)
            && !(p.StartsWith(TemplateRules.FieldPrefix, StringComparison.Ordinal) && fieldNames.Contains(p[TemplateRules.FieldPrefix.Length..]))
            && !(p.StartsWith(LinePrefix, StringComparison.Ordinal) && lineFieldNames.Contains(p[LinePrefix.Length..])));

    /// <summary>HTML'i temizler; belge üretimi dış adresten hiçbir şey indirmediği için görseller de silinir.</summary>
    public static string Clean(string? html) => ImageTag().Replace(HtmlSanitizer.Sanitize(html), string.Empty);

    /// <summary>Üst/alt bilgi için tek satırlık düz metin: satır sonları ve kontrol karakterleri boşluğa çevrilir, uçlar kırpılır.</summary>
    public static string PlainLine(string? text) =>
        string.Concat((text ?? string.Empty).ReplaceLineEndings(" ").Select(c => char.IsControl(c) ? ' ' : c)).Trim();

    /// <summary>"Ad (kopya)", çakışırsa "Ad (kopya 2)"…; ad, sonek sığacak biçimde kırpılır.</summary>
    public static string CopyName(string name, int attempt)
    {
        string suffix = attempt <= 1 ? " (kopya)" : $" (kopya {attempt})";
        int room = DocumentTemplate.NameMaxLength - suffix.Length;
        return (name.Length > room ? name[..room].TrimEnd() : name) + suffix;
    }

    // Temizlenmiş HTML'de öznitelik değerleri kodlu olduğu için ">" etiketi kesin bitirir.
    [GeneratedRegex("<img\\b[^>]*>")]
    private static partial Regex ImageTag();
}
