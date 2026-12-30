namespace Modulix.Modules.Crm.Contracts.Sales;

/// <summary>Kampanyanın bağlandığı CRM kaydının türü.</summary>
public enum CampaignReferenceKind
{
    Product,
    SalesDocument,
    PriceList,
}

/// <summary>
/// Bağlanan kaydın durumu: <see cref="Selectable"/> yeni bağ kurulabilir; <see cref="Inactive"/> okunur ama seçilemez (pasif ürün, arşivli belge,
/// yayımlanmamış ya da süresi geçmiş fiyat listesi); <see cref="Unavailable"/> kayıt yok ya da çağıran okuyamıyor.
/// </summary>
public enum CampaignReferenceState
{
    Selectable,
    Inactive,
    Unavailable,
}

/// <param name="Label">Kaydın adı; <see cref="CampaignReferenceState.Unavailable"/> durumunda her zaman null.</param>
/// <param name="Code">Ürün kodu; belge ve fiyat listesinde kod yoktur.</param>
public sealed record CampaignReference(Guid Id, string? Label, string? Code, CampaignReferenceState State);

/// <summary>
/// Kampanyanın hedef ürün, satış belgesi ve fiyat listesi bağlarının salt okunur çözümü. CRM kayıt boru hattından, çağıranın izni, lisansı ve veri
/// kapsamıyla okunur (<c>crm.products.read</c>, <c>crm.sales-documents.read</c>, <c>crm.prices.read</c>).
/// </summary>
public interface ICampaignReferences
{
    /// <summary>İstenen her kimlik için bir sonuç döner (yinelenenler teklenir).</summary>
    Task<IReadOnlyList<CampaignReference>> ResolveAsync(CampaignReferenceKind kind, IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken);

    /// <summary>
    /// Kampanyaya bağlı müşteri adayı ya da fırsat var mı? Veri kapsamı uygulanmaz ve yalnız evet/hayır döner (tenant süzgeci geçerlidir); CRM firmada kapalı ya da lisanssız olsa da bağ varsa evet.
    /// </summary>
    Task<bool> HasCampaignLinksAsync(Guid campaignId, CancellationToken cancellationToken);
}
