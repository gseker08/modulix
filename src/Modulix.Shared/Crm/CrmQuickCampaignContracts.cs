namespace Modulix.Shared.Crm;

/// <summary>
/// Hızlı kampanya çalıştırma isteği: liste seçimindeki hedeflerin her biri için bir aktivite açılır.
/// <paramref name="Type"/>: call, task, meeting, email. <paramref name="OwnerMode"/>: me, record-owner, user (user için <paramref name="OwnerId"/> şart).
/// <paramref name="TargetType"/>: company, contact, lead; en çok 200 hedef.
/// </summary>
public sealed record RunQuickCampaignRequest(
    string Name, string Type, string OwnerMode, string Subject, string TargetType, IReadOnlyList<Guid> TargetIds,
    Guid? OwnerId = null, string? Body = null, DateTimeOffset? DueAt = null);

/// <summary>Atlanan ya da başarısız olan hedef; <paramref name="Reason"/> kısa kod (not-found, activity-failed).</summary>
public sealed record QuickCampaignSkippedItemDto(Guid TargetId, string TargetName, string Status, string? Reason);

/// <summary>Çalıştırma sonucu: <paramref name="Status"/> Completed ya da Partial; created + skipped + failed = total.</summary>
public sealed record QuickCampaignResultDto(
    Guid Id, string Status, int Total, int Created, int Skipped, int Failed, IReadOnlyList<QuickCampaignSkippedItemDto> SkippedItems);

/// <summary>Hızlı kampanya (liste ve ayrıntı).</summary>
public sealed record QuickCampaignDto(
    Guid Id, string Name, string ActivityType, string OwnerMode, Guid? OwnerUserId, string Subject, string? Body, DateTimeOffset? DueAt,
    string TargetType, string Status, int TotalCount, int CreatedCount, int SkippedCount, int FailedCount, Guid? RunBy, DateTimeOffset CreatedAt);

/// <summary>Kampanyanın hedef satırı.</summary>
public sealed record QuickCampaignTargetDto(
    Guid Id, Guid QuickCampaignId, string TargetType, Guid TargetId, string TargetName, string Status, string? Reason, Guid? ActivityId);

/// <summary>
/// Ortak (segment) hedef kimliklerini CRM kayıt kimliklerine çevirme isteği (dilim 6b). <paramref name="TargetType"/>: company (core.party kimliği),
/// contact (core.person kimliği), lead (kimlik aynı); en çok 200 kimlik.
/// </summary>
public sealed record MapSharedTargetsRequest(string TargetType, IReadOnlyList<Guid> Ids);

/// <summary>Eşlenen hedef: CRM kayıt kimliği ve görünen ad.</summary>
public sealed record MappedTargetDto(Guid Id, string Name);

/// <summary>Eşleme sonucu; bulunamayan ya da okuma kapsamı dışındaki kimlikler atlanır ve <paramref name="Skipped"/> ile sayılır.</summary>
public sealed record MapSharedTargetsResult(string TargetType, IReadOnlyList<MappedTargetDto> Targets, int Skipped);
