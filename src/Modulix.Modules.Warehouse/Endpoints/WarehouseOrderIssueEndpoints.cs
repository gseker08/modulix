using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Hosting;
using Modulix.Modules.Warehouse.Lifecycle;
using Modulix.Shared.Warehouse;

namespace Modulix.Modules.Warehouse.Endpoints;

/// <summary>
/// Sipariş teslimatından depodan çıkış uçları (<c>/api/warehouse/order-issues</c>, köprü). İzinler ve sipariş görünürlüğü serviste denetlenir;
/// Sipariş modülü kapalıysa 404. Yanıtlarda tutar yoktur. Yazan POST Depo salt okunur lisans evresinde 403'tür.
/// </summary>
internal static class WarehouseOrderIssueEndpoints
{
    public static void MapEndpoints(IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/order-issues").WithTags("Warehouse");

        group.MapGet("/deliveries/{deliveryId:guid}/preview", async (Guid deliveryId, IOrderStockIssue issue, CancellationToken ct) =>
                ToResult(await issue.PreviewAsync(deliveryId, ct)))
            .PermissionCheckedInService();

        group.MapGet("/stock-items/{stockItemId:guid}/sources", async (Guid stockItemId, IOrderStockIssue issue, CancellationToken ct) =>
                ToResult(await issue.SourcesAsync(stockItemId, ct)))
            .PermissionCheckedInService();

        group.MapPost("/deliveries/{deliveryId:guid}", async (Guid deliveryId, CreateOrderStockIssueRequest request, IOrderStockIssue issue, CancellationToken ct) =>
                ToResult(await issue.CreateAsync(deliveryId, request, ct)))
            .PermissionCheckedInService();

        group.MapGet("/{orderId:guid}", async (Guid orderId, IOrderStockIssue issue, CancellationToken ct) =>
                ToResult(await issue.ListAsync(orderId, ct)))
            .RequirePermission(WarehouseModule.Permissions.MovementsRead);
    }

    private static IResult ToResult<T>(RecordResult<T> result) =>
        result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
}
