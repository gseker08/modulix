using System.Net;

namespace Modulix.Core.Templates.Documents;

/// <summary>
/// PDF üreticisinin girdisi (ADR-0066 dilim d4). Alanlar önceden doldurulmuştur: <see cref="BodyHtml"/> temizlenmiş HTML'dir; üst/alt bilgi düz
/// metindir ve olduğu gibi basılır.
/// </summary>
/// <param name="PageNumberFormat">"Sayfa {0} / {1}" biçiminde; null ise sayfa numarası basılmaz.</param>
/// <param name="Watermark">Sayfa zeminine basılan ibare (örnek belge); null ise yoktur.</param>
public sealed record DocumentRenderModel(
    string Title, string BodyHtml, string HeaderText, string FooterText, int MarginMm, byte[]? Logo, string? PageNumberFormat, string? Watermark)
{
    /// <summary>
    /// İşaretleri değerleriyle değiştirir. HTML'de değer kodlanır ve satır sonları <c>&lt;br&gt;</c> olur; düz metinde değer olduğu gibi kalır.
    /// <paramref name="maxLength"/> verilirse sonuç uzunluğu doldurma sırasında sınırlanır (büyük değerin çok kez yinelenmesi belleği şişirmez).
    /// </summary>
    public static string Fill(string text, Func<string, string?> resolve, bool html, int? maxLength = null)
    {
        long growth = 0;
        void EnsureFits(long length)
        {
            if (length > maxLength)
            {
                throw new TemplateValidationException(TemplateMessages.DocumentTooManyPages(IDocumentRenderer.MaxPages));
            }
        }

        string filled = TemplateRules.PlaceholderPattern().Replace(text, match =>
        {
            string value = resolve(match.Groups[1].Value) ?? string.Empty;
            if (html)
            {
                // Satır sonu kodlamadan önce birleştirilir: kodlayıcı "\n"i olduğu gibi bırakır ya da sayısal varlığa çevirir.
                value = string.Join("<br>", value.ReplaceLineEndings("\n").Split('\n').Select(WebUtility.HtmlEncode));
            }

            EnsureFits(match.Index + growth + value.Length);
            growth += value.Length - match.Length;
            return value;
        });

        EnsureFits(filled.Length);
        return filled;
    }
}

/// <summary>Örnek ya da üretilmiş belge dosyası.</summary>
public sealed record DocumentFile(byte[] Content, string FileName);
