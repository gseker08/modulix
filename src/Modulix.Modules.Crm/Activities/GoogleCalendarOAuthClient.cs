using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;

namespace Modulix.Modules.Crm.Activities;

/// <summary>Google belirteç yanıtı; hiçbir kayda, yanıta ya da loga yazılmaz.</summary>
internal sealed record GoogleTokenResponse(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("scope")] string? Scope,
    [property: JsonPropertyName("id_token")] string? IdToken);

/// <summary>
/// Google OAuth ve Takvim uçları (sabit adresler). Belirteç, kod ve sır yalnız form gövdesinde ve <c>Authorization</c> başlığında gider; adres
/// satırına ya da loga yazılmaz. Testte
/// <see cref="ClientName"/> adlı istemcinin ileticisi sahtesiyle değiştirilir.
/// </summary>
internal sealed class GoogleCalendarOAuthClient(IHttpClientFactory clients, IConfiguration configuration) : ICalendarProvider
{
    public const string ProviderKey = "google";
    public const string ClientIdKey = "CalendarSync:Google:ClientId";
    public const string ClientSecretKey = "CalendarSync:Google:ClientSecret";
    public const string ClientName = "crm.google-calendar";
    public const string CalendarScope = "https://www.googleapis.com/auth/calendar.events";

    private const string AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string EventsUrl = "https://www.googleapis.com/calendar/v3/calendars/primary/events";

    public string Key => ProviderKey;

    public bool IsConfigured => Credentials() is not null;

    public TimeSpan? IdleRefreshAfter => null;

    public string AuthorizationUrl(string redirectUri, string state, string codeChallenge) =>
        QueryHelpers.AddQueryString(AuthorizeUrl, new Dictionary<string, string?>
        {
            ["client_id"] = Credentials()!.Value.ClientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = $"{CalendarScope} openid email",
            ["access_type"] = "offline",
            ["prompt"] = "consent",
            ["state"] = state,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = "S256",
        });

