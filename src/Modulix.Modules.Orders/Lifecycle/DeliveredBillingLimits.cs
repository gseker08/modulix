using Modulix.Modules.Orders.Domain;

namespace Modulix.Modules.Orders.Lifecycle;

/// <summary>
/// Teslimata göre faturalanabilecek en çok miktar (saf hesap). Ürün bileşeni olan pakette paket miktarı × bileşenlerin en düşük teslim oranı
/// (4 haneye aşağı yuvarlanır); paket kalemi kendisi de teslim edilebilen ürünse kendi teslim miktarı ile bu oranın büyüğü (etkin miktarı
/// aşmadan); bileşensiz ürün kaleminde teslim edilen miktar. Diğer kalemler (hizmet, masraf, serbest, ürünsüz paket) sınırsızdır ve sözlükte yer almaz.
/// </summary>
internal static class DeliveredBillingLimits
{
    public static IReadOnlyDictionary<Guid, decimal> Calculate(IReadOnlyList<SalesOrderLine> lines)
    {
        ILookup<Guid, SalesOrderLine> components = lines
            .Where(l => l.ParentSourceLineKey is not null && l.Kind == LineKinds.Product && !l.IsCancelled && l.EffectiveQuantity > 0m)
            .ToLookup(l => l.ParentSourceLineKey!.Value);
        Dictionary<Guid, decimal> result = [];
        foreach (SalesOrderLine line in lines)
        {
            if (components.Contains(line.SourceQuoteLineKey))
            {
                // Önce çarpılır, sonra bölünür: tam oranlar yuvarlama kaybı vermez.
                decimal lowest = components[line.SourceQuoteLineKey].Min(c => line.EffectiveQuantity * c.DeliveredQuantity / c.EffectiveQuantity);
                decimal byComponents = Math.Floor(lowest * 10000m) / 10000m;
                decimal own = line.Kind == LineKinds.Product ? line.DeliveredQuantity : 0m;
                result[line.Id] = Math.Min(line.EffectiveQuantity, Math.Max(own, byComponents));
            }
            else if (line.Kind == LineKinds.Product)
            {
                result[line.Id] = line.DeliveredQuantity;
            }
        }

        return result;
    }
}
