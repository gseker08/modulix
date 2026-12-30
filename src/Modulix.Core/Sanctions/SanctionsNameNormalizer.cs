using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Modulix.Core.Sanctions;

/// <summary>
/// Normalleştirilmiş ad. <see cref="Core"/> tüzel ekler atılmış belirteçler, <see cref="Significant"/> ayrıca genel sözcükler
/// (ticaret, lojistik, shipping...) atılmış ayırt edici belirteçlerdir; ikisi de sıralıdır.
/// </summary>
public sealed record SanctionsName(IReadOnlyList<string> Core, IReadOnlyList<string> Significant);

/// <summary>Ad ve kimlik normalleştirme: Türkçe harf ve aksan katlama, noktalama, tüzel ek ve genel sözcük atma. Latin dışı yazım desteklenmez.</summary>
public static partial class SanctionsNameNormalizer
{
    private static readonly HashSet<string> LegalSuffixes = new(StringComparer.Ordinal)
    {
        "as", "anonim", "sirketi", "sirket", "sti", "ltd", "limited", "llc", "llp", "lp", "inc", "incorporated", "corp", "corporation",
        "co", "company", "gmbh", "ag", "sa", "sarl", "srl", "bv", "nv", "plc", "ooo", "oao", "zao", "pao", "pjsc", "jsc", "joint", "stock",
        "fze", "fzco", "fzc", "fzllc", "dmcc", "kft", "spa", "oy", "ab",
    };

    private static readonly HashSet<string> GenericWords = new(StringComparer.Ordinal)
    {
        "ticaret", "tic", "sanayi", "san", "dis", "ic", "ithalat", "ihracat", "lojistik", "nakliyat", "nakliye", "tasimacilik", "denizcilik",
        "insaat", "holding", "grup", "gida", "turizm", "petrol", "enerji", "hizmet", "hizmetleri", "pazarlama", "uluslararasi", "genel", "ve",
        "trading", "trade", "shipping", "logistics", "transport", "transportation", "international", "general", "group", "marine", "maritime",
        "services", "service", "industry", "industries", "industrial", "import", "export", "foreign", "and", "the", "of", "for",
    };

    /// <summary>Aksanları katlar, küçük harfe çevirir, harf ve rakam dışını boşluğa indirger.</summary>
    public static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        // Baş harfli kısaltmalar birleşir: "A.Ş." -> "AŞ", "L.L.C." -> "LLC".
        string joined = Initialism().Replace(text.Normalize(NormalizationForm.FormC), static m => m.Value.Replace(".", string.Empty));
        StringBuilder builder = new(joined.Length);
        foreach (char c in joined.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark || c is '\'' or '’' or '`')
            {
                continue;
            }

            switch (c)
            {
                case 'ı':
                    builder.Append('i');
                    break;
                case 'ø' or 'Ø':
                    builder.Append('o');
                    break;
                case 'ł' or 'Ł':
                    builder.Append('l');
                    break;
                case 'đ' or 'Đ':
                    builder.Append('d');
                    break;
                case 'ß':
                    builder.Append("ss");
                    break;
                case 'æ' or 'Æ':
                    builder.Append("ae");
                    break;
                case 'œ' or 'Œ':
                    builder.Append("oe");
                    break;
                default:
                    builder.Append(char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ');
                    break;
            }
        }

        return string.Join(' ', builder.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    public static SanctionsName Normalize(string? name)
    {
        List<string> tokens = [.. Fold(name).Split(' ', StringSplitOptions.RemoveEmptyEntries)];

        // Aralıklı yazılan "A. Ş." sondaki iki tek harf olarak kalır.
        if (tokens.Count > 2 && tokens[^2] == "a" && tokens[^1] == "s")
        {
            tokens.RemoveRange(tokens.Count - 2, 2);
        }

        List<string> core = [.. tokens.Where(t => !LegalSuffixes.Contains(t)).Order(StringComparer.Ordinal)];
        List<string> significant = [.. core.Where(t => !GenericWords.Contains(t))];
        return new SanctionsName(core, significant);
    }

    /// <summary>Vergi no / kimlik no: yalnız harf ve rakam, büyük harf. 8 karakterden kısaysa eşleşmede kullanılmaz (<c>null</c>).</summary>
    public static string? NormalizeIdentifier(string? value)
    {
        string result = Fold(value).Replace(" ", string.Empty).ToUpperInvariant();
        return result.Length >= 8 ? result : null;
    }

    /// <summary>IMO numarası: "IMO" öneki atılmış 7 hane; aksi hâlde <c>null</c>.</summary>
    public static string? NormalizeImo(string? value)
    {
        string result = Fold(value).Replace(" ", string.Empty);
        if (result.StartsWith("imo", StringComparison.Ordinal))
        {
            result = result[3..];
        }

        return result.Length == 7 && result.All(char.IsAsciiDigit) ? result : null;
    }

    [GeneratedRegex(@"\b(?:\p{L}\.)+\p{L}\b\.?")]
    private static partial Regex Initialism();
}
