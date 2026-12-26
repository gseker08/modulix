namespace Modulix.Shared.Accounting;

/// <summary>
/// Siparişten satış faturası (dilim 5): hangi sipariş kalemlerinin faturalanacağı. <c>Quantity</c> verilmezse kalemin kalan faturalanabilir miktarının
/// tamamı alınır.
/// </summary>
public sealed record FromOrderLineRequest(Guid OrderLineId, decimal? Quantity = null);

/// <summary>
/// Siparişten fatura isteği. Cari, siparişin firması ve seçilen şirketin carisidir (<c>CompanyId</c> verilmelidir). <c>Lines</c> verilmezse siparişin
/// kalan faturalanabilir bütün kalemleri alınır. Fatura taslak olarak açılır; kesim ayrı adımdır.
/// </summary>
public sealed record FromOrderRequest(
    Guid OrderId, Guid CompanyId, DateOnly? InvoiceDate = null, DateOnly? DueDate = null, string? Notes = null,
    IReadOnlyList<FromOrderLineRequest>? Lines = null);

/// <summary>Önizleme kalemi: siparişteki etkin miktar, o ana dek faturalanan, kalan, bu faturada alınacak miktar ve sunucunun hesapladığı tutarlar.</summary>
public sealed record FromOrderPreviewLineDto(
    Guid OrderLineId, int Position, string Name, string? UnitName, decimal OrderedQuantity, decimal BilledQuantity, decimal RemainingQuantity,
    decimal Quantity, decimal UnitPrice, decimal TaxRatePercent, decimal Net, decimal Tax, decimal Gross)
{
    /// <summary>Teslim ayarı açıkken teslimata göre faturalanabilecek toplam miktar; sınırsız kalemde ve ayar kapalıyken null.</summary>
    public decimal? DeliveredQuantity { get; init; }
}

/// <summary>Siparişten fatura önizlemesi (yazmaz): cari, para birimi, kalemler, toplamlar ve uyarılar (ör. birim fiyat yuvarlaması).</summary>
public sealed record FromOrderPreviewDto(
    Guid OrderId, string OrderNumber, Guid AccountId, string? AccountName, string Currency, IReadOnlyList<FromOrderPreviewLineDto> Lines,
    decimal NetTotal, decimal TaxTotal, decimal GrossTotal, IReadOnlyList<string> Warnings)
{
    /// <summary>Firma ayarı: ürün kalemleri yalnızca teslim edilen miktar kadar faturalanır.</summary>
    public bool DeliveredOnly { get; init; }
}
