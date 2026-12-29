namespace Modulix.Modules.Marketing.Domain;

// Kampanya ve hedef kitle entity'leri (ADR-0025, dilim 4). Kampanya, segmentin kendisini değiştirmez; hedef kitle segmentlerden ve elle seçilen
// kayıtlardan oluşur, çalıştırma öncesi dondurulur (AudienceSnapshot) ve izin/engel kontrolü gönderimden önce yeniden yapılır.

public static class CampaignStatuses
{
    /// <summary>Yeni kampanyanın durumu (Dynamics "Proposed").</summary>
    public const string Proposed = "Proposed";

    public const string ReadyToLaunch = "ReadyToLaunch";

    public const string Launched = "Launched";

    public const string Completed = "Completed";

    public const string Cancelled = "Cancelled";

    public const string Suspended = "Suspended";

    /// <summary>Arşivlenen kampanya geçmişte kalır; yeni hedef kitle dondurulamaz. Yalnız arşivle/geri al eylemiyle yazılır.</summary>
    public const string Archived = "Archived";

    /// <summary>Eski "Taslak" durumu: okumada <see cref="Proposed"/> sayılır (yayın sırasında eski sürüm bu değeri yazabilir).</summary>
    public const string LegacyDraft = "Draft";

    public static IReadOnlyList<string> All { get; } = [Proposed, ReadyToLaunch, Launched, Completed, Cancelled, Suspended, Archived];
}

public static class CampaignTypes
{
    public const string Advertisement = "Advertisement";

    public const string DirectMarketing = "DirectMarketing";

    public const string Event = "Event";

    public const string CoBranding = "CoBranding";

    public const string Other = "Other";

    public static IReadOnlyList<string> All { get; } = [Advertisement, DirectMarketing, Event, CoBranding, Other];
}

public static class AudienceModes
{
    public const string Include = "Include";

    /// <summary>Hariç tutma, dahil etmenin önüne geçer.</summary>
    public const string Exclude = "Exclude";

    public static IReadOnlyList<string> All { get; } = [Include, Exclude];
}

/// <summary>
/// Kampanya: tür, teklif, dönem, mali beklenti, sorumlu ve hedef kitle kuralı. Hedef türü (firma/kişi/lead) ve kanal oluşturulduktan sonra değişmez; karışık türler tek
/// kitlede birleştirilmez. İçerik, onay, planlama ve gönderim sonraki dilimlerdedir.
/// </summary>
public sealed class Campaign : MarketingEntity, IOwnedEntity
{
    public const int CodeMaxLength = 40;
    public const int NameMaxLength = 150;
    public const int DescriptionMaxLength = 1000;
    public const int PurposeMaxLength = 200;
    public const int RoleMaxLength = 100;
    public const int UtmMaxLength = 80;
    public const int TopicMaxLength = 40;
    public const int OfferMaxLength = 2000;
    public const int MessageMaxLength = 256;
    public const int PromotionCodeMaxLength = 128;

    public string Code { get; internal set; } = string.Empty;

    public string Name { get; internal set; } = string.Empty;

    public string? Description { get; internal set; }

    /// <summary>Eski "Amaç" alanı: değeri <see cref="Offer"/>'a taşındı, artık yazılmaz ve okunmaz; sütun sonraki sürümde kaldırılacak.</summary>
    public string? Purpose { get; internal set; }

    /// <summary>Kampanya türü (<see cref="CampaignTypes"/>).</summary>
    public string Type { get; internal set; } = CampaignTypes.Other;

    /// <summary>Sunulan teklif.</summary>
    public string? Offer { get; internal set; }

    public string? Message { get; internal set; }

    public string? PromotionCode { get; internal set; }

    public string Target { get; internal set; } = SegmentTargets.Company;

    /// <summary>Email, Phone, Sms ya da WhatsApp (CommunicationChannel adı).</summary>
    public string Channel { get; internal set; } = "Email";

    /// <summary>Firma hedefinde kişi seçme kuralı (RecipientRule adı); kişi ve lead hedefinde kullanılmaz.</summary>
    public string RecipientRule { get; internal set; } = "PrimaryContact";

    /// <summary>Yalnızca <c>Role</c> kuralında: aranan ilişki rolü.</summary>
    public string? RecipientRole { get; internal set; }

    /// <summary>Hedef başına en çok alıcı; boşsa sınır yok.</summary>
    public int? MaxPerTarget { get; internal set; }

    public DateOnly? StartsOn { get; internal set; }

    public DateOnly? EndsOn { get; internal set; }

    /// <summary>Gerçekleşen dönem (bilgi amaçlı; çalıştırma penceresi planlanan tarihlerdir).</summary>
    public DateOnly? ActualStartsOn { get; internal set; }

    public DateOnly? ActualEndsOn { get; internal set; }

    /// <summary>Beklenen yanıt yüzdesi (0-100).</summary>
    public int? ExpectedResponsePercent { get; internal set; }

    /// <summary>Kaynak/UTM (ADR-0025, dilim 7): yanıttan açılan lead'e geçer. Boşsa varsayılan: kaynak "kampanya", ortam kanal, kampanya kodu.</summary>
    public string? UtmSource { get; internal set; }

    public string? UtmMedium { get; internal set; }

    public string? UtmCampaign { get; internal set; }

