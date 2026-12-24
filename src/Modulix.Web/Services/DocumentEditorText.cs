using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Modulix.Shared.Templates;

namespace Modulix.Web.Services;

/// <summary>Düzenleyicinin tanıdığı alan: işaretin anahtarı (<c>alan.title</c>) ve arayüz dilindeki adı.</summary>
public sealed record DocumentEditorField(string Key, string Label);

/// <summary>Belge şablonu zengin metin düzenleyicisinin saf istemci mantığı (ADR-0066 dilim d4).</summary>
public static partial class DocumentEditorText
{
    /// <summary>Kalem tablosuna konan en çok sütun.</summary>
    private const int LineTableMaxColumns = 4;

    /// <summary>Arama için Türkçe'ye duyarlı küçültme: İ, I, ı ve i aynı sayılır.</summary>
    public static string Fold(string value) => value.Replace('İ', 'i').Replace('I', 'i').Replace('ı', 'i').ToLowerInvariant();

    /// <summary>Alan araması etiket ve anahtarda yapılır; boş arama hepsini geçirir.</summary>
    public static bool Matches(string label, string key, string? term)
    {
        string folded = Fold((term ?? string.Empty).Trim());
        return folded.Length == 0 || Fold(label).Contains(folded, StringComparison.Ordinal) || Fold(key).Contains(folded, StringComparison.Ordinal);
    }

    /// <summary>Gövdede görünen bir şey yoksa (yalnız boş paragraf, satır sonu, boşluk) true; tablo ve çizgi içerik sayılır.</summary>
    public static bool IsVisuallyEmpty(string? html)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return true;
        }

        if (TableOrRule().IsMatch(html))
        {
            return false;
        }

        return WebUtility.HtmlDecode(Markup().Replace(html, string.Empty)).All(c => char.IsWhiteSpace(c) || c == '\u200B');
    }

    /// <summary>Sunucu hatasının İçerik sekmesine ait olup olmadığı (metinler ve sayfa ayarı).</summary>
    public static bool IsContentError(string key) =>
        key.StartsWith("texts", StringComparison.OrdinalIgnoreCase) || string.Equals(key, "marginMm", StringComparison.OrdinalIgnoreCase);

    /// <summary>"Kalem tablosu ekle" ile gelen sütunlar: ilk kalem alanları.</summary>
    public static IReadOnlyList<DocumentEditorField> LineTableColumns(IEnumerable<TemplateFieldDto> fields) =>
        [.. fields.Take(LineTableMaxColumns).Select(f => new DocumentEditorField("satir." + f.Name, f.Label))];

    /// <summary>Sayfa panelinin başlık özeti, ör. "A4 dikey · 2 cm · logo · sayfa no".</summary>
    public static string PageSummary(int marginMm, bool showLogo, bool showPageNumber)
    {
        List<string> parts = [Texts.Get("templates.doc.editor.pageSummary", (marginMm / 10m).ToString("0.#", CultureInfo.CurrentCulture))];
        if (showLogo)
        {
            parts.Add(Texts.Get("templates.doc.editor.summaryLogo"));
        }

        if (showPageNumber)
        {
            parts.Add(Texts.Get("templates.doc.editor.summaryPageNumber"));
        }

        return string.Join(" · ", parts);
    }

    [GeneratedRegex(@"<(table|hr)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TableOrRule();

    [GeneratedRegex("<!--.*?-->|<[^>]*>", RegexOptions.Singleline)]
    private static partial Regex Markup();
}
