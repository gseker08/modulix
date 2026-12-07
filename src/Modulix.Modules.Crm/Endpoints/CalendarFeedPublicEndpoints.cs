using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Activities;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>"crm.calendar-feed" kimliğinin izin çapası (herkese açık takvim akışı sistem adına çalışır); olay işlemez.</summary>
internal sealed class CalendarFeedAnchor : IEventSubscriber
{
    public Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>
/// Takvim aboneliği herkese açık ucu: <c>GET /api/public/crm-calendar/{tenant}/{belirteç}.ics</c>. Kimlik doğrulama bağlantı belirtecine sahip olmaktır
/// (harici takvim uygulamaları başlık gönderemediği için belirteç yoldadır; parola gibi saklanmalıdır). Hız sınırı (IP + tenant) uygulanır, her ret
/// gövdesiz aynı 404'tür, yanıt önbelleğe alınmaz.
/// </summary>
internal static class CalendarFeedPublicEndpoints
{
    public const string Policy = "crm-calendar-public";

    /// <summary>Takvim akışının sistem kimliği: yalnızca aktivite okuma izni (<see cref="CalendarFeedAnchor"/>).</summary>
    public const string Identity = "crm.calendar-feed";

    private const string Extension = ".ics";

    /// <summary>IP + tenant başına dakikada <c>CrmCalendarPublic:RateLimitPerMinute</c> (en az 2, varsayılan 30).</summary>
    public static IServiceCollection AddCalendarFeedRateLimit(this IServiceCollection services) =>
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(Policy, context =>
            {
                int permits = RateLimits.PerNode(context.RequestServices.GetRequiredService<IConfiguration>(), "CrmCalendarPublic:RateLimitPerMinute", 30, minimum: 2);
                return RateLimitPartition.GetFixedWindowLimiter(
                    $"crm-calendar|{context.Connection.RemoteIpAddress}|{context.Request.RouteValues["tenant"]}",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = permits, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
            });
        });

    /// <summary><paramref name="routes"/> host tarafından oturumsuz <c>/api/public</c> grubu olarak gelir (ADR-0046).</summary>
    public static void MapPublic(IEndpointRouteBuilder routes) =>
        routes.MapGet("/crm-calendar/{tenant}/{file}", FeedAsync).WithTags("CRM takvim aboneliği (herkese açık)").RequireRateLimiting(Policy);

    private static async Task<IResult> FeedAsync(string tenant, string file, HttpContext http, IPublicTenantScopes scopes, CancellationToken ct)
    {
        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers["Referrer-Policy"] = "no-referrer";
        http.Response.Headers["X-Robots-Tag"] = "noindex, nofollow";
        if (!file.EndsWith(Extension, StringComparison.OrdinalIgnoreCase))
        {
            return Results.NotFound();
        }

        // Kapsam açılamazsa (bilinmeyen firma, işletimde değil, lisans yok) ve belirteç geçersizse aynı gövdesiz 404.
        if (await scopes.OpenAsync(tenant, Identity, write: false, http.TraceIdentifier, ct) is not { } opened)
        {
            return Results.NotFound();
        }

        await using var scope = opened;
        string? ics = await scope.ServiceProvider.GetRequiredService<ICalendarFeedReader>()
            .RenderAsync(file[..^Extension.Length], PublicUrl.Resolve(http), ct);
        return ics is null ? Results.NotFound() : Results.Text(ics, "text/calendar; charset=utf-8");
    }
}
