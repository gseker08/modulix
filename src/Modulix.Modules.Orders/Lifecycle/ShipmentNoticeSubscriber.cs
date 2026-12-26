using System.Globalization;
using System.Text.Json.Nodes;
using Modulix.Core.Contracts.Events;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Orders.Records;
using Modulix.Shared.Orders;

namespace Modulix.Modules.Orders.Lifecycle;

/// <summary>
/// Sipariş kaynaklı sevkiyatın teslim sonucunu sipariş tarihçesine "teslim bildirimi" olarak yazar (<c>orders.shipment-notice</c>). Teslimatın durumu
/// ve miktarı hiç değişmez: sonucu her zaman insan onaylar. Lojistik olayları tür dizgisiyle tüketilir (ADR-0039; proje başvurusu yok). Teslim en az
/// bir kezdir: aynı teslim kanıtı için ikinci satır yazılmaz. Sipariş kaynaklı olmayan sevkiyat, bulunamayan teslimat ve salt okunur modül sessizce
/// atlanır.
/// </summary>
internal sealed class ShipmentNoticeSubscriber(
    IRecordPipeline pipeline, OrderWorkflowGate gate, OrderReader reader, ITransactionLock transactionLock, IModuleWriteAccess writeAccess) : IEventSubscriber
{
    public const string Identity = "orders.shipment-notice";

    public const string ShipmentDelivered = "logistics.shipment.delivered";

    public const string ShipmentDeliveryFailed = "logistics.shipment.delivery-failed";

    public const string ShipmentEntity = "logistics.shipment";

    public async Task HandleAsync(EventEnvelope envelope, CancellationToken cancellationToken)
    {
        JsonObject payload = envelope.Payload;
        if (!Guid.TryParse(Text(payload, "sourceOrderId"), out Guid orderId)
            || !Guid.TryParse(Text(payload, "sourceDeliveryId"), out Guid deliveryId)
            || !Guid.TryParse(Text(payload, "proofId"), out Guid proofId)
            || Text(payload, "outcome") is not { } outcome
            || !DateTimeOffset.TryParse(Text(payload, "receivedAt"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out DateTimeOffset receivedAt)
            || !await writeAccess.IsWritableAsync(envelope.TenantId, OrdersModule.ModuleKey, cancellationToken))
        {
            return;
        }

        var notice = new ShipmentNoticeDto(
            deliveryId, proofId, string.Empty, outcome, receivedAt, Text(payload, "receivedBy"), Flag(payload, "damaged"), Flag(payload, "shortage"), Text(payload, "failureReason"));
        var result = await pipeline.RunAtomicAsync(async ct =>
        {
            // Teslim kaydıyla aynı kilit; izlenen kayıt yüklenmeden alınır (izleyiciyi temizler).
            await transactionLock.AcquireAsync($"orders.fulfillment:{orderId:N}", ct);
            return await RecordAsync(orderId, notice, ct);
        }, cancellationToken);

        // Dış işlem aboneninkidir: başarısız yazım istisnayla geri alınır ve yeniden denenir. İletiye kişisel veri konmaz.
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException($"Teslim bildirimi yazılamadı: {result.Error!.Code}.");
        }
    }

    private async Task<RecordResult<bool>> RecordAsync(Guid orderId, ShipmentNoticeDto notice, CancellationToken cancellationToken)
    {
        var delivery = await pipeline.GetAsync(new RecordRef(OrdersModule.Entities.Delivery, notice.DeliveryId), cancellationToken);
        if (!delivery.IsSuccess || !Guid.TryParse(Text(delivery.Value!.Values, "orderId"), out Guid owner) || owner != orderId)
        {
            return RecordResult<bool>.Ok(false);
        }

        bool recorded = (await reader.HistoryAsync(orderId, cancellationToken))
            .Any(e => e.Kind == FulfillmentEventKinds.ShipmentNotice && DeliveryNoticeRules.Decode(e.Reason)?.ProofId == notice.ProofId);
        if (recorded || await reader.OrderAsync(orderId, cancellationToken) is not { } order)
        {
            return RecordResult<bool>.Ok(false);
        }

        string reason = DeliveryNoticeRules.Encode(notice with { DeliveryNumber = Text(delivery.Value.Values, "number") ?? string.Empty });
        // Teslimat yalnızca dokunulur (sürüm ve denetim); durum, miktar ve teslim alanları değişmez.
        using var _ = gate.Open([OrdersModule.Permissions.FulfillmentRecord], FulfillmentEventKinds.ShipmentNotice, null, deliveryEffect: (context, entity, _) =>
        {
            entity.Touch();
            OrderHistory.Add(context, order, FulfillmentEventKinds.ShipmentNotice, reason);
            return Task.CompletedTask;
        });
        var touched = await pipeline.UpdateAsync(
            new RecordCommand(OrdersModule.Entities.Delivery, notice.DeliveryId, new JsonObject(), delivery.Value.Version) { Reason = "delivery.ShipmentNotice" }, cancellationToken);
        return touched.IsSuccess
            ? RecordResult<bool>.Ok(true)
            : RecordResult<bool>.Fail(touched.Error!.Code, touched.Error.Message, touched.Error.FieldErrors);
    }

    private static string? Text(JsonObject values, string name) => values[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static bool Flag(JsonObject values, string name) => values[name] is JsonValue value && value.TryGetValue(out bool flag) && flag;
}
