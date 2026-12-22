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
    /// <c>{{anahtar}}</c> işaretlerini tek geçişte doldurur; değerin içindeki işaret yeniden doldurulmaz. <paramref name="html"/> ise değer kodlanır.
    /// </summary>
    public static string Fill(string text, Func<string, string?> resolve, bool html) =>
        TemplateRules.PlaceholderPattern().Replace(text, match =>
        {
            string value = resolve(match.Groups[1].Value) ?? string.Empty;
            return html ? WebUtility.HtmlEncode(value) : value;
        });
}

/// <summary>Örnek ya da üretilmiş belge dosyası.</summary>
public sealed record DocumentFile(byte[] Content, string FileName);
