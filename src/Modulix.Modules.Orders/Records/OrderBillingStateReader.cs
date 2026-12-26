using Modulix.Modules.Orders.Contracts.Billing;
using Modulix.Modules.Orders.Lifecycle;

namespace Modulix.Modules.Orders.Records;

/// <summary>Kesim denetiminin sipariş okuması: izin ve görünürlük aranmaz, yalnızca durum, etkin miktar ve teslim sınırı döner.</summary>
internal sealed class OrderBillingStateReader(OrderReader reader) : IOrderBillingState
{
    public async Task<OrderBillingState?> GetAsync(Guid orderId, CancellationToken cancellationToken)
    {
        if (await reader.OrderForBillingAsync(orderId, cancellationToken) is not { } order)
        {
            return null;
        }

        var lines = await reader.LinesForBillingAsync(orderId, cancellationToken);
        return new OrderBillingState(order.Status, lines.ToDictionary(l => l.Id, l => l.Quantity - l.CancelledQuantity))
        {
            DeliveredLimits = DeliveredBillingLimits.Calculate(lines),
        };
    }
}
