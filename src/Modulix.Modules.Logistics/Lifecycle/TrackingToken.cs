using System.Security.Cryptography;
using System.Text;

namespace Modulix.Modules.Logistics.Lifecycle;

/// <summary>Takip belirteci üretimi, özeti ve biçim denetimi.</summary>
public static class TrackingToken
{
    private const int ByteLength = 32;

    /// <summary>32 baytın base64url (dolgusuz) gösterimi.</summary>
    public const int TokenLength = 43;

    public static string Create()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(ByteLength);
        return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>SHA-256 özeti, küçük harf hex (64 karakter).</summary>
    public static string Hash(string token)
    {
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    /// <summary>Veritabanına gitmeden önce biçim ve uzunluk denetimi.</summary>
    public static bool LooksValid(string? token)
    {
        if (token is null || token.Length != TokenLength)
        {
            return false;
        }

        foreach (char c in token)
        {
            bool ok = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_';
            if (!ok)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>Takip bağlantısının açık kalma kuralı.</summary>
public static class TrackingWindow
{
    /// <summary>Sevkiyat kapandıktan sonra bağlantının açık kaldığı gün sayısı.</summary>
    public const int OpenDaysAfterClose = 30;

    public static bool IsOpen(DateTimeOffset? closedAt, DateTimeOffset now)
    {
        return closedAt is null || now <= closedAt.Value.AddDays(OpenDaysAfterClose);
    }
}
