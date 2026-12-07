using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Hosting;
using Modulix.Modules.Logistics.Lifecycle;
using Modulix.Shared.Logistics;

namespace Modulix.Modules.Logistics.Endpoints;

/// <summary>"logistics.tracking" kimliğinin izin çapası (herkese açık takip sayfası sistem adına çalışır); olay işlemez.</summary>
internal sealed class LogisticsTrackingAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Müşteri takip bağlantısı uçları. Oturumlu: sevkiyatın bağlantısını sorgula/üret/iptal et (<c>/api/logistics/shipments/{id}/tracking-link</c>).
/// Herkese açık: <c>POST /api/public/logistics-tracking/{tenant}/view</c>; kimlik doğrulama bağlantı belirtecine sahip olmaktır, belirteç gövdede taşınır,
/// hız ve gövde sınırı uygulanır, her ret aynı gövdeli 404'tür.
/// </summary>
internal static class LogisticsTrackingEndpoints
{
    public const string TrackingPolicy = "logistics-tracking";

    /// <summary>Takip sayfasının sistem kimliği: yalnızca sevkiyat okuma izni (<see cref="LogisticsTrackingAnchor"/>).</summary>
    public const string TrackingIdentity = "logistics.tracking";

    private const int BodyMaxBytes = 4 * 1024;

    /// <summary>Herkese açık takip hız sınırı (IP + tenant başına dakikada <c>LogisticsTrackingPublic:RateLimitPerMinute</c>, en az 2, varsayılan 30).</summary>
    public static IServiceCollection AddLogisticsTrackingRateLimit(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(TrackingPolicy, context =>
            {
                var permits = RateLimits.PerNode(context.RequestServices.GetRequiredService<IConfiguration>(), "LogisticsTrackingPublic:RateLimitPerMinute", 30, minimum: 2);
                return RateLimitPartition.GetFixedWindowLimiter(
                    $"logistics-tracking|{context.Connection.RemoteIpAddress}|{context.Request.RouteValues["tenant"]}",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
            });
        });

    /// <summary>Oturumlu uçlar; <paramref name="routes"/> host'un <c>/api/logistics</c> grubudur.</summary>
    public static void MapInternal(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/shipments/{id:guid}/tracking-link", async (Guid id, ITrackingLinks links, CancellationToken ct) =>
        {
            var result = await links.StatusAsync(id, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("Lojistik").RequirePermission(LogisticsModule.Permissions.ShipmentsRead);

        routes.MapPost("/shipments/{id:guid}/tracking-link", async (Guid id, HttpRequest http, ITrackingLinks links, CancellationToken ct) =>
        {
            // Gövde isteğe bağlıdır: gövdesiz çağrı bildirimsiz bağlantı üretir. Gövde parametresi olarak bağlanınca boş gövdeli istek uca ulaşmıyor,
            // bu yüzden JSON gövde varsa elle okunur.
            TrackingLinkIssueRequest? request = null;
            if (http.HasJsonContentType() && http.ContentLength is not 0)
            {
                try
                {
                    request = await http.ReadFromJsonAsync<TrackingLinkIssueRequest>(ct);
                }
                catch (System.Text.Json.JsonException)
                {
                    return Results.Problem(statusCode: StatusCodes.Status400BadRequest);
                }
            }

            var result = await links.IssueAsync(id, request?.NotifyEmail, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("Lojistik").RequirePermission(LogisticsModule.Permissions.ShipmentsWrite);

        routes.MapPut("/shipments/{id:guid}/tracking-link/notify", async (Guid id, TrackingNotifyRequest request, ITrackingLinks links, CancellationToken ct) =>
        {
            var result = await links.SetNotifyAsync(id, request.Email, ct);
            return result.IsSuccess ? Results.NoContent() : RecordProblems.ToProblem(result.Error!);
        }).WithTags("Lojistik").RequirePermission(LogisticsModule.Permissions.ShipmentsWrite);

        routes.MapDelete("/shipments/{id:guid}/tracking-link", async (Guid id, ITrackingLinks links, CancellationToken ct) =>
        {
            var result = await links.RevokeAsync(id, ct);
            return result.IsSuccess ? Results.NoContent() : RecordProblems.ToProblem(result.Error!);
        }).WithTags("Lojistik").RequirePermission(LogisticsModule.Permissions.ShipmentsWrite);
    }

    /// <summary><paramref name="routes"/> host tarafından oturumsuz <c>/api/public</c> grubu olarak gelir (ADR-0046).</summary>
    public static void MapPublic(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/logistics-tracking/{tenant}").WithTags("Lojistik müşteri takibi (herkese açık)");
        group.MapPost("/view", ViewAsync).RequireRateLimiting(TrackingPolicy);
    }

    private static async Task<IResult> ViewAsync(
        string tenant, TrackingViewRequest request, HttpContext http, IPublicTenantScopes scopes, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        http.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } sizeLimit)
        {
            sizeLimit.MaxRequestBodySize = BodyMaxBytes;
        }

        if (http.Request.ContentLength > BodyMaxBytes)
        {
            return LocalizedProblems.Problem(StatusCodes.Status413PayloadTooLarge, LogisticsMessages.Tracking.BodyTooLarge);
        }

        // Kapsam açılamazsa (bilinmeyen firma, işletimde değil, lisans yok) ve belirteç geçersizse aynı 404.
        if (await scopes.OpenAsync(tenant, TrackingIdentity, write: false, http.TraceIdentifier, ct) is not { } opened)
        {
            return Unknown();
        }

        await using var scope = opened;
        var view = await scope.ServiceProvider.GetRequiredService<ITrackingPortal>().ViewAsync(request.Token, ct);
        return view is null ? Unknown() : Results.Ok(view);
    }

    private static IResult Unknown() =>
        LocalizedProblems.Problem(StatusCodes.Status404NotFound, LogisticsMessages.Tracking.LinkInvalid);
}
