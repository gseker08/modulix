using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Fleet.Domain;

namespace Modulix.Modules.Fleet.Records;

internal sealed partial class VehicleRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        new(await Referencing(field, fromId).CountAsync(cancellationToken), []);

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), x => x.CarrierPartyId = toId, cancellationToken);

    private IQueryable<Vehicle> Referencing(string field, Guid id) => field switch
    {
        "carrierPartyId" => Context.Data.Set<Vehicle>().Where(x => x.CarrierPartyId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
