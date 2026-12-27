using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Fleet.Domain;

namespace Modulix.Modules.Fleet.Records;

internal sealed partial class MaintenanceRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        new(await Referencing(field, fromId).CountAsync(cancellationToken), []);

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), x => x.SupplierPartyId = toId, cancellationToken);

    private IQueryable<MaintenanceRecord> Referencing(string field, Guid id) => field switch
    {
        "supplierPartyId" => Context.Data.Set<MaintenanceRecord>().Where(x => x.SupplierPartyId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
