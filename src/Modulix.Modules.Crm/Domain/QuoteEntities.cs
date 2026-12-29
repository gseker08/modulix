namespace Modulix.Modules.Crm.Domain;

// Teklif (ADR-0019). Başlık ve kalemler tenant iş veritabanındadır (RLS'li). Toplamlar ve durumlar sunucu tarafından yazılır;
// istemciden gelen toplam kabul edilmez (QuoteCalculator tek kaynaktır).

/// <summary>
/// Teklif sürümü. Aynı <see cref="FamilyId"/> altındaki sürümler revizyonlardır (V1, V2...); fırsata değil, ticari teklife aittir.
/// Ticari durum, iç onay ve gönderim durumu ayrı alanlardır. Sunulmuş sürümün ticari içeriği yerinde değişmez.
/// </summary>
public sealed class Quote : CrmEntity, IOwnedEntity
{
    public const int NumberMaxLength = 30;
    public const int TitleMaxLength = 200;
    public const int TextMaxLength = 4000;
    public const int StatusMaxLength = 20;
    public const int CurrencyLength = 3;
    public const int ReasonMaxLength = 500;

    /// <summary>Tenant içinde benzersiz numara (TK-20261029-AB12CD); revizyonlar aynı numarayı <see cref="RevisionNo"/> ile paylaşır.</summary>
    public string QuoteNumber { get; internal set; } = string.Empty;

    /// <summary>Teklif ailesi: ilk sürümün kimliği. Tüm revizyonlar aynı aileyi taşır.</summary>
    public Guid FamilyId { get; internal set; }

    public int RevisionNo { get; internal set; } = 1;

    public string Title { get; internal set; } = string.Empty;

    public string? Description { get; internal set; }

    public Guid CompanyId { get; internal set; }

    public Guid? ContactId { get; internal set; }

    /// <summary>İsteğe bağlı; fırsat olmadan da teklif açılır, bir fırsata birden çok teklif bağlanabilir.</summary>
    public Guid? OpportunityId { get; internal set; }

    public Guid? PriceListId { get; internal set; }

    public Guid? OwnerId { get; internal set; }

    /// <summary><see cref="Quotes.QuoteStatus"/>.</summary>
    public string Status { get; internal set; } = Quotes.QuoteStatus.Draft;

    /// <summary><see cref="Quotes.QuoteApprovalStatus"/>.</summary>
    public string ApprovalStatus { get; internal set; } = Quotes.QuoteApprovalStatus.NotRequired;

    /// <summary><see cref="Quotes.QuoteDeliveryStatus"/>.</summary>
    public string DeliveryStatus { get; internal set; } = Quotes.QuoteDeliveryStatus.NotSent;

    /// <summary>Ret, iptal ve revizyon gerekçesi (son geçişin nedeni).</summary>
    public string? StatusReason { get; internal set; }

    public DateOnly IssueDate { get; internal set; }

    /// <summary>Geçerlilik bitişi (anı). Kabul anında yeniden denetlenir.</summary>
    public DateTimeOffset? ValidUntil { get; internal set; }

    public string Currency { get; internal set; } = "TRY";

    /// <summary>Raporlama para birimi ve kur: yalnızca doluysa kur sabitlenmiştir (kaynak, gün ile birlikte).</summary>
    public string? ReportingCurrency { get; internal set; }

    public decimal? ExchangeRate { get; internal set; }

    public DateOnly? ExchangeRateDate { get; internal set; }

    public bool PriceIncludesTax { get; internal set; }

    /// <summary>Teklifin hesaplandığı kural sürümü; tenant ayarı sonradan değişse de tarihsel teklif bu sürümle okunur.</summary>
    public int CalculationPolicyVersion { get; internal set; } = 1;

    /// <summary><see cref="Modulix.Core.Contracts.Pricing.QuoteDiscountKind"/> adı (None, Percent, Amount).</summary>
    public string DocumentDiscountKind { get; internal set; } = "None";

    public decimal DocumentDiscountValue { get; internal set; }

    public string? PaymentTerms { get; internal set; }

    public string? DeliveryTerms { get; internal set; }

    public string? CommercialTerms { get; internal set; }

    /// <summary>Müşteriye hiçbir çıktıda gösterilmeyen iç not.</summary>
    public string? InternalNotes { get; internal set; }

    // ---- Sunucu hesabı (QuoteCalculator); istemci yazamaz.

    public decimal ListTotal { get; internal set; }

    public decimal DiscountTotal { get; internal set; }

    public decimal NetTotal { get; internal set; }

    public decimal TaxTotal { get; internal set; }

    public decimal GrossTotal { get; internal set; }

    /// <summary>
    /// Toplam indirimin liste toplamına oranı (%, 2 hane; 0-100). Veritabanında <see cref="ListTotal"/> ve <see cref="DiscountTotal"/>'dan
    /// hesaplanan kalıcı sütundur (ADR-0061 dilim 2): eski teklifler de geriye dönük doldurma olmadan değer taşır, kural koşulunda ve
    /// süzgeçte sorgulanabilir. Bellekteki değer <see cref="QuoteDiscount.Percent"/> ile aynı formülle yazılır; veritabanı yazılan değeri yok sayar.
    /// </summary>
    public decimal DiscountPercent { get; internal set; }

