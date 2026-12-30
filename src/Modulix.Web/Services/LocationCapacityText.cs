using Modulix.Shared.Records;
using Modulix.Shared.Warehouse;

namespace Modulix.Web.Services;

/// <summary>Lokasyon kapasitesi ve kullanımının liste ve pencere metinleri.</summary>
public static class LocationCapacityText
{
    /// <summary>"24 palet · 18.000 kg"; tanımlı sınır yoksa <c>null</c>.</summary>
    public static string? Limits(RecordResponse location)
    {
        List<string> parts = [];
        if (WarehouseLabels.Optional(location, "palletCapacity") is { } pallets)
        {
            parts.Add(Texts.Get("warehouse.capacity.pallets", WarehouseLabels.Number(pallets)));
        }

        if (WarehouseLabels.Optional(location, "weightCapacityKg") is { } weight)
        {
            parts.Add(Texts.Get("warehouse.capacity.kg", WarehouseLabels.Number(weight)));
        }

        if (WarehouseLabels.Optional(location, "volumeCapacityM3") is { } volume)
        {
            parts.Add(Texts.Get("warehouse.capacity.m3", WarehouseLabels.Number(volume)));
        }

        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    /// <summary>En dolu ölçünün "kullanım / sınır" metni (ör. "18 / 24 palet").</summary>
    public static string? Fullest(WarehouseLocationUsageDto usage)
    {
        (string Key, decimal? Used, decimal? Limit)[] measures =
        [
            ("warehouse.capacity.usedPallets", usage.PalletsUsed, usage.PalletCapacity),
            ("warehouse.capacity.usedKg", usage.WeightUsedKg, usage.WeightCapacityKg),
            ("warehouse.capacity.usedM3", usage.VolumeUsedM3, usage.VolumeCapacityM3),
        ];
        var fullest = measures.Where(m => m.Used is not null && m.Limit > 0).OrderByDescending(m => m.Used / m.Limit).FirstOrDefault();
        return fullest.Key is null ? null : Texts.Get(fullest.Key, WarehouseLabels.Number(fullest.Used!.Value), WarehouseLabels.Number(fullest.Limit!.Value));
    }
}
