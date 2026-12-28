namespace Modulix.Modules.Crm.Records;

/// <summary>Satırdaki hacim indirimi anlık görüntüsüne ne yapılacağı.</summary>
internal enum LineVolumeAction
{
    /// <summary>Saklı görüntü aynen kalır.</summary>
    Keep,

    /// <summary>Güncel fiyat hesabından yeniden yazılır.</summary>
    Apply,

    /// <summary>Temizlenir (indirim yok).</summary>
    Clear,
}

/// <param name="SuppliedPrice">İstek gövdesindeki birim fiyat; gövdede yoksa ya da boşsa null.</param>
/// <param name="StoredPrice">Saklı birim fiyat (yeni satırda null).</param>
/// <param name="StoredOverridden">Saklı "elle fiyat" işareti; null: bilinmiyor (eski satır).</param>
/// <param name="CatalogPrice">Güncel ürün, birim ve miktarın katalog birim fiyatı; bulunamadıysa null.</param>
/// <param name="PreviousCatalogPrice">Saklı birim ve miktarın katalog birim fiyatı; yalnız <see cref="LinePricing.NeedsPreviousCatalogPrice"/> ise gerekir.</param>
/// <param name="CanManual">Kullanıcının elle fiyat yetkisi.</param>
internal sealed record LinePriceInput(
    bool IsNew,
    bool ProductChanged,
    bool UnitChanged,
    bool QuantityChanged,
    bool PackageRoleChanged,
    decimal? SuppliedPrice,
    decimal? StoredPrice,
    bool? StoredOverridden,
    decimal? CatalogPrice,
    decimal? PreviousCatalogPrice,
    bool CanManual)
{
    /// <summary>Fiyatı etkileyen bir şey değişti mi?</summary>
    public bool PriceRelevant => IsNew || ProductChanged || UnitChanged || QuantityChanged || PackageRoleChanged;

    /// <summary>Kullanıcı yeni bir fiyat mı yazdı? Saklı fiyatın geri gönderilmesi sayılmaz.</summary>
    public bool Explicit => SuppliedPrice is not null && (IsNew || SuppliedPrice != StoredPrice);

    /// <summary>
    /// Fırsat satırı: yetkisiz kullanıcı fiyat alanını göremez ve gönderemez, reddetmek satırı kilitlerdi. Bu yüzden ret yerine birim
    /// değişiminde fiyat listeden yeniden çözülür, miktar değişiminde elle fiyat korunur.
    /// </summary>
    public bool RepricesInsteadOfDenying { get; init; }
}

internal sealed record LinePriceDecision(decimal UnitPrice, bool? Overridden, LineVolumeAction Discount, bool Denied = false);

/// <summary>
/// Satır fiyatı ve hacim indirimi için ortak karar (veritabanı yok): elle fiyatlı satıra hacim indirimi uygulanmaz, fiyatla ilgisiz
/// güncelleme fiyatı ve anlık görüntüyü değiştirmez.
/// </summary>
internal static class LinePricing
{
    public static decimal UnitPriceOf(decimal listTotal, decimal quantity) =>
        decimal.Round(listTotal / quantity, 6, MidpointRounding.AwayFromZero);

    public static bool NeedsPreviousCatalogPrice(LinePriceInput input) =>
        !input.Explicit && !input.IsNew && !input.ProductChanged && input.StoredOverridden is null && input.PriceRelevant;

    public static LinePriceDecision Decide(LinePriceInput input)
    {
        decimal stored = input.StoredPrice ?? 0m;

        if (input.Explicit)
        {
            decimal supplied = input.SuppliedPrice!.Value;
            if (supplied == input.CatalogPrice)
            {
                return new LinePriceDecision(supplied, false, LineVolumeAction.Apply);
            }

            return new LinePriceDecision(supplied, true, LineVolumeAction.Clear, Denied: !input.CanManual);
        }

        if (input.IsNew || input.ProductChanged)
        {
            // Katalog fiyatı yoksa buraya yalnız elle fiyat yetkisiyle gelinir: saklı (geri gönderilen) fiyat elle fiyat olarak kalır.
            return input.CatalogPrice is { } price
                ? new LinePriceDecision(price, false, LineVolumeAction.Apply)
                : new LinePriceDecision(stored, true, LineVolumeAction.Clear);
        }

        if (input.RepricesInsteadOfDenying && !input.CanManual && input.UnitChanged && input.CatalogPrice is { } repriced)
        {
            return new LinePriceDecision(repriced, false, LineVolumeAction.Apply);
        }

        if (input.StoredOverridden == true)
        {
            // Fiyat boş gönderilirse yetkili kullanıcı katalog fiyatına döner.
            if (input.SuppliedPrice is null && input.CanManual && input.CatalogPrice is { } reset)
            {
                return new LinePriceDecision(reset, false, LineVolumeAction.Apply);
            }

            return Preserve(input, stored);
        }

        if (!input.PriceRelevant)
        {
            return new LinePriceDecision(stored, input.StoredOverridden, LineVolumeAction.Keep);
        }

        // Eski satır: saklı fiyat eski katalog fiyatından farklıysa elle verilmiş sayılır.
        if (input.StoredOverridden is null && input.PreviousCatalogPrice != input.StoredPrice)
        {
            return Preserve(input, stored);
        }

        return input.CatalogPrice is { } catalog
            ? new LinePriceDecision(catalog, false, LineVolumeAction.Apply)
            : new LinePriceDecision(stored, true, LineVolumeAction.Clear);
    }

    // Elle fiyat korunur. Teklifte yetkisiz kullanıcı elle fiyatı, fiyat göndermese de yeni miktar, birim ya da role taşıyamaz; yalnız
    // yeni katalog fiyatını gönderirse satır sistem fiyatına döner.
    private static LinePriceDecision Preserve(LinePriceInput input, decimal stored)
    {
        if (input.CanManual || !input.PriceRelevant || input.RepricesInsteadOfDenying)
        {
            return new LinePriceDecision(stored, true, LineVolumeAction.Clear);
        }

        return input.SuppliedPrice is { } supplied && supplied == input.CatalogPrice
            ? new LinePriceDecision(supplied, false, LineVolumeAction.Apply)
            : new LinePriceDecision(stored, true, LineVolumeAction.Clear, Denied: true);
    }
}
