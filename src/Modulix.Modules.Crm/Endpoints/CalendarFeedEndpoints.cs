using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Activities;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Takvim aboneliği (ICS) oturumlu uçları: <c>/api/crm/calendar-feed</c>. Kullanıcı yalnız kendi bağlantısını görür, üretir ve iptal eder;
/// adres yalnız üretme yanıtında döner.
/// </summary>
internal static class CalendarFeedEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        crm.MapGet("/calendar-feed", async (ICalendarFeeds feeds, CancellationToken ct) =>
        {
            var result = await feeds.StatusAsync(ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("CRM").RequirePermission(CrmModule.Permissions.ActivitiesRead);

        crm.MapPost("/calendar-feed", async (HttpContext http, ICalendarFeeds feeds, CancellationToken ct) =>
        {
            var result = await feeds.IssueAsync(PublicUrl.Resolve(http), ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).WithTags("CRM").RequirePermission(CrmModule.Permissions.ActivitiesRead);

        crm.MapDelete("/calendar-feed", async (ICalendarFeeds feeds, CancellationToken ct) =>
        {
            var result = await feeds.RevokeAsync(ct);
            return result.IsSuccess ? Results.NoContent() : RecordProblems.ToProblem(result.Error!);
        }).WithTags("CRM").RequirePermission(CrmModule.Permissions.ActivitiesRead);
    }
}
