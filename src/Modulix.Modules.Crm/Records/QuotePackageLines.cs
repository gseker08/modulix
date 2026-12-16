using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Crm.Quotes;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Paket ürünlü teklif kaleminin zorunlu bileşenlerini <c>PackageChild</c> satırı olarak üretir. Üretilen satırlar
/// <see cref="QuoteLine.SourceComponentId"/> ile işaretlenir; fiyat taşımaz, toplamı değiştirmez. Yalnız bir seviye açılır.
/// </summary>
internal static class QuotePackageLines
{
    public const string ChildRole = "PackageChild";

    /// <summary>Üretim sonucu: eklenen ve silinen satırlar (toplam hesabına verilir).</summary>
    internal sealed record Result(List<QuoteLine> Added, List<QuoteLine> Removed, List<string> ComponentCodes);

    /// <summary>Bileşen satırı miktarı: bileşen miktarı × paket satırı miktarı.</summary>
    public static decimal ChildQuantity(decimal componentQuantity, decimal packageQuantity) => componentQuantity * packageQuantity;

    /// <summary>Bileşen tanımı silinmişse satır miktarı eski paket miktarıyla orantılı yeni miktara çevrilir.</summary>
    public static decimal ScaledQuantity(decimal childQuantity, decimal oldPackageQuantity, decimal newPackageQuantity) =>
        oldPackageQuantity <= 0m ? childQuantity : childQuantity / oldPackageQuantity * newPackageQuantity;

    public static async Task<Result> SyncAsync(
        IModuleData data, Quote quote, QuoteLine package, bool isNew, bool productChanged, decimal? storedQuantity, CancellationToken cancellationToken)
    {
        var added = new List<QuoteLine>();
        var removed = new List<QuoteLine>();
        var codes = new List<string>();
        if (package.ProductId is not { } productId)
        {
            return new Result(added, removed, codes);
        }

        bool quantityChanged = !isNew && storedQuantity is { } stored && stored != package.Quantity;
        List<QuoteLine> existing = isNew
            ? []
            : await data.Set<QuoteLine>().Where(l => l.QuoteId == quote.Id && l.ParentStableKey == package.StableKey && l.SourceComponentId != null).ToListAsync(cancellationToken);

        if (!isNew && !productChanged && quantityChanged)
        {
            // Bileşen tanımı duruyorsa bileşen × yeni miktar; silinmişse eski miktarla orantılı.
            var definitions = await data.Set<ProductComponent>().AsNoTracking().Where(c => c.PackageId == productId).ToListAsync(cancellationToken);
            foreach (QuoteLine child in existing)
            {
                ProductComponent? definition = definitions.FirstOrDefault(c => c.Id == child.SourceComponentId);
                child.Quantity = definition is not null
                    ? ChildQuantity(definition.Quantity, package.Quantity)
                    : ScaledQuantity(child.Quantity, storedQuantity!.Value, package.Quantity);
            }

            return new Result(added, removed, codes);
        }

        if (!isNew && !productChanged)
        {
            return new Result(added, removed, codes);
        }

        // Yeni satır ya da ürün değişimi: eski otomatik bileşenler gider, yeni ürünün zorunlu bileşenleri oluşur.
        var required = await data.Set<ProductComponent>().AsNoTracking().Where(c => c.PackageId == productId && !c.IsOptional).ToListAsync(cancellationToken);
        var componentIds = required.Select(c => c.ComponentId).ToList();
        var products = await data.Set<Product>().AsNoTracking().Where(p => componentIds.Contains(p.Id)).ToDictionaryAsync(p => p.Id, cancellationToken);
        var errors = new List<RecordFieldError>();
        foreach (ProductComponent c in required)
        {
            if (!products.TryGetValue(c.ComponentId, out Product? product) || product.Status != CatalogRules.StatusActive)
            {
                errors.Add(new RecordFieldError("productId", CrmMessages.Quote.PackageComponentNotSellable(product?.Code ?? c.ComponentId.ToString())));
            }
        }

        if (errors.Count > 0)
        {
            throw new RecordValidationException(errors);
        }

        if (existing.Count > 0)
        {
            data.Set<QuoteLine>().RemoveRange(existing);
            removed.AddRange(existing);
            codes.AddRange(existing.Select(l => l.ProductCode ?? l.Name));
        }

        if (required.Count == 0)
        {
            return new Result(added, removed, codes);
        }

        var unitIds = products.Values.Select(p => p.BaseUnitId).Distinct().ToList();
        var unitNames = await data.Set<MeasureUnit>().AsNoTracking().Where(u => unitIds.Contains(u.Id)).ToDictionaryAsync(u => u.Id, u => u.Name, cancellationToken);

        // Bileşenler paket satırının hemen arkasına dizilir; sonraki satırlar kaydırılır.
        int position = package.Position;
        var removedIds = removed.Select(l => l.Id).ToHashSet();
        List<QuoteLine> later = await data.Set<QuoteLine>().Where(l => l.QuoteId == quote.Id && l.Position > position && l.Id != package.Id).ToListAsync(cancellationToken);
        foreach (QuoteLine l in later.Where(l => !removedIds.Contains(l.Id)))
        {
            l.Position += required.Count;
        }

        foreach (ProductComponent c in required.OrderBy(c => c.CreatedAt).ThenBy(c => c.Id))
        {
            Product product = products[c.ComponentId];
            position++;
            var child = new QuoteLine
            {
                QuoteId = quote.Id,
                StableKey = Guid.CreateVersion7(),
                Position = position,
                Kind = product.Kind switch
                {
                    CatalogRules.KindService => QuoteLineKind.Service,
                    CatalogRules.KindExpense => QuoteLineKind.Expense,
                    _ => QuoteLineKind.Product,
                },
                ProductId = product.Id,
                ProductCode = product.Code,
                Name = product.Name,
                Description = product.Description,
                Quantity = ChildQuantity(c.Quantity, package.Quantity),
                UnitId = product.BaseUnitId,
                UnitName = unitNames.GetValueOrDefault(product.BaseUnitId),
                UnitPrice = 0m,
                DiscountKind = "None",
                TaxRatePercent = package.TaxRatePercent,
                TaxCode = package.TaxCode,
                Role = ChildRole,
                ParentStableKey = package.StableKey,
                SourceComponentId = c.Id,
                // Bileşen satırı hiçbir toplama girmez; ilk hesaptan önce çalışan ek ücret bağlamı da (quantity.<kod>) onu saymasın.
                Included = false,
            };
            data.Set<QuoteLine>().Add(child);
            added.Add(child);
            codes.Add(product.Code);
        }

        return new Result(added, removed, codes);
    }
}
