using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Modules.Marketing.Contracts;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Kampanya yanıtında yanıt veren seçiminin CRM görünürlüğü (ADR-0025): ortak firma/kişinin CRM kaydı varsa çağıranın onu kayıt boru hattında (izin, veri
/// kapsamı, paylaşım) görebilmesi gerekir. Bir firmanın/kişinin en çok bir CRM kaydı vardır (benzersiz dizin).
/// </summary>
internal sealed class CrmCampaignResponders(IRecordPipeline pipeline, IModuleData data) : ICampaignResponderVisibility
{
    public async Task<IReadOnlySet<Guid>> HiddenCompaniesAsync(IReadOnlyCollection<Guid> partyIds, CancellationToken cancellationToken)
    {
        if (partyIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var known = await data.Set<Company>().AsNoTracking().Where(c => partyIds.Contains(c.PartyId)).Select(c => c.PartyId).ToListAsync(cancellationToken);
        return await HiddenAsync(CrmModule.Entities.Company, "partyIds", "partyId", known, cancellationToken);
    }

    public async Task<IReadOnlySet<Guid>> HiddenPeopleAsync(IReadOnlyCollection<Guid> personIds, CancellationToken cancellationToken)
    {
        if (personIds.Count == 0)
        {
            return new HashSet<Guid>();
        }

        var known = await data.Set<Contact>().AsNoTracking().Where(c => personIds.Contains(c.PersonId)).Select(c => c.PersonId).ToListAsync(cancellationToken);
        return await HiddenAsync(CrmModule.Entities.Contact, "personIds", "personId", known, cancellationToken);
    }

    private async Task<IReadOnlySet<Guid>> HiddenAsync(string entity, string filter, string field, List<Guid> known, CancellationToken cancellationToken)
    {
        var hidden = new HashSet<Guid>(known);
        if (hidden.Count == 0)
        {
            return hidden;
        }

        var query = new RecordQuery(entity, 1, hidden.Count, null, new Dictionary<string, string> { [filter] = string.Join(',', hidden) }) { Bulk = true };
        var visible = await pipeline.QueryAsync(query, cancellationToken);
        if (!visible.IsSuccess)
        {
            // CRM okuma izni ya da lisansı yoksa ortak kayıt denetimi geçerlidir; beklenmeyen başka hatada kayıtlar gizli sayılır.
            return visible.Error!.Code is RecordErrorCode.PermissionDenied or RecordErrorCode.FeatureNotLicensed or RecordErrorCode.UnknownEntity
                ? new HashSet<Guid>()
                : hidden;
        }

        foreach (var item in visible.Value!.Items)
        {
            if (Guid.TryParse(item.Values[field]?.GetValue<string>(), out var id))
            {
                hidden.Remove(id);
            }
        }

        return hidden;
    }
}
