using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Orders.Contracts.Shipping;
using Modulix.Modules.Orders.Domain;
using Modulix.Modules.Orders.Records;

namespace Modulix.Modules.Orders.Lifecycle;

/// <summary>
/// Lojistik'in (taşıma talebi) ve Depo'nun (teslimattan çıkış) okuduğu sözleşme uygulaması (ADR-0044). Modül kapalıysa izin denetlenmeden "bulunamadı"; teslimat
/// ve sipariş kayıt boru hattından okunur (izin, veri kapsamı, tenant). Tutar hiçbir alanda döndürülmez.
/// </summary>
internal sealed class ShippableDeliverySource(IRecordPipeline pipeline, ICurrentAccess access, OrderReader reader) : IShippableDeliverySource
{
    public async Task<RecordResult<ShippableDelivery>> GetAsync(Guid deliveryId, CancellationToken cancellationToken)
    {
        if (!await access.IsModuleEnabledAsync(OrdersModule.ModuleKey, cancellationToken))
        {
            return RecordResult<ShippableDelivery>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);
        }

        RecordResult<RecordData> delivery = await pipeline.GetAsync(new RecordRef(OrdersModule.Entities.Delivery, deliveryId), cancellationToken);
        if (!delivery.IsSuccess)
        {
            return Fail(delivery.Error!);
        }

        if (!Guid.TryParse(Text(delivery.Value!, "orderId"), out Guid orderId))
        {
            return RecordResult<ShippableDelivery>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);
        }

        RecordResult<RecordData> order = await pipeline.GetAsync(new RecordRef(OrdersModule.Entities.Order, orderId), cancellationToken);
        if (!order.IsSuccess)
        {
            return Fail(order.Error!);
        }

        Dictionary<Guid, SalesOrderLine> orderLines = (await reader.LinesForBillingAsync(orderId, cancellationToken)).ToDictionary(l => l.Id);
        List<ShippableDeliveryLine> lines = [.. (await reader.DeliveryLinesOfOrderAsync(orderId, cancellationToken))
            .Where(l => l.DeliveryId == deliveryId && orderLines.ContainsKey(l.OrderLineId))
            .OrderBy(l => orderLines[l.OrderLineId].Position)
            .Select(l => new ShippableDeliveryLine(orderLines[l.OrderLineId].Name, l.PlannedQuantity, orderLines[l.OrderLineId].UnitName)
            {
                OrderLineId = l.OrderLineId,
                ProductId = orderLines[l.OrderLineId].ProductId,
                Deliverable = LineKinds.IsDeliverable(orderLines[l.OrderLineId].Kind),
            })];

        // Yeniden planlama zinciri: döngüye karşı görülen teslimat ikinci kez izlenmez.
        Dictionary<Guid, Guid?> previousOf = (await reader.DeliveriesOfOrderAsync(orderId, cancellationToken)).ToDictionary(d => d.Id, d => d.RescheduledFromId);
        List<Guid> previous = [];
        Guid current = deliveryId;
        while (previousOf.GetValueOrDefault(current) is { } earlier && earlier != deliveryId && !previous.Contains(earlier))
        {
            previous.Add(earlier);
            current = earlier;
        }

        return RecordResult<ShippableDelivery>.Ok(new ShippableDelivery(
            orderId,
            Text(order.Value!, "number") ?? string.Empty,
            Text(order.Value!, "status") == OrderStatus.Approved,
            deliveryId,
            Text(delivery.Value!, "number") ?? string.Empty,
            Text(delivery.Value!, "status") == DeliveryStatus.Planned,
            Guid.TryParse(Text(order.Value!, "partyId"), out Guid partyId) ? partyId : null,
            Text(order.Value!, "customerName"),
            Text(order.Value!, "deliveryAddress"),
            DateOnly.TryParse(Text(delivery.Value!, "plannedDate"), CultureInfo.InvariantCulture, out DateOnly planned) ? planned : default,
            lines)
        {
            DeliveryDelivered = Text(delivery.Value!, "status") == DeliveryStatus.Delivered,
            PreviousDeliveryIds = previous,
        });
    }

    public async Task<bool> CanSeeOrderAsync(Guid orderId, CancellationToken cancellationToken) =>
        await access.IsModuleEnabledAsync(OrdersModule.ModuleKey, cancellationToken)
        && (await pipeline.GetAsync(new RecordRef(OrdersModule.Entities.Order, orderId), cancellationToken)).IsSuccess;

    private static RecordResult<ShippableDelivery> Fail(RecordError error) =>
        RecordResult<ShippableDelivery>.Fail(error.Code, error.Message, error.FieldErrors);

    private static string? Text(RecordData record, string field) =>
        record.Values[field] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
