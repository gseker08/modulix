using Microsoft.EntityFrameworkCore;
using Modulix.Modules.Warehouse.Domain;
using Modulix.Modules.Warehouse.Lifecycle;

namespace Modulix.Modules.Warehouse.Records;

internal sealed record IssueItem(Guid Id, string Code, string Name, string UnitKey, Guid? ProductId, bool IsActive);

internal sealed record IssueLot(Guid Id, Guid StockItemId, bool Bonded, string UnitKey, bool ItemActive);

internal sealed record IssueLotLabel(string LotNo, string StockItemCode, string StockItemName, string UnitKey);

internal sealed record IssueSource(Guid LotId, string LotNo, Guid OwnerPartyId, Guid LocationId, string LocationCode, decimal Quantity);

/// <summary>
/// Teslimattan depo çıkışının okuma sorguları (tenant filtresi ve RLS uygulanır). İzin ve sipariş görünürlüğü çağıran serviste denetlenir;
/// fiyat ve tutar okunmaz.
/// </summary>
internal sealed class OrderIssueQueries(WarehouseStoreContext context)
{
    /// <summary>Siparişe bağlı bütün hareketler (çıkışlar ve ters kayıtları).</summary>
    public async Task<List<LinkedMovement>> LinkedAsync(Guid orderId, CancellationToken cancellationToken) =>
        await (from m in context.Data.Set<StockMovement>().AsNoTracking()
               join l in context.Data.Set<Lot>().AsNoTracking() on m.LotId equals l.Id
               join i in context.Data.Set<StockItem>().AsNoTracking() on l.StockItemId equals i.Id
               where m.OrderId == orderId
               select new LinkedMovement(
                   m.DeliveryId!.Value, m.OrderLineId!.Value, i.Id, i.Code, i.Name, i.UnitKey, m.Quantity, m.ReversesMovementId != null, m.OccurredAt))
            .ToListAsync(cancellationToken);

    /// <summary>Verilen ürünlere bağlı etkin stok kartları.</summary>
    public async Task<List<IssueItem>> ItemsOfProductsAsync(IReadOnlyList<Guid> productIds, CancellationToken cancellationToken) =>
        await context.Data.Set<StockItem>().AsNoTracking()
            .Where(i => i.IsActive && i.ProductId != null && productIds.Contains(i.ProductId.Value))
            .OrderBy(i => i.Code)
            .Select(i => new IssueItem(i.Id, i.Code, i.Name, i.UnitKey, i.ProductId, i.IsActive))
            .ToListAsync(cancellationToken);

    public Task<IssueItem?> ItemAsync(Guid id, CancellationToken cancellationToken) =>
        context.Data.Set<StockItem>().AsNoTracking().Where(i => i.Id == id)
            .Select(i => new IssueItem(i.Id, i.Code, i.Name, i.UnitKey, i.ProductId, i.IsActive))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<Dictionary<Guid, IssueLot>> LotsAsync(IReadOnlyList<Guid> lotIds, CancellationToken cancellationToken) =>
        await (from l in context.Data.Set<Lot>().AsNoTracking()
               join i in context.Data.Set<StockItem>().AsNoTracking() on l.StockItemId equals i.Id
               where lotIds.Contains(l.Id)
               select new IssueLot(l.Id, i.Id, l.DeclarationLineId != null, i.UnitKey, i.IsActive))
            .ToDictionaryAsync(l => l.Id, cancellationToken);

    /// <summary>Hareketin partisinin ve stok kartının görünen bilgileri (iş olayı için).</summary>
    public Task<IssueLotLabel> LotLabelAsync(Guid lotId, CancellationToken cancellationToken) =>
        (from l in context.Data.Set<Lot>().AsNoTracking()
         join i in context.Data.Set<StockItem>().AsNoTracking() on l.StockItemId equals i.Id
         where l.Id == lotId
         select new IssueLotLabel(l.LotNo, i.Code, i.Name, i.UnitKey))
            .SingleAsync(cancellationToken);

    /// <summary>Kartın çıkış yapılabilecek kaynakları: bakiyesi olan, partisi etkin ve beyannamesiz (K12) parti/lokasyonlar.</summary>
    public async Task<List<IssueSource>> SourcesAsync(Guid stockItemId, CancellationToken cancellationToken) =>
        await (from b in context.Data.Set<StockBalance>().AsNoTracking()
               join l in context.Data.Set<Lot>().AsNoTracking() on b.LotId equals l.Id
               join x in context.Data.Set<Location>().AsNoTracking() on b.LocationId equals x.Id
               where l.StockItemId == stockItemId && l.IsActive && l.DeclarationLineId == null && b.Quantity > 0
               orderby l.LotNo, x.Code
               select new IssueSource(l.Id, l.LotNo, l.OwnerPartyId, x.Id, x.Code, b.Quantity))
            .ToListAsync(cancellationToken);

    /// <summary>Bu tekrar anahtarıyla hareket yazılmış mı?</summary>
    public Task<bool> KeyUsedAsync(string prefix, CancellationToken cancellationToken) =>
        context.Data.Set<StockMovement>().AsNoTracking().AnyAsync(m => m.IdempotencyKey != null && m.IdempotencyKey.StartsWith(prefix), cancellationToken);
}
