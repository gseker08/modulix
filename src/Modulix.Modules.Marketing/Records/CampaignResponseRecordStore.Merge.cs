using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Marketing.Domain;

namespace Modulix.Modules.Marketing.Records;

/// <summary>
/// Kişi birleştirmede yanıtların ve teslimat satırlarının kişi bağı taşınır (ADR-0013). Teslimatın kayıt deposu olmadığı için burada
/// sayılır ve taşınır; günlük satırıdır, sürümü yoktur ve <c>UpdatedAt</c> gönderim zamanlamasında kullanıldığı için değiştirilmez.
/// </summary>
internal sealed partial class CampaignResponseRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken)
    {
        EnsureKnown(field);
        var count = await Responses(fromId).CountAsync(cancellationToken) + await Deliveries(fromId).CountAsync(cancellationToken);
        return new ReferenceMovePlan(count, []);
    }

    public async Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken)
    {
        EnsureKnown(field);
        var responses = await Responses(fromId).ToListAsync(cancellationToken);
        foreach (var response in responses)
        {
            response.PersonId = toId;

            // Elle eklenen kişi yanıtında hedef de kişinin kendisidir; iletiye bağlı yanıtta hedef gönderim kaydındaki gibi kalır.
            if (response.ResponderKind == ResponderKinds.Person && response.TargetId == fromId)
            {
                response.TargetId = toId;
            }

            response.Touch();
        }

        var deliveries = await Deliveries(fromId).ToListAsync(cancellationToken);
        foreach (var delivery in deliveries)
        {
            delivery.PersonId = toId;
        }

        return responses.Count + deliveries.Count;
    }

    private IQueryable<CampaignResponse> Responses(Guid personId) => Context.Data.Set<CampaignResponse>().Where(r => r.PersonId == personId);

    private IQueryable<CampaignDelivery> Deliveries(Guid personId) => Context.Data.Set<CampaignDelivery>().Where(d => d.PersonId == personId);

    private void EnsureKnown(string field)
    {
        if (field != "personId")
        {
            throw new NotSupportedException($"{EntityKey}.{field} taşınamaz.");
        }
    }
}
