using System.Text;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Activities;
using Modulix.Modules.Crm.Records;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>"crm.calendar-notify" kimliğinin çapası (herkese açık bildirim ucunun tenant kapsamı); izni yoktur, olay işlemez.</summary>
internal sealed class CalendarNotifyAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Bildirim uçlarının tenant'tan bağımsız IP + sağlayıcı sayacı (sunucu başına).</summary>
internal sealed class CalendarNotifyIpLimiter(IConfiguration configuration) : IDisposable
{
    private readonly PartitionedRateLimiter<string> limiter = PartitionedRateLimiter.Create<string, string>(key =>
    {
        int permits = RateLimits.PerNode(configuration, "CrmCalendarNotifyPublic:IpRateLimitPerMinute", 3000, minimum: 2);
        return RateLimitPartition.GetFixedWindowLimiter(
            key, _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
    });

    public RateLimitLease Acquire(string key) => limiter.AttemptAcquire(key);

    public void Dispose() => limiter.Dispose();
}

/// <summary>
/// Takvim sağlayıcısının anlık bildirim uçları: <c>POST /api/public/crm/calendar-notify/{tenant}/{google|microsoft}</c>. Kimlik doğrulama kanal
/// ve geri gönderilen sırdır. Bilinmeyen firma ya da kanal, yanlış sır ve kapalı ya da salt okunur lisans aynı boş 202'dir. Gövdedeki veriye
/// güvenilmez; sır ve başlıklar loglanmaz.
/// </summary>
internal static class CalendarNotifyPublicEndpoints
{
    public const string Policy = "crm-calendar-notify";

    public const string Identity = "crm.calendar-notify";

    private const int MaxBodyBytes = 64 * 1024;
    private const int MaxItems = 50;
    private const int MaxValidationTokenLength = 1024;
    private const int MaxReferenceLength = 512;
    private const int MaxSecretLength = 128;

    /// <summary>
    /// IP + sağlayıcı + tenant başına dakikada <c>CrmCalendarNotifyPublic:RateLimitPerMinute</c> (en az 2, varsayılan 600); ayrıca tenant'tan
    /// bağımsız IP + sağlayıcı başına <c>CrmCalendarNotifyPublic:IpRateLimitPerMinute</c> (en az 2, varsayılan 3000).
    /// </summary>
    public static IServiceCollection AddCalendarNotifyRateLimit(this IServiceCollection services) =>
        services.AddSingleton<CalendarNotifyIpLimiter>().AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(Policy, context =>
            {
                int permits = RateLimits.PerNode(
                    context.RequestServices.GetRequiredService<IConfiguration>(), "CrmCalendarNotifyPublic:RateLimitPerMinute", 600, minimum: 2);
                // Yol sağlayıcıyı ve tenant'ı taşır.
                string path = context.Request.Path.Value?.TrimEnd('/').ToLowerInvariant() ?? string.Empty;
                return RateLimitPartition.GetFixedWindowLimiter(
                    $"crm-calendar-notify|{context.Connection.RemoteIpAddress}|{path}",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
            });
        });

    /// <summary><paramref name="routes"/> host tarafından oturumsuz <c>/api/public</c> grubu olarak gelir (ADR-0046).</summary>
    public static void MapPublic(IEndpointRouteBuilder routes)
    {
        routes.MapPost("/crm/calendar-notify/{tenant}/google", GoogleAsync)
            .WithTags("CRM takvim bildirimi (herkese açık)").RequireRateLimiting(Policy)
            .AddEndpointFilter((context, next) => LimitByAddressAsync(GoogleCalendarOAuthClient.ProviderKey, context, next));
        routes.MapPost("/crm/calendar-notify/{tenant}/microsoft", MicrosoftAsync)
            .WithTags("CRM takvim bildirimi (herkese açık)").RequireRateLimiting(Policy)
            .AddEndpointFilter((context, next) => LimitByAddressAsync(MicrosoftCalendarOAuthClient.ProviderKey, context, next));
    }

