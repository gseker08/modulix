using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Modulix.Modules.Crm.Domain;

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

    public const string AppCalendarScope = "https://www.googleapis.com/auth/calendar.app.created";

    private const string CalendarsUrl = "https://www.googleapis.com/calendar/v3/calendars";
    private const string StopWatchUrl = "https://www.googleapis.com/calendar/v3/channels/stop";
    private const string AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string EventsUrl = "https://www.googleapis.com/calendar/v3/calendars/primary/events";

    public string Key => ProviderKey;

    public bool IsConfigured => Credentials() is not null;

    public TimeSpan? IdleRefreshAfter => null;

    public bool ChangesOrderedByUpdate => true;

    public string? ExtraCalendarScope => AppCalendarScope;

    public string AuthorizationUrl(string redirectUri, string state, string codeChallenge, bool createsCalendar = false) =>
        QueryHelpers.AddQueryString(AuthorizeUrl, new Dictionary<string, string?>
        {
            ["client_id"] = Credentials()!.Value.ClientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = createsCalendar ? $"{CalendarScope} {AppCalendarScope} openid email" : $"{CalendarScope} openid email",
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

        (CalendarCallResult result, string? response) = await SendEventAsync(
            HttpMethod.Post, $"{EventsUrl}?sendUpdates=none", accessToken, payload.InsertBody, cancellationToken);
        DateTimeOffset? updatedAt = UpdatedOf(response);
        if (result == CalendarCallResult.Conflict)
        {
            // Aynı kimlikte olay var (ör. yarıda kalan tur ya da silinmiş olay): tam içerikle yamalanır, silinmiş olay canlanır.
            if (!tryTake())
            {
                return CalendarInsert.NoBudget;
            }

            CalendarWrite patched = await PatchEventAsync(accessToken, payload.Key, payload.Body, cancellationToken);
            (result, updatedAt) = (patched.Result, patched.UpdatedAt);
        }

        return new CalendarInsert(result, payload.Key, UpdatedAt: updatedAt);
    }

    public async Task<CalendarCreation> CreateCalendarAsync(string accessToken, CancellationToken cancellationToken)
    {
        (CalendarCallResult result, string? response) = await SendEventAsync(
            HttpMethod.Post, CalendarsUrl, accessToken, new JsonObject { ["summary"] = "Modulix" }.ToJsonString(), cancellationToken);
        if (result != CalendarCallResult.Ok)
        {
            return new CalendarCreation(result);
        }

        string? id = CalendarProviderSupport.Text(CalendarProviderSupport.ParseRoot(response), "id");
        return id is { Length: > 0 and <= CalendarConnection.CalendarIdMaxLength }
            ? new CalendarCreation(CalendarCallResult.Ok, id)
            : new CalendarCreation(CalendarCallResult.Failed);
    }

    private static string EventsOf(string? calendarId) =>
        calendarId is null ? EventsUrl : $"{CalendarsUrl}/{Uri.EscapeDataString(calendarId)}/events";

    public async Task<CalendarWrite> PatchEventAsync(
        string accessToken, string eventId, string body, CancellationToken cancellationToken, string? calendarId = null)
    {
        (CalendarCallResult result, string? response) = await SendEventAsync(
            HttpMethod.Patch, $"{EventsOf(calendarId)}/{Uri.EscapeDataString(eventId)}?sendUpdates=none", accessToken, body,
            cancellationToken);
        return new CalendarWrite(result, UpdatedOf(response));
    }

    public async Task<CalendarCallResult> DeleteEventAsync(
        string accessToken, string eventId, CancellationToken cancellationToken, string? calendarId = null) =>
        (await SendEventAsync(
            HttpMethod.Delete, $"{EventsOf(calendarId)}/{Uri.EscapeDataString(eventId)}?sendUpdates=none", accessToken, null,
            cancellationToken)).Result;

    public async Task<CalendarChangePage> ListChangesAsync(
        string accessToken, DateTimeOffset since, string? page, CancellationToken cancellationToken, string? calendarId = null)
    {
        var query = new Dictionary<string, string?>
        {
            ["updatedMin"] = since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["showDeleted"] = "true",
            ["singleEvents"] = "false",
            ["orderBy"] = "updated",
            ["maxResults"] = "250",
            ["fields"] = calendarId is null
                ? "items(id,status,updated),nextPageToken"
                : "items(id,status,updated,created,recurrence,recurringEventId,visibility),nextPageToken",
        };
        if (page is not null)
        {
            query["pageToken"] = page;
        }

        (CalendarCallResult result, string? response) = await SendEventAsync(
            HttpMethod.Get, QueryHelpers.AddQueryString(EventsOf(calendarId), query), accessToken, null, cancellationToken, listing: true,
            calendarListing: calendarId is not null);
        if (result != CalendarCallResult.Ok)
        {
            return new CalendarChangePage(result, []);
        }

        if (CalendarProviderSupport.ParseRoot(response) is not { } root)
        {
            return new CalendarChangePage(CalendarCallResult.Failed, []);
        }

        var changes = new List<CalendarChange>();
        if (root.TryGetProperty("items", out JsonElement items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in items.EnumerateArray())
            {
                if (CalendarProviderSupport.Text(item, "id") is { Length: > 0 } id)
                {
                    changes.Add(new CalendarChange(
                        id, CalendarProviderSupport.Instant(CalendarProviderSupport.Text(item, "updated")),
                        CalendarProviderSupport.Text(item, "status") == "cancelled",
                        CalendarProviderSupport.Instant(CalendarProviderSupport.Text(item, "created")),
                        IsRecurring(item), IsRestricted(item)));
                }
            }
        }

        return new CalendarChangePage(CalendarCallResult.Ok, changes, CalendarProviderSupport.Text(root, "nextPageToken"));
    }

    public bool RenewsWatchInPlace => false;

    public async Task<CalendarWatch> WatchAsync(string accessToken, CalendarWatchRequest request, CancellationToken cancellationToken)
    {
        string body = new JsonObject
        {
            ["id"] = request.ChannelId,
            ["type"] = "web_hook",
            ["address"] = request.Address,
            ["token"] = request.Secret,
            ["expiration"] = request.ExpiresAt.ToUnixTimeMilliseconds(),
        }.ToJsonString();
        (CalendarCallResult result, string? response) = await SendEventAsync(
            HttpMethod.Post, $"{EventsOf(request.CalendarId)}/watch", accessToken, body, cancellationToken);
        if (result != CalendarCallResult.Ok)
        {
            return new CalendarWatch(result);
        }

        JsonElement? root = CalendarProviderSupport.ParseRoot(response);
        if (root is not { } parsed
            || CalendarProviderSupport.Text(parsed, "resourceId") is not { Length: > 0 and <= CalendarChannel.ExternalResourceIdMaxLength } resourceId)
        {
            return new CalendarWatch(CalendarCallResult.Failed);
        }

        // Google süreyi milisaniye olarak metinle döndürür.
        return new CalendarWatch(
            CalendarCallResult.Ok, resourceId,
            long.TryParse(CalendarProviderSupport.Text(parsed, "expiration"), NumberStyles.Integer, CultureInfo.InvariantCulture, out long expires)
                ? DateTimeOffset.FromUnixTimeMilliseconds(expires)
                : null);
    }

    public Task<CalendarWatch> RenewWatchAsync(
        string accessToken, string resourceId, DateTimeOffset expiresAt, CancellationToken cancellationToken) =>
        Task.FromResult(new CalendarWatch(CalendarCallResult.Failed));

    public async Task<CalendarCallResult> StopWatchAsync(
        string accessToken, string channelId, string resourceId, CancellationToken cancellationToken) =>
        (await SendEventAsync(
            HttpMethod.Post, StopWatchUrl, accessToken, new JsonObject { ["id"] = channelId, ["resourceId"] = resourceId }.ToJsonString(),
            cancellationToken)).Result;

    private static bool IsRecurring(JsonElement item) =>
        CalendarProviderSupport.Text(item, "recurringEventId") is not null
        || (item.TryGetProperty("recurrence", out JsonElement recurrence) && recurrence.ValueKind == JsonValueKind.Array
            && recurrence.GetArrayLength() > 0);

    private static bool IsRestricted(JsonElement item) =>
        CalendarProviderSupport.Text(item, "visibility") is "private" or "confidential";

    public async Task<CalendarRead> GetEventAsync(
        string accessToken, string eventId, CancellationToken cancellationToken, string? calendarId = null)
    {
        string fields = calendarId is null
            ? "id,status,updated,summary,location,start,end,recurrence"
            : "id,status,updated,summary,location,start,end,recurrence,recurringEventId,visibility,created";
        (CalendarCallResult result, string? response) = await SendEventAsync(
            HttpMethod.Get, $"{EventsOf(calendarId)}/{Uri.EscapeDataString(eventId)}?fields={fields}", accessToken, null,
            cancellationToken);
        if (result != CalendarCallResult.Ok || CalendarProviderSupport.ParseRoot(response) is not { } root)
        {
            return new CalendarRead(result);
        }

        JsonElement? start = CalendarProviderSupport.Child(root, "start");
        JsonElement? end = CalendarProviderSupport.Child(root, "end");
        return new CalendarRead(CalendarCallResult.Ok, new CalendarExternalEvent(
            CalendarProviderSupport.Instant(CalendarProviderSupport.Text(root, "updated")),
            CalendarProviderSupport.Text(root, "status") == "cancelled",
            IsRecurring(root),
            CalendarProviderSupport.Text(root, "summary"),
            CalendarProviderSupport.Text(root, "location"),
            CalendarProviderSupport.Instant(CalendarProviderSupport.Text(start, "dateTime")),
            CalendarProviderSupport.Instant(CalendarProviderSupport.Text(end, "dateTime")),
            DayOf(CalendarProviderSupport.Text(start, "date")),
            DayOf(CalendarProviderSupport.Text(end, "date")),
            CalendarProviderSupport.Instant(CalendarProviderSupport.Text(root, "created")),
            IsRestricted(root)));
    }

    private static DateOnly? DayOf(string? value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day) ? day : null;

    private static DateTimeOffset? UpdatedOf(string? response) =>
        CalendarProviderSupport.Instant(CalendarProviderSupport.Text(CalendarProviderSupport.ParseRoot(response), "updated"));

    private async Task<(CalendarCallResult Result, string? Body)> SendEventAsync(
        HttpMethod method, string url, string accessToken, string? body, CancellationToken cancellationToken, bool listing = false,
        bool calendarListing = false)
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
                return (CalendarCallResult.Ok, await response.Content.ReadAsStringAsync(cancellationToken));
            }

            int status = (int)response.StatusCode;
            CalendarCallResult result = response.StatusCode switch
            {
                HttpStatusCode.Conflict => CalendarCallResult.Conflict,
                // Listede 404 imlecin süresi dolması değildir: imleç yalnız 410 ile sıfırlanır.
                HttpStatusCode.NotFound when calendarListing => CalendarCallResult.CalendarMissing,
                HttpStatusCode.NotFound when listing => CalendarCallResult.Failed,
                HttpStatusCode.NotFound or HttpStatusCode.Gone when method != HttpMethod.Post => CalendarCallResult.Gone,
                HttpStatusCode.TooManyRequests => CalendarCallResult.RateLimited,
                HttpStatusCode.Unauthorized => CalendarCallResult.Unavailable,
                HttpStatusCode.Forbidden => IsRateLimit(await response.Content.ReadAsStringAsync(cancellationToken))
                    ? CalendarCallResult.RateLimited
                    : CalendarCallResult.Forbidden,
                _ => status >= 500 ? CalendarCallResult.Unavailable : CalendarCallResult.Failed,
            };
            return (result, null);
        }
        catch (Exception exception) when (CalendarProviderSupport.IsTransport(exception, cancellationToken))
        {
            return (CalendarCallResult.Unavailable, null);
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
