namespace Modulix.Modules.Marketing.Contracts;

// Kampanya yanıtından fırsat (ADR-0025). Pazarlama modülü CRM'in alanlarını bilmez: ortak firma ve kişi kimliklerini bu sözleşmeyle verir, fırsatı fırsat alanını
// sağlayan modül (CRM) açar. Kampanya kimliği fırsata kayıt bağı olarak yazılır (bkz. CampaignLeadRequest).

/// <summary><see cref="CompanyPartyId"/> ve <see cref="PersonId"/> ortak (core) kayıt kimlikleridir; sağlayan modül kendi kayıtlarına çevirir.</summary>
public sealed record CampaignOpportunityRequest(
    string Title,
    string? Description,
    Guid CompanyPartyId,
    Guid? PersonId,
    Guid? OwnerId,
    Guid CampaignId);

/// <summary>
/// Sonuç: oluştuysa fırsat kimliği, oluşmadıysa nedeni. <see cref="Unavailable"/>: fırsat modülü bu tenant için kapalı, salt okunur ya da kurulu değil;
/// <see cref="Forbidden"/>: çağıranın fırsat açma (ya da firma okuma) yetkisi yok; <see cref="CompanyNotFound"/>: firma yok ya da çağıran göremiyor.
/// </summary>
public sealed record CampaignOpportunityResult(Guid? OpportunityId, string? Error, bool Unavailable = false, bool Forbidden = false, bool CompanyNotFound = false)
{
    public bool IsCreated => OpportunityId is not null;
}

/// <summary>Fırsat açma sözleşmesi. Fırsat, çağıranın kimliği ve yetkisiyle kayıt boru hattından açılır (izin, kapsam, audit, olay).</summary>
public interface ICampaignOpportunities
{
    Task<CampaignOpportunityResult> CreateAsync(CampaignOpportunityRequest request, CancellationToken cancellationToken);
}