    // Yol sınırı rastgele tenant kimliğiyle aşılabilir: IP sınırı tenant çözümünden (veritabanı) önce uygulanır.
    private static async ValueTask<object?> LimitByAddressAsync(
        string provider, EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        HttpContext http = context.HttpContext;
        using RateLimitLease lease = http.RequestServices.GetRequiredService<CalendarNotifyIpLimiter>()
            .Acquire($"{http.Connection.RemoteIpAddress}|{provider}");
        return lease.IsAcquired ? await next(context) : Results.StatusCode(StatusCodes.Status429TooManyRequests);
    }

    // Google bildirimi gövdesizdir; gövde okunmaz.
    private static async Task<IResult> GoogleAsync(string tenant, HttpContext http, IPublicTenantScopes scopes, CancellationToken ct)
    {
        if (http.Request.ContentLength > MaxBodyBytes)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        string channelId = http.Request.Headers["X-Goog-Channel-ID"].ToString();
        string secret = http.Request.Headers["X-Goog-Channel-Token"].ToString();
        // "sync" yalnız kanalın kurulduğunu bildirir.
        if (!string.Equals(http.Request.Headers["X-Goog-Resource-State"].ToString(), "sync", StringComparison.OrdinalIgnoreCase)
            && Valid(channelId, secret))
        {
            await AcceptAsync(tenant, GoogleCalendarOAuthClient.ProviderKey, [new CalendarNotification(channelId, secret)], http, scopes, ct);
        }

        return Results.StatusCode(StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> MicrosoftAsync(string tenant, HttpContext http, IPublicTenantScopes scopes, CancellationToken ct)
    {
        // Abonelik kurulurken Graph el sıkışması: veritabanına bakılmadan belirteç düz metin olarak geri yazılır.
        if (http.Request.Query.TryGetValue("validationToken", out var values))
        {
            string token = values.ToString();
            if (token.Length > MaxValidationTokenLength)
            {
                return Results.StatusCode(StatusCodes.Status400BadRequest);
            }

            http.Response.Headers.CacheControl = "no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.Text(token, "text/plain; charset=utf-8", Encoding.UTF8);
        }

        if (await ReadBodyAsync(http.Request, ct) is not { } body)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        List<CalendarNotification> notifications = Parse(body);
        if (notifications.Count > 0)
        {
            await AcceptAsync(tenant, MicrosoftCalendarOAuthClient.ProviderKey, notifications, http, scopes, ct);
        }

        return Results.StatusCode(StatusCodes.Status202Accepted);
    }

    private static async Task AcceptAsync(
        string tenant, string provider, IReadOnlyList<CalendarNotification> notifications, HttpContext http, IPublicTenantScopes scopes,
        CancellationToken ct)
    {
        // Adres yalnız firma kimliğini taşır; kısa ad kabul edilmez.
        if (!Guid.TryParseExact(tenant, "N", out _)
            || await scopes.OpenAsync(tenant, Identity, write: true, http.TraceIdentifier, ct) is not { } opened)
        {
            return;
        }

        await using var scope = opened;
        await scope.ServiceProvider.GetRequiredService<CalendarNotifications>().AcceptAsync(provider, notifications, ct);
    }

    private static bool Valid(string reference, string secret) =>
        reference.Length is > 0 and <= MaxReferenceLength && secret.Length is > 0 and <= MaxSecretLength;

    /// <summary>Gövde sınırı aşılırsa null.</summary>
    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.ContentLength > MaxBodyBytes)
        {
            return null;
        }

        var buffer = new byte[MaxBodyBytes + 1];
        int length = await request.Body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
        return length > MaxBodyBytes ? null : buffer[..length];
    }

    private static List<CalendarNotification> Parse(byte[] body)
    {
        var notifications = new List<CalendarNotification>();
        try
        {
            using JsonDocument document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("value", out JsonElement items) || items.ValueKind != JsonValueKind.Array)
            {
                return notifications;
            }

            foreach (JsonElement item in items.EnumerateArray().Take(MaxItems))
            {
                if (item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("subscriptionId", out JsonElement id) && id.ValueKind == JsonValueKind.String
                    && item.TryGetProperty("clientState", out JsonElement state) && state.ValueKind == JsonValueKind.String
                    && Valid(id.GetString()!, state.GetString()!))
                {
                    notifications.Add(new CalendarNotification(id.GetString()!, state.GetString()!));
                }
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            // Bozuk gövde yok sayılır.
            return [];
        }

        return notifications.Distinct().ToList();
    }
}
