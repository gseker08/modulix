using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Contracts.Sales;
using Modulix.Modules.Marketing.Campaigns;
using Modulix.Modules.Marketing.Domain;
using Modulix.Modules.Marketing.Distribution;
using Modulix.Modules.Marketing.Audiences;
using Modulix.Shared.Marketing;

namespace Modulix.Modules.Marketing.Endpoints;

/// <summary>
/// Kampanya uç noktaları (/api/marketing/campaigns...; ADR-0025, dilim 4). Kampanya, hedef kitle girdisi ve dondurulmuş kitle kayıt boru hattından geçer.
/// Önizleme hiçbir şey yazmaz; dondurma değişmez bir kayıt yazar ve kampanyayı arşivlenmiş durumda reddeder. Alıcı listesi ayrıca alıcı görüntüleme
/// izni ister. Sayılar çağıranın veri kapsamı ve alan yetkisiyle hesaplanır; uygunluk her zaman çekirdeğin iletişim tercihinden gelir.
/// </summary>
internal static class CampaignEndpoints
{
    private const string Prefix = "/api/marketing";

    public static void MapCampaignEndpoints(RouteGroupBuilder group)
    {
        ResourceEndpoints.MapResource<CampaignDto, SaveCampaignRequest>(group, Prefix, "campaigns", MarketingModule.Entities.Campaign,
            MarketingModule.Permissions.CampaignsRead, MarketingModule.Permissions.CampaignsWrite);
        ResourceEndpoints.MapResource<CampaignAudienceEntryDto, SaveCampaignAudienceEntryRequest>(group, Prefix, "campaign-audience", MarketingModule.Entities.CampaignAudience,
            MarketingModule.Permissions.CampaignsRead, MarketingModule.Permissions.CampaignsWrite);
        ResourceEndpoints.MapResource<CampaignProductDto, SaveCampaignProductRequest>(group, Prefix, "campaign-products", MarketingModule.Entities.CampaignProduct,
            MarketingModule.Permissions.CampaignsRead, MarketingModule.Permissions.CampaignsWrite);
        ResourceEndpoints.MapResource<CampaignDocumentDto, SaveCampaignDocumentRequest>(group, Prefix, "campaign-documents", MarketingModule.Entities.CampaignDocument,
            MarketingModule.Permissions.CampaignsRead, MarketingModule.Permissions.CampaignsWrite);
        ResourceEndpoints.MapResource<AudienceSnapshotDto, SaveAudienceSnapshotRequest>(group, Prefix, "audience-snapshots", MarketingModule.Entities.AudienceSnapshot,
            MarketingModule.Permissions.CampaignsRead, MarketingModule.Permissions.CampaignsAudience);

        ResourceEndpoints.MapResource<CampaignTaskDto, SaveCampaignTaskRequest>(group, Prefix, "campaign-tasks", MarketingModule.Entities.CampaignTask,
            MarketingModule.Permissions.CampaignTasksRead, MarketingModule.Permissions.CampaignTasksWrite);
        ResourceEndpoints.MapResource<CampaignActivityDto, SaveCampaignActivityRequest>(group, Prefix, "campaign-activities", MarketingModule.Entities.CampaignActivity,
            MarketingModule.Permissions.CampaignActivitiesRead, MarketingModule.Permissions.CampaignActivitiesWrite);

        // Dağıtım: izinler serviste (write + recipients.read) denetlenir; uç yazma iznini de ister. Önizleme hiçbir şey yazmaz.
        group.MapPost("/campaign-activities/{id:guid}/distribute/preview", async (Guid id, HttpRequest http, ICampaignActivityDistributor distributor, CancellationToken ct) =>
        {
            var body = await ReadDistributeAsync(http, ct);
            if (!body.Valid)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest);
            }

            var result = await distributor.PreviewAsync(id, body.Request, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignActivitiesWrite);

        group.MapPost("/campaign-activities/{id:guid}/distribute", async (Guid id, HttpRequest http, ICampaignActivityDistributor distributor, CancellationToken ct) =>
        {
            var body = await ReadDistributeAsync(http, ct);
            if (!body.Valid)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest);
            }

            var result = await distributor.DistributeAsync(id, body.Request, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignActivitiesWrite);

        group.MapGet("/campaign-activities/{id:guid}/results", async (Guid id, int? page, int? pageSize, ICampaignActivityResults results, CancellationToken ct) =>
        {
            var result = await results.ListAsync(id, page ?? 1, pageSize ?? 25, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignActivitiesRead);

        group.MapPost("/campaign-activities/{id:guid}/close/preview", async (Guid id, ICampaignActivityCloser closer, CancellationToken ct) =>
        {
            var result = await closer.PreviewAsync(id, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignActivitiesWrite);

        group.MapPost("/campaign-activities/{id:guid}/close", async (Guid id, CloseCampaignActivityRequest request, ICampaignActivityCloser closer, CancellationToken ct) =>
        {
            var result = await closer.CloseAsync(id, request, ct);
            return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<CampaignActivityDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignActivitiesWrite);

        RunEndpoints.MapRunEndpoints(group);
        ResponseEndpoints.MapResponseEndpoints(group);
        ReportEndpoints.MapReportEndpoints(group);

        var campaigns = group.MapGroup("/campaigns");

        // Bağlı ürün, belge ve fiyat listesi etiketleri tek yanıtta; ad ve kod CRM'den çağıranın yetkisiyle çözülür.
        campaigns.MapGet("/{id:guid}/references", async (Guid id, IRecordPipeline pipeline, ICampaignReferences references, CancellationToken ct) =>
        {
            var campaign = await pipeline.GetAsync(new RecordRef(MarketingModule.Entities.Campaign, id), ct);
            if (!campaign.IsSuccess)
            {
                return RecordProblems.ToProblem(campaign.Error!);
            }

            var products = await LinksAsync(pipeline, references, MarketingModule.Entities.CampaignProduct, "productId", CampaignReferenceKind.Product, CampaignProduct.MaxPerCampaign, id, ct);
            if (!products.IsSuccess)
            {
                return RecordProblems.ToProblem(products.Error!);
            }

            var documents = await LinksAsync(pipeline, references, MarketingModule.Entities.CampaignDocument, "salesDocumentId", CampaignReferenceKind.SalesDocument, CampaignDocument.MaxPerCampaign, id, ct);
            if (!documents.IsSuccess)
            {
                return RecordProblems.ToProblem(documents.Error!);
            }

            CampaignReferenceDto? priceList = null;
            if (Guid.TryParse(campaign.Value!.Values["priceListId"]?.GetValue<string>(), out var priceListId))
            {
                var resolved = (await references.ResolveAsync(CampaignReferenceKind.PriceList, [priceListId], ct)).Single();
                priceList = new CampaignReferenceDto(null, resolved.Id, resolved.Label, resolved.Code, resolved.State.ToString());
            }

            return Results.Ok(new CampaignReferencesDto(products.Value!, documents.Value!, priceList));
        }).RequirePermission(MarketingModule.Permissions.CampaignsRead);

        campaigns.MapPost("/{id:guid}/audience/preview", async (Guid id, ICampaignAudience audience, CancellationToken ct) =>
        {
            var result = await audience.PreviewAsync(id, ct);
            return result.IsSuccess ? Results.Ok(ToDto(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignsRead);

        campaigns.MapPost("/{id:guid}/audience/snapshot", async (Guid id, ICampaignAudience audience, CancellationToken ct) =>
        {
            var result = await audience.SnapshotAsync(id, ct);
            return result.IsSuccess
                ? Results.Created($"{Prefix}/audience-snapshots/{result.Value!.Id}", ResourceEndpoints.ToDto<AudienceSnapshotDto>(result.Value))
                : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignsAudience);

        // Kopya (normal kampanya ya da şablondan); kaynak çağıranın okuma kapsamında olmalıdır.
        campaigns.MapPost("/{id:guid}/copy", async (Guid id, CopyCampaignRequest request, ICampaignCopy copy, CancellationToken ct) =>
        {
            var result = await copy.CopyAsync(id, request, ct);
            return result.IsSuccess
                ? Results.Created($"{Prefix}/campaigns/{result.Value!.Id}", result.Value)
                : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignsWrite);

        // Durum geçişi: açık durumlar arasında serbest; arşiv ve geri alma ayrı uçlardır.
        campaigns.MapPost("/{id:guid}/template", async (Guid id, CampaignTemplateRequest r, ICampaignAudience audience, CancellationToken ct) =>
        {
            if (r.IsTemplate is not { } isTemplate)
            {
                return Results.Problem(statusCode: StatusCodes.Status400BadRequest);
            }

            var result = await audience.SetTemplateAsync(id, isTemplate, r.Version, ct);
            return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<CampaignDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignsWrite);

        campaigns.MapPost("/{id:guid}/status", async (Guid id, CampaignStatusRequest r, ICampaignAudience audience, CancellationToken ct) =>
        {
            var result = await audience.SetStatusAsync(id, r.Status, r.Version, ct);
            return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<CampaignDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignsWrite);

        campaigns.MapPost("/{id:guid}/archive", async (Guid id, SegmentActionRequest r, ICampaignAudience audience, CancellationToken ct) =>
        {
            var result = await audience.ArchiveAsync(id, r.Version, ct);
            return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<CampaignDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignsAudience);

        campaigns.MapPost("/{id:guid}/restore", async (Guid id, SegmentActionRequest r, ICampaignAudience audience, CancellationToken ct) =>
        {
            var result = await audience.RestoreAsync(id, r.Version, ct);
            return result.IsSuccess ? Results.Ok(ResourceEndpoints.ToDto<CampaignDto>(result.Value!)) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignsAudience);

        group.MapGet("/audience-snapshots/{id:guid}/recipients", async (Guid id, string? status, string? code, int? page, int? pageSize, ICampaignAudience audience, CancellationToken ct) =>
        {
            var result = await audience.RecipientsAsync(id, status, code, page ?? 1, pageSize ?? 25, ct);
            return result.IsSuccess
                ? Results.Ok(new AudienceRecipientsPageDto(
                    [.. result.Value!.Items.Select(r => new AudienceRecipientDto(r.TargetId, r.Label, r.PersonId, r.Status, r.Code))],
                    result.Value.Page, result.Value.PageSize, result.Value.TotalCount))
                : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(MarketingModule.Permissions.CampaignsRead);
    }

    private static async Task<RecordResult<IReadOnlyList<CampaignReferenceDto>>> LinksAsync(
        IRecordPipeline pipeline, ICampaignReferences references, string entity, string field, CampaignReferenceKind kind, int limit, Guid campaignId, CancellationToken ct)
    {
        var filters = new Dictionary<string, string> { ["campaignId"] = campaignId.ToString() };
        var page = await pipeline.QueryAsync(new RecordQuery(entity, 1, limit, null, filters), ct);
        if (!page.IsSuccess)
        {
            return RecordResult<IReadOnlyList<CampaignReferenceDto>>.Fail(page.Error!);
        }

        var links = page.Value!.Items.Select(i => (LinkId: i.Id, TargetId: Guid.Parse(i.Values[field]!.GetValue<string>()))).ToList();
        var resolved = (await references.ResolveAsync(kind, [.. links.Select(l => l.TargetId)], ct)).ToDictionary(r => r.Id);
        return RecordResult<IReadOnlyList<CampaignReferenceDto>>.Ok(
            [.. links.Select(l => resolved[l.TargetId]).Zip(links, (r, l) => new CampaignReferenceDto(l.LinkId, r.Id, r.Label, r.Code, r.State.ToString()))]);
    }

    /// <summary>Gövde isteğe bağlıdır. Gövde parametresi olarak bağlanınca gövdesiz istek uca ulaşmadığı için JSON gövde varsa elle okunur.</summary>
    private static async Task<(bool Valid, DistributeRequest? Request)> ReadDistributeAsync(HttpRequest http, CancellationToken ct)
    {
        if (!http.HasJsonContentType() || http.ContentLength is 0)
        {
            return (true, null);
        }

        try
        {
            return (true, await http.ReadFromJsonAsync<DistributeRequest>(ct));
        }
        catch (JsonException)
        {
            return (false, null);
        }
    }

    private static AudiencePreviewDto ToDto(AudiencePreview preview) => new(
        new AudienceSummaryDto(
            preview.Summary.Targets, preview.Summary.ResolvedTargets, preview.Summary.Persons, preview.Summary.UniqueAddresses, preview.Summary.Eligible,
            preview.Summary.Excluded, preview.Summary.Exclusions, preview.Summary.Unresolved),
        [.. preview.Sources.Select(s => new AudienceSourceDto(s.SegmentId, s.Name, s.Mode, s.Count))]);
}
