namespace Modulix.Shared.Marketing;

// Kampanya ve hedef kitle (ADR-0025, dilim 4). Kanal: Email, Phone, Sms, WhatsApp. Kişi seçme kuralı (yalnızca firma hedefinde):
// PrimaryContact, DecisionMaker, Role, AllContacts, CompanyPoints.
// Durum: Proposed, ReadyToLaunch, Launched, Completed, Cancelled, Suspended, Archived. Tür: Advertisement, DirectMarketing, Event, CoBranding, Other. Hedef kitle satırı durumu: Eligible, Excluded, Unresolved.

/// <summary><c>ActualCost</c> salt okunur toplam maliyettir (etkinlik maliyetleri + <c>MiscCost</c>); tutarlar marketing.financials.read iznine bağlıdır.</summary>
public sealed record CampaignDto(
    Guid Id,
    long Version,
    string Code,
    string Name,
    string? Description,
    string Target,
    string Channel,
    string RecipientRule,
    string? RecipientRole,
    int? MaxPerTarget,
    DateOnly? StartsOn,
    DateOnly? EndsOn,
    Guid? OwnerId,
    string Status,
    Guid? CreatedBy,
    Guid? UpdatedBy,
    string? UtmSource = null,
    string? UtmMedium = null,
    string? UtmCampaign = null,
    decimal? Budget = null,
    decimal? ActualCost = null,
    string? CostCurrency = null,
    string? Topic = null,
    string Type = "Other",
    string? Offer = null,
    string? Message = null,
    string? PromotionCode = null,
    DateOnly? ActualStartsOn = null,
    DateOnly? ActualEndsOn = null,
    int? ExpectedResponsePercent = null,
    decimal? MiscCost = null,
    decimal? ExpectedRevenue = null,
    Guid? PriceListId = null,
    bool IsTemplate = false,
    Guid? SourceCampaignId = null);

/// <summary>Şablon işaretini koyar ya da kaldırır.</summary>
public sealed record CampaignTemplateRequest(long Version = 0, bool? IsTemplate = null);

/// <summary>Durum değiştirme (arşiv dışındaki durumlar).</summary>
public sealed record CampaignStatusRequest(long Version = 0, string? Status = null);

/// <summary>Kod, hedef türü ve kanal oluşturulduktan sonra değiştirilemez (PUT için aynı değerler gönderilir).</summary>
public sealed record SaveCampaignRequest(
    long Version = 0,
    string? Code = null,
    string? Name = null,
    string? Description = null,
    string? Target = null,
    string? Channel = null,
    string? RecipientRule = null,
    string? RecipientRole = null,
    int? MaxPerTarget = null,
    DateOnly? StartsOn = null,
    DateOnly? EndsOn = null,
    Guid? OwnerId = null,
    string? UtmSource = null,
    string? UtmMedium = null,
    string? UtmCampaign = null,
    decimal? Budget = null,
    string? CostCurrency = null,
    string? Topic = null,
    string? Type = null,
    string? Offer = null,
    string? Message = null,
    string? PromotionCode = null,
    DateOnly? ActualStartsOn = null,
    DateOnly? ActualEndsOn = null,
    int? ExpectedResponsePercent = null,
    decimal? MiscCost = null,
    decimal? ExpectedRevenue = null,
    Guid? PriceListId = null);

/// <summary>Kampanyanın hedef ürünü. Bağ güncellenmez; kaldırılıp yeniden eklenir.</summary>
public sealed record CampaignProductDto(Guid Id, long Version, Guid CampaignId, Guid ProductId);

public sealed record SaveCampaignProductRequest(long Version = 0, Guid? CampaignId = null, Guid? ProductId = null);

/// <summary>Kampanyanın satış belgesi bağı. Bağ güncellenmez; kaldırılıp yeniden eklenir.</summary>
public sealed record CampaignDocumentDto(Guid Id, long Version, Guid CampaignId, Guid SalesDocumentId);

public sealed record SaveCampaignDocumentRequest(long Version = 0, Guid? CampaignId = null, Guid? SalesDocumentId = null);

/// <summary>
/// Bağlı CRM kaydının etiketi. <c>State</c>: Selectable, Inactive (pasif, arşivli, yayımsız ya da süresi geçmiş), Unavailable (yok ya da okunamıyor;
/// ad ve kod boş). <c>LinkId</c> bağı kaldırmak içindir; fiyat listesinde boştur.
/// </summary>
public sealed record CampaignReferenceDto(Guid? LinkId, Guid Id, string? Label, string? Code, string State);

