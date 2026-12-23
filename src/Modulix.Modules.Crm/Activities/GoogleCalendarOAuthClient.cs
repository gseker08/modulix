using System.Net.Http.Json;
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

/// <summary>
/// Google OAuth uçları (sabit adresler). Belirteç, kod ve sır yalnız form gövdesinde gider; adres satırına ya da loga yazılmaz. Testte
/// <see cref="ClientName"/> adlı istemcinin ileticisi sahtesiyle değiştirilir.
/// </summary>
internal sealed class GoogleCalendarOAuthClient(IHttpClientFactory clients)
{
    public const string ClientName = "crm.google-calendar";
    public const string CalendarScope = "https://www.googleapis.com/auth/calendar.events";

    private const string AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    private const string TokenUrl = "https://oauth2.googleapis.com/token";
    private const string RevokeUrl = "https://oauth2.googleapis.com/revoke";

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

    /// <summary>İzni Google tarafında da geri alır; başarısızlık yerel kesmeyi bozmaz.</summary>
    public async Task TryRevokeAsync(string token)
    {
        using var content = new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token });
        try
        {
            using HttpClient client = clients.CreateClient(ClientName);
            using HttpResponseMessage response = await client.PostAsync(RevokeUrl, content, CancellationToken.None);
        }
        catch (Exception exception) when (IsTransport(exception, CancellationToken.None))
        {
            // Yerel belirteç zaten silindi; kullanıcı izni Google hesabından da kaldırabilir.
        }
    }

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
