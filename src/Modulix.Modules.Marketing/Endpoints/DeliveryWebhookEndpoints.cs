using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Modulix.Core.Hosting;
using Modulix.Modules.Marketing.Delivery;

namespace Modulix.Modules.Marketing.Endpoints;

/// <summary>
/// İleti teslim olayı webhook'u (ADR-0060, dilim b): <c>POST /api/public/marketing/delivery/{provider}/events</c>. Oturumsuzdur; kimlik doğrulama HMAC-SHA256 imzasıdır
/// (<c>X-Modulix-Timestamp</c>, <c>X-Modulix-Signature</c>, <see cref="WebhookSignature"/>). Gizli anahtar yapılandırmadan gelir (<c>Marketing:Delivery:{Sağlayıcı}:WebhookSecret</c>);
/// yoksa uç o sağlayıcı için kapalıdır (404). Tenant, olayın <c>reference</c> alanından çözülür (<c>{tenant:N}.{rastgele}</c>) ve istek "marketing.delivery-webhook" sistem
/// kimliğiyle kendi tenant kapsamında çalışır. Kalıcı geri dönüş, şikâyet ve geçersiz adres çekirdekte engele çevrilir; tekrar güvenlidir (aynı engel yeniden açılmaz).
/// Hız sınırı ve 16 KB gövde sınırı uygulanır; hata yanıtları tek tiptir.
/// </summary>
internal static class DeliveryWebhookEndpoints
{
    public const string WebhookPolicy = "marketing-delivery-webhook";
    public const int MaxWebhookBytes = 16 * 1024;
    public const string WebhookIdentity = "marketing.delivery-webhook";
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public static void AddDeliveryWebhookRateLimit(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(WebhookPolicy, context =>
            {
                var permits = RateLimits.PerNode(context.RequestServices.GetRequiredService<IConfiguration>(), "Marketing:Delivery:RateLimitPerMinute", 600, minimum: 2);
                return RateLimitPartition.GetFixedWindowLimiter(
                    $"delivery-webhook|{context.Connection.RemoteIpAddress}|{context.Request.RouteValues["provider"]}",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
            });
        });

    public static void MapPublic(IEndpointRouteBuilder routes) =>
        routes.MapPost("/marketing/delivery/{provider}/events", WebhookAsync)
            .RequireRateLimiting(WebhookPolicy).WithTags("Pazarlama teslim olayı webhook (herkese açık, imzalı)");

    private static async Task<IResult> WebhookAsync(
        string provider, HttpContext http, IConfiguration configuration, IPublicTenantScopes scopes, TimeProvider time, ILogger<IDeliveryEvents> log, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxWebhookBytes;
        }

        if (http.Request.ContentLength > MaxWebhookBytes)
        {
            return LocalizedProblems.Problem(StatusCodes.Status413PayloadTooLarge, MarketingMessages.Endpoint.BodyTooLarge);
        }

        // Yalnızca gizli anahtarı yapılandırılmış sağlayıcı için açıktır; bilinmeyen ve yapılandırılmamış sağlayıcı aynı yanıtı alır.
        var name = provider.Trim().ToLowerInvariant();
        var secret = name.Length == 0 ? null : configuration[$"Marketing:Delivery:{char.ToUpperInvariant(name[0])}{name[1..]}:WebhookSecret"];
        if (string.IsNullOrWhiteSpace(secret))
        {
            return Results.NotFound();
        }

        using var buffer = new MemoryStream();
        await http.Request.Body.CopyToAsync(buffer, ct);
        var body = buffer.ToArray();
        if (body.Length > MaxWebhookBytes)
        {
            return LocalizedProblems.Problem(StatusCodes.Status413PayloadTooLarge, MarketingMessages.Endpoint.BodyTooLarge);
        }

        var (valid, failure) = WebhookSignature.Verify(secret, http.Request.Headers["X-Modulix-Timestamp"].ToString(), http.Request.Headers["X-Modulix-Signature"].ToString(), body, time.GetUtcNow());
        if (!valid)
        {
            log.LogWarning("Teslim olayı webhook'u reddedildi ({Provider}): {Reason}", name, failure);
            return LocalizedProblems.Problem(StatusCodes.Status401Unauthorized, MarketingMessages.Endpoint.SignatureInvalid);
        }

        WebhookBody? payload;
        try
        {
            payload = JsonSerializer.Deserialize<WebhookBody>(body, Json);
        }
        catch (JsonException)
        {
            payload = null;
        }

        if (payload is null || string.IsNullOrWhiteSpace(payload.Reference) || !TryTenantOf(payload.Reference, out var tenantId))
        {
            return LocalizedProblems.Problem(StatusCodes.Status400BadRequest, MarketingMessages.Endpoint.EventInvalid);
        }

        // Erişime açık olmayan firma ve yazılabilir olmayan modül aynı yanıtı alır.
        if (await scopes.OpenAsync(tenantId.ToString("N"), WebhookIdentity, write: true, http.TraceIdentifier, ct) is not { } opened)
        {
            return Results.NotFound();
        }

        await using var scope = opened;
        var applied = await scope.ServiceProvider.GetRequiredService<IDeliveryEvents>().ApplyAsync(
            new DeliveryEventInput(payload.Type ?? string.Empty, payload.Channel ?? string.Empty, payload.Address ?? string.Empty, payload.Note), ct);
        return applied ? Results.Ok(new DeliveryWebhookResult(true)) : LocalizedProblems.Problem(StatusCodes.Status400BadRequest, MarketingMessages.Endpoint.EventInvalid);
    }

    /// <summary>Referans <c>{tenant:N}.{rastgele}</c> biçimindedir: ilk parça tenant kimliğidir (gizli değil; kimlik doğrulama imzadadır).</summary>
    internal static bool TryTenantOf(string reference, out Guid tenantId)
    {
        tenantId = Guid.Empty;
        var dot = reference.IndexOf('.');
        return dot == 32 && Guid.TryParseExact(reference[..dot], "N", out tenantId);
    }

    private sealed record WebhookBody(string? Type, string? Channel, string? Address, string? Reference, string? Note);

    public sealed record DeliveryWebhookResult(bool Applied);
}