public sealed record CampaignReferencesDto(
    IReadOnlyList<CampaignReferenceDto> Products,
    IReadOnlyList<CampaignReferenceDto> Documents,
    CampaignReferenceDto? PriceList);

/// <summary>Kampanya planlama görevi. Durum: Open, InProgress, Done, Cancelled. <c>CompletedAt</c> sunucuda durumdan türer; kampanya oluşturulduktan sonra değişmez.</summary>
public sealed record CampaignTaskDto(
    Guid Id,
    long Version,
    Guid CampaignId,
    string Subject,
    string? Description,
    Guid? AssigneeId,
    DateOnly? DueOn,
    string Status,
    DateTimeOffset? CompletedAt);

public sealed record SaveCampaignTaskRequest(
    long Version = 0,
    Guid? CampaignId = null,
    string? Subject = null,
    string? Description = null,
    Guid? AssigneeId = null,
    DateOnly? DueOn = null,
    string? Status = null);

/// <summary>
/// Kampanya etkinliği. Kanal: Phone, Appointment, Letter, Email, Other; eski tür (PhoneRound, Event, Mail, Other) kanalla birlikte yazılır; durum: Proposed, Pending, InProgress, Done, Cancelled.
/// <c>Budget</c> ve <c>ActualCost</c> marketing.financials.read iznine bağlıdır (izinsiz okuyucuya gelmez, yazılamaz).
/// </summary>
public sealed record CampaignActivityDto(
    Guid Id,
    long Version,
    Guid CampaignId,
    string Subject,
    string Type,
    DateTimeOffset? PlannedStart,
    DateTimeOffset? PlannedEnd,
    decimal? Budget,
    decimal? ActualCost,
    Guid? OwnerId,
    string Status,
    string? Notes,
    DateTimeOffset? DistributedAt = null,
    int? DistributedCount = null,
    string Channel = "Other",
    string? ActivityType = null,
    string Priority = "Normal",
    DateTimeOffset? ActualStart = null,
    DateTimeOffset? ActualEnd = null,
    int? ExcludeContactedWithinDays = null);

public sealed record SaveCampaignActivityRequest(
    long Version = 0,
    Guid? CampaignId = null,
    string? Subject = null,
    string? Type = null,
    DateTimeOffset? PlannedStart = null,
    DateTimeOffset? PlannedEnd = null,
    decimal? Budget = null,
    decimal? ActualCost = null,
    Guid? OwnerId = null,
    string? Status = null,
    string? Notes = null,
    string? Channel = null,
    string? ActivityType = null,
    string? Priority = null,
    DateTimeOffset? ActualStart = null,
    DateTimeOffset? ActualEnd = null,
    int? ExcludeContactedWithinDays = null);

/// <summary>Hedef kitle girdisi: <c>SegmentId</c> ya da <c>TargetId</c>'den tam biri (hedef: taraf, ortak kişi ya da lead kimliği). Mod: Include, Exclude.</summary>
public sealed record CampaignAudienceEntryDto(Guid Id, long Version, Guid CampaignId, string Mode, Guid? SegmentId, Guid? TargetId, string? Reason, Guid? AddedBy);

public sealed record SaveCampaignAudienceEntryRequest(
    long Version = 0, Guid? CampaignId = null, string? Mode = null, Guid? SegmentId = null, Guid? TargetId = null, string? Reason = null);

/// <summary>Dondurulmuş hedef kitle özeti. <c>Exclusions</c>, <c>Unresolved</c> ve <c>Sources</c> JSON metindir (neden → sayı, neden → sayı, kaynak listesi).</summary>
public sealed record AudienceSnapshotDto(
    Guid Id,
    long Version,
    Guid CampaignId,
    string Target,
    string Channel,
    DateTimeOffset TakenAt,
    Guid? TakenBy,
    int TargetCount,
    int ResolvedTargetCount,
    int PersonCount,
    int UniqueAddressCount,
    int EligibleCount,
    int ExcludedCount,
    string Exclusions,
    string Unresolved,
    string Sources);

/// <summary>Dondurulmuş hedef kitle yalnızca hedef kitle eylemiyle oluşur; bu istek biçimi genel uçların gövdesidir ve kabul edilmez.</summary>
public sealed record SaveAudienceSnapshotRequest(long Version = 0);

