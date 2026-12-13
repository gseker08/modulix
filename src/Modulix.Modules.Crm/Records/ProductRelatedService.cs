using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Ürün için ilişkili ürün önerileri (yalnız okur). (ProductId = P) ∪ (RelatedProductId = P ve TwoWay) satırlarından süresi dolmamış ve
/// karşı ürünü satışa uygun olanları tür gruplu döner; aynı (ürün, tür) bir kez görünür. Sorgu tenant süzgeçli modül verisindendir.
/// </summary>
internal sealed class ProductRelatedService(IModuleData data, TimeProvider? time = null)
{
    public const string Forward = "Forward";
    public const string Reverse = "Reverse";

    /// <summary>Ürün yoksa (ya da başka tenant'ınsa) null döner.</summary>
    public async Task<RelatedProductsDto?> GetAsync(Guid productId, CancellationToken cancellationToken)
    {
        bool exists = await data.Set<Product>().AsNoTracking().AnyAsync(p => p.Id == productId, cancellationToken);
        if (!exists)
        {
            return null;
        }

        DateOnly today = DateOnly.FromDateTime((time ?? TimeProvider.System).GetUtcNow().UtcDateTime);

        List<ProductRelationship> rows = await data.Set<ProductRelationship>().AsNoTracking()
            .Include(r => r.Product).Include(r => r.RelatedProduct)
            .Where(r => (r.ProductId == productId || (r.RelatedProductId == productId && r.Direction == ProductRelationshipRules.TwoWay))
                && (r.ValidTo == null || r.ValidTo >= today))
            .OrderBy(r => r.Id)
            .ToListAsync(cancellationToken);

        var seen = new HashSet<(string Type, Guid Product)>();
        var byType = new Dictionary<string, List<RelatedProductItemDto>>(StringComparer.Ordinal);
        foreach (ProductRelationship row in rows)
        {
            bool forward = row.ProductId == productId;
            Product? other = forward ? row.RelatedProduct : row.Product;
            if (other is null || !CatalogRules.IsSellable(other.Status, other.SaleStart, other.SaleEnd, today) || !seen.Add((row.Type, other.Id)))
            {
                continue;
            }

            if (!byType.TryGetValue(row.Type, out List<RelatedProductItemDto>? list))
            {
                list = [];
                byType[row.Type] = list;
            }

            list.Add(new RelatedProductItemDto(row.Id, other.Id, other.Code, other.Name, forward ? Forward : Reverse, row.ValidTo));
        }

        List<RelatedProductGroupDto> groups = ProductRelationshipRules.Types
            .Where(byType.ContainsKey)
            .Select(t => new RelatedProductGroupDto(t, byType[t].OrderBy(i => i.Code, StringComparer.Ordinal).ToList()))
            .ToList();
        return new RelatedProductsDto(productId, groups);
    }
}