    /// <summary>Seçilmemiş opsiyonel/alternatif kalemlerin ana toplamdan ayrı net tutarı.</summary>
    public decimal OptionalNet { get; internal set; }

    /// <summary>Tekrarlayan tutarların dönem başına özeti (JSON); sözleşme süresi olmadan toplam üretilmez.</summary>
    public string? RecurringSummary { get; internal set; }

    public DateTimeOffset? CalculatedAt { get; internal set; }

    // ---- Yaşam döngüsü zamanları

    public DateTimeOffset? PresentedAt { get; internal set; }

    public DateTimeOffset? DecidedAt { get; internal set; }

    /// <summary>Sunulduğu anda sabitlenen müşteri ünvanı; sonradan firma kartı değişse de belge aynı kalır.</summary>
    public string? CustomerNameSnapshot { get; internal set; }

    public const int ServiceScopeSnapshotMaxLength = 8000;

    /// <summary>
    /// Sunulduğu anda sabitlenen hizmet kapsamı (ADR-0029 Dilim F3): bağlı fırsatın o andaki kapsamı, faaliyet adlarıyla birlikte JSON dizi
    /// (<c>[{"code","name"}]</c>). Katalogda ad değişse ya da faaliyet pasife alınsa da sunulmuş teklif aynı kalır. Fırsat yoksa ya da kapsamı
    /// boşsa null; yalnızca sunum eylemiyle yazılır, revizyon ve kopyada taşınmaz (yeni taslak sunulurken yeniden sabitlenir).
    /// </summary>
    public string? ServiceScopeSnapshot { get; internal set; }

    /// <summary>
    /// Teklifte seçili indirim politikalarının kopyası (JSON; <c>QuoteDiscountState</c>): ad, oran/tutar ve sınırlar seçim anında sabitlenir,
    /// politika tanımı sonradan değişse de teklif etkilenmez. Seçim yoksa null.
    /// </summary>
    public string? DiscountPolicies { get; internal set; }

    /// <summary>Ana toplama giren satırlardaki politika indirimi toplamı (<see cref="DiscountTotal"/> içindedir).</summary>
    public decimal PolicyDiscountTotal { get; internal set; }

    /// <summary>Kayıt gövdesindeki <c>discountPolicyIds</c> alanı (yalnız yazılır, haritalanmaz). Null ise seçim korunur, boş dizi kaldırır.</summary>
    internal System.Text.Json.Nodes.JsonArray? PendingDiscountPolicyIds { get; set; }

    public Guid? CreatedBy { get; internal set; }

    public Guid? UpdatedBy { get; internal set; }
}

/// <summary>
/// Teklif kalemi. Ürün kodu/adı/açıklaması, birim fiyat ve vergi oranı kalemde kopya olarak durur; katalog değişse de teklif değişmez.
/// <see cref="StableKey"/> revizyonlar arasında aynı kalemi izler (revizyon karşılaştırması).
/// </summary>
public sealed class QuoteLine : CrmEntity
{
    public const int NameMaxLength = 200;
    public const int CodeMaxLength = 50;
    public const int TextMaxLength = 2000;
    public const int KindMaxLength = 20;

    public Guid QuoteId { get; internal set; }

    public Guid StableKey { get; internal set; }

    public int Position { get; internal set; }

    public string? GroupName { get; internal set; }

    /// <summary><see cref="Quotes.QuoteLineKind"/>.</summary>
    public string Kind { get; internal set; } = Quotes.QuoteLineKind.Product;

    public Guid? ProductId { get; internal set; }

    public string? ProductCode { get; internal set; }

    public string Name { get; internal set; } = string.Empty;

    public string? Description { get; internal set; }

    public decimal Quantity { get; internal set; } = 1m;

    public Guid? UnitId { get; internal set; }

    public string? UnitName { get; internal set; }

    public decimal UnitPrice { get; internal set; }

    public string DiscountKind { get; internal set; } = "None";

    public decimal DiscountValue { get; internal set; }

    public decimal TaxRatePercent { get; internal set; }

    public string? TaxCode { get; internal set; }

    /// <summary><see cref="Modulix.Core.Contracts.Pricing.QuoteLineRole"/> adı.</summary>
    public string Role { get; internal set; } = "Standard";

    public bool IsSelected { get; internal set; }

    /// <summary>Paket bileşeniyse paket ana satırının <see cref="StableKey"/> değeri.</summary>
    public Guid? ParentStableKey { get; internal set; }

    /// <summary>
    /// Birim fiyat elle mi verildi? null: bu alandan önceki satır (bilinmiyor), false: sistem fiyatı, true: elle. Elle fiyatlı satıra
    /// hacim indirimi uygulanmaz.
    /// </summary>
    public bool? PriceOverridden { get; internal set; }

