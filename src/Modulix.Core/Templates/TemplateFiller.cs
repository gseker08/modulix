using System.Globalization;
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Modulix.Core.Templates;

/// <summary>Doldurulmuş e-posta: konu düz metindir, gövde temizlenmiş HTML'dir.</summary>
public sealed record TemplateFillResult(string Language, string Subject, string BodyHtml);

/// <summary>Gönderenin imzası (ADR-0066 dilim d1b). Sağlayıcı yoksa ya da imza yoksa null; dönen HTML zaten temizlenmiştir.</summary>
public interface ITemplateSignatureProvider
{
    Task<string?> GetSignatureHtmlAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// Kullanıcının elle seçtiği imza: yalnız kendi imzası (kullanıcı imzaları açıksa) ya da kuruluş imzası. Başkasının ya da olmayan imzada null.
    /// </summary>
    Task<string?> GetSelectedSignatureHtmlAsync(Guid userId, Guid signatureId, CancellationToken cancellationToken);

    /// <summary>Gönderensiz (otomasyon) yol için kuruluş imzası; <c>{{gonderen.ad}}</c> verilen ad, e-posta boş. İmza yoksa null.</summary>
    Task<string?> GetOrganizationSignatureHtmlAsync(string senderName, CancellationToken cancellationToken);
}

/// <summary>Varsayılan imzanın yerine geçen seçim; <see cref="Html"/> null ise e-postaya imza eklenmez.</summary>
public sealed record SignatureOverride(string? Html);

/// <summary>Gönderen bilgisi (şablonda <c>{{gonderen.*}}</c>).</summary>
public sealed record TemplateSender(Guid UserId, string DisplayName, string Email);

/// <summary>
/// Şablon doldurma (ADR-0066): <c>{{alan.anahtar}}</c> kayıt değeriyle, <c>{{gonderen.*}}</c> gönderen bilgisiyle değişir. Gövdede değerler
/// <see cref="WebUtility.HtmlEncode(string?)"/> ile kodlanır ve sonuç yeniden temizlenir; konuda değer düz metindir (satır sonu atılır). Boş ya da
/// bulunamayan değer boş metindir. İmza varsa <c>{{gonderen.imza}}</c> yerine, yoksa gövdenin sonuna eklenir. Dış servis çağırmaz; kayıt değerlerini
/// <paramref name="fieldValue"/> sağlar (yetki ve alan görünürlüğü çağıranda uygulanmıştır).
/// </summary>
public sealed partial class TemplateFiller(ITemplateSignatureProvider? signatures = null)
{
    public async Task<TemplateFillResult> FillAsync(
        string language, string subject, string bodyHtml, Func<string, string?> fieldValue, TemplateSender sender, CancellationToken cancellationToken,
        SignatureOverride? selection = null)
    {
        string? signature = selection is not null ? selection.Html
            : signatures is null ? null
            : await signatures.GetSignatureHtmlAsync(sender.UserId, cancellationToken);

        // Konunun tamamı tek satıra indirilir: şablon metnindeki satır sonu da başlığa geçmez.
        string filledSubject = OneLine(TemplateRules.PlaceholderPattern().Replace(subject, match =>
            Resolve(match.Groups[1].Value, fieldValue, sender) ?? string.Empty)).Trim();

        bool hasSignaturePlaceholder = TemplateRules.Placeholders(bodyHtml).Contains(TemplateRules.SenderSignature, StringComparer.Ordinal);
        string filledBody = TemplateRules.PlaceholderPattern().Replace(bodyHtml, match =>
        {
            string key = match.Groups[1].Value;
            return key == TemplateRules.SenderSignature ? signature ?? string.Empty : WebUtility.HtmlEncode(Resolve(key, fieldValue, sender) ?? string.Empty);
        });

        if (!hasSignaturePlaceholder && !string.IsNullOrEmpty(signature))
        {
            filledBody += "<br>" + signature;
        }

        return new TemplateFillResult(language, filledSubject, HtmlSanitizer.Sanitize(filledBody));
    }

    /// <summary>Kayıt değerini metne çevirir: metin olduğu gibi, sayı kültürden bağımsız, mantıksal değer dile göre; nesne ve dizi boş.</summary>
    public static string? Format(JsonNode? node, string language)
    {
        if (node is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue(out string? text))
        {
            return text;
        }

        if (value.TryGetValue(out bool flag))
        {
            return (language, flag) switch
            {
                ("en", true) => "Yes",
                ("en", false) => "No",
                ("az", true) => "Bəli",
                ("az", false) => "Xeyr",
                (_, true) => "Evet",
                _ => "Hayır",
            };
        }

        return value.TryGetValue(out decimal number) ? number.ToString(CultureInfo.InvariantCulture) : node.ToJsonString();
    }

    /// <summary>
    /// ISO tarih metnini e-postada okunur biçime çevirir: tarih alanı gün.ay.yıl, tarih-saat alanı gün.ay.yıl saat:dakika (değerin kendi
    /// ofsetiyle; saat dilimi çevrilmez). Çözülemeyen metin olduğu gibi kalır.
    /// </summary>
    public static string FormatDate(string value, bool withTime = false) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset moment)
            ? moment.ToString(withTime ? "dd.MM.yyyy HH:mm" : "dd.MM.yyyy", CultureInfo.InvariantCulture)
            : value;

    private static string? Resolve(string key, Func<string, string?> fieldValue, TemplateSender sender) => key switch
    {
        TemplateRules.SenderName => sender.DisplayName,
        TemplateRules.SenderEmail => sender.Email,
        TemplateRules.SenderSignature => null,
        _ when key.StartsWith(TemplateRules.FieldPrefix, StringComparison.Ordinal) => fieldValue(key[TemplateRules.FieldPrefix.Length..]),
        _ => null,
    };

    private static string OneLine(string value) => LineBreaks().Replace(value, " ");

    [GeneratedRegex(@"[\p{Cc}\p{Zl}\p{Zp}]+")]
    private static partial Regex LineBreaks();
}
