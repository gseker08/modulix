using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Modulix.Core.Contracts.Authorization;
using Modulix.Core.Contracts.Localization;
using Modulix.Core.Contracts.Persistence;
using Modulix.Core.Contracts.Records;
using Modulix.Modules.Warehouse.Domain;
using Modulix.Shared.Warehouse;

namespace Modulix.Modules.Warehouse.Records;

/// <summary>
/// Lokasyon kapasitesi: kullanım sorgusu ve "alt lokasyonlara da uygula". Kapasite alanlarından biri kullanıcıdan gizliyse (hassas alan)
/// sınırlar ve yüzde döndürülmez. Stok kartı ölçüsü gizliyse (<see cref="HiddenMeasures"/>) o ölçünün kullanımı da döndürülmez.
/// </summary>
internal sealed class LocationCapacityService(IModuleData data, IRecordPipeline pipeline, IRecordAccess access, ICurrentAccess currentAccess)
{
    /// <summary>Alt ağaca uygulamada bir istekte değişebilecek en çok düğüm (kök dahil).</summary>
    public const int MaxSubtreeNodes = 500;

    /// <summary>Kullanım sorgusunda bir istekte verilebilecek en çok lokasyon.</summary>
    public const int MaxUsageIds = 100;

    /// <summary>Lokasyonun hassas sayılabilecek kapasite alanları.</summary>
    public static readonly IReadOnlySet<string> CapacityFields =
        new HashSet<string>(StringComparer.Ordinal) { "palletCapacity", "weightCapacityKg", "volumeCapacityM3" };

    public static async Task<bool> HidesCapacityAsync(IRecordAccess access, CancellationToken cancellationToken) =>
        (await access.GetHiddenFieldsAsync(WarehouseModule.Entities.Location, CapacityFields, cancellationToken)).Overlaps(CapacityFields);

    private static readonly IReadOnlySet<string> MeasureFields =
        new HashSet<string>(StringComparer.Ordinal) { "unitsPerPallet", "unitWeightKg", "unitVolumeM3" };

    /// <summary>Stok kartlarını okuyamayan kullanıcıya hiçbir ölçü açık değildir.</summary>
    public static async Task<HiddenMeasures> HiddenMeasuresAsync(IRecordAccess access, ICurrentAccess currentAccess, CancellationToken cancellationToken)
    {
        if (!await currentAccess.HasPermissionAsync(WarehouseModule.Permissions.StockItemsRead, cancellationToken))
        {
            return new HiddenMeasures(true, true, true);
        }

        var hidden = await access.GetHiddenFieldsAsync(WarehouseModule.Entities.StockItem, MeasureFields, cancellationToken);
        return new HiddenMeasures(hidden.Contains("unitsPerPallet"), hidden.Contains("unitWeightKg"), hidden.Contains("unitVolumeM3"));
    }

    /// <summary>Bu tenant'ta olmayan kimlikler sonuçta yer almaz.</summary>
    public async Task<IReadOnlyList<WarehouseLocationUsageDto>> UsageAsync(IReadOnlyCollection<Guid> ids, CancellationToken cancellationToken)
    {
        var requested = data.Set<Location>().AsNoTracking().Where(l => ids.Contains(l.Id));
        var locations = await requested.OrderBy(l => l.Code).ThenBy(l => l.Id)
            .Select(l => new { l.Id, l.PalletCapacity, l.WeightCapacityKg, l.VolumeCapacityM3 }).ToListAsync(cancellationToken);
        var rows = (await data.CapacityRowsAsync(requested.Select(l => l.Id), cancellationToken)).ToLookup(r => r.LocationId);
        var hidden = await HidesCapacityAsync(access, cancellationToken);
        var measures = await HiddenMeasuresAsync(access, currentAccess, cancellationToken);

        return
        [
            .. locations.Select(l =>
            {
                var limits = hidden ? default : new CapacityLimits(l.PalletCapacity, l.WeightCapacityKg, l.VolumeCapacityM3);
                var usage = measures.Usage(limits, [.. rows[l.Id].Select(r => r.Line)]);
                return new WarehouseLocationUsageDto(
                    l.Id, limits.Pallet, usage.Pallets, limits.WeightKg, usage.WeightKg, limits.VolumeM3, usage.VolumeM3,
                    usage.Percent, rows[l.Id].Any(), usage.MissingMeasure);
            }),
        ];
    }

