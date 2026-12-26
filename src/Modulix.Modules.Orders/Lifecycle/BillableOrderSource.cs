using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Orders.Contracts.Billing;
using Modulix.Modules.Orders.Domain;
using Modulix.Modules.Orders.Records;

namespace Modulix.Modules.Orders.Lifecycle;

/// <summary>
/// Muhasebe modülünün siparişi faturalama için okuduğu sözleşme uygulaması (ADR-0044). Görünürlük ve veri kapsamı kayıt boru hattıyla
/// (<see cref="OrderQueries"/> örüntüsü) doğrulanır; tutar görme izni yoksa izin hatası döner. Yalnız onaylı ve kapalı siparişler faturalanır.
/// Miktar ve vergisiz tutar etkin değerdir (iptal edilen miktar düşülmüş; <see cref="OrderAmounts"/>).
/// </summary>
internal sealed class BillableOrderSource(IRecordPipeline pipeline, ICurrentAccess access, OrderReader reader) : IBillableOrderSource
{
    public async Task<RecordResult<BillableOrder>> GetAsync(Guid orderId, CancellationToken cancellationToken)
    {
        var visible = await pipeline.GetAsync(new RecordRef(OrdersModule.Entities.Order, orderId), cancellationToken);
        if (!visible.IsSuccess)
        {
            return RecordResult<BillableOrder>.Fail(visible.Error!.Code, visible.Error.Message, visible.Error.FieldErrors);
        }

        if (!(await access.GetPermissionsAsync(cancellationToken)).Contains(OrdersModule.Permissions.FinancialsRead))
        {
            return RecordResult<BillableOrder>.Fail(RecordErrorCode.PermissionDenied, ServerMessages.Access.PermissionRequired(OrdersModule.Permissions.FinancialsRead));
        }

        SalesOrder? order = await reader.OrderForBillingAsync(orderId, cancellationToken);
        if (order is null)
        {
            return RecordResult<BillableOrder>.Fail(RecordErrorCode.NotFound, ServerMessages.Record.NotFound);
        }

        if (order.Status is not (OrderStatus.Approved or OrderStatus.Closed))
        {
            return RecordResult<BillableOrder>.Fail(RecordErrorCode.Conflict, OrdersMessages.BillingSource.StatusNotBillable(order.Status));
        }

        List<SalesOrderLine> lines = await reader.LinesForBillingAsync(orderId, cancellationToken);
        return RecordResult<BillableOrder>.Ok(new BillableOrder(
            order.Id, order.Number, order.PartyId, order.Status, order.Currency, order.PriceIncludesTax, ToLines(lines)));
    }

    /// <summary>
    /// Kalemleri sözleşme satırına çevirir. Net = etkin miktarın vergisiz tutarı. Fiyatlı paket kaleminin bileşenleri faturalanmaz
    /// (paket tutarı üst kalemdedir; çift faturalama olmaz).
    /// </summary>
    internal static IReadOnlyList<BillableOrderLine> ToLines(IReadOnlyList<SalesOrderLine> lines)
    {
        Dictionary<Guid, SalesOrderLine> byKey = lines.GroupBy(l => l.SourceQuoteLineKey).ToDictionary(g => g.Key, g => g.First());
        IReadOnlyDictionary<Guid, decimal> delivered = DeliveredBillingLimits.Calculate(lines);
        List<BillableOrderLine> result = [];
        foreach (SalesOrderLine line in lines)
        {
            decimal effective = line.EffectiveQuantity;
            decimal net = OrderAmounts.Effective(line.Net, line.Quantity, line.CancelledQuantity);
            SalesOrderLine? parent = line.ParentSourceLineKey is { } key && byKey.TryGetValue(key, out SalesOrderLine? found) ? found : null;
            bool parentPriced = parent is not null && !parent.IsCancelled
                && OrderAmounts.Effective(parent.Net, parent.Quantity, parent.CancelledQuantity) > 0m;
            bool billable = !line.IsCancelled && effective > 0m && net > 0m && !parentPriced;
            result.Add(new BillableOrderLine(
                line.Id, line.Position, line.Name, line.ProductCode, line.UnitName, effective, net, line.TaxRatePercent, parent?.Id, billable)
            {
                DeliveredLimit = delivered.TryGetValue(line.Id, out decimal limit) ? limit : null,
            });
        }

        return result;
    }
}
