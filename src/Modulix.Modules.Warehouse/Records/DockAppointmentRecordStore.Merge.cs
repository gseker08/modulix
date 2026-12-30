using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Records;

internal sealed partial class DockAppointmentRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        new(await Referencing(field, fromId).CountAsync(cancellationToken), []);

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), x => x.PartyId = toId, cancellationToken);

    private IQueryable<DockAppointment> Referencing(string field, Guid id) => field == "partyId"
        ? Context.Data.Set<DockAppointment>().Where(x => x.PartyId == id)
        : throw new NotSupportedException($"{EntityKey}.{field} taşınamaz.");
}