    // ---- Hacim indirimi anlık görüntüsü (sunucu yazar)

    public Guid? VolumeDiscountListId { get; internal set; }

    public string? VolumeDiscountListName { get; internal set; }

    public decimal VolumeDiscountPercent { get; internal set; }

    public decimal VolumeDiscountUnitAmount { get; internal set; }

    /// <summary>Satırın toplam hacim indirimi tutarı.</summary>
    public decimal VolumeDiscount { get; internal set; }

    /// <summary>Satırın politika indirimi: yüzdeli politika payı ile tutarlı politika payı.</summary>
    public decimal PolicyDiscount { get; internal set; }

    /// <summary>Boşsa tek seferlik; doluysa dönem (Monthly, Yearly...).</summary>
    public string? RecurringPeriod { get; internal set; }

    /// <summary>Yetkili kullanıcıya özel maliyet bilgisi; yetkisiz yanıtlara hiç konmaz.</summary>
    public decimal? UnitCost { get; internal set; }

    // ---- Ek ücret kuralından üretim (ADR-0018 devamı, Dilim 2c)

    /// <summary>
    /// Doluysa satır bir ek ücret kuralından sunucuca üretilmiştir (<see cref="SurchargeRule"/>): kalem değildir, elle düzenlenemez ve silinemez,
    /// teklif taslakken her yeniden hesapta kural sonuçlarından yeniden kurulur. Teklif başına kural başına en çok bir satır vardır.
    /// </summary>
    public Guid? SourceRuleId { get; internal set; }

    /// <summary>
    /// Doluysa satır bir paketin zorunlu bileşeninden sunucuca üretilmiştir (kaynak <see cref="ProductComponent"/> kimliği; yabancı anahtar değil, kopya).
    /// Tek başına silinemez, miktarı elle değiştirilemez; paket miktarı ya da ürünü değişince sunucu günceller.
    /// </summary>
    public Guid? SourceComponentId { get; internal set; }

    /// <summary>Satırı üreten kuralın o andaki sürümü (sunum sonrası tarihsel izleme için).</summary>
    public long? SourceRuleVersion { get; internal set; }

    /// <summary>Kuralın teklifte görünüm seçimi (<c>SurchargeRules.Presentations</c>); yalnızca üretilmiş satırda dolu. Müşteri belgesinin satırı nasıl göstereceğini belirler.</summary>
    public string? SurchargePresentation { get; internal set; }

    // ---- Sunucu hesabı

    public bool Included { get; internal set; } = true;

    public decimal ListAmount { get; internal set; }

    public decimal LineDiscount { get; internal set; }

    public decimal DocumentDiscountShare { get; internal set; }

    public decimal Net { get; internal set; }

    public decimal Tax { get; internal set; }

    public decimal Gross { get; internal set; }

    /// <summary>
    /// Kayıt gövdesindeki <c>properties</c> alanı (yalnız yazılır, haritalanmaz): ürün ailesi özellik değerlerinin tam kümesi.
    /// Null ise gövdede alan yoktur. <c>QuoteLinePropertyService</c> kayıt kaydedilirken işler.
    /// </summary>
    internal System.Text.Json.Nodes.JsonArray? PendingProperties { get; set; }

    /// <summary>
    /// Özellik değerlerinin okunur özeti (haritalanmaz; değerler ayrı tablodadır). Kayıt deposu okurken ve güncellerken doldurur,
    /// böylece denetim farkında özellik değişikliği görünür.
    /// </summary>
    internal string? PropertySummary { get; set; }
}

/// <summary>
/// Teklif satırının ürün ailesi özellik değeri. Özellik adı, veri türü ve seçenek etiketi anlık kopya olarak durur;
/// aile tanımı sonradan değişse ya da silinse de teklif aynı kalır. Satır silinince değerler de silinir.
/// </summary>
public sealed class QuoteLinePropertyValue : CrmEntity
{
    public const int KeyMaxLength = 64;
    public const int NameMaxLength = 200;
    public const int DataTypeMaxLength = 20;
    public const int ValueMaxLength = 2000;
    public const int OptionLabelMaxLength = 200;

    public Guid QuoteLineId { get; internal set; }

    public string PropertyKey { get; internal set; } = string.Empty;

    public string PropertyName { get; internal set; } = string.Empty;

    public string DataType { get; internal set; } = string.Empty;

    public string? Value { get; internal set; }

    /// <summary>Seçenek türünde seçilen seçeneğin o anki etiketi.</summary>
    public string? OptionLabel { get; internal set; }
}

/// <summary>Teklif tarihçesi: her geçiş (kim, ne zaman, hangi durumdan hangisine, gerekçe). Eklenir, değişmez.</summary>
public sealed class QuoteEvent : CrmEntity
{
    public Guid QuoteId { get; internal set; }

    public string Kind { get; internal set; } = string.Empty;

    public Guid? ActorId { get; internal set; }

    public string? FromStatus { get; internal set; }

    public string? ToStatus { get; internal set; }

    public string? Reason { get; internal set; }
}