    public async Task<CalendarAuthorization?> ExchangeAsync(
        string code, string codeVerifier, string redirectUri, CancellationToken cancellationToken)
    {
        (string clientId, string clientSecret) = Credentials()!.Value;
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
            if (!response.IsSuccessStatusCode
                || await response.Content.ReadFromJsonAsync<GoogleTokenResponse>(cancellationToken) is not { } tokens)
            {
                return null;
            }

            bool scopeGranted = tokens.Scope?.Split(' ').Contains(CalendarScope, StringComparer.Ordinal) == true;
            return new CalendarAuthorization(
                tokens.RefreshToken, tokens.Scope, scopeGranted, CalendarProviderSupport.IdTokenClaim(tokens.IdToken, "email"));
        }
        catch (Exception exception) when (CalendarProviderSupport.IsTransport(exception, cancellationToken))
        {
            return null;
        }
    }

    // Google yenilemede belirteci döndürmez: saklanan belirteç değişmez.
    public async Task<CalendarRefresh> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        (string clientId, string clientSecret) = Credentials()!.Value;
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
                return string.IsNullOrEmpty(tokens?.AccessToken)
                    ? new CalendarRefresh(CalendarCallResult.Failed, null)
                    : new CalendarRefresh(CalendarCallResult.Ok, tokens.AccessToken);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new CalendarRefresh(CalendarCallResult.RateLimited, null);
            }

            bool invalidGrant = response.StatusCode == HttpStatusCode.BadRequest
                && (await response.Content.ReadAsStringAsync(cancellationToken)).Contains("\"invalid_grant\"", StringComparison.Ordinal);
            return new CalendarRefresh(invalidGrant ? CalendarCallResult.InvalidGrant : CalendarCallResult.Failed, null);
        }
        catch (Exception exception) when (CalendarProviderSupport.IsTransport(exception, cancellationToken))
        {
            return new CalendarRefresh(CalendarCallResult.Unavailable, null);
        }
    }

    public CalendarEventPayload BuildEvent(CalendarActivityEvent item, string key)
    {
        // Yamada eski alanlar kalmasın diye boş olanlar da açıkça null gönderilir (tüm gün ile zamanlı arasında geçiş).
        var body = new JsonObject
        {
            ["status"] = "confirmed",
            ["summary"] = item.Title,
            ["location"] = item.Location,
            ["start"] = Moment(item.Start, item.Day),
            // Tüm gün olayında bitiş tarihi hariçtir.
            ["end"] = Moment(item.End, item.LastDay?.AddDays(1)),
            ["extendedProperties"] = new JsonObject
            {
                ["private"] = new JsonObject { ["modulixActivityId"] = item.ActivityId.ToString() },
            },
        };
        string json = body.ToJsonString();
        // Olay kimliği anahtarın kendisidir: yinelenen ekleme kopya üretmez (Google base32hex kabul eder).
        body["id"] = key;
        return new CalendarEventPayload(item.ActivityId, key, json, body.ToJsonString(), CalendarProviderSupport.Sha256(json));
    }

    public async Task<CalendarInsert> InsertEventAsync(
        string accessToken, CalendarEventPayload payload, Func<bool> tryTake, CancellationToken cancellationToken)
    {
        if (!tryTake())
        {
            return CalendarInsert.NoBudget;
        }

        CalendarCallResult result = await SendEventAsync(
            HttpMethod.Post, $"{EventsUrl}?sendUpdates=none", accessToken, payload.InsertBody, cancellationToken);
        if (result == CalendarCallResult.Conflict)
        {
            // Aynı kimlikte olay var (ör. yarıda kalan tur ya da silinmiş olay): tam içerikle yamalanır, silinmiş olay canlanır.
            if (!tryTake())
            {
                return CalendarInsert.NoBudget;
            }

            result = await PatchEventAsync(accessToken, payload.Key, payload.Body, cancellationToken);
        }

        return new CalendarInsert(result, payload.Key);
    }

    public Task<CalendarCallResult> PatchEventAsync(string accessToken, string eventId, string body, CancellationToken cancellationToken) =>
        SendEventAsync(HttpMethod.Patch, $"{EventsUrl}/{Uri.EscapeDataString(eventId)}?sendUpdates=none", accessToken, body, cancellationToken);

    public Task<CalendarCallResult> DeleteEventAsync(string accessToken, string eventId, CancellationToken cancellationToken) =>
        SendEventAsync(HttpMethod.Delete, $"{EventsUrl}/{Uri.EscapeDataString(eventId)}?sendUpdates=none", accessToken, null, cancellationToken);

    private async Task<CalendarCallResult> SendEventAsync(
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
                return CalendarCallResult.Ok;
            }

            int status = (int)response.StatusCode;
            return response.StatusCode switch
            {
                HttpStatusCode.Conflict => CalendarCallResult.Conflict,
                HttpStatusCode.NotFound or HttpStatusCode.Gone when method != HttpMethod.Post => CalendarCallResult.Gone,
                HttpStatusCode.TooManyRequests => CalendarCallResult.RateLimited,
                HttpStatusCode.Unauthorized => CalendarCallResult.Unavailable,
                HttpStatusCode.Forbidden => IsRateLimit(await response.Content.ReadAsStringAsync(cancellationToken))
                    ? CalendarCallResult.RateLimited
                    : CalendarCallResult.Forbidden,
                _ => status >= 500 ? CalendarCallResult.Unavailable : CalendarCallResult.Failed,
            };
        }
        catch (Exception exception) when (CalendarProviderSupport.IsTransport(exception, cancellationToken))
        {
            return CalendarCallResult.Unavailable;
        }
    }

    // "rateLimitExceeded", "userRateLimitExceeded" ve "quotaExceeded" nedenleri.
    private static bool IsRateLimit(string body) =>
        body.Contains("ateLimitExceeded", StringComparison.Ordinal) || body.Contains("quotaExceeded", StringComparison.Ordinal);

    private static JsonObject Moment(DateTimeOffset? instant, DateOnly? day) => new()
    {
        ["date"] = day?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        ["dateTime"] = instant?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
    };

    private (string ClientId, string ClientSecret)? Credentials() =>
        CalendarProviderSupport.CredentialsFrom(configuration, ClientIdKey, ClientSecretKey);
}
