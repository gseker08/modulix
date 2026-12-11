using System.Net;
using System.Text;

namespace Modulix.Core.Templates;

/// <summary>
/// E-posta şablonu gövdesi için izin listeli HTML temizleyici (ADR-0066); yeni paket yok. İzinli etiketler ve öznitelikler dışındaki her şey atılır:
/// script, style, iframe gibi etiketler içerikleriyle birlikte; bilinmeyen etiketler yalnızca etiket olarak (içerik metin kalır); yorumlar; on* ve style
/// öznitelikleri; http, https, mailto, tel dışındaki bağlantı adresleri (javascript: dahil). Çıktı kararlıdır: aynı girdi iki kez temizlenirse değişmez.
/// Metindeki <c>&lt;</c> ve <c>&gt;</c> her zaman kodlanır, böylece kırık etiketle yeni etiket oluşamaz.
/// </summary>
public static class HtmlSanitizer
{
    private static readonly HashSet<string> AllowedTags = new(StringComparer.Ordinal)
    {
        "p", "br", "b", "strong", "i", "em", "u", "a", "ul", "ol", "li", "table", "thead", "tbody", "tr", "td", "th",
        "span", "div", "img", "h1", "h2", "h3", "h4", "hr",
    };

    private static readonly HashSet<string> VoidTags = new(StringComparer.Ordinal) { "br", "hr", "img" };

    // İçeriğiyle birlikte atılan etiketler.
    private static readonly HashSet<string> DroppedWithContent = new(StringComparer.Ordinal)
    {
        "script", "style", "iframe", "object", "embed", "noscript", "template", "textarea", "title", "head", "svg", "math", "applet", "frameset",
    };

    private static readonly Dictionary<string, HashSet<string>> AllowedAttributes = new(StringComparer.Ordinal)
    {
        ["a"] = new(StringComparer.Ordinal) { "href", "title" },
        ["img"] = new(StringComparer.Ordinal) { "src", "alt", "width", "height" },
        ["td"] = new(StringComparer.Ordinal) { "colspan", "rowspan", "align" },
        ["th"] = new(StringComparer.Ordinal) { "colspan", "rowspan", "align" },
        ["table"] = new(StringComparer.Ordinal) { "border", "cellpadding", "cellspacing", "width", "align" },
        ["div"] = new(StringComparer.Ordinal) { "align" },
        ["p"] = new(StringComparer.Ordinal) { "align" },
    };

    private static readonly string[] SafeSchemes = ["http://", "https://", "mailto:", "tel:"];

    public static string Sanitize(string? html)
    {
        if (string.IsNullOrEmpty(html))
        {
            return string.Empty;
        }

        StringBuilder output = new(html.Length);
        int i = 0;
        while (i < html.Length)
        {
            char c = html[i];
            if (c == '>')
            {
                output.Append("&gt;");
                i++;
                continue;
            }

            if (c != '<')
            {
                output.Append(c);
                i++;
                continue;
            }

            if (string.CompareOrdinal(html, i, "<!--", 0, 4) == 0)
            {
                int end = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                i = end < 0 ? html.Length : end + 3;
                continue;
            }

            // Etiket mi? "<" ardından (varsa "/") harf gelmelidir; aksi halde düz metindir.
            int nameStart = i + 1;
            bool closing = nameStart < html.Length && html[nameStart] == '/';
            if (closing)
            {
                nameStart++;
            }

            if (nameStart >= html.Length || !char.IsAsciiLetter(html[nameStart]))
            {
                if (nameStart < html.Length && (html[nameStart] == '!' || html[nameStart] == '?'))
                {
                    // <!DOCTYPE ...> ve <?xml ...?>: ilk ">" e kadar atılır.
                    int endDecl = html.IndexOf('>', nameStart);
                    i = endDecl < 0 ? html.Length : endDecl + 1;
                    continue;
                }

                output.Append("&lt;");
                i++;
                continue;
            }

            int nameEnd = nameStart;
            while (nameEnd < html.Length && (char.IsAsciiLetterOrDigit(html[nameEnd])))
            {
                nameEnd++;
            }

            string name = html[nameStart..nameEnd].ToLowerInvariant();
            int tagEnd = FindTagEnd(html, nameEnd);
            if (tagEnd < 0)
            {
                // Kapanmamış etiket: kalanı atılır.
                break;
            }

            string attributeText = html[nameEnd..tagEnd];
            i = tagEnd + 1;

            if (DroppedWithContent.Contains(name))
            {
                if (!closing)
                {
                    i = SkipToClosing(html, i, name);
                }

                continue;
            }

            if (!AllowedTags.Contains(name))
            {
                continue;
            }

            if (closing)
            {
                if (!VoidTags.Contains(name))
                {
                    output.Append("</").Append(name).Append('>');
                }

                continue;
            }

            output.Append('<').Append(name);
            AppendAttributes(output, name, attributeText);
            output.Append('>');
        }

        return output.ToString();
    }

    // Etiketin ">" karakterini bulur; tırnak içindeki ">" etiketi bitirmez.
    private static int FindTagEnd(string html, int from)
    {
        char quote = '\0';
        for (int i = from; i < html.Length; i++)
        {
            char c = html[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }

                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return i;
            }
        }

        return -1;
    }

    private static int SkipToClosing(string html, int from, string name)
    {
        int index = html.IndexOf("</" + name, from, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return html.Length;
        }

        int end = html.IndexOf('>', index);
        return end < 0 ? html.Length : end + 1;
    }

    private static void AppendAttributes(StringBuilder output, string tag, string text)
    {
        if (!AllowedAttributes.TryGetValue(tag, out HashSet<string>? allowed))
        {
            return;
        }

        HashSet<string> seen = new(StringComparer.Ordinal);
        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == '/'))
            {
                i++;
            }

            int nameStart = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] != '=' && text[i] != '/')
            {
                i++;
            }

            if (i == nameStart)
            {
                i++;
                continue;
            }

            string attribute = text[nameStart..i].ToLowerInvariant();
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            string value = string.Empty;
            if (i < text.Length && text[i] == '=')
            {
                i++;
                while (i < text.Length && char.IsWhiteSpace(text[i]))
                {
                    i++;
                }

                if (i < text.Length && text[i] is '"' or '\'')
                {
                    char quote = text[i++];
                    int valueStart = i;
                    while (i < text.Length && text[i] != quote)
                    {
                        i++;
                    }

                    value = text[valueStart..i];
                    i = Math.Min(i + 1, text.Length);
                }
                else
                {
                    int valueStart = i;
                    while (i < text.Length && !char.IsWhiteSpace(text[i]))
                    {
                        i++;
                    }

                    value = text[valueStart..i];
                }
            }

            if (!allowed.Contains(attribute) || !seen.Add(attribute))
            {
                continue;
            }

            string decoded = WebUtility.HtmlDecode(value);
            if (attribute is "href" or "src" && !IsSafeUrl(decoded))
            {
                continue;
            }

            output.Append(' ').Append(attribute).Append("=\"").Append(WebUtility.HtmlEncode(decoded)).Append('"');
        }
    }

    // Boşluk ve denetim karakterleri atılarak bakılır ("java\tscript:" hilesi). "{{" ile başlayan adres doldurulduktan sonra yeniden temizlenir.
    private static bool IsSafeUrl(string url)
    {
        string compact = new([.. url.Where(ch => !char.IsControl(ch) && !char.IsWhiteSpace(ch))]);
        return compact.StartsWith("{{", StringComparison.Ordinal)
            || SafeSchemes.Any(scheme => compact.StartsWith(scheme, StringComparison.OrdinalIgnoreCase));
    }
}
