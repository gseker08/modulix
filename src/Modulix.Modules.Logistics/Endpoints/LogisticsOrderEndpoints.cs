using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Modulix.Core.Hosting;
using Modulix.Modules.Logistics.Lifecycle;
using Modulix.Shared.Logistics;
using Modulix.Shared.Records;

namespace Modulix.Modules.Logistics.Endpoints;

/// <summary>
/// Sipariş teslimatından taşıma talebi uçları (ADR-0038, köprü). İzin (logistics.requests.write) ve sipariş görünürlüğü (orders.read, veri kapsamı)
/// serviste denetlenir; sipariş modülü kapalıysa 404. Yanıtlarda tutar yoktur. Yazan POST salt okunur lisans evresinde 403'tür.
/// </summary>
internal static class LogisticsOrderEndpoints
{
    public static void MapEndpoints(IEndpointRouteBuilder group)
    {
        group.MapGet("/requests/from-order/deliveries/{deliveryId:guid}/preview", async (Guid deliveryId, ITransportRequestFromOrder bridge, CancellationToken ct) =>
        {
            var result = await bridge.PreviewAsync(deliveryId, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        })
            .PermissionCheckedInService();

        group.MapPost("/requests/from-order/deliveries/{deliveryId:guid}", async (Guid deliveryId, CreateTransportRequestFromOrderRequest request, ITransportRequestFromOrder bridge, CancellationToken ct) =>
        {
            var result = await bridge.CreateAsync(deliveryId, request, ct);
            return result.IsSuccess
                ? Results.Created($"/api/records/{LogisticsModule.Entities.TransportRequest}/{result.Value!.Id}",
                    new RecordResponse(result.Value.EntityKey, result.Value.Id, result.Value.Version, result.Value.Values))
                : RecordProblems.ToProblem(result.Error!);
        })
            .PermissionCheckedInService();

        group.MapGet("/requests/from-order/{orderId:guid}", async (Guid orderId, ITransportRequestFromOrder bridge, CancellationToken ct) =>
        {
            var result = await bridge.ListAsync(orderId, ct);
            return result.IsSuccess ? Results.Ok(result.Value) : RecordProblems.ToProblem(result.Error!);
        })
            .RequirePermission(LogisticsModule.Permissions.RequestsRead);
    }
}
