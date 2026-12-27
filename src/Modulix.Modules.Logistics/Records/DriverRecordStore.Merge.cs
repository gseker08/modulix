using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

internal sealed partial class DriverRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken)
    {
        var count = await Referencing(field, fromId).CountAsync(cancellationToken);

        // Kişi başına tek sürücü kartı olur; taşıyıcı alanında böyle bir sınır yoktur.
        var clash = field == "personId" && count > 0 && await Referencing(field, toId).AnyAsync(cancellationToken);
        return new(count, clash
            ? [$"Sürücü kartı: iki kişinin de sürücü kartı var ({count} kayıt çakışıyor). Birleştirmeden önce kartlardan birini kaldırın."]
            : []);
    }

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), field == "personId" ? x => x.PersonId = toId : x => x.CarrierPartyId = toId, cancellationToken);

    private IQueryable<Driver> Referencing(string field, Guid id) => field switch
    {
        "personId" => Context.Data.Set<Driver>().Where(x => x.PersonId == id),
        "carrierPartyId" => Context.Data.Set<Driver>().Where(x => x.CarrierPartyId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
