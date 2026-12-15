using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Crm.Domain;
using Modulix.Shared.Crm;

namespace Modulix.Modules.Crm.Records;

/// <summary>
/// Segment hedeflerinin ortak kimliklerini (firmada core.party, kişide core.person) CRM kayıt kimliğine çevirir ve her kaydı çağıranın
/// okuma izni ve kapsamıyla boru hattından okur; bulunamayan ya da okunamayan kimlik atlanır. Hızlı kampanya akışının ilk adımıdır.
/// </summary>
internal sealed class QuickCampaignTargetMapper(CrmStoreContext context, IRecordPipeline pipeline)
{
    public async Task<RecordResult<MapSharedTargetsResult>> MapAsync(MapSharedTargetsRequest request, CancellationToken cancellationToken)
    {
        string type = request.TargetType ?? string.Empty;
        List<Guid> ids = [.. (request.Ids ?? []).Take((QuickCampaign.MaxTargets * 5) + 1).Distinct()];

        List<RecordFieldError> errors = [];
        if (!QuickCampaignTargetType.All.Contains(type))
        {
            errors.Add(new RecordFieldError("targetType", CrmMessages.QuickCampaign.InvalidTargetType));
        }

        if (ids.Count == 0)
        {
            errors.Add(new RecordFieldError("ids", CrmMessages.QuickCampaign.NoTargets));
        }
        else if (ids.Count > QuickCampaign.MaxTargets)
        {
            errors.Add(new RecordFieldError("ids", CrmMessages.QuickCampaign.TooManyTargets(QuickCampaign.MaxTargets)));
        }

        if (errors.Count > 0)
        {
            return RecordResult<MapSharedTargetsResult>.Fail(RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed, errors);
        }

        // Ortak kimlik → CRM kimliği; eşi olmayan kimlik doğrudan kayıt kimliği sayılmaz (atlanır).
        List<Guid> crmIds = type switch
        {
            QuickCampaignTargetType.Company => await context.Data.Set<Company>().AsNoTracking()
                .Where(c => ids.Contains(c.PartyId)).Select(c => c.Id).ToListAsync(cancellationToken),
            QuickCampaignTargetType.Contact => await context.Data.Set<Contact>().AsNoTracking()
                .Where(c => ids.Contains(c.PersonId)).Select(c => c.Id).ToListAsync(cancellationToken),
            _ => ids,
        };

        string entityKey = type switch
        {
            QuickCampaignTargetType.Company => CrmModule.Entities.Company,
            QuickCampaignTargetType.Contact => CrmModule.Entities.Contact,
            _ => CrmModule.Entities.Lead,
        };

        List<MappedTargetDto> targets = [];
        foreach (Guid crmId in crmIds)
        {
            RecordResult<RecordData> found = await pipeline.GetAsync(new RecordRef(entityKey, crmId), cancellationToken);
            if (found.IsSuccess)
            {
                targets.Add(new MappedTargetDto(crmId, Name(type, found.Value!)));
            }
        }

        return RecordResult<MapSharedTargetsResult>.Ok(new MapSharedTargetsResult(type, targets, ids.Count - targets.Count));
    }

    private static string Name(string type, RecordData record)
    {
        string? Text(string field) => record.Values[field]?.GetValue<string>();

        string name = type switch
        {
            QuickCampaignTargetType.Company => Text("name") ?? string.Empty,
            QuickCampaignTargetType.Contact => string.Join(' ', new[] { Text("firstName"), Text("lastName") }.Where(n => !string.IsNullOrWhiteSpace(n))),
            _ => Text("subject") ?? string.Empty,
        };
        name = name.Trim();
        return name.Length == 0 ? record.Id.ToString() : name;
    }
}
