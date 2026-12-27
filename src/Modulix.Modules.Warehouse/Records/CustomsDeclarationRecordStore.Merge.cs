using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Records;

internal sealed partial class CustomsDeclarationRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken)
    {
        var count = await Referencing(field, fromId).CountAsync(cancellationToken);

        // İthalatçı ile müşavir aynı taraf olamaz: diğer alanı hedefe bakan satır birleşince kurala aykırı olur.
        var clashes = field == "importerPartyId"
            ? await Referencing(field, fromId).CountAsync(x => x.BrokerPartyId == toId, cancellationToken)
            : await Referencing(field, fromId).CountAsync(x => x.ImporterPartyId == toId, cancellationToken);
        return new(count, clashes == 0
            ? []
            : [$"Gümrük beyannamesi: {clashes} kayıtta ithalatçı ile müşavir birleşince aynı taraf olur. Birleştirmeden önce bu kayıtlarda ithalatçıyı ya da müşaviri değiştirin."]);
    }

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), field == "importerPartyId" ? x => x.ImporterPartyId = toId : x => x.BrokerPartyId = toId, cancellationToken);

    private IQueryable<CustomsDeclaration> Referencing(string field, Guid id) => field switch
    {
        "importerPartyId" => Context.Data.Set<CustomsDeclaration>().Where(x => x.ImporterPartyId == id),
        "brokerPartyId" => Context.Data.Set<CustomsDeclaration>().Where(x => x.BrokerPartyId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
