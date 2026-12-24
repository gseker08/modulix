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

/// <summary>Microsoft belirteç yanıtı; hiçbir kayda, yanıta ya da loga yazılmaz.</summary>
internal sealed record MicrosoftTokenResponse(
    [property: JsonPropertyName("access_token")] string? AccessToken,
    [property: JsonPropertyName("refresh_token")] string? RefreshToken,
    [property: JsonPropertyName("scope")] string? Scope,
    [property: JsonPropertyName("id_token")] string? IdToken);

/// <summary>
/// Microsoft kimlik platformu (v2) ve Graph takvim uçları (Microsoft 365 / Outlook). Belirteç, kod ve sır yalnız form gövdesinde ve
/// <c>Authorization</c> başlığında gider. Olay kimliğini istemci seçemez: olaya değişmez anahtarlı genişletilmiş özellik yazılır ve her
/// eklemeden önce bu özellikle aranır; bütün olay çağrıları değişmez (ImmutableId) kimlik ister. Testte <see cref="ClientName"/> adlı
/// istemcinin ileticisi sahtesiyle değiştirilir.
/// </summary>
internal sealed class MicrosoftCalendarOAuthClient(IHttpClientFactory clients, IConfiguration configuration) : ICalendarProvider
{
    public const string ProviderKey = "microsoft";
    public const string ClientName = "crm.microsoft-calendar";
    public const string CalendarScope = "Calendars.ReadWrite";
    public const string ClientIdKey = "CalendarSync:Microsoft:ClientId";
    public const string ClientSecretKey = "CalendarSync:Microsoft:ClientSecret";
    public const string TenantKey = "CalendarSync:Microsoft:Tenant";
    public const string ActivityPropertyId = "String {7c1d5a2e-4b93-4f0a-9e68-2d5b8c3a1f47} Name ModulixActivity";

    private const string QualifiedCalendarScope = "https://graph.microsoft.com/Calendars.ReadWrite";
    private const string Scopes = $"{CalendarScope} offline_access openid email profile";
    private const string LoginUrl = "https://login.microsoftonline.com";
    private const string GraphRoot = "https://graph.microsoft.com/";
    private const string EventsUrl = "https://graph.microsoft.com/v1.0/me/events";
    private const string CalendarsUrl = "https://graph.microsoft.com/v1.0/me/calendars";
    private const string SubscriptionsUrl = "https://graph.microsoft.com/v1.0/subscriptions";

    public string Key => ProviderKey;

    public bool IsConfigured => Credentials() is not null;

    // Microsoft'un yenileme belirteci kullanılmazsa süresi dolar.
    public TimeSpan? IdleRefreshAfter { get; } = TimeSpan.FromDays(7);

    public bool ChangesOrderedByUpdate => false;

    // Calendars.ReadWrite ayrı takvim açmaya yeter.
    public string? ExtraCalendarScope => null;

