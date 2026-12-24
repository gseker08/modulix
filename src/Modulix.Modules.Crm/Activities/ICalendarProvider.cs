using System.Globalization;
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

    /// <summary>Listelenen ayrı takvim yok (404): imlecin süresinin dolmasından (<see cref="Gone"/>) ayrıdır.</summary>
    CalendarMissing,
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
internal sealed record CalendarEventPayload(Guid ActivityId, string Key, string Body, string InsertBody, string Hash)
{
    /// <summary>Eşitlenen alanların sağlayıcıdan bağımsız özeti (<see cref="CalendarActivitySource"/>).</summary>
    public string SyncedHash { get; init; } = string.Empty;
}

/// <summary>Ekleme sonucu; <see cref="OutOfBudget"/> doluysa çağrı sınırı bittiği için olay yazılamamıştır.</summary>
internal sealed record CalendarInsert(
    CalendarCallResult Result, string? ExternalEventId = null, bool OutOfBudget = false, DateTimeOffset? UpdatedAt = null)
{
    public static CalendarInsert NoBudget { get; } = new(CalendarCallResult.Failed, OutOfBudget: true);
}

/// <summary>Yama sonucu; <see cref="UpdatedAt"/> sağlayıcının yanıtındaki değişiklik damgasıdır.</summary>
internal sealed record CalendarWrite(CalendarCallResult Result, DateTimeOffset? UpdatedAt = null);

/// <summary>
/// Değişiklik listesindeki olay: kimlik, damga ve silinme durumu. Oluşturulma, yineleme ve özellik bilgisi yalnız ayrı takvim listesinde doludur.
/// </summary>
internal sealed record CalendarChange(
    string Id, DateTimeOffset? UpdatedAt, bool Cancelled, DateTimeOffset? Created = null, bool Recurring = false, bool Restricted = false);

/// <summary>Takvim oluşturma sonucu.</summary>
internal sealed record CalendarCreation(CalendarCallResult Result, string? CalendarId = null);

/// <summary>Değişiklik listesinin bir sayfası; <see cref="CalendarCallResult.Gone"/> imlecin süresinin dolduğunu gösterir.</summary>
internal sealed record CalendarChangePage(CalendarCallResult Result, IReadOnlyList<CalendarChange> Changes, string? NextPage = null);

/// <summary>
/// Takvimden okunan olay: zamanlıda <see cref="Start"/>/<see cref="End"/>, tüm günde <see cref="Day"/>/<see cref="EndDay"/> (bitiş hariç).
/// </summary>
internal sealed record CalendarExternalEvent(
    DateTimeOffset? UpdatedAt, bool Cancelled, bool Recurring, string? Title, string? Location, DateTimeOffset? Start, DateTimeOffset? End,
    DateOnly? Day, DateOnly? EndDay, DateTimeOffset? Created = null, bool Restricted = false);

/// <summary>Tek olay okuma sonucu; yanıt çözülemezse <see cref="Event"/> null.</summary>
internal sealed record CalendarRead(CalendarCallResult Result, CalendarExternalEvent? Event = null);

/// <summary>Abonelik isteği; <see cref="Secret"/> sağlayıcının her bildirimde geri göndereceği değerdir, loglanmaz.</summary>
internal sealed record CalendarWatchRequest(string? CalendarId, string ChannelId, string Address, string Secret, DateTimeOffset ExpiresAt);

internal sealed record CalendarWatch(CalendarCallResult Result, string? ResourceId = null, DateTimeOffset? ExpiresAt = null);

/// <summary>Harici takvim sağlayıcısı (bağlanma, CRM'den takvime yazma ve yazılan olayların değişikliğini okuma). Kimlik bilgisi sağlayıcının kendi yapılandırmasındandır.</summary>
internal interface ICalendarProvider
{
    /// <summary>Bağlantıda ve OAuth durumunda saklanan anahtar.</summary>
    string Key { get; }

    bool IsConfigured { get; }

    /// <summary>Doluysa, yazılacak olay olmasa da yenileme belirteci bu süreden eskiyse yenilenir (boşta kalınca geçersizleşmesin).</summary>
    TimeSpan? IdleRefreshAfter { get; }