/// <summary>
/// Sayıların anlamı: <c>Targets</c> hedef firma/kişi/lead; <c>ResolvedTargets</c> alıcısı bulunan hedef; <c>Persons</c> çözümlenen farklı kişi;
/// <c>UniqueAddresses</c> benzersiz iletişim noktası; <c>Eligible</c> uygun alıcı; <c>Excluded</c> elenen alıcı. Hedef başına birden çok kişi olabildiği için
/// alıcı sayısı hedef sayısından farklıdır. <c>Exclusions</c> elenen alıcıların, <c>Unresolved</c> alıcısı bulunamayan hedeflerin neden dağılımıdır.
/// </summary>
public sealed record AudienceSummaryDto(
    int Targets,
    int ResolvedTargets,
    int Persons,
    int UniqueAddresses,
    int Eligible,
    int Excluded,
    IReadOnlyDictionary<string, int> Exclusions,
    IReadOnlyDictionary<string, int> Unresolved);

public sealed record AudienceSourceDto(Guid? SegmentId, string? Name, string Mode, int Count);

public sealed record AudiencePreviewDto(AudienceSummaryDto Summary, IReadOnlyList<AudienceSourceDto> Sources);

public sealed record AudienceRecipientDto(Guid TargetId, string? Label, Guid? PersonId, string Status, string? Code);

public sealed record AudienceRecipientsPageDto(IReadOnlyList<AudienceRecipientDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>Dağıtımda aktivitenin kime açılacağı: hedef kaydın sorumlusu, ben ya da seçilen kullanıcı.</summary>
public static class DistributeOwnerModes
{
    public const string LinkedRecordOwner = "LinkedRecordOwner";
    public const string Me = "Me";
    public const string User = "User";
}

/// <summary>Önizleme ve dağıtımın gövdesi (isteğe bağlı; boşsa hedef kaydın sorumlusu).</summary>
public sealed record DistributeRequest(string? OwnerMode = null, Guid? OwnerUserId = null);

/// <summary>Hedefin atlanma nedeni (tek neden; bu sırayla önceliklidir).</summary>
public static class DistributeSkipReasons
{
    public const string AlreadyOpen = "already-open";
    public const string OptedOut = "opted-out";
    public const string NoContact = "no-contact";
    public const string RecentlyContacted = "recently-contacted";
}

/// <summary>Dağıtımı engelleyen durum (önizlemede bildirilir, dağıtımda 409).</summary>
public static class DistributeBlockCodes
{
    public const string NoEligible = "no-eligible";
    public const string TooMany = "too-many";
}

/// <summary>Dağıtım önizlemesi; kişisel veri taşımaz. <c>Skipped</c> "zaten açık" hedefleri içermez.</summary>
public sealed record DistributePreviewDto(
    int NewTargets,
    int AlreadyOpen,
    IReadOnlyDictionary<string, int> Skipped,
    int SnapshotExcluded,
    DateTimeOffset SnapshotTakenAt,
    string? BlockCode);

/// <summary>Hedef bazında dağıtım sonucu. Sonuç: Created, LinkFailed, Failed, Skipped. Adres taşınmaz.</summary>
public sealed record CampaignActivityResultDto(
    Guid TargetId,
    string Target,
    string? Label,
    string Outcome,
    string? ReasonCode,
    Guid? CrmActivityId,
    DateTimeOffset? FirstOpenedAt,
    DateTimeOffset UpdatedAt);

public sealed record CampaignActivityResultsPageDto(IReadOnlyList<CampaignActivityResultDto> Items, int Page, int PageSize, int TotalCount);

/// <summary>Kapatma önizlemesi; aktivite modülü kapalıysa <c>OpenCount</c> boştur.</summary>
public sealed record CloseCampaignActivityPreviewDto(int? OpenCount);

public sealed record CloseCampaignActivityRequest(decimal? ActualCost = null, DateTimeOffset? ActualEnd = null, bool ConfirmOpenActivities = false);

/// <summary>Kampanyayı kopyalama: yeni kampanyanın adı ve kodu.</summary>
public sealed record CopyCampaignRequest(string Name, string Code);

/// <summary>
/// Kopyaya aktarılmayan kayıtlar. <c>Kind</c>: tasks, activities, task-assignee, activity-owner, audience-include, audience-exclude, products,
/// documents, price-list, topic, financials. <c>Reason</c>: no-permission, inactive, unavailable, inactive-member. Okunamayan kayıtlarda sayı 0'dır.
/// </summary>
public sealed record CampaignCopySkip(string Kind, int Count, string Reason);

public sealed record CampaignCopyResult(Guid Id, IReadOnlyList<CampaignCopySkip> Skipped);
