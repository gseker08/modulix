using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;

namespace Modulix.Modules.Crm.Activities;

/// <summary>Google belirteç yanıtı; hiçbir kayda, yanıta ya da loga yazılmaz.</summary>
internal sealed record GoogleTokenResponse(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("scope")] string? Scope,
    [property: JsonPropertyName("id_token")] string? IdToken);

/// <summary>Google çağrısının tipli sonucu; yanıt gövdesi çağırana hiç taşınmaz.</summary>
internal enum GoogleCallResult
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

/// <summary>
/// Google OAuth ve Takvim uçları (sabit adresler). Belirteç, kod ve sır yalnız form gövdesinde ve <c>Authorization</c> başlığında gider; adres
/// satırına ya da loga yazılmaz. Testte
/// <see cref="ClientName"/> adlı istemcinin ileticisi sahtesiyle değiştirilir.
/// </summary>
internal sealed class GoogleCalendarOAuthClient(IHttpClientFactory clients)
{
    public const string ClientName = "crm.google-calendar";
    public const string CalendarScope = "https://www.googleapis.com/auth/calendar.events";

    private const string AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string EventsUrl = "https://www.googleapis.com/calendar/v3/calendars/primary/events";

    public static string AuthorizationUrl(string clientId, string redirectUri, string state, string codeChallenge) =>
        QueryHelpers.AddQueryString(AuthorizeUrl, new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = $"{CalendarScope} openid email",
            ["access_type"] = "offline",
            ["prompt"] = "consent",
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
        });

    /// <summary>Yetkilendirme kodunu belirtece çevirir; Google reddederse ya da ulaşılamazsa <c>null</c>.</summary>
    public async Task<GoogleTokenResponse?> ExchangeAsync(
        string clientId, string clientSecret, string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["code"] = code,
            ["code_verifier"] = codeVerifier,
            ["redirect_uri"] = redirectUri,
        });
        try
        {
            using HttpClient client = clients.CreateClient(ClientName);
            using HttpResponseMessage response = await client.PostAsync(TokenUrl, content, cancellationToken);
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<GoogleTokenResponse>(cancellationToken) : null;
        }
        catch (Exception exception) when (IsTransport(exception, cancellationToken))
        {
            return null;
        }
    }

    /// <summary>Yenileme belirteciyle kısa ömürlü erişim belirteci alır; belirteç yalnız <see cref="GoogleCallResult.Ok"/> durumunda doludur.</summary>
    public async Task<(GoogleCallResult Result, string? AccessToken)> RefreshAsync(
        string clientId, string clientSecret, string refreshToken, CancellationToken cancellationToken)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = clientId,
            ["client_secret"] = clientSecret,
            ["refresh_token"] = refreshToken,
        });
        try
        {
            using HttpClient client = clients.CreateClient(ClientName);
            using HttpResponseMessage response = await client.PostAsync(TokenUrl, content, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                GoogleTokenResponse? tokens = await response.Content.ReadFromJsonAsync<GoogleTokenResponse>(cancellationToken);
                return string.IsNullOrEmpty(tokens?.AccessToken) ? (GoogleCallResult.Failed, null) : (GoogleCallResult.Ok, tokens.AccessToken);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return (GoogleCallResult.RateLimited, null);
            }

            bool invalidGrant = response.StatusCode == HttpStatusCode.BadRequest
                && (await response.Content.ReadAsStringAsync(cancellationToken)).Contains("\"invalid_grant\"", StringComparison.Ordinal);
            return (invalidGrant ? GoogleCallResult.InvalidGrant : GoogleCallResult.Failed, null);
        }
        catch (Exception exception) when (IsTransport(exception, cancellationToken))
        {
            return (GoogleCallResult.Unavailable, null);
        }
    }

    public Task<GoogleCallResult> InsertEventAsync(string accessToken, string body, CancellationToken cancellationToken) =>
        SendEventAsync(HttpMethod.Post, $"{EventsUrl}?sendUpdates=none", accessToken, body, cancellationToken);

    public Task<GoogleCallResult> PatchEventAsync(string accessToken, string eventId, string body, CancellationToken cancellationToken) =>
        SendEventAsync(HttpMethod.Patch, $"{EventsUrl}/{Uri.EscapeDataString(eventId)}?sendUpdates=none", accessToken, body, cancellationToken);

    public Task<GoogleCallResult> DeleteEventAsync(string accessToken, string eventId, CancellationToken cancellationToken) =>
        SendEventAsync(HttpMethod.Delete, $"{EventsUrl}/{Uri.EscapeDataString(eventId)}?sendUpdates=none", accessToken, null, cancellationToken);

    private async Task<GoogleCallResult> SendEventAsync(
        HttpMethod method, string url, string accessToken, string? body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }

        try
        {
            using HttpClient client = clients.CreateClient(ClientName);
            using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                return GoogleCallResult.Ok;
            }

            int status = (int)response.StatusCode;
            return response.StatusCode switch
            {
                HttpStatusCode.Conflict => GoogleCallResult.Conflict,
                HttpStatusCode.NotFound or HttpStatusCode.Gone when method != HttpMethod.Post => GoogleCallResult.Gone,
                HttpStatusCode.TooManyRequests => GoogleCallResult.RateLimited,
                HttpStatusCode.Unauthorized => GoogleCallResult.Unavailable,
                HttpStatusCode.Forbidden => IsRateLimit(await response.Content.ReadAsStringAsync(cancellationToken))
                    ? GoogleCallResult.RateLimited
                    : GoogleCallResult.Forbidden,
                _ => status >= 500 ? GoogleCallResult.Unavailable : GoogleCallResult.Failed,
            };
        }
        catch (Exception exception) when (IsTransport(exception, cancellationToken))
        {
            return GoogleCallResult.Unavailable;
        }
    }

    // "rateLimitExceeded", "userRateLimitExceeded" ve "quotaExceeded" nedenleri.
    private static bool IsRateLimit(string body) =>
        body.Contains("ateLimitExceeded", StringComparison.Ordinal) || body.Contains("quotaExceeded", StringComparison.Ordinal);

    /// <summary>
    /// Kimlik belirtecindeki e-posta adresi. Belirteç doğrudan Google'ın belirteç ucundan TLS ile alındığı için imza ayrıca doğrulanmaz
    /// (OpenID Connect Core 3.1.3.7).
    /// </summary>
    public static string? EmailOf(string? idToken)
    {
        string[] parts = idToken?.Split('.') ?? [];
        if (parts.Length != 3)
        {
            return null;
        }

        try
        {
            using JsonDocument payload = JsonDocument.Parse(WebEncoders.Base64UrlDecode(parts[1]));
            return payload.RootElement.ValueKind == JsonValueKind.Object
                && payload.RootElement.TryGetProperty("email", out JsonElement email) && email.ValueKind == JsonValueKind.String
                    ? email.GetString()
                    : null;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    private static bool IsTransport(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or JsonException or NotSupportedException
        || (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}
