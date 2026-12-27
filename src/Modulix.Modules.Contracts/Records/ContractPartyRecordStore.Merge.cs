using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Contracts.Domain;

namespace Modulix.Modules.Contracts.Records;

internal sealed partial class ContractPartyRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        new(await Referencing(field, fromId).CountAsync(cancellationToken), []);

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), field == "partyId" ? x => x.PartyId = toId : x => x.PersonId = toId, cancellationToken);

    private IQueryable<ContractParty> Referencing(string field, Guid id) => field switch
    {
        "partyId" => Context.Data.Set<ContractParty>().Where(x => x.PartyId == id),
        "personId" => Context.Data.Set<ContractParty>().Where(x => x.PersonId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
