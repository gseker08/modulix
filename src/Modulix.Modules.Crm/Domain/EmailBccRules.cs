using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Modulix.Modules.Crm.Domain;

/// <summary>Authentication-Results başlığının BCC kuralları açısından yorumu.</summary>
public enum EmailBccAuthVerdict
{
    /// <summary>Başlık yok ya da kesin sonuç içermiyor.</summary>
    Unverified = 0,

    Passed = 1,

    /// <summary>Açık başarısızlık: DMARC fail ya da (DKIM fail ve SPF fail).</summary>
    Failed = 2,
}

/// <summary>
/// E-posta eşitleme (BCC) adresinin jeton kuralları ve gelen başlıkların yorumu. Saf fonksiyonlardır (veritabanı yok), birim testle denetlenir.
/// Jeton 32 rastgele bayttır, küçük harfli base32 (a-z, 2-7; 52 karakter) yazılır; yalnız SHA-256 özeti saklanır.
/// </summary>
public static partial class EmailBccRules
{
    public const int TokenBytes = 32;

    /// <summary>32 baytın dolgusuz base32 uzunluğu (ceil(256 / 5)).</summary>
    public const int TokenLength = 52;

    public const int HintLength = 4;

    /// <summary>Kullanıcı başına saatlik kabul sınırı (sel koruması).</summary>
    public const int MaxPerHour = 30;

    /// <summary>İletide işlenen en çok dış alıcı adresi.</summary>
    public const int MaxRecipients = 50;

    private const string Alphabet = "abcdefghijklmnopqrstuvwxyz234567";

    public static string NewToken() => Encode(RandomNumberGenerator.GetBytes(TokenBytes));

    public static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    /// <summary>Kullanıcıya gösterilen ayırt edici son karakterler.</summary>
    public static string Hint(string token) => token.Length <= HintLength ? token : token[^HintLength..];

    /// <summary>Üretilebilecek bir jeton biçimi mi? Biçimi bozuk değer veritabanına hiç gitmez.</summary>
    public static bool LooksValid(string? token) =>
        token is { Length: TokenLength } && token.All(c => c is (>= 'a' and <= 'z') or (>= '2' and <= '7'));

    /// <summary>
    /// Güvenilmeyen alıcı ipuçlarından (<c>a+jeton@alanadı</c>, <c>Ad &lt;a+jeton@alanadı&gt;</c>, virgülle çok adres) ilk geçerli jetonu çıkarır;
    /// yoksa null. <paramref name="mailboxDomain"/> verilirse adresin alan adı ona eşit olmalıdır.
    /// </summary>
    public static string? ExtractToken(IEnumerable<string>? hints, string? mailboxDomain = null)
    {
        if (hints is null)
        {
            return null;
        }

        string? domain = string.IsNullOrWhiteSpace(mailboxDomain) ? null : mailboxDomain.Trim().ToLowerInvariant();
        foreach (string hint in hints)
        {
            foreach (string address in Addresses(hint))
            {
                int at = address.IndexOf('@');
                if (at <= 0 || at != address.LastIndexOf('@') || (domain is not null && address[(at + 1)..] != domain))
                {
                    continue;
                }

                string local = address[..at];
                int plus = local.LastIndexOf('+');
                if (plus > 0 && LooksValid(local[(plus + 1)..]))
                {
                    return local[(plus + 1)..];
                }
            }
        }

        return null;
    }

    /// <summary>Başlık değerini (tek adres, "Ad &lt;adres&gt;" ya da liste) çıplak küçük harfli adreslere ayırır.</summary>
    public static IEnumerable<string> Addresses(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > 2000)
        {
            yield break;
        }

        foreach (string part in value.Split(',', ';'))
        {
            string text = part.Trim();
            int open = text.LastIndexOf('<');
            int close = text.LastIndexOf('>');
            if (open >= 0 && close > open)
            {
                text = text[(open + 1)..close];
            }

            text = text.Trim().ToLowerInvariant();
            if (text.Length > 0 && !text.Any(char.IsWhiteSpace))
            {
                yield return text;
            }
        }
    }

    /// <summary>Eklentiyi (+jeton) atar: <c>onek+jeton@d</c> için <c>onek@d</c>.</summary>
    public static string StripPlus(string address)
    {
        int at = address.IndexOf('@');
        if (at <= 0)
        {
            return address;
        }

        int plus = address.IndexOf('+');
        return plus > 0 && plus < at ? address[..plus] + address[at..] : address;
    }

    /// <summary>
    /// Kutunun MTA'sının Authentication-Results başlığını yorumlar (okuyucu SPF/DKIM doğrulamaz). Açık DMARC fail ya da DKIM ve SPF'nin ikisinin
    /// de fail olması reddedilir; en az bir pass (ve açık fail yok) geçer; başlık yoksa ya da kesin sonuç yoksa doğrulanmamıştır.
    /// </summary>
    public static EmailBccAuthVerdict Evaluate(string? authenticationResults)
    {
        if (string.IsNullOrWhiteSpace(authenticationResults))
        {
            return EmailBccAuthVerdict.Unverified;
        }

        var results = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (Match match in AuthMethod().Matches(authenticationResults.ToLowerInvariant()))
        {
            string method = match.Groups[1].Value;
            if (!results.TryGetValue(method, out HashSet<string>? set))
            {
                set = [];
                results[method] = set;
            }

            set.Add(match.Groups[2].Value);
        }

        bool Is(string method, string value) => results.TryGetValue(method, out HashSet<string>? set) && set.Contains(value);
        bool Failed(string method) => Is(method, "fail") && !Is(method, "pass");

        if (Failed("dmarc") || (Failed("dkim") && Failed("spf")))
        {
            return EmailBccAuthVerdict.Failed;
        }

        return Is("dmarc", "pass") || Is("dkim", "pass") || Is("spf", "pass") ? EmailBccAuthVerdict.Passed : EmailBccAuthVerdict.Unverified;
    }

    private static string Encode(byte[] bytes)
    {
        var builder = new StringBuilder((bytes.Length * 8 + 4) / 5);
        int buffer = 0;
        int bits = 0;
        foreach (byte value in bytes)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                builder.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            builder.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"\b(dmarc|dkim|spf)\s*=\s*([a-z]+)")]
    private static partial Regex AuthMethod();
}
