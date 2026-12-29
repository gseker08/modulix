namespace Modulix.Shared.Marketing;

// Kampanya yanıtı (ADR-0025, dilim 7). Tür: Interested, Question, MeetingRequest, NotInterested, OptOut, Complaint, Other.
// Durum: New, InProgress, Converted (lead'e ya da fırsata dönüştü), Closed. Yanıt gönderilmiş bir iletiye (teslimat satırı) bağlanır ya da elle eklenir (DeliveryId boş GUID).
// Yanıt veren türü (elle): Company, Person, Lead, New. Kanal: Phone, Appointment, Letter, Email, Other.

public sealed record CampaignResponseDto(
    Guid Id,
    long Version,
    Guid CampaignId,
    Guid? RunId,
    Guid DeliveryId,
    Guid TargetId,
    Guid? PersonId,
    string Kind,
    string? Note,
    DateTimeOffset ReceivedAt,
    string Status,
    Guid? OwnerId,
    Guid? LeadId,
    Guid? ActivityId,
    DateTimeOffset? OptOutAppliedAt,
    string? ClosedReason,
    Guid? CreatedBy,
    Guid? UpdatedBy,
    string? ResponderKind = null,
    string? Channel = null,
    string? PromotionCode = null,
    Guid? SourceActivityId = null,
    Guid? OpportunityId = null,
    string? GuestFirstName = null,
    string? GuestLastName = null,
    string? GuestCompanyName = null,
    string? GuestEmail = null,
    string? GuestPhone = null,
    string? ResponderName = null);

/// <summary>
/// Yanıt kaydı. <paramref name="DeliveryId"/> verilirse ileti sağlayıcıya verilmiş (kabul edildi ya da sonucu belirsiz) olmalıdır; kampanya, çalıştırma, hedef ve yanıt veren
/// iletiden alınır. Boşsa elle yanıttır: kampanya, kanal ve yanıt veren zorunludur. Guest* alanları yalnızca <c>ResponderKind = "New"</c> içindir.
/// </summary>
public sealed record RegisterCampaignResponseRequest(
    Guid? DeliveryId,
    string Kind,
    string? Note = null,
    DateTimeOffset? ReceivedAt = null,
    Guid? CampaignId = null,
    string? ResponderKind = null,
    Guid? ResponderId = null,
    string? GuestFirstName = null,
    string? GuestLastName = null,
    string? GuestCompanyName = null,
    string? GuestEmail = null,
    string? GuestPhone = null,
    string? Channel = null,
    string? PromotionCode = null,
    Guid? SourceActivityId = null);

/// <summary>
/// Eylem isteği. Kapatma ve yeniden açmada gerekçe zorunludur. <paramref name="CompanyPartyId"/> yalnızca <c>convert-to-opportunity</c> içindir: kişi yanıtında
/// zorunludur, firma yanıtında yok sayılır.
/// </summary>
public sealed record ResponseActionRequest(long? Version = null, string? Reason = null, Guid? CompanyPartyId = null);
