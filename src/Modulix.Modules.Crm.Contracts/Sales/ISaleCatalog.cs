namespace Modulix.Modules.Crm.Contracts.Sales;

/// <summary>Satışa uygun katalog kalemi (doğrudan sipariş için). Maliyet hiçbir zaman dönmez.</summary>
/// <param name="TaxRatePercent">Güncel vergi oranı; vergi kodu yoksa 0, kodun geçerli oranı bulunamazsa null (fiyat sorgusu <see cref="SaleCatalogWarnings.NoTaxRate"/> uyarısı verir).</param>
public sealed record SaleCatalogItem(
    Guid ProductId, string Code, string Name, string Kind, string? UnitName, decimal? TaxRatePercent, bool PriceIncludesTax);

/// <param name="UnitPrice">Fiyat listesinden önerilen birim fiyat (ürünün vergi dahil/hariç kipinde); bulunamaz ya da görülemezse null.</param>
/// <param name="Warning"><see cref="SaleCatalogWarnings"/> kodlarından biri ya da null.</param>
public sealed record SaleCatalogPrice(SaleCatalogItem Item, decimal? UnitPrice, string? PriceListName, string? Warning);

public static class SaleCatalogWarnings
{
    /// <summary>Ürün satışa uygun değil ya da paket/tekrarlayan olduğu için katalogdan eklenemez.</summary>
    public const string NotSellable = "not-sellable";

    /// <summary>Kullanıcının fiyatları görme izni yok.</summary>
    public const string NoPricePermission = "no-price-permission";

    /// <summary>Uygun fiyat listesinde fiyat yok.</summary>
    public const string NoPrice = "no-price";

    /// <summary>Ürünün vergi kodu için geçerli oran yok.</summary>
    public const string NoTaxRate = "no-tax-rate";
}

/// <summary>
/// Ürün ve fiyat kataloğunun salt okunur sözleşmesi (ADR-0023). Ürün okuma CRM izin ve kapsamıyla (<c>crm.products.read</c>), fiyat önerisi
/// ayrıca <c>crm.prices.read</c> ile denetlenir. Paket ve tekrarlayan ürünler bu dilimde dönmez.
/// </summary>
public interface ISaleCatalog
{
    /// <summary>Katalog bölümü kapalıysa (ADR-0062) çağıran ürün seçimini sunmaz.</summary>
    const string ProductEntityKey = "crm.product";

    /// <summary>Satışa uygun ürünler; çağıran kataloğu okuyamıyorsa (izin ya da modül) null.</summary>
    Task<IReadOnlyList<SaleCatalogItem>?> SearchAsync(string? term, int take, CancellationToken cancellationToken);

    /// <summary>Ürün ve önerilen fiyat; ürün yoksa ya da çağıran göremiyorsa null.</summary>
    Task<SaleCatalogPrice?> PriceAsync(Guid productId, decimal quantity, string currency, Guid? partyId, CancellationToken cancellationToken);
}
