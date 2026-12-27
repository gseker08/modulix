using Modulix.Core.Contracts.Records;
using Modulix.Modules.Orders.Records;
using Modulix.Shared.Orders;

namespace Modulix.Modules.Orders.Lifecycle;

/// <summary>
/// Tarihçe satırı (API görünümü). Teslim bildirimi ve depo çıkışı satırlarında gerekçe boştur; içerik <see cref="ShipmentNotice"/> ya da
/// <see cref="StockIssue"/> alanındadır.
/// </summary>
public sealed record OrderHistoryItem(
    Guid Id, string Kind, DateTimeOffset At, Guid? ActorId, string? FromStatus, string? ToStatus, string? Reason, ShipmentNoticeDto? ShipmentNotice = null,
    StockIssueNoticeDto? StockIssue = null);

/// <summary>Sipariş okuma sorguları. Görünürlük (izin ve veri kapsamı) kayıt boru hattında doğrulanır; görünmeyen sipariş "bulunamadı" alır.</summary>
public interface IOrderQueries
{
    Task<RecordResult<IReadOnlyList<OrderHistoryItem>>> HistoryAsync(Guid orderId, CancellationToken cancellationToken);
}

internal sealed class OrderQueries(IRecordPipeline pipeline, OrderReader reader) : IOrderQueries
{
    public async Task<RecordResult<IReadOnlyList<OrderHistoryItem>>> HistoryAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var order = await pipeline.GetAsync(new RecordRef(OrdersModule.Entities.Order, orderId), cancellationToken);
        if (!order.IsSuccess)
        {
            return RecordResult<IReadOnlyList<OrderHistoryItem>>.Fail(order.Error!.Code, order.Error.Message, order.Error.FieldErrors);
        }

        var events = await reader.HistoryAsync(orderId, cancellationToken);
        return RecordResult<IReadOnlyList<OrderHistoryItem>>.Ok(
            [.. events.Select(e => e.Kind switch
            {
                FulfillmentEventKinds.ShipmentNotice =>
                    new OrderHistoryItem(e.Id, e.Kind, e.CreatedAt, e.ActorId, e.FromStatus, e.ToStatus, null, DeliveryNoticeRules.Decode(e.Reason)),
                FulfillmentEventKinds.StockIssueNotice =>
                    new OrderHistoryItem(e.Id, e.Kind, e.CreatedAt, e.ActorId, e.FromStatus, e.ToStatus, null, StockIssue: StockIssueNoticeRules.Decode(e.Reason)),
                _ => new OrderHistoryItem(e.Id, e.Kind, e.CreatedAt, e.ActorId, e.FromStatus, e.ToStatus, e.Reason),
            })]);
    }
}