    /// <summary>
    /// Kök ve bütün alt düğümlere aynı üç değeri yazar (boş değer temizler). Ya hepsi ya hiçbiri; her düğüm boru hattından geçer
    /// (denetim kaydı ve sürüm). Değeri zaten aynı olan düğüm atlanır.
    /// </summary>
    public Task<RecordResult<WarehouseCapacityApplyResult>> ApplyToSubtreeAsync(
        Guid rootId, WarehouseCapacityApplyRequest request, long version, CancellationToken cancellationToken) =>
        pipeline.RunAtomicAsync(async ct =>
        {
            var all = data.Set<Location>().AsNoTracking();
            var root = await all.Where(l => l.Id == rootId).Select(l => new { l.FacilityId, l.Path, l.Version }).SingleOrDefaultAsync(ct);
            if (root is null)
            {
                return Fail(new RecordError(RecordErrorCode.NotFound, ServerMessages.Record.NotFound));
            }

            if (root.Version != version)
            {
                return Fail(new RecordError(RecordErrorCode.Conflict, ServerMessages.Record.ConcurrencyVersion(version, root.Version)));
            }

            var nodes = await all.Where(l => l.FacilityId == root.FacilityId && l.Path.StartsWith(root.Path))
                .OrderBy(l => l.Path)
                .Select(l => new { l.Id, l.Version, l.PalletCapacity, l.WeightCapacityKg, l.VolumeCapacityM3 })
                .Take(MaxSubtreeNodes + 1)
                .ToListAsync(ct);
            if (nodes.Count > MaxSubtreeNodes)
            {
                return Fail(new RecordError(
                    RecordErrorCode.ValidationFailed, ServerMessages.Record.ValidationFailed,
                    [new RecordFieldError("id", WarehouseMessages.Location.SubtreeTooLarge(MaxSubtreeNodes))]));
            }

            // Kapasite gizliyse atlama yapılmaz: güncellenen sayısı gizli değeri ele vermemeli, kararı boru hattı verir.
            var hidden = await HidesCapacityAsync(access, ct);
            var updated = 0;
            foreach (var node in nodes)
            {
                if (!hidden && node.PalletCapacity == request.PalletCapacity && node.WeightCapacityKg == request.WeightCapacityKg
                    && node.VolumeCapacityM3 == request.VolumeCapacityM3)
                {
                    continue;
                }

                var values = new JsonObject
                {
                    ["palletCapacity"] = request.PalletCapacity,
                    ["weightCapacityKg"] = request.WeightCapacityKg,
                    ["volumeCapacityM3"] = request.VolumeCapacityM3,
                };
                var result = await pipeline.UpdateAsync(new RecordCommand(WarehouseModule.Entities.Location, node.Id, values, node.Version), ct);
                if (!result.IsSuccess)
                {
                    return Fail(result.Error!);
                }

                updated++;
            }

            return RecordResult<WarehouseCapacityApplyResult>.Ok(new WarehouseCapacityApplyResult(nodes.Count, updated));
        }, cancellationToken);

    private static RecordResult<WarehouseCapacityApplyResult> Fail(RecordError error) => RecordResult<WarehouseCapacityApplyResult>.Fail(error);
}

/// <summary>
/// Kullanıcıdan gizli stok kartı ölçüleri. Gizli ölçünün kullanımı döndürülmez; o ölçüde sınır tanımlıysa yüzde de döndürülmez
/// (kullanım / sınır oranından birim ölçü türetilemesin). Dolu/boş bilgisi etkilenmez.
/// </summary>
internal readonly record struct HiddenMeasures(bool Pallet, bool Weight, bool Volume)
{
    public bool Affects(CapacityLimits limits) =>
        (Pallet && limits.Pallet is not null) || (Weight && limits.WeightKg is not null) || (Volume && limits.VolumeM3 is not null);

    public CapacityUsage Usage(CapacityLimits limits, IReadOnlyCollection<CapacityLine> lines)
    {
        var usage = CapacityRules.Usage(limits, lines);
        var visible = new CapacityLimits(Pallet ? null : limits.Pallet, Weight ? null : limits.WeightKg, Volume ? null : limits.VolumeM3);
        return new CapacityUsage(
            Pallet ? null : usage.Pallets, Weight ? null : usage.WeightKg, Volume ? null : usage.VolumeM3,
            Affects(limits) ? null : usage.Percent, CapacityRules.Usage(visible, lines).MissingMeasure);
    }
}
