using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Logistics.Domain;

namespace Modulix.Modules.Logistics.Records;

internal sealed partial class TransportRequestRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        new(await Referencing(field, fromId).CountAsync(cancellationToken), []);

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), field switch
        {
            "customerPartyId" => x => x.CustomerPartyId = toId,
            "senderPartyId" => x => x.SenderPartyId = toId,
            _ => x => x.ReceiverPartyId = toId,
        }, cancellationToken);

    private IQueryable<TransportRequest> Referencing(string field, Guid id) => field switch
    {
        "customerPartyId" => Context.Data.Set<TransportRequest>().Where(x => x.CustomerPartyId == id),
        "senderPartyId" => Context.Data.Set<TransportRequest>().Where(x => x.SenderPartyId == id),
        "receiverPartyId" => Context.Data.Set<TransportRequest>().Where(x => x.ReceiverPartyId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}

internal sealed partial class ShipmentRecordStore : IReferenceMover
{
    public async Task<ReferenceMovePlan> PlanRepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        new(await Referencing(field, fromId).CountAsync(cancellationToken), []);

    public Task<int> RepointAsync(string field, Guid fromId, Guid toId, CancellationToken cancellationToken) =>
        ReferenceMove.ApplyAsync(Referencing(field, fromId), field switch
        {
            "customerPartyId" => x => x.CustomerPartyId = toId,
            "senderPartyId" => x => x.SenderPartyId = toId,
            _ => x => x.ReceiverPartyId = toId,
        }, cancellationToken);

    private IQueryable<Shipment> Referencing(string field, Guid id) => field switch
    {
        "customerPartyId" => Context.Data.Set<Shipment>().Where(x => x.CustomerPartyId == id),
        "senderPartyId" => Context.Data.Set<Shipment>().Where(x => x.SenderPartyId == id),
        "receiverPartyId" => Context.Data.Set<Shipment>().Where(x => x.ReceiverPartyId == id),
        _ => throw new NotSupportedException($"{EntityKey}.{field} taşınamaz."),
    };
}
