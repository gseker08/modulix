using System.Globalization;

namespace Modulix.Modules.Warehouse.Lifecycle;

/// <summary>Sipariş kalemine bağlı bir hareket (çıkış ya da ters kaydı); net miktar bunlardan hesaplanır.</summary>
internal sealed record LinkedMovement(
    Guid DeliveryId, Guid OrderLineId, Guid StockItemId, string StockItemCode, string StockItemName, string UnitKey, decimal Quantity, bool IsReversal,
    DateTimeOffset OccurredAt);

/// <summary>İstenen çıkış satırı: sırası, kalemi, stok birimi (sipariş birimiyle eşleşiyor mu) ve miktarı.</summary>
internal sealed record RequestedIssue(int Index, Guid OrderLineId, bool UnitMatches, decimal Quantity);

/// <summary>Sınırı aşan satır: sırası, planlanan ve daha önce çıkan miktar.</summary>
internal sealed record CapViolation(int Index, decimal Planned, decimal Issued);

/// <summary>Teslimattan depo çıkışının saf kuralları (birim testle denetlenir).</summary>
internal static class OrderIssueRules
{
    public const int MaxLines = 100;

    private static readonly CompareInfo Turkish = CultureInfo.GetCultureInfo("tr-TR").CompareInfo;

    /// <summary>
    /// Siparişin serbest metin birimi stok biriminin adıyla (ya da anahtarıyla) aynı mı? Birim dönüşümü yoktur (K6).
    /// </summary>
    public static bool UnitMatches(string? orderUnit, string unitKey, string? unitLabel)
    {
        if (string.IsNullOrWhiteSpace(orderUnit))
        {
            return false;
        }

        string unit = orderUnit.Trim();
        return (unitLabel is not null && Turkish.Compare(unit, unitLabel.Trim(), CompareOptions.IgnoreCase) == 0)
            || string.Equals(unit, unitKey, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Net miktar: çıkışlar eksi ters kayıtlar.</summary>
    public static decimal Net(IEnumerable<LinkedMovement> movements) => movements.Sum(m => m.IsReversal ? -m.Quantity : m.Quantity);

    /// <summary>
    /// Sipariş birimiyle eşleşen satırlarda zincirdeki net çıkış artı istenen planlananı aşamaz (K6, K9). Birimi eşleşmeyen satırda sınır yoktur.
    /// </summary>
    public static IReadOnlyList<CapViolation> CheckCaps(
        IEnumerable<RequestedIssue> requested, IReadOnlyDictionary<Guid, decimal> planned, IReadOnlyDictionary<Guid, decimal> issued)
    {
        List<CapViolation> violations = [];
        Dictionary<Guid, decimal> total = [];
        foreach (RequestedIssue line in requested.Where(r => r.UnitMatches))
        {
            total[line.OrderLineId] = total.GetValueOrDefault(line.OrderLineId) + line.Quantity;
            decimal limit = planned.GetValueOrDefault(line.OrderLineId);
            decimal already = issued.GetValueOrDefault(line.OrderLineId);
            if (already + total[line.OrderLineId] > limit)
            {
                violations.Add(new CapViolation(line.Index, limit, already));
            }
        }

        return violations;
    }

    public static string LockName(Guid tenantId, Guid orderId) =>
        string.Create(CultureInfo.InvariantCulture, $"warehouse.order-issue:{tenantId:N}:{orderId:N}");

    public static string KeyPrefix(Guid idempotencyKey) => idempotencyKey.ToString("N") + "/";

    /// <summary>Hareketin tekrar anahtarı: <c>{anahtar:N}/{sıra}</c>.</summary>
    public static string MovementKey(Guid idempotencyKey, int index) => KeyPrefix(idempotencyKey) + index.ToString(CultureInfo.InvariantCulture);

    public static string Format(decimal quantity) => quantity.ToString("0.###", CultureInfo.InvariantCulture);
}
