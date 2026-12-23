using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Records;
using Modulix.Shared.Crm;
using Modulix.Shared.Records;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Hızlı kampanya uçları. Okuma (/api/crm/quick-campaigns, /{id}, /api/crm/quick-campaign-targets?quickCampaignId=) <c>crm.quick-campaigns.read</c>;
/// çalıştırma (POST /api/crm/quick-campaigns) <c>crm.quick-campaigns.run</c> ister. Genel CRUD yazma/silme ucu yoktur: kampanya yalnızca
/// çalıştırıcıyla oluşur ve değişmez. Runner ek olarak <c>crm.activities.write</c> (ve user kipinde <c>crm.activities.assign</c>) denetler.
/// </summary>
internal static class QuickCampaignEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        RouteGroupBuilder campaigns = crm.MapGroup("/quick-campaigns");
        campaigns.MapGet("", (int? page, int? pageSize, string? search, HttpRequest http, IRecordPipeline pipeline, CancellationToken ct) =>
            ListAsync<QuickCampaignDto>(CrmModule.Entities.QuickCampaign, page, pageSize, search, http, pipeline, ct))
            .RequirePermission(CrmModule.Permissions.QuickCampaignsRead);
        campaigns.MapGet("/{id:guid}", async (Guid id, IRecordPipeline pipeline, CancellationToken ct) =>
        {
            RecordResult<RecordData> result = await pipeline.GetAsync(new RecordRef(CrmModule.Entities.QuickCampaign, id), ct);
            return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<QuickCampaignDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.QuickCampaignsRead).AuditsRecordView(CrmModule.Entities.QuickCampaign);
        campaigns.MapPost("", async (RunQuickCampaignRequest request, QuickCampaignRunner runner, CancellationToken ct) =>
        {
            RecordResult<QuickCampaignResultDto> result = await runner.RunAsync(request, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.QuickCampaignsRun);

        // Segment (ortak kimlik) hedeflerini CRM kimliklerine çevirir; yazmaz, kayıt okuma izni ve kapsamı uygulanır.
        campaigns.MapPost("/map-shared-targets", async (MapSharedTargetsRequest request, QuickCampaignTargetMapper mapper, CancellationToken ct) =>
        {
            RecordResult<MapSharedTargetsResult> result = await mapper.MapAsync(request, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.QuickCampaignsRun);

        crm.MapGet("/quick-campaign-targets", (int? page, int? pageSize, string? search, HttpRequest http, IRecordPipeline pipeline, CancellationToken ct) =>
            ListAsync<QuickCampaignTargetDto>(CrmModule.Entities.QuickCampaignTarget, page, pageSize, search, http, pipeline, ct))
            .RequirePermission(CrmModule.Permissions.QuickCampaignsRead);
    }

    private static async Task<IResult> ListAsync<TDto>(
        string entityKey, int? page, int? pageSize, string? search, HttpRequest http, IRecordPipeline pipeline, CancellationToken ct)
    {
        RecordResult<RecordPage> result = await pipeline.QueryAsync(
            new RecordQuery(entityKey, page ?? 1, pageSize ?? 50, search, RecordRequests.FiltersFrom(http)), ct);
        return result.IsSuccess
            ? Results.Ok(new PagedResult<TDto>(
                result.Value!.Items.Select(ResourceEndpoints.ToDto<TDto>).ToList(), result.Value.Page, result.Value.PageSize, result.Value.TotalCount))
            : RecordProblems.ToProblem(result.Error!);
    }
}
