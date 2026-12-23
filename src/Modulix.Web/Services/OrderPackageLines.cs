using Modulix.Shared.Orders;

namespace Modulix.Web.Services;

/// <summary>Sipariş ekranlarında paket bileşeni satırlarının tanınması ve paketinin altına dizilmesi.</summary>
public static class OrderPackageLines
{
    /// <summary>
    /// Bileşen: üst satırı aynı siparişte olan ve birim fiyatı, net ve liste tutarı 0 olan satır (sunucudaki kuralla aynı). Finans yetkisi
    /// olmayan kullanıcıya tutarlar boş döndüğünden boş tutar da 0 sayılır.
    /// </summary>
    public static HashSet<Guid> Components(IReadOnlyList<OrderLineDto> lines)
    {
        HashSet<Guid> keys = [.. lines.Select(l => l.SourceQuoteLineKey)];
        return
        [
            .. lines.Where(l => l.ParentSourceLineKey is { } parent && keys.Contains(parent)
                    && l.UnitPrice is null or 0m && l.Net is null or 0m && l.ListAmount is null or 0m)
                .Select(l => l.Id),
        ];
    }

    public static IEnumerable<OrderLineDto> Arrange(IReadOnlyList<OrderLineDto> lines, IReadOnlySet<Guid> components) =>
        Arrange(lines, l => l.SourceQuoteLineKey, l => components.Contains(l.Id) ? l.ParentSourceLineKey : null);

    /// <summary>Bileşenleri paketinin hemen altına alır; paketi listede olmayan bileşen sonda kalır, hiçbir satır düşmez.</summary>
    public static IEnumerable<T> Arrange<T>(IReadOnlyList<T> lines, Func<T, Guid> key, Func<T, Guid?> packageKey)
    {
        ILookup<Guid, T> children = lines.Where(l => packageKey(l) is not null).ToLookup(l => packageKey(l)!.Value);
        HashSet<Guid> packages = [.. lines.Where(l => packageKey(l) is null).Select(key)];
        foreach (T line in lines.Where(l => packageKey(l) is null))
        {
            yield return line;
            foreach (T child in children[key(line)])
            {
                yield return child;
            }
        }

        foreach (T orphan in lines.Where(l => packageKey(l) is { } parent && !packages.Contains(parent)))
        {
            yield return orphan;
        }
    }
}
