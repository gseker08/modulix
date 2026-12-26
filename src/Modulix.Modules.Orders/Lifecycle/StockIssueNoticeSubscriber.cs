using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Orders.Records;
using Modulix.Shared.Orders;

namespace Modulix.Modules.Orders.Lifecycle;

/// <summary>
/// Siparişe bağlı depo çıkışını ve geri alınmasını sipariş tarihçesine bilgi satırı olarak yazar (<c>orders.stock-issue-notice</c>). Teslimatın durumu
/// ve miktarı hiç değişmez. Depo olayları tür dizgisiyle tüketilir (ADR-0039; proje başvurusu yok). Teslim en az bir kezdir: aynı hareket için ikinci
/// satır yazılmaz. Siparişe ait olmayan ya da bulunamayan teslimat ve salt okunur ya da kapalı modül sessizce atlanır.
/// </summary>
internal sealed class StockIssueNoticeSubscriber(
    IRecordPipeline pipeline, OrderWorkflowGate gate, OrderReader reader, ITransactionLock transactionLock, IModuleWriteAccess writeAccess) : IEventSubscriber
{
    public const string Identity = "orders.stock-issue-notice";

    public const string StockIssued = "warehouse.stock.order-issued";

    public const string StockIssueReversed = "warehouse.stock.order-issue-reversed";

    public const string StockMovementEntity = "warehouse.stock-movement";

    public async Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        JsonObject payload = envelope.Payload;
        if (!Guid.TryParse(Text(payload, "orderId"), out Guid orderId)
            || !Guid.TryParse(Text(payload, "deliveryId"), out Guid deliveryId)
            || !Guid.TryParse(Text(payload, "orderLineId"), out Guid orderLineId)
            || !Guid.TryParse(Text(payload, "movementId"), out Guid movementId)
            || payload["quantity"] is not JsonValue amount || !amount.TryGetValue(out decimal quantity)
            || !await writeAccess.IsWritableAsync(envelope.TenantId, OrdersModule.ModuleKey, cancellationToken))
        {
            return;
        }

        var notice = new StockIssueNoticeDto(
            deliveryId, string.Empty, orderLineId, movementId, Text(payload, "stockItemCode") ?? string.Empty, Text(payload, "stockItemName") ?? string.Empty,
            quantity, Text(payload, "unitName") ?? string.Empty, Text(payload, "lotNo") ?? string.Empty, envelope.EventType == StockIssueReversed);
        var result = await pipeline.RunAtomicAsync(async ct =>
        {
            // Teslim kaydıyla aynı kilit; izlenen kayıt yüklenmeden alınır (izleyiciyi temizler).
            await transactionLock.AcquireAsync($"orders.fulfillment:{orderId:N}", ct);
            return await RecordAsync(orderId, notice, ct);
        }, cancellationToken);

        // Dış işlem aboneninkidir: başarısız yazım istisnayla geri alınır ve yeniden denenir.
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"Depo çıkışı bildirimi yazılamadı: {result.Error!.Code}.");
        }
    }

    private async Task<RecordResult<bool>> RecordAsync(Guid orderId, StockIssueNoticeDto notice, CancellationToken cancellationToken)
    {
        var delivery = await pipeline.GetAsync(new RecordRef(OrdersModule.Entities.Delivery, notice.DeliveryId), cancellationToken);
        if (!delivery.IsSuccess || !Guid.TryParse(Text(delivery.Value!.Values, "orderId"), out Guid owner) || owner != orderId)
        {
            return RecordResult<bool>.Ok(false);
        }

        bool recorded = (await reader.HistoryAsync(orderId, cancellationToken))
            .Any(e => e.Kind == FulfillmentEventKinds.StockIssueNotice && StockIssueNoticeRules.Decode(e.Reason)?.MovementId == notice.MovementId);
        if (recorded || await reader.OrderAsync(orderId, cancellationToken) is not { } order)
        {
            return RecordResult<bool>.Ok(false);
        }

        string reason = StockIssueNoticeRules.Encode(notice with { DeliveryNumber = Text(delivery.Value.Values, "number") ?? string.Empty });
        // Teslimat yalnızca dokunulur (sürüm ve denetim); durum, miktar ve teslim alanları değişmez.
        using var _ = gate.Open([OrdersModule.Permissions.FulfillmentRecord], FulfillmentEventKinds.StockIssueNotice, null, deliveryEffect: (context, entity, _) =>
        {
            entity.Touch();
            OrderHistory.Add(context, order, FulfillmentEventKinds.StockIssueNotice, reason);
            return Task.CompletedTask;
        });
        var touched = await pipeline.UpdateAsync(
            new RecordCommand(OrdersModule.Entities.Delivery, notice.DeliveryId, new JsonObject(), delivery.Value.Version) { Reason = "delivery.StockIssueNotice" }, cancellationToken);
        return touched.IsSuccess
            ? RecordResult<bool>.Ok(true)
            : RecordResult<bool>.Fail(touched.Error!.Code, touched.Error.Message, touched.Error.FieldErrors);
    }

    private static string? Text(JsonObject values, string name) => values[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
