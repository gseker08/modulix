using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

internal sealed partial class LaneRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken)
    {
        var source = await Referencing(field, fromId).AsNoTracking().ToListAsync(cancellationToken);
        var target = await Referencing(field, toId).AsNoTracking().Where(l => l.IsActive).ToListAsync(cancellationToken);

        // Etkin kayıtlarda aynı firma + rol + rota + taşıma türü tek olur (boş taşıma türü ayrı değerdir).
        var clashes = source.Count(s => s.IsActive && target.Any(t => RouteKey(s) == RouteKey(t)));
        return new(source.Count, clashes == 0
            ? []
            : [$"Güzergâh: {clashes} etkin güzergâh iki kayıtta da tanımlı. Birleştirmeden önce mükerrer güzergâhlardan birini pasife alın."]);
    }

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), x => x.PartyId = toId, cancellationToken);

    // Veritabanı dizini büyük/küçük harfe duyarsız karşılaştırır; anahtarlar da öyle eşleştirilir.
    private static (string, string, string, string, string, string) RouteKey(Lane lane) =>
        (lane.Role, lane.OriginKey.ToUpperInvariant(), lane.OriginCountry.ToUpperInvariant(), lane.DestinationKey.ToUpperInvariant(),
            lane.DestinationCountry.ToUpperInvariant(), (lane.TransportModeKey ?? string.Empty).ToUpperInvariant());

    private IQueryable<Lane> Referencing(string field, Guid id) => field switch
    {
        "partyId" => Context.Data.Set<Lane>().Where(x => x.PartyId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
