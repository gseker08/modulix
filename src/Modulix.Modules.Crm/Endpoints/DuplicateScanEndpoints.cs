using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Records;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Toplu mükerrer taraması uçları (ADR-0013 eki): <c>/api/crm/duplicate-scans</c> ve <c>/duplicate-dismissals</c>. Başlatma, silme ve "mükerrer değil"
/// işaretleme <c>crm.duplicate-scans.run</c>; sonuç okuma <c>run</c> ya da <c>read</c>, CSV dışa aktarma yalnızca <c>crm.duplicate-scans.read</c> (yalnızca çalıştırma izni olan
/// kullanıcı kendi taramasını okur, kayıt deposunda uygulanır). Kayıt kapsamı ve alan yetkisi serviste çağıranın yetkisiyle uygulanır.
/// </summary>
internal static class DuplicateScanEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        crm.MapPost("/duplicate-scans", async (RunDuplicateScanRequest request, DuplicateScanService service, CancellationToken ct) =>
            ToResult(await service.RunAsync(request, ct))).RequirePermission(CrmModule.Permissions.DuplicateScansRun);

        crm.MapGet("/duplicate-scans", async (string? entityType, DuplicateScanService service, CancellationToken ct) =>
            ToResult(await service.ListAsync(entityType, ct)))
            .RequireAnyPermission(CrmModule.Permissions.DuplicateScansRun, CrmModule.Permissions.DuplicateScansRead);

        crm.MapGet("/duplicate-scans/{id:guid}", async (Guid id, int? page, int? pageSize, DuplicateScanService service, CancellationToken ct) =>
            ToResult(await service.GetAsync(id, page, pageSize, ct)))
            .RequireAnyPermission(CrmModule.Permissions.DuplicateScansRun, CrmModule.Permissions.DuplicateScansRead);

        crm.MapDelete("/duplicate-scans/{id:guid}", async (Guid id, DuplicateScanService service, CancellationToken ct) =>
        {
            RecordResult<bool> result = await service.DeleteAsync(id, ct);
            return result.IsSuccess ? Results.NoContent() : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.DuplicateScansRun);

        crm.MapPost("/duplicate-scans/{id:guid}/groups/{position:int}/dismiss", async (Guid id, int position, DuplicateScanService service, CancellationToken ct) =>
            ToResult(await service.DismissGroupAsync(id, position, ct))).RequirePermission(CrmModule.Permissions.DuplicateScansRun);

        crm.MapGet("/duplicate-scans/{id:guid}/export.csv", async (Guid id, DuplicateScanService service, IRecordExportAudit exportAudit, CancellationToken ct) =>
        {
            RecordResult<DuplicateScanExport> result = await service.ExportAsync(id, ct);
            if (!result.IsSuccess)
            {
                return RecordProblems.ToProblem(result.Error!);
            }

            // Kişisel veri çıkışı denetim kaydına yazılır (kim, hangi tür, kaç satır).
            await exportAudit.RecordAsync(CrmModule.Entities.DuplicateScan, result.Value!.Rows,
                new Dictionary<string, string> { ["scanId"] = id.ToString(), ["entityType"] = result.Value.EntityType }, null, ct);
            return Results.File(result.Value.Content, "text/csv; charset=utf-8", $"mukerrer-{result.Value.EntityType}.csv");
        }).RequirePermission(CrmModule.Permissions.DuplicateScansRead);

        crm.MapGet("/duplicate-dismissals", async (string? entityType, DuplicateScanService service, CancellationToken ct) =>
            ToResult(await service.ListDismissalsAsync(entityType, ct)))
            .RequireAnyPermission(CrmModule.Permissions.DuplicateScansRun, CrmModule.Permissions.DuplicateScansRead);

        crm.MapDelete("/duplicate-dismissals/{id:guid}", async (Guid id, DuplicateScanService service, CancellationToken ct) =>
        {
            RecordResult<bool> result = await service.UndoDismissalAsync(id, ct);
            return result.IsSuccess ? Results.NoContent() : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.DuplicateScansRun);
    }

    private static IResult ToResult<T>(RecordResult<T> result) =>
        result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
}