    public string AuthorizationUrl(string redirectUri, string state, string codeChallenge, bool createsCalendar = false) =>
        QueryHelpers.AddQueryString(IdentityUrl("authorize"), new Dictionary<string, string?>
        {
            ["client_id"] = Credentials()!.Value.ClientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["response_mode"] = "query",
            ["scope"] = Scopes,
            ["prompt"] = "select_account",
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
            ["scope"] = Scopes,
        });
        try
        {
            using HttpClient client = clients.CreateClient(ClientName);
            using HttpResponseMessage response = await client.PostAsync(IdentityUrl("token"), content, cancellationToken);
            if (!response.IsSuccessStatusCode
                || await response.Content.ReadFromJsonAsync<MicrosoftTokenResponse>(cancellationToken) is not { } tokens)
            {
                return null;
            }

            // Kapsam yanıtta kısa ya da tam adresli biçimde gelebilir.
            bool scopeGranted = tokens.Scope?.Split(' ').Any(s =>
                string.Equals(s, CalendarScope, StringComparison.OrdinalIgnoreCase)
                || string.Equals(s, QualifiedCalendarScope, StringComparison.OrdinalIgnoreCase)) == true;
            return new CalendarAuthorization(
                tokens.RefreshToken, tokens.Scope, scopeGranted,
                CalendarProviderSupport.IdTokenClaim(tokens.IdToken, "email", "preferred_username"));
        }
        catch (Exception exception) when (CalendarProviderSupport.IsTransport(exception, cancellationToken))
        {
            return null;
        }
    }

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
            using HttpResponseMessage response = await client.PostAsync(IdentityUrl("token"), content, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                MicrosoftTokenResponse? tokens = await response.Content.ReadFromJsonAsync<MicrosoftTokenResponse>(cancellationToken);
                return string.IsNullOrEmpty(tokens?.AccessToken)
                    ? new CalendarRefresh(CalendarCallResult.Failed, null)
                    : new CalendarRefresh(
                        CalendarCallResult.Ok, tokens.AccessToken, string.IsNullOrEmpty(tokens.RefreshToken) ? null : tokens.RefreshToken);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                return new CalendarRefresh(CalendarCallResult.RateLimited, null);
            }

            // invalid_client gibi kurulum hataları bağlantının durumunu değiştirmez.
            bool reconnect = response.StatusCode == HttpStatusCode.BadRequest
                && ErrorCodeOf(await response.Content.ReadAsStringAsync(cancellationToken)) is "invalid_grant" or "interaction_required";
            return new CalendarRefresh(reconnect ? CalendarCallResult.InvalidGrant : CalendarCallResult.Failed, null);
        }
        catch (Exception exception) when (CalendarProviderSupport.IsTransport(exception, cancellationToken))
        {
            return new CalendarRefresh(CalendarCallResult.Unavailable, null);
        }
    }

    public CalendarEventPayload BuildEvent(CalendarActivityEvent item, string key)
    {
        bool allDay = item.Day is not null;

        // Katılımcı ve gövde metni gönderilmez; özel aktivitenin başlığı projeksiyonda zaten "Meşgul" olmuştur.
        var body = new JsonObject
        {
            ["subject"] = item.Title,
            ["location"] = new JsonObject { ["displayName"] = item.Location ?? string.Empty },
            ["start"] = Moment(item.Start, item.Day),
            // Tüm gün olayında başlangıç ve bitiş gece yarısıdır, bitiş hariçtir.
            ["end"] = Moment(item.End, item.LastDay?.AddDays(1)),
            ["isAllDay"] = allDay,
            ["showAs"] = "busy",
            ["sensitivity"] = item.IsPrivate ? "private" : "normal",
            ["singleValueExtendedProperties"] = new JsonArray(new JsonObject { ["id"] = ActivityPropertyId, ["value"] = key }),
        };
        string json = body.ToJsonString();
        body["transactionId"] = key;
        return new CalendarEventPayload(item.ActivityId, key, json, body.ToJsonString(), CalendarProviderSupport.Sha256(json));
    }

    public async Task<CalendarInsert> InsertEventAsync(
        string accessToken, CalendarEventPayload payload, Func<bool> tryTake, CancellationToken cancellationToken)
    {
        // Önce aranır: yarıda kalan turda oluşmuş olay yamalanır. Arama başarısızsa ekleme yapılmaz (kopya olmasın).
        if (await FindAndPatchAsync(accessToken, payload, tryTake, cancellationToken) is { } existing)
        {
            return existing;
        }

        CalendarInsert created = await CreateAsync(accessToken, payload.InsertBody, tryTake, cancellationToken);
        if (created.Result != CalendarCallResult.Conflict)
        {
            return created;
        }

        // transactionId daha önce kullanılmış: olay varsa yamalanır, yoksa (silinmiş) anahtarsız bir kez daha eklenir.
        return await FindAndPatchAsync(accessToken, payload, tryTake, cancellationToken)
            ?? await CreateAsync(accessToken, payload.Body, tryTake, cancellationToken);
    }

    public async Task<CalendarCreation> CreateCalendarAsync(string accessToken, CancellationToken cancellationToken)
    {
        CalendarCreation created = await PostCalendarAsync(accessToken, "Modulix", cancellationToken);

        // Aynı adlı takvim varsa (409 ya da 400 ErrorFolderExists) sahiplenilmez: kısa ekli adla bir kez daha denenir.
        return created.Result is CalendarCallResult.Conflict or CalendarCallResult.Failed
            ? await PostCalendarAsync(accessToken, $"Modulix ({Guid.NewGuid().ToString("N")[..4]})", cancellationToken)
            : created;
    }

    private async Task<CalendarCreation> PostCalendarAsync(string accessToken, string name, CancellationToken cancellationToken)
    {
        (CalendarCallResult result, string? response) = await SendAsync(
            HttpMethod.Post, CalendarsUrl, accessToken, new JsonObject { ["name"] = name }.ToJsonString(), cancellationToken);
        if (result != CalendarCallResult.Ok)
        {
            return new CalendarCreation(result);
        }

        return IdOf(ParseObject(response)) is { } id
            ? new CalendarCreation(CalendarCallResult.Ok, id)
            : new CalendarCreation(CalendarCallResult.Failed);
    }

    // Tekil olay her takvimde /me/events/{id} ile erişilir: takvim kimliği yalnız listede ve okunan sütunlarda fark eder.
    public async Task<CalendarWrite> PatchEventAsync(
        string accessToken, string eventId, string body, CancellationToken cancellationToken, string? calendarId = null)
    {
        // Modulix takvimindeki olay kullanıcının kendi olayıdır: gizlilik ve meşguliyet seçimi ezilmez (içerik özeti değişmez).
        if (calendarId is not null && ParseObject(body) is { } patch)
        {
            patch.Remove("sensitivity");
            patch.Remove("showAs");
            body = patch.ToJsonString();
        }

        (CalendarCallResult result, string? response) = await SendAsync(
            HttpMethod.Patch, $"{EventsUrl}/{Uri.EscapeDataString(eventId)}", accessToken, body, cancellationToken);
        return new CalendarWrite(result, UpdatedOf(response));
    }

    public async Task<CalendarChangePage> ListChangesAsync(
        string accessToken, DateTimeOffset since, string? page, CancellationToken cancellationToken, string? calendarId = null)
    {
        // Sonraki sayfa adresi yanıttan gelir: belirteç yalnız Graph adresine gönderilir.
        if (page is not null && !page.StartsWith(GraphRoot, StringComparison.Ordinal))
        {
            return new CalendarChangePage(CalendarCallResult.Failed, []);
        }

        string filter = "lastModifiedDateTime ge " + since.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
        string events = calendarId is null ? EventsUrl : $"{CalendarsUrl}/{Uri.EscapeDataString(calendarId)}/events";
        string select = calendarId is null ? "id,lastModifiedDateTime" : "id,lastModifiedDateTime,createdDateTime,type,sensitivity";
        string url = page ?? $"{events}?$filter={Uri.EscapeDataString(filter)}&$select={select}&$top=100";
        (CalendarCallResult result, string? response) = await SendAsync(
            HttpMethod.Get, url, accessToken, null, cancellationToken, calendarListing: calendarId is not null);
        if (result != CalendarCallResult.Ok)
        {
            // Listede 404 "imleç eskidi" demek değildir (ör. posta kutusu kapalı): hata sayılır, imleç sıfırlanmaz.
            return new CalendarChangePage(result == CalendarCallResult.Gone ? CalendarCallResult.Failed : result, []);
        }

        if (CalendarProviderSupport.ParseRoot(response) is not { } root
            || !root.TryGetProperty("value", out JsonElement value) || value.ValueKind != JsonValueKind.Array)
        {
            return new CalendarChangePage(CalendarCallResult.Failed, []);
        }

        var changes = new List<CalendarChange>();
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (CalendarProviderSupport.Text(item, "id") is { Length: > 0 } id)
            {
                changes.Add(new CalendarChange(
                    id, CalendarProviderSupport.Instant(CalendarProviderSupport.Text(item, "lastModifiedDateTime")), Cancelled: false,
                    CalendarProviderSupport.Instant(CalendarProviderSupport.Text(item, "createdDateTime")),
                    IsRecurring(item), IsRestricted(item)));
            }
        }

        return new CalendarChangePage(CalendarCallResult.Ok, changes, CalendarProviderSupport.Text(root, "@odata.nextLink"));
    }

    private static bool IsRecurring(JsonElement item) => CalendarProviderSupport.Text(item, "type") is { } type && type != "singleInstance";

    private static bool IsRestricted(JsonElement item) => CalendarProviderSupport.Text(item, "sensitivity") is { } value && value != "normal";

    public async Task<CalendarRead> GetEventAsync(
        string accessToken, string eventId, CancellationToken cancellationToken, string? calendarId = null)
    {
        string select = "id,subject,location,start,end,isAllDay,isCancelled,lastModifiedDateTime,type"
            + (calendarId is null ? string.Empty : ",sensitivity,createdDateTime");
        (CalendarCallResult result, string? response) = await SendAsync(
            HttpMethod.Get, $"{EventsUrl}/{Uri.EscapeDataString(eventId)}?$select={select}", accessToken, null, cancellationToken,
            utcTimes: true);
        if (result != CalendarCallResult.Ok || CalendarProviderSupport.ParseRoot(response) is not { } root)
        {
            return new CalendarRead(result);
        }

        bool allDay = root.TryGetProperty("isAllDay", out JsonElement allDayValue) && allDayValue.ValueKind == JsonValueKind.True;
        DateTimeOffset? start = CalendarProviderSupport.Instant(
            CalendarProviderSupport.Text(CalendarProviderSupport.Child(root, "start"), "dateTime"));
        DateTimeOffset? end = CalendarProviderSupport.Instant(
            CalendarProviderSupport.Text(CalendarProviderSupport.Child(root, "end"), "dateTime"));
        return new CalendarRead(CalendarCallResult.Ok, new CalendarExternalEvent(
            CalendarProviderSupport.Instant(CalendarProviderSupport.Text(root, "lastModifiedDateTime")),
            root.TryGetProperty("isCancelled", out JsonElement cancelled) && cancelled.ValueKind == JsonValueKind.True,
            IsRecurring(root),
            CalendarProviderSupport.Text(root, "subject"),
            CalendarProviderSupport.Text(CalendarProviderSupport.Child(root, "location"), "displayName"),
            allDay ? null : start,
            allDay ? null : end,
            allDay ? NearestDay(start) : null,
            allDay ? NearestDay(end) : null,
            CalendarProviderSupport.Instant(CalendarProviderSupport.Text(root, "createdDateTime")),
            IsRestricted(root)));
    }

    // Tüm gün olayı kendi saat diliminde gece yarısıdır; UTC'ye çevrilince önceki güne kayabilir: en yakın gece yarısı alınır.
    private static DateOnly? NearestDay(DateTimeOffset? instant) =>
        instant is { } value ? DateOnly.FromDateTime(value.UtcDateTime.AddHours(12)) : null;

    private static DateTimeOffset? UpdatedOf(string? response) =>
        CalendarProviderSupport.Instant(
            CalendarProviderSupport.Text(CalendarProviderSupport.ParseRoot(response), "lastModifiedDateTime"));

    public async Task<CalendarCallResult> DeleteEventAsync(
        string accessToken, string eventId, CancellationToken cancellationToken, string? calendarId = null) =>
        (await SendAsync(HttpMethod.Delete, $"{EventsUrl}/{Uri.EscapeDataString(eventId)}", accessToken, null, cancellationToken)).Result;

    /// <summary>Olay yoksa <c>null</c> (eklenebilir); varsa yamanın, arama başarısızsa aramanın sonucu.</summary>
    private async Task<CalendarInsert?> FindAndPatchAsync(
        string accessToken, CalendarEventPayload payload, Func<bool> tryTake, CancellationToken cancellationToken)
    {
        if (!tryTake())
        {
            return CalendarInsert.NoBudget;
        }

        string filter = $"singleValueExtendedProperties/Any(ep: ep/id eq '{ActivityPropertyId}' and ep/value eq '{payload.Key}')";
        (CalendarCallResult result, string? response) = await SendAsync(
            HttpMethod.Get, $"{EventsUrl}?$filter={Uri.EscapeDataString(filter)}&$select=id&$top=1", accessToken, null, cancellationToken);
        if (result != CalendarCallResult.Ok)
        {
            return new CalendarInsert(result == CalendarCallResult.Gone ? CalendarCallResult.Failed : result);
        }

        if (ParseObject(response) is not { } root || !root.TryGetPropertyValue("value", out JsonNode? value) || value is not JsonArray events)
        {
            return new CalendarInsert(CalendarCallResult.Failed);
        }

        if (events.Count == 0)
        {
            return null;
        }

        if (IdOf(events[0] as JsonObject) is not { } eventId)
        {
            return new CalendarInsert(CalendarCallResult.Failed);
        }

        if (!tryTake())
        {
            return CalendarInsert.NoBudget;
        }

        CalendarWrite patched = await PatchEventAsync(accessToken, eventId, payload.Body, cancellationToken);
        return new CalendarInsert(patched.Result, eventId, UpdatedAt: patched.UpdatedAt);
    }

    private async Task<CalendarInsert> CreateAsync(string accessToken, string body, Func<bool> tryTake, CancellationToken cancellationToken)
    {
        if (!tryTake())
        {
            return CalendarInsert.NoBudget;
        }

        (CalendarCallResult result, string? response) = await SendAsync(HttpMethod.Post, EventsUrl, accessToken, body, cancellationToken);
        if (result != CalendarCallResult.Ok)
        {
            return new CalendarInsert(result);
        }

        // Kimliksiz başarı yanıtı reddedilmiş sayılır: bağ kurulamaz.
        return IdOf(ParseObject(response)) is { } eventId
            ? new CalendarInsert(CalendarCallResult.Ok, eventId, UpdatedAt: UpdatedOf(response))
            : new CalendarInsert(CalendarCallResult.Failed);
    }

    public bool RenewsWatchInPlace => true;

    public async Task<CalendarWatch> WatchAsync(string accessToken, CalendarWatchRequest request, CancellationToken cancellationToken)
    {
        string body = new JsonObject
        {
            ["changeType"] = "created,updated,deleted",
            ["notificationUrl"] = request.Address,
            ["resource"] = request.CalendarId is null ? "me/events" : $"me/calendars/{request.CalendarId}/events",
            ["expirationDateTime"] = Utc(request.ExpiresAt),
            ["clientState"] = request.Secret,
        }.ToJsonString();
        (CalendarCallResult result, string? response) = await SendAsync(
            HttpMethod.Post, SubscriptionsUrl, accessToken, body, cancellationToken);
        if (result != CalendarCallResult.Ok)
        {
            return new CalendarWatch(result);
        }

        JsonElement? root = CalendarProviderSupport.ParseRoot(response);
        return root is { } parsed
            && CalendarProviderSupport.Text(parsed, "id") is { Length: > 0 and <= CalendarChannel.ExternalResourceIdMaxLength } id
            ? new CalendarWatch(
                CalendarCallResult.Ok, id, CalendarProviderSupport.Instant(CalendarProviderSupport.Text(parsed, "expirationDateTime")))
            : new CalendarWatch(CalendarCallResult.Failed);
    }

    public async Task<CalendarWatch> RenewWatchAsync(
        string accessToken, string resourceId, DateTimeOffset expiresAt, CancellationToken cancellationToken)
    {
        (CalendarCallResult result, _) = await SendAsync(
            HttpMethod.Patch, $"{SubscriptionsUrl}/{Uri.EscapeDataString(resourceId)}", accessToken,
            new JsonObject { ["expirationDateTime"] = Utc(expiresAt) }.ToJsonString(), cancellationToken);
        return new CalendarWatch(result, resourceId, expiresAt);
    }

    public async Task<CalendarCallResult> StopWatchAsync(
        string accessToken, string channelId, string resourceId, CancellationToken cancellationToken) =>
        (await SendAsync(
            HttpMethod.Delete, $"{SubscriptionsUrl}/{Uri.EscapeDataString(resourceId)}", accessToken, null, cancellationToken)).Result;

    private static string Utc(DateTimeOffset instant) => instant.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private async Task<(CalendarCallResult Result, string? Body)> SendAsync(
        HttpMethod method, string url, string accessToken, string? body, CancellationToken cancellationToken, bool utcTimes = false,
        bool calendarListing = false)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.TryAddWithoutValidation(
            "Prefer", utcTimes ? "IdType=\"ImmutableId\", outlook.timezone=\"UTC\"" : "IdType=\"ImmutableId\"");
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
                HttpStatusCode.NotFound when calendarListing => CalendarCallResult.CalendarMissing,
                HttpStatusCode.NotFound or HttpStatusCode.Gone when method != HttpMethod.Post => CalendarCallResult.Gone,
                HttpStatusCode.TooManyRequests => CalendarCallResult.RateLimited,
                HttpStatusCode.Unauthorized => CalendarCallResult.Unavailable,
                HttpStatusCode.Forbidden => CalendarCallResult.Forbidden,
                _ => status >= 500 ? CalendarCallResult.Unavailable : CalendarCallResult.Failed,
            };
            return (result, null);
        }
        catch (Exception exception) when (CalendarProviderSupport.IsTransport(exception, cancellationToken))
        {
            return (CalendarCallResult.Unavailable, null);
        }
    }

    private static JsonObject? ParseObject(string? json)
    {
        try
        {
            return string.IsNullOrWhiteSpace(json) ? null : JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // Sütuna sığmayan kimlik kabul edilmez: tur sonundaki bütün bağ kaydını bozar.
    private static string? IdOf(JsonObject? node) =>
        node is not null && node.TryGetPropertyValue("id", out JsonNode? id) && id is JsonValue value && value.TryGetValue(out string? text)
        && !string.IsNullOrEmpty(text) && text.Length <= CalendarEventLink.ExternalEventIdMaxLength
            ? text
            : null;

    private static string? ErrorCodeOf(string body) =>
        ParseObject(body) is { } root && root.TryGetPropertyValue("error", out JsonNode? error) && error is JsonValue value
        && value.TryGetValue(out string? code)
            ? code
            : null;

    private static JsonObject Moment(DateTimeOffset? instant, DateOnly? day) => new()
    {
        ["dateTime"] = day is { } date
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T00:00:00"
            : instant?.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
        ["timeZone"] = "UTC",
    };

    private string IdentityUrl(string endpoint)
    {
        string? tenant = configuration[TenantKey];
        return $"{LoginUrl}/{Uri.EscapeDataString(string.IsNullOrWhiteSpace(tenant) ? "common" : tenant.Trim())}/oauth2/v2.0/{endpoint}";
    }

    private (string ClientId, string ClientSecret)? Credentials() =>
        CalendarProviderSupport.CredentialsFrom(configuration, ClientIdKey, ClientSecretKey);
}
