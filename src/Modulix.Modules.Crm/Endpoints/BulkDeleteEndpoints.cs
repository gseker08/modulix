using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Crm.Records;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Endpoints;

/// <summary>
/// Toplu silme uçları (ADR-0072 uzantısı): <c>/api/crm/bulk-deletes</c>. Önizleme, oluşturma, çalıştırma, durdurma ve silme <c>crm.bulk-deletes.run</c>;
/// okuma <c>run</c> ya da <c>read</c> ister (yalnızca çalıştırma izni olan kullanıcı kendi işlerini görür, kayıt deposunda uygulanır). Kayıt türünün silme izni,
/// kayıt kapsamı ve alan yetkisi serviste çağıranın yetkisiyle uygulanır. Önizleme kayıt yazmaz (yol <c>/preview</c> ile biter).
/// </summary>
internal static class BulkDeleteEndpoints
{
    public static void Map(RouteGroupBuilder crm)
    {
        crm.MapGet("/bulk-deletes", async (string? tab, string? search, int? page, int? pageSize, BulkDeleteService service, CancellationToken ct) =>
            ToResult(await service.ListAsync(tab, search, page, pageSize, ct)))
            .RequireAnyPermission(CrmModule.Permissions.BulkDeletesRun, CrmModule.Permissions.BulkDeletesRead);

        crm.MapGet("/bulk-deletes/{id:guid}", async (Guid id, BulkDeleteService service, CancellationToken ct) =>
            ToResult(await service.GetAsync(id, ct)))
            .RequireAnyPermission(CrmModule.Permissions.BulkDeletesRun, CrmModule.Permissions.BulkDeletesRead);

        crm.MapGet("/bulk-deletes/{id:guid}/runs", async (Guid id, BulkDeleteService service, CancellationToken ct) =>
            ToResult(await service.GetRunsAsync(id, ct)))
            .RequireAnyPermission(CrmModule.Permissions.BulkDeletesRun, CrmModule.Permissions.BulkDeletesRead);

        crm.MapPost("/bulk-deletes/preview", async (BulkDeletePreviewRequest request, BulkDeleteService service, CancellationToken ct) =>
            ToResult(await service.PreviewAsync(request, ct))).RequirePermission(CrmModule.Permissions.BulkDeletesRun);

        crm.MapPost("/bulk-deletes", async (CreateBulkDeleteRequest request, BulkDeleteService service, CancellationToken ct) =>
        {
            RecordResult<BulkDeleteJobDto> result = await service.CreateAsync(request, ct);
            return result.IsSuccess ? Results.Created($"/api/crm/bulk-deletes/{result.Value!.Id}", result.Value) : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.BulkDeletesRun);

        crm.MapPost("/bulk-deletes/{id:guid}/run", async (Guid id, BulkDeleteService service, CancellationToken ct) =>
            ToResult(await service.RunNowAsync(id, ct))).RequirePermission(CrmModule.Permissions.BulkDeletesRun);

        crm.MapPost("/bulk-deletes/{id:guid}/stop", async (Guid id, BulkDeleteService service, CancellationToken ct) =>
            ToResult(await service.StopAsync(id, ct))).RequirePermission(CrmModule.Permissions.BulkDeletesRun);

        crm.MapDelete("/bulk-deletes/{id:guid}", async (Guid id, BulkDeleteService service, CancellationToken ct) =>
        {
            RecordResult<bool> result = await service.DeleteAsync(id, ct);
            return result.IsSuccess ? Results.NoContent() : RecordProblems.ToProblem(result.Error!);
        }).RequirePermission(CrmModule.Permissions.BulkDeletesRun);
    }

    private static IResult ToResult<T>(RecordResult<T> result) =>
        result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
}
