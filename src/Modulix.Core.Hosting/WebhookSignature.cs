using System.Security.Cryptography;
using System.Text;

namespace Modulix.Core.Hosting;

/// <summary>
/// Sağlayıcı webhook imzası (HMAC-SHA256): <c>v1=hex(HMAC(secret, "{zaman}.{gövde}"))</c>. Zaman damgası tekrar saldırısını sınırlar (tolerans içinde olmalı);
/// karşılaştırma sabit sürelidir. Gizli anahtar yapılandırmadan gelir, koda yazılmaz. Oturumsuz webhook uçları (imza sağlayıcısı, ileti teslim olayları) ortak kullanır.
/// </summary>
public static class WebhookSignature
{
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    public static string Compute(string secret, string timestamp, byte[] body)
    {
        var key = Encoding.UTF8.GetBytes(secret);
        var prefix = Encoding.UTF8.GetBytes(timestamp + ".");
        var data = new byte[prefix.Length + body.Length];
        prefix.CopyTo(data, 0);
        body.CopyTo(data, prefix.Length);
        return "v1=" + Convert.ToHexString(HMACSHA256.HashData(key, data)).ToLowerInvariant();
    }

    /// <summary>İmza geçerli ve zaman damgası toleransta mı? Başarısızlık nedeni yanıta yansıtılmaz (yalnızca günlük için döner).</summary>
    public static (bool Valid, string? Failure) Verify(string secret, string? timestamp, string? signature, byte[] body, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(secret))
        {
            return (false, "Gizli anahtar yapılandırılmamış.");
        }

        if (string.IsNullOrWhiteSpace(timestamp) || string.IsNullOrWhiteSpace(signature))
        {
            return (false, "İmza ya da zaman damgası başlığı yok.");
        }

        if (!long.TryParse(timestamp, out var seconds))
        {
            return (false, "Zaman damgası geçersiz.");
        }

        var sent = DateTimeOffset.FromUnixTimeSeconds(seconds);
        if ((now - sent).Duration() > Tolerance)
        {
            return (false, "Zaman damgası tolerans dışında (tekrar saldırısı ya da saat sapması).");
        }

        var expected = Encoding.ASCII.GetBytes(Compute(secret, timestamp, body));
        var given = Encoding.ASCII.GetBytes(signature.Trim());
        return CryptographicOperations.FixedTimeEquals(expected, given) ? (true, null) : (false, "İmza uyuşmuyor.");
    }
}
