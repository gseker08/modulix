using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Support.Domain;

namespace Modulix.Modules.Support.Records;

internal sealed partial class TicketRoutingRuleRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        new(await Referencing(field, fromId).CountAsync(cancellationToken), []);

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), x => x.PartyId = toId, cancellationToken);

    private IQueryable<TicketRoutingRule> Referencing(string field, Guid id) => field switch
    {
        "partyId" => Context.Data.Set<TicketRoutingRule>().Where(x => x.PartyId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
