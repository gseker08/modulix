using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Warehouse.Records;
using Modulix.Shared.Warehouse;

namespace Modulix.Modules.Warehouse.Endpoints;

/// <summary>
/// Lokasyon kapasitesi: <c>GET /api/warehouse/locations/usage?ids=</c> (lokasyon ve hareket okuma izni) ve
/// <c>PUT /api/warehouse/locations/{id}/capacity</c> (kök ve alt lokasyonlara aynı değerler; lokasyon yazma izni, kökün sürümü zorunlu).
/// </summary>
internal static class WarehouseCapacityEndpoints
{
    public static void MapEndpoints(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/locations").WithTags("Warehouse");

        group.MapGet("/usage", async (Guid[] ids, LocationCapacityService capacity, CancellationToken ct) =>
                ids.Length > LocationCapacityService.MaxUsageIds
                    ? RecordProblems.ToProblem(new RecordError(
                        RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed,
                        [new RecordFieldError("ids", ServerMessages.Validation.Range("0", LocationCapacityService.MaxUsageIds.ToString()))]))
                    : Results.Ok(await capacity.UsageAsync(ids, ct)))
            .RequirePermission(WarehouseAccess.LocationsRead)
            .RequirePermission(WarehouseAccess.MovementsRead);

        group.MapPut("/{id:guid}/capacity", async (Guid id, WarehouseCapacityApplyRequest request, LocationCapacityService capacity, CancellationToken ct) =>
            {
                if (request.Version is not { } version)
                {
                    return RecordRequests.VersionRequired();
                }

                var result = await capacity.ApplyToSubtreeAsync(id, request, version, ct);
                return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
            })
            .RequirePermission(WarehouseAccess.LocationsWrite);
    }
}
