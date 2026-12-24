using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Activities;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Takvim eşitleme bağlantısı uçları: <c>/api/crm/calendar-sync</c> (hepsi oturumlu). Sağlayıcıdan dönüş API'ye değil arayüz sayfasınadır
/// (oturum çerezi SameSite=Strict); sayfa kodu ve durumu <c>complete</c> ucuna yollar.
/// </summary>
internal static class CalendarSyncEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        crm.MapGet("/calendar-sync", async (ICalendarConnections connections, CancellationToken ct) =>
        {
            var result = await connections.StatusAsync(ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("CRM").RequirePermission(CrmModule.Permissions.ActivitiesRead);

        crm.MapPost("/calendar-sync/connect/google", async (HttpContext http, ICalendarConnections connections, CancellationToken ct) =>
        {
            var result = await connections.BeginAsync(GoogleCalendarOAuthClient.ProviderKey, PublicUrl.Resolve(http), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("CRM").RequirePermission(CrmModule.Permissions.ActivitiesRead);

        crm.MapPost("/calendar-sync/connect/google/complete",
            async (HttpContext http, CompleteCalendarSyncRequest request, ICalendarConnections connections, CancellationToken ct) =>
            {
                var result = await connections.CompleteAsync(
                    GoogleCalendarOAuthClient.ProviderKey, PublicUrl.Resolve(http), request.Code, request.State, ct);
                return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
            }).WithTags("CRM").RequirePermission(CrmModule.Permissions.ActivitiesRead);

        crm.MapPost("/calendar-sync/connect/microsoft", async (HttpContext http, ICalendarConnections connections, CancellationToken ct) =>
        {
            var result = await connections.BeginAsync(MicrosoftCalendarOAuthClient.ProviderKey, PublicUrl.Resolve(http), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("CRM").RequirePermission(CrmModule.Permissions.ActivitiesRead);

        // Ortak tamamlama ucu: sağlayıcı korunan durumdan okunur.
        crm.MapPost("/calendar-sync/connect/complete",
            async (HttpContext http, CompleteCalendarSyncRequest request, ICalendarConnections connections, CancellationToken ct) =>
            {
                var result = await connections.CompleteAsync(null, PublicUrl.Resolve(http), request.Code, request.State, ct);
                return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
            }).WithTags("CRM").RequirePermission(CrmModule.Permissions.ActivitiesRead);

        crm.MapDelete("/calendar-sync", async (ICalendarConnections connections, CancellationToken ct) =>
        {
            var result = await connections.DisconnectAsync(ct);
            return result.IsSuccess ? Results.NoContent() : RecordProblems.ToProblem(result.Error!);
        }).WithTags("CRM").RequirePermission(CrmModule.Permissions.ActivitiesRead);
    }
}
