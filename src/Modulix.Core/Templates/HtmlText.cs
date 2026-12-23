using System.Net;
using System.Text.RegularExpressions;

namespace Modulix.Core.Templates;

/// <summary>
/// Temizlenmiş şablon HTML'ini düz metne çevirir (ADR-0066 dilim d2): e-postanın düz metin karşılığı ve destek yanıtına ekleme. Blok etiketleri satır
/// sonu, liste öğesi "- ", bağlantı "metin (adres)", resim alternatif metni olur. Girdi <see cref="HtmlSanitizer"/> çıktısı varsayılır.
/// </summary>
public static partial class HtmlText
{
    public static string FromHtml(string? html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return string.Empty;
        }

        // Kaynak HTML'deki satır sonları boşluktur; satırlar yalnızca etiketlerden doğar.
        string text = SourceSpaces().Replace(html, " ");
        text = Links().Replace(text, match =>
        {
            string url = WebUtility.HtmlDecode(match.Groups[1].Value);
            string label = Tags().Replace(match.Groups[2].Value, string.Empty).Trim();
            string shown = url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? url["mailto:".Length..] : url;
            string decoded = WebUtility.HtmlDecode(label);
            if (decoded.Length == 0)
            {
                return WebUtility.HtmlEncode(shown);
            }

            return decoded == url || decoded == shown ? label : $"{label} ({WebUtility.HtmlEncode(shown)})";
        });
        text = ImageAlts().Replace(text, "$1");
        text = ListItems().Replace(text, "\n- ");
        text = Cells().Replace(text, " ");
        text = Paragraphs().Replace(text, "\n\n");
        text = Lines().Replace(text, "\n");
        text = WebUtility.HtmlDecode(Tags().Replace(text, string.Empty)).Replace('\u00A0', ' ');
        text = string.Join('\n', text.Split('\n').Select(line => Spaces().Replace(line, " ").Trim()));
        return BlankLines().Replace(text, "\n\n").Trim();
    }

    [GeneratedRegex(@"[\r\n\t ]+")]
    private static partial Regex SourceSpaces();

    [GeneratedRegex("<a\\b[^>]*?\\bhref=\"([^\"]*)\"[^>]*>(.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex Links();

    [GeneratedRegex("<img\\b[^>]*?\\balt=\"([^\"]*)\"[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ImageAlts();

    [GeneratedRegex(@"<li\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex ListItems();

    [GeneratedRegex(@"</t[dh]>", RegexOptions.IgnoreCase)]
    private static partial Regex Cells();

    [GeneratedRegex(@"</(p|h[1-4]|ul|ol|table)>", RegexOptions.IgnoreCase)]
    private static partial Regex Paragraphs();

    [GeneratedRegex(@"<(br|hr)\b[^>]*>|</?div\b[^>]*>|</tr>|<(p|h[1-4]|ul|ol|table)\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex Lines();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex Tags();

    [GeneratedRegex(@" {2,}")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();
}
