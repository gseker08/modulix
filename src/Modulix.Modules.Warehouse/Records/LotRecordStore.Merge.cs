using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Records;

internal sealed partial class LotRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        new(await Referencing(field, fromId).CountAsync(cancellationToken), []);

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), field == "ownerPartyId" ? x => x.OwnerPartyId = toId : x => x.BillToPartyId = toId, cancellationToken);

    private IQueryable<Lot> Referencing(string field, Guid id) => field switch
    {
        "ownerPartyId" => Context.Data.Set<Lot>().Where(x => x.OwnerPartyId == id),
        "billToPartyId" => Context.Data.Set<Lot>().Where(x => x.BillToPartyId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