    /// <summary>
    /// İletişim konusu anahtarı (ADR-0025, dilim 14; çekirdekteki <c>ICommunicationTopics</c>). Doluysa alıcılardan bu konudan çıkmış olanlara gönderilmez;
    /// boşsa konu tercihi uygulanmaz. Konu pazarlama izni vermez, yalnızca daraltır.
    /// </summary>
    public string? Topic { get; internal set; }

    /// <summary>Maliyet (ADR-0025, dilim 8): planlanan bütçe ve gerçekleşen maliyet, <see cref="CostCurrency"/> para biriminde. Kur dönüşümü yoktur; farklı para birimleri toplanmaz.</summary>
    public decimal? Budget { get; internal set; }

    /// <summary>Eski elle girilen maliyet: <see cref="MiscCost"/>'a taşındı, artık yazılmaz ve okunmaz; sütun sonraki sürümde kaldırılacak.</summary>
    public decimal? ActualCost { get; internal set; }

    /// <summary>Çeşitli maliyet: toplam maliyet, etkinlik maliyetleri + bu tutardır (saklanmaz, okumada hesaplanır).</summary>
    public decimal? MiscCost { get; internal set; }

    public decimal? ExpectedRevenue { get; internal set; }

    public string CostCurrency { get; internal set; } = "TRY";

    public Guid? OwnerId { get; internal set; }

    /// <summary>Kampanyanın fiyat listesi (CRM kimliği; yabancı anahtar yoktur). Adı ve erişimi CRM sözleşmesinden çözülür.</summary>
    public Guid? PriceListId { get; internal set; }

    /// <summary>Şablon kampanya: düzenlenir ama kitle dondurma, çalıştırma, dağıtım, yanıt ve CRM bağı kabul etmez. Yalnız şablon eylemiyle değişir.</summary>
    public bool IsTemplate { get; internal set; }

    /// <summary>Kampanyanın kopyalandığı kayıt (sistem alanı; yabancı anahtar yoktur).</summary>
    public Guid? SourceCampaignId { get; internal set; }

    public string Status { get; internal set; } = CampaignStatuses.Proposed;

    public Guid? CreatedBy { get; internal set; }

    public Guid? UpdatedBy { get; internal set; }
}

/// <summary>Hedef kitleye dahil/hariç giren bir segment ya da elle seçilen hedef. Tam olarak biri dolu: <see cref="SegmentId"/> ya da <see cref="TargetId"/>.</summary>
public sealed class CampaignAudienceEntry : MarketingEntity
{
    public const int ReasonMaxLength = 200;

    public Guid CampaignId { get; internal set; }

    public string Mode { get; internal set; } = AudienceModes.Include;

    public Guid? SegmentId { get; internal set; }

    public Guid? TargetId { get; internal set; }

    public string? Reason { get; internal set; }

    public Guid? AddedBy { get; internal set; }
}

/// <summary>Kampanyanın hedef ürünü. <see cref="ProductId"/> CRM ürün kimliğidir (yabancı anahtar yoktur); bağ güncellenmez, eklenir ya da kaldırılır.</summary>
public sealed class CampaignProduct : MarketingEntity
{
    public const int MaxPerCampaign = 100;

    public Guid CampaignId { get; internal set; }

    public Guid ProductId { get; internal set; }
}

/// <summary>Kampanyanın satış belgesi bağı. <see cref="SalesDocumentId"/> CRM satış belgesi kimliğidir (yabancı anahtar yoktur).</summary>
public sealed class CampaignDocument : MarketingEntity
{
    public const int MaxPerCampaign = 100;

    public Guid CampaignId { get; internal set; }

    public Guid SalesDocumentId { get; internal set; }
}

/// <summary>
/// Dondurulmuş hedef kitle (değişmez). Hedefler ve alıcı seçimi o ana göredir; sonradan segment ya da izin değişse bu kayıt değişmez. Kişisel veri
/// kopyalanmaz: yalnızca hedef/kişi/iletişim noktası kimlikleri ve kodlar saklanır; adres gönderimden önce yeniden çözülür ve izin yeniden denetlenir.
/// </summary>
public sealed class AudienceSnapshot : MarketingEntity
{
    public const int RecipientsMaxRows = 50000;

    public Guid CampaignId { get; internal set; }

    public string Target { get; internal set; } = SegmentTargets.Company;

    public string Channel { get; internal set; } = "Email";

    public DateTimeOffset TakenAt { get; internal set; }

    public Guid? TakenBy { get; internal set; }

    public int TargetCount { get; internal set; }

    public int ResolvedTargetCount { get; internal set; }

    public int PersonCount { get; internal set; }

    public int UniqueAddressCount { get; internal set; }

    public int EligibleCount { get; internal set; }

    public int ExcludedCount { get; internal set; }

    /// <summary>JSON: elenen alıcıların neden → sayı dağılımı.</summary>
    public string Exclusions { get; internal set; } = "{}";

    /// <summary>JSON: alıcısı bulunamayan hedeflerin neden → sayı dağılımı.</summary>
    public string Unresolved { get; internal set; } = "{}";

    /// <summary>JSON: hedefe katkıda bulunan kaynaklar (segment kimliği, sürüm, dahil/hariç, sayı) ve elle seçilenlerin sayısı.</summary>
    public string Sources { get; internal set; } = "[]";

    /// <summary>JSON dizisi: <c>{t: hedef, p: kişi, c: iletişim noktası, s: E|X|U, x: kod}</c> (E uygun, X elendi, U alıcı yok).</summary>
    public string Recipients { get; internal set; } = "[]";
}
