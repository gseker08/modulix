using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Modules;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Core.Contracts.Tenancy;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Marketing.Contracts;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Kampanya yanıtından fırsat açma sözleşmesinin CRM uygulaması (ADR-0025): fırsat kayıt boru hattından, çağıranın kimliği ve yetkisiyle açılır. Ortak firma kimliği
/// CRM firmasına boru hattı görünürlüğüyle çevrilir; kişi o firmayla etkin ilişkiliyse fırsata kişi olarak yazılır. Aşama ve para birimi varsayılanlarla dolar.
/// Çağrı başka modülün ucundan geldiği için CRM'in salt okunur (süresi bitmiş) olup olmadığı burada denetlenir.
/// </summary>
internal sealed class CrmCampaignOpportunities(
    IRecordPipeline pipeline,
    CampaignLinkTrust trust,
    ITenantContextAccessor tenant,
    IModuleWriteAccess writeAccess,
    IModuleData data) : ICampaignOpportunities
{
    public async Task<CampaignOpportunityResult> CreateAsync(CampaignOpportunityRequest request, CancellationToken cancellationToken)
    {
        if (tenant.Current is not { } current || !await writeAccess.IsWritableAsync(current.TenantId, CrmModule.ModuleKey, cancellationToken))
        {
            return new CampaignOpportunityResult(null, null, Unavailable: true);
        }

        var companies = await pipeline.QueryAsync(ByFilter(CrmModule.Entities.Company, "partyId", request.CompanyPartyId), cancellationToken);
        if (!companies.IsSuccess)
        {
            return Failure(companies.Error!);
        }

        if (companies.Value!.Items.Count == 0)
        {
            return new CampaignOpportunityResult(null, null, CompanyNotFound: true);
        }

        var companyId = companies.Value.Items[0].Id;
        var values = new JsonObject
        {
            ["title"] = Cut(request.Title, Opportunity.TitleMaxLength),
            ["description"] = request.Description is { } description ? Cut(description, Opportunity.TextMaxLength) : null,
            ["companyId"] = companyId.ToString(),
            ["campaignId"] = request.CampaignId.ToString(),
        };
        if (request.PersonId is { } personId && await ContactOfAsync(personId, companyId, cancellationToken) is { } contactId)
        {
            values["contactId"] = contactId.ToString();
        }

        if (request.OwnerId is { } owner)
        {
            values["ownerId"] = owner.ToString();
        }

        // Kampanya bağı: kimliği kampanyanın sahibi modül verdi (CampaignLinkTrust).
        using var allowed = trust.Allow(request.CampaignId);
        var created = await pipeline.CreateAsync(new RecordCommand(CrmModule.Entities.Opportunity, null, values), cancellationToken);
        return created.IsSuccess ? new CampaignOpportunityResult(created.Value!.Id, null) : Failure(created.Error!);
    }

    /// <summary>Çağıranın görebildiği ve firmaya bağlı (asıl firması ya da bitmemiş ilişki) CRM kişisi; yoksa fırsat kişisiz açılır.</summary>
    private async Task<Guid?> ContactOfAsync(Guid personId, Guid companyId, CancellationToken cancellationToken)
    {
        var page = await pipeline.QueryAsync(ByFilter(CrmModule.Entities.Contact, "personId", personId), cancellationToken);
        if (!page.IsSuccess || page.Value!.Items.Count == 0)
        {
            return null;
        }

        var contactId = page.Value.Items[0].Id;
        var linked = await data.Set<Contact>().AsNoTracking().AnyAsync(c => c.Id == contactId && c.CompanyId == companyId, cancellationToken)
            || await data.Set<CompanyContact>().AsNoTracking().AnyAsync(l => l.CompanyId == companyId && l.ContactId == contactId && l.EndDate == null, cancellationToken);
        return linked ? contactId : null;
    }

    private static RecordQuery ByFilter(string entity, string filter, Guid value) =>
        new(entity, 1, 1, null, new Dictionary<string, string> { [filter] = value.ToString() });

    private static CampaignOpportunityResult Failure(RecordError error) => new(
        null,
        error.Message,
        Unavailable: error.Code is RecordErrorCode.FeatureNotLicensed or RecordErrorCode.NoActiveTenant,
        Forbidden: error.Code == RecordErrorCode.PermissionDenied);

    private static string Cut(string value, int max) => value.Trim() is { } text && text.Length > max ? text[..max] : value.Trim();
}
