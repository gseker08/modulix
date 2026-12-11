namespace Modulix.Modules.Crm.Pricing;

/// <summary>Fiyat kalemi hesabı isteği: liste para birimi, ürün, kalem birimi, yöntem, yüzde ve yuvarlama üçlüsü.</summary>
public sealed record PriceItemRequest(
    string ListCurrency,
    Guid ProductId,
    Guid? UnitId,
    string Method,
    decimal? Percent,
    string RoundingPolicy,
    string? RoundingOption,
    decimal? RoundingAmount);

/// <summary>
/// Hesap sonucu. Yöntem açıklaması maliyet ya da liste fiyatı tutarı içermez (maliyet gizliliği); hata kodu <see cref="Modulix.Core.Contracts.Pricing.PricingErrors"/> anahtarıdır.
/// </summary>
public sealed record PriceItemResult(
    decimal? ItemUnitPrice,
    decimal? BaseUnitPrice,
    decimal? RoundingDifference,
    string? MethodDescription,
    string? ErrorCode,
    string? ErrorMessage)
{
    public bool IsSuccess => ErrorCode is null;

    public static PriceItemResult Fail(string code, string message) => new(null, null, null, null, code, message);
}

/// <summary>Amount dışı yöntemli kalemin birim fiyatını ürün verisinden hesaplar (salt okunur; hiçbir şey kaydetmez).</summary>
public interface IPriceItemResolver
{
    Task<PriceItemResult> ResolveAsync(PriceItemRequest request, CancellationToken cancellationToken);

    /// <summary>Fiyat listesinin para birimi; liste bu firmada yoksa null (başka firmanın listesi görünmez).</summary>
    Task<string?> ListCurrencyAsync(Guid priceListId, CancellationToken cancellationToken);
}
