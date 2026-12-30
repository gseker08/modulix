namespace Modulix.Shared.Warehouse;

/// <summary>
/// Bir lokasyonun kapasitesi, kullanımı ve doluluğu (<c>GET /api/warehouse/locations/usage?ids=</c>). Tanımsız sınır <c>null</c>'dur; stok varken
/// hiçbir stok kartında ölçü yoksa kullanım <c>null</c>'dur. <see cref="UsagePercent"/> hesaplanabilen ölçülerin en yükseğidir ve 100'ü geçebilir;
/// <c>null</c> ise yalnızca dolu/boş (<see cref="Occupied"/>) bilinir. <see cref="MissingMeasure"/> kullanımın eksik ölçüyle hesaplandığını söyler.
/// </summary>
public sealed record WarehouseLocationUsageDto(
    Guid LocationId,
    decimal? PalletCapacity,
    decimal? PalletsUsed,
    decimal? WeightCapacityKg,
    decimal? WeightUsedKg,
    decimal? VolumeCapacityM3,
    decimal? VolumeUsedM3,
    decimal? UsagePercent,
    bool Occupied,
    bool MissingMeasure);

/// <summary>Alt ağaca kapasite uygulama isteği: boş değer sınırı temizler; <see cref="Version"/> kök lokasyonun okunan sürümüdür.</summary>
public sealed record WarehouseCapacityApplyRequest(decimal? PalletCapacity, decimal? WeightCapacityKg, decimal? VolumeCapacityM3, long? Version);

/// <summary><see cref="Total"/>: kök ve alt düğüm sayısı; <see cref="Updated"/>: değeri değişen düğüm sayısı.</summary>
public sealed record WarehouseCapacityApplyResult(int Total, int Updated);
