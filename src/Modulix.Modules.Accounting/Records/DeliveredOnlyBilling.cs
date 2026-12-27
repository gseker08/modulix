using Modulix.Modules.Orders.Contracts.Billing;

namespace Modulix.Modules.Accounting.Records;

/// <summary>Siparişten faturada kalem başına üst sınır (saf hesap): teslim ayarı açıksa sipariş ve teslim sınırının küçüğü, kapalıysa sipariş miktarı.</summary>
internal static class DeliveredOnlyBilling
{
    public static Dictionary<Guid, decimal> Limits(IReadOnlyList<BillableOrderLine> lines, bool deliveredOnly) =>
        lines.ToDictionary(l => l.Id, l => deliveredOnly ? Math.Max(0m, Math.Min(l.Quantity, l.DeliveredLimit ?? l.Quantity)) : l.Quantity);
}
