using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;

namespace Modulix.Modules.Crm.Activities;

/// <summary>Takvim sağlayıcısı çağrısının tipli sonucu; yanıt gövdesi çağırana hiç taşınmaz.</summary>
internal enum CalendarCallResult
{
    Ok,

    /// <summary>Aynı kimlikte olay zaten var (409).</summary>
    Conflict,

    /// <summary>Olay yok ya da silinmiş (404/410).</summary>
    Gone,

    /// <summary>Hız ya da kota sınırı: bağlantı bu turda bırakılır.</summary>
    RateLimited,

    /// <summary>Sunucu hatası, ağ hatası, zaman aşımı ya da geçersiz erişim belirteci: bağlantı bu turda bırakılır.</summary>
    Unavailable,

    /// <summary>Yenileme belirteci artık geçerli değil.</summary>
    InvalidGrant,

    /// <summary>Hız sınırı dışındaki 403 (ör. yetersiz izin): ret bağlantıya aittir, bağlantı bu turda bırakılır.</summary>
    Forbidden,

    /// <summary>İstek reddedildi (diğer 4xx).</summary>
    Failed,
}

/// <summary>Yetkilendirme kodunun karşılığı; hiçbir yanıta ya da loga yazılmaz.</summary>
internal sealed record CalendarAuthorization(string? RefreshToken, string? Scope, bool CalendarScopeGranted, string? Email);

/// <summary>
/// Yenileme sonucu: erişim belirteci yalnız <see cref="CalendarCallResult.Ok"/> durumunda doludur. <see cref="NewRefreshToken"/> doluysa
/// (belirteci döndüren sağlayıcı) saklanan belirtecin yerine yazılmalıdır.
/// </summary>
internal sealed record CalendarRefresh(CalendarCallResult Result, string? AccessToken, string? NewRefreshToken = null);

/// <summary>
/// Sağlayıcıya gidecek olay: <see cref="Key"/> tenant, kullanıcı ve aktiviteden türetilen değişmez anahtar, <see cref="Body"/> yama gövdesi,
/// <see cref="InsertBody"/> ekleme gövdesi, <see cref="Hash"/> yama gövdesinin özeti.
/// </summary>
internal sealed record CalendarEventPayload(Guid ActivityId, string Key, string Body, string InsertBody, string Hash);

/// <summary>Ekleme sonucu; <see cref="OutOfBudget"/> doluysa çağrı sınırı bittiği için olay yazılamamıştır.</summary>
internal sealed record CalendarInsert(CalendarCallResult Result, string? ExternalEventId = null, bool OutOfBudget = false)
{
    public static CalendarInsert NoBudget { get; } = new(CalendarCallResult.Failed, OutOfBudget: true);
}

/// <summary>Harici takvim sağlayıcısı (bağlanma ve CRM'den takvime tek yönlü yazma). Kimlik bilgisi sağlayıcının kendi yapılandırmasındandır.</summary>
internal interface ICalendarProvider
{
    /// <summary>Bağlantıda ve OAuth durumunda saklanan anahtar.</summary>
    string Key { get; }

    bool IsConfigured { get; }

    /// <summary>Doluysa, yazılacak olay olmasa da yenileme belirteci bu süreden eskiyse yenilenir (boşta kalınca geçersizleşmesin).</summary>
    TimeSpan? IdleRefreshAfter { get; }

    string AuthorizationUrl(string redirectUri, string state, string codeChallenge);

    /// <summary>Yetkilendirme kodunu belirtece çevirir; sağlayıcı reddederse ya da ulaşılamazsa <c>null</c>.</summary>
    Task<CalendarAuthorization?> ExchangeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken);

    Task<CalendarRefresh> RefreshAsync(string refreshToken, CancellationToken cancellationToken);

    CalendarEventPayload BuildEvent(CalendarActivityEvent item, string key);

    /// <summary>Olayı ekler; her sağlayıcı çağrısından önce <paramref name="tryTake"/> ile çağrı hakkı alınır.</summary>
    Task<CalendarInsert> InsertEventAsync(string accessToken, CalendarEventPayload payload, Func<bool> tryTake, CancellationToken cancellationToken);

    Task<CalendarCallResult> PatchEventAsync(string accessToken, string eventId, string body, CancellationToken cancellationToken);

    Task<CalendarCallResult> DeleteEventAsync(string accessToken, string eventId, CancellationToken cancellationToken);
}

/// <summary>Sağlayıcıların ortak yardımcıları.</summary>
internal static class CalendarProviderSupport
{
    public static (string ClientId, string ClientSecret)? CredentialsFrom(IConfiguration configuration, string idKey, string secretKey) =>
        configuration[idKey] is { } id && !string.IsNullOrWhiteSpace(id)
        && configuration[secretKey] is { } secret && !string.IsNullOrWhiteSpace(secret)
            ? (id, secret)
            : null;

    public static string Sha256(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>
    /// Kimlik belirtecindeki ilk dolu metin alanı. Belirteç doğrudan sağlayıcının belirteç ucundan TLS ile alındığı için imza ayrıca
    /// doğrulanmaz (OpenID Connect Core 3.1.3.7); değer yalnız gösterim içindir.
    /// </summary>
    public static string? IdTokenClaim(string? idToken, params string[] names)
    {
        string[] parts = idToken?.Split('.') ?? [];
        if (parts.Length != 3)
        {
            return null;
        }

        try
        {
            using JsonDocument payload = JsonDocument.Parse(WebEncoders.Base64UrlDecode(parts[1]));
            if (payload.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (string name in names)
            {
                if (payload.RootElement.TryGetProperty(name, out JsonElement claim) && claim.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(claim.GetString()))
                {
                    return claim.GetString();
                }
            }

            return null;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    public static bool IsTransport(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or JsonException or NotSupportedException
        || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}
