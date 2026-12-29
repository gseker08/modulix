using Modulix.Modules.Crm.Domain;

namespace Modulix.Modules.Crm.Segmentation;

/// <summary>
/// Otomatik müşteri sınıfı hesabı (saf). Girdi firmanın para birimine çevrilmiş ciro toplamıdır; sonuç firma başına sınıf anahtarıdır
/// (sınıfsız ise null). Yalnız etkin sınıflar, tanım sırasıyla kullanılır; sınırların geçerliliği ayar kaydedilirken denetlenmiştir.
/// <list type="bullet">
///   <item>Ciro payı: büyükten küçüğe; firma, kendinden önceki firmaların kümülatif payı sınırın altında olan ilk sınıfa girer (en büyük
///   müşteri hep ilk sınıftadır). Eşit cirolu firmalar aynı sınıftadır.</item>
///   <item>Sabit tutar: cirosu eşiğe eşit ya da büyük olan ilk sınıf.</item>
///   <item>Satışı olmayan (cirosu sıfır) firma: ayara göre sınıfsız ya da en alt sınıf.</item>
/// </list>
/// </summary>
internal static class CustomerClassCalculator
{
    public static IReadOnlyDictionary<Guid, string?> Calculate(
        IReadOnlyCollection<Guid> companies, IReadOnlyDictionary<Guid, decimal> turnover, IReadOnlyList<CustomerClassDefinition> classes,
        string method, string unclassifiedMode)
    {
        List<CustomerClassDefinition> active = [.. classes.Where(c => c.Active)];
        string? withoutSales = unclassifiedMode == SegmentationRules.UnclassifiedLowest ? active[^1].Key : null;
        var result = companies.ToDictionary(id => id, _ => withoutSales);

        var sellers = companies
            .Select(id => (Id: id, Amount: turnover.GetValueOrDefault(id)))
            .Where(c => c.Amount > 0)
            .OrderByDescending(c => c.Amount)
            .ToList();
        decimal total = sellers.Sum(c => c.Amount);
        decimal before = 0;
        foreach (var group in sellers.GroupBy(c => c.Amount))
        {
            var match = method == SegmentationRules.MethodFixedAmount
                ? active.FirstOrDefault(c => group.Key >= c.MinAmount)
                : active.FirstOrDefault(c => before * 100m < c.SharePercent * total);
            foreach (var (id, _) in group)
            {
                result[id] = (match ?? active[^1]).Key;
            }

            before += group.Key * group.Count();
        }

        return result;
    }
}
