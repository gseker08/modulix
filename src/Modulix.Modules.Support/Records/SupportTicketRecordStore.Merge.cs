using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Support.Domain;

namespace Modulix.Modules.Support.Records;

internal sealed partial class SupportTicketRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        new(await Referencing(field, fromId).CountAsync(cancellationToken), []);

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), field == "partyId" ? x => x.PartyId = toId : x => x.PersonId = toId, cancellationToken);

    private IQueryable<SupportTicket> Referencing(string field, Guid id) => field switch
    {
        "partyId" => Context.Data.Set<SupportTicket>().Where(x => x.PartyId == id),
        "personId" => Context.Data.Set<SupportTicket>().Where(x => x.PersonId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
