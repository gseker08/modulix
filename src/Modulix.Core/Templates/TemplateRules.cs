using System.Globalization;
using System.Text.RegularExpressions;

namespace Modulix.Core.Templates;

/// <summary>E-posta şablonu kuralları (ADR-0066): diller, alan anahtarı sözdizimi, dil seçimi, ad normalleştirme.</summary>
public static partial class TemplateRules
{
    /// <summary>Desteklenen şablon dilleri (ADR-0034).</summary>
    public static readonly IReadOnlyList<string> Languages = ["tr", "en", "az"];

    public const string FallbackLanguage = "tr";

    public const int BodyMaxLength = 100_000;

    public const int MaxTemplatesPerTenant = 500;

    /// <summary>Deneme e-postası: kullanıcı başına saatte en çok bu kadar.</summary>
    public const int TestEmailPerHour = 5;

    public const string TestSubjectPrefix = "[Deneme] ";

    public const string SenderName = "gonderen.ad";
    public const string SenderEmail = "gonderen.eposta";
    public const string SenderSignature = "gonderen.imza";
    public const string FieldPrefix = "alan.";

    public static IReadOnlyList<string> SenderFields { get; } = [SenderName, SenderEmail, SenderSignature];

    /// <summary>Kapsam içinde benzersizlik için normalize ad: kırpılmış, boşlukları teke indirilmiş, büyük/küçük harfe duyarsız (Türkçe noktalı/noktasız I tek harf sayılır).</summary>
    public static string NameKey(string name) =>
        MultiSpace().Replace(name.Trim(), " ").ToUpper(CultureInfo.InvariantCulture).Replace('İ', 'I').Replace('ı', 'I');

    /// <summary>Kapsamın benzersizlik anahtarı: "o" (kuruluş), "t:{ekip}" ya da "p:{sahip}".</summary>
    public static string ScopeKey(TemplateScope scope, Guid? teamId, Guid ownerUserId) => scope switch
    {
        TemplateScope.Team => $"t:{teamId:N}",
        TemplateScope.Personal => $"p:{ownerUserId:N}",
        _ => "o",
    };

    public static bool IsKnownLanguage(string? language) => language is not null && Languages.Contains(language, StringComparer.Ordinal);

    /// <summary>Metindeki <c>{{anahtar}}</c> alanları, ilk görülme sırasıyla ve tekrarsız.</summary>
    public static IReadOnlyList<string> Placeholders(string? text) =>
        string.IsNullOrEmpty(text)
            ? []
            : [.. PlaceholderPattern().Matches(text).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// Kullanılacak dil: istenen (dolu ise), yoksa firma varsayılanı, yoksa tr, yoksa ilk dolu dil. <paramref name="available"/> dolu dillerdir.
    /// Boşsa null.
    /// </summary>
    public static string? ChooseLanguage(string? requested, string? tenantDefault, IReadOnlyCollection<string> available)
    {
        foreach (string? candidate in new[] { requested, tenantDefault, FallbackLanguage })
        {
            if (candidate is not null && available.Contains(candidate, StringComparer.Ordinal))
            {
                return candidate;
            }
        }

        return Languages.FirstOrDefault(l => available.Contains(l, StringComparer.Ordinal)) ?? available.FirstOrDefault();
    }

    [GeneratedRegex(@"\{\{\s*([A-Za-z0-9_.\-]+)\s*\}\}")]
    internal static partial Regex PlaceholderPattern();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpace();
}
