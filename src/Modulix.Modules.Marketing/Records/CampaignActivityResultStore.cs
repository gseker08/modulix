using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Marketing.Domain;

namespace Modulix.Modules.Marketing.Records;

/// <summary>
/// Etkinlik dağıtım sonuç günlüğünün ve "son X günde ulaşıldı" geçmişinin okunması. Yazım <see cref="IJournalWriter"/> ile dağıtım servisindedir.
/// Çağıran etkinliğin yetki ve kapsamını kayıt boru hattıyla önceden doğrulamış olmalıdır.
/// </summary>
internal sealed class CampaignActivityResultStore(IModuleData data)
{
    private const int ChunkSize = 500;

    /// <summary>Bu etkinlik için aktivitesi açılmış hedefler (hedef → CRM aktivitesi).</summary>
    public async Task<Dictionary<Guid, Guid>> OpenedAsync(Guid activityId, CancellationToken cancellationToken) =>
        (await data.Set<CampaignActivityResult>().AsNoTracking()
            .Where(r => r.ActivityId == activityId && r.CrmActivityId != null)
            .Select(r => new { r.TargetId, r.CrmActivityId })
            .ToListAsync(cancellationToken))
        .ToDictionary(r => r.TargetId, r => r.CrmActivityId!.Value);

    /// <summary>Güncellenmek üzere izlenen satırlar (hedef → satır).</summary>
    public Task<Dictionary<Guid, CampaignActivityResult>> TrackedAsync(Guid activityId, CancellationToken cancellationToken) =>
        data.Set<CampaignActivityResult>().Where(r => r.ActivityId == activityId).ToDictionaryAsync(r => r.TargetId, cancellationToken);

    public async Task<(IReadOnlyList<CampaignActivityResult> Rows, int Total)> PageAsync(Guid activityId, int page, int size, CancellationToken cancellationToken)
    {
        var query = data.Set<CampaignActivityResult>().AsNoTracking().Where(r => r.ActivityId == activityId);
        var total = await query.CountAsync(cancellationToken);
        var rows = await query.OrderBy(r => r.Outcome).ThenBy(r => r.TargetId).Skip((page - 1) * size).Take(size).ToListAsync(cancellationToken);
        return (rows, total);
    }

    /// <summary>Kesimden sonra gönderim almış (herhangi bir kampanya) ya da başka etkinlikten aktivite açılmış hedefler; hedef ya da kişi eşleşir.</summary>
    public async Task<HashSet<Guid>> RecentlyContactedAsync(
        Guid activityId, List<Guid> ids, Dictionary<Guid, List<Guid>> persons, DateTimeOffset cutoff, CancellationToken cancellationToken)
    {
        var found = new HashSet<Guid>();
        var deliveries = data.Set<CampaignDelivery>().AsNoTracking().Where(d => d.UpdatedAt >= cutoff
            && (d.Status == DeliveryStatuses.Accepted || d.Status == DeliveryStatuses.Unknown || d.Status == DeliveryStatuses.Sending));
        var results = data.Set<CampaignActivityResult>().AsNoTracking()
            .Where(r => r.ActivityId != activityId && r.CrmActivityId != null && r.FirstOpenedAt >= cutoff);

        foreach (var chunk in ids.Chunk(ChunkSize))
        {
            found.UnionWith(await deliveries.Where(d => chunk.Contains(d.TargetId)).Select(d => d.TargetId).ToListAsync(cancellationToken));
            found.UnionWith(await results.Where(r => chunk.Contains(r.TargetId)).Select(r => r.TargetId).ToListAsync(cancellationToken));
        }

        var contacted = new HashSet<Guid>();
        foreach (var chunk in ids.SelectMany(id => persons[id]).Distinct().Select(p => (Guid?)p).Chunk(ChunkSize))
        {
            contacted.UnionWith((await deliveries.Where(d => chunk.Contains(d.PersonId)).Select(d => d.PersonId).ToListAsync(cancellationToken)).Select(p => p!.Value));
            contacted.UnionWith((await results.Where(r => chunk.Contains(r.PersonId)).Select(r => r.PersonId).ToListAsync(cancellationToken)).Select(p => p!.Value));
        }

        found.UnionWith(ids.Where(id => persons[id].Any(contacted.Contains)));
        found.IntersectWith(ids);
        return found;
    }
}
