using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Persistence;
using Modulix.Modules.Warehouse.Domain;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>Kapasite hesabının dar satırı: lokasyon, parti ve bakiye ile stok kartının birim ölçüleri.</summary>
internal sealed record CapacityRow(Guid LocationId, Guid LotId, decimal Quantity, decimal? UnitWeightKg, decimal? UnitVolumeM3, decimal? UnitsPerPallet)
{
    public CapacityLine Line => new(Quantity, UnitWeightKg, UnitVolumeM3, UnitsPerPallet);
}

/// <summary>Verilen lokasyonların sıfırdan büyük bakiyelerini okur; toplama ve palet tavanı <see cref="CapacityRules"/>'tadır.</summary>
internal static class CapacityUsageQuery
{
    public static async Task<List<CapacityRow>> CapacityRowsAsync(
        this IModuleData data, IQueryable<Guid> locationIds, CancellationToken cancellationToken) =>
        await (from balance in data.Set<StockBalance>().AsNoTracking()
               where balance.Quantity > 0 && locationIds.Contains(balance.LocationId)
               join lot in data.Set<Lot>().AsNoTracking() on balance.LotId equals lot.Id
               join item in data.Set<StockItem>().AsNoTracking() on lot.StockItemId equals item.Id
               select new CapacityRow(balance.LocationId, balance.LotId, balance.Quantity, item.UnitWeightKg, item.UnitVolumeM3, item.UnitsPerPallet))
            .ToListAsync(cancellationToken);
}
