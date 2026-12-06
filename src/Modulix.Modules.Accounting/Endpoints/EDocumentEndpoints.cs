using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Accounting.EDocuments;
using Modulix.Shared.Accounting;
using Modulix.Shared.Records;

namespace Modulix.Modules.Accounting.Endpoints;

/// <summary>
/// e-belge uç noktaları (/api/accounting/e-documents/..., dilim 7). e-belge ve e-belge ayarı kayıtları genel kayıt uçlarından okunur
/// (<c>/api/records/accounting.e-document</c>, <c>accounting.e-document-profile</c>); burada iş akışı (gönder, yeniden dene, iptal), yazmayan
/// gönderim önizlemesi, UBL indirme ve sağlayıcı listesi vardır. Şirket, kapsam ve bölüm serviste boru hattıyla denetlenir.
/// </summary>
internal static class EDocumentEndpoints
{
    public static void MapEndpoints(IEndpointRouteBuilder routes)
    {
        RouteGroupBuilder group = routes.MapGroup("/e-documents").WithTags("Muhasebe e-Belge");

        group.MapPost("/send", async (SendEDocumentRequest request, IEDocumentWorkflow workflow, CancellationToken ct) =>
        {
            RecordResult<RecordData> result = await workflow.SendAsync(request, ct);
            return result.IsSuccess
                ? Results.Created($"/api/records/{AccountingModule.Entities.EDocument}/{result.Value!.Id}", ToResponse(result.Value))
                : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(AccountingModule.Permissions.EDocumentsSend);

        // Önizleme yazmaz (salt okunur lisansta da çalışır): alıcının mükellef sorgusu, belge türü ve varsa eksikler.
        group.MapPost("/send/preview", async (SendEDocumentRequest request, IEDocumentWorkflow workflow, CancellationToken ct) =>
        {
            RecordResult<EDocumentPreviewDto> result = await workflow.PreviewAsync(request, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(AccountingModule.Permissions.EDocumentsSend);

        group.MapPost("/{id:guid}/retry", async (Guid id, EDocumentActionRequest request, IEDocumentWorkflow workflow, CancellationToken ct) =>
            ToResult(await workflow.RetryAsync(id, request.Version, ct))).RequirePermission(AccountingModule.Permissions.EDocumentsSend);

        group.MapPost("/{id:guid}/cancel", async (Guid id, CancelEDocumentRequest request, IEDocumentWorkflow workflow, CancellationToken ct) =>
            ToResult(await workflow.CancelAsync(id, request.Version, request.Reason, ct))).RequirePermission(AccountingModule.Permissions.EDocumentsCancel);

        group.MapGet("/{id:guid}/xml", async (Guid id, IEDocumentWorkflow workflow, CancellationToken ct) =>
        {
            RecordResult<EDocumentXml> result = await workflow.GetXmlAsync(id, ct);
            return result.IsSuccess
                ? Results.File(Encoding.UTF8.GetBytes(result.Value!.Xml), "application/xml; charset=utf-8", result.Value.Number + ".xml")
                : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(AccountingModule.Permissions.EDocumentsRead);

        group.MapGet("/providers", (IEDocumentProviders providers) =>
                Results.Ok(providers.All.Select(p => new EDocumentProviderDto(p.Name, p.DisplayName, p.IsSimulation)).ToList()))
            .RequirePermission(AccountingModule.Permissions.EDocumentsRead);
    }

    private static IResult ToResult(RecordResult<RecordData> result) =>
        result.IsSuccess ? Results.Ok(ToResponse(result.Value!)) : RecordProblems.ToProblem(result.Error!);

    private static RecordResponse ToResponse(RecordData data) => new(data.EntityKey, data.Id, data.Version, data.Values);
}
