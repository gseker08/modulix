namespace Modulix.Modules.Warehouse.Domain;

/// <summary>Lokasyonun kapasite sınırları; tanımsız ölçü <c>null</c>.</summary>
public readonly record struct CapacityLimits(decimal? Pallet, decimal? WeightKg, decimal? VolumeM3)
{
    public bool Any => Pallet is not null || WeightKg is not null || VolumeM3 is not null;
}

/// <summary>Bir parti + lokasyon bakiyesi ve stok kartının isteğe bağlı birim ölçüleri.</summary>
public readonly record struct CapacityLine(decimal Quantity, decimal? UnitWeightKg, decimal? UnitVolumeM3, decimal? UnitsPerPallet);

/// <summary>
/// Kullanım ve doluluk. Kullanım, ölçüsü olan satırlardan toplanır; stok varken hiçbir satırda ölçü yoksa <c>null</c>'dur.
/// <see cref="Percent"/> sınırı tanımlı ve kullanımı hesaplanabilen ölçülerin en yükseğidir (100 ile sınırlanmaz); hiçbiri yoksa <c>null</c>.
/// <see cref="MissingMeasure"/>, sınırı tanımlı bir ölçünün en az bir satırda bulunmadığını söyler (kullanım eksik hesaplanmıştır).
/// </summary>
public readonly record struct CapacityUsage(
    decimal? Pallets, decimal? WeightKg, decimal? VolumeM3, decimal? Percent, bool MissingMeasure);

/// <summary>Kapasite ve doluluğun tek formülü (saf). Palet her parti + lokasyon satırında yukarı yuvarlanır.</summary>
public static class CapacityRules
{
    public static decimal? PalletsOf(CapacityLine line) =>
        line.UnitsPerPallet is { } perPallet ? Math.Ceiling(line.Quantity / perPallet) : null;

    public static decimal? WeightOf(CapacityLine line) => line.Quantity * line.UnitWeightKg;

    public static decimal? VolumeOf(CapacityLine line) => line.Quantity * line.UnitVolumeM3;

    public static CapacityUsage Usage(CapacityLimits limits, IEnumerable<CapacityLine> lines)
    {
        List<CapacityLine> stocked = [.. lines.Where(l => l.Quantity > 0)];
        var (pallets, missingPallet) = Sum(stocked, PalletsOf);
        var (weight, missingWeight) = Sum(stocked, WeightOf);
        var (volume, missingVolume) = Sum(stocked, VolumeOf);
        var missing = (limits.Pallet is not null && missingPallet)
            || (limits.WeightKg is not null && missingWeight)
            || (limits.VolumeM3 is not null && missingVolume);

        return new CapacityUsage(pallets, weight, volume, Highest(Ratio(pallets, limits.Pallet), Ratio(weight, limits.WeightKg), Ratio(volume, limits.VolumeM3)), missing);
    }

    /// <summary>
    /// Tesis doluluğu: her ölçü için Σ kullanım / Σ kapasite (yalnızca o ölçüsü hesaplanabilen lokasyonlar), üç oranın en büyüğü.
    /// </summary>
    public static decimal? Total(IEnumerable<(CapacityLimits Limits, CapacityUsage Usage)> locations)
    {
        var all = locations.ToList();

        decimal? Of(Func<CapacityLimits, decimal?> limit, Func<CapacityUsage, decimal?> used)
        {
            var rows = all.Where(x => limit(x.Limits) is not null && used(x.Usage) is not null).ToList();
            return rows.Count == 0 ? null : Ratio(rows.Sum(x => used(x.Usage)), rows.Sum(x => limit(x.Limits)));
        }

        return Highest(Of(l => l.Pallet, u => u.Pallets), Of(l => l.WeightKg, u => u.WeightKg), Of(l => l.VolumeM3, u => u.VolumeM3));
    }

    /// <summary>
    /// Giriş sonrası hedefteki satırlar sınırı aşıyor mu? Yalnızca giren kartta ölçüsü olan boyutlar denetlenir; sınıra eşitlik kabul edilir.
    /// </summary>
    public static (bool Applies, bool Pallet, bool Weight, bool Volume) Check(
        CapacityLimits limits, CapacityLine incoming, IReadOnlyCollection<CapacityLine> after)
    {
        var usage = Usage(limits, after);
        var pallet = limits.Pallet is not null && incoming.UnitsPerPallet is not null;
        var weight = limits.WeightKg is not null && incoming.UnitWeightKg is not null;
        var volume = limits.VolumeM3 is not null && incoming.UnitVolumeM3 is not null;
        return (
            pallet || weight || volume,
            pallet && usage.Pallets > limits.Pallet,
            weight && usage.WeightKg > limits.WeightKg,
            volume && usage.VolumeM3 > limits.VolumeM3);
    }

    private static (decimal? Total, bool Missing) Sum(List<CapacityLine> lines, Func<CapacityLine, decimal?> measure)
    {
        var values = lines.Select(measure).ToList();
        var known = values.OfType<decimal>().ToList();
        return (lines.Count > 0 && known.Count == 0 ? null : known.Sum(), known.Count < values.Count);
    }

    private static decimal? Ratio(decimal? used, decimal? limit) =>
        used is { } u && limit is > 0 ? Math.Round(u * 100m / limit.Value, 2, MidpointRounding.AwayFromZero) : null;

    private static decimal? Highest(params decimal?[] values) => values.Max();
}