    /// <summary>Değişiklik listesi değişiklik damgasına göre artan sıralı mı (yarıda kalan okumada imleç ilerleyebilir).</summary>
    bool ChangesOrderedByUpdate { get; }

    /// <summary>Ayrı takvim açmak için gereken ek izin kapsamı; gerekmiyorsa null.</summary>
    string? ExtraCalendarScope { get; }

    /// <summary><paramref name="createsCalendar"/> doluysa ek kapsam da istenir.</summary>
    string AuthorizationUrl(string redirectUri, string state, string codeChallenge, bool createsCalendar = false);

    /// <summary>Hesapta "Modulix" adlı yeni bir takvim açar (adla arayıp sahiplenmez).</summary>
    Task<CalendarCreation> CreateCalendarAsync(string accessToken, CancellationToken cancellationToken);

    /// <summary>Yetkilendirme kodunu belirtece çevirir; sağlayıcı reddederse ya da ulaşılamazsa <c>null</c>.</summary>
    Task<CalendarAuthorization?> ExchangeAsync(string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken);

    Task<CalendarRefresh> RefreshAsync(string refreshToken, CancellationToken cancellationToken);

    CalendarEventPayload BuildEvent(CalendarActivityEvent item, string key);

    /// <summary>Olayı ekler; her sağlayıcı çağrısından önce <paramref name="tryTake"/> ile çağrı hakkı alınır.</summary>
    Task<CalendarInsert> InsertEventAsync(string accessToken, CalendarEventPayload payload, Func<bool> tryTake, CancellationToken cancellationToken);

    /// <summary><paramref name="calendarId"/> null ise birincil takvim (okuma, yazma ve silmede).</summary>
    Task<CalendarWrite> PatchEventAsync(
        string accessToken, string eventId, string body, CancellationToken cancellationToken, string? calendarId = null);

    Task<CalendarCallResult> DeleteEventAsync(
        string accessToken, string eventId, CancellationToken cancellationToken, string? calendarId = null);

    /// <summary><paramref name="since"/> anından sonra değişen olaylar; <paramref name="page"/> önceki sayfanın <c>NextPage</c> değeridir.</summary>
    Task<CalendarChangePage> ListChangesAsync(
        string accessToken, DateTimeOffset since, string? page, CancellationToken cancellationToken, string? calendarId = null);

    Task<CalendarRead> GetEventAsync(string accessToken, string eventId, CancellationToken cancellationToken, string? calendarId = null);

    /// <summary>Anlık bildirim aboneliği süresi uzatılarak yenilenir mi; hayırsa yenisi kurulup eskisi durdurulur.</summary>
    bool RenewsWatchInPlace { get; }

    /// <summary>Takvim için anlık bildirim aboneliği kurar.</summary>
    Task<CalendarWatch> WatchAsync(string accessToken, CalendarWatchRequest request, CancellationToken cancellationToken);

    /// <summary>Aboneliğin süresini uzatır (<see cref="RenewsWatchInPlace"/>); abonelik yoksa sonuç <see cref="CalendarCallResult.Gone"/>.</summary>
    Task<CalendarWatch> RenewWatchAsync(
        string accessToken, string resourceId, DateTimeOffset expiresAt, CancellationToken cancellationToken);

    Task<CalendarCallResult> StopWatchAsync(string accessToken, string channelId, string resourceId, CancellationToken cancellationToken);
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

    public static JsonElement? ParseRoot(string? json)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Object ? document.RootElement.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? Text(JsonElement? node, string name) =>
        node is { ValueKind: JsonValueKind.Object } element && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    public static JsonElement? Child(JsonElement? node, string name) =>
        node is { ValueKind: JsonValueKind.Object } element && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Object
            ? value
            : null;

    /// <summary>Saat dilimi belirtmeyen değer UTC sayılır.</summary>
    public static DateTimeOffset? Instant(string? value) =>
        DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed)
            ? parsed.ToUniversalTime()
            : null;

    public static bool IsTransport(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or JsonException or NotSupportedException
        || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}
