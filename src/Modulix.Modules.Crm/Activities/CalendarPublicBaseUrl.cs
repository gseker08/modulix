using Microsoft.Extensions.Configuration;

namespace Modulix.Modules.Crm.Activities;

/// <summary>
/// Sağlayıcının anlık bildirim göndereceği dış adres (<c>CalendarSync:PublicBaseUrl</c>): mutlak ve https olmalı; kullanıcı bilgisi, sorgu ve
/// parça taşıyamaz. Boş ya da geçersizse anlık bildirim kapalıdır (yalnız yoklama).
/// </summary>
internal static class CalendarPublicBaseUrl
{
    public const string Key = "CalendarSync:PublicBaseUrl";

    /// <summary>Geçerli adres (sondaki eğik çizgi olmadan) ya da null. <paramref name="invalid"/>: ayar verilmiş ama geçersiz.</summary>
    public static string? Resolve(IConfiguration configuration, out bool invalid)
    {
        invalid = false;
        string? value = configuration[Key]?.Trim();
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps || uri.UserInfo.Length > 0
            || value.Contains('?', StringComparison.Ordinal) || value.Contains('#', StringComparison.Ordinal)
            || value.Contains('@', StringComparison.Ordinal))
        {
            invalid = true;
            return null;
        }

        return uri.AbsoluteUri.TrimEnd('/');
    }
}
